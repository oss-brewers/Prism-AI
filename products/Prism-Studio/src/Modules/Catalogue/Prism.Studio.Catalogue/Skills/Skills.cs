using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Skills;

/// <summary>A skill and its latest version.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Slug">Its slug: the name of its front matter.</param>
/// <param name="Name">Its name, which is its slug.</param>
/// <param name="Description">What it does and when to use it, from its latest version.</param>
/// <param name="LatestVersion">The number of its latest version.</param>
/// <param name="Files">The paths of its latest version's files.</param>
public sealed record SkillView(Guid Id, string Slug, string Name, string Description, int LatestVersion, IReadOnlyList<string> Files)
{
    /// <summary>The latest version's hash, which a publication pins.</summary>
    public string? Version { get; init; }

    /// <summary>Whether the latest version has scripts, which need a sandbox.</summary>
    public bool HasScripts { get; init; }

    /// <summary>When the skill last changed.</summary>
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A file of a version.</summary>
/// <param name="Path">Its path under the skill's folder.</param>
/// <param name="Role"><c>skill</c>, <c>resource</c> or <c>script</c>.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="BlobHash">The SHA-256 of its content.</param>
public sealed record SkillFileView(string Path, string Role, long SizeBytes, string MediaType, string BlobHash);

/// <summary>The difference of two versions, by path.</summary>
/// <param name="Added">The paths only the later version has.</param>
/// <param name="Removed">The paths only the earlier version has.</param>
/// <param name="Changed">The paths both have, with other content.</param>
public sealed record SkillChanges(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed);

/// <summary>A version of a skill.</summary>
/// <param name="Number">Its number, in the order versions were first imported.</param>
/// <param name="Version">Its hash: the SHA-256 of its sorted list of paths and blob hashes.</param>
/// <param name="CreatedBy">Who imported it.</param>
/// <param name="CreatedAt">When.</param>
/// <param name="Files">The paths of its files.</param>
public sealed record SkillVersionView(int Number, string Version, string CreatedBy, DateTimeOffset CreatedAt, IReadOnlyList<string> Files)
{
    /// <summary>Its front matter.</summary>
    public required SkillFrontMatter FrontMatter { get; init; }

    /// <summary>Whether it has scripts, which need a sandbox.</summary>
    public bool HasScripts { get; init; }

    /// <summary>The bytes of all its files.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Its files with their roles, sizes and media types.</summary>
    public IReadOnlyList<SkillFileView> Entries { get; init; } = [];

    /// <summary>The files added, removed and changed against the version before, when there is one.</summary>
    public SkillChanges? Changes { get; init; }
}

/// <summary>A file of the editor's save: its text, or its bytes in base64, or its removal.</summary>
public sealed record SkillFileBody
{
    /// <summary>Its path under the skill's folder.</summary>
    public string? Path { get; init; }

    /// <summary>Its text, as UTF-8.</summary>
    public string? Text { get; init; }

    /// <summary>Its bytes, in base64, for a file that is not text.</summary>
    public string? Base64 { get; init; }

    /// <summary>True to remove the file from the version saved.</summary>
    public bool Remove { get; init; }
}

/// <summary>The body of <c>POST /skills/{skill}/versions</c>: the files an editor changed, over the version it started from.</summary>
public sealed record SkillVersionBody
{
    /// <summary>The number of the version the edit started from.</summary>
    public int? BasedOn { get; init; }

    /// <summary>The files changed, added or removed.</summary>
    public IReadOnlyList<SkillFileBody>? Files { get; init; }
}

/// <summary>The form of <c>POST /skills:import</c>: the archive as <c>file</c>; a folder's files may instead come as several parts, each named by its
/// path.</summary>
/// <param name="File">The archive: a .zip, a .tar or a .tar.gz.</param>
public sealed record SkillImportForm(IFormFile File);

/// <summary>What an import did: the skill, the version it gave, and whether that version is new.</summary>
/// <param name="Skill">The skill.</param>
/// <param name="Version">The version imported.</param>
/// <param name="Created">False when the workspace had that version already.</param>
public sealed record SkillImportOutcome(SkillView Skill, SkillVersionView Version, bool Created);

/// <summary>A workspace's skills (T8.4; STU-CAT-6; L02, section 5): each a folder in versions, a version the SHA-256 of its sorted paths and blob
/// hashes, so that the same folder imported twice is one version. The files are content-addressed blobs that versions count references to; a
/// version deleted gives its references back, and a blob nothing refers to any more goes with it. A member reads; an administrator imports and
/// deletes; a version that a live design version pins is not deleted (<c>studio.catalogue.in_use</c>).</summary>
public sealed class SkillService(StudioDataSource source, IWorkspaceContext workspace, IStudioAuditor audit, TimeProvider time, IPermissionService? permissions = null)
{
    /// <summary>The skills, each with its latest version, in slug order.</summary>
    public async Task<Result<Page<SkillView>>> ListAsync(CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        return Result.Success(new Page<SkillView>(await SkillsAsync(tx, slug: null, ct)));
    }

