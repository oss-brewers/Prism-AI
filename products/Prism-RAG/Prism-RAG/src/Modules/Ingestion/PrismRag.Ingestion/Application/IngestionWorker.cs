using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Messaging;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>The job of one ingestion run; its envelope names the run, whose record holds the rest.</summary>
internal sealed record IngestionJob(WorkspaceId Workspace, Guid Run) : IJobPayload<IngestionJob>
{
    /// <summary>The queue the workers with the <c>ingestion</c> role serve.</summary>
    public const string Queue = "ingestion";

    private const string RunKey = "run";

    public static string JobType => "ingestion.run";

    public static IngestionJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new IngestionJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing[RunKey]));
    }

    /// <summary>The envelope, with the workspace as the key capacity is shared by, so that no workspace starves another (FR-ING-014).</summary>
    public static JobEnvelope Envelope(WorkspaceId workspace, Guid run, IdFactory ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = Queue,
            JobType = JobType,
            Workspace = workspace,
            FairShareKey = workspace.ToString(),
            Routing = new Dictionary<string, string> { [RunKey] = run.ToString("D") },
        };
    }
}

/// <summary>Where the pipeline of a configuration comes from: the built-in pipeline of its template.</summary>
internal interface IPipelineCatalog
{
    /// <summary>The reference of the pipeline a configuration runs, as the ingestion log shows it.</summary>
    string RefFor(EffectiveConfiguration configuration);

    /// <summary>The canvas of the configuration's pipeline, with its nodes' settings, or null when there is none.</summary>
    CanvasDocument? Resolve(EffectiveConfiguration configuration);
}

/// <summary>
/// The built-in pipelines, one per template (design document 05, section 3), with their nodes' settings filled from the
/// dataset's parsing mode by <see cref="Pipeline.BuiltInPipelineResolver"/>; pinned pipeline versions come with Phase 6.
/// </summary>
internal sealed class BuiltInPipelineCatalog : IPipelineCatalog
{
    public const string Prefix = "builtin:";

    /// <summary>The prefix of the reference of a custom pipeline's version.</summary>
    public const string CustomPrefix = "pipeline:";

    public string RefFor(EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.Mode.PipelineVersionId is { } version ? CustomPrefix + version.ToString("D") : Prefix + configuration.Mode.Template;
    }

    public CanvasDocument? Resolve(EffectiveConfiguration configuration) => Pipeline.BuiltInPipelineResolver.Resolve(configuration);
}

/// <summary>
/// Gives the run service the canvas of a pipeline run: its definition is named by its ingestion run
/// (<c>ingestion:&lt;run&gt;</c>), whose document's configuration gives the pipeline again on any replica, after a
/// restart too.
/// </summary>
internal sealed class PipelineDefinitionSource(IPipelineCatalog catalog, IServiceScopeFactory scopes, PipelineTestCanvases tests) : IRunDefinitionSource
{
    public const string Prefix = "ingestion:";

    public RunKind Kind => RunKind.Pipeline;

    /// <summary>The definition of an ingestion run's pipeline.</summary>
    public static string DefinitionOf(Guid run) => Prefix + run.ToString("D");

