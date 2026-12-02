using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Pipeline;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>
/// The canvases of test runs, kept for an hour by their definition hash: a test run's definition is no version and no
/// document's, so the definition source finds it here (<c>pipeline-test:{hash}</c>).
/// </summary>
internal sealed class PipelineTestCanvases(TimeProvider timeProvider)
{
    /// <summary>The prefix of a test run's definition.</summary>
    public const string Prefix = "pipeline-test:";

    private static readonly TimeSpan _lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (CanvasDocument Document, DateTimeOffset Until)> _documents = new(StringComparer.Ordinal);

    public string Add(CanvasDocument document)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var stale in _documents.Where(pair => pair.Value.Until < now).Select(pair => pair.Key).ToList())
        {
            _documents.TryRemove(stale, out _);
        }

        var hash = CanvasSerializer.DefinitionHash(document);
        _documents[hash] = (document, now + _lifetime);
        return hash;
    }

    public CanvasDocument? Find(string definitionId) =>
        definitionId.StartsWith(Prefix, StringComparison.Ordinal) && _documents.TryGetValue(definitionId[Prefix.Length..], out var found) ? found.Document : null;
}

/// <summary>One event of a test run: a stage beginning or ending, or the run's result.</summary>
/// <param name="Type"><c>stage.started</c>, <c>stage.completed</c>, <c>stage.failed</c> or <c>test.completed</c>.</param>
/// <param name="NodeId">The stage's node.</param>
/// <param name="Result">The run's result, on <c>test.completed</c>.</param>
internal sealed record PipelineTestEvent(string Type, string? NodeId, PipelineTestResultDto? Result = null);

/// <summary>
/// Runs a pipeline's draft or one of its versions on a sample file (FR-ING-031): the same workflow, with Begin given the
/// sample instead of a document and the Indexer a sink, so that nothing of a dataset is written. The stages' outputs are
/// read back from the stage results the run made, and every blob of the run (the sample, the results, the hand-off) is
/// removed when it ends.
/// </summary>
internal sealed class PipelineTestRuns(Pipelines pipelines, IWorkflowRunService runs, PipelineTestCanvases canvases, NodeCatalog catalog, IBlobStore blobs, IWorkspaceContext workspace, TimeProvider timeProvider)
{
    /// <summary>The largest sample a test run takes.</summary>
    public const long MaximumSampleBytes = 50L * 1024 * 1024;

    /// <summary>The most blocks and chunks a stage's output shows.</summary>
    public const int MaximumItems = 200;

    // The run's events a test passes on, by the name it gives them; and the events that end a run without its outputs.
    private static readonly FrozenDictionary<string, string> _stageEvents = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [RunEventTypes.NodeStarted] = "stage.started",
        [RunEventTypes.NodeCompleted] = "stage.completed",
        [RunEventTypes.NodeFailed] = "stage.failed",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _endings = new[] { RunEventTypes.RunFailed, RunEventTypes.RunCancelled, RunEventTypes.RunExpired }.ToFrozenSet(StringComparer.Ordinal);

    private readonly IdFactory _ids = new(timeProvider);

    /// <summary>Checks the pipeline and the sample, and stores the sample; the events of the run follow from <see cref="RunAsync"/>.</summary>
    public async Task<Result<PreparedTest>> PrepareAsync(Guid pipelineId, int? version, string? fileName, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (workspace.Current is not { } current)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A pipeline is tested in a workspace.");
        }

