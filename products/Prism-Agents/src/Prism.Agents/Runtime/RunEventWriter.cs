using Microsoft.Extensions.AI;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Writes the events of a run's segment (design 04, section 7.1; AGT-5, ORC-6) through <see cref="IRunSegment.EmitAsync"/>: each event
/// names the run, its root and parent, the agent that produced it and the step, and the host gives a stored event its sequence (design 08,
/// section 1). Text deltas are transient. A segment emits what it did itself, and not again what an earlier segment of the step did: a replayed
/// response emits no <c>model.completed</c> and no delta, and a call whose result was recorded before emits no tool event, so a replayed step
/// emits no duplicate of a stored event.</summary>
internal sealed class RunEventWriter(IRunSegment segment, RunRecord run, TimeProvider time)
{
    /// <summary>The segment the events go through.</summary>
    internal IRunSegment Segment => segment;

    /// <summary>The agent that produces the run's events: the one that holds the conversation.</summary>
    public string Agent => run.ActiveAgent ?? run.AgentName;

    /// <summary>The agent of the parent run, for a child run (ORC-6); every event of the run names it, with the parent's call.</summary>
    public string? ParentAgent { get; init; }

    /// <summary>The writer of a run's events, with its parent's agent read from the parent's record for a child run (WP-7.1).</summary>
    /// <param name="segment">The segment the events go through.</param>
    /// <param name="run">The run's record.</param>
    /// <param name="runs">The run store, for the parent's record.</param>
    /// <param name="time">The clock.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The writer.</returns>
    public static async ValueTask<RunEventWriter> ForAsync(IRunSegment segment, RunRecord run, IRunStore runs, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(runs);
        var parent = run.ParentRun is { } id ? await runs.GetAsync(run.Tenant, id, ct) : null;
        return new RunEventWriter(segment, run, time) { ParentAgent = parent is null ? null : parent.ActiveAgent ?? parent.AgentName };
    }

    public ValueTask StepStartedAsync(int step, CancellationToken ct) =>
        EmitAsync(new StepStartedEvent { Run = run.Id, RootRun = run.RootRun, ParentRun = run.ParentRun, Agent = Agent, Step = step, At = time.GetUtcNow() }, ct);

