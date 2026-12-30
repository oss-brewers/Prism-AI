using System.Globalization;
using System.Text.Json;
using Npgsql;
using Prism.Studio.Canvas;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>A solution or design row, as the services read them.</summary>
internal sealed record SolutionRow(Guid Id, string Slug, string Name, string? Description, Guid Owner, SharingScope Sharing, DateTimeOffset UpdatedAt, Guid UpdatedBy);

internal sealed record DesignRow(Guid Id, Guid Solution, string SolutionSlug, CanvasKind Kind, string Slug, string Name, string? Description, int? Latest, int? Live, Guid Owner,
    SharingScope Sharing, DateTimeOffset UpdatedAt, Guid UpdatedBy, long Revision, SolutionRow SolutionRow);

/// <summary>Solutions and their designs (T5.6; L09, section 2): listed, created with their slugs, renamed and deleted, each checked against
/// <c>design.read</c> and <c>design.edit</c> and their grants (L08, section 3.2). A new design starts with the empty document of its kind as its
/// draft.</summary>
public sealed class SolutionService(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, IUserDirectory directory,
    IStudioAuditor audit, TimeProvider time)
{
    private const string Invalid = "studio.validation";

    /// <summary>The solutions the caller may read, by slug.</summary>
    public async Task<Result<Page<SolutionView>>> ListSolutionsAsync(string? cursor, int limit, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var rows = new List<(SolutionRow Row, int Designs)>();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var read = tx.Command("""
                SELECT s.id, s.slug, s.name, s.description, s.owner_user_id, s.sharing_scope, s.updated_at, s.updated_by,
                       (SELECT count(*) FROM prism_studio.designs d WHERE d.solution_id = s.id AND d.deleted_at IS NULL)
                  FROM prism_studio.solutions s
                 WHERE s.workspace_id = prism_studio.current_workspace() AND s.deleted_at IS NULL AND (@after IS NULL OR s.slug > @after)
                 ORDER BY s.slug
                """);
            read.Parameters.AddWithValue("after", (object?)cursor ?? DBNull.Value);
            read.Parameters["after"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((Solution(reader), (int)reader.GetInt64(8)));
            }
        }

        var visible = new List<(SolutionRow Row, int Designs)>();
        foreach (var row in rows)
        {
            if (await permissions.CheckAsync(principal, Permission.Read, ResourceOf(row.Row), ct))
            {
                visible.Add(row);
                if (visible.Count > limit)
                {
                    break;
                }
            }
        }

        var names = await NamesAsync([.. visible.Select(v => v.Row.UpdatedBy)], ct);
        var page = visible.Take(limit).Select(v => View(v.Row, v.Designs, names)).ToList();
        return new Page<SolutionView>(page, visible.Count > limit ? page[^1].Slug : null);
    }

    /// <summary>Creates a solution, owned by the caller and private to them.</summary>
    public async Task<Result<SolutionView>> CreateSolutionAsync(SolutionBody? body, CancellationToken ct)
    {
        if (CheckSolution(body) is { } refused)
        {
            return refused;
        }

        // The check refuses a body without a name.
        var name = body!.Name!;
        var slug = body.Slug ?? Slugs.From(name, Slugs.Solution);
        var principal = context.RequirePrincipal();
        var by = People.IdOf(principal);
        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        try
        {
            await using var tx = await source.BeginForAsync(principal.Workspace, ct);
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, description, owner_user_id, created_at, updated_at, updated_by)
                VALUES (@id, @w, @slug, @name, @description, @by, @now, @now, @by)
                """);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("slug", slug);
            insert.Parameters.AddWithValue("name", name);
            insert.Parameters.AddWithValue("description", (object?)body.Description ?? DBNull.Value);
            insert.Parameters.AddWithValue("by", by);
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Field("slug", $"The workspace has a solution '{slug}' already.", "taken");
        }

        await AuditAsync("studio.solution.created", DesignResources.Solution, id, ("slug", slug), ct);
        var row = new SolutionRow(id, slug, name, body.Description, by, SharingScope.Private, now, by);
        return View(row, 0, await NamesAsync([by], ct));
    }

    /// <summary>A solution the caller may read.</summary>
    public async Task<Result<SolutionView>> GetSolutionAsync(string slug, CancellationToken ct)
    {
        var found = await ReadableSolutionAsync(slug, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var (row, designs) = found.Value;
        return View(row, designs, await NamesAsync([row.UpdatedBy], ct));
    }

    /// <summary>Renames a solution, or changes its description.</summary>
    public async Task<Result<SolutionView>> RenameSolutionAsync(string slug, RenameBody? body, CancellationToken ct)
    {
        if (Rename(body) is { } bad)
        {
            return bad;
        }

        var found = await ReadableSolutionAsync(slug, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        var by = People.IdOf(principal);
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var update = tx.Command("""
                UPDATE prism_studio.solutions SET name = coalesce(@name, name), description = coalesce(@description, description), updated_at = @now, updated_by = @by WHERE id = @id
                """);
            update.Parameters.AddWithValue("id", found.Value.Row.Id);
            update.Parameters.AddWithValue("name", (object?)body!.Name ?? DBNull.Value);
            update.Parameters.AddWithValue("description", (object?)body.Description ?? DBNull.Value);
            update.Parameters.AddWithValue("now", now);
            update.Parameters.AddWithValue("by", by);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.solution.renamed", DesignResources.Solution, found.Value.Row.Id, ("name", body.Name ?? found.Value.Row.Name), ct);
        var row = found.Value.Row with { Name = body.Name ?? found.Value.Row.Name, Description = body.Description ?? found.Value.Row.Description, UpdatedAt = now, UpdatedBy = by };
        return View(row, found.Value.Designs, await NamesAsync([by], ct));
    }

    /// <summary>Deletes a solution and its designs (they stay in the database, marked deleted, as their versions are kept).</summary>
    public async Task<Result<bool>> DeleteSolutionAsync(string slug, CancellationToken ct)
    {
        var found = await ReadableSolutionAsync(slug, Permission.Delete, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            // The designs deleted with it, whose grants go with the solution's (L08, section 3.2: no grant names what is not there).
            var designs = new List<string>();
            await using (var delete = tx.Command("""
                UPDATE prism_studio.designs SET deleted_at = @now WHERE solution_id = @id AND deleted_at IS NULL RETURNING id;
                """))
            {
                delete.Parameters.AddWithValue("id", found.Value.Row.Id);
                delete.Parameters.AddWithValue("now", time.GetUtcNow());
                await using var reader = await delete.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    designs.Add(reader.GetGuid(0).ToString("D"));
                }
            }

            await using (var delete = tx.Command("UPDATE prism_studio.solutions SET deleted_at = @now WHERE id = @id"))
            {
                delete.Parameters.AddWithValue("id", found.Value.Row.Id);
                delete.Parameters.AddWithValue("now", time.GetUtcNow());
                await delete.ExecuteNonQueryAsync(ct);
            }

            await ResourceGrantRows.RemoveAsync(tx, principal.Workspace, DesignResources.Design, designs, ct);
            await ResourceGrantRows.RemoveAsync(tx, principal.Workspace, DesignResources.Solution, [found.Value.Row.Id.ToString("D")], ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.solution.deleted", DesignResources.Solution, found.Value.Row.Id, ("slug", slug), ct);
        return true;
    }

    /// <summary>The designs of a solution the caller may read.</summary>
    public async Task<Result<Page<DesignView>>> ListDesignsAsync(string solution, CancellationToken ct)
    {
        var found = await ReadableSolutionAsync(solution, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        var rows = await ReadDesignsAsync(principal.Workspace, found.Value.Row, slug: null, ct);
        var visible = new List<DesignRow>();
        foreach (var row in rows)
        {
            if (await permissions.CheckAsync(principal, Permission.Read, ResourceOf(row), ct))
            {
                visible.Add(row);
            }
        }

        var names = await NamesAsync([.. visible.Select(v => v.UpdatedBy)], ct);
        return new Page<DesignView>([.. visible.Select(r => View(r, names))]);
    }

    /// <summary>Creates a design of a kind in a solution, with the empty document of its kind as its draft.</summary>
    public async Task<Result<DesignView>> CreateDesignAsync(string solution, DesignBody? body, CancellationToken ct)
    {
        var found = await ReadableSolutionAsync(solution, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        if (body?.Name is not { Length: >= 1 and <= 100 } name)
        {
            return Field("name", "A design has a name of 1 to 100 characters.");
        }

        if (Kinds.Parse(body.Kind) is not { } kind)
        {
            return Field("kind", "A design's kind is agent, team, flow or context.");
        }

        var slug = body.Slug ?? Slugs.From(name, Slugs.Design);
        if (!Slugs.IsValid(slug, Slugs.Design))
        {
            return Field("slug", $"A design's slug is lower case words joined by single hyphens, starting with a letter, at most {Slugs.Design} characters.");
        }

        var principal = context.RequirePrincipal();
        var created = await InsertDesignAsync(principal, found.Value.Row, kind, slug, name, Empty(kind), ct);
        if (!created.IsSuccess)
        {
            return created.Error;
        }

        await AuditAsync("studio.design.created", DesignResources.Design, created.Value.Id, ("slug", slug), ct);
        return View(created.Value, await NamesAsync([created.Value.UpdatedBy], ct));
    }

    /// <summary>A design the caller may read.</summary>
    public async Task<Result<DesignView>> GetDesignAsync(string solution, string design, CancellationToken ct)
    {
        var found = await FindDesignAsync(solution, design, Permission.Read, ct);
        return found.IsSuccess ? View(found.Value, await NamesAsync([found.Value.UpdatedBy], ct)) : found.Error;
    }

    /// <summary>Renames a design, or changes its description.</summary>
    public async Task<Result<DesignView>> RenameDesignAsync(string solution, string design, RenameBody? body, CancellationToken ct)
    {
        if (Rename(body) is { } bad)
        {
            return bad;
        }

        var found = await FindDesignAsync(solution, design, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        var by = People.IdOf(principal);
        var now = time.GetUtcNow();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using var update = tx.Command("""
                UPDATE prism_studio.designs SET name = coalesce(@name, name), description = coalesce(@description, description), updated_at = @now, updated_by = @by WHERE id = @id
                """);
            update.Parameters.AddWithValue("id", found.Value.Id);
            update.Parameters.AddWithValue("name", (object?)body!.Name ?? DBNull.Value);
            update.Parameters.AddWithValue("description", (object?)body.Description ?? DBNull.Value);
            update.Parameters.AddWithValue("now", now);
            update.Parameters.AddWithValue("by", by);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var row = found.Value with { Name = body.Name ?? found.Value.Name, Description = body.Description ?? found.Value.Description, UpdatedAt = now, UpdatedBy = by };
        return View(row, await NamesAsync([by], ct));
    }

    /// <summary>Why the caller may not create a solution, without creating it: who they are, its name, its description and its slug, as
    /// <see cref="CreateSolutionAsync"/> refuses them. Null when it would be created, unless its slug is taken.</summary>
    internal Error? CheckSolution(SolutionBody? body)
    {
        if (!context.Holds(Permission.Create))
        {
            return Forbidden("design.create");
        }

        if (body?.Name is not { Length: >= 1 and <= 100 } name)
        {
            return Field("name", "A solution has a name of 1 to 100 characters.");
        }

        if (body.Description is { Length: > 2000 })
        {
            return Field("description", "A description has at most 2,000 characters.");
        }

        return Slugs.IsValid(body.Slug ?? Slugs.From(name, Slugs.Solution), Slugs.Solution)
            ? null
            : Field("slug", $"A solution's slug is lower case words joined by single hyphens, starting with a letter, at most {Slugs.Solution} characters.");
    }

    /// <summary>Deletes a design.</summary>
    public async Task<Result<bool>> DeleteDesignAsync(string solution, string design, CancellationToken ct)
    {
        var found = await FindDesignAsync(solution, design, Permission.Delete, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var principal = context.RequirePrincipal();
        await using (var tx = await source.BeginForAsync(principal.Workspace, ct))
        {
            await using (var delete = tx.Command("UPDATE prism_studio.designs SET deleted_at = @now WHERE id = @id"))
            {
                delete.Parameters.AddWithValue("id", found.Value.Id);
                delete.Parameters.AddWithValue("now", time.GetUtcNow());
                await delete.ExecuteNonQueryAsync(ct);
            }

            await ResourceGrantRows.RemoveAsync(tx, principal.Workspace, DesignResources.Design, [found.Value.Id.ToString("D")], ct);
            await tx.CommitAsync(ct);
        }

        await AuditAsync("studio.design.deleted", DesignResources.Design, found.Value.Id, ("slug", design), ct);
        return true;
    }

    /// <summary>A design by its solution's slug and its own, if the caller holds a permission on it; not found otherwise, so that its existence
    /// is not told (L09, section 6).</summary>
    internal async Task<Result<DesignRow>> FindDesignAsync(string solution, string design, Permission permission, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var found = await ReadableSolutionAsync(solution, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error;
        }

        var rows = await ReadDesignsAsync(principal.Workspace, found.Value.Row, design, ct);
        if (rows.Count == 0 || !await permissions.CheckAsync(principal, Permission.Read, ResourceOf(rows[0]), ct))
        {
            return NotFound();
        }

        return permission == Permission.Read || await permissions.CheckAsync(principal, permission, ResourceOf(rows[0]), ct) ? rows[0] : Forbidden(Permissions(permission));
    }

    /// <summary>A solution by its slug, if the caller may read it and holds the permission on it; not found otherwise (L09, section 6).</summary>
    internal async Task<Result<SolutionRow>> FindSolutionAsync(string solution, Permission permission, CancellationToken ct)
    {
        var found = await ReadableSolutionAsync(solution, permission, ct);
        return found.IsSuccess ? found.Value.Row : found.Error;
    }

    /// <summary>A design of a solution as the resolver looks it up (T6.4): missing when the solution or the design is not there or the caller may
    /// not read the solution, not permitted when the caller may not read the design.</summary>
    internal async Task<(LookupState State, DesignRow? Row)> LookupDesignAsync(string solution, string design, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var found = await ReadableSolutionAsync(solution, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return (LookupState.Missing, null);
        }

        var rows = await ReadDesignsAsync(principal.Workspace, found.Value.Row, design, ct);
        if (rows.Count == 0)
        {
            return (LookupState.Missing, null);
        }

        return await permissions.CheckAsync(principal, Permission.Read, ResourceOf(rows[0]), ct) ? (LookupState.Found, rows[0]) : (LookupState.NotPermitted, null);
    }

    /// <summary>A solution's row, when the caller may edit it: where an import adds designs (T12.1).</summary>
    internal async Task<SolutionRow> SolutionRowAsync(string slug, CancellationToken ct)
    {
        var found = await ReadableSolutionAsync(slug, Permission.Edit, ct);
        return found.IsSuccess ? found.Value.Row : throw new InvalidOperationException($"The solution '{slug}' was just made and cannot be read: {found.Error.Message}");
    }

    /// <summary>The designs of a solution, as pass 5 sees them (slug, kind, whether published, what each names).</summary>
    internal async Task<IReadOnlyList<DesignRow>> DesignsOfAsync(WorkspaceId workspace, SolutionRow solution, CancellationToken ct) =>
        await ReadDesignsAsync(workspace, solution, slug: null, ct);

    /// <summary>Creates a design with a document as its draft, in a transaction of its own or one given (an upgrade's pending designs).</summary>
    internal async Task<Result<DesignRow>> InsertDesignAsync(Principal principal, SolutionRow solution, CanvasKind kind, string slug, string name, JsonElement document, CancellationToken ct,
        StudioTransaction? within = null)
    {
        var by = People.IdOf(principal);
        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        var tx = within ?? await source.BeginForAsync(principal.Workspace, ct);
        try
        {
            await using (var insert = tx.Command("""
                INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, owner_user_id, created_at, updated_at, updated_by)
                VALUES (@id, @w, @solution, @kind, @slug, @name, @by, @now, @now, @by);
                INSERT INTO prism_studio.drafts (design_id, workspace_id, document, document_hash, revision, updated_by, updated_at)
                VALUES (@id, @w, @document, @hash, 1, @by, @now);
                """))
            {
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("w", principal.Workspace.Value);
                insert.Parameters.AddWithValue("solution", solution.Id);
                insert.Parameters.AddWithValue("kind", CanvasSchema.Name(kind));
                insert.Parameters.AddWithValue("slug", slug);
                insert.Parameters.AddWithValue("name", name);
                insert.Parameters.AddWithValue("by", by);
                insert.Parameters.AddWithValue("now", now);
                insert.Parameters.Add(new NpgsqlParameter("document", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = document.GetRawText() });
                insert.Parameters.AddWithValue("hash", CanvasWriter.Hash(System.Text.Json.Nodes.JsonNode.Parse(document.GetRawText())!));
                await insert.ExecuteNonQueryAsync(ct);
            }

            if (within is null)
            {
                await tx.CommitAsync(ct);
            }
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Field("slug", $"The solution has a design '{slug}' already.", "taken");
        }
        finally
        {
            if (within is null)
            {
                await tx.DisposeAsync();
            }
        }

        return new DesignRow(id, solution.Id, solution.Slug, kind, slug, name, null, null, null, by, SharingScope.Private, now, by, 1, solution);
    }

    /// <summary>The empty document of a kind.</summary>
    internal static JsonElement Empty(CanvasKind kind) => JsonSerializer.SerializeToElement(new Dictionary<string, object>
    {
        ["schemaVersion"] = CanvasDocument.CurrentSchemaVersion,
        ["kind"] = CanvasSchema.Name(kind),
        ["settings"] = kind == CanvasKind.Team ? new Dictionary<string, string> { ["pattern"] = "supervisor" } : new Dictionary<string, string>(),
        ["variables"] = new Dictionary<string, object[]> { ["conversation"] = [], ["environment"] = [] },
        ["nodes"] = Array.Empty<object>(),
        ["edges"] = Array.Empty<object>(),
        ["layout"] = new Dictionary<string, object>(),
    });

    internal static ResourceRef ResourceOf(SolutionRow row) =>
        new(DesignResources.Solution, row.Id.ToString("D")) { Owner = row.Owner, Sharing = row.Sharing };

    internal static ResourceRef ResourceOf(DesignRow row) =>
        new(DesignResources.Design, row.Id.ToString("D")) { Owner = row.Owner, Sharing = row.Sharing, Parent = ResourceOf(row.SolutionRow) };

    internal async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var people = await directory.FindAsync(ids.Distinct().ToList(), ct);
        return ids.Distinct().ToDictionary(id => id, id => people.TryGetValue(id, out var person) ? person.Name : "Someone");
    }

    internal static PersonView Person(Guid id, IReadOnlyDictionary<Guid, string> names) => new(id.ToString("D"), names.TryGetValue(id, out var name) ? name : "Someone");

    internal static Error NotFound() => StudioErrors.Create(StudioErrors.NotFound, "There is no such solution or design.");

    internal static Error Forbidden(string permission) =>
        new(StudioErrors.AuthForbidden, $"This needs the permission {permission}.", ErrorKind.Forbidden);

    internal static string Permissions(Permission permission) => permission switch
    {
        Permission.Read => "design.read",
        Permission.Delete => "design.delete",
        _ => "design.edit",
    };

    private async Task<Result<(SolutionRow Row, int Designs)>> ReadableSolutionAsync(string slug, Permission permission, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using var read = tx.Command("""
            SELECT s.id, s.slug, s.name, s.description, s.owner_user_id, s.sharing_scope, s.updated_at, s.updated_by,
                   (SELECT count(*) FROM prism_studio.designs d WHERE d.solution_id = s.id AND d.deleted_at IS NULL)
              FROM prism_studio.solutions s WHERE s.workspace_id = prism_studio.current_workspace() AND s.slug = @slug AND s.deleted_at IS NULL
            """);
        read.Parameters.AddWithValue("slug", slug);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return NotFound();
        }

        var row = Solution(reader);
        var designs = (int)reader.GetInt64(8);
        await reader.DisposeAsync();
        if (!await permissions.CheckAsync(principal, Permission.Read, ResourceOf(row), ct))
        {
            return NotFound();
        }

        return permission == Permission.Read || await permissions.CheckAsync(principal, permission, ResourceOf(row), ct) ? (row, designs) : Forbidden(Permissions(permission));
    }

    private async Task<List<DesignRow>> ReadDesignsAsync(WorkspaceId workspace, SolutionRow solution, string? slug, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT d.id, d.kind, d.slug, d.name, d.description, d.latest_version, d.live_version, d.owner_user_id, d.sharing_scope, d.updated_at, d.updated_by, coalesce(f.revision, 0)
              FROM prism_studio.designs d LEFT JOIN prism_studio.drafts f ON f.design_id = d.id
             WHERE d.solution_id = @solution AND d.deleted_at IS NULL AND (@slug IS NULL OR d.slug = @slug)
             ORDER BY d.slug
            """);
        read.Parameters.AddWithValue("solution", solution.Id);
        read.Parameters.AddWithValue("slug", (object?)slug ?? DBNull.Value);
        read.Parameters["slug"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
        await using var reader = await read.ExecuteReaderAsync(ct);
        var rows = new List<DesignRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new DesignRow(reader.GetGuid(0), solution.Id, solution.Slug, Kinds.Parse(reader.GetString(1))!.Value, reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.GetGuid(7), Sharing(reader.GetString(8)), reader.GetFieldValue<DateTimeOffset>(9), reader.GetGuid(10), reader.GetInt64(11), solution));
        }

        return rows;
    }

    private static SolutionRow Solution(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetGuid(4), Sharing(reader.GetString(5)),
            reader.GetFieldValue<DateTimeOffset>(6), reader.GetGuid(7));

    private static SharingScope Sharing(string text) => text == "workspace" ? SharingScope.Workspace : SharingScope.Private;

    private static SolutionView View(SolutionRow row, int designs, IReadOnlyDictionary<Guid, string> names) =>
        new(row.Id, row.Slug, row.Name, designs, 0, row.UpdatedAt, Person(row.UpdatedBy, names))
        {
            Description = row.Description,
            Sharing = row.Sharing == SharingScope.Workspace ? "workspace" : "private",
        };

    private static DesignView View(DesignRow row, IReadOnlyDictionary<Guid, string> names) =>
        new(row.Id, row.Slug, row.Name, row.Kind, row.SolutionSlug, row.Revision, row.UpdatedAt, Person(row.UpdatedBy, names))
        {
            Description = row.Description,
            LatestVersion = row.Latest,
            ActiveVersion = row.Kind == CanvasKind.Context ? row.Live : null,
        };

    private static Error? Rename(RenameBody? body) =>
        body is null || (body.Name is null && body.Description is null) ? Field("name", "A change names a name, a description, or both.")
        : body.Name is { Length: 0 or > 100 } ? Field("name", "A name has 1 to 100 characters.")
        : body.Description is { Length: > 2000 } ? Field("description", "A description has at most 2,000 characters.")
        : null;

    private static Error Field(string field, string message, string code = "invalid") =>
        new(Invalid, message, ErrorKind.Validation) { Fields = [new FieldError(field, code, message)] };

    private async Task AuditAsync(string action, string kind, Guid id, (string Key, string Value) detail, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var (actorKind, actor) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(actorKind, actor, action, kind, id.ToString("D"), "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { [detail.Key] = detail.Value },
        }, ct);
    }
}

/// <summary>The kinds of design by their names in a document and the API.</summary>
internal static class Kinds
{
    public static CanvasKind? Parse(string? name) => Enum.GetValues<CanvasKind>().Cast<CanvasKind?>().FirstOrDefault(k => CanvasSchema.Name(k!.Value) == name);

    public static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
