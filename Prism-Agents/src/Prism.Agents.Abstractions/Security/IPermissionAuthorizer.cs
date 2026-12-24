using System.Security.Claims;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>The host's decision whether a caller may do something (design 09, section 6; SEC-10): the host authenticates its callers, and
/// Prism-Agents asks this interface before each operation that a caller outside the host's own code can reach (<see cref="IRunReader"/>,
/// <see cref="IRunControl"/>). The authorizer that Prism-Agents registers grants nothing: a host that registers none can run agents and can use
/// none of those operations. An authorizer that throws refuses.</summary>
public interface IPermissionAuthorizer
{
    /// <summary>Whether the caller holds the permission in the tenant, for the resource where there is one.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="tenant">The tenant the operation acts in, resolved from the caller.</param>
    /// <param name="permission">The permission, one of <see cref="Permissions"/>.</param>
    /// <param name="resource">What the operation acts on, such as a run; none for an operation on the tenant, such as a list.</param>
    /// <param name="ct">Cancels the decision.</param>
    /// <returns>Whether the permission is granted.</returns>
    ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct);
}
