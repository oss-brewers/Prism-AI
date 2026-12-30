using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Design;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Management;

/// <summary>An app as the management routes read it: the app, the design it serves with its latest version and solution, and the evaluation sets
/// that gate its live version.</summary>
internal sealed record AppRecord(App App, string? DesignSlug, string? DesignKind, int? LatestVersion, string? SolutionSlug, IReadOnlyList<Guid> Gates)
{
    /// <summary>The app's entity tag: its last change, to the microsecond the store keeps.</summary>
    public string Etag => AppRecords.EtagOf(App.UpdatedAt);

    public AppInfoView View() => new()
    {
        Id = App.Id,
        Slug = App.Slug,
        Name = App.Name,
        Kind = AppKinds.Name(App.Kind),
        Design = new AppDesignView(App.DesignId, DesignSlug ?? string.Empty, DesignKind ?? string.Empty, SolutionSlug ?? string.Empty),
        LiveVersion = App.LiveVersion,
        LatestVersion = LatestVersion,
        Differs = LatestVersion is { } latest && App.LiveVersion != latest,
        Enabled = !App.Disabled,
        Access = AppKinds.Name(App.Access),
        UpdatedAt = App.UpdatedAt,
        Etag = Etag,
        EvaluationGates = Gates,
    };
}

/// <summary>Reads apps with their designs, and the checks every management route makes: an app the caller may not see is not found, one they see
/// and may not act on is forbidden with the permission named.</summary>
internal static class AppRecords
{
    private const string Select = """
        SELECT a.id, a.workspace_id, a.solution_id, a.design_id, a.slug, a.name, a.kind, a.live_version, a.access, a.state, a.settings, a.owner_user_id,
               a.created_at, a.updated_at, a.evaluation_gates, d.slug, d.kind, d.latest_version, s.slug
          FROM prism_studio.apps a
          LEFT JOIN prism_studio.designs d ON d.id = a.design_id AND d.deleted_at IS NULL
          LEFT JOIN prism_studio.solutions s ON s.id = d.solution_id AND s.deleted_at IS NULL
        """;

