using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Members;

namespace Prism.Studio.Workspaces.Permissions;

/// <summary>Where a group comes from.</summary>
public enum GroupSource
{
    /// <summary>Studio's own: its members are set here.</summary>
    [JsonStringEnumMemberName("local")]
    Local,

    /// <summary>An identity provider's: its members come from the provider, at sign-in or through SCIM.</summary>
    [JsonStringEnumMemberName("provider")]
    Provider,
}

/// <summary>A directory group the workspace knows, with the role it holds here, if any (L09, section 3.10).</summary>
/// <param name="Id">The group.</param>
/// <param name="Name">Its name.</param>
/// <param name="Source">Where it comes from.</param>
/// <param name="Role">The role its members hold here: <c>viewer</c>, <c>builder</c> or <c>admin</c>; absent when it holds none.</param>
/// <param name="Members">Its members' ids.</param>
public sealed record GroupView(string Id, string Name, GroupSource Source, string? Role, IReadOnlyList<string> Members);

/// <summary>A group to add to the workspace: a provider's, found by its provider id or name, or made so that the provider's sign-ins match it; or
/// Studio's own, made here.</summary>
public sealed record NewGroup
{
    /// <summary>Its name, or for a provider's group the name or id the provider sends.</summary>
    public string? Name { get; init; }

    /// <summary>Where it comes from; a provider's by default.</summary>
    public GroupSource? Source { get; init; }

    /// <summary>The role its members hold here.</summary>
    public string? Role { get; init; }

    /// <summary>The members of Studio's own group, by user id.</summary>
    public IReadOnlyList<string>? Members { get; init; }
}

/// <summary>A change of a group: its role (null takes the role away; absent leaves it), and the members of Studio's own group.</summary>
public sealed record GroupChange
{
    /// <summary>The role: a string sets it, null takes it away, and leaving it out keeps it.</summary>
    public JsonElement Role { get; init; }

    /// <summary>The members of Studio's own group, by user id; a provider's group takes its members from the provider.</summary>
    public IReadOnlyList<string>? Members { get; init; }
}

/// <summary>The directory groups of a workspace and the roles they hold in it (L08, section 3.2; T4.3). A member of a group holds its role, the
/// strongest of their roles winning (migration 0015's <c>memberships_of</c>). Administrators and the owner manage them.</summary>
public sealed class GroupService(StudioDataSource source, IWorkspaceContext context, IUserDirectory directory, IStudioAuditor audit, TimeProvider time)
{
    private const string Invalid = "studio.validation";

    /// <summary>The workspace's groups, by name.</summary>
    public async Task<Result<ItemsPage<GroupView>>> ListAsync(int limit, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginAsync(ct);
        return new ItemsPage<GroupView>(await ReadAsync(tx, null, limit, ct));
    }