        if (await pipelines.FindAsync(pipelineId, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return Error.NotFound(PipelineErrors.NotFound, "There is no pipeline with this id in the workspace, or you cannot see it.");
        }

        var definition = pipeline.Draft;
        if (version is { } number)
        {
            if (await pipelines.VersionOfAsync(pipelineId, number, cancellationToken).ConfigureAwait(false) is not { } found)
            {
                return Pipelines.VersionNotFound(number);
            }

            definition = found.Definition;
        }

        var document = CanvasSerializer.Deserialize(definition);
        if (new CanvasValidator(catalog).Validate(document).Any(issue => issue.Severity == IssueSeverity.Error))
        {
            return Error.Unprocessable(PipelineErrors.ChecklistErrors, "The pipeline's checklist has errors; fix them before testing it.");
        }

        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255)
        {
            return new ValidationError([new("name", "Give the sample's file name, with its extension, in the query.")], PipelineErrors.SampleInvalid);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumSampleBytes)
            {
                return Error.Validation(PipelineErrors.SampleInvalid, $"A sample has at most {MaximumSampleBytes / (1024 * 1024)} MB.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        if (buffer.Length == 0)
        {
            return new ValidationError([new("body", "Send the sample file as the body.")], PipelineErrors.SampleInvalid);
        }

        var bytes = buffer.ToArray();
        var sample = DocumentId.New(_ids);
        var key = PipelineTestSample.SampleKey(current, sample, name);
        var mediaType = MediaTypeOf(name);
        using (var stored = new MemoryStream(bytes, writable: false))
        {
            await blobs.PutAsync(key, stored, new BlobPutOptions { ContentType = mediaType }, cancellationToken).ConfigureAwait(false);
        }

        return new PreparedTest(current, sample, document, JsonSerializer.SerializeToElement(new
        {
            test = new { document = sample.ToString(), source = key.ToString(), fileName = name, mediaType, sizeBytes = bytes.LongLength, contentHash = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
        }));
    }

    /// <summary>Runs a prepared test: each of its stages' events as it comes, then its result; its blobs are removed at the end.</summary>
    public async Task RunAsync(PreparedTest test, Func<PipelineTestEvent, Task> emit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(emit);
        var hash = canvases.Add(test.Canvas);
        var request = new RunRequest(test.Workspace, new WorkflowRef(PipelineTestCanvases.Prefix + hash, hash, RunKind.Pipeline), test.Input) { Run = RunId.New(_ids), Trigger = "test" };
        var failure = new StrongBox<string?>();
        try
        {
            await foreach (var runEvent in runs.StartAsync(request, cancellationToken).ConfigureAwait(false))
            {
                await OnEventAsync(runEvent, emit, failure).ConfigureAwait(false);
            }

            await emit(new PipelineTestEvent("test.completed", null, failure.Value is { } why
                ? new PipelineTestResultDto("failed", [], why)
                : await ResultAsync(test, cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
        }
        finally
        {
            await RemoveAsync(test, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // A stage's event is passed on; an event that ends the run without its outputs says why.
    private static Task OnEventAsync(RunEvent runEvent, Func<PipelineTestEvent, Task> emit, StrongBox<string?> failure)
    {
        if (_stageEvents.TryGetValue(runEvent.Type, out var name))
        {
            return emit(new PipelineTestEvent(name, runEvent.NodeId));
        }

        if (_endings.Contains(runEvent.Type))
        {
            failure.Value = FailureOf(runEvent.Data);
        }

        return Task.CompletedTask;
    }

    // The outputs of the stages, read from the stage results the hand-off names.
    private async Task<PipelineTestResultDto> ResultAsync(PreparedTest test, CancellationToken cancellationToken)
    {
        var key = PipelineTestSample.HandoffKey(test.Workspace, test.Sample);
        if (await blobs.HeadAsync(key, cancellationToken).ConfigureAwait(false) is null)
        {
            return new PipelineTestResultDto("failed", [], "The pipeline ended before its Indexer.");
        }

        StageHandoff handoff;
        await using (var stream = await blobs.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false))
        {
            handoff = (await JsonSerializer.DeserializeAsync<StageHandoff>(stream, PipelineTestSample.Json, cancellationToken).ConfigureAwait(false))!;
        }

        var store = new StageResultStore(blobs);
        var stages = new List<PipelineTestStageDto>();
        string NodeOf(Func<string, bool> type) => test.Canvas.Nodes.FirstOrDefault(node => type(node.Type))?.Id ?? string.Empty;
        if (handoff.Parsed is { } parsedKey)
        {
            var parsed = ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(await store.ReadAsync(BlobKey.Parse(parsedKey), handoff.ParsedHash, cancellationToken).ConfigureAwait(false)));
            stages.Add(new PipelineTestStageDto(NodeOf(type => type == PipelineNodeTypes.Parser), "parser", JsonSerializer.SerializeToElement(new
            {
                pages = parsed.Info.PageCount,
                blockCount = parsed.Blocks.Count,
                blocks = parsed.Blocks.Take(MaximumItems).Select(block => new { kind = KindOf(block), text = TextOf(block) }),
                images = parsed.Images.Count,
                warnings = parsed.Warnings.Select(warning => warning.Message),
            }, PipelineTestSample.Json)));
        }

        var chunked = handoff.Unenriched ?? handoff.Chunks;
        if (chunked is not null)
        {
            var chunks = ChunkerNodeFactory.ReadChunks(await store.ReadAsync(BlobKey.Parse(chunked), handoff.Unenriched is null ? handoff.ChunksHash : null, cancellationToken).ConfigureAwait(false)).ToList();
            stages.Add(new PipelineTestStageDto(NodeOf(PipelineNodeTypes.Chunkers.Contains), "chunker", JsonSerializer.SerializeToElement(new
            {
                chunkCount = chunks.Count,
                tokens = chunks.Sum(chunk => (long)chunk.TokenCount),
                chunks = chunks.Take(MaximumItems).Select(chunk => new { id = chunk.Id, kind = chunk.Kind.ToString(), text = chunk.Text, tokens = chunk.TokenCount, headingPath = chunk.HeadingPath }),
            }, PipelineTestSample.Json)));
        }

        var enriched = new List<Chunk>();
        if (handoff.Unenriched is not null && handoff.Chunks is { } enrichedKey)
        {
            enriched = [.. ChunkerNodeFactory.ReadChunks(await store.ReadAsync(BlobKey.Parse(enrichedKey), handoff.ChunksHash, cancellationToken).ConfigureAwait(false))];
            stages.Add(new PipelineTestStageDto(NodeOf(type => type == PipelineNodeTypes.Transformer), "transformer", JsonSerializer.SerializeToElement(new
            {
                chunks = enriched.Take(MaximumItems).Select(chunk => new { id = chunk.Id, fields = chunk.Fields }),
                warnings = handoff.Warnings.Select(warning => warning.Message),
            }, PipelineTestSample.Json)));
        }

        stages.Add(new PipelineTestStageDto(NodeOf(type => type == PipelineNodeTypes.Indexer), "indexer", JsonSerializer.SerializeToElement(new
        {
            indexed = false,
            records = handoff.Counters.Chunks,
            pages = handoff.Counters.Pages,
            blocks = handoff.Counters.Blocks,
        }, PipelineTestSample.Json)));
        return new PipelineTestResultDto("succeeded", stages, null);
    }

    // Every blob of the run: the stage results and images under the sample's document id, the sample and the hand-off.
    private async Task RemoveAsync(PreparedTest test, CancellationToken cancellationToken)
    {
        var results = await blobs.ListAsync(BlobPrefix.ForDocument(test.Workspace, test.Sample), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        var temporary = await blobs.ListAsync(BlobPrefix.Temporary(test.Workspace), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        var prefix = "/" + PipelineTestSample.Prefix(test.Sample);
        foreach (var key in results.Select(blob => blob.Key).Concat(temporary.Where(blob => blob.Key.Value.Contains(prefix, StringComparison.Ordinal)).Select(blob => blob.Key)))
        {
            await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What a run's failure event says: its detail, or its title.</summary>
    internal static string FailureOf(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String ? detail.GetString()!
        : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString()!
        : "The test run failed.";

    internal static string KindOf(Block block) => block switch
    {
        HeadingBlock => "heading",
        ParagraphBlock => "paragraph",
        ListItemBlock => "list_item",
        TableBlock => "table",
        FigureBlock => "figure",
        _ => "other",
    };

    internal static string? TextOf(Block block) => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        ListItemBlock item => item.Text,
        TableBlock table => table.Caption ?? table.Html,
        FigureBlock figure => figure.Caption ?? figure.Description,
        _ => null,
    };

    private static readonly Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider _mediaTypes = new();

    internal static string MediaTypeOf(string fileName) => _mediaTypes.TryGetContentType(fileName, out var type) ? type : "application/octet-stream";
}

/// <summary>A test run ready to start: its workspace, its sample's document id, its canvas and its input.</summary>
internal sealed record PreparedTest(WorkspaceId Workspace, DocumentId Sample, CanvasDocument Canvas, JsonElement Input);