    public async ValueTask<CanvasDocument?> FindAsync(WorkflowRef workflow, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (tests.Find(workflow.DefinitionId) is { } test)
        {
            return test;
        }

        if (!workflow.DefinitionId.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParse(workflow.DefinitionId.AsSpan(Prefix.Length), out var id))
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        var document = await scope.ServiceProvider.GetRequiredService<IngestionDbContext>().Runs.AsNoTracking()
            .Where(run => run.Id == id).Select(run => (DocumentId?)run.DocumentId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var found = document is { } named ? await scope.ServiceProvider.GetRequiredService<IDocumentLifecycle>().FindAsync(named, cancellationToken).ConfigureAwait(false) : null;
        if (found is null)
        {
            return null;
        }

        return await ResolveAsync(catalog, scope.ServiceProvider.GetRequiredService<IngestionDbContext>(), EffectiveConfiguration.From(found.ParsingMode), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The canvas of a configuration: the version of a custom pipeline it pins, whatever was published after it, or the
    /// catalogue's pipeline of its template. The worker and this source resolve it alike, so that the hash a run starts
    /// with is the hash of the canvas found again.
    /// </summary>
    public static async Task<CanvasDocument?> ResolveAsync(IPipelineCatalog catalog, IngestionDbContext context, EffectiveConfiguration configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.Mode.PipelineVersionId is not { } version)
        {
            return catalog.Resolve(configuration);
        }

        var definition = await context.PipelineVersions.AsNoTracking()
            .Where(candidate => candidate.Id == version).Select(candidate => candidate.Definition).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return definition is null ? null : Pipeline.BuiltInPipelineResolver.Custom(CanvasSerializer.Deserialize(definition), configuration);
    }
}
/// <summary>
/// Turns the public events of a pipeline's workflow run into the run's stages, progress and messages (design document 05,
/// section 2.3, step 5). A stage is named by the type of its node; the progress is the share of the pipeline's nodes that
/// finished and never goes back. A message says what happened and never carries the document's content.
/// </summary>
internal static class IngestionEventProjector
{
    /// <summary>Applies one event; true when the run changed in a way its watchers should see.</summary>
    public static bool Apply(IngestionRun run, RunEvent runEvent, int totalStages, IngestionRecorder? log, IReadOnlyDictionary<string, string>? stagesByNode = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(runEvent);
        var stage = runEvent.NodeId is { } node && stagesByNode?.GetValueOrDefault(node) is { } known ? known : StageOf(runEvent);
        switch (runEvent.Type)
        {
            case RunEventTypes.NodeStarted when stage is not null:
                run.StageStarted(stage, runEvent.At);
                log?.Log(run, "info", stage, $"{Title(stage)} started.", runEvent.At);
                return true;
            case RunEventTypes.NodeCompleted when stage is not null:
                var duration = Number(runEvent.Data, "durationMs");
                run.StageCompleted(stage, duration, totalStages, runEvent.At);
                log?.Log(run, "info", stage, $"{Title(stage)} finished in {duration} ms.", runEvent.At);
                return true;
            case RunEventTypes.NodeFailed when stage is not null:
                var error = Text(runEvent.Data, "message") ?? "The stage failed.";
                run.StageFailed(stage, error, Number(runEvent.Data, "durationMs"), runEvent.At);
                log?.Log(run, "error", stage, $"{Title(stage)} failed: {error}", runEvent.At);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The stage of every node of a pipeline, by node id.</summary>
    public static IReadOnlyDictionary<string, string> StagesOf(CanvasDocument? canvas) =>
        canvas is null ? new Dictionary<string, string>() : canvas.Nodes.ToDictionary(node => node.Id, node => IngestionStages.Of(node.Type), StringComparer.Ordinal);

    /// <summary>The stage an event concerns, from the type part of its node's executor id.</summary>
    public static string? StageOf(RunEvent runEvent)
    {
        ArgumentNullException.ThrowIfNull(runEvent);
        var executor = Text(runEvent.Data, "executorId");
        var separator = executor?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        return separator > 0 ? IngestionStages.Of(executor![..separator]) : null;
    }

    private static string Title(string stage) => stage.Length == 0 ? stage : char.ToUpperInvariant(stage[0]) + stage[1..];

    private static string? Text(JsonElement data, string property) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Number(JsonElement data, string property) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;
}

/// <summary>
/// Runs one ingestion run (design document 05, section 2.3): in the run's workspace, it loads the run and its document,
/// works out the effective configuration and the pipeline, runs the pipeline's workflow through the run service in this
/// process, turns its events into stages, progress and messages, stops it when a cancel is asked for, and settles the
/// run. A run whose previous worker was lost goes on with its workflow run, which the host carries on from its last
/// checkpoint. A failure that may pass is retried by the job's retry policy; any other fails the run.
/// </summary>
internal sealed class IngestionJobHandler(
    IngestionRecorder recorder,
    IDocumentLifecycle documents,
    IPipelineCatalog pipelines,
    IWorkflowRunService runs,
    CancellationRegistry cancellations,
    TimeProvider clock,
    StageRunner stageRunner,
    IngestionStageRegistry stageRegistry,
    IngestionEngineOptions engine,
    IHostApplicationLifetime? lifetime = null) : IJobHandler<IngestionJob>
{
    /// <summary>The longest a handler waits, once its host is stopping, for its worker to stop too.</summary>
    internal static readonly TimeSpan ShutdownWindow = TimeSpan.FromSeconds(30);

    private readonly IdFactory _ids = new(clock);
    private RunEvent? _lastFailure;

    private IngestionDbContext Context => recorder.Context;

    public async Task<JobOutcome> HandleAsync(IngestionJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        var run = await Context.Runs.Include(candidate => candidate.Stages).FirstOrDefaultAsync(candidate => candidate.Id == payload.Run, cancellationToken).ConfigureAwait(false);
        if (run is null || run.IsTerminal)
        {
            return JobOutcome.Completed;
        }

        var now = clock.GetUtcNow();
        var document = await documents.FindAsync(run.DocumentId, cancellationToken).ConfigureAwait(false);
        if (run.CancelRequested || document is null)
        {
            run.RequestCancel(now);
            run.Cancel(now);
            recorder.Log(run, "info", run.Stage, document is null ? "The document was deleted." : "Cancelled before it began.", now);
            await recorder.SaveAsync(run, document is null ? null : DocumentIngestionStatus.Cancelled, cancellationToken).ConfigureAwait(false);
            return JobOutcome.Cancelled;
        }

        var configuration = EffectiveConfiguration.From(document.ParsingMode);
        var pipelineRef = pipelines.RefFor(configuration);
        var canvas = await PipelineDefinitionSource.ResolveAsync(pipelines, Context, configuration, cancellationToken).ConfigureAwait(false);
        var totalStages = canvas?.Nodes.Count ?? 1;
        var stages = IngestionEventProjector.StagesOf(canvas);
        // A built-in pipeline runs on the stage runner (C1.4) unless the engine is "workflow"; a custom canvas pipeline
        // keeps running on the workflow engine until C4.4.
        if (engine.Engine == IngestionEngineOptions.Stages && configuration.Mode.PipelineVersionId is null && canvas is not null
            && StageOrder.Of(canvas) is { } plan && stageRegistry.Covers(plan))
        {
            return await RunStagesAsync(run, plan, pipelineRef, configuration, context, cancellationToken).ConfigureAwait(false);
        }

        var workflow = new WorkflowRef(PipelineDefinitionSource.DefinitionOf(run.Id), canvas is null ? "none" : CanvasSerializer.DefinitionHash(canvas), RunKind.Pipeline);

        // A run that was running when its worker was lost goes on with its workflow run.
        var events = run is { Status: IngestionRunStatus.Running, WorkflowRunId: { } previous } ? runs.ObserveAsync(previous, 0, cancellationToken) : null;
        var outcome = events is null ? null : await FollowAsync(run, previous: run.WorkflowRunId!.Value, events, totalStages, stages, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            var workflowRun = RunId.New(_ids);
            if (run.Status == IngestionRunStatus.Running)
            {
                run.Requeue();
            }

            run.Begin(workflowRun, pipelineRef, configuration.ConfigHash, clock.GetUtcNow());
            recorder.Log(run, "info", null, $"Started, attempt {run.Attempt}.", clock.GetUtcNow());
            await recorder.SaveAsync(run, DocumentIngestionStatus.Running, cancellationToken).ConfigureAwait(false);
            var input = JsonSerializer.SerializeToElement(new { ingestionRun = run.Id, document = run.DocumentId, dataset = run.DatasetId, generation = run.TargetGeneration, configHash = run.ConfigHash, trigger = run.Trigger });
            var request = new RunRequest(run.WorkspaceId, workflow, input) { Run = workflowRun, Trigger = "ingestion" };
            outcome = await FollowAsync(run, workflowRun, runs.StartAsync(request, cancellationToken), totalStages, stages, cancellationToken).ConfigureAwait(false);
        }

        // The host is stopping, or the lease was lost (design 07, section 9): the workflow run came to rest at a
        // checkpoint, not at its end. The run is left running, and the worker that takes the job next carries its
        // workflow run on, as after a lost worker (found by the upgrade test of WP-9.12, which failed such a run). The
        // workflow host may stop before the job worker does; the handler then waits for the worker's stop, so that the
        // job goes back without using an attempt.
        var stopping = lifetime?.ApplicationStopping.IsCancellationRequested == true;
        if ((cancellationToken.IsCancellationRequested || stopping) && outcome?.Type != RunEventTypes.RunCompleted)
        {
            await Task.Delay(ShutdownWindow, clock, cancellationToken).ConfigureAwait(false);
            return JobOutcome.Retry("The host stopped while the run was in progress; the next worker carries it on.");
        }

        return await SettleAsync(run, outcome, context, cancellationToken).ConfigureAwait(false);
    }

    // Runs the stages of a built-in pipeline with the stage runner, and settles the run as the workflow engine's would be.
    // A run that a lost worker held starts again: every stage whose result is stored finds it, so no model call repeats.
    private async Task<JobOutcome> RunStagesAsync(IngestionRun run, IReadOnlyList<PlannedStage> plan, string pipelineRef, EffectiveConfiguration configuration, JobContext context, CancellationToken cancellationToken)
    {
        if (run.Status == IngestionRunStatus.Running)
        {
            run.Requeue();
        }

        // The run keeps an id in workflow_run_id until C3.6 drops the column; no workflow run has it.
        run.Begin(RunId.New(_ids), pipelineRef, configuration.ConfigHash, clock.GetUtcNow());
        recorder.Log(run, "info", null, $"Started, attempt {run.Attempt}.", clock.GetUtcNow());
        await recorder.SaveAsync(run, DocumentIngestionStatus.Running, cancellationToken).ConfigureAwait(false);
        var input = JsonSerializer.SerializeToElement(new { ingestionRun = run.Id, document = run.DocumentId, dataset = run.DatasetId, generation = run.TargetGeneration, configHash = run.ConfigHash, trigger = run.Trigger });

        StageRunResult result;
        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        using (var watching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            var watcher = cancellations.WatchAsync(run.Id, run.WorkspaceId, () => cancel.CancelAsync(), watching.Token);
            try
            {
                result = await stageRunner.RunAsync(plan, input, new RunObserver(run, recorder, clock, plan.Count), cancel.Token).ConfigureAwait(false);
            }
            finally
            {
                await watching.CancelAsync().ConfigureAwait(false);
                await watcher.ConfigureAwait(false);
            }
        }

        // The host is stopping, or the lease was lost: the run is left running for the next worker, as on the workflow engine.
        var stopping = lifetime?.ApplicationStopping.IsCancellationRequested == true;
        if ((cancellationToken.IsCancellationRequested || stopping) && result.End != StageRunEnd.Succeeded)
        {
            await Task.Delay(ShutdownWindow, clock, cancellationToken).ConfigureAwait(false);
            return JobOutcome.Retry("The host stopped while the run was in progress; the next worker carries it on.");
        }

        var now = clock.GetUtcNow();
        var detail = result.Message ?? "The run failed.";
        var transient = result.End == StageRunEnd.Transient && !context.IsLastAttempt;
        if (!transient)
        {
            StageTelemetry.RunEnded(result.End switch { StageRunEnd.Succeeded => "succeeded", StageRunEnd.Cancelled => "cancelled", _ => "failed" }, now - (run.StartedAt ?? now));
        }

        switch (result.End)
        {
            case StageRunEnd.Succeeded:
                run.Succeed(now);
                recorder.Log(run, "info", null, "Succeeded.", now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Succeeded, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Completed;
            case StageRunEnd.Cancelled:
                run.RequestCancel(now);
                run.Cancel(now);
                recorder.Log(run, "info", run.Stage, "Cancelled.", now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Cancelled, CancellationToken.None).ConfigureAwait(false);
                return JobOutcome.Cancelled;
            case StageRunEnd.Transient when !context.IsLastAttempt:
                run.Requeue();
                recorder.Log(run, "warning", run.Stage, $"Failed for a reason that may pass; it is tried again: {detail}", now);
                await recorder.SaveAsync(run, null, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Retry(detail);
            default:
                run.Fail(detail, now);
                recorder.Log(run, "error", run.Stage, $"Failed: {detail}", now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Failed, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Completed;
        }
    }

    // What the stage runner tells, written to the run's stages and log as the workflow engine's events are.
    private sealed class RunObserver(IngestionRun run, IngestionRecorder recorder, TimeProvider clock, int totalStages) : IStageObserver
    {
        public async ValueTask StartedAsync(PlannedStage stage, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            run.StageStarted(stage.Stage, now);
            recorder.Log(run, "info", stage.Stage, $"{Title(stage.Stage)} started.", now);
            await recorder.SaveAsync(run, null, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask CompletedAsync(PlannedStage stage, StageOutcome outcome, long durationMs, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            run.StageCompleted(stage.Stage, durationMs, totalStages, now, outcome.Key, outcome.Reused);
            recorder.Log(run, "info", stage.Stage, outcome.Reused ? $"{Title(stage.Stage)} skipped: its result was stored." : $"{Title(stage.Stage)} finished in {durationMs} ms.", now);
            await recorder.SaveAsync(run, null, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask FailedAsync(PlannedStage stage, string message, long durationMs, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            run.StageFailed(stage.Stage, message, durationMs, now);
            recorder.Log(run, "error", stage.Stage, $"{Title(stage.Stage)} failed: {message}", now);
            await recorder.SaveAsync(run, null, cancellationToken).ConfigureAwait(false);
        }

        private static string Title(string stage) => stage.Length == 0 ? stage : char.ToUpperInvariant(stage[0]) + stage[1..];
    }

    // Follows a workflow run to its end, projecting its events; the last event, or null when the run gave none.
    private async Task<RunEvent?> FollowAsync(IngestionRun run, RunId previous, IAsyncEnumerable<RunEvent> events, int totalStages, IReadOnlyDictionary<string, string> stages, CancellationToken cancellationToken)
    {
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watcher = cancellations.WatchAsync(run.Id, run.WorkspaceId, () => runs.CancelAsync(previous, CancellationToken.None), watching.Token);
        RunEvent? last = null;
        try
        {
            await foreach (var runEvent in events.ConfigureAwait(false))
            {
                last = runEvent;
                if (runEvent.Type == RunEventTypes.NodeFailed)
                {
                    _lastFailure = runEvent;
                }

                if (IngestionEventProjector.Apply(run, runEvent, totalStages, recorder, stages))
                {
                    await recorder.SaveAsync(run, null, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await watching.CancelAsync().ConfigureAwait(false);
            await watcher.ConfigureAwait(false);
        }

        return last;
    }

    private async Task<JobOutcome> SettleAsync(IngestionRun run, RunEvent? last, JobContext context, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        switch (last?.Type)
        {
            case RunEventTypes.RunCompleted:
                run.Succeed(now);
                recorder.Log(run, "info", null, "Succeeded.", now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Succeeded, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Completed;
            case RunEventTypes.RunCancelled:
                run.RequestCancel(now);
                run.Cancel(now);
                recorder.Log(run, "info", run.Stage, "Cancelled.", now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Cancelled, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Cancelled;
            case RunEventTypes.RunFailed:
                // The node that failed says why, and whether the reason may pass; the run's own failure may not.
                var source = _lastFailure ?? last;
                var code = source.Data.TryGetProperty("code", out var found) ? found.GetString() : null;
                var detail = (_lastFailure is not null && _lastFailure.Data.TryGetProperty("message", out var message) ? message.GetString() : null)
                    ?? (last.Data.TryGetProperty("detail", out var text) ? text.GetString() : null)
                    ?? "The run failed.";
                if (code == RunLimits.TransientFailureCode && !context.IsLastAttempt)
                {
                    run.Requeue();
                    recorder.Log(run, "warning", run.Stage, $"Failed for a reason that may pass; it is tried again: {detail}", now);
                    await recorder.SaveAsync(run, null, cancellationToken).ConfigureAwait(false);
                    return JobOutcome.Retry(detail);
                }

                run.Fail(detail, now);
                recorder.Log(run, "error", run.Stage, $"Failed: {detail}", now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Failed, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Completed;
            default:
                var reason = last is null ? "The workflow run gave no events." : $"The pipeline came to rest without ending ({last.Type}).";
                run.Fail(reason, now);
                recorder.Log(run, "error", run.Stage, reason, now);
                await recorder.SaveAsync(run, DocumentIngestionStatus.Failed, cancellationToken).ConfigureAwait(false);
                return JobOutcome.Completed;
        }
    }
}
