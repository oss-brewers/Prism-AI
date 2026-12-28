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
