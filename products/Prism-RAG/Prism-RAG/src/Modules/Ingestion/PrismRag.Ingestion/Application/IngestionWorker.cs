using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Messaging;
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

/// <summary>Where the stages of a configuration come from: the built-in stages of its template.</summary>
internal interface IPipelineCatalog
{
    /// <summary>The reference of the pipeline a configuration runs, as the ingestion log shows it.</summary>
    string RefFor(EffectiveConfiguration configuration);

    /// <summary>The stages of the configuration, with their settings, or null when there are none.</summary>
    IReadOnlyList<PlannedStage>? Plan(EffectiveConfiguration configuration);
}

/// <summary>The built-in stages, the same for every template (<see cref="BuiltInStagePlan"/>), until C4.4's ingestion templates.</summary>
internal sealed class BuiltInPipelineCatalog : IPipelineCatalog
{
    public const string Prefix = "builtin:";

    public string RefFor(EffectiveConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Prefix + configuration.Mode.Template;
    }

    public IReadOnlyList<PlannedStage>? Plan(EffectiveConfiguration configuration) => BuiltInStagePlan.Of(configuration);
}

/// <summary>
/// Runs one ingestion run (design document 05, section 2.3; L05, section 2): in the run's workspace, it loads the run and
/// its document, works out the effective configuration and its stages, runs them with the stage runner in this process,
/// records their progress and messages, stops them when a cancel is asked for, and settles the run. A run whose previous
/// worker was lost starts again, and every stage whose result is stored finds it. A failure that may pass is retried by
/// the job's retry policy; any other fails the run.
/// </summary>
internal sealed class IngestionJobHandler(
    IngestionRecorder recorder,
    IDocumentLifecycle documents,
    IPipelineCatalog pipelines,
    CancellationRegistry cancellations,
    TimeProvider clock,
    StageRunner stageRunner,
    IngestionStageRegistry stageRegistry,
    IHostApplicationLifetime? lifetime = null) : IJobHandler<IngestionJob>
{
    /// <summary>The longest a handler waits, once its host is stopping, for its worker to stop too.</summary>
    internal static readonly TimeSpan ShutdownWindow = TimeSpan.FromSeconds(30);

    private readonly IdFactory _ids = new(clock);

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
        if (pipelines.Plan(configuration) is not { } plan || !stageRegistry.Covers(plan))
        {
            var reason = $"There are no stages for the template '{configuration.Mode.Template}'.";
            run.Begin(RunId.New(_ids), pipelineRef, configuration.ConfigHash, now);
            run.Fail(reason, now);
            recorder.Log(run, "error", run.Stage, reason, now);
            await recorder.SaveAsync(run, DocumentIngestionStatus.Failed, cancellationToken).ConfigureAwait(false);
            return JobOutcome.Completed;
        }

        return await RunStagesAsync(run, plan, pipelineRef, configuration, context, cancellationToken).ConfigureAwait(false);
    }

    // Runs the stages with the stage runner, and settles the run.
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

        // The host is stopping, or the lease was lost (design 07, section 9): the run is left running for the next worker,
        // which starts it again; the handler waits for the worker's stop, so that the job goes back without using an attempt.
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

    // What the stage runner tells, written to the run's stages and log.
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
}
