using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Ingestion.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Pipeline;

/// <summary>What a stage counted.</summary>
/// <param name="Pages">The pages of the parsed document.</param>
/// <param name="Blocks">Its blocks.</param>
/// <param name="Chunks">The chunks made from it.</param>
/// <param name="Tokens">The estimated tokens of the chunks.</param>
internal sealed record StageCounters(int Pages = 0, int Blocks = 0, int Chunks = 0, long Tokens = 0);

/// <summary>
/// What the stages of a pipeline hand one another (design document 05, section 3): handles to the source and to the
/// stage results in the blob store, never their content, with what was counted and warned of. It is kept in the
/// workflow state, so that it is in every checkpoint.
/// </summary>
internal sealed record StageHandoff
{
    /// <summary>The state scope the hand-off is kept in.</summary>
    public const string StateScope = "run";

    /// <summary>The state key it is kept under.</summary>
    public const string StateKey = "handoff";

    public required DocumentId Document { get; init; }

    public required int Generation { get; init; }

    public required string ConfigHash { get; init; }

    /// <summary>The blob key of the document's content.</summary>
    public required string Source { get; init; }

    public required string FileName { get; init; }

    public required string MediaType { get; init; }

    public required long SizeBytes { get; init; }

    /// <summary>The SHA-256 of the content, in lower-case hexadecimal.</summary>
    public required string ContentHash { get; init; }

    /// <summary>The parsed document's stage result, once parsed.</summary>
    public string? Parsed { get; init; }

    /// <summary>The SHA-256 of the parsed document.</summary>
    public string? ParsedHash { get; init; }

    /// <summary>When the run began the document's generation.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>
    /// What started the run, as <see cref="Contracts.IngestionTriggers"/> names it: an index rebuild applies the document's
    /// manual chunk changes again, and any other run drops them (FR-CHK-006).
    /// </summary>
    public string? Trigger { get; init; }

    /// <summary>The chunks' stage result, once chunked; the enriched chunks', once enriched.</summary>
    public string? Chunks { get; init; }

    /// <summary>The chunker's stage result, when the chunks were enriched since; kept with the generation, as the chunker reuses it.</summary>
    public string? Unenriched { get; init; }

    /// <summary>The SHA-256 of the chunks.</summary>
    public string? ChunksHash { get; init; }

    public StageCounters Counters { get; init; } = new();

    public IReadOnlyList<StageWarning> Warnings { get; init; } = [];

    /// <summary>
    /// A test run of a pipeline (FR-ING-031): the document stands in for a sample, and the Indexer writes nothing to a
    /// dataset; it leaves this hand-off where the test run reads the stages' outputs back.
    /// </summary>
    public bool Test { get; init; }

    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>The hand-off of the workflow, as the stage before left it.</summary>
    /// <exception cref="InvalidOperationException">No stage before left one: the pipeline does not start with Begin.</exception>
    public static async ValueTask<StageHandoff> ReadAsync(IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var stored = await context.ReadStateAsync<JsonElement>(StateKey, StateScope, cancellationToken).ConfigureAwait(false);
        return stored.ValueKind == JsonValueKind.Object
            ? stored.Deserialize<StageHandoff>(_options)!
            : throw new InvalidOperationException("No stage before this one left a hand-off; a pipeline starts with Begin.");
    }

    /// <summary>Leaves the hand-off for the next stage.</summary>
    public ValueTask WriteAsync(IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.QueueStateUpdateAsync(StateKey, JsonSerializer.SerializeToElement(this, _options), StateScope, cancellationToken);
    }
}

/// <summary>A stage result is not where its hand-off says, or is not what it was when it was written.</summary>
#pragma warning disable CA1064 // Thrown and caught inside the module; it never crosses its boundary.
internal sealed class StageResultException : Exception
{
    public StageResultException()
    {
    }

    public StageResultException(string message)
        : base(message)
    {
    }

    public StageResultException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
#pragma warning restore CA1064

/// <summary>
/// The results of the stages in the blob store (design document 05, section 1), under their document and keyed by the idempotency key of their work, so that
/// a retry, a resumed run or a re-parse of unchanged content with unchanged settings finds them again instead of doing
/// the work twice (FR-ING-012). A result is compressed and carries the SHA-256 of its content, which a read checks.
/// </summary>
internal sealed class StageResultStore(IBlobStore blobs)
{
    private const int HashLength = 32;

