using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>The Operate module's part of the retention (T11.6, for T11.5's runs): an evaluation run that ended longer ago than the workspace keeps
/// runs is removed with its results, except the latest finished run of each set against each version, which a gate reads.</summary>
public sealed class EvaluationRetention(StudioDataSource source) : IRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "evaluation";

    /// <inheritdoc />
    public async ValueTask<int> ApplyAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.RunsDays is not { } days)
        {
            return 0;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("""
            DELETE FROM prism_studio.evaluation_runs r
             WHERE r.workspace_id = @w AND r.state IN ('passed', 'failed', 'cancelled') AND coalesce(r.finished_at, r.started_at) < @before
               AND r.id NOT IN (
                   SELECT DISTINCT ON (k.set_id, k.version) k.id
                     FROM prism_studio.evaluation_runs k
                    WHERE k.workspace_id = @w AND k.version IS NOT NULL AND k.state IN ('passed', 'failed')
                    ORDER BY k.set_id, k.version, k.finished_at DESC NULLS LAST)
            """);
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("before", now.AddDays(-days));
        var removed = await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return removed;
    }
}
