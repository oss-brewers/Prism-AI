namespace Prism.Agents.Approvals;

/// <summary>What happens to a tool call when nobody decides its approval in time (design 08, sections 4.1 and 4.4; HIL-5).</summary>
public enum ApprovalExpiryAction
{
    /// <summary>The call is refused, and the model reads that the approval expired. The default.</summary>
    Reject,

    /// <summary>The call is refused and the run ends failed with <c>approval.expired</c>.</summary>
    EndRun,

    /// <summary>The call runs as if it had been approved. Never a default: it must be written out, and the deployment must allow it with
    /// <c>Prism:Agents:Approvals:AllowApproveOnExpiry</c>.</summary>
    Approve,
}
