using Prism.Agents.Tenancy;

namespace Prism.Agents.Approvals;

/// <summary>Where the approval policy reads a tenant's rules (design 08, section 4.5; HIL-10; WP-4.9). The core answers from the tenant's settings
/// (<see cref="TenantApprovalPolicy"/>); a run host that keeps a tenant's policy of its own, such as Prism AI Workflow's gate configuration,
/// registers its own and declares <c>RunHostCapabilities.TenantApprovalPolicy</c>. A source that cannot answer throws: the call then needs
/// approval under the rules that matched, and the failure is audited as <c>policy.unavailable</c>.</summary>
public interface IApprovalPolicyOverrides
{
    /// <summary>The tenant's rules for an agent's version, by subject.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="version">The agent's version, where known.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The rules; none when the tenant has none.</returns>
    ValueTask<IReadOnlyList<TenantApprovalRule>> GetAsync(TenantId tenant, string agent, string? version, CancellationToken ct);
}
