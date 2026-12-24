using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Runtime;

/// <summary>The one place a run ends (design 04, section 6; AGT-3): it maps each cause to its reason and error, writes the end to the run
/// record once, and emits the run's last event. A final answer, and a step that ends the run with its calls settled, are written by the step's
/// commit (T5), and the ender emits their event; any other end (a limit, a loop, a failed model call, a version that is gone, a cancellation,
/// a host that gave up) has no step to commit, and the ender projects it onto the record with its reason. The first end written stands: an end
/// of a run that has ended changes nothing and returns the end it has.</summary>
internal sealed class RunEnder(IRunStore runs, IStepJournal journal, TimeProvider time)
{
    /// <summary>Ends a run that no commit ends.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="completion">How it ends.</param>
    /// <param name="events">Where its last event goes, where a segment holds the run.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The outcome, with the end the run has: this one, or one written before.</returns>
    public async ValueTask<StepOutcome.Finished> EndAsync(TenantId tenant, RunId run, RunCompletion completion, RunEventWriter? events,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(completion);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var record = await runs.GetAsync(tenant, run, ct) ?? throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");
            if (record.IsTerminal)
            {
                return new StepOutcome.Finished(Completion(record));
            }

            // A projection moves forward only; the end is written above whatever the host projected last, and nothing moves a terminal status.
            var written = await runs.ProjectAsync(tenant, run, new RunProjection
            {
                Status = completion.Status,
                Sequence = record.ProjectedSequence + 1,
                At = time.GetUtcNow(),
                End = new RunEnd { Reason = completion.Reason, Status = completion.Status, Output = completion.Output, StructuredOutput = completion.StructuredOutput, Error = completion.Error },
            }, ct);
            if (written)
            {
                await EmitAsync(record, completion, events, ct);
                return new StepOutcome.Finished(completion);
            }
        }

        throw new InvalidOperationException($"The end of the run '{run}' could not be written: its projection kept moving.");
    }

    /// <summary>Emits the last event of a run that a step's commit ended.</summary>
    /// <param name="record">The run's record.</param>
    /// <param name="completion">How it ended, as the commit wrote it.</param>
    /// <param name="events">Where its last event goes.</param>
    /// <param name="ct">Cancels the emission.</param>
    /// <returns>The outcome.</returns>
    public async ValueTask<StepOutcome.Finished> CommittedAsync(RunRecord record, RunCompletion completion, RunEventWriter? events, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(completion);
        await EmitAsync(record, completion, events, ct);
        return new StepOutcome.Finished(completion);
    }

    /// <summary>How a run that has ended ended, as its record keeps it.</summary>
    /// <param name="run">The run's record.</param>
    /// <returns>The completion.</returns>
    public static RunCompletion Completion(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new RunCompletion
        {
            Status = run.Status,
            Reason = run.EndReason ?? run.Status switch
            {
                RunStatus.Completed => RunEndReason.Completed,
                RunStatus.Cancelled => RunEndReason.Cancelled,
                _ => RunEndReason.HostFailed,
            },
            Output = run.Output,
            StructuredOutput = run.StructuredOutput,
            Error = run.Error,
        };
    }

    private async ValueTask EmitAsync(RunRecord record, RunCompletion completion, RunEventWriter? events, CancellationToken ct)
    {
        if (events is null)
        {
            return;
        }

        var usage = await RunUsage.ReadAsync(journal, record.Tenant, record.Id, record.NextStep, ct);
        await events.RunEndedAsync(completion, usage, ct);
    }
}
