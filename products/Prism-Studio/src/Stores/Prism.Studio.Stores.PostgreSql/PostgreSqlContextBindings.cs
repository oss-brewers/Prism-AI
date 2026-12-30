using Npgsql;
using Prism.Studio.Planes;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>A workspace's context bindings (T10.1; L02, section 5), under its row-level security. Adding one adds its provisioning row,
/// <c>context:&lt;slug&gt;</c>, in the same transaction, so that the saga makes the workspace's tenant in that Prism-RAG with its limits.</summary>
public sealed class PostgreSqlContextBindings(StudioDataSource source, TimeProvider time) : IContextBindingSource
{
    /// <summary>The provisioning target of a binding's tenant in its Prism-RAG (L06, section 5).</summary>
    public static string TargetOf(string slug) => "context:" + slug;

    /// <summary>The binding's slug of a provisioning target, or null when the target is not a binding's.</summary>
    public static string? SlugOf(string target) =>
        target is { Length: > 8 } && target.StartsWith("context:", StringComparison.Ordinal) ? target[8..] : null;

    private const string Columns = "slug, name, mode, endpoint, credential_secret, api_version, state, checked_at, state_detail";

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ContextBinding>> ListAsync(WorkspaceId workspace, CancellationToken ct) =>
        [.. (await ReadAsync(workspace, null, ct)).Select(r => r.Binding)];

    /// <inheritdoc />
    public async ValueTask<ContextBinding?> FindAsync(WorkspaceId workspace, string slug, CancellationToken ct)
    {
        var found = await ReadAsync(workspace, slug, ct);
        return found.Count == 0 ? null : found[0].Binding;
    }

    /// <summary>The workspace's bindings with what their last check said, for the API.</summary>
    public ValueTask<IReadOnlyList<(ContextBinding Binding, string? Detail)>> ListWithDetailAsync(WorkspaceId workspace, CancellationToken ct) => ReadAsync(workspace, null, ct);

