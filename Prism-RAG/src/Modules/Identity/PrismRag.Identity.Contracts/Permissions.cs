using System.Linq.Expressions;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Contracts;

/// <summary>
/// The families of action the role matrix decides (product document 02, section 1.1; design document 07, section 3).
/// Each endpoint names the one it needs.
/// </summary>
public enum Permission
{
    /// <summary>Read or use a resource: every member, for a resource shared with the workspace.</summary>
    Read,

    /// <summary>Create a resource in the workspace: editors and above.</summary>
    Create,

    /// <summary>Edit a resource's content or configuration: its owner, or editors and above when it is shared.</summary>
    Edit,

    /// <summary>Delete a resource or change its sharing scope: its owner (an editor or above), or the workspace's owner and admins.</summary>
    Delete,

    /// <summary>Manage model providers, default models, connectors and channels: owners and admins.</summary>
    ManageIntegrations,

    /// <summary>Invite and remove members, change roles, rename the workspace: owners and admins.</summary>
    ManageMembers,

    /// <summary>View usage and the audit log, set the workspace's retention and export it: owners and admins.</summary>
    ViewUsage,

    /// <summary>Delete or transfer the workspace: its owner only.</summary>
    ManageWorkspace,
}

/// <summary>A resource that has an owner and a sharing scope, so that lists can be filtered by them.</summary>
public interface IShareable
{
    /// <summary>The user who created the resource.</summary>
    UserId OwnerUserId { get; }

    /// <summary>Who may see it.</summary>
    SharingScope SharingScope { get; }
}

/// <summary>
/// What a permission is asked for: a resource of a workspace with its owner and sharing scope, or the workspace
/// itself for the workspace-level actions.
/// </summary>
/// <param name="Workspace">The workspace the resource belongs to.</param>
/// <param name="Kind">The kind of resource, such as <c>dataset</c>; <c>workspace</c> for the workspace itself.</param>
/// <param name="Id">The resource's id.</param>
/// <param name="Owner">The resource's owner; none for the workspace itself.</param>
/// <param name="Scope">The resource's sharing scope; none for the workspace itself.</param>
public sealed record ResourceRef(WorkspaceId Workspace, string Kind, string Id, UserId? Owner = null, SharingScope? Scope = null)
{
    /// <summary>The kind of the workspace itself.</summary>
    public const string WorkspaceKind = "workspace";

    /// <summary>The workspace itself, for the workspace-level actions.</summary>
    public static ResourceRef ForWorkspace(WorkspaceId workspace) => new(workspace, WorkspaceKind, workspace.Value.ToString());

    /// <summary>Whether it is the workspace itself rather than a resource in it.</summary>
    public bool IsWorkspace => Kind == WorkspaceKind;

    /// <summary>
    /// The user who uploaded the resource, for a document: they keep read, update and delete on it after losing
    /// access to its dataset or its workspace, and gain access to nothing else (FR-ID-022).
    /// </summary>
    public UserId? Uploader { get; init; }

    /// <summary>
    /// The resource whose explicit grants decide for this one, when not itself: a document's dataset (FR-ID-024). None for
    /// a resource whose own grants decide.
    /// </summary>
    public ResourceKey? GrantSource { get; init; }

    /// <summary>The resource whose grants decide: <see cref="GrantSource"/>, or the resource itself.</summary>
    public ResourceKey GrantKey => GrantSource ?? new ResourceKey(Kind, Id);
}

/// <summary>The outcome of asking for a permission.</summary>
public enum PermissionDecision
{
    /// <summary>The caller may.</summary>
    Allow,

    /// <summary>The caller may see the resource but not do this: answered 403.</summary>
    DenyForbidden,

    /// <summary>The caller may not know the resource exists: answered 404.</summary>
    DenyNotFound,
}

/// <summary>
/// Decides whether the caller may act (design document 07, section 3.1): an active principal, a member of the
/// resource's workspace, with a key's scope and resource scope where a key is used, and the role matrix applied to
/// the resource's sharing scope and owner; then, where those refuse, the explicit grants on the resource to the caller or
/// a group of theirs (FR-ID-024). The Identity module implements it.
/// </summary>
public interface IPermissionService
{
    /// <summary>The decision for the caller, with the key scope the endpoint requires, if any.</summary>
    ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken);

    /// <summary>Whether the caller may.</summary>
    ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>Success, or the error to answer with: forbidden, or not found where the caller may not know the resource exists.</summary>
    ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>The resources of a list query the caller may read: their own, and every one shared with the workspace.</summary>
    IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable;

    /// <summary>
    /// The resources of a list query the caller may read: their own, every one shared with the workspace, and those of
    /// the kind on which the caller or a group of theirs holds a grant (FR-ID-024).
    /// </summary>
    /// <param name="source">The query.</param>
    /// <param name="kind">The kind of resource the query lists, such as <c>dataset</c>.</param>
    /// <param name="granted">The test of a resource whose id is among those given, which the module writes over its own ids.</param>
    /// <param name="cancellationToken">Stops the lookup of the grants.</param>
    ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable;
}

/// <summary>The stable codes of the authorization errors.</summary>
public static class PermissionErrorCodes
{
    /// <summary>The caller's role, or the key's scope, does not allow the action.</summary>
    public const string Forbidden = "permission.forbidden";

    /// <summary>The resource does not exist, or the caller may not know of it.</summary>
    public const string NotFound = "resource.not_found";
}
