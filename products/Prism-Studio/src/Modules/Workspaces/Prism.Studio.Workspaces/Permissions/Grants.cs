using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Members;

namespace Prism.Studio.Workspaces.Permissions;

/// <summary>A resource a grant is on.</summary>
/// <param name="Kind">One of <see cref="ResourceKinds"/>.</param>
/// <param name="Id">Its id.</param>
public sealed record GrantResource(string Kind, string Id);

/// <summary>Who a grant is to: a person, or a directory group.</summary>
/// <param name="Kind"><c>user</c> or <c>group</c>.</param>
/// <param name="Id">The person's or the group's id.</param>
/// <param name="Name">Their name.</param>
public sealed record GrantSubject(string Kind, string Id, string Name);

/// <summary>A grant of a role on one resource (L08, section 3.2).</summary>
/// <param name="Id">The grant.</param>
/// <param name="Resource">What on.</param>
/// <param name="Subject">To whom.</param>
/// <param name="Role"><c>reader</c>, <c>editor</c> or <c>owner</c>.</param>
/// <param name="GrantedBy">The subject of who granted it.</param>
/// <param name="GrantedAt">When.</param>
public sealed record GrantView(string Id, GrantResource Resource, GrantSubject Subject, string Role, string GrantedBy, DateTimeOffset GrantedAt);

/// <summary>A grant to make, or to change when the subject holds one on the resource already.</summary>
/// <param name="ResourceKind">One of <see cref="ResourceKinds"/>.</param>
/// <param name="ResourceId">The resource's id.</param>
/// <param name="SubjectKind"><c>user</c> or <c>group</c>.</param>
/// <param name="SubjectId">The person's or the group's id.</param>
/// <param name="Role"><c>reader</c>, <c>editor</c> or <c>owner</c>.</param>
public sealed record NewGrant(string? ResourceKind, string? ResourceId, string? SubjectKind, string? SubjectId, string? Role);

