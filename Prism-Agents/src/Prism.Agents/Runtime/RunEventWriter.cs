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
    /// <summary>The agent that produces the run's events: the one that holds the conversation.</summary>
    public string Agent => run.ActiveAgent ?? run.AgentName;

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

    private ValueTask EmitAsync(RunEvent e, CancellationToken ct) => segment.EmitAsync(e, ct);
}
