using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The runs a run started (T11.3 follow-up): a team's members, a flow's agent nodes. Recorded as the run's follower sees them, so that
/// usage counts what a child run spent under the app and the design of the run that started it.</summary>
public interface IRunChildren
{
    /// <summary>Records that a run started a child run; recording it again changes nothing.</summary>
    ValueTask RecordAsync(WorkspaceId workspace, RunId parent, string child, CancellationToken ct);
}

/// <summary>The runs a run started, in <c>run_children</c> under the workspace's row-level security.</summary>
public sealed class PostgreSqlRunChildren(StudioDataSource source, TimeProvider time) : IRunChildren
{
    /// <inheritdoc />
    public async ValueTask RecordAsync(WorkspaceId workspace, RunId parent, string child, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(child);
        if (string.Equals(child, parent.Value, StringComparison.Ordinal))
        {
            return;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.run_children (workspace_id, child_run_id, run_id, created_at) VALUES (@w, @child, @run, @at)
            ON CONFLICT (workspace_id, child_run_id) DO NOTHING
            """);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("child", child);
        insert.Parameters.AddWithValue("run", parent.Value);
        insert.Parameters.AddWithValue("at", time.GetUtcNow());
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}