    public static string EtagOf(DateTimeOffset updatedAt) => $"\"{(updatedAt.UtcTicks / 10).ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>The time an entity tag names; null when the header is not one of an app's.</summary>
    public static DateTimeOffset? TimeOf(string? etag)
    {
        var text = etag?.Trim();
        if (text is null || text.Length < 3)
        {
            return null;
        }

        if (text.StartsWith("W/", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        return text[0] == '"' && text[^1] == '"' && long.TryParse(text[1..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var micro) && micro is > 0 and < 300_000_000_000_000_000L
            ? new DateTimeOffset(micro * 10, TimeSpan.Zero)
            : null;
    }

    /// <summary>A time as the store keeps it: to the microsecond.</summary>
    public static DateTimeOffset Micro(DateTimeOffset at) => new(at.UtcTicks - (at.UtcTicks % 10), TimeSpan.Zero);

    public static async Task<AppRecord?> FindAsync(StudioDataSource source, WorkspaceId workspace, string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
        {
            return null;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        return await FindAsync(tx, key, ct);
    }

    public static async Task<AppRecord?> FindAsync(StudioTransaction tx, string key, CancellationToken ct, bool forUpdate = false)
    {
        var byId = Guid.TryParse(key, out var id);
        await using var read = tx.Command($"{Select} WHERE a.workspace_id = prism_studio.current_workspace() AND {(byId ? "a.id = @k" : "a.slug = @k")}{(forUpdate ? " FOR UPDATE OF a" : string.Empty)}");
        read.Parameters.AddWithValue("k", byId ? id : key);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Row(reader) : null;
    }

    public static async Task<List<AppRecord>> ListAsync(StudioTransaction tx, string? after, CancellationToken ct)
    {
        await using var read = tx.Command($"{Select} WHERE a.workspace_id = prism_studio.current_workspace() AND (@after IS NULL OR a.slug > @after) ORDER BY a.slug LIMIT 2000");
        read.Parameters.Add(new NpgsqlParameter("after", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)after ?? DBNull.Value });
        var rows = new List<AppRecord>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(Row(reader));
        }

        return rows;
    }

    private static AppRecord Row(NpgsqlDataReader reader)
    {
        var app = App.Restore(reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5),
            AppKinds.Parse<AppKind>(reader.GetString(6)), reader.IsDBNull(7) ? null : reader.GetInt32(7), AppKinds.Parse<AppAccess>(reader.GetString(8)),
            reader.GetString(9) == "disabled", System.Text.Json.JsonElement.Parse(reader.GetString(10)), reader.GetGuid(11), reader.GetFieldValue<DateTimeOffset>(12),
            reader.GetFieldValue<DateTimeOffset>(13));
        return new AppRecord(app, reader.IsDBNull(15) ? null : reader.GetString(15), reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetInt32(17), reader.IsDBNull(18) ? null : reader.GetString(18), reader.GetFieldValue<Guid[]>(14));
    }

    /// <summary>Whether the caller sees the app: a person who may read or use it; a key or an embed token that may run it.</summary>
    public static async ValueTask<bool> VisibleAsync(IWorkspaceContext context, IPermissionService permissions, App app, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        if (context.IsKey || context.IsEmbed)
        {
            var caller = new Caller(context.IsKey ? CallerKind.ApiKey : CallerKind.Embed, principal) { KeyScope = context.KeyApps };
            return AppRunner.Authorise(caller, app).IsSuccess;
        }

        var resource = AppResources.Of(app);
        return await permissions.CheckAsync(principal, Permission.Read, resource, ct) || await permissions.CheckAsync(principal, Permission.UseApps, resource, ct);
    }

    /// <summary>An app the caller sees and may act on: not found when they do not see it, forbidden with the permission named when they may not act.</summary>
    public static async Task<Result<AppRecord>> RequireAsync(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, string key, Permission permission,
        CancellationToken ct)
    {
        var record = await FindAsync(source, context.RequireWorkspace(), key, ct);
        if (record is null || !await VisibleAsync(context, permissions, record.App, ct))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such app.");
        }

        if (permission is Permission.Read or Permission.UseApps || await permissions.CheckAsync(context.RequirePrincipal(), permission, AppResources.Of(record.App), ct))
        {
            return record;
        }

        return Forbidden(NameOf(permission));
    }

    public static string NameOf(Permission permission) => permission switch
    {
        Permission.Create => "app.create",
        Permission.Delete => "app.delete",
        Permission.SetLive => "app.set_live",
        Permission.Read or Permission.UseApps => "app.read",
        _ => "app.edit",
    };

    public static Error Forbidden(string permission) =>
        StudioErrors.Create(StudioErrors.AuthForbidden, $"This needs the permission {permission}.") with { Details = new Dictionary<string, string> { ["permission"] = permission } };

    public static Error Field(string field, string message, string code = "invalid") =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, code, message)] };

    /// <summary>A person as the app tables record people: a member's own identifier, or a stable one made from another subject.</summary>
    public static Guid PersonOf(Principal principal) =>
        principal.Subject.StartsWith("user:", StringComparison.Ordinal) && Guid.TryParse(principal.Subject["user:".Length..], out var user)
            ? user
            : new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(principal.Subject)).AsSpan(0, 16));

    /// <summary>Writes an audit record in the transaction of the change it records, through the audit outbox.</summary>
    public static async Task AuditAsync(StudioTransaction tx, Principal principal, string action, Guid app, IReadOnlyDictionary<string, string> details, DateTimeOffset at,
        CancellationToken ct)
    {
        var (kind, actor) = AuditActors.Of(principal);
        var entry = new AuditEntry(kind, actor, action, ResourceKinds.App, app.ToString("D"), "success", at) { Details = details };
        await using var insert = tx.Command("INSERT INTO prism_studio.audit_outbox (workspace_id, entry, created_at) VALUES (@w, @entry, @at)");
        insert.Parameters.AddWithValue("w", principal.Workspace.Value);
        insert.Parameters.Add(new NpgsqlParameter("entry", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = System.Text.Json.JsonSerializer.Serialize(entry, OutboxAuditor.Json) });
        insert.Parameters.AddWithValue("at", at);
        await insert.ExecuteNonQueryAsync(ct);
    }

    public static bool TryParse<T>(string? text, out T value)
        where T : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (string.Equals(AppKinds.Name(candidate), text, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }

        value = default;
        return false;
    }
}

