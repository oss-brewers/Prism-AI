using System.Text.Json;
using NpgsqlTypes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The run a request's key started, and whether the request was the same.</summary>
public sealed record IdempotencyClaim(StartedByKey? Existing, bool SameRequest);

/// <summary>A run a key started.</summary>
public sealed record StartedByKey(RunId Run, Guid? Session);

/// <summary>The keys of repeated run requests (L07, section 1, step 3).</summary>
public interface IRunIdempotency
{
    /// <summary>Claims a key for a new run; when it was claimed before, the run it started.</summary>
    ValueTask<IdempotencyClaim> ClaimAsync(WorkspaceId workspace, string scope, string key, string requestHash, RunId run, CancellationToken ct);

    /// <summary>Lets a key go, after a request that started nothing.</summary>
    ValueTask ForgetAsync(WorkspaceId workspace, string scope, string key, CancellationToken ct);
}

/// <summary>The keys on <c>idempotency_records</c>, kept a day.</summary>
public sealed class PostgreSqlRunIdempotency(StudioDataSource source, TimeProvider time) : IRunIdempotency
{
    /// <summary>How long a key is kept.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    /// <inheritdoc />
    public async ValueTask<IdempotencyClaim> ClaimAsync(WorkspaceId workspace, string scope, string key, string requestHash, RunId run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.idempotency_records (workspace_id, scope, key, request_hash, response, created_at, expires_at) VALUES (@w, @s, @k, @h, @r, @at, @exp)
            ON CONFLICT (workspace_id, scope, key) DO UPDATE SET request_hash = EXCLUDED.request_hash, response = EXCLUDED.response, created_at = EXCLUDED.created_at,
                expires_at = EXCLUDED.expires_at WHERE prism_studio.idempotency_records.expires_at < @at
            """))
        {
            insert.Parameters.AddWithValue("w", workspace.Value);
            insert.Parameters.AddWithValue("s", scope);
            insert.Parameters.AddWithValue("k", key);
            insert.Parameters.AddWithValue("h", requestHash);
            insert.Parameters.Add(new Npgsql.NpgsqlParameter("r", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new { run = run.Value }) });
            insert.Parameters.AddWithValue("at", time.GetUtcNow());
            insert.Parameters.AddWithValue("exp", time.GetUtcNow() + Lifetime);
            if (await insert.ExecuteNonQueryAsync(ct) == 1)
            {
                await tx.CommitAsync(ct);
                return new IdempotencyClaim(null, true);
            }
        }

        await using var select = tx.Command("""
            SELECT r.request_hash, r.response->>'run', l.session_id FROM prism_studio.idempotency_records r
              LEFT JOIN prism_studio.run_links l ON l.workspace_id = r.workspace_id AND l.run_id = r.response->>'run'
             WHERE r.workspace_id = @w AND r.scope = @s AND r.key = @k
            """);
        select.Parameters.AddWithValue("w", workspace.Value);
        select.Parameters.AddWithValue("s", scope);
        select.Parameters.AddWithValue("k", key);
        await using var reader = await select.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var claim = new IdempotencyClaim(new StartedByKey(new RunId(reader.GetString(1)), reader.IsDBNull(2) ? null : reader.GetGuid(2)), reader.GetString(0) == requestHash);
        await reader.CloseAsync();
        await tx.CommitAsync(ct);
        return claim;
    }

    /// <inheritdoc />
    public async ValueTask ForgetAsync(WorkspaceId workspace, string scope, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("DELETE FROM prism_studio.idempotency_records WHERE workspace_id = @w AND scope = @s AND key = @k");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", scope);
        command.Parameters.AddWithValue("k", key);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}

/// <summary>Whether a workspace is active, from its row.</summary>
public sealed class PostgreSqlWorkspaceStates(StudioDataSource source) : Running.IWorkspaceStates
{
    /// <inheritdoc />
    public async ValueTask<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("SELECT state FROM prism_studio.workspaces WHERE id = @w");
        command.Parameters.AddWithValue("w", workspace.Value);
        var state = await command.ExecuteScalarAsync(ct) as string;
        await tx.CommitAsync(ct);
        return state == "active";
    }
}
