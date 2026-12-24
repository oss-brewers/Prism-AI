using Prism.Agents.Hosting;
using Prism.Agents.Runs;

namespace Prism.Agents.Events;

/// <summary><c>delegation.started</c>: a call of a delegation tool started its child run (design 04, sections 7.1 and 10.2; ORC-2). The event
/// is the calling run's; the child's own events name the child. A step entered again before the child began emits it again, with the same
/// child.</summary>
public sealed record DelegationStartedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "delegation.started";

    /// <summary>The call of the delegation tool.</summary>
    public required string CallId { get; init; }

    /// <summary>The child run: derived from the calling run, the step and the call.</summary>
    public required RunId ChildRun { get; init; }

    /// <summary>The child's agent.</summary>
    public required string ChildAgent { get; init; }
}

/// <summary><c>delegation.completed</c>: the child run of a delegation ended, and its output, or why it failed, is the call's result (design 04,
/// sections 7.1 and 10.2).</summary>
public sealed record DelegationCompletedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "delegation.completed";

    /// <summary>The call of the delegation tool.</summary>
    public required string CallId { get; init; }

    /// <summary>The child run.</summary>
    public required RunId ChildRun { get; init; }

    /// <summary>The child's agent.</summary>
    public required string ChildAgent { get; init; }

    /// <summary>How the child ended.</summary>
    public required RunStatus Status { get; init; }

    /// <summary>Why it ended.</summary>
    public required RunEndReason Reason { get; init; }

    /// <summary>The code of the child's error, for a child that did not complete.</summary>
    public string? ErrorCode { get; init; }
}

/// <summary><c>handoff</c>: the conversation passed from one agent to another (design 04, sections 7.1 and 10.3; ORC-1). From the next step
/// the run's events name the new agent.</summary>
public sealed record HandoffEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "handoff";

    /// <summary>The agent that held the conversation, and made the call.</summary>
    public required string From { get; init; }

    /// <summary>The agent that holds it now.</summary>
    public required string To { get; init; }

    /// <summary>The call of the handoff tool.</summary>
    public required string CallId { get; init; }

    /// <summary>Why, as the model said, where it said.</summary>
    public string? Reason { get; init; }
}
