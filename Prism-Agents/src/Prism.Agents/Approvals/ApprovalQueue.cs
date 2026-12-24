using System.Security.Claims;
using Prism.Agents.Hosting;
using Prism.Agents.Management;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Approvals;

/// <summary>The approvals that wait for a caller (design 08, section 4.2; HIL-9; WP-4.7): the run host's pending approvals of the caller's
/// tenant, read through <see cref="IApprovalQueueSource"/>, with those the approver rules do not let the caller decide left out
/// (<see cref="ApproverCheck"/>, the rules both hosts enforce). Needs <c>approvals.decide</c>; a host that does not declare
/// <see cref="RunHostCapabilities.ApprovalQueue"/> offers no queue.</summary>
internal sealed class ApprovalQueue(CallerAccess access, IRunHost host, IApprovalQueueSource? source) : IApprovalQueue
{
    public async ValueTask<IReadOnlyList<ApprovalQueueItem>> ListAsync(ClaimsPrincipal caller, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (!host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.ApprovalQueue) || source is null)
        {
            throw new CapabilityNotSupportedException(nameof(RunHostCapabilities.ApprovalQueue), $"The run host '{host.Descriptor.Id}' keeps no queue of approvals.");
        }

        var tenant = await access.TenantAsync(caller, ct);
        await access.Gate.DemandAsync(caller, tenant, Permissions.ApprovalsDecide, null, ct);
        var actor = TenantAdministration.Actor(caller);
        var groups = Groups(caller);

        // The source lists the tenant's; a record of another tenant is never shown, whatever a source returns.
        var pending = await source.ListPendingAsync(tenant, int.Max(limit, 100) * 4, ct);
        return [.. pending.Where(item => item.Tenant == tenant && Admits(item, actor, groups)).Take(limit)];
    }

    /// <summary>The groups a caller holds: its role claims, against which a <c>group:&lt;name&gt;</c> assignee is matched.</summary>
    /// <param name="caller">The caller.</param>
    /// <returns>The groups.</returns>
    public static IReadOnlyList<string> Groups(ClaimsPrincipal caller) =>
        [.. caller.FindAll(ClaimTypes.Role).Concat(caller.FindAll("role")).Select(c => c.Value).Distinct(StringComparer.Ordinal)];

    // The assignees a queue lists are those who may decide now, the escalation approvers among them once the request has escalated.
    private static bool Admits(ApprovalQueueItem item, string actor, IReadOnlyList<string> groups) =>
        ApproverCheck.Refusal(new ApproverRules { Assignees = item.Assignees, SeparateFromRequester = item.SeparateFromRequester }, escalated: false, actor, groups,
            item.RequestedFor, edited: false) is null;
}
