using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Documents;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Parity.Tests.Pipelines;

/// <summary>A built-in pipeline and the fixture document it is recorded with.</summary>
/// <param name="Pipeline">The pipeline's name, one of <see cref="BuiltInPipelines.Names"/>.</param>
/// <param name="Document">The document, relative to <c>tests/fixtures</c>.</param>
/// <param name="DocumentId">The document's id, fixed so that the chunk ids are.</param>
/// <param name="Note">What the case leaves out or scripts, when it does.</param>
internal sealed record PipelineCase(string Pipeline, string Document, string DocumentId, string? Note = null)
{
    /// <summary>The workspace every fixture document belongs to.</summary>
    public static readonly WorkspaceId Workspace = WorkspaceId.Parse("ws_0193f1a0000070008000000000000001");

    /// <summary>What the scripted speech model hears in the Audio pipeline's recording.</summary>
    public static readonly TranscriptSegment[] Speech =
    [
        new(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Good morning, this is the field briefing for Saturday."),
        new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "The recorder archive is down from six to ten."),
        new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "Copy urgent recordings to a memory card before six."),
    ];
}

/// <summary>What a pipeline's parse and chunk stages gave for a document.</summary>
/// <param name="ParserId">The parser the parser stage picked.</param>
/// <param name="ChunkerId">The chunker the chunker stage ran.</param>
/// <param name="ChunkerSettings">The settings it ran with.</param>
/// <param name="Warnings">The codes of the parse's warnings, in order.</param>
/// <param name="Chunks">The chunks, as the chunker stage stored them and the indexer reads them.</param>
internal sealed record PipelineRun(string ParserId, string ChunkerId, JsonElement ChunkerSettings, IReadOnlyList<string> Warnings, IReadOnlyList<Chunk> Chunks);

/// <summary>The path under test of <see cref="BuiltInPipelineParityTests"/>: a document through a built-in pipeline's parse and chunk stages.</summary>
internal interface IPipelineChunkingPath
{
    Task<PipelineRun> RunAsync(PipelineCase pipelineCase, CancellationToken cancellationToken);
}

/// <summary>
/// The platform's parse and chunk stages, as its canvas pipeline nodes run them (Ingestion <c>PipelineNodes.cs</c>):
/// the pipeline is the built-in one of the dataset's template, with its nodes' settings filled from the template's
/// default parsing mode by the platform's resolver; the <c>enriched</c> pipeline, which no template names, is resolved
/// as a dataset's custom pipeline over the General template's mode. The parser stage picks the parser as the node
/// does, parses, applies the run's image limits and stores the result as JSON, which the chunker stage reads back and
/// cuts with the chunker of its settings, storing each chunk as a JSON line. Not run: the vision step, which no default
/// mode turns on; page images for parsers, which need the native page renderer; the stage-result cache and the usage
/// record, which change no chunk.
/// </summary>
internal sealed class PlatformPipelineChunkingPath(PluginCatalogue catalogue) : IPipelineChunkingPath
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<PipelineRun> RunAsync(PipelineCase pipelineCase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pipelineCase);
        var canvas = pipelineCase.Pipeline == "enriched"
            ? PlatformInternals.ResolveCustom(BuiltInPipelines.Get("enriched"), PlatformInternals.DefaultMode("general"))
            : PlatformInternals.ResolveBuiltIn(PlatformInternals.DefaultMode(pipelineCase.Pipeline)) ?? throw new InvalidOperationException($"The template {pipelineCase.Pipeline} has no pipeline.");
        var parserNode = canvas.Nodes.Single(node => node.Type == "parser");
        var chunkerNode = canvas.Nodes.Single(node => node.Type.StartsWith("chunker.", StringComparison.Ordinal));
        var document = DocumentId.Parse(pipelineCase.DocumentId);

        // The parser stage.
        var path = ParityFixture.Fixture(pipelineCase.Document);
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        var fileName = Path.GetFileName(path);
        var extension = string.Concat(Path.GetExtension(fileName).TrimStart('.').Select(char.ToLowerInvariant));
        var file = new SourceFileInfo(fileName, extension, bytes.LongLength, null);
        var options = ParseOptions(parserNode.Config);
        var parser = new ParserSelector(new ParserRegistry(catalogue.Parsers)).Select(file, options, new ParserChoice(Text(parserNode.Config, "parserId")))
            ?? throw new PermanentPortException($"No parser reads files of the format '{extension}'.");
        ParsedDocument parsed;
        using (var content = new MemoryStream(bytes, writable: false))
        {
            parsed = await parser.ParseAsync(
                new ParseRequest { Workspace = PipelineCase.Workspace, Document = document, File = file, Content = content, Options = options, Models = new ScriptedParserModels(PipelineCase.Speech) },
                new Progress<StageProgress>(),
                cancellationToken);
        }

        parsed = await PlatformInternals.ApplyImageLimitsAsync(catalogue.Blobs, parsed, cancellationToken);
        var stored = ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed);

        // The chunker stage.
        var chunkerId = Text(chunkerNode.Config, "chunker") ?? DefaultChunker(chunkerNode.Type);
        var chunker = catalogue.Chunkers.FirstOrDefault(candidate => candidate.Descriptor.Id == chunkerId)
            ?? throw new PermanentPortException($"There is no chunker '{chunkerId}'.");
        var settings = Settings(chunkerNode.Config);
        using var lines = new MemoryStream();
        await foreach (var chunk in chunker.ChunkAsync(ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(stored)), new ChunkerOptions(document) { Settings = settings }, cancellationToken))
        {
            await JsonSerializer.SerializeAsync(lines, chunk, _json, cancellationToken);
            lines.WriteByte((byte)'\n');
        }

        var chunks = Encoding.UTF8.GetString(lines.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonSerializer.Deserialize<Chunk>(line, _json)!).ToList();
        return new PipelineRun(parser.Descriptor.Id, chunker.Descriptor.Id, settings, [.. parsed.Warnings.Select(warning => warning.Code)], chunks);
    }

    // The chunker a chunker node runs when its settings name none (ChunkerNodeFactory, TitleChunkerNodeFactory).
    private static string DefaultChunker(string nodeType) => nodeType == "chunker.title" ? "title" : "token";

    // As ParserNodeFactory reads its node's configuration.
    private static ParserOptions ParseOptions(JsonElement config) => new()
    {
        Settings = config.ValueKind == JsonValueKind.Object ? config : null,
        MaximumPages = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("maximumPages", out var pages) && pages.ValueKind == JsonValueKind.Number ? pages.GetInt32() : null,
        RemoveHeadersAndFooters = config.ValueKind != JsonValueKind.Object || !config.TryGetProperty("removeHeadersAndFooters", out var remove) || remove.ValueKind != JsonValueKind.False,
    };

    // As ChunkerNodeFactory gives the chunker its settings: the node's, without the choice of chunker.
    private static JsonElement Settings(JsonElement config)
    {
        var settings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (config.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in config.EnumerateObject().Where(property => property.Name != "chunker"))
            {
                settings[property.Name] = property.Value.Clone();
            }
        }

        return JsonSerializer.SerializeToElement(settings);
    }

    private static string? Text(JsonElement config, string property) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
