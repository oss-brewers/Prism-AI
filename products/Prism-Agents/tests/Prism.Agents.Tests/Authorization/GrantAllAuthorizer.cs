using System.Security.Claims;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Authorization;

/// <summary>An authorizer that grants every permission, for tests whose subject is not authorisation (WP-3.6 put every member of tenant
/// administration behind the gate). It counts what it is asked.</summary>
internal sealed class GrantAllAuthorizer : IPermissionAuthorizer
{
    public static GrantAllAuthorizer Instance { get; } = new();

    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(true);
}
