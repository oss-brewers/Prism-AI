using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Ingestion.Application;

/// <summary>
/// Tests an ingestion template (L04, section 8; FR-ING-031): the stage runner runs the template's stages on the sample,
/// stored under a document identifier no dataset has, and the Indexer is a sink. The stage results are read back for the
/// answer and every blob of the test is removed before it returns, so nothing of a dataset, the index or the document
/// table is touched and nothing is left behind.
/// </summary>
internal sealed class IngestionTrial(StageRunner runner, IIngestionTemplateModes modes, IBlobStore blobs) : ITemplateTrialRunner
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public TemplateKind Kind => TemplateKind.Ingestion;

    public async Task<Result<TemplateTestResponse>> RunAsync(TemplateTrial trial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var file = TemplateTestFile.Of(trial.Sample);
        if (file.IsFailure)
        {
            return file.Error;
        }

        if (WorkspaceScope.CurrentWorkspace is not { } workspace)
        {
            return Error.Forbidden(TemplateTestErrorCodes.Invalid, "A test runs in a tenant.");
        }

        var (mode, extractions) = modes.Of(trial.Template.Document);
        if (BuiltInStagePlan.Of(EffectiveConfiguration.From(mode) with { Extractions = extractions }) is not { } plan)
        {
            return Error.Unprocessable(TemplateTestErrorCodes.Invalid, $"The template's chunker, '{mode.Template}', is not one the stage runner runs.");
        }

        if (trial.StopAfter is { } last)
        {
            var at = plan.ToList().FindIndex(stage => stage.Stage == last);
            if (at < 0)
            {
                return Error.Validation(TemplateTestErrorCodes.Invalid, $"'{last}' is not a stage of the template; its stages are {string.Join(", ", plan.Select(stage => stage.Stage))}.");
            }

            plan = [.. plan.Take(at + 1)];
        }

        var document = DocumentId.New();
        var fileName = SafeName(file.Value.FileName);
        var sample = PipelineTestSample.SampleKey(workspace, document, fileName);
        var observer = new Observer();
        try
        {
            using (var content = new MemoryStream(file.Value.Content.ToArray()))
            {
                await blobs.PutAsync(sample, content, new BlobPutOptions { ContentType = file.Value.MediaType }, cancellationToken).ConfigureAwait(false);
            }

            var input = JsonSerializer.SerializeToElement(new
            {
                test = new
                {
                    document = document.ToString(),
                    source = sample.ToString(),
                    fileName,
                    mediaType = file.Value.MediaType,
                    sizeBytes = file.Value.Content.Length,
                    contentHash = Convert.ToHexStringLower(SHA256.HashData(file.Value.Content.Span)),
                },
            });
            await runner.RunAsync(plan, input, observer, cancellationToken).ConfigureAwait(false);
            var stages = await StagesAsync(observer, trial.Include, cancellationToken).ConfigureAwait(false);
            return new TemplateTestResponse(trial.Template.Name, "sha256:" + trial.Template.Identity, stages, new TemplateTestUsage(0, 0));
        }
        finally
        {
            await RemoveAsync(workspace, document, sample).ConfigureAwait(false);
        }
    }

    // The answer's stages: each as the observer saw it, with what it counted and newly warned of, and the results asked for
    // on the stage that made them.
    private async Task<List<TemplateTestStage>> StagesAsync(Observer observer, IReadOnlySet<string> include, CancellationToken cancellationToken)
    {
        var stages = new List<TemplateTestStage>();
        var warned = 0;
        StageHandoff? previous = null;
        foreach (var seen in observer.Seen)
        {
            if (seen.Handoff is not { } handoff)
            {
                stages.Add(new TemplateTestStage(seen.Stage, "failed", seen.DurationMs) { Message = seen.Message });
                continue;
            }

            var counters = new Dictionary<string, long>(StringComparer.Ordinal);
            if (handoff.Counters.Pages > 0)
            {
                counters["pages"] = handoff.Counters.Pages;
            }

            if (handoff.Counters.Blocks > 0)
            {
                counters["blocks"] = handoff.Counters.Blocks;
            }

            if (handoff.Counters.Chunks > 0)
            {
                counters["chunks"] = handoff.Counters.Chunks;
            }

            JsonObject? result = null;
            var truncated = false;
            if (include.Contains(TemplateTestIncludes.Blocks) && handoff.Parsed is { } parsed && parsed != previous?.Parsed)
            {
                var blocks = await BlocksAsync(parsed, handoff.ParsedHash, cancellationToken).ConfigureAwait(false);
                result = new JsonObject { ["blocks"] = new JsonArray([.. blocks.Take(TemplateTestLimits.Items)]) };
                truncated = blocks.Count > TemplateTestLimits.Items;
            }

            if (include.Contains(TemplateTestIncludes.Chunks) && handoff.Chunks is { } chunks && chunks != previous?.Chunks)
            {
                var read = ChunkStage.ReadChunks(await new StageResultStore(blobs).ReadAsync(BlobKey.Parse(chunks), handoff.ChunksHash, cancellationToken).ConfigureAwait(false)).ToList();
                result ??= [];
                result["chunks"] = new JsonArray([.. read.Take(TemplateTestLimits.Items).Select(chunk => (JsonNode?)new JsonObject
                {
                    ["id"] = chunk.Id,
                    ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(chunk.Kind.ToString()),
                    ["text"] = TemplateTestLimits.Cut(chunk.Text),
                    ["pages"] = new JsonArray([.. chunk.Pages.Select(page => (JsonNode?)JsonValue.Create(page))]),
                    ["headingPath"] = new JsonArray([.. chunk.HeadingPath.Select(heading => (JsonNode?)JsonValue.Create(heading))]),
                })]);
                truncated |= read.Count > TemplateTestLimits.Items;
            }

            stages.Add(new TemplateTestStage(seen.Stage, "succeeded", seen.DurationMs)
            {
                Counters = counters,
                Warnings = [.. handoff.Warnings.Skip(warned).Select(warning => new TemplateTestWarning(warning.Code, warning.Message))],
                Result = result is null ? null : JsonSerializer.SerializeToElement(result, _json),
                Truncated = truncated,
            });
            warned = handoff.Warnings.Count;
            previous = handoff;
        }

        return stages;
    }

    // The parsed document's blocks, each with its text cut; none when the result holds no list of blocks.
    private async Task<List<JsonNode?>> BlocksAsync(string parsed, string? hash, CancellationToken cancellationToken)
    {
        var content = await new StageResultStore(blobs).ReadAsync(BlobKey.Parse(parsed), hash, cancellationToken).ConfigureAwait(false);
        if (JsonNode.Parse(content) is not JsonObject root || root["blocks"] is not JsonArray blocks)
        {
            return [];
        }

        return [.. blocks.Select(block =>
        {
            var copy = block?.DeepClone();
            if (copy is JsonObject item && item["text"] is JsonValue text && text.TryGetValue<string>(out var value))
            {
                item["text"] = TemplateTestLimits.Cut(value);
            }

            return copy;
        })];
    }

    // Removes the sample, the sink's hand-off and every stage result under the test's document.
    private async Task RemoveAsync(WorkspaceId workspace, DocumentId document, BlobKey sample)
    {
        await blobs.DeleteAsync(sample, CancellationToken.None).ConfigureAwait(false);
        await blobs.DeleteAsync(PipelineTestSample.HandoffKey(workspace, document), CancellationToken.None).ConfigureAwait(false);
        var results = new List<BlobKey>();
        await foreach (var blob in blobs.ListAsync(BlobPrefix.ForDocument(workspace, document), CancellationToken.None).ConfigureAwait(false))
        {
            results.Add(blob.Key);
        }

        foreach (var key in results)
        {
            await blobs.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static string SafeName(string fileName)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        var safe = new string([.. name.Select(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' ? character : '_')]);
        return safe.Length == 0 ? "sample" : safe.Length > 100 ? safe[^100..] : safe;
    }

    // What the runner told of each stage, in order.
    private sealed class Observer : IStageObserver
    {
        public List<(string Stage, long DurationMs, StageHandoff? Handoff, string? Message)> Seen { get; } = [];

        public ValueTask StartedAsync(PlannedStage stage, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask CompletedAsync(PlannedStage stage, StageOutcome outcome, long durationMs, CancellationToken cancellationToken)
        {
            Seen.Add((stage.Stage, durationMs, outcome.Handoff, null));
            return ValueTask.CompletedTask;
        }

        public ValueTask FailedAsync(PlannedStage stage, string message, long durationMs, CancellationToken cancellationToken)
        {
            Seen.Add((stage.Stage, durationMs, null, message));
            return ValueTask.CompletedTask;
        }
    }
}