/// <summary>Grants on resources (L08, section 3.2; T4.3): an administrator or the owner grants on anything; whoever made a resource, and whoever
/// holds a grant of owner on it or on the solution it is in, grants on it. The resource a grant names is the one its module answers
/// (<see cref="IResourceDirectory"/>), with its owner and its parent, and must exist in the workspace. A grant to a person needs them to be a
/// member; one to a group needs a directory group.</summary>
public sealed class GrantService(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, PermissionService cache, MembershipReader memberships,
    IUserDirectory directory, IStudioAuditor audit, TimeProvider time, IEnumerable<IResourceDirectory> resources)
{
    private const string Invalid = "studio.validation";

    private readonly IResourceDirectory[] _resources = [.. resources];

    /// <summary>The grants, optionally on one resource only.</summary>
    public async Task<Result<ItemsPage<GrantView>>> ListAsync(string? resourceKind, string? resourceId, int limit, CancellationToken ct)
    {
        // One resource's grants are read by whoever may grant on it: the resource as its module answers it, or, when it is not there any more, by
        // its name alone, which an administrator and the owner still read.
        var on = resourceKind is { Length: > 0 } && resourceId?.Trim() is { Length: > 0 and <= 200 } named
            ? await ResolveAsync(resourceKind, named, ct) ?? new ResourceRef(resourceKind, named)
            : null;
        if (!await permissions.CheckAsync(context.RequirePrincipal(), Permission.Grant, on, ct))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, on is null
                ? "Only an administrator or the owner reads every grant."
                : "Only an administrator, the owner, or an owner of the resource reads its grants.");
        }

        var rows = new List<GrantRow>();
        await using (var tx = await source.BeginAsync(ct))
        {
            await using var read = tx.Command($"""
                SELECT id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at FROM prism_studio.resource_grants
                 WHERE workspace_id = @w {(on is null ? string.Empty : "AND resource_kind = @k AND resource_id = @i")}
                 ORDER BY resource_kind, resource_id, granted_at LIMIT @limit
                """);
            read.Parameters.AddWithValue("w", context.RequireWorkspace().Value);
            read.Parameters.AddWithValue("limit", limit);
            if (on is not null)
            {
                read.Parameters.AddWithValue("k", on.Kind);
                read.Parameters.AddWithValue("i", on.Id);
            }

            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(Row(reader));
            }
        }

        var names = await NamesAsync(rows, ct);
        return new ItemsPage<GrantView>([.. rows.Select(row => View(row, names))]);
    }

    /// <summary>Grants a role on a resource, or changes the role the subject holds on it.</summary>
    public async Task<Result<GrantView>> GrantAsync(NewGrant? body, CancellationToken ct)
    {
        if (body?.ResourceKind is not { } kind || !ResourceKinds.All.Contains(kind))
        {
            return Field("resourceKind", $"A resource is one of: {string.Join(", ", ResourceKinds.Grantable)}.");
        }

        if (!ResourceKinds.Grantable.Contains(kind))
        {
            return Field("resourceKind", "An MCP server and a sandbox profile take no grants: an administrator or the owner manages them, and every member reads them.",
                "not_grantable");
        }

        if (body.ResourceId?.Trim() is not { Length: > 0 and <= 200 } named)
        {
            return Field("resourceId", "A resource's id has 1 to 200 characters.");
        }

        // The resource as its module answers it: with its owner, so that whoever made it grants on it, and its parent, so that an owner of a
        // solution grants on what is in it. One who may not grant is refused the same whether or not the resource exists, so that its existence is
        // not told (L09, section 6); one who may is told that it does not exist.
        var found = await ResolveAsync(kind, named, ct);
        if (!await permissions.CheckAsync(context.RequirePrincipal(), Permission.Grant, found ?? new ResourceRef(kind, named), ct))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator, the owner, or an owner of the resource grants on it.");
        }

        if (found is null)
        {
            return Field("resourceId", $"The workspace has no {kind.Replace('_', ' ')} '{named}'.", "unknown");
        }

        var id = found.Id;

        if (body.SubjectKind is not ("user" or "group"))
        {
            return Field("subjectKind", "A grant is to a user or a group.");
        }

        if (!Guid.TryParse(body.SubjectId, out var subject))
        {
            return Field("subjectId", "A subject is named by its id.");
        }

        if (!RolePermissions.TryParse(body.Role, out var role))
        {
            return Field("role", "A grant's role is reader, editor or owner.");
        }

        var workspace = context.RequireWorkspace();
        if (body.SubjectKind == "user" && await memberships.OfAsync(subject, workspace, ct) is null)
        {
            return Field("subjectId", "A grant to a person needs them to be a member of the workspace.", "not_a_member");
        }

        GrantRow row;
        await using (var tx = await source.BeginAsync(ct))
        {
            if (body.SubjectKind == "group")
            {
                await using var known = tx.Command("SELECT 1 FROM prism_studio.groups WHERE id = @g");
                known.Parameters.AddWithValue("g", subject);
                if (await known.ExecuteScalarAsync(ct) is null)
                {
                    return Field("subjectId", "There is no such directory group.", "unknown");
                }
            }

            await using var upsert = tx.Command("""
                INSERT INTO prism_studio.resource_grants (id, workspace_id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at)
                VALUES (@id, @w, @k, @i, @pk, @p, @r, @by, @at)
                ON CONFLICT (workspace_id, resource_kind, resource_id, principal_kind, principal_id) DO UPDATE SET role = EXCLUDED.role, granted_by = EXCLUDED.granted_by, granted_at = EXCLUDED.granted_at
                RETURNING id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at
                """);
            upsert.Parameters.AddWithValue("id", Guid.CreateVersion7(time.GetUtcNow()));
            upsert.Parameters.AddWithValue("w", workspace.Value);
            upsert.Parameters.AddWithValue("k", kind);
            upsert.Parameters.AddWithValue("i", id);
            upsert.Parameters.AddWithValue("pk", body.SubjectKind);
            upsert.Parameters.AddWithValue("p", subject);
            upsert.Parameters.AddWithValue("r", role.ToWireName());
            upsert.Parameters.AddWithValue("by", context.RequirePrincipal().Subject);
            upsert.Parameters.AddWithValue("at", time.GetUtcNow());
            await using (var reader = await upsert.ExecuteReaderAsync(ct))
            {
                await reader.ReadAsync(ct);
                row = Row(reader);
            }

            await tx.CommitAsync(ct);
        }

        cache.Forget();
        await AuditAsync("studio.grant.added", row, ct);
        return View(row, await NamesAsync([row], ct));
    }

    /// <summary>Removes a grant.</summary>
    public async Task<Result<bool>> RevokeAsync(string grant, CancellationToken ct)
    {
        var notFound = StudioErrors.Create(StudioErrors.NotFound, "There is no such grant.");
        if (!Guid.TryParse(grant, out var id))
        {
            return notFound;
        }

        GrantRow? row = null;
        await using var tx = await source.BeginAsync(ct);
        await using (var read = tx.Command("""
            SELECT id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at FROM prism_studio.resource_grants WHERE id = @id
            """))
        {
            read.Parameters.AddWithValue("id", id);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                row = Row(reader);
            }
        }

        if (row is null)
        {
            return notFound;
        }

        // Whoever may grant on the resource removes a grant on it; a grant on a resource that is not there any more is removed by its name alone.
        var on = await ResolveAsync(row.Kind, row.Resource, ct) ?? new ResourceRef(row.Kind, row.Resource);
        if (!await permissions.CheckAsync(context.RequirePrincipal(), Permission.Grant, on, ct))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator, the owner, or an owner of the resource removes a grant on it.");
        }

        await using (var delete = tx.Command("DELETE FROM prism_studio.resource_grants WHERE id = @id"))
        {
            delete.Parameters.AddWithValue("id", id);
            await delete.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        cache.Forget();
        await AuditAsync("studio.grant.removed", row, ct);
        return true;
    }

    // The resource a grant names, as the module that owns its kind answers it; null when no module of this host owns the kind, or it has none.
    private async ValueTask<ResourceRef?> ResolveAsync(string kind, string id, CancellationToken ct)
    {
        foreach (var directory in _resources)
        {
            if (directory.Kinds.Contains(kind) && await directory.FindAsync(context.RequireWorkspace(), kind, id, ct) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private async Task AuditAsync(string action, GrantRow row, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, action, row.Kind, row.Resource, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["principal"] = $"{row.SubjectKind}:{row.Subject}", ["role"] = row.Role },
        }, ct);
    }

    private async Task<Dictionary<(string, Guid), string>> NamesAsync(IReadOnlyList<GrantRow> rows, CancellationToken ct)
    {
        var names = new Dictionary<(string, Guid), string>();
        var people = await directory.FindAsync([.. rows.Where(r => r.SubjectKind == "user").Select(r => r.Subject).Distinct()], ct);
        foreach (var (user, person) in people)
        {
            names[("user", user)] = person.Name;
        }

        var groups = rows.Where(r => r.SubjectKind == "group").Select(r => r.Subject).Distinct().ToArray();
        if (groups.Length > 0)
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("SELECT id, display_name FROM prism_studio.groups WHERE id = ANY(@ids)");
            read.Parameters.AddWithValue("ids", groups);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                names[("group", reader.GetGuid(0))] = reader.GetString(1);
            }
        }

        return names;
    }

    private static GrantRow Row(Npgsql.NpgsqlDataReader reader) => new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetGuid(4),
        reader.GetString(5), reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7));

    private static GrantView View(GrantRow row, Dictionary<(string, Guid), string> names) =>
        new(row.Id.ToString(), new GrantResource(row.Kind, row.Resource),
            new GrantSubject(row.SubjectKind, row.Subject.ToString(), names.TryGetValue((row.SubjectKind, row.Subject), out var name) ? name : row.Subject.ToString()),
            row.Role, row.GrantedBy, row.GrantedAt);

    private static Error Field(string field, string message, string code = Invalid) => new(Invalid, message, ErrorKind.Validation) { Fields = [new FieldError(field, code, message)] };

    private sealed record GrantRow(Guid Id, string Kind, string Resource, string SubjectKind, Guid Subject, string Role, string GrantedBy, DateTimeOffset GrantedAt);
}