/// <summary>The apps of a workspace (T9.3; design 08, section 2.4): listed with their live version, the latest version of their design and whether
/// they differ; read; made for a design; renamed, disabled and enabled, given another access; deleted. Each is checked against the app's
/// permissions and grants (L08, section 3.2); a change of access, a disabling and a deletion are audited.</summary>
public sealed class AppService(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, IAppStore apps, IDesignDrafts designs, TimeProvider time,
    IEvaluationResults? evaluations = null, Planes.IContextPlane? contextPlane = null)
{
    /// <summary>The apps the caller may see, by slug.</summary>
    public async Task<Result<Prism.Studio.Kernel.Paging.Page<AppInfoView>>> ListAsync(string? cursor, int limit, CancellationToken ct)
    {
        List<AppRecord> rows;
        await using (var tx = await source.BeginForAsync(context.RequireWorkspace(), ct))
        {
            rows = await AppRecords.ListAsync(tx, cursor, ct);
        }

        var visible = new List<AppRecord>();
        foreach (var row in rows)
        {
            if (await AppRecords.VisibleAsync(context, permissions, row.App, ct))
            {
                visible.Add(row);
                if (visible.Count > limit)
                {
                    break;
                }
            }
        }

        var page = visible.Take(limit).Select(r => r.View()).ToList();
        return new Prism.Studio.Kernel.Paging.Page<AppInfoView>(page, visible.Count > limit ? page[^1].Slug : null);
    }

    /// <summary>An app the caller may see, by identifier or slug.</summary>
    public async Task<Result<AppInfoView>> GetAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Read, ct);
        return found.IsSuccess ? found.Value!.View() with { Input = await InputAsync(found.Value.App, ct) } : found.Error!;
    }

    // The form the live version's Start node declares (design 04, section 5.3), read from the version's document as it was published; none when
    // the app is not live, when the version has no row (an app of the development command) or when its design declares no form.
    private async Task<AppInputView?> InputAsync(App app, CancellationToken ct)
    {
        if (app.LiveVersion is not { } version)
        {
            return null;
        }

        string? document;
        await using (var tx = await source.BeginForAsync(app.Workspace, ct))
        {
            await using var read = tx.Command("SELECT document::text FROM prism_studio.design_versions WHERE design_id = @design AND number = @number");
            read.Parameters.AddWithValue("design", app.DesignId);
            read.Parameters.AddWithValue("number", version);
            document = await read.ExecuteScalarAsync(ct) as string;
        }

        return document is null ? null : AppInputs.Of(version, document);
    }

    /// <summary>Makes an app of a kind for a design the caller may read, owned by the caller; it is not live until a version is made live.</summary>
    public async Task<Result<AppInfoView>> CreateAsync(CreateAppBody? body, CancellationToken ct)
    {
        if (!context.Holds(Permission.Create))
        {
            return AppRecords.Forbidden(AppRecords.NameOf(Permission.Create));
        }

        if (body?.Name is not { } name || name.Trim().Length is < 1 or > 100)
        {
            return AppRecords.Field("name", "An app has a name of 1 to 100 characters.");
        }

        if (!AppRecords.TryParse<AppKind>(body.Kind, out var kind))
        {
            return AppRecords.Field("kind", "kind is chat, api, schedule, webhook, channel or search.");
        }

        if (AppKinds.Reserved(kind))
        {
            return AppRecords.Field("kind", "The Agent-to-Agent and AG-UI protocols are not built in version 1.0: the kinds a2a and agui are reserved.", "reserved");
        }

        // A search app is offered only where the deployment has a context layer (L07, section 11; T10.6).
        if (kind == AppKind.Search && contextPlane is not { IsAvailable: true })
        {
            return StudioErrors.Create(StudioErrors.ContextNotInstalled, "This deployment has no context layer: the app kind search needs Prism-RAG.");
        }

        var access = AppAccess.Members;
        if (body.Access is not null && !AppRecords.TryParse(body.Access, out access))
        {
            return AppRecords.Field("access", "access is members, named, link or key.");
        }

        var design = await DesignAsync(body.Design, ct);
        if (!design.IsSuccess)
        {
            return design.Error!;
        }

        var principal = context.RequirePrincipal();
        var now = AppRecords.Micro(time.GetUtcNow());
        var slug = body.Slug ?? SlugOf(name);
        var made = App.Create(Guid.CreateVersion7(now), principal.Workspace, design.Value!.SolutionId, design.Value.Id, AppKinds.Parse<DesignKind>(design.Value.Kind), slug, name, kind,
            AppRecords.PersonOf(principal), now);
        if (!made.IsSuccess)
        {
            return made.Error!.Code == StudioErrors.DesignInvalid ? AppRecords.Field("kind", made.Error.Message) : made.Error!;
        }

        made.Value!.SetAccess(access, now);
        if (!await apps.AddAsync(made.Value, ct))
        {
            return AppRecords.Field("slug", $"The workspace has an app '{slug}' already.", "taken");
        }

        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await AppRecords.AuditAsync(tx, principal, CreatedAction, made.Value.Id,
                new Dictionary<string, string> { ["slug"] = slug, ["kind"] = AppKinds.Name(kind), ["design"] = design.Value.Id.ToString("D") }, now, ct);
            await tx.CommitAsync(ct);
        }

        return (await AppRecords.FindAsync(source, principal.Workspace, made.Value.Id.ToString(), ct))!.View();
    }

    /// <summary>The audit action of a new app.</summary>
    public const string CreatedAction = "studio.app.created";

    /// <summary>The audit action of a deleted app.</summary>
    public const string DeletedAction = "studio.app.deleted";

    /// <summary>The audit action of a disabled app.</summary>
    public const string DisabledAction = "studio.app.disabled";

    /// <summary>The audit action of an app enabled again.</summary>
    public const string EnabledAction = "studio.app.enabled";

    /// <summary>The audit action of a change of who may use an app (L08, section 7).</summary>
    public const string AccessChangedAction = "studio.app.access_changed";

    /// <summary>The audit action of a change of the evaluation sets that gate an app's live version (T11.5).</summary>
    public const string GatesChangedAction = "studio.app.gates_changed";

    /// <summary>Renames an app, disables or enables it, or changes who may use it. The live version is not touched: it changes only through
    /// <c>PUT …/live</c>, so that a rename never undoes a version made live meanwhile.</summary>
    public async Task<Result<AppInfoView>> UpdateAsync(string app, UpdateAppBody? body, CancellationToken ct)
    {
        if (body is null || (body.Name is null && body.Enabled is null && body.Access is null && body.EvaluationGates is null))
        {
            return AppRecords.Field("name", "Send a name, enabled, access or evaluationGates.");
        }

        var found = await AppRecords.RequireAsync(source, context, permissions, app, body.EvaluationGates is null ? Permission.Edit : Permission.SetLive, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        if (body.EvaluationGates is not null && (body.Name is not null || body.Enabled is not null || body.Access is not null)
            && !await permissions.CheckAsync(context.RequirePrincipal(), Permission.Edit, AppResources.Of(found.Value!.App), ct))
        {
            return AppRecords.Forbidden(AppRecords.NameOf(Permission.Edit));
        }

        var current = found.Value!.App;
        var gates = found.Value.Gates;
        if (body.EvaluationGates is { } named)
        {
            var resolved = await GatesAsync(current, named, ct);
            if (!resolved.IsSuccess)
            {
                return resolved.Error!;
            }

            gates = resolved.Value!;
        }

        var now = AppRecords.Micro(time.GetUtcNow());
        var name = current.Name;
        if (body.Name is not null)
        {
            var renamed = current.Rename(body.Name, now);
            if (!renamed.IsSuccess)
            {
                return renamed.Error!;
            }

            name = current.Name;
        }

        var access = current.Access;
        if (body.Access is not null && !AppRecords.TryParse(body.Access, out access))
        {
            return AppRecords.Field("access", "access is members, named, link or key.");
        }

        var disabled = body.Enabled is { } enabled ? !enabled : current.Disabled;
        var principal = context.RequirePrincipal();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            var before = await AppRecords.FindAsync(tx, current.Id.ToString(), ct, forUpdate: true);
            if (before is null)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such app.");
            }

            await using (var update = tx.Command("UPDATE prism_studio.apps SET name = @name, state = @state, access = @access, evaluation_gates = @gates, updated_at = @at WHERE id = @id"))
            {
                update.Parameters.AddWithValue("id", current.Id);
                update.Parameters.AddWithValue("name", name);
                update.Parameters.AddWithValue("state", disabled ? "disabled" : "enabled");
                update.Parameters.AddWithValue("access", AppKinds.Name(access));
                update.Parameters.AddWithValue("gates", gates.ToArray());
                update.Parameters.AddWithValue("at", now);
                await update.ExecuteNonQueryAsync(ct);
            }

            if (!gates.SequenceEqual(before.Gates))
            {
                await AppRecords.AuditAsync(tx, principal, GatesChangedAction, current.Id, new Dictionary<string, string>
                {
                    ["from"] = string.Join(',', before.Gates.Select(g => g.ToString("D"))),
                    ["to"] = string.Join(',', gates.Select(g => g.ToString("D"))),
                }, now, ct);
            }

            if (disabled != before.App.Disabled)
            {
                await AppRecords.AuditAsync(tx, principal, disabled ? DisabledAction : EnabledAction, current.Id, new Dictionary<string, string> { ["slug"] = current.Slug }, now, ct);
            }

            if (access != before.App.Access)
            {
                await AppRecords.AuditAsync(tx, principal, AccessChangedAction, current.Id,
                    new Dictionary<string, string> { ["from"] = AppKinds.Name(before.App.Access), ["to"] = AppKinds.Name(access) }, now, ct);
            }

            await tx.CommitAsync(ct);
        }

        return (await AppRecords.FindAsync(source, principal.Workspace, current.Id.ToString(), ct))!.View();
    }

    // The sets an app names in its gate: each one of the workspace's, of the app's design, named once.
    private async Task<Result<IReadOnlyList<Guid>>> GatesAsync(App app, IReadOnlyList<string> named, CancellationToken ct)
    {
        var names = named.Select(n => n?.Trim() ?? string.Empty).ToList();
        if (names.Count > 20 || names.Any(n => n.Length is 0 or > 100))
        {
            return AppRecords.Field("evaluationGates", "evaluationGates names at most 20 evaluation sets, each by its identifier or slug.");
        }

        var found = names.Count == 0 || evaluations is null ? [] : await evaluations.FindSetsAsync(app.Workspace, names, ct);
        var gates = new List<Guid>();
        foreach (var name in names)
        {
            var set = found.FirstOrDefault(s => s.Slug == name || (Guid.TryParse(name, out var id) && s.Id == id));
            if (set is null)
            {
                return AppRecords.Field("evaluationGates", $"There is no evaluation set '{name}'.");
            }

            if (set.Design != app.DesignId)
            {
                return AppRecords.Field("evaluationGates", $"The evaluation set '{set.Slug}' evaluates another design than the app's.");
            }

            if (!gates.Contains(set.Id))
            {
                gates.Add(set.Id);
            }
        }

        return Result.Success<IReadOnlyList<Guid>>(gates);
    }

    /// <summary>Deletes an app, with its sessions and their messages, its attachments and the history of its live version, in one transaction. The
    /// records of its runs stay, for the audit of what ran.</summary>
    public async Task<Result<bool>> DeleteAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Delete, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var principal = context.RequirePrincipal();
        var now = AppRecords.Micro(time.GetUtcNow());
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);

        // What the app's rows take with them in the same transaction (L07, section 2): the messages of its sessions, which are partitioned by month
        // and so have no foreign key to cascade from the sessions; and its attachments through the store, so that the blobs they counted are
        // released. The sessions, schedules, webhooks, channels, embed tokens and live history go by their foreign keys' cascade.
        await PostgreSqlAttachmentStore.DeleteForAppAsync(tx, principal.Workspace, found.Value!.App.Id, ct);
        await using (var messages = tx.Command("""
            DELETE FROM prism_studio.messages
             WHERE workspace_id = @w AND session_id IN (SELECT id FROM prism_studio.sessions WHERE workspace_id = @w AND app_id = @id)
            """))
        {
            messages.Parameters.AddWithValue("w", principal.Workspace.Value);
            messages.Parameters.AddWithValue("id", found.Value.App.Id);
            await messages.ExecuteNonQueryAsync(ct);
        }

        await using (var delete = tx.Command("DELETE FROM prism_studio.apps WHERE id = @id"))
        {
            delete.Parameters.AddWithValue("id", found.Value.App.Id);
            await delete.ExecuteNonQueryAsync(ct);
        }

        // The grants on it go with it (L08, section 3.2: no grant names what is not there).
        await ResourceGrantRows.RemoveAsync(tx, principal.Workspace, ResourceKinds.App, [AppResources.Of(found.Value.App).Id], ct);

        await AppRecords.AuditAsync(tx, principal, DeletedAction, found.Value.App.Id, new Dictionary<string, string> { ["slug"] = found.Value.App.Slug }, now, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // The design of a new app: by its identifier, as solution/design, or by a slug that one design of the workspace has; then found as the caller
    // may read it.
    private async Task<Result<DesignHandle>> DesignAsync(string? design, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(design) || design.Length > 100)
        {
            return AppRecords.Field("design", "Choose the design the app serves.", "required");
        }

        string solution, slug;
        var parts = design.Split('/');
        if (parts.Length == 2)
        {
            (solution, slug) = (parts[0], parts[1]);
        }
        else
        {
            var byId = Guid.TryParse(design, out var id);
            var found = new List<(string Solution, string Design)>();
            await using (var tx = await source.BeginForAsync(context.RequireWorkspace(), ct))
            {
                await using var read = tx.Command($"""
                    SELECT s.slug, d.slug FROM prism_studio.designs d JOIN prism_studio.solutions s ON s.id = d.solution_id AND s.deleted_at IS NULL
                     WHERE d.workspace_id = prism_studio.current_workspace() AND d.deleted_at IS NULL AND {(byId ? "d.id = @k" : "d.slug = @k")} LIMIT 2
                    """);
                read.Parameters.AddWithValue("k", byId ? id : design);
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    found.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            switch (found.Count)
            {
                case 0:
                    return AppRecords.Field("design", $"There is no design '{design}'.", "unknown");
                case > 1:
                    return AppRecords.Field("design", $"More than one solution has a design '{design}': name it as solution/design.", "ambiguous");
            }

            (solution, slug) = found[0];
        }

        var handle = await designs.FindAsync(solution, slug, Permission.Read, ct);
        return handle.IsSuccess ? handle : (handle.Error!.Code == StudioErrors.NotFound ? AppRecords.Field("design", $"There is no design '{design}'.", "unknown") : handle.Error!);
    }

    /// <summary>A slug made from a name: lower-case words joined by single hyphens, starting with a letter, at most 40 characters.</summary>
    public static string SlugOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' || (c is >= '0' and <= '9' && text.Length > 0))
            {
                text.Append(c);
            }
            else if (text.Length > 0 && text[^1] != '-')
            {
                text.Append('-');
            }
        }

        var slug = text.ToString().Trim('-');
        slug = slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
        return slug.Length == 0 ? "app" : slug;
    }
}
