using System.Collections.Frozen;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>What a person may do in Studio (L08, section 3.2). A role holds some workspace-wide; a resource's owner and a grant on a resource hold
/// others on that resource only.</summary>
public enum Permission
{
    /// <summary>Read a resource shared with the workspace, or one granted.</summary>
    Read,

    /// <summary>Use the apps open to members.</summary>
    UseApps,

    /// <summary>Create designs, catalogue items and context layers.</summary>
    Create,

    /// <summary>Edit one's own, or one granted.</summary>
    Edit,

    /// <summary>Delete one's own, or one granted as owner.</summary>
    Delete,

    /// <summary>Edit anyone's.</summary>
    EditAny,

    /// <summary>Run a design's tests.</summary>
    RunTests,

    /// <summary>Publish a version.</summary>
    Publish,

    /// <summary>Make a version live.</summary>
    SetLive,

    /// <summary>Read the runs of one's own apps.</summary>
    ReadRuns,

    /// <summary>Read the content of the runs of one's own apps.</summary>
    ReadRunContent,

    /// <summary>Read every run of the workspace.</summary>
    ReadAllRuns,

    /// <summary>Cancel, suspend and resume any run.</summary>
    ControlRuns,

    /// <summary>Decide the approvals assigned to one.</summary>
    DecideAssigned,

    /// <summary>Decide any approval.</summary>
    DecideAny,

    /// <summary>Manage models, secrets, MCP servers, sandboxes and required guardrails.</summary>
    ManageCatalogue,

    /// <summary>Change the workspace's policy and settings.</summary>
    ManagePolicy,

    /// <summary>Manage members, invitations and groups.</summary>
    ManageMembers,

    /// <summary>Manage API keys.</summary>
    ManageKeys,

    /// <summary>Read the workspace's usage.</summary>
    ViewUsage,

    /// <summary>Read and export the audit trail.</summary>
    ReadAudit,

    /// <summary>Grant others a role on a resource: workspace-wide for an administrator, on one resource for its owner or a grant's owner.</summary>
    Grant,

    /// <summary>Delete the workspace.</summary>
    DeleteWorkspace,

    /// <summary>Make or unmake an owner.</summary>
    TransferOwnership,
}

/// <summary>A resource a permission is checked on (L08, section 3.1): its kind and id, its owner and sharing, and its parent, so that a grant on a
/// solution reaches its designs and apps.</summary>
/// <param name="Kind">One of <see cref="ResourceKinds"/>.</param>
/// <param name="Id">Its id.</param>
public sealed record ResourceRef(string Kind, string Id)
{
    /// <summary>The person who owns it, when one does.</summary>
    public Guid? Owner { get; init; }

    /// <summary>Who sees it.</summary>
    public SharingScope Sharing { get; init; }

    /// <summary>What it is in: a design's and an app's solution.</summary>
    public ResourceRef? Parent { get; init; }
}

/// <summary>The kinds of resource that take grants (L02, section 3: <c>resource_grants.resource_kind</c>).</summary>
public static class ResourceKinds
{
    /// <summary>The kinds.</summary>
    public const string Solution = "solution", Design = "design", App = "app", Tool = "tool", McpServer = "mcp_server", Skill = "skill", Prompt = "prompt",
        SandboxProfile = "sandbox_profile", ContextBinding = "context_binding";

    /// <summary>Every kind.</summary>
    public static IReadOnlyList<string> All { get; } = [Solution, Design, App, Tool, McpServer, Skill, Prompt, SandboxProfile, ContextBinding];

    /// <summary>The kinds a grant can be made on. An MCP server and a sandbox profile are not among them: managing them is
    /// <see cref="Permission.ManageCatalogue"/>, which no grant gives (L08, section 3.2), and every member reads them already, so a grant on one
    /// would give nothing.</summary>
    public static IReadOnlyList<string> Grantable { get; } = [Solution, Design, App, Tool, Skill, Prompt, ContextBinding];
}

/// <summary>A module's resources, as a grant names them (L08, sections 3.1 and 3.2): the module that owns a kind answers the resource a grant is on
/// with its owner, its sharing and its parent, as it builds it for its own checks, so that whoever made a resource may grant it and a grant of
/// owner on a solution reaches the designs and apps in it. A resource that is not found does not exist in the workspace.</summary>
public interface IResourceDirectory
{
    /// <summary>The kinds it answers for, of <see cref="ResourceKinds"/>.</summary>
    IReadOnlyCollection<string> Kinds { get; }

