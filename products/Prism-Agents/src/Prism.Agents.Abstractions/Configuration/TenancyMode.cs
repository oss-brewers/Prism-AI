namespace Prism.Agents;

/// <summary>How the tenant of a call is found (design 09, section 1; TEN-2).</summary>
public enum TenancyMode
{
    /// <summary>The host supplies an <c>ITenantResolver</c>. A call for which it finds no tenant is refused with <c>tenant.unresolved</c>.</summary>
    Resolver,

    /// <summary>Every call belongs to one tenant, <see cref="TenancyOptions.DefaultTenant"/>. A single-tenant host needs no tenancy code.</summary>
    SingleTenant,
}
