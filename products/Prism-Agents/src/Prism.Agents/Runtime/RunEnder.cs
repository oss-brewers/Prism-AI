using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
    /// <summary>Told how a run ended without an answer, once its end is written: the after-run hooks, which observe it and whose decision is
    /// ignored (design 04, section 8; WP-1.10). None when the run's agent has no run hook, or is not known.</summary>
    public Func<RunRecord, RunCompletion, CancellationToken, ValueTask>? Observe { get; set; }

    /// <summary>The host's services, for the telemetry of a run's end: its metrics and its log record (WP-8.1). The process's own metrics when
    /// null.</summary>
    public IServiceProvider? Services { get; init; }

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
                // The tree is ended before the run's last event: a reader that sees the run end (WaitAsync, the stream) finds no descendant still
                // running beneath it.
                await EndDescendantsAsync(record, ct);
                Ended(record, completion, events);
                await EmitAsync(record, completion, events, ct);
                if (Observe is { } observe)
                {
                    await observe(record, completion, ct);
                }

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
    public ValueTask<StepOutcome.Finished> CommittedAsync(RunRecord record, RunCompletion completion, RunEventWriter? events, CancellationToken ct) =>
        CommittedAsync(record, completion, events, observed: false, ct);

    /// <summary>Emits the last event of a run that a step's commit ended.</summary>
    /// <param name="record">The run's record.</param>
    /// <param name="completion">How it ended, as the commit wrote it.</param>
    /// <param name="events">Where its last event goes.</param>
    /// <param name="observed">Whether the after-run hooks have already judged the end, as they judge a final answer; otherwise they observe it.</param>
    /// <param name="ct">Cancels the emission.</param>
    /// <returns>The outcome.</returns>
    public async ValueTask<StepOutcome.Finished> CommittedAsync(RunRecord record, RunCompletion completion, RunEventWriter? events, bool observed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(completion);
        Ended(record, completion, events);
        await EmitAsync(record, completion, events, ct);
        if (!observed && Observe is { } observe)
        {
            await observe(record, completion, ct);
        }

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

    // Cancelling a run cancels every run beneath it (design 04, section 10.1; ORC-4): a run that ends with a descendant still in its tree, such as
    // one parked for an approval, ends that descendant cancelled, the deepest first. A run that has started no child reads nothing more.
    private async ValueTask EndDescendantsAsync(RunRecord record, CancellationToken ct)
    {
        if (record.ParentRun is null && record.TreeVersion == 0)
        {
            return;
        }

        var tree = await new Orchestration.TreeBudget(runs, journal).ReadAsync(record.Tenant, record.RootRun, ct);
        foreach (var found in tree.DescendantsOf(record.Id).Where(d => !d.IsTerminal))
        {
            // A descendant may still be moving while its ancestor ends, such as a child whose step was abandoned with its parent's and that is
            // writing its own end: a projection over a sequence that moved is written again over the record as it is now, until the
            // descendant has ended (one way or the other), so that none is left running under an ended ancestor.
            var descendant = found;
            for (var attempt = 0; attempt < 4 && descendant is { IsTerminal: false }; attempt++)
            {
                var written = await runs.ProjectAsync(record.Tenant, descendant.Id, new RunProjection
                {
                    Status = RunStatus.Cancelled,
                    Sequence = descendant.ProjectedSequence + 1,
                    At = time.GetUtcNow(),
                    End = new RunEnd
                    {
                        Reason = RunEndReason.Cancelled,
                        Status = RunStatus.Cancelled,
                        Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled, $"The run '{record.Id}' above this run in its tree ended."),
                    },
                }, ct);
                if (written)
                {
                    break;
                }

                descendant = await runs.GetAsync(record.Tenant, descendant.Id, ct);
            }
        }
    }

    // The end's metric and log record, once, by the writer of the end (design 11, sections 3 and 4); an end written outside a step, such as a
    // cancellation by the host, also closes the span of the segment that held the run.
    private void Ended(RunRecord record, RunCompletion completion, RunEventWriter? events)
    {
        var agent = record.ActiveAgent ?? record.AgentName;
        Diagnostics.AgentMetrics.Of(Services).RunEnded(record.Tenant, agent, completion.Status, completion.Reason, record.ActiveTime);
        if (Services?.GetService<ILoggerFactory>() is { } loggers)
        {
            var logger = loggers.CreateLogger(Diagnostics.AgentLog.Category);
            using (logger.BeginScope(Diagnostics.RunLogScope.Of(record, record.NextStep)))
            {
                Diagnostics.AgentLog.RunEnded(logger, Diagnostics.AgentMetrics.Wire(completion.Status), Diagnostics.AgentMetrics.Wire(completion.Reason), completion.Error?.Code);
            }
        }

        if (Diagnostics.StepTelemetry.Current is null)
        {
            Diagnostics.StepTelemetry.EndSegment(events?.Segment, record, completion);
        }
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
