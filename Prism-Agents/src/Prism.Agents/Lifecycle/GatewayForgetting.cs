using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Tenancy;
using Prism.Gateway.Storage;
using Prism.Gateway.Usage;

namespace Prism.Agents.Lifecycle;

/// <summary>Asks Prism Gateway to forget what it holds for a deleted user, session, run or tenant (design 02, section 10; GWY-9), through the
/// stores of Prism Gateway that the host registered in the same container: the usage ledger clears the tags of the matching usage records and
/// keeps their amounts, for the tenant's accounts; a tenant's deletion removes its records and its settings in Prism Gateway. A container with no
/// ledger has nothing of the gateway's to forget.</summary>
internal sealed class GatewayForgetting(IServiceProvider services)
{
    private IUsageLedger? Ledger => services.GetService<IUsageLedger>();

    public bool Present => Ledger is not null;

    public async ValueTask ForgetUserAsync(TenantId tenant, UserId user, CancellationToken ct)
    {
        if (Ledger is { } ledger)
        {
            await ledger.RemoveTagsAsync(tenant.Value, new UsageTagFilter { UserId = user.Value }, ct);
        }
    }

    public async ValueTask ForgetSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        if (Ledger is { } ledger)
        {
            await ledger.RemoveTagsAsync(tenant.Value, new UsageTagFilter { SessionId = session.Value }, ct);
        }
    }

    public async ValueTask ForgetRunAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        if (Ledger is { } ledger)
        {
            await ledger.RemoveTagsAsync(tenant.Value, new UsageTagFilter { RunId = run.Value }, ct);
        }
    }

    /// <summary>Removes what Prism Gateway holds for the tenant: its usage records and counters, and its settings.</summary>
    public async ValueTask ForgetTenantAsync(TenantId tenant, CancellationToken ct)
    {
        if (Ledger is { } ledger)
        {
            await ledger.DeleteTenantAsync(tenant.Value, ct);
        }

        if (services.GetService<ITenantSettingsStore>() is { } settings)
        {
            await settings.DeleteAsync(tenant.Value, ct);
        }
    }
}
