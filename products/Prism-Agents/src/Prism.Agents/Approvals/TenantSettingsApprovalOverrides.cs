using Prism.Agents.Tenancy;

namespace Prism.Agents.Approvals;

/// <summary>A tenant's approval policy from its settings (design 08, section 4.5; WP-4.9): the rules of the current version, so that a change
/// applies to the requests raised after it, in runs that start after it and in later steps of a running one, and never to a request already
/// pending, whose terms the journal keeps. A store that cannot be read throws, and the policy then fails closed.</summary>
internal sealed class TenantSettingsApprovalOverrides(IServiceProvider services) : IApprovalPolicyOverrides
{
    public async ValueTask<IReadOnlyList<TenantApprovalRule>> GetAsync(TenantId tenant, string agent, string? version, CancellationToken ct)
    {
        var settings = await PolicyServices.Of(services).Settings.GetAsync(tenant, null, ct);
        return settings.Settings.Approvals?.Rules ?? [];
    }
}