    /// <summary>The resource of a kind by its identifier (or, where the kind has one in the workspace, its slug), with the identifier a grant
    /// stores; null when the workspace has none.</summary>
    ValueTask<ResourceRef?> FindAsync(WorkspaceId workspace, string kind, string id, CancellationToken ct);
}

/// <summary>A role on one resource that a grant gives.</summary>
public enum GrantRole
{
    /// <summary>Read it and use it.</summary>
    Reader,

    /// <summary>And edit, test and publish it.</summary>
    Editor,

    /// <summary>And delete it, make a version live and grant it to others.</summary>
    Owner,
}

/// <summary>The role matrix (L08, section 3.2) as one table: what each workspace role holds workspace-wide, what each grant role holds on its
/// resource, and what a resource's owner holds on it.</summary>
public static class RolePermissions
{
    private static readonly Permission[] Viewer = [Permission.Read, Permission.UseApps, Permission.DecideAssigned];

    private static readonly Permission[] Builder =
        [.. Viewer, Permission.Create, Permission.Edit, Permission.Delete, Permission.RunTests, Permission.Publish, Permission.SetLive, Permission.ReadRuns, Permission.ReadRunContent];

    private static readonly Permission[] Admin =
    [
        .. Builder, Permission.EditAny, Permission.ReadAllRuns, Permission.ControlRuns, Permission.DecideAny, Permission.ManageCatalogue, Permission.ManagePolicy,
        Permission.ManageMembers, Permission.ManageKeys, Permission.ViewUsage, Permission.ReadAudit, Permission.Grant,
    ];

    private static readonly Permission[] Owner = [.. Admin, Permission.DeleteWorkspace, Permission.TransferOwnership];

    // What holds on some resources only, unless the role also edits anyone's (EditAny): Read and UseApps on what is shared with the workspace
    // (an app open to members), and Edit, Delete, Publish, SetLive, RunTests and the runs of one's apps on what one owns; a grant adds others.
    private static readonly FrozenSet<Permission> OnSomeOnly = new[]
    {
        Permission.Read, Permission.UseApps, Permission.Edit, Permission.Delete, Permission.Publish, Permission.SetLive, Permission.ReadRuns, Permission.ReadRunContent,
        Permission.RunTests,
    }.ToFrozenSet();

    private static readonly FrozenDictionary<WorkspaceRole, FrozenSet<Permission>> ByRole = new Dictionary<WorkspaceRole, FrozenSet<Permission>>
    {
        [WorkspaceRole.Viewer] = Viewer.ToFrozenSet(),
        [WorkspaceRole.Builder] = Builder.ToFrozenSet(),
        [WorkspaceRole.Admin] = Admin.ToFrozenSet(),
        [WorkspaceRole.Owner] = Owner.ToFrozenSet(),
    }.ToFrozenDictionary();

    private static readonly Permission[] GrantReader = [Permission.Read, Permission.UseApps];
    private static readonly Permission[] GrantEditor = [.. GrantReader, Permission.Edit, Permission.RunTests, Permission.Publish];
    private static readonly Permission[] GrantOwner = [.. GrantEditor, Permission.Delete, Permission.SetLive, Permission.Grant];

    private static readonly Permission[] OwnerOfResource = [.. GrantOwner, Permission.ReadRuns, Permission.ReadRunContent];

    private static readonly FrozenDictionary<GrantRole, FrozenSet<Permission>> ByGrant = new Dictionary<GrantRole, FrozenSet<Permission>>
    {
        [GrantRole.Reader] = GrantReader.ToFrozenSet(),
        [GrantRole.Editor] = GrantEditor.ToFrozenSet(),
        [GrantRole.Owner] = GrantOwner.ToFrozenSet(),
    }.ToFrozenDictionary();

    /// <summary>What a resource's owner holds on it.</summary>
    public static IReadOnlySet<Permission> OfOwner { get; } = OwnerOfResource.ToFrozenSet();

