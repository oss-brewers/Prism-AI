using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue;

/// <summary>A catalogue item as a resource a permission is checked on (L08, sections 3.1 and 3.2): a tool, a skill or a prompt with whoever made it
/// as its owner and its sharing, so that a builder changes their own and a grant gives another its role on one; a context binding, shared with
/// the workspace. MCP servers and sandbox profiles are managed with <see cref="Permission.ManageCatalogue"/> alone and take no grants.</summary>
internal static class CatalogueResources
{
    /// <summary>The item's resource: its kind and identifier, whoever made it when their subject names a person, and its sharing.</summary>
    public static ResourceRef Of(string kind, Guid id, string createdBy, bool shared = true) =>
        new(kind, id.ToString("D")) { Owner = PersonOf(createdBy), Sharing = shared ? SharingScope.Workspace : SharingScope.Private };

    /// <summary>A tool's resource.</summary>
    public static ResourceRef Of(Tools.ToolRow row) => Of(ResourceKinds.Tool, row.Id, row.CreatedBy, row.Sharing == "workspace");

    /// <summary>Whether the caller may do something to an item: a person whose role holds the permission on every resource (an administrator and
    /// the owner), who made the item and holds the permission on their own (a builder), or who holds a grant on it that gives the permission.
    /// Without the permission service (a host without the Workspaces module's check) the role and the making alone decide.</summary>
    public static async ValueTask<bool> MayAsync(IWorkspaceContext workspace, IPermissionService? permissions, Permission permission, ResourceRef resource, string createdBy,
        CancellationToken ct)
    {
        if (workspace.Principal is not { Kind: PrincipalKind.User } principal || workspace.IsKey || workspace.IsEmbed)
        {
            return false;
        }

        // One's own, by the subject that made it: a development key's subject names no account, which the check by a person's identifier misses.
        if (createdBy == principal.Subject && workspace.HoldsOnOwn(permission))
        {
            return true;
        }

        return permissions is null ? workspace.Holds(permission) : await permissions.CheckAsync(principal, permission, resource, ct);
    }

    /// <summary>Whether the caller sees a tool: one shared with the workspace, their own, or a private one a role that reads everyone's or a
    /// grant lets them read (L08, section 3.2: a reader reads it and uses it).</summary>
    public static async ValueTask<bool> SeesAsync(IWorkspaceContext workspace, IPermissionService? permissions, Tools.ToolRow row, CancellationToken ct) =>
        workspace.Principal is { } principal
        && (row.SharedWith(principal.Subject) || await MayAsync(workspace, permissions, Permission.Read, Of(row), row.CreatedBy, ct));

    /// <summary>The person a subject names, when it names one by their identifier.</summary>
    public static Guid? PersonOf(string subject) =>
        subject.StartsWith("user:", StringComparison.Ordinal) && Guid.TryParse(subject["user:".Length..], out var person) ? person : null;
}

/// <summary>The module's resources as a grant names them (L08, section 3.2): a tool, a skill and a prompt by its identifier or its slug, and a
/// context binding by its slug, which is its identifier in a grant.</summary>
internal sealed class CatalogueResourceDirectory(StudioDataSource source) : IResourceDirectory
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> Kinds { get; } = [ResourceKinds.Tool, ResourceKinds.Skill, ResourceKinds.Prompt, ResourceKinds.ContextBinding];

    /// <inheritdoc />
    public async ValueTask<ResourceRef?> FindAsync(WorkspaceId workspace, string kind, string id, CancellationToken ct)
    {
        var sql = kind switch
        {
            ResourceKinds.Tool => "SELECT id, created_by, sharing_scope FROM prism_studio.tools",
            ResourceKinds.Skill => "SELECT id, owner_user_id, sharing_scope FROM prism_studio.skills",
            ResourceKinds.Prompt => "SELECT id, created_by, 'workspace' FROM prism_studio.prompts",
            ResourceKinds.ContextBinding => "SELECT slug FROM prism_studio.context_bindings",
            _ => null,
        };
        if (sql is null)
        {
            return null;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        var byId = kind != ResourceKinds.ContextBinding && Guid.TryParse(id, out _);
        await using var read = tx.Command($"{sql} WHERE workspace_id = prism_studio.current_workspace() AND {(byId ? "id = @id" : "slug = @k")}");
        if (byId)
        {
            read.Parameters.AddWithValue("id", Guid.Parse(id));
        }
        else
        {
            read.Parameters.AddWithValue("k", id);
        }

        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        // A binding is shared with the workspace and has no owner, as the forwarding checks it.
        return kind == ResourceKinds.ContextBinding
            ? new ResourceRef(ResourceKinds.ContextBinding, reader.GetString(0)) { Sharing = SharingScope.Workspace }
            : CatalogueResources.Of(kind, reader.GetGuid(0), reader.GetString(1), reader.GetString(2) == "workspace");
    }
}
