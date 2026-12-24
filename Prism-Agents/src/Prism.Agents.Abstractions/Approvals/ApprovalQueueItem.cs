using Prism.Agents.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Approvals;

/// <summary>A pending approval as a queue lists it (design 08, section 4.2): identifiers, the tool and the subject, why it is needed, who may
/// decide and until when, and the SHA-256 of the arguments. No argument and no other content.</summary>
public sealed record ApprovalQueueItem
{
    private readonly IReadOnlyList<string> _assignees = [];

    /// <summary>The request: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>, by which it is decided and read in full.</summary>
    public required string RequestId { get; init; }

    /// <summary>The tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run that waits.</summary>
    public required RunId Run { get; init; }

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
    public required string Subject { get; init; }

    /// <summary>The rule that asked.</summary>
    public string? Rule { get; init; }

    /// <summary>Why approval is needed.</summary>
    public string? Reason { get; init; }

    /// <summary>The user the run acts for.</summary>
    public string? RequestedFor { get; init; }

    /// <summary>Who may decide now: the assignees, with the escalation approvers once the request has escalated.</summary>
    public IReadOnlyList<string> Assignees { get => _assignees; init => _assignees = Frozen.List(value); }

    /// <summary>How many distinct approvers must approve.</summary>
    public int RequiredApprovers { get; init; } = 1;

    /// <summary>How many have approved so far.</summary>
    public int Approvals { get; init; }

    /// <summary>Whether the request has escalated.</summary>
    public bool Escalated { get; init; }

    /// <summary>Whether the user the run acts for is refused as an approver.</summary>
    public bool SeparateFromRequester { get; init; }

    /// <summary>Whether an approver may edit the arguments.</summary>
    public bool AllowEdit { get; init; }

    /// <summary>When it was raised.</summary>
    public DateTimeOffset RaisedAt { get; init; }

    /// <summary>When it expires.</summary>
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The SHA-256 of the call's arguments.</summary>
    public string? ArgumentsSha256 { get; init; }
}
