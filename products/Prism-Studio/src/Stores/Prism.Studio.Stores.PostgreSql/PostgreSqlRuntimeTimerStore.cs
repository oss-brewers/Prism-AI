using Prism.Studio.Effects;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The runtime pack's timers on Studio's schema (<c>runtime_timers</c>; T7.3, STU-DEP-1): written under the workspace's row-level
/// security, and claimed across workspaces by the job <c>runtime-timers</c> with <c>FOR UPDATE SKIP LOCKED</c>, so that two instances never claim
/// the same timer.</summary>
public sealed class PostgreSqlRuntimeTimerStore(StudioDataSource source) : IRuntimeTimerStore
{
    /// <inheritdoc />
    public async ValueTask ScheduleAsync(RuntimeTimer timer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(timer);
        await using var tx = await source.BeginForAsync(timer.Workspace, ct);
        await using var command = tx.Command("""
            INSERT INTO prism_studio.runtime_timers (id, workspace_id, instance_id, node_id, step, due_at) VALUES (@id, @w, @i, @n, @s, @d)
            ON CONFLICT (workspace_id, instance_id, node_id, step) DO NOTHING
            """);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("w", timer.Workspace.Value);
        command.Parameters.AddWithValue("i", timer.Instance);
        command.Parameters.AddWithValue("n", timer.Node);
        command.Parameters.AddWithValue("s", timer.Step);
        command.Parameters.AddWithValue("d", timer.Due);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RuntimeTimer>> ClaimDueAsync(DateTimeOffset now, int max, CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var command = tx.Command("""
            UPDATE prism_studio.runtime_timers SET fired_at = @now
             WHERE id IN (SELECT id FROM prism_studio.runtime_timers WHERE fired_at IS NULL AND due_at <= @now ORDER BY due_at LIMIT @max FOR UPDATE SKIP LOCKED)
            RETURNING workspace_id, instance_id, node_id, step, due_at
            """);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("max", max);
        var claimed = new List<RuntimeTimer>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                claimed.Add(new RuntimeTimer(new WorkspaceId(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                    reader.GetFieldValue<DateTimeOffset>(4)));
            }
        }

        await tx.CommitAsync(ct);
        return claimed;
    }
}