    /// <summary>Adds a binding and its provisioning row; false when the workspace has one of that slug already.</summary>
    public async ValueTask<bool> AddAsync(WorkspaceId workspace, ContextBinding binding, string createdBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.context_bindings (workspace_id, slug, name, mode, endpoint, credential_secret, created_by, created_at)
            VALUES (@w, @slug, @name, @mode, @endpoint, @credential, @by, @now)
            ON CONFLICT (workspace_id, slug) DO NOTHING
            """))
        {
            insert.Parameters.AddWithValue("w", workspace.Value);
            insert.Parameters.AddWithValue("slug", binding.Slug);
            insert.Parameters.AddWithValue("name", binding.Name);
            insert.Parameters.AddWithValue("mode", ModeName(binding.Mode));
            insert.Parameters.AddWithValue("endpoint", (object?)binding.Endpoint?.ToString() ?? DBNull.Value);
            insert.Parameters.AddWithValue("credential", (object?)binding.CredentialSecret ?? DBNull.Value);
            insert.Parameters.AddWithValue("by", createdBy);
            insert.Parameters.AddWithValue("now", now);
            if (await insert.ExecuteNonQueryAsync(ct) == 0)
            {
                return false;
            }
        }

        await using (var target = tx.Command("""
            INSERT INTO prism_studio.workspace_provisioning (workspace_id, target, next_attempt_at, updated_at) VALUES (@w, @t, @now, @now)
            ON CONFLICT (workspace_id, target) DO UPDATE SET wanted_version = prism_studio.workspace_provisioning.wanted_version + 1, state = 'pending',
                   next_attempt_at = EXCLUDED.next_attempt_at, updated_at = EXCLUDED.updated_at
            """))
        {
            target.Parameters.AddWithValue("w", workspace.Value);
            target.Parameters.AddWithValue("t", TargetOf(binding.Slug));
            target.Parameters.AddWithValue("now", now);
            await target.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Changes a binding's name, address and credential; false when the binding has gone. When where or how it reaches Prism-RAG changed, what
    /// its last check found no longer holds and is forgotten, and its provisioning row is raised in the same transaction, so that the saga makes the
    /// workspace's tenant at the new address.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="binding">The binding as it is to be: its slug names the row; its mode is not changed.</param>
    /// <param name="reaches">True when the address or the credential changed.</param>
    /// <param name="ct">Cancels the write.</param>
    public async ValueTask<bool> UpdateAsync(WorkspaceId workspace, ContextBinding binding, bool reaches, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var update = tx.Command("""
            UPDATE prism_studio.context_bindings SET name = @name, endpoint = @endpoint, credential_secret = @credential,
                   state = CASE WHEN @reaches THEN 'unchecked' ELSE state END, api_version = CASE WHEN @reaches THEN NULL ELSE api_version END,
                   state_detail = CASE WHEN @reaches THEN NULL ELSE state_detail END, checked_at = CASE WHEN @reaches THEN NULL ELSE checked_at END
             WHERE workspace_id = @w AND slug = @slug
            """))
        {
            update.Parameters.AddWithValue("w", workspace.Value);
            update.Parameters.AddWithValue("slug", binding.Slug);
            update.Parameters.AddWithValue("name", binding.Name);
            update.Parameters.Add(new NpgsqlParameter("endpoint", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)binding.Endpoint?.ToString() ?? DBNull.Value });
            update.Parameters.Add(new NpgsqlParameter("credential", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)binding.CredentialSecret ?? DBNull.Value });
            update.Parameters.AddWithValue("reaches", reaches);
            if (await update.ExecuteNonQueryAsync(ct) == 0)
            {
                return false;
            }
        }

        if (reaches)
        {
            await using var target = tx.Command("""
                INSERT INTO prism_studio.workspace_provisioning (workspace_id, target, next_attempt_at, updated_at) VALUES (@w, @t, @now, @now)
                ON CONFLICT (workspace_id, target) DO UPDATE SET wanted_version = prism_studio.workspace_provisioning.wanted_version + 1, state = 'pending',
                       next_attempt_at = EXCLUDED.next_attempt_at, updated_at = EXCLUDED.updated_at
                """);
            target.Parameters.AddWithValue("w", workspace.Value);
            target.Parameters.AddWithValue("t", TargetOf(binding.Slug));
            target.Parameters.AddWithValue("now", now);
            await target.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Removes a binding that nothing uses, with its provisioning row and the grants on it, in one transaction. The workspace's tenant in that
    /// Prism-RAG, with its datasets, is left as it is: only the deletion of the workspace erases it (L06, section 6).</summary>
    /// <returns>Whether it was removed, and whether it was kept because something uses it (<see cref="UsersAsync(WorkspaceId, string, CancellationToken)"/>
    /// says what); neither when the workspace has no such binding.</returns>
    public async ValueTask<(bool Removed, bool InUse)> RemoveAsync(WorkspaceId workspace, string slug, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var held = tx.Command("SELECT 1 FROM prism_studio.context_bindings WHERE workspace_id = @w AND slug = @slug FOR UPDATE"))
        {
            held.Parameters.AddWithValue("w", workspace.Value);
            held.Parameters.AddWithValue("slug", slug);
            if (await held.ExecuteScalarAsync(ct) is null)
            {
                return (false, false);
            }
        }

        var (drafts, versions, apps) = await UsersAsync(tx, workspace, slug, ct);
        if (drafts.Count + versions.Count + apps.Count > 0)
        {
            return (false, true);
        }

        await using (var delete = tx.Command("""
            DELETE FROM prism_studio.context_bindings WHERE workspace_id = @w AND slug = @slug;
            DELETE FROM prism_studio.workspace_provisioning WHERE workspace_id = @w AND target = @t;
            DELETE FROM prism_studio.resource_grants WHERE workspace_id = @w AND resource_kind = 'context_binding' AND resource_id = @slug;
            """))
        {
            delete.Parameters.AddWithValue("w", workspace.Value);
            delete.Parameters.AddWithValue("slug", slug);
            delete.Parameters.AddWithValue("t", TargetOf(slug));
            await delete.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (true, false);
    }

    /// <summary>What uses a binding now, so that it is not removed from under it: the context layers whose draft names it, each as
    /// <c>solution/design</c>; the versions of context layers published through it that are live, that an app runs or that a live version of another
    /// design pins, each as <c>solution/design@number</c>; and the apps whose live version is one of those versions or pins one, by slug.</summary>
    public async ValueTask<(IReadOnlyList<string> Drafts, IReadOnlyList<string> Versions, IReadOnlyList<string> Apps)> UsersAsync(WorkspaceId workspace, string slug,
        CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        return await UsersAsync(tx, workspace, slug, ct);
    }

    // A context layer names its binding in its draft's settings.binding, and each version of it records the binding it was published through in
    // artefacts.binding (T10.4). A version is in use when it is the layer's live version (activated), when an app runs it, or when the live version
    // of a design of the same solution, or the one an app of it runs, pins it in pins.contextLayers: an agent started on that version retrieves
    // through the binding.
    private const string UsedVersions = """
        SELECT v.design_id, v.number, s.slug AS solution, d.slug AS design
          FROM prism_studio.design_versions v
          JOIN prism_studio.designs d ON d.id = v.design_id AND d.deleted_at IS NULL AND d.kind = 'context'
          JOIN prism_studio.solutions s ON s.id = d.solution_id AND s.deleted_at IS NULL
         WHERE v.workspace_id = @w AND jsonb_typeof(v.artefacts) = 'object' AND v.artefacts ->> 'binding' = @slug
           AND (d.live_version = v.number
                OR EXISTS (SELECT 1 FROM prism_studio.apps a WHERE a.design_id = v.design_id AND a.live_version = v.number)
                OR EXISTS (SELECT 1 FROM prism_studio.design_versions u
                             JOIN prism_studio.designs ud ON ud.id = u.design_id AND ud.deleted_at IS NULL AND ud.solution_id = d.solution_id
                            WHERE u.workspace_id = v.workspace_id AND u.pins -> 'contextLayers' ->> d.slug = v.number::text
                              AND (ud.live_version = u.number
                                   OR EXISTS (SELECT 1 FROM prism_studio.apps a WHERE a.design_id = u.design_id AND a.live_version = u.number))))
        """;

    private static async ValueTask<(IReadOnlyList<string> Drafts, IReadOnlyList<string> Versions, IReadOnlyList<string> Apps)> UsersAsync(StudioTransaction tx,
        WorkspaceId workspace, string slug, CancellationToken ct)
    {
        async Task<IReadOnlyList<string>> ReadAsync(string sql)
        {
            await using var read = tx.Command(sql);
            read.Parameters.AddWithValue("w", workspace.Value);
            read.Parameters.AddWithValue("slug", slug);
            var found = new List<string>();
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                found.Add(reader.GetString(0));
            }

            return found;
        }

        var drafts = await ReadAsync("""
            SELECT s.slug || '/' || d.slug FROM prism_studio.drafts dr
              JOIN prism_studio.designs d ON d.id = dr.design_id AND d.deleted_at IS NULL AND d.kind = 'context'
              JOIN prism_studio.solutions s ON s.id = d.solution_id AND s.deleted_at IS NULL
             WHERE dr.workspace_id = @w AND dr.document -> 'settings' ->> 'binding' = @slug
             ORDER BY 1
            """);
        var versions = await ReadAsync($"SELECT used.solution || '/' || used.design || '@' || used.number FROM ({UsedVersions}) used ORDER BY used.solution, used.design, used.number");
        var apps = await ReadAsync($"""
            WITH used AS ({UsedVersions})
            SELECT a.slug FROM prism_studio.apps a
             WHERE a.workspace_id = @w AND a.live_version IS NOT NULL
               AND (EXISTS (SELECT 1 FROM used WHERE used.design_id = a.design_id AND used.number = a.live_version)
                    OR EXISTS (SELECT 1 FROM prism_studio.design_versions u
                                 JOIN prism_studio.designs ud ON ud.id = u.design_id
                                 JOIN prism_studio.designs ld ON ld.solution_id = ud.solution_id
                                 JOIN used ON used.design_id = ld.id AND u.pins -> 'contextLayers' ->> ld.slug = used.number::text
                                WHERE u.design_id = a.design_id AND u.number = a.live_version))
             ORDER BY a.slug
            """);
        return (drafts, versions, apps);
    }

    /// <summary>Records what a check found; false when the binding has gone.</summary>
    public async ValueTask<bool> RecordCheckAsync(WorkspaceId workspace, string slug, ContextBindingState state, string? apiVersion, string? detail, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.context_bindings SET state = @state, api_version = coalesce(@version, api_version), state_detail = @detail, checked_at = @now
             WHERE workspace_id = @w AND slug = @slug
            """);
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("slug", slug);
        update.Parameters.AddWithValue("state", StateName(state));
        update.Parameters.AddWithValue("version", (object?)apiVersion ?? DBNull.Value);
        update.Parameters.AddWithValue("detail", (object?)Cut(detail) ?? DBNull.Value);
        update.Parameters.AddWithValue("now", time.GetUtcNow());
        var updated = await update.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return updated;
    }

    /// <summary>The database's name of a mode.</summary>
    public static string ModeName(ContextBindingMode mode) => mode == ContextBindingMode.Http ? "http" : "inprocess";

    /// <summary>The database's name of a state.</summary>
    public static string StateName(ContextBindingState state) => state switch
    {
        ContextBindingState.Ready => "ready",
        ContextBindingState.Unreachable => "unreachable",
        ContextBindingState.Unsupported => "unsupported",
        _ => "unchecked",
    };

    private static ContextBindingState StateOf(string name) => name switch
    {
        "ready" => ContextBindingState.Ready,
        "unreachable" => ContextBindingState.Unreachable,
        "unsupported" => ContextBindingState.Unsupported,
        _ => ContextBindingState.Unchecked,
    };

    private static string? Cut(string? text) => text is { Length: > 1000 } ? text[..1000] : text;

    private async ValueTask<IReadOnlyList<(ContextBinding Binding, string? Detail)>> ReadAsync(WorkspaceId workspace, string? slug, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.context_bindings WHERE workspace_id = @w AND (@slug::text IS NULL OR slug = @slug) ORDER BY slug");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.Add(new NpgsqlParameter("slug", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)slug ?? DBNull.Value });
        var bindings = new List<(ContextBinding, string?)>();
        await using (var reader = await read.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var binding = new ContextBinding(reader.GetString(0), reader.GetString(1), reader.GetString(2) == "http" ? ContextBindingMode.Http : ContextBindingMode.InProcess)
                {
                    Endpoint = reader.IsDBNull(3) ? null : new Uri(reader.GetString(3), UriKind.Absolute),
                    CredentialSecret = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ApiVersion = reader.IsDBNull(5) ? null : reader.GetString(5),
                    State = StateOf(reader.GetString(6)),
                    CheckedAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                };
                bindings.Add((binding, reader.IsDBNull(8) ? null : reader.GetString(8)));
            }
        }

        await tx.CommitAsync(ct);
        return bindings;
    }
}