    /// <summary>A skill with its latest version.</summary>
    public async Task<Result<SkillView>> GetAsync(string slug, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        return (await SkillsAsync(tx, slug, ct)) is [var skill] ? skill : Missing();
    }

    /// <summary>The versions of a skill, the latest first, each with what changed against the one before.</summary>
    public async Task<Result<Page<SkillVersionView>>> VersionsAsync(string slug, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        var versions = await VersionRowsAsync(tx, slug, number: null, ct);
        if (versions.Count == 0)
        {
            return Missing();
        }

        var ordered = versions.OrderBy(v => v.Number).ToList();
        var views = ordered.Select((v, i) => i == 0 ? v : v with { Changes = Diff(ordered[i - 1].Entries, v.Entries) }).Reverse().ToList();
        return Result.Success(new Page<SkillVersionView>(views));
    }

    /// <summary>A version of a skill, with its files.</summary>
    public async Task<Result<SkillVersionView>> GetVersionAsync(string slug, int number, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        return (await VersionRowsAsync(tx, slug, number, ct)) is [var version] ? version : StudioErrors.Create(StudioErrors.NotFound, "There is no such version.");
    }

    /// <summary>The difference of two versions, by path.</summary>
    public async Task<Result<SkillChanges>> DiffAsync(string slug, int from, int to, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        var a = await VersionRowsAsync(tx, slug, from, ct);
        var b = await VersionRowsAsync(tx, slug, to, ct);
        return a is [var before] && b is [var after] ? Diff(before.Entries, after.Entries) : StudioErrors.Create(StudioErrors.NotFound, "There is no such version.");
    }

