using System.Security.Claims;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Studio.Planes.InProcess;

/// <summary>Prism-Agents' authoriser in Studio's host (L06, section 2.1): a caller is granted a permission for a tenant when its
/// <c>tenant_id</c> is that tenant and it holds the permission. A plane bug that passed the wrong workspace is refused by the component.</summary>
public sealed class StudioAgentsAuthorizer : IPermissionAuthorizer
{
    /// <inheritdoc />
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return ValueTask.FromResult(caller.FindFirst(ComponentCallers.TenantClaim)?.Value == tenant.Value && caller.HasClaim(ComponentCallers.PermissionClaim, permission));
    }
}

/// <summary>Prism Gateway's authoriser in Studio's host: the same check; a call across tenants (a null tenant) only for a system caller.</summary>
public sealed class StudioGatewayAuthorizer : IGatewayAuthorizer
{
    /// <inheritdoc />
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, string? tenant, string permission, GatewayResource? resource, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var holds = caller.HasClaim(ComponentCallers.PermissionClaim, permission);
        if (tenant is null)
        {
            return ValueTask.FromResult(holds && caller.FindFirst(ComponentCallers.KindClaim)?.Value == "system");
        }

        return ValueTask.FromResult(holds && caller.FindFirst(ComponentCallers.TenantClaim)?.Value == tenant);
    }
}