    /// <summary>What a role holds, workspace-wide or on its own resources.</summary>
    public static IReadOnlySet<Permission> Of(WorkspaceRole role) => ByRole[role];

    /// <summary>What a grant role holds on its resource.</summary>
    public static IReadOnlySet<Permission> Of(GrantRole role) => ByGrant[role];

    /// <summary>Whether a role holds a permission on every resource of the workspace: what it holds, less what holds on shared or owned resources
    /// only, unless the role also edits anyone's.</summary>
    public static bool HoldsWorkspaceWide(WorkspaceRole role, Permission permission) =>
        ByRole[role].Contains(permission) && (!OnSomeOnly.Contains(permission) || ByRole[role].Contains(Permission.EditAny));

    /// <summary>The wire name of a grant role.</summary>
    public static string ToWireName(this GrantRole role) => role switch
    {
        GrantRole.Reader => "reader",
        GrantRole.Editor => "editor",
        _ => "owner",
    };

    /// <summary>Reads a grant role's wire name.</summary>
    public static bool TryParse(string? text, out GrantRole role)
    {
        switch (text)
        {
            case "reader":
                role = GrantRole.Reader;
                return true;
            case "editor":
                role = GrantRole.Editor;
                return true;
            case "owner":
                role = GrantRole.Owner;
                return true;
            default:
                role = default;
                return false;
        }
    }
}

/// <summary>The check of L08, section 3.1, without its reads: the role, then ownership, then sharing, then the strongest grant on the resource or its
/// parent. <see cref="IPermissionService"/> reads what it needs and asks this.</summary>
public static class PermissionRules
{
    /// <summary>Decides.</summary>
    /// <param name="role">The person's role in the workspace; null for one who is no member, and for an app, a key or a service.</param>
    /// <param name="user">The person.</param>
    /// <param name="permission">What they would do.</param>
    /// <param name="resource">What on; null for something workspace-wide.</param>
    /// <param name="grants">The strongest grant to the person or one of their groups on each resource, by kind and id.</param>
    public static bool Allows(WorkspaceRole? role, Guid? user, Permission permission, ResourceRef? resource, IReadOnlyDictionary<(string Kind, string Id), GrantRole> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        if (role is not { } held)
        {
            return false;
        }

        if (RolePermissions.HoldsWorkspaceWide(held, permission))
        {
            return true;
        }

        if (resource is null)
        {
            return false;
        }

        if (user is { } person && resource.Owner == person && RolePermissions.OfOwner.Contains(permission) && RolePermissions.Of(held).Contains(Permission.Create))
        {
            return true;
        }

        // Shared with the workspace: every member reads it, and uses it when it is an app open to members.
        if (resource.Sharing == SharingScope.Workspace && permission is Permission.Read or Permission.UseApps)
        {
            return true;
        }

        for (var at = resource; at is not null; at = at.Parent)
        {
            if (grants.TryGetValue((at.Kind, at.Id), out var grant) && RolePermissions.Of(grant).Contains(permission))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Whether a principal may do something, workspace-wide or on a resource (L08, section 3.1). Grants are read once for a request.</summary>
public interface IPermissionService
{
    /// <summary>Whether the principal may. An app, a key and a service hold no role: apps are checked by the app runner (L07, section 8).</summary>
    ValueTask<bool> CheckAsync(Principal principal, Permission permission, ResourceRef? resource, CancellationToken ct);
}

/// <summary>The workspace-wide check on the current work, for services that refuse before they read.</summary>
public static class WorkspacePermissions
{
    /// <summary>Whether the current work is a person's whose role holds the permission workspace-wide; never a key's or an embed token's.</summary>
    public static bool Holds(this IWorkspaceContext context, Permission permission)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Principal is { Kind: PrincipalKind.User } && !context.IsKey && !context.IsEmbed && context.Role is { } role && RolePermissions.HoldsWorkspaceWide(role, permission);
    }

    /// <summary>Whether the current work is a person's whose role holds the permission at least on their own resources.</summary>
    public static bool HoldsOnOwn(this IWorkspaceContext context, Permission permission)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Principal is { Kind: PrincipalKind.User } && !context.IsKey && !context.IsEmbed && context.Role is { } role && RolePermissions.Of(role).Contains(permission);
    }
}