    /// <summary>A file of a version: its bytes and media type.</summary>
    public async Task<Result<(byte[] Content, string MediaType)>> ReadFileAsync(string slug, int number, string path, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT b.content, f.media_type FROM prism_studio.skills s
              JOIN prism_studio.skill_versions v ON v.skill_id = s.id AND v.number = @n
              JOIN prism_studio.skill_files f ON f.skill_id = v.skill_id AND f.version = v.version AND f.path = @path
              JOIN prism_studio.blobs b ON b.workspace_id = f.workspace_id AND b.hash = f.blob_hash
             WHERE s.workspace_id = prism_studio.current_workspace() AND s.slug = @slug
            """);
        read.Parameters.AddWithValue("slug", slug);
        read.Parameters.AddWithValue("n", number);
        read.Parameters.AddWithValue("path", path);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? ((byte[])reader.GetValue(0), reader.GetString(1))
            : StudioErrors.Create(StudioErrors.NotFound, "The version has no such file.");
    }

    /// <summary>Imports a folder or an archive as a version: a new skill with its first, a new version of a skill of the same name, or, when the
    /// workspace has that version already, nothing new.</summary>
    public async Task<Result<SkillImportOutcome>> ImportAsync(IReadOnlyList<SkillUploadFile> files, CancellationToken ct)
    {
        if (Admin() is { } refused)
        {
            return refused;
        }

        var read = SkillImporter.Read(files);
        return read.IsFailure ? read.Error : await StoreAsync(read.Value, expectedSlug: null, ct);
    }

    /// <summary>An editor's save: the files of the version it started from with the changes applied, imported as any other.</summary>
    public async Task<Result<SkillImportOutcome>> SaveAsync(string slug, SkillVersionBody? body, CancellationToken ct)
    {
        if (await MayAsync(slug, Permission.Edit, ct) is { } refused)
        {
            return refused;
        }

        if (body?.BasedOn is not { } basedOn || body.Files is not { Count: > 0 } changes)
        {
            return Invalid("files", "Give the version the edit started from and the files it changed.");
        }

        var ws = workspace.RequireWorkspace();
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        await using (var tx = await source.BeginForAsync(ws, ct))
        {
            await using var read = tx.Command("""
                SELECT f.path, b.content FROM prism_studio.skills s
                  JOIN prism_studio.skill_versions v ON v.skill_id = s.id AND v.number = @n
                  JOIN prism_studio.skill_files f ON f.skill_id = v.skill_id AND f.version = v.version
                  JOIN prism_studio.blobs b ON b.workspace_id = f.workspace_id AND b.hash = f.blob_hash
                 WHERE s.workspace_id = prism_studio.current_workspace() AND s.slug = @slug
                """);
            read.Parameters.AddWithValue("slug", slug);
            read.Parameters.AddWithValue("n", basedOn);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                files[reader.GetString(0)] = (byte[])reader.GetValue(1);
            }
        }

        if (files.Count == 0)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such version.");
        }

        foreach (var change in changes)
        {
            if (change.Path is not { Length: > 0 } path)
            {
                return Invalid("files", "Each file has a path.");
            }

            if (change.Remove)
            {
                files.Remove(path);
                continue;
            }

            try
            {
                files[path] = change.Text is not null ? System.Text.Encoding.UTF8.GetBytes(change.Text) : Convert.FromBase64String(change.Base64 ?? string.Empty);
            }
            catch (FormatException)
            {
                return Invalid("files", $"The content of '{path}' is not base64.");
            }
        }

        var imported = SkillImporter.Read([.. files.Select(f => new SkillUploadFile(f.Key, f.Value))]);
        return imported.IsFailure ? imported.Error : await StoreAsync(imported.Value, slug, ct);
    }

    /// <summary>Deletes a version, giving back its blobs' references; deleting a skill's last version deletes the skill.</summary>
    public async Task<Result<bool>> DeleteVersionAsync(string slug, int number, CancellationToken ct)
    {
        if (await MayAsync(slug, Permission.Delete, ct) is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        await using var tx = await source.BeginForAsync(ws, ct);
        if (await LockAsync(tx, slug, ct) is not { } skill)
        {
            return Missing();
        }

        string version;
        await using (var find = tx.Command("SELECT version FROM prism_studio.skill_versions WHERE skill_id = @id AND number = @n"))
        {
            find.Parameters.AddWithValue("id", skill.Id);
            find.Parameters.AddWithValue("n", number);
            if (await find.ExecuteScalarAsync(ct) is not string found)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such version.");
            }

            version = found;
        }

        if (await InUseAsync(tx, slug, [version], ct) is { } inUse)
        {
            return inUse;
        }

        await DeleteVersionsAsync(tx, ws, skill.Id, [version], ct);
        await RefreshLatestAsync(tx, skill.Id, ct);

        // When its last version took the skill with it, the grants on it go too (L08, section 3.2: no grant names what is not there).
        await using (var gone = tx.Command("SELECT NOT EXISTS (SELECT 1 FROM prism_studio.skills WHERE id = @id)"))
        {
            gone.Parameters.AddWithValue("id", skill.Id);
            if ((bool)(await gone.ExecuteScalarAsync(ct))!)
            {
                await ResourceGrantRows.RemoveAsync(tx, ws, ResourceKinds.Skill, [skill.Id.ToString("D")], ct);
            }
        }

        await tx.CommitAsync(ct);
        await AuditAsync(slug, $"deleted {number}", ct);
        return true;
    }

    /// <summary>Deletes a skill with all its versions, unless a live design version pins one.</summary>
    public async Task<Result<bool>> DeleteAsync(string slug, CancellationToken ct)
    {
        if (await MayAsync(slug, Permission.Delete, ct) is { } refused)
        {
            return refused;
        }

        var ws = workspace.RequireWorkspace();
        await using var tx = await source.BeginForAsync(ws, ct);
        if (await LockAsync(tx, slug, ct) is not { } skill)
        {
            return Missing();
        }

        var versions = new List<string>();
        await using (var find = tx.Command("SELECT version FROM prism_studio.skill_versions WHERE skill_id = @id"))
        {
            find.Parameters.AddWithValue("id", skill.Id);
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                versions.Add(reader.GetString(0));
            }
        }

        if (await InUseAsync(tx, slug, versions, ct) is { } inUse)
        {
            return inUse;
        }

        await DeleteVersionsAsync(tx, ws, skill.Id, versions, ct);
        await using (var delete = tx.Command("DELETE FROM prism_studio.skills WHERE id = @id"))
        {
            delete.Parameters.AddWithValue("id", skill.Id);
            await delete.ExecuteNonQueryAsync(ct);
        }

        // The grants on it go with it (L08, section 3.2: no grant names what is not there).
        await ResourceGrantRows.RemoveAsync(tx, ws, ResourceKinds.Skill, [skill.Id.ToString("D")], ct);
        await tx.CommitAsync(ct);
        await AuditAsync(slug, "deleted", ct);
        return true;
    }

    /// <summary>The difference of two lists of files, by path.</summary>
    public static SkillChanges Diff(IReadOnlyList<SkillFileView> before, IReadOnlyList<SkillFileView> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var a = before.ToDictionary(f => f.Path, f => f.BlobHash, StringComparer.Ordinal);
        var b = after.ToDictionary(f => f.Path, f => f.BlobHash, StringComparer.Ordinal);
        return new SkillChanges(
            [.. b.Keys.Where(p => !a.ContainsKey(p)).Order(StringComparer.Ordinal)],
            [.. a.Keys.Where(p => !b.ContainsKey(p)).Order(StringComparer.Ordinal)],
            [.. b.Where(p => a.TryGetValue(p.Key, out var hash) && hash != p.Value).Select(p => p.Key).Order(StringComparer.Ordinal)]);
    }

    private async Task<Result<SkillImportOutcome>> StoreAsync(ImportedSkill skill, string? expectedSlug, CancellationToken ct)
    {
        var slug = skill.FrontMatter.Name;
        if (expectedSlug is not null && expectedSlug != slug)
        {
            return new Error("studio.validation", $"The front matter names the skill '{slug}', not '{expectedSlug}'.", ErrorKind.Validation)
            {
                Fields = [new FieldError("frontMatter.name", "renamed", "A skill's name is its slug: import a skill of another name instead.")],
            };
        }

        var principal = workspace.RequirePrincipal();
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var upsert = tx.Command("""
            INSERT INTO prism_studio.skills (id, workspace_id, slug, description, owner_user_id, created_at, updated_at) VALUES (@id, @w, @slug, @description, @by, @now, @now)
            ON CONFLICT (workspace_id, slug) DO NOTHING
            """))
        {
            upsert.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
            upsert.Parameters.AddWithValue("w", principal.Workspace.Value);
            upsert.Parameters.AddWithValue("slug", slug);
            upsert.Parameters.AddWithValue("description", skill.FrontMatter.Description);
            upsert.Parameters.AddWithValue("by", principal.Subject);
            upsert.Parameters.AddWithValue("now", now);
            await upsert.ExecuteNonQueryAsync(ct);
        }

        var (Id, LatestNumber) = (await LockAsync(tx, slug, ct))!.Value;
        int number;
        bool created;
        await using (var existing = tx.Command("SELECT number FROM prism_studio.skill_versions WHERE skill_id = @id AND version = @v"))
        {
            existing.Parameters.AddWithValue("id", Id);
            existing.Parameters.AddWithValue("v", skill.Version);
            var found = await existing.ExecuteScalarAsync(ct);
            created = found is null;
            number = found is int n ? n : LatestNumber + 1;
        }

        if (created)
        {
            await InsertVersionAsync(tx, principal, Id, number, skill, now, ct);
            await using var latest = tx.Command("""
                UPDATE prism_studio.skills SET latest_version = @v, latest_number = @n, description = @description, updated_at = @now WHERE id = @id
                """);
            latest.Parameters.AddWithValue("id", Id);
            latest.Parameters.AddWithValue("v", skill.Version);
            latest.Parameters.AddWithValue("n", number);
            latest.Parameters.AddWithValue("description", skill.FrontMatter.Description);
            latest.Parameters.AddWithValue("now", now);
            await latest.ExecuteNonQueryAsync(ct);
        }

        var view = (await SkillsAsync(tx, slug, ct)).Single();
        var version = (await VersionRowsAsync(tx, slug, number, ct)).Single();
        await tx.CommitAsync(ct);
        if (created)
        {
            await AuditAsync(slug, skill.Version, ct);
        }

        return new SkillImportOutcome(view, version, created);
    }

    private static async Task InsertVersionAsync(StudioTransaction tx, Principal principal, Guid skillId, int number, ImportedSkill skill, DateTimeOffset now, CancellationToken ct)
    {
        await using (var version = tx.Command("""
            INSERT INTO prism_studio.skill_versions (skill_id, version, workspace_id, number, front_matter, has_scripts, size_bytes, created_by, created_at)
            VALUES (@id, @v, @w, @n, @front, @scripts, @size, @by, @now)
            """))
        {
            version.Parameters.AddWithValue("id", skillId);
            version.Parameters.AddWithValue("v", skill.Version);
            version.Parameters.AddWithValue("w", principal.Workspace.Value);
            version.Parameters.AddWithValue("n", number);
            version.Parameters.Add(new NpgsqlParameter("front", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(skill.FrontMatter, PlanJson.Options) });
            version.Parameters.AddWithValue("scripts", skill.HasScripts);
            version.Parameters.AddWithValue("size", skill.SizeBytes);
            version.Parameters.AddWithValue("by", principal.Subject);
            version.Parameters.AddWithValue("now", now);
            await version.ExecuteNonQueryAsync(ct);
        }

        foreach (var file in skill.Files)
        {
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.skill_files (skill_id, version, path, workspace_id, role, blob_hash, size_bytes, media_type) VALUES (@id, @v, @path, @w, @role, @hash, @size, @media)
                """);
            insert.Parameters.AddWithValue("id", skillId);
            insert.Parameters.AddWithValue("v", skill.Version);
            insert.Parameters.AddWithValue("path", file.Path);
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("role", file.Role);
            insert.Parameters.AddWithValue("hash", file.BlobHash);
            insert.Parameters.AddWithValue("size", (long)file.Content.Length);
            insert.Parameters.AddWithValue("media", file.MediaType);
            await insert.ExecuteNonQueryAsync(ct);
        }

