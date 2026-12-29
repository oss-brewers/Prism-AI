using PrismRag.Abstractions.Access;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Domain;

/// <summary>
/// An explicit grant of a role on one resource of a workspace to a user or a platform group (FR-ID-024; design document
/// 07, section 3.1). The permission service reads grants after the role matrix with the resource's ownership and sharing
/// scope: a grant adds what its role allows on that resource, never takes anything away, and never lets in someone who is
/// not a member of the workspace. One principal holds at most one grant on a resource; granting again changes its role.
/// </summary>
internal sealed class ResourceGrant : IWorkspaceOwned
{
    /// <summary>The longest resource id.</summary>
    public const int MaximumResourceIdLength = 100;

    public ResourceGrant(Guid id, WorkspaceId workspaceId, ResourceKey resource, string principalKind, Guid principalId, WorkspaceRole role, UserId grantedBy, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        ResourceKind = resource.Kind;
        ResourceId = resource.Id;
        PrincipalKind = principalKind;
        PrincipalId = principalId;
        Role = role;
        GrantedBy = grantedBy;
        CreatedAt = UpdatedAt = now;
    }

    private ResourceGrant()
    {
        ResourceKind = ResourceId = PrincipalKind = string.Empty;
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The kind of resource, one of <see cref="GrantableResources.All"/>.</summary>
    public string ResourceKind { get; private set; }

    public string ResourceId { get; private set; }

    /// <summary><see cref="GrantPrincipalKinds.User"/> or <see cref="GrantPrincipalKinds.Group"/>.</summary>
    public string PrincipalKind { get; private set; }

    /// <summary>The user's or the group's id.</summary>
    public Guid PrincipalId { get; private set; }

    /// <summary>The role on the resource: viewer, editor or admin.</summary>
    public WorkspaceRole Role { get; private set; }

    public UserId GrantedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Changes the role, as granting again does.</summary>
    public void Change(WorkspaceRole role, UserId by, DateTimeOffset now)
    {
        Role = role;
        GrantedBy = by;
        UpdatedAt = now;
    }
}

/// <summary>
/// What a grant's role allows on its resource: a viewer reads and uses it, an editor also changes it and what is in it, an
/// admin also deletes it and changes its sharing and grants. The workspace-level permissions are never granted.
/// </summary>
internal static class GrantMatrix
{
    /// <summary>The roles a grant may hold.</summary>
    public static IReadOnlyList<WorkspaceRole> Roles { get; } = [WorkspaceRole.Viewer, WorkspaceRole.Editor, WorkspaceRole.Admin];

    public static bool Allows(WorkspaceRole role, Permission permission) => permission switch
    {
        Permission.Read => true,
        Permission.Create or Permission.Edit => role.IsAtLeast(WorkspaceRole.Editor),
        Permission.Delete => role.IsAtLeast(WorkspaceRole.Admin),
        _ => false,
    };
}
