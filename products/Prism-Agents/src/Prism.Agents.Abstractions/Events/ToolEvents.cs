using Prism.Agents.Hosting;
using Prism.Agents.Tools;

namespace Prism.Agents.Events;

/// <summary>How a tool call ended, as <c>tool.completed</c> reports it.</summary>
public enum ToolCallOutcome
{
    /// <summary>The tool ran and returned a result.</summary>
    Succeeded,

    /// <summary>The tool ran and failed.</summary>
    Failed,

    /// <summary>Screening refused the call; the tool did not run.</summary>
    Denied,

    /// <summary>An approver rejected the call; the tool did not run.</summary>
    Rejected,

    /// <summary>The run is a dry run and the tool has side effects: it was not executed, and the model read what would have run (AGT-17).</summary>
    NotExecuted,
}

/// <summary><c>tool.started</c>: an attempt of a tool call begins.</summary>
public sealed record ToolStartedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "tool.started";

    /// <summary>The call, the same on every attempt.</summary>
    public required string CallId { get; init; }

    /// <summary>The tool.</summary>
    public required string Tool { get; init; }

    /// <summary>The tool's risk class.</summary>
    public required ToolRisk Risk { get; init; }

    /// <summary>The SHA-256 of the arguments; the arguments are in the journal.</summary>
    public required string ArgumentsSha256 { get; init; }

    /// <summary>The attempt: 1, or higher after a restart.</summary>
    public int Attempt { get; init; } = 1;
}

/// <summary><c>tool.completed</c>: a tool call has its outcome.</summary>
public sealed record ToolCompletedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "tool.completed";

    /// <summary>The call.</summary>
    public required string CallId { get; init; }

    /// <summary>The tool.</summary>
    public required string Tool { get; init; }

    /// <summary>How the call ended.</summary>
    public required ToolCallOutcome Outcome { get; init; }

    /// <summary>How long the tool ran; null for a call that did not run.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Whether the result was cut.</summary>
    public bool Truncated { get; init; }

    /// <summary>The error code of a failure.</summary>
    public string? ErrorCode { get; init; }
}

/// <summary><c>approval.requested</c>: a tool call waits for a decision, and the run is parked until it comes (design 08, section 4.7).</summary>
/// <remarks>The event carries a reference to the request and no argument (WP-4.6): the full request, with the arguments, is read from the
/// journal with <c>IRunControl.GetApprovalRequestAsync</c> by a caller who may decide.</remarks>
public sealed record ApprovalRequestedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "approval.requested";

    /// <summary>The request to decide: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>.</summary>
    public required string RequestId { get; init; }

    /// <summary>The call the request is about.</summary>
    public string? CallId { get; init; }

    /// <summary>The tool the call is for.</summary>
    public string? Tool { get; init; }

    /// <summary>Who may decide (WP-4.6): principals and <c>group:&lt;name&gt;</c> assignees. The arguments are not in the event; an approver reads
    /// them with <c>IRunControl.GetApprovalRequestAsync</c>.</summary>
    public IReadOnlyList<string> Approvers { get; init; } = [];

    /// <summary>When the request expires.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary><c>approval.decided</c>: a decision on a tool call came in.</summary>
public sealed record ApprovalDecidedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "approval.decided";

    /// <summary>The request decided.</summary>
    public required string RequestId { get; init; }

    /// <summary>The decision.</summary>
    public required ApprovalDecision Decision { get; init; }

    /// <summary>Who decided, as the caller named them.</summary>
    public required string DecidedBy { get; init; }
}

/// <summary><c>approval.escalated</c>: nobody decided a request in time, and its rule names escalation approvers, who join its assignees for one
/// more window (design 08, section 4.4; HIL-8). The request stays pending; it is audited as <c>approval.escalated</c> too.</summary>
public sealed record ApprovalEscalatedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "approval.escalated";

    /// <summary>The request that escalated.</summary>
    public required string RequestId { get; init; }

    /// <summary>Who may now decide: the first approvers and the escalation approvers, who joined them (principals and <c>group:&lt;name&gt;</c>
    /// assignees).</summary>
    public IReadOnlyList<string> EscalatedTo { get; init; } = [];

    /// <summary>When the request now expires; null where the host does not say.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary><c>input.requested</c>: the run asks the user a question and is parked until the answer comes.</summary>
/// <remarks>Questions to the user are raised with WP-4.10.</remarks>
public sealed record InputRequestedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "input.requested";

    /// <summary>The request to answer.</summary>
    public required string RequestId { get; init; }

    /// <summary>The question: model output, which an interface that shows it delimits as the agent's words (design 08, section 4.6).</summary>
    public string? Question { get; init; }

    /// <summary>When the question stops waiting and is answered with "no answer was given in time"; null when it has no time limit.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary><c>input.received</c>: the user's answer came in.</summary>
public sealed record InputReceivedEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "input.received";

    /// <summary>The request answered.</summary>
    public required string RequestId { get; init; }

    /// <summary>Who answered.</summary>
    public required string AnsweredBy { get; init; }
}