    public ValueTask ModelCompletedAsync(int step, ModelResponseRecord response, CancellationToken ct) =>
        EmitAsync(new ModelCompletedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = Agent,
            Step = step,
            At = time.GetUtcNow(),
            Model = response.Model,
            Usage = response.Usage,
            Latency = response.RespondedAt > response.StartedAt ? response.RespondedAt - response.StartedAt : TimeSpan.Zero,
            FinishReason = response.FinishReason,
            Attempts = response.Attempts,
            FailedOver = response.FailedOver,
        }, ct);

    public ValueTask ToolStartedAsync(int step, ToolCallView call, int attempt, CancellationToken ct) =>
        EmitAsync(new ToolStartedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = Agent,
            Step = step,
            At = time.GetUtcNow(),
            CallId = call.CallId,
            Tool = call.Tool,
            Risk = call.Risk,
            ArgumentsSha256 = call.ArgumentsSha256,
            Attempt = attempt,
        }, ct);

    public ValueTask ToolCompletedAsync(int step, ToolCallView call, ToolCallOutcome outcome, TimeSpan? duration, string? errorCode, CancellationToken ct) =>
        ToolCompletedAsync(step, call, outcome, duration, errorCode, truncated: false, ct);

    // The flag says that the model received part of the result, cut or stored (design 06, section 5; WP-2.4).
    public ValueTask ToolCompletedAsync(int step, ToolCallView call, ToolCallOutcome outcome, TimeSpan? duration, string? errorCode, bool truncated, CancellationToken ct) =>
        EmitAsync(new ToolCompletedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = Agent,
            Step = step,
            At = time.GetUtcNow(),
            CallId = call.CallId,
            Tool = call.Tool,
            Outcome = outcome,
            Duration = duration,
            Truncated = truncated,
            ErrorCode = errorCode,
        }, ct);

    public ValueTask StepCompletedAsync(int step, StepUsage usage, TimeSpan activeTime, CancellationToken ct) =>
        EmitAsync(new StepCompletedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = Agent,
            Step = step,
            At = time.GetUtcNow(),
            Usage = usage,
            ActiveTime = activeTime,
        }, ct);

    /// <summary>The deltas of one update of the model's stream, as they arrive (design 04, section 7.2): its text and its reasoning, each as a
    /// transient event, in order.</summary>
    /// <param name="step">The step.</param>
    /// <param name="update">The update.</param>
    /// <param name="ct">Cancels the emission.</param>
    /// <returns>A task that completes when the deltas are delivered.</returns>
    public async ValueTask DeltaAsync(int step, ChatResponseUpdate update, CancellationToken ct)
    {
        foreach (var delta in StreamingBridge.Deltas(update))
        {
            var at = time.GetUtcNow();
            RunEvent e = delta.Reasoning
                ? new ReasoningDeltaEvent { Run = run.Id, RootRun = run.RootRun, ParentRun = run.ParentRun, Agent = Agent, Step = step, At = at, Text = delta.Text }
                : new ContentDeltaEvent { Run = run.Id, RootRun = run.RootRun, ParentRun = run.ParentRun, Agent = Agent, Step = step, At = at, Text = delta.Text };
            await EmitAsync(e, ct);
        }
    }

    /// <summary><c>delegation.started</c>: a call of the run started its child (WP-7.2).</summary>
    public ValueTask DelegationStartedAsync(int step, string callId, RunRecord child, CancellationToken ct) =>
        EmitAsync(new DelegationStartedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = Agent,
            Step = step,
            At = time.GetUtcNow(),
            CallId = callId,
            ChildRun = child.Id,
            ChildAgent = child.AgentName,
        }, ct);

    /// <summary><c>delegation.completed</c>: the child of a call ended (WP-7.2).</summary>
    public ValueTask DelegationCompletedAsync(int step, string callId, RunRecord child, RunCompletion completion, CancellationToken ct) =>
        EmitAsync(new DelegationCompletedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = Agent,
            Step = step,
            At = time.GetUtcNow(),
            CallId = callId,
            ChildRun = child.Id,
            ChildAgent = child.AgentName,
            Status = completion.Status,
            Reason = completion.Reason,
            ErrorCode = completion.Error?.Code,
        }, ct);

    /// <summary><c>handoff</c>: the step's commit passed the conversation from the agent that held it to another (WP-7.3).</summary>
    public ValueTask HandoffAsync(int step, string from, string to, string callId, string? reason, CancellationToken ct) =>
        EmitAsync(new HandoffEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = from,
            Step = step,
            At = time.GetUtcNow(),
            From = from,
            To = to,
            CallId = callId,
            Reason = reason,
        }, ct);

    public ValueTask RunEndedAsync(RunCompletion completion, RunUsage usage, CancellationToken ct) =>
        EmitAsync(Ended(run, Agent, completion, usage, time.GetUtcNow()), ct);

    /// <summary>The last event of a run.</summary>
    /// <param name="run">The run's record.</param>
    /// <param name="agent">The agent that produced it.</param>
    /// <param name="completion">How the run ended.</param>
    /// <param name="usage">What it spent.</param>
    /// <param name="at">When.</param>
    /// <returns>The event.</returns>
    public static RunEndedEvent Ended(RunRecord run, string agent, RunCompletion completion, RunUsage usage, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(usage);
        return new RunEndedEvent
        {
            Run = run.Id,
            RootRun = run.RootRun,
            ParentRun = run.ParentRun,
            Agent = agent,
            At = at,
            Status = completion.Status,
            Reason = completion.Reason,
            Error = completion.Error,
            Usage = usage.Totals,
            Cost = usage.Cost,
            Currency = usage.Currency,
        };
    }

    // Every event of a child names its parent's agent and call besides its run, root and parent run (ORC-6; WP-7.1). Every event of a dry run
    // says so (design 04, section 9.5; WP-1.11).
    private ValueTask EmitAsync(RunEvent e, CancellationToken ct)
    {
        e = run.DryRun ? e with { DryRun = true } : e;
        return segment.EmitAsync(run.ParentRun is null ? e : e with { ParentAgent = ParentAgent, ParentCallId = run.ParentCallId }, ct);
    }
}
