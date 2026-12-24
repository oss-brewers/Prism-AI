using Prism.Agents.Tenancy;

namespace Prism.Agents.Approvals;

/// <summary>Where <see cref="IApprovalQueue"/> reads the pending approvals of a tenant: the store of a run host that declares
/// <c>RunHostCapabilities.ApprovalQueue</c> (design 08, section 4.2). The queue authorises the caller and applies the approver rules; the source
/// lists every pending approval of the tenant's runs, and never one of another tenant.</summary>
public interface IApprovalQueueSource
{
    /// <summary>The tenant's pending approvals of tool calls, oldest first.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The approvals.</returns>
    ValueTask<IReadOnlyList<ApprovalQueueItem>> ListPendingAsync(TenantId tenant, int limit, CancellationToken ct);
}
