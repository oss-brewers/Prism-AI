using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Parity.Tests.Pipelines;

/// <summary>A built-in pipeline and the fixture document it is recorded with.</summary>
/// <param name="Pipeline">The pipeline's name: a template of <see cref="BuiltInStagePlan.Templates"/>, or <c>enriched</c>.</param>
/// <param name="Document">The document, relative to <c>tests/fixtures</c>.</param>
/// <param name="DocumentId">The document's id, fixed so that the chunk ids are.</param>
/// <param name="Note">What the case leaves out or scripts, when it does.</param>
internal sealed record PipelineCase(string Pipeline, string Document, string DocumentId, string? Note = null)
{
    /// <summary>The workspace every fixture document belongs to.</summary>
    public static readonly TenantId Workspace = TenantId.Parse("ws_0193f1a0000070008000000000000001");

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
/// The parse and chunk stages of the Ingestion module (C3.2), run by its stage runner: the stages are those of the
/// dataset's template with their settings filled from the template's default parsing mode (<see cref="BuiltInStagePlan"/>);
/// the <c>enriched</c> pipeline, which no template names, is the General template's parser and the title chunker with
/// no settings of its own, as its canvas ran when the fixtures were recorded. A stand-in for Begin leaves the hand-off of
/// the fixture document, stored in the blob store; the parser stage picks the parser, parses, applies the run's image
/// limits and stores the result, which the chunker stage reads back and cuts. Not run: the vision step, which no default
/// mode turns on, and page images for parsers, which need the native page renderer.
/// </summary>
internal sealed class StagePipelineChunkingPath(PluginCatalogue catalogue) : IPipelineChunkingPath
{
    public async Task<PipelineRun> RunAsync(PipelineCase pipelineCase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pipelineCase);
        var mode = (Knowledge.Contracts.IngestionConfiguration)PlatformInternals.DefaultMode(pipelineCase.Pipeline == "enriched" ? "general" : pipelineCase.Pipeline);
        var plan = BuiltInStagePlan.Of(EffectiveConfiguration.From(mode)) ?? throw new InvalidOperationException($"The template {pipelineCase.Pipeline} has no stages.");
        var parse = plan.Single(stage => stage.NodeType == IngestionStageTypes.Parser);
        var chunk = pipelineCase.Pipeline == "enriched"
            ? new PlannedStage("chunk", IngestionStageTypes.TitleChunker, JsonSerializer.SerializeToElement(new { }))
            : plan.Single(stage => stage.NodeType == IngestionStageTypes.TokenChunker);
        var document = DocumentId.Parse(pipelineCase.DocumentId);

        var path = ParityFixture.Fixture(pipelineCase.Document);
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        var source = BlobKey.ContentAddressed(PipelineCase.Workspace, SharedKernel.ContentHash.OfBytes(bytes));
        await catalogue.Blobs.PutAsync(source, new MemoryStream(bytes, writable: false), null, cancellationToken);
        var handoff = new StageHandoff
        {
            Document = document,
            Generation = 1,
            ConfigHash = "parity",
            Source = source.ToString(),
            FileName = Path.GetFileName(path),
            MediaType = "application/octet-stream",
            SizeBytes = bytes.LongLength,
            ContentHash = ParityFixture.Sha256(bytes),
        };

        var services = new ServiceCollection()
            .AddSingleton<IBlobStore>(catalogue.Blobs)
            .AddSingleton<IModelResolver>(new SpeechOnlyModels(PipelineCase.Speech))
            .AddSingleton(new ImageLimits());
        foreach (var parser in catalogue.Parsers)
        {
            services.AddSingleton(parser);
        }

        foreach (var chunker in catalogue.Chunkers)
        {
            services.AddSingleton(chunker);
        }

