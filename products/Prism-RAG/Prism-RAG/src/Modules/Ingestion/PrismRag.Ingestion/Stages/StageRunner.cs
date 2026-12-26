using PrismRag.Ingestion.Pipeline;
using System.Text.Json;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Ingestion.Stages;

/// <summary>How a run of stages ended.</summary>
internal enum StageRunEnd
{
    /// <summary>Every stage ran.</summary>
    Succeeded,

    /// <summary>A stage failed for a reason that will not pass.</summary>
    Failed,

    /// <summary>A stage failed for a reason that may pass: the job is delivered again.</summary>
    Transient,

    /// <summary>The run was cancelled, or its host is stopping.</summary>
    Cancelled,
}

/// <summary>How a run of stages ended, and where.</summary>
/// <param name="End">How.</param>
/// <param name="Stage">The stage it ended in, unless it succeeded.</param>
/// <param name="Message">Why it failed.</param>
internal sealed record StageRunResult(StageRunEnd End, string? Stage = null, string? Message = null);

/// <summary>What the runner tells about each stage, for the run's record.</summary>
internal interface IStageObserver
{
    /// <summary>A stage started.</summary>
    ValueTask StartedAsync(PlannedStage stage, CancellationToken cancellationToken);

    /// <summary>A stage ended: it ran, or found its result stored (<see cref="StageOutcome.Reused"/>).</summary>
    ValueTask CompletedAsync(PlannedStage stage, StageOutcome outcome, long durationMs, CancellationToken cancellationToken);

    /// <summary>A stage failed.</summary>
    ValueTask FailedAsync(PlannedStage stage, string message, long durationMs, CancellationToken cancellationToken);
}

/// <summary>The stage runner's settings (<c>Prism:Rag:Ingestion:Stages</c>).</summary>
internal sealed class StageRunnerOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Ingestion:Stages";

    /// <summary>How often a stage that failed for a reason that may pass is tried again in place before the job is delivered again.</summary>
    public int Retries { get; init; }

    /// <summary>The wait before such a try.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Runs the stages of a pipeline in order (L05, section 2; C1.4), without the workflow engine: each stage takes the
/// hand-off of the one before. A stage whose result is stored under its key finds it and does not do its work again, so
/// a run that is delivered again after a lost worker repeats no model call. A failure that may pass is tried again in
/// place as often as the settings say, then ends the run as <see cref="StageRunEnd.Transient"/>, for the job's policy
/// to deliver again; any other ends it as <see cref="StageRunEnd.Failed"/> with its stage.
/// </summary>
/// <param name="registry">The stages.</param>
/// <param name="services">The host's services, which the stages resolve theirs from.</param>
/// <param name="clock">The clock.</param>
/// <param name="options">The settings.</param>
internal sealed class StageRunner(IngestionStageRegistry registry, IServiceProvider services, TimeProvider clock, StageRunnerOptions options)
{
    /// <summary>Runs the stages.</summary>
    /// <param name="plan">The stages, in order; the first is Begin.</param>
    /// <param name="input">The run's input, which Begin reads.</param>
    /// <param name="observer">Told about each stage.</param>
    /// <param name="cancellationToken">Cancels the run: the stage in progress gives its generation up.</param>
    public async Task<StageRunResult> RunAsync(IReadOnlyList<PlannedStage> plan, JsonElement input, IStageObserver observer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(observer);
        StageHandoff? handoff = null;
        foreach (var planned in plan)
        {
            if (registry.Find(planned.NodeType) is not { } stage)
            {
                await observer.FailedAsync(planned, $"No stage runs nodes of the type '{planned.NodeType}'.", 0, CancellationToken.None).ConfigureAwait(false);
                return new StageRunResult(StageRunEnd.Failed, planned.Stage, $"No stage runs nodes of the type '{planned.NodeType}'.");
            }

            await observer.StartedAsync(planned, cancellationToken).ConfigureAwait(false);
            var started = clock.GetTimestamp();
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var execution = new StageExecution(planned.NodeId, planned.NodeType, planned.Config, services) { Handoff = handoff, Input = input };
                    var outcome = await stage.RunAsync(execution, cancellationToken).ConfigureAwait(false);
                    handoff = outcome.Handoff;
                    await observer.CompletedAsync(planned, outcome, Elapsed(started), cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return new StageRunResult(StageRunEnd.Cancelled, planned.Stage);
                }
                catch (Exception exception) when (MayPass(exception) && attempt < options.Retries)
                {
                    await Task.Delay(options.RetryDelay, clock, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    await observer.FailedAsync(planned, exception.Message, Elapsed(started), CancellationToken.None).ConfigureAwait(false);
                    return new StageRunResult(MayPass(exception) ? StageRunEnd.Transient : StageRunEnd.Failed, planned.Stage, exception.Message);
                }
            }
        }

        return new StageRunResult(StageRunEnd.Succeeded);
    }

    /// <summary>
    /// Whether a failure may pass: a port's transient failure, or a database that did not answer or answered with a
    /// failure that may pass, however it was wrapped (the workflow engine's rule, D-R1-35).
    /// </summary>
    public static bool MayPass(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is TransientPortException or System.Data.Common.DbException { IsTransient: true })
            {
                return true;
            }
        }

        return false;
    }

    private long Elapsed(long started) => (long)clock.GetElapsedTime(started).TotalMilliseconds;
}
