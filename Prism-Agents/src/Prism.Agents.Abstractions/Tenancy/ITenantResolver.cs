namespace Prism.Agents.Tenancy;

/// <summary>Whose is this call? (design 09, section 1; TEN-2). Only the host can answer. A call for which the resolver returns nothing is
/// refused with <c>tenant.unresolved</c>; a single-tenant host uses the resolver that always answers <c>default</c>.</summary>
public interface ITenantResolver
{
    /// <summary>Resolves the tenant of a call.</summary>
    /// <param name="context">The caller and the services.</param>
    /// <param name="ct">Cancels the resolution.</param>
    /// <returns>The tenant, or null when the call has none.</returns>
    ValueTask<TenantId?> ResolveAsync(TenantResolutionContext context, CancellationToken ct);
}