        await using var provider = services.BuildServiceProvider();
        IIngestionStage[] stages = [new SeedStage(handoff), new ParseStage(), new ChunkStage(IngestionStageTypes.TokenChunker, "token"), new ChunkStage(IngestionStageTypes.TitleChunker, "title")];
        var runner = new StageRunner(new IngestionStageRegistry(stages), provider, TimeProvider.System, new StageRunnerOptions());
        var observer = new Observer();
        StageRunResult result;
        using (WorkspaceScope.Begin(PipelineCase.Workspace))
        {
            result = await runner.RunAsync([new PlannedStage("begin", IngestionStageTypes.Begin, default), parse, chunk], default, observer, cancellationToken);
        }

        if (result.End != StageRunEnd.Succeeded)
        {
            throw new InvalidOperationException($"The stages ended {result.End} at {result.Stage}: {result.Message}");
        }

        var parsed = observer.Left["parse"];
        var chunked = observer.Left["chunk"];
        var store = new StageResultStore(catalogue.Blobs);
        var parsedDocument = ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(await store.ReadAsync(BlobKey.Parse(parsed.Parsed!), parsed.ParsedHash, cancellationToken)));
        var chunks = ChunkStage.ReadChunks(await store.ReadAsync(BlobKey.Parse(chunked.Chunks!), chunked.ChunksHash, cancellationToken)).ToList();
        var chunkerId = Text(chunk.Config, "chunker") ?? (chunk.NodeType == IngestionStageTypes.TitleChunker ? "title" : "token");
        return new PipelineRun(parsedDocument.Info.ParserId, chunkerId, Settings(chunk.Config), [.. parsed.Warnings.Select(warning => warning.Code)], chunks);
    }

    // As the chunker stage gives the chunker its settings: the stage's, without the choice of chunker.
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

    // Begin's stand-in: the hand-off of the fixture document, with no document of a dataset behind it.
    private sealed class SeedStage(StageHandoff handoff) : IIngestionStage
    {
        public string NodeType => IngestionStageTypes.Begin;

        public ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken) => ValueTask.FromResult(new StageOutcome(handoff));
    }

    // Keeps the hand-off each stage left, by stage.
    private sealed class Observer : IStageObserver
    {
        public Dictionary<string, StageHandoff> Left { get; } = new(StringComparer.Ordinal);

        public ValueTask StartedAsync(PlannedStage stage, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask CompletedAsync(PlannedStage stage, StageOutcome outcome, long durationMs, CancellationToken cancellationToken)
        {
            Left[stage.Stage] = outcome.Handoff;
            return ValueTask.CompletedTask;
        }

        public ValueTask FailedAsync(PlannedStage stage, string message, long durationMs, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    // The models of the parity suite: the scripted speech model alone.
    private sealed class SpeechOnlyModels(TranscriptSegment[] speech) : IModelResolver, IDocumentModels
    {
        public ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new ModelUnavailableException(SharedKernel.Error.Unexpected(ModelErrorCodes.NotConfigured, "The parity suite has no chat model."));

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new ModelUnavailableException(SharedKernel.Error.Unexpected(ModelErrorCodes.NotConfigured, "The parity suite has no embedding model here."));

        public ValueTask<IReranker> RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new ModelUnavailableException(SharedKernel.Error.Unexpected(ModelErrorCodes.NotConfigured, "The parity suite has no reranker."));

        public ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken = default) => throw new ModelUnavailableException(SharedKernel.Error.Unexpected(ModelErrorCodes.NotConfigured, "The parity suite describes no model."));

        public async ValueTask<ISpeechToText> SpeechToTextAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) =>
            await new ScriptedParserModels(speech).GetSpeechToTextAsync(target, cancellationToken);

        public ValueTask<IDocumentOcr> DocumentOcrAsync(ModelUse use, string? target, CancellationToken cancellationToken = default) => throw new ModelUnavailableException(SharedKernel.Error.Unexpected(ModelErrorCodes.NotConfigured, "The parity suite has no document recogniser."));
    }
}
