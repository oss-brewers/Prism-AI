using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Members;

/// <summary>Answers the operator's administration of accounts and directory groups, which the Identity module maps (L08, section 2): the
/// workspaces of the people of a page, the workspaces a person alone owns, and the roles directory groups hold. Each reads across workspaces, so
/// each opens a system scope, which is recorded with its reason.</summary>
public sealed class AccountWorkspaces(StudioDataSource source, SystemScope system) : IAccountWorkspaces
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<UserWorkspace>>> OfAsync(IReadOnlyCollection<Guid> users, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        var found = new Dictionary<Guid, List<UserWorkspace>>();
        if (users.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<UserWorkspace>>();
        }

        using (system.Begin("operator.users"))
        {
            // As memberships_of (migration 0015) reads one person: the strongest role of each, directly or through a directory group.
            await using var tx = await source.BeginAsync(cancellationToken);
            await using var read = tx.Command("""
                SELECT r.user_id, w.id, w.name, r.role
                  FROM (SELECT DISTINCT ON (roles.user_id, roles.workspace_id) roles.user_id, roles.workspace_id, roles.role
                          FROM (SELECT m.user_id, m.workspace_id, m.role FROM prism_studio.workspace_members m WHERE m.user_id = ANY(@users)
                                UNION ALL
                                SELECT gm.user_id, g.workspace_id, g.role FROM prism_studio.group_workspace_roles g
                                  JOIN prism_studio.group_members gm ON gm.group_id = g.group_id WHERE gm.user_id = ANY(@users)) roles
                         ORDER BY roles.user_id, roles.workspace_id,
                                  CASE roles.role WHEN 'owner' THEN 4 WHEN 'admin' THEN 3 WHEN 'builder' THEN 2 WHEN 'viewer' THEN 1 ELSE 0 END DESC) r
                  JOIN prism_studio.workspaces w ON w.id = r.workspace_id
                 ORDER BY w.name, w.id
                """);
            read.Parameters.AddWithValue("users", users.ToArray());
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var user = reader.GetGuid(0);
                if (!found.TryGetValue(user, out var workspaces))
                {
                    found[user] = workspaces = [];
                }

                var slug = reader.GetString(1);
                workspaces.Add(new UserWorkspace(slug, slug, reader.GetString(2), Roles.Of(reader.GetString(3)).ToWireName()));
            }
        }

        return found.ToDictionary(entry => entry.Key, entry => (IReadOnlyList<UserWorkspace>)entry.Value);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> OwnedAloneAsync(Guid user, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        using (system.Begin("operator.users"))
        {
            await using var tx = await source.BeginAsync(cancellationToken);
            await using var read = tx.Command("""
                SELECT w.name FROM prism_studio.workspaces w
                 WHERE w.state <> 'deleting'
                   AND EXISTS (SELECT 1 FROM prism_studio.workspace_members m WHERE m.workspace_id = w.id AND m.user_id = @u AND m.role = 'owner')
                   AND NOT EXISTS (SELECT 1 FROM prism_studio.workspace_members m WHERE m.workspace_id = w.id AND m.user_id <> @u AND m.role = 'owner')
                 ORDER BY w.name, w.id
                """);
            read.Parameters.AddWithValue("u", user);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                names.Add(reader.GetString(0));
            }
        }

        return names;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<GroupWorkspaceRole>>> RolesOfGroupsAsync(IReadOnlyCollection<Guid> groups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var found = new Dictionary<Guid, List<GroupWorkspaceRole>>();
        if (groups.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<GroupWorkspaceRole>>();
        }

        using (system.Begin("operator.groups"))
        {
            await using var tx = await source.BeginAsync(cancellationToken);
            await using var read = tx.Command("""
                SELECT r.group_id, w.id, w.name, r.role FROM prism_studio.group_workspace_roles r JOIN prism_studio.workspaces w ON w.id = r.workspace_id
                 WHERE r.group_id = ANY(@groups) ORDER BY w.name, w.id
                """);
            read.Parameters.AddWithValue("groups", groups.ToArray());
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var group = reader.GetGuid(0);
                if (!found.TryGetValue(group, out var roles))
                {
                    found[group] = roles = [];
                }

                roles.Add(new GroupWorkspaceRole(reader.GetString(1), reader.GetString(2), Roles.Of(reader.GetString(3)).ToWireName()));
            }
        }

        return found.ToDictionary(entry => entry.Key, entry => (IReadOnlyList<GroupWorkspaceRole>)entry.Value);
    }
}
