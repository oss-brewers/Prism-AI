using System.Security.Claims;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>The gate that <see cref="IRunReader"/>, <see cref="IRunControl"/>, <c>ITenantAdministration</c> and <c>IAuditReader</c> call before
/// they act (design 09, section 6; SEC-10), for an adapter that serves callers itself, such as the server package, which checks
/// <c>runs.start</c> for a caller over HTTP (design 11, section 9). It asks the host's <see cref="IPermissionAuthorizer"/> with the same time
/// limit, refuses when the authorizer throws or does not answer, and audits a refusal as <c>authorization.refused</c> in the tenant's chain.
/// The engine registers it; a host does not implement it.</summary>
public interface IPermissionGate
{
    /// <summary>Whether the caller holds the permission; false when the authorizer throws or does not answer in time. Nothing is audited.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant the operation acts in.</param>
    /// <param name="permission">The permission, one of <see cref="Permissions"/>.</param>
    /// <param name="resource">What the operation acts on; none for an operation on the tenant.</param>
    /// <param name="ct">Cancels the decision.</param>
    /// <returns>Whether it is granted.</returns>
    ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct);

    /// <summary>Demands the permission: returns when it is granted, and audits the refusal and throws when it is not.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant the operation acts in.</param>
    /// <param name="permission">The permission, one of <see cref="Permissions"/>.</param>
    /// <param name="resource">What the operation acts on; none for an operation on the tenant.</param>
    /// <param name="ct">Cancels the decision.</param>
    /// <returns>A task that completes when the permission is granted.</returns>
    /// <exception cref="PermissionDeniedException">It is not granted (<c>auth.forbidden</c>).</exception>
    ValueTask DemandAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct);
}
