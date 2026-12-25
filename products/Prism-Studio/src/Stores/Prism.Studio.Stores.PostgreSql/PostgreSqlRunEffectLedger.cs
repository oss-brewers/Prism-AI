using Prism.Studio.Effects;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The effect ledger on Studio's schema (L05, section 5), under the workspace's row-level security.</summary>
public sealed class PostgreSqlRunEffectLedger(StudioDataSource source, TimeProvider time) : IRunEffectLedger
{
    /// <inheritdoc />
    public async ValueTask<bool> BeginAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.run_effects (workspace_id, run_id, key, state, begun_at) VALUES (@w, @r, @k, 'begun', @t)
            ON CONFLICT (workspace_id, run_id, key) DO NOTHING
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("t", time.GetUtcNow());
        var begun = await command.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return begun;
    }

    /// <inheritdoc />
    public async ValueTask CompleteAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.run_effects SET state = 'completed', completed_at = @t WHERE workspace_id = @w AND run_id = @r AND key = @k
            """);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("t", time.GetUtcNow());
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<EffectState?> FindAsync(WorkspaceId workspace, RunId run, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("SELECT state FROM prism_studio.run_effects WHERE workspace_id = @w AND run_id = @r AND key = @k");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("r", run.Value);
        command.Parameters.AddWithValue("k", key);
        var state = await command.ExecuteScalarAsync(ct) as string;
        await tx.CommitAsync(ct);
        return state switch
        {
            "begun" => EffectState.Begun,
            "completed" => EffectState.Completed,
            _ => null,
        };
    }
}
