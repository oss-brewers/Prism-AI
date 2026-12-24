using Microsoft.Extensions.Options;

namespace Prism.Agents.Tenancy;

/// <summary>The built-in tenant resolvers (design 09, section 1; TEN-2).</summary>
public static class TenantResolvers
{
    /// <summary>Every call belongs to one tenant.</summary>
    /// <param name="tenant">The tenant; <c>default</c> when null.</param>
    /// <returns>The resolver.</returns>
    public static ITenantResolver SingleTenant(TenantId? tenant = null) => new FixedTenantResolver(tenant ?? TenantId.Default);

    /// <summary>The tenant is the value of a claim of the authenticated caller: the suite contract, which binds the tenant to the principal. A
    /// caller without the claim, or with a value that is not a tenant id, has no tenant.</summary>
    /// <param name="claimType">The claim, such as <c>tenant_id</c>.</param>
    /// <returns>The resolver.</returns>
    public static ITenantResolver FromClaim(string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        return From(context => TenantId.TryParse(context.Caller?.FindFirst(claimType)?.Value, out var tenant) ? tenant : null);
    }

    /// <summary>The tenant is the value of a request header, such as <c>X-Tenant-Id</c>, which nothing checks against the caller: for the
    /// development environment only. A host that registers it in any other environment fails at start-up (design 09, section 1).</summary>
    /// <param name="header">The header's name, compared without regard to case.</param>
    /// <returns>The resolver.</returns>
    public static ITenantResolver FromHeader(string header)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(header);
        return new HeaderTenantResolver(header);
    }

    /// <summary>The host's own rule.</summary>
    /// <param name="resolve">Resolves the tenant of a call; null when the call has none.</param>
    /// <returns>The resolver.</returns>
    public static ITenantResolver From(Func<TenantResolutionContext, TenantId?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        return new DelegateTenantResolver(resolve);
    }

    /// <summary>The resolver of <see cref="FromHeader"/>; the start-up check refuses it outside development.</summary>
    internal sealed class HeaderTenantResolver(string header) : ITenantResolver
    {
        public string Header => header;

        public ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult<TenantId?>(context.Headers.TryGetValue(header, out var value) && TenantId.TryParse(value, out var tenant) ? tenant : null);
        }
    }

    private sealed class FixedTenantResolver(TenantId tenant) : ITenantResolver
    {
        public ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct) => ValueTask.FromResult<TenantId?>(tenant);
    }

    private sealed class DelegateTenantResolver(Func<TenantResolutionContext, TenantId?> resolve) : ITenantResolver
    {
        public ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(context);
            return ValueTask.FromResult(resolve(context));
        }
    }
}

/// <summary>The resolver the tenancy settings imply, where the host registered none: the default tenant of a single-tenant host, and no tenant
/// otherwise, so that a multi-tenant host that forgot its resolver refuses every run with <c>tenant.unresolved</c>.</summary>
internal sealed class OptionsTenantResolver(IOptions<PrismAgentsOptions> options) : ITenantResolver
{
    public ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct)
    {
        var tenancy = options.Value.Tenancy;
        return ValueTask.FromResult<TenantId?>(tenancy.Mode == TenancyMode.SingleTenant && TenantId.TryParse(tenancy.DefaultTenant, out var tenant) ? tenant : null);
    }
}
