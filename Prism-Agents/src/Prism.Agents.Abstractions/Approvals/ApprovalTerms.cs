namespace Prism.Agents.Approvals;

/// <summary>What screening decided about a call that waits for approval, as the journal keeps it with the call (design 08, section 4.1): the
/// subject, the rule that asked, the approver rules, the moment the request expires and why it is needed. It holds no argument and no other
/// content, so that a run host may keep it in its own stores; the arguments are read from the journal when an approver asks for the request
/// (<see cref="ApprovalRequestSpec"/>). Because it is written with the call at T1, a request is the same after a restart, and a change of
/// policy does not alter a request that is already pending. Equal by value.</summary>
public sealed record ApprovalTerms
{
    /// <summary>The policy subject: <c>tool:&lt;name&gt;</c>.</summary>
    public required string Subject { get; init; }

    /// <summary>The rule that asked: <c>deployment:&lt;n&gt;</c>, <c>agent:&lt;n&gt;</c>, <c>tenant:&lt;subject&gt;</c> or
    /// <c>guardrail:&lt;id&gt;</c>.</summary>
    public required string Rule { get; init; }

    /// <summary>Who may decide, and how.</summary>
    public required ApproverRules Approvers { get; init; }

    /// <summary>When the request expires, from the moment the call was screened.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Why the call needs approval: the rule's reason, or a guardrail's.</summary>
    public string? Reason { get; init; }
}
