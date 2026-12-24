// A sample's authorizer: it grants a caller the permissions its "permission" claims name. A real host maps its identity provider's roles
// or scopes to Prism-Agents' permissions (design 09, section 3); the default registration denies everything.
using System.Security.Claims;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

/// <summary>Grants what the caller's <c>permission</c> claims name.</summary>
internal sealed class ClaimsAuthorizer : IPermissionAuthorizer
{
    /// <summary>A caller with a name and the permissions it holds.</summary>
    public static ClaimsPrincipal Caller(string name, params string[] permissions) => new(new ClaimsIdentity(
        [new Claim("sub", name), new Claim(ClaimTypes.Name, name), .. permissions.Select(p => new Claim("permission", p))], "sample"));

    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(caller.HasClaim("permission", permission));
}