        // One reference to each distinct blob of the version: its files' and its list's, whose hash is the version.
        var blobs = skill.Files.Select(f => (f.BlobHash, f.MediaType, f.Content)).Append((skill.Version, "text/plain", skill.List)).DistinctBy(b => b.Item1);
        foreach (var (hash, media, content) in blobs)
        {
            await using var blob = tx.Command("""
                INSERT INTO prism_studio.blobs (workspace_id, hash, size_bytes, media_type, content, reference_count, created_at) VALUES (@w, @hash, @size, @media, @content, 1, @now)
                ON CONFLICT (workspace_id, hash) DO UPDATE SET reference_count = prism_studio.blobs.reference_count + 1
                """);
            blob.Parameters.AddWithValue("w", principal.Workspace.Value);
            blob.Parameters.AddWithValue("hash", hash);
            blob.Parameters.AddWithValue("size", (long)content.Length);
            blob.Parameters.AddWithValue("media", media);
            blob.Parameters.AddWithValue("content", content.ToArray());
            blob.Parameters.AddWithValue("now", now);
            await blob.ExecuteNonQueryAsync(ct);
        }
    }

    // Gives back each version's references (its files' blobs and its list) and deletes a blob nothing refers to any more; the files go with the
    // versions.
    private static async Task DeleteVersionsAsync(StudioTransaction tx, WorkspaceId ws, Guid skillId, IReadOnlyList<string> versions, CancellationToken ct)
    {
        foreach (var version in versions)
        {
            var hashes = new List<string> { version };
            await using (var files = tx.Command("SELECT DISTINCT blob_hash FROM prism_studio.skill_files WHERE skill_id = @id AND version = @v"))
            {
                files.Parameters.AddWithValue("id", skillId);
                files.Parameters.AddWithValue("v", version);
                await using var reader = await files.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    hashes.Add(reader.GetString(0));
                }
            }

            await using (var delete = tx.Command("DELETE FROM prism_studio.skill_versions WHERE skill_id = @id AND version = @v"))
            {
                delete.Parameters.AddWithValue("id", skillId);
                delete.Parameters.AddWithValue("v", version);
                await delete.ExecuteNonQueryAsync(ct);
            }

            await using var release = tx.Command("""
                UPDATE prism_studio.blobs SET reference_count = reference_count - 1 WHERE workspace_id = @w AND hash = ANY(@hashes);
                DELETE FROM prism_studio.blobs WHERE workspace_id = @w AND hash = ANY(@hashes) AND reference_count <= 0;
                """);
            release.Parameters.AddWithValue("w", ws.Value);
            release.Parameters.AddWithValue("hashes", hashes.Distinct(StringComparer.Ordinal).ToArray());
            await release.ExecuteNonQueryAsync(ct);
        }
    }

    // The latest version is the highest number left; a skill without versions is deleted.
    private static async Task RefreshLatestAsync(StudioTransaction tx, Guid skillId, CancellationToken ct)
    {
        await using var refresh = tx.Command("""
            UPDATE prism_studio.skills s SET latest_version = v.version, latest_number = v.number, description = v.front_matter->>'description'
              FROM (SELECT version, number, front_matter FROM prism_studio.skill_versions WHERE skill_id = @id ORDER BY number DESC LIMIT 1) v
             WHERE s.id = @id;
            DELETE FROM prism_studio.skills s WHERE s.id = @id AND NOT EXISTS (SELECT 1 FROM prism_studio.skill_versions WHERE skill_id = @id);
            """);
        refresh.Parameters.AddWithValue("id", skillId);
        await refresh.ExecuteNonQueryAsync(ct);
    }

    // The design versions that are live or latest and pin one of the versions: a skill they run with is not taken from under them.
    private static async Task<Error?> InUseAsync(StudioTransaction tx, string slug, IReadOnlyList<string> versions, CancellationToken ct)
    {
        await using var read = tx.Command("""
            SELECT so.slug, d.slug, v.number FROM prism_studio.design_versions v
              JOIN prism_studio.designs d ON d.id = v.design_id AND d.deleted_at IS NULL AND v.number IN (d.latest_version, d.live_version)
              JOIN prism_studio.solutions so ON so.id = d.solution_id AND so.deleted_at IS NULL
             WHERE v.workspace_id = prism_studio.current_workspace() AND v.pins->'skills'->>@slug = ANY(@versions)
             ORDER BY so.slug, d.slug, v.number
            """);
        read.Parameters.AddWithValue("slug", slug);
        read.Parameters.AddWithValue("versions", versions.ToArray());
        await using var reader = await read.ExecuteReaderAsync(ct);
        var users = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            users.Add($"{reader.GetString(0)}/{reader.GetString(1)}@{reader.GetInt32(2)}");
        }

        return users.Count == 0
            ? null
            : StudioErrors.Create(StudioErrors.CatalogueInUse, $"The skill '{slug}' is pinned by {string.Join(", ", users)}.") with
            {
                Details = new Dictionary<string, string> { ["kind"] = "skill", ["name"] = slug, ["versions"] = string.Join(",", users) },
            };
    }

    private static async Task<(Guid Id, int LatestNumber)?> LockAsync(StudioTransaction tx, string slug, CancellationToken ct)
    {
        await using var read = tx.Command("SELECT id, latest_number FROM prism_studio.skills WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug FOR UPDATE");
        read.Parameters.AddWithValue("slug", slug);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetInt32(1)) : null;
    }

    private static async Task<List<SkillView>> SkillsAsync(StudioTransaction tx, string? slug, CancellationToken ct)
    {
        await using var read = tx.Command("""
            SELECT s.id, s.slug, s.description, s.latest_number, s.latest_version, s.updated_at, coalesce(v.has_scripts, false),
                   coalesce((SELECT array_agg(f.path ORDER BY f.path) FROM prism_studio.skill_files f WHERE f.skill_id = s.id AND f.version = s.latest_version), '{}')
              FROM prism_studio.skills s LEFT JOIN prism_studio.skill_versions v ON v.skill_id = s.id AND v.version = s.latest_version
             WHERE s.workspace_id = prism_studio.current_workspace() AND (@slug IS NULL OR s.slug = @slug)
             ORDER BY s.slug
            """);
        read.Parameters.Add(new NpgsqlParameter("slug", NpgsqlDbType.Text) { Value = (object?)slug ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        var skills = new List<SkillView>();
        while (await reader.ReadAsync(ct))
        {
            skills.Add(new SkillView(reader.GetGuid(0), reader.GetString(1), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetFieldValue<string[]>(7))
            {
                Version = reader.IsDBNull(4) ? null : reader.GetString(4),
                UpdatedAt = reader.GetFieldValue<DateTimeOffset>(5),
                HasScripts = reader.GetBoolean(6),
            });
        }

        return skills;
    }

    private static async Task<List<SkillVersionView>> VersionRowsAsync(StudioTransaction tx, string slug, int? number, CancellationToken ct)
    {
        var versions = new List<SkillVersionView>();
        await using (var read = tx.Command("""
            SELECT v.number, v.version, v.created_by, v.created_at, v.front_matter, v.has_scripts, v.size_bytes FROM prism_studio.skills s
              JOIN prism_studio.skill_versions v ON v.skill_id = s.id
             WHERE s.workspace_id = prism_studio.current_workspace() AND s.slug = @slug AND (@n IS NULL OR v.number = @n)
             ORDER BY v.number
            """))
        {
            read.Parameters.AddWithValue("slug", slug);
            read.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Integer) { Value = (object?)number ?? DBNull.Value });
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                versions.Add(new SkillVersionView(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3), [])
                {
                    FrontMatter = JsonSerializer.Deserialize<SkillFrontMatter>(reader.GetString(4), PlanJson.Options)!,
                    HasScripts = reader.GetBoolean(5),
                    SizeBytes = reader.GetInt64(6),
                });
            }
        }

        if (versions.Count == 0)
        {
            return versions;
        }

        var files = new Dictionary<string, List<SkillFileView>>(StringComparer.Ordinal);
        await using (var read = tx.Command("""
            SELECT f.version, f.path, f.role, f.size_bytes, f.media_type, f.blob_hash FROM prism_studio.skills s
              JOIN prism_studio.skill_files f ON f.skill_id = s.id AND f.version = ANY(@versions)
             WHERE s.workspace_id = prism_studio.current_workspace() AND s.slug = @slug
             ORDER BY f.path
            """))
        {
            read.Parameters.AddWithValue("slug", slug);
            read.Parameters.AddWithValue("versions", versions.Select(v => v.Version).ToArray());
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var version = reader.GetString(0);
                if (!files.TryGetValue(version, out var list))
                {
                    files[version] = list = [];
                }

                list.Add(new SkillFileView(reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetString(4), reader.GetString(5)));
            }
        }

        return [.. versions.Select(v => files.GetValueOrDefault(v.Version) is { } list ? v with { Files = [.. list.Select(f => f.Path)], Entries = list } : v)];
    }

    private async Task AuditAsync(string slug, string after, CancellationToken ct)
    {
        var principal = workspace.RequirePrincipal();
        var (kind, id) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, id, "studio.catalogue.changed", "skill", slug, "success", time.GetUtcNow())
        {
            Details = new Dictionary<string, string> { ["after"] = after },
        }, ct);
    }

    private Error? Member() => workspace.Principal is null || workspace.IsKey || workspace.IsEmbed
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member reads the workspace's skills.")
        : null;

    // Whether the caller may change or delete a skill that is there (L08, section 3.2): an administrator or the owner; whoever imported it, while
    // their role still edits their own; or one granted editor (to save a version) or owner (to delete) on it. Anyone else is refused as before,
    // whether or not the workspace has the skill.
    private async Task<Error?> MayAsync(string slug, Permission permission, CancellationToken ct)
    {
        if (Member() is { } refused)
        {
            return refused;
        }

        if (workspace.Holds(Permission.ManageCatalogue))
        {
            return null;
        }

        (Guid Id, string By)? skill = null;
        await using (var tx = await source.BeginForAsync(workspace.RequireWorkspace(), ct))
        {
            await using var read = tx.Command("SELECT id, owner_user_id FROM prism_studio.skills WHERE workspace_id = prism_studio.current_workspace() AND slug = @slug");
            read.Parameters.AddWithValue("slug", slug);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                skill = (reader.GetGuid(0), reader.GetString(1));
            }
        }

        return skill is { } found && await CatalogueResources.MayAsync(workspace, permissions, permission, CatalogueResources.Of(ResourceKinds.Skill, found.Id, found.By), found.By, ct)
            ? null
            : StudioErrors.Create(StudioErrors.AuthForbidden, permission == Permission.Delete
                ? "Only an administrator, the owner, whoever imported the skill, or one granted owner on it deletes it or a version of it."
                : "Only an administrator, the owner, whoever imported the skill, or one granted editor or owner on it saves a version of it.");
    }

    private Error? Admin() => Member() ?? (!workspace.Holds(Permission.ManageCatalogue)
        ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner imports and deletes skills.")
        : null);

    private static Error Missing() => StudioErrors.Create(StudioErrors.NotFound, "There is no such skill.");

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>The routes of skills (design 08, section 2; L09, section 3.8).</summary>
public sealed class SkillEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var skills = endpoints.MapWorkspaceGroup("skills", "Catalogue");
        skills.MapGet("/", async (SkillService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListSkills").WithSummary("The workspace's skills, each with its latest version.").Produces<Page<SkillView>>();
        skills.MapGet("/{skill}", async (SkillService service, string skill, CancellationToken ct) => (await service.GetAsync(skill, ct)).ToHttpResult())
            .WithName("GetSkill").WithSummary("A skill with its latest version.").Produces<SkillView>().ProducesProblem(StatusCodes.Status404NotFound);
        skills.MapDelete("/{skill}", async (SkillService service, string skill, CancellationToken ct) =>
                await service.DeleteAsync(skill, ct) is { IsSuccess: false } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("DeleteSkill").WithSummary("Deletes a skill with its versions, unless a live design version pins one.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        skills.MapGet("/{skill}/versions", async (SkillService service, string skill, CancellationToken ct) => (await service.VersionsAsync(skill, ct)).ToHttpResult())
            .WithName("ListSkillVersions").WithSummary("The versions of a skill, the latest first, each with what changed against the one before.")
            .Produces<Page<SkillVersionView>>().ProducesProblem(StatusCodes.Status404NotFound);
        skills.MapPost("/{skill}/versions", async (SkillService service, string skill, [FromBody] SkillVersionBody? body, CancellationToken ct) =>
                Outcome(await service.SaveAsync(skill, body, ct)))
            .WithName("SaveSkillVersion").WithSummary("An editor's save: the changed files over the version it started from, imported as a version.")
            .Produces<SkillView>().Produces<SkillView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        skills.MapGet("/{skill}/versions/{number:int}", async (SkillService service, string skill, int number, CancellationToken ct) =>
                (await service.GetVersionAsync(skill, number, ct)).ToHttpResult())
            .WithName("GetSkillVersion").WithSummary("A version of a skill, with its files.").Produces<SkillVersionView>().ProducesProblem(StatusCodes.Status404NotFound);
        skills.MapDelete("/{skill}/versions/{number:int}", async (SkillService service, string skill, int number, CancellationToken ct) =>
                await service.DeleteVersionAsync(skill, number, ct) is { IsSuccess: false } failed ? failed.Error!.ToProblem() : Results.NoContent())
            .WithName("DeleteSkillVersion").WithSummary("Deletes a version, releasing the blobs nothing else refers to, unless a live design version pins it.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        skills.MapGet("/{skill}/versions/{number:int}/files/{**path}", async (SkillService service, string skill, int number, string path, CancellationToken ct) =>
                await service.ReadFileAsync(skill, number, path, ct) is var read && read.IsSuccess ? Results.File(read.Value.Content, read.Value.MediaType) : read.Error!.ToProblem())
            .WithName("GetSkillFile").WithSummary("A file of a version of a skill.").Produces(StatusCodes.Status200OK).ProducesProblem(StatusCodes.Status404NotFound);
        skills.MapGet("/{skill}/diff", async (SkillService service, string skill, int from, int to, CancellationToken ct) => (await service.DiffAsync(skill, from, to, ct)).ToHttpResult())
            .WithName("DiffSkillVersions").WithSummary("The difference of two versions of a skill, by path.").Produces<SkillChanges>().ProducesProblem(StatusCodes.Status404NotFound);
        endpoints.MapWorkspaceGroup("skills:import", "Catalogue").MapPost("/", async (SkillService service, HttpRequest request, CancellationToken ct) =>
            {
                var files = await UploadAsync(request, ct);
                return files.IsFailure ? files.Error.ToProblem() : Outcome(await service.ImportAsync(files.Value, ct));
            })
            .WithName("ImportSkill").WithSummary("Imports a skill from an archive (.zip, .tar, .tar.gz) as the form's file, or from a folder's files, each named by its path.")
            .Accepts<SkillImportForm>("multipart/form-data")
            .Produces<SkillView>().Produces<SkillView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);
    }

    // A new version is 201 with the skill; a version the workspace had already is 200 with it.
    private static IResult Outcome(Result<SkillImportOutcome> outcome) => outcome.IsFailure
        ? outcome.Error.ToProblem()
        : Results.Json(outcome.Value.Skill, statusCode: outcome.Value.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK);

    // The form's files: one archive, or a folder's files named by their paths.
    private static async Task<Result<IReadOnlyList<SkillUploadFile>>> UploadAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType)
        {
            return new Error("studio.validation", "Send the skill as multipart/form-data.", ErrorKind.Validation) { Fields = [new FieldError("file", "required", "Send the skill as multipart/form-data.")] };
        }

        var form = await request.ReadFormAsync(ct);
        if (form.Files.Count == 0)
        {
            return new Error("studio.validation", "The form has no file.", ErrorKind.Validation) { Fields = [new FieldError("file", "required", "The form has no file.")] };
        }

        if (form.Files.Sum(f => f.Length) > SkillImporter.MaxSkillBytes + (1024 * 1024))
        {
            return new Error("studio.validation", $"A skill has at most {SkillImporter.MaxSkillBytes / 1024 / 1024} MiB.", ErrorKind.TooLarge)
            {
                Fields = [new FieldError("file", "too_large", $"A skill has at most {SkillImporter.MaxSkillBytes / 1024 / 1024} MiB.")],
            };
        }

        if (form.Files is [var single] && IsArchive(single.FileName))
        {
            await using var stream = single.OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            buffer.Position = 0;
            return SkillImporter.ReadArchive(single.FileName, buffer);
        }

        var files = new List<SkillUploadFile>(form.Files.Count);
        foreach (var file in form.Files)
        {
            await using var stream = file.OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            files.Add(new SkillUploadFile(file.FileName, buffer.ToArray()));
        }

        return Result.Success<IReadOnlyList<SkillUploadFile>>(files);
    }

    private static bool IsArchive(string name) =>
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
}
