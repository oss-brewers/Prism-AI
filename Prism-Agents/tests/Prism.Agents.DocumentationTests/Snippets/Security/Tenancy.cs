using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.DocumentationTests.Snippets.Security;

// The code of docs/security/tenancy.md. Each region is shown on the page; the documentation build compares them.
internal static class Tenancy
{
    public static void SingleTenant(IServiceCollection services, IConfiguration configuration)
    {
        #region single-tenant
        services.AddPrismAgents(configuration, o => o.Tenancy.SingleTenant("acme"));
        #endregion
    }

    public static void FromClaim(IServiceCollection services, IConfiguration configuration)
    {
        #region resolver
        services.AddPrismAgents(configuration)
            .UseTenantResolver(TenantResolvers.FromClaim("tenant_id"));
        #endregion
    }

    #region custom-resolver
    // A resolver of your own: the tenant from the caller's organisation claim, or none, which refuses the call with tenant.unresolved.
    public sealed class OrganisationResolver : ITenantResolver
    {
        public ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct) =>
            ValueTask.FromResult(context.Caller?.FindFirst("org")?.Value is { Length: > 0 } org ? TenantId.Parse(org) : (TenantId?)null);
    }
    #endregion

    public static async Task CreateAndConfigureAsync(IServiceProvider services, ClaimsPrincipal administrator, CancellationToken ct)
    {
        #region create
        var tenants = services.GetRequiredService<ITenantAdministration>();
        var acme = TenantId.Parse("acme");
        await tenants.CreateAsync(administrator, acme, new NewTenant { DisplayName = "Acme Ltd", CreatedAt = DateTimeOffset.UtcNow }, ct);
        #endregion

        #region settings
        // Read the current version, change it, and write it back over that version: a write over a stale version is refused.
        var current = await tenants.ReadSettingsAsync(administrator, acme, version: null, ct)
            ?? throw new InvalidOperationException("The tenant has no settings.");
        var narrower = current.Settings with
        {
            Tools = current.Settings.Tools with { Allowed = ["find_order", "refund_order"] },
            CaptureContent = false,
        };
        await tenants.UpdateSettingsAsync(administrator, acme, narrower, current.Version, ct);
        #endregion
    }

    public static async Task QuotaAsync(ITenantAdministration tenants, ClaimsPrincipal administrator, TenantId acme, CancellationToken ct)
    {
        #region quota
        try
        {
            await tenants.UpdateQuotasAsync(administrator, acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, 20)], ct);
        }
        catch (AgentException e) when (e.Error.Code == AgentErrorCodes.SettingsExceedsDeployment)
        {
            // Above Prism:Agents:Quotas:MaxConcurrentRuns (or DefaultConcurrentRuns when no ceiling is set): nothing was written,
            // and the attempt is in the tenant's audit trail as quota.change with the outcome denied.
            Console.WriteLine(e.Error.Message);
        }
        #endregion
    }

    public static async Task LifecycleAsync(ITenantAdministration tenants, ClaimsPrincipal operatorCaller, TenantId acme, CancellationToken ct)
    {
        #region lifecycle
        await tenants.SuspendAsync(operatorCaller, acme, "Unpaid invoice", ct);
        await tenants.ResumeAsync(operatorCaller, acme, ct);

        // A deletion waits for Prism:Agents:Tenancy:DeletionGrace, and can be withdrawn until then.
        var deletion = await tenants.RequestDeletionAsync(operatorCaller, acme, ct);
        var operation = await tenants.GetOperationAsync(operatorCaller, acme, deletion, ct);
        Console.WriteLine($"{operation?.State}, not before {operation?.NotBefore:u}, deadline {operation?.Deadline:u}");
        await tenants.WithdrawDeletionAsync(operatorCaller, acme, ct);

        // One zip archive of everything the tenant holds.
        await using var archive = File.Create("acme-export.zip");
        await tenants.ExportAsync(operatorCaller, acme, archive, ct);
        #endregion
    }
}
