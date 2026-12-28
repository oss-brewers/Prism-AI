using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Ingestion.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Stages;

/// <summary>What a stage counted.</summary>
/// <param name="Pages">The pages of the parsed document.</param>
/// <param name="Blocks">Its blocks.</param>
/// <param name="Chunks">The chunks made from it.</param>
/// <param name="Tokens">The estimated tokens of the chunks.</param>
internal sealed record StageCounters(int Pages = 0, int Blocks = 0, int Chunks = 0, long Tokens = 0);

/// <summary>
/// What the stages of a pipeline hand one another (design document 05, section 3): handles to the source and to the
/// stage results in the blob store, never their content, with what was counted and warned of. The stage runner passes
/// it from one stage to the next.
/// </summary>
internal sealed record StageHandoff
{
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
    public static BlobKey Location(TenantId workspace, DocumentId document, string stage, string key, string fileName) =>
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

/// <summary>
/// The stages of a dataset's template (design document 05, sections 3 and 8.3; C3.2): Begin, the parser, the template's
/// chunker, the transformer and the indexer, each with its settings filled from the dataset's parsing mode: the parser's
/// from the parser settings, the chunker's (the template's own chunker) from the chunker settings, the transformer's from
/// the enrichment settings, the indexer's from the indexer settings. The <c>one</c> template keeps each document whole.
/// Every template runs these five stages; C4.4 replaces this with the stage plan of an ingestion template.
/// </summary>
internal static class BuiltInStagePlan
{
    /// <summary>The templates, each with its built-in pipeline.</summary>
    public static IReadOnlyList<string> Templates { get; } = ["general", "qa", "manual", "table", "paper", "book", "laws", "presentation", "picture", "one", "audio", "email"];

    /// <summary>The chunker of a template: the token chunker for <c>general</c>, the template's own otherwise.</summary>
    public static string ChunkerOf(string template) => template == "general" ? "token" : template;

    /// <summary>The stage types every template runs, in order.</summary>
    public static IReadOnlyList<string> StageTypes { get; } = [IngestionStageTypes.Begin, IngestionStageTypes.Parser, IngestionStageTypes.TokenChunker, IngestionStageTypes.Transformer, IngestionStageTypes.Indexer];

    /// <summary>The stages of a configuration, in order, or null when its template is not one of <see cref="Templates"/>.</summary>
    public static IReadOnlyList<PlannedStage>? Of(EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var mode = configuration.Mode;
        if (!Templates.Contains(mode.Template, StringComparer.Ordinal))
        {
            return null;
        }

        var plan = StageTypes.Select(type => new PlannedStage(IdOf(type), type, Settings(type, mode) ?? EmptySettings)).ToList();
        if (configuration.Extractions.Count > 0)
        {
            // The extract stage (C4.7) runs after the enrichments and before the index, with the templates the ingestion
            // template names, and the schema of the dataset's metadata fields for builtin/metadata-fields.
            var extract = new JsonObject { ["templates"] = new JsonArray([.. configuration.Extractions.Select(reference => (JsonNode?)JsonValue.Create(reference))]) };
            if (MetadataSchema(mode.Enrichment) is { } schema)
            {
                extract["metadataSchema"] = schema;
            }

            plan.Insert(plan.FindIndex(stage => stage.NodeType == IngestionStageTypes.Indexer), new PlannedStage("extract", IngestionStageTypes.Extractor, JsonSerializer.SerializeToElement(extract)));
        }

        if (configuration.Compilation is { } compilation)
        {
            // The compile stage (C7.1) runs last before the index, with the compilation template the ingestion template names:
            // its document-scope compilers over the chunks, its dataset-scope ones queued for the scheduler.
            plan.Insert(plan.FindIndex(stage => stage.NodeType == IngestionStageTypes.Indexer), new PlannedStage("compile", IngestionStageTypes.Compiler, JsonSerializer.SerializeToElement(new JsonObject { ["template"] = compilation })));
        }

        return plan;
    }

    private static JsonElement EmptySettings { get; } = JsonSerializer.SerializeToElement(new JsonObject());

    /// <summary>The output schema of <c>builtin/metadata-fields</c> for a dataset: an object of its metadata fields, each typed and described.</summary>
    public static JsonObject? MetadataSchema(EnrichmentSettings? enrichment)
    {
        if (enrichment?.MetadataFields is not { Count: > 0 } fields)
        {
            return null;
        }

        var properties = new JsonObject();
        foreach (var field in fields)
        {
            var property = field.Type switch
            {
                "number" => new JsonObject { ["type"] = "number" },
                "boolean" => new JsonObject { ["type"] = "boolean" },
                "list" => new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                _ => new JsonObject { ["type"] = "string" },
            };
            if (field.Description is { Length: > 0 } description)
            {
                property["description"] = description;
            }

            if (field.Values is { Count: > 0 } values && field.Type is "text" or "list")
            {
                var target = field.Type == "list" ? (JsonObject)property["items"]! : property;
                target["enum"] = new JsonArray([.. values.Select(value => (JsonNode?)JsonValue.Create(value))]);
            }

            properties[field.Name] = property;
        }

        return new JsonObject { ["type"] = "object", ["properties"] = properties };
    }

    // The stage's id, as the built-in pipelines named their nodes.
    private static string IdOf(string type) => type switch
    {
        IngestionStageTypes.Begin => "begin",
        IngestionStageTypes.Parser => "parse",
        IngestionStageTypes.TokenChunker => "chunk",
        IngestionStageTypes.Transformer => "enrich",
        _ => "index",
    };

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
    private static JsonObject ChunkerSettings(IngestionConfiguration mode)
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

    private static JsonElement? Settings(string nodeType, IngestionConfiguration mode)
    {
        JsonObject? settings = nodeType switch
        {
            IngestionStageTypes.Parser => ParserSettings(mode.Parser),
            IngestionStageTypes.TokenChunker => mode.Template == "one" ? new JsonObject { ["chunker"] = "one" } : ChunkerSettings(mode),
            IngestionStageTypes.Transformer => TransformerSettings(mode.Enrichment),
            IngestionStageTypes.Indexer => new JsonObject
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
    public static BlobKey SampleKey(TenantId workspace, DocumentId document, string fileName) =>
        BlobKey.Temporary(workspace, Prefix(document) + "sample-" + fileName);

    /// <summary>The hand-off the sink Indexer leaves: <c>tmp/pipeline-test-{document}-handoff.json</c>.</summary>
    public static BlobKey HandoffKey(TenantId workspace, DocumentId document) =>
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
