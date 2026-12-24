using System.Security.Claims;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Host;

/// <summary>The reference host's authoriser (design 09, section 6), over the claims of the caller's bearer token, as Prism Gateway's reference host
/// grants its own permissions:
/// <list type="bullet">
/// <item>a permission the token carries as a <c>prism_permission</c> claim is granted for the tenant of its <c>prism_tenant</c> claim;</item>
/// <item>with <c>prism_operator</c> = <c>true</c> as well, it is granted for every tenant and for the system scope (<c>$system</c>), where the reads
/// across tenants are asked (TEN-14);</item>
/// <item>an operator of the command-line tool in the image, named in <c>Prism:Agents:Host:ToolOperators</c>, is granted everything: the tool's
/// principal is made by the tool itself (its authentication type), never by a token.</item>
/// </list>
/// Without a matching claim nothing is granted.</summary>
/// <param name="settings">The claims' names and the tool's operators.</param>
public sealed class ClaimsPermissionAuthorizer(HostSettings settings) : IPermissionAuthorizer
{
    /// <summary>The authentication type of the principal that <c>prism-agents</c> makes for its <c>--operator</c>.</summary>
    public const string ToolAuthenticationType = "prism-agents-cli";

    /// <inheritdoc />
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return ValueTask.FromResult(IsToolOperator(caller) || IsGranted(caller, tenant, permission));
    }

    private bool IsGranted(ClaimsPrincipal caller, TenantId tenant, string permission)
    {
        var hasPermission = caller.FindAll(settings.PermissionClaim).Any(c => string.Equals(c.Value, permission, StringComparison.Ordinal));
        var operatorWide = string.Equals(caller.FindFirst(settings.OperatorClaim)?.Value, "true", StringComparison.OrdinalIgnoreCase);
        var ownTenant = string.Equals(caller.FindFirst(settings.TenantClaim)?.Value, tenant.Value, StringComparison.Ordinal);
        return hasPermission && (operatorWide || ownTenant);
    }

    private bool IsToolOperator(ClaimsPrincipal caller) =>
        caller.Identities.Any(i => string.Equals(i.AuthenticationType, ToolAuthenticationType, StringComparison.Ordinal))
        && caller.FindFirst("sub")?.Value is { } name
        && settings.ToolOperators.Contains(name, StringComparer.Ordinal);
}
