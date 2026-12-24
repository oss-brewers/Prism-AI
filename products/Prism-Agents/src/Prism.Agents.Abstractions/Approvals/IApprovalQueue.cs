using System.Security.Claims;

namespace Prism.Agents.Approvals;

/// <summary>The approvals that wait for a caller (design 08, section 4.2; HIL-9; WP-4.7): the pending approvals of the caller's tenant that the
/// caller may decide, with what an approver needs to find them and no argument. The full request, arguments included, is read with
/// <c>IRunControl.GetApprovalRequestAsync</c>. Offered by a run host that declares <c>RunHostCapabilities.ApprovalQueue</c>; with any other,
/// <see cref="ListAsync"/> throws <c>CapabilityNotSupportedException</c>.</summary>
public interface IApprovalQueue
{
    /// <summary>The pending approvals of the caller's tenant that the approver rules let the caller decide: an assignee by name or by a group the
    /// caller holds as a role, the escalation approvers once a request has escalated, and never the user the run acts for where duties are
    /// separated. Needs <c>approvals.decide</c>.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="limit">The most to return, oldest first.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The approvals.</returns>
    ValueTask<IReadOnlyList<ApprovalQueueItem>> ListAsync(ClaimsPrincipal caller, int limit, CancellationToken ct);
}