    /// <summary>The idempotency key of a stage's work: the SHA-256 of what it depends on.</summary>
    public static string Key(params string?[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts.Select(part => part ?? string.Empty)))));

    /// <summary>Where the result of a stage's work is kept.</summary>
    public static BlobKey Location(WorkspaceId workspace, DocumentId document, string stage, string key, string fileName) =>
        BlobKey.StageResult(workspace, document, stage, key, fileName);

    /// <summary>Whether a result is there.</summary>
    public async Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken) =>
        await blobs.HeadAsync(key, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Writes a result, and answers the SHA-256 of its content.</summary>
    public async Task<string> WriteAsync(BlobKey key, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var hash = SHA256.HashData(content.Span);
        using var compressed = new MemoryStream();
        await using (var brotli = new BrotliStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            await brotli.WriteAsync(hash, cancellationToken).ConfigureAwait(false);
            await brotli.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        }

        compressed.Position = 0;
        await blobs.PutAsync(key, compressed, new BlobPutOptions { ContentType = "application/x-prismrag-stage+br" }, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Reads a result, checking it against the hash it was written with, and the one expected when one is given.</summary>
    /// <exception cref="StageResultException">The result is missing, damaged, or not the one expected.</exception>
    public async Task<byte[]> ReadAsync(BlobKey key, string? expectedHash, CancellationToken cancellationToken)
    {
        byte[] stored;
        try
        {
            var raw = await blobs.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false);
            await using (raw.ConfigureAwait(false))
            {
                await using var brotli = new BrotliStream(raw, CompressionMode.Decompress);
                using var output = new MemoryStream();
                await brotli.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                stored = output.ToArray();
            }
        }
        catch (Exception exception) when (exception is PermanentPortException or FileNotFoundException or KeyNotFoundException or InvalidOperationException or InvalidDataException or IOException)
        {
            throw new StageResultException($"The stage result {key} cannot be read: {exception.Message}", exception);
        }

        if (stored.Length < HashLength)
        {
            throw new StageResultException($"The stage result {key} is damaged.");
        }

        var content = stored[HashLength..];
        var actual = Convert.ToHexStringLower(SHA256.HashData(content));
        if (!CryptographicOperations.FixedTimeEquals(stored.AsSpan(0, HashLength), Convert.FromHexString(actual))
            || (expectedHash is not null && !string.Equals(expectedHash, actual, StringComparison.Ordinal)))
        {
            throw new StageResultException($"The stage result {key} is not the one that was written.");
        }

        return content;
    }
}

/// <summary>The settings schemas of the pipeline nodes, with the hints a form needs (FR-ING-021).</summary>
internal static class PipelineNodeSchemas
{
    public static JsonSchemaDocument Begin { get; } = JsonSchemaDocument.Parse("""{"type":"object","properties":{},"additionalProperties":false}""");

    public static JsonSchemaDocument Parser { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "parserId":{"type":"string","title":"Parser","description":"A parser to use instead of the one the file's format selects"},
          "pageRanges":{"type":"string","title":"Pages","description":"Pages to read, such as 1-3,7; every page when empty"},
          "removeHeadersAndFooters":{"type":"boolean","title":"Remove headers and footers","default":true},
          "maximumPages":{"type":"integer","minimum":1,"title":"Most pages"},
          "ocr":{"type":"boolean","title":"Recognise the text of images","default":true},
          "vision":{"type":"object","title":"Vision enhancement","properties":{
            "enabled":{"type":"boolean","default":false},"model":{"type":"string"},"prompt":{"type":"string"},"tables":{"type":"boolean","default":false}
          },"additionalProperties":false},
          "speechModel":{"type":"string","title":"Speech-to-text model"}
        },"additionalProperties":false}
        """);

    public static JsonSchemaDocument Chunker { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "chunker":{"type":"string","enum":["token","one","title","qa","table","manual","paper","book","laws","presentation","picture","audio","email"],"default":"token","title":"Chunker"},
          "chunkSize":{"type":"integer","minimum":64,"maximum":8192,"default":512,"title":"Chunk size (tokens)"},
          "overlapPercent":{"type":"integer","minimum":0,"maximum":50,"default":0,"title":"Overlap (%)"},
          "delimiters":{"type":"string","title":"Delimiters"},
          "tableContextWindow":{"type":"integer","minimum":0,"maximum":2048,"default":0},
          "imageContextWindow":{"type":"integer","minimum":0,"maximum":2048,"default":0},
          "childDelimiters":{"type":"string","title":"Child delimiters"},
          "mode":{"type":"string","enum":["hierarchy","group"],"title":"Title chunker mode"},
          "level":{"type":["integer","string"],"title":"Title chunker level"},
          "separateParentContent":{"type":"boolean"},
          "globalContext":{"type":"boolean"},
          "globalContextTokens":{"type":"integer","minimum":16,"maximum":2048},
          "ruleSets":{"type":"array","items":{"type":"string"}},
          "customRuleSets":{"type":"object"},
          "minimumMatches":{"type":"integer","minimum":1},
          "forceRules":{"type":"boolean"},
          "qaDelimiter":{"type":"string","minLength":1,"title":"Between a question and its answer"},
          "columnRoles":{"type":"object","additionalProperties":{"type":"string","enum":["auto","indexing","metadata","both"]},"title":"Column roles"}
        },"additionalProperties":false}
        """);

    public static JsonSchemaDocument Indexer { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "filenameWeight":{"type":"number","minimum":0,"maximum":1,"default":0.1,"title":"Weight of the file name"},
          "embeddedFields":{"type":"array","items":{"type":"string"},"title":"Fields embedded with the text"}
        },"additionalProperties":false}
        """);
}

/// <summary>
/// The built-in pipeline of a dataset's template (design document 05, sections 3 and 8.3), with its nodes' settings filled
/// from the dataset's parsing mode: the parser's from the parser settings, the chunker's (the template's own chunker) from
/// the chunker settings, the indexer's from the indexer settings. The <c>one</c> template keeps each document whole.
/// </summary>
internal static class BuiltInPipelineResolver
{
    /// <summary>The templates, each with its built-in pipeline.</summary>
    public static IReadOnlyList<string> Templates { get; } = ["general", "qa", "manual", "table", "paper", "book", "laws", "presentation", "picture", "one", "audio", "email"];

    /// <summary>The chunker of a template: the token chunker for <c>general</c>, the template's own otherwise.</summary>
    public static string ChunkerOf(string template) => template == "general" ? "token" : template;

    /// <summary>The pipeline of a configuration, or null when its template has none.</summary>
    public static CanvasDocument? Resolve(EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var mode = configuration.Mode;
        if (!Templates.Contains(mode.Template, StringComparer.Ordinal))
        {
            return null;
        }

        var document = BuiltInPipelines.Get(mode.Template);
        return document with
        {
            Nodes = [.. document.Nodes.Select(node => node with { Config = Settings(node.Type, mode) ?? node.Config })],
        };
    }

    // The parser node's settings: those the dataset sets, and nothing for those it leaves to the defaults.
    private static JsonObject ParserSettings(Knowledge.Contracts.ParserSettings parser)
    {
        var settings = new JsonObject();
        if (parser.PageRanges is { Length: > 0 } pages)
        {
            settings["pageRanges"] = pages;
        }

        if (parser.Ocr is { } ocr)
        {
            settings["ocr"] = ocr;
        }

        if (parser.Vision is { } vision)
        {
            var node = new JsonObject { ["enabled"] = vision.Enabled, ["tables"] = vision.Tables };
            if (vision.Model is { Length: > 0 } model)
            {
                node["model"] = model;
            }

            if (vision.Prompt is { Length: > 0 } prompt)
            {
                node["prompt"] = prompt;
            }

            settings["vision"] = node;
        }

        if (parser.SpeechModel is { Length: > 0 } speech)
        {
            settings["speechModel"] = speech;
        }

        if (parser.ParserId is { Length: > 0 } parserId)
        {
            settings["parserId"] = parserId;
        }

        return settings;
    }

    // The chunker node's settings: the template's chunker with the dataset's size, overlap and delimiters, and its child
    // delimiters and column roles when it sets them.
    private static JsonObject ChunkerSettings(ParsingMode mode)
    {
        var settings = new JsonObject
        {
            ["chunker"] = ChunkerOf(mode.Template),
            ["chunkSize"] = mode.Chunker.ChunkSize,
            ["overlapPercent"] = mode.Chunker.OverlapPercent,
            ["delimiters"] = string.Concat(mode.Chunker.Delimiters.Select(delimiter => delimiter.Length == 1 ? delimiter : $"`{delimiter}`")),
        };
        if (mode.Chunker.ChildDelimiters is { Length: > 0 } child)
        {
            settings["childDelimiters"] = child;
        }

        if (mode.Chunker.ColumnRoles is { Count: > 0 } roles)
        {
            settings["columnRoles"] = new JsonObject([.. roles.Select(role => KeyValuePair.Create(role.Key, (JsonNode?)JsonValue.Create(role.Value)))]);
        }

        return settings;
    }

    // The transformer node's settings: the enrichments the dataset turns on, each with its prompt when it sets one; none
    // when it turns on none, and the node passes the chunks on.
    private static JsonObject TransformerSettings(EnrichmentSettings? enrichment)
    {
        var settings = new JsonObject();
        if (enrichment is null)
        {
            return settings;
        }

        JsonObject With(JsonObject node, string prompt, string name = "prompt")
        {
            if (enrichment.Prompts?.GetValueOrDefault(prompt) is { Length: > 0 } text)
            {
                node[name] = text;
            }

            return node;
        }

        if (enrichment.Keywords > 0)
        {
            settings["keywords"] = With(new JsonObject { ["count"] = enrichment.Keywords }, "keywords");
        }

        if (enrichment.Questions > 0)
        {
            settings["questions"] = With(new JsonObject { ["count"] = enrichment.Questions }, "questions");
        }

        if (enrichment.AutoTags is { } autoTags)
        {
            settings["tags"] = With(new JsonObject { ["tagSet"] = autoTags.TagSource.Value.ToString(), ["count"] = autoTags.Count }, "tags");
        }

        if (enrichment.Summary)
        {
            settings["summary"] = With(With(new JsonObject(), "summary"), "documentSummary", "documentPrompt");
        }

        if (enrichment.MetadataFields is { Count: > 0 } || enrichment.BuiltInMetadata is { Count: > 0 })
        {
            var fields = new JsonArray([.. (enrichment.MetadataFields ?? []).Select(field => (JsonNode?)new JsonObject
            {
                ["name"] = field.Name,
                ["type"] = field.Type,
                ["description"] = field.Description ?? string.Empty,
                ["values"] = new JsonArray([.. (field.Values ?? []).Select(value => (JsonNode?)JsonValue.Create(value))]),
            })]);
            settings["metadata"] = With(new JsonObject { ["fields"] = fields, ["builtIn"] = new JsonArray([.. (enrichment.BuiltInMetadata ?? []).Select(name => (JsonNode?)JsonValue.Create(name))]) }, "metadata");
        }

        if (settings.Count > 0)
        {
            if (enrichment.Model is { Length: > 0 } model)
            {
                settings["model"] = model;
            }

            if (enrichment.Required)
            {
                settings["required"] = true;
            }
        }

        return settings;
    }

    /// <summary>
    /// A custom pipeline's canvas (FR-DS-006): each node keeps the settings it was published with, and a node that has
    /// none takes the dataset's, as a built-in pipeline's node does.
    /// </summary>
    public static CanvasDocument Custom(CanvasDocument document, EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(configuration);
        return document with
        {
            Nodes = [.. document.Nodes.Select(node => node.Config.ValueKind == JsonValueKind.Object && node.Config.EnumerateObject().Any() ? node : node with { Config = Settings(node.Type, configuration.Mode) ?? node.Config })],
        };
    }

    private static JsonElement? Settings(string nodeType, ParsingMode mode)
    {
        JsonObject? settings = nodeType switch
        {
            PipelineNodeTypes.Parser => ParserSettings(mode.Parser),
            PipelineNodeTypes.TokenChunker => mode.Template == "one" ? new JsonObject { ["chunker"] = "one" } : ChunkerSettings(mode),
            PipelineNodeTypes.Transformer => TransformerSettings(mode.Enrichment),
            PipelineNodeTypes.Indexer => new JsonObject
            {
                ["filenameWeight"] = mode.Indexer.FilenameWeight,
                ["embeddedFields"] = new JsonArray([.. mode.Indexer.EmbeddedFields.Select(field => (JsonNode?)JsonValue.Create(field))]),
            },
            _ => null,
        };
        return settings is null ? null : JsonSerializer.SerializeToElement(settings);
    }
}

/// <summary>
/// The sample of a test run of a pipeline (FR-ING-031): stored under a document id of its own that no dataset has, so that
/// every stage result the run makes is under that id and goes with it; the Indexer leaves the hand-off beside the sample.
/// </summary>
internal static class PipelineTestSample
{
    /// <summary>How hand-offs are written for the test run to read.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>The prefix of the temporary blobs of a test run: <c>pipeline-test-{document}-</c>.</summary>
    public static string Prefix(DocumentId document) => $"pipeline-test-{document}-";

    /// <summary>The sample's file: <c>tmp/pipeline-test-{document}-sample-{name}</c>.</summary>
    public static BlobKey SampleKey(WorkspaceId workspace, DocumentId document, string fileName) =>
        BlobKey.Temporary(workspace, Prefix(document) + "sample-" + fileName);

    /// <summary>The hand-off the sink Indexer leaves: <c>tmp/pipeline-test-{document}-handoff.json</c>.</summary>
    public static BlobKey HandoffKey(WorkspaceId workspace, DocumentId document) =>
        BlobKey.Temporary(workspace, Prefix(document) + "handoff.json");

    /// <summary>The hand-off Begin leaves for a sample described by a test run's input.</summary>
    public static StageHandoff Read(JsonElement sample, DateTimeOffset now)
    {
        string Text(string name) => sample.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new PermanentPortException($"The test run's sample has no {name}.");
        return new StageHandoff
        {
            Document = DocumentId.Parse(Text("document")),
            Generation = 1,
            ConfigHash = "test",
            Source = Text("source"),
            FileName = Text("fileName"),
            MediaType = Text("mediaType"),
            SizeBytes = sample.TryGetProperty("sizeBytes", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0,
            ContentHash = Text("contentHash"),
            StartedAt = now,
            Trigger = "test",
            Test = true,
        };
    }
}
