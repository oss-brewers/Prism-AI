using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Domain;

/// <summary>
/// An explicit grant of a role on one resource of a tenant to a user or a group (L09, section 3; FR-ID-024). The authoriser
/// reads grants after the role matrix with the resource's ownership and sharing scope: a grant adds what its role allows on
/// that resource and never takes anything away. One principal holds at most one grant on a resource; granting again
/// changes its role. Taken from the platform's <c>ResourceGrant</c> (C3.4).
/// </summary>
internal sealed class Grant : ITenantOwned
{
    /// <summary>The longest resource id.</summary>
    public const int MaximumResourceIdLength = 100;

    public Grant(Guid id, TenantId tenantId, ResourceKey resource, string principalKind, string principalId, WorkspaceRole role, string grantedBy, DateTimeOffset now)
    {
        Id = id;
        TenantId = tenantId;
        ResourceKind = resource.Kind;
        ResourceId = resource.Id;
        PrincipalKind = principalKind;
        PrincipalId = principalId;
        Role = role;
        GrantedBy = grantedBy;
        CreatedAt = UpdatedAt = now;
    }

    private Grant()
    {
        ResourceKind = ResourceId = PrincipalKind = PrincipalId = GrantedBy = string.Empty;
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public string ResourceKind { get; private set; }

    public string ResourceId { get; private set; }

    /// <summary><see cref="GrantPrincipalKinds.User"/> or <see cref="GrantPrincipalKinds.Group"/>.</summary>
    public string PrincipalKind { get; private set; }

    /// <summary>The user's subject or the group's name, as the identity provider's tokens name them.</summary>
    public string PrincipalId { get; private set; }

    /// <summary>The role on the resource: viewer, editor or admin.</summary>
    public WorkspaceRole Role { get; private set; }

    /// <summary>The subject who granted it, or last changed it.</summary>
    public string GrantedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Changes the role, as granting again does.</summary>
    public void Change(WorkspaceRole role, string by, DateTimeOffset now)
    {
        Role = role;
        GrantedBy = by;
        UpdatedAt = now;
    }
}

/// <summary>
/// What a grant's role allows on its resource: a viewer reads and uses it, an editor also changes it and what is in it, an
/// admin also deletes it and changes its sharing and grants. Tenant-wide permissions are never granted.
/// </summary>
internal static class GrantMatrix
{
    /// <summary>The roles a grant may hold.</summary>
    public static IReadOnlyList<WorkspaceRole> Roles { get; } = [WorkspaceRole.Viewer, WorkspaceRole.Editor, WorkspaceRole.Admin];

    /// <summary>
    /// The role a grant's role name names: the platform's <c>viewer</c>, <c>editor</c> and <c>admin</c>, or L09's
    /// <c>reader</c>, <c>editor</c> and <c>owner</c>, which are the same three.
    /// </summary>
    public static bool TryParse(string? name, out WorkspaceRole role)
    {
        switch (name?.Trim())
        {
            case "reader":
                role = WorkspaceRole.Viewer;
                return true;
            case "owner":
                role = WorkspaceRole.Admin;
                return true;
            default:
                return WorkspaceRoles.TryParse(name, out role) && Roles.Contains(role);
        }
    }

    /// <summary>L09's name of a grant's role: <c>reader</c>, <c>editor</c> or <c>owner</c>.</summary>
    public static string SuiteName(WorkspaceRole role) => role switch
    {
        WorkspaceRole.Viewer => "reader",
        WorkspaceRole.Editor => "editor",
        _ => "owner",
    };

    public static bool Allows(WorkspaceRole role, Permission permission) => permission switch
    {
        Permission.Read => true,
        Permission.Create or Permission.Edit => role.IsAtLeast(WorkspaceRole.Editor),
        Permission.Delete => role.IsAtLeast(WorkspaceRole.Admin),
        _ => false,
    };
}
