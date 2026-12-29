using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>The Design module's part of the retention (T11.6): the saved revisions of drafts older than the workspace keeps draft history, the
/// latest of each design always kept so that its history is never empty.</summary>
public sealed class DesignRetention(StudioDataSource source) : IRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "design";

    /// <inheritdoc />
    public async ValueTask<int> ApplyAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.DraftHistoryDays is not { } days)
        {
            return 0;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("""
            DELETE FROM prism_studio.draft_history h WHERE h.workspace_id = @w AND h.saved_at < @before
               AND h.revision < (SELECT max(l.revision) FROM prism_studio.draft_history l WHERE l.design_id = h.design_id)
            """);
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("before", now.AddDays(-days));
        var removed = await delete.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return removed;
    }
}
