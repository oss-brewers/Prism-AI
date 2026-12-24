namespace Prism.Agents.Hosting;

/// <summary>What a step waits for (design 08, section 1): a decision on a tool call, or a user's answer.</summary>
/// <param name="RequestId">The request: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c> for a call, stable across a resume.</param>
/// <param name="Kind">Whether a decision or an answer is awaited.</param>
/// <remarks>An approval carries its terms (<see cref="Approval"/>): the subject, the rule, the approver rules and the expiry, and no argument,
/// so that a host may keep the request in its own stores (design 08, section 4.1). The arguments are read from the journal with
/// <c>IRunControl.GetApprovalRequestAsync</c>. A question to the user joins with WP-4.10.</remarks>
public sealed record PendingRequest(string RequestId, PendingRequestKind Kind)
{
    /// <summary>The step that waits.</summary>
    public int Step { get; init; }

    /// <summary>The call the request is about, for an approval.</summary>
    public string? CallId { get; init; }

    /// <summary>The tool the call is for, for an approval.</summary>
    public string? Tool { get; init; }

    /// <summary>The terms of an approval, as screening wrote them with the call: who may decide, how, until when, and why. No content.</summary>
    public Approvals.ApprovalTerms? Approval { get; init; }
}
