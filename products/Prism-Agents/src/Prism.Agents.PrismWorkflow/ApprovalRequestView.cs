namespace Prism.Agents.PrismWorkflow;

/// <summary>What Prism AI Workflow stores and shows of a tool call's approval (design 08, section 4.2): identifiers, the tool and its risk, who
/// the run acts for, the reason and the expiry, and the arguments' SHA-256. Never the arguments: an approver's screen reads the full request
/// from Prism-Agents by <see cref="RequestId"/> (<c>IRunControl.GetApprovalRequestAsync</c>). Stored as the approval's proposed input, and so
/// copied into the payload of <c>approval.requested</c>.</summary>
public sealed record ApprovalRequestView
{
    /// <summary>The request: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>, the approval's idempotency key.</summary>
    public required string RequestId { get; init; }

    /// <summary>The run.</summary>
    public required string Run { get; init; }

    /// <summary>The root of the run's tree.</summary>
    public string? RootRun { get; init; }

    /// <summary>The run that started this one, for a child run.</summary>
    public string? ParentRun { get; init; }

    /// <summary>The agent.</summary>
    public required string Agent { get; init; }

    /// <summary>The agent's version.</summary>
    public string? AgentVersion { get; init; }

    /// <summary>The step that waits.</summary>
    public int Step { get; init; }

    /// <summary>The call.</summary>
    public string? CallId { get; init; }

    /// <summary>The tool.</summary>
    public string? Tool { get; init; }

    /// <summary>The policy subject, such as <c>tool:refund</c>.</summary>
    public string? Subject { get; init; }

    /// <summary>The rule that asked for the approval.</summary>
    public string? Rule { get; init; }

    /// <summary>The user the run acts for.</summary>
    public string? RequestedFor { get; init; }

    /// <summary>Why approval is needed, as the rule says.</summary>
    public string? Reason { get; init; }

    /// <summary>Until when the approval may be decided.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The SHA-256 of the call's arguments, so that an approver can tell that what runs is what they saw.</summary>
    public string? ArgumentsSha256 { get; init; }

    /// <summary>The request's place among the requests of its step, from 0.</summary>
    public int Ordinal { get; init; }

    /// <summary>The business workflow's instance whose agent node started the run, for a run that one started (design 08, section 7): its
    /// approval is in the same queue as the workflow's own gates, attributed to the run and to the node.</summary>
    public string? WorkflowInstance { get; init; }

    /// <summary>The agent node that started the run, for a run that one started.</summary>
    public string? WorkflowNode { get; init; }
}