    /// <summary>Adds a group to the workspace, with a role or without.</summary>
    public async Task<Result<GroupView>> AddAsync(NewGroup? body, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        if (body?.Name?.Trim() is not { Length: > 0 and <= 256 } name)
        {
            return Field("name", "A group's name has 1 to 256 characters.");
        }

        var origin = body.Source ?? GroupSource.Provider;
        if (body.Role is { } text && !GroupRole(text, out _))
        {
            return Field("role", "A group's role is viewer, builder or admin.");
        }

        if (origin == GroupSource.Provider && body.Members is { Count: > 0 })
        {
            return Field("members", "A provider's group takes its members from the provider.");
        }

        var members = await MembersAsync(body.Members, ct);
        if (members.IsFailure)
        {
            return members.Error!;
        }

        var workspace = context.RequireWorkspace();
        Guid group;
        await using (var tx = await source.BeginAsync(ct))
        {
            group = origin == GroupSource.Provider ? await ProviderGroupAsync(tx, name, ct) : await NewGroupAsync(tx, name, external: null, ct);
            await using (var known = tx.Command("SELECT 1 FROM prism_studio.workspace_groups WHERE workspace_id = @w AND group_id = @g"))
            {
                known.Parameters.AddWithValue("w", workspace.Value);
                known.Parameters.AddWithValue("g", group);
                if (await known.ExecuteScalarAsync(ct) is not null)
                {
                    return Field("name", "The workspace knows this group already.", "taken");
                }
            }

            await using (var add = tx.Command("INSERT INTO prism_studio.workspace_groups (workspace_id, group_id, added_by, added_at) VALUES (@w, @g, @by, @at)"))
            {
                add.Parameters.AddWithValue("w", workspace.Value);
                add.Parameters.AddWithValue("g", group);
                add.Parameters.AddWithValue("by", context.RequirePrincipal().Subject);
                add.Parameters.AddWithValue("at", time.GetUtcNow());
                await add.ExecuteNonQueryAsync(ct);
            }

            if (body.Role is { } role)
            {
                await SetRoleAsync(tx, group, role, ct);
            }

            await SetMembersAsync(tx, group, members.Value, ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.group.added", group, new() { ["name"] = name, ["role"] = body.Role ?? string.Empty }, ct);
        return await GetAsync(group, ct);
    }

    /// <summary>Changes a group's role here, or the members of Studio's own group.</summary>
    public async Task<Result<GroupView>> ChangeAsync(string group, GroupChange? body, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        if (!Guid.TryParse(group, out var id) || await GetAsync(id, ct) is not { IsSuccess: true } found)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such group in the workspace.");
        }

        var role = body?.Role ?? default;
        if (role.ValueKind == JsonValueKind.String && !GroupRole(role.GetString(), out _))
        {
            return Field("role", "A group's role is viewer, builder or admin.");
        }

        if (role.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
        {
            return Field("role", "A group's role is a string, or null to take it away.");
        }

        if (body?.Members is not null && found.Value.Source == GroupSource.Provider)
        {
            return Field("members", "A provider's group takes its members from the provider.");
        }

        var members = await MembersAsync(body?.Members, ct);
        if (members.IsFailure)
        {
            return members.Error!;
        }

        await using (var tx = await source.BeginAsync(ct))
        {
            if (role.ValueKind == JsonValueKind.String)
            {
                await SetRoleAsync(tx, id, role.GetString()!, ct);
            }
            else if (role.ValueKind == JsonValueKind.Null)
            {
                await using var clear = tx.Command("DELETE FROM prism_studio.group_workspace_roles WHERE workspace_id = @w AND group_id = @g");
                clear.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
                clear.Parameters.AddWithValue("g", id);
                await clear.ExecuteNonQueryAsync(ct);
            }

            if (body?.Members is not null)
            {
                await using var empty = tx.Command("DELETE FROM prism_studio.group_members WHERE group_id = @g");
                empty.Parameters.AddWithValue("g", id);
                await empty.ExecuteNonQueryAsync(ct);
                await SetMembersAsync(tx, id, members.Value, ct);
            }

            await tx.CommitAsync(ct);
        }

        var after = await GetAsync(id, ct);
        await AuditAsync("studio.group.changed", id, new() { ["from"] = found.Value.Role ?? string.Empty, ["to"] = after.Value.Role ?? string.Empty }, ct);
        return after;
    }

    /// <summary>Takes a group out of the workspace, with its role here; the group stays in the directory.</summary>
    public async Task<Result<bool>> RemoveAsync(string group, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        if (!Guid.TryParse(group, out var id) || await GetAsync(id, ct) is not { IsSuccess: true } found)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such group in the workspace.");
        }

        await using (var tx = await source.BeginAsync(ct))
        {
            await using var delete = tx.Command("""
                DELETE FROM prism_studio.group_workspace_roles WHERE workspace_id = @w AND group_id = @g;
                DELETE FROM prism_studio.workspace_groups WHERE workspace_id = @w AND group_id = @g;
                """);
            delete.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            delete.Parameters.AddWithValue("g", id);
            await delete.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.group.removed", id, new() { ["name"] = found.Value.Name, ["role"] = found.Value.Role ?? string.Empty }, ct);
        return true;
    }

    private async Task<Result<GroupView>> GetAsync(Guid group, CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        return (await ReadAsync(tx, group, 1, ct)) is [var view] ? view : StudioErrors.Create(StudioErrors.NotFound, "There is no such group in the workspace.");
    }

    private async Task<List<GroupView>> ReadAsync(StudioTransaction tx, Guid? only, int limit, CancellationToken ct)
    {
        var rows = new List<(Guid Id, string Name, GroupSource Source, string? Role)>();
        await using (var read = tx.Command($"""
            SELECT g.id, g.display_name, g.external_id IS NULL, r.role FROM prism_studio.workspace_groups wg JOIN prism_studio.groups g ON g.id = wg.group_id
              LEFT JOIN prism_studio.group_workspace_roles r ON r.group_id = wg.group_id AND r.workspace_id = wg.workspace_id
             WHERE wg.workspace_id = @w {(only is null ? string.Empty : "AND wg.group_id = @g")} ORDER BY g.display_name LIMIT @limit
            """))
        {
            read.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            read.Parameters.AddWithValue("limit", limit);
            if (only is { } id)
            {
                read.Parameters.AddWithValue("g", id);
            }

            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2) ? GroupSource.Local : GroupSource.Provider, reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        var members = rows.ToDictionary(row => row.Id, _ => new List<string>());
        if (rows.Count > 0)
        {
            await using var people = tx.Command("SELECT group_id, user_id FROM prism_studio.group_members WHERE group_id = ANY(@ids) ORDER BY user_id");
            people.Parameters.AddWithValue("ids", rows.Select(row => row.Id).ToArray());
            await using var reader = await people.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                members[reader.GetGuid(0)].Add(reader.GetGuid(1).ToString());
            }
        }

        return [.. rows.Select(row => new GroupView(row.Id.ToString(), row.Name, row.Source, row.Role, members[row.Id]))];
    }

    // A provider's group by its provider id or name, ignoring case; made, with the name as its provider id, when the directory has none yet, so
    // that the provider's group claim or SCIM finds it.
    private async Task<Guid> ProviderGroupAsync(StudioTransaction tx, string name, CancellationToken ct)
    {
        await using (var find = tx.Command("""
            SELECT id FROM prism_studio.groups WHERE external_id IS NOT NULL AND (lower(external_id) = lower(@n) OR lower(display_name) = lower(@n))
             ORDER BY (lower(external_id) = lower(@n)) DESC, created_at LIMIT 1
            """))
        {
            find.Parameters.AddWithValue("n", name);
            if (await find.ExecuteScalarAsync(ct) is Guid found)
            {
                return found;
            }
        }

        return await NewGroupAsync(tx, name, external: name, ct);
    }

    private async Task<Guid> NewGroupAsync(StudioTransaction tx, string name, string? external, CancellationToken ct)
    {
        var id = Guid.CreateVersion7(time.GetUtcNow());
        await using var insert = tx.Command("INSERT INTO prism_studio.groups (id, display_name, external_id, created_at, updated_at) VALUES (@id, @n, @e, @at, @at)");
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("n", name);
        insert.Parameters.AddWithValue("e", (object?)external ?? DBNull.Value);
        insert.Parameters.AddWithValue("at", time.GetUtcNow());
        await insert.ExecuteNonQueryAsync(ct);
        return id;
    }

    private async Task SetRoleAsync(StudioTransaction tx, Guid group, string role, CancellationToken ct)
    {
        await using var upsert = tx.Command("""
            INSERT INTO prism_studio.group_workspace_roles (group_id, workspace_id, role, granted_at) VALUES (@g, @w, @r, @at)
            ON CONFLICT (group_id, workspace_id) DO UPDATE SET role = EXCLUDED.role, granted_at = EXCLUDED.granted_at
            """);
        upsert.Parameters.AddWithValue("g", group);
        upsert.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
        upsert.Parameters.AddWithValue("r", role);
        upsert.Parameters.AddWithValue("at", time.GetUtcNow());
        await upsert.ExecuteNonQueryAsync(ct);
    }

    private static async Task SetMembersAsync(StudioTransaction tx, Guid group, IReadOnlyList<Guid> members, CancellationToken ct)
    {
        if (members.Count == 0)
        {
            return;
        }

        await using var insert = tx.Command("INSERT INTO prism_studio.group_members (group_id, user_id) SELECT @g, unnest(@users) ON CONFLICT DO NOTHING");
        insert.Parameters.AddWithValue("g", group);
        insert.Parameters.AddWithValue("users", members.ToArray());
        await insert.ExecuteNonQueryAsync(ct);
    }

    // Studio's own group names people who have an account.
    private async Task<Result<IReadOnlyList<Guid>>> MembersAsync(IReadOnlyList<string>? given, CancellationToken ct)
    {
        if (given is null or { Count: 0 })
        {
            return Result.Success<IReadOnlyList<Guid>>([]);
        }

        var ids = new List<Guid>();
        foreach (var text in given)
        {
            if (!Guid.TryParse(text, out var id))
            {
                return Field("members", $"'{text}' is not a person's id.");
            }

            ids.Add(id);
        }

        var known = await directory.FindAsync([.. ids.Distinct()], ct);
        return ids.FirstOrDefault(id => !known.ContainsKey(id)) is var missing && missing != Guid.Empty
            ? Field("members", $"There is no person '{missing}'.", "unknown")
            : Result.Success<IReadOnlyList<Guid>>([.. ids.Distinct()]);
    }

    private async Task AuditAsync(string action, Guid group, Dictionary<string, string> details, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, action, "group", group.ToString(), "success", time.GetUtcNow()) { Details = details }, ct);
    }

    private Error? Refused() => context.Holds(Permission.ManageMembers)
        ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner manages the workspace's groups.");

    private static bool GroupRole(string? text, out WorkspaceRole role) => WorkspaceRoles.TryParse(text ?? string.Empty, out role) && role != WorkspaceRole.Owner;

    private static Error Field(string field, string message, string code = Invalid) => new(Invalid, message, ErrorKind.Validation) { Fields = [new FieldError(field, code, message)] };
}
