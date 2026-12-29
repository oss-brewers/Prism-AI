using Microsoft.AspNetCore.Http;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Members;

namespace Prism.Studio.Workspaces.Permissions;

/// <summary>The check of L08, section 3.1, over the workspace context and <c>resource_grants</c>: the role of the person the request is for (or,
/// for another person, their membership), and the strongest grant to them or one of their directory groups on each resource, read once for a
/// request and kept in its items; outside a request, read for each check.</summary>
public sealed class PermissionService(StudioDataSource source, IWorkspaceContext context, MembershipReader memberships, IHttpContextAccessor? requests = null) : IPermissionService
{
    private static readonly IReadOnlyDictionary<(string Kind, string Id), GrantRole> None = new Dictionary<(string, string), GrantRole>();
    private static readonly object CacheKey = new();

    /// <inheritdoc />
    public async ValueTask<bool> CheckAsync(Principal principal, Permission permission, ResourceRef? resource, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Kind != PrincipalKind.User)
        {
            return false;
        }

        var user = SessionPrincipals.UserOf(principal);
        var role = Same(principal) ? context.Role
            : user is { } other ? (await memberships.OfAsync(other, principal.Workspace, ct))?.Role
            : null;
        if (role is not { } held)
        {
            return false;
        }

        if (resource is null || RolePermissions.HoldsWorkspaceWide(held, permission) || user is not { } person)
        {
            return PermissionRules.Allows(held, user, permission, resource, None);
        }

        return PermissionRules.Allows(held, person, permission, resource, await GrantsAsync(principal.Workspace, person, ct));
    }

    /// <summary>Forgets what was read, after a grant changes in this request.</summary>
    public void Forget() => requests?.HttpContext?.Items.Remove(CacheKey);

    private Dictionary<(WorkspaceId, Guid), IReadOnlyDictionary<(string Kind, string Id), GrantRole>>? Cache()
    {
        if (requests?.HttpContext?.Items is not { } items)
        {
            return null;
        }

        if (items.TryGetValue(CacheKey, out var known) && known is Dictionary<(WorkspaceId, Guid), IReadOnlyDictionary<(string Kind, string Id), GrantRole>> cache)
        {
            return cache;
        }

        var made = new Dictionary<(WorkspaceId, Guid), IReadOnlyDictionary<(string Kind, string Id), GrantRole>>();
        items[CacheKey] = made;
        return made;
    }

    private bool Same(Principal principal) =>
        context.Principal is { } current && current.Workspace == principal.Workspace && current.Subject == principal.Subject && !context.IsKey && !context.IsEmbed;

    private async Task<IReadOnlyDictionary<(string Kind, string Id), GrantRole>> GrantsAsync(WorkspaceId workspace, Guid user, CancellationToken ct)
    {
        var cache = Cache();
        if (cache is not null && cache.TryGetValue((workspace, user), out var known))
        {
            return known;
        }

        var grants = new Dictionary<(string Kind, string Id), GrantRole>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT resource_kind, resource_id, role FROM prism_studio.resource_grants
             WHERE workspace_id = @w AND ((principal_kind = 'user' AND principal_id = @u)
                OR (principal_kind = 'group' AND principal_id IN (SELECT group_id FROM prism_studio.group_members WHERE user_id = @u)))
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("u", user);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (RolePermissions.TryParse(reader.GetString(2), out var role))
            {
                var key = (reader.GetString(0), reader.GetString(1));
                grants[key] = grants.TryGetValue(key, out var held) && held > role ? held : role;
            }
        }

        cache?[(workspace, user)] = grants;
        return grants;
    }
}
