using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Publishing.Publication;

/// <summary>The Publishing module's part of the retention (T11.6): a published version older than the workspace keeps versions, that no app runs
/// or waits to run, that is neither its design's live nor its latest, that no kept run link names and that no other version pins, removed with
/// its artefacts.</summary>
public sealed class VersionRetention(StudioDataSource source) : IRetentionParticipant
{
    /// <inheritdoc />
    public string Name => "versions";

    /// <inheritdoc />
    public async ValueTask<int> ApplyAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.VersionsDays is not { } days)
        {
            return 0;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        var removed = new List<Guid>();
        await using (var delete = tx.Command("""
            DELETE FROM prism_studio.design_versions v USING prism_studio.designs d
             WHERE v.workspace_id = @w AND d.id = v.design_id AND v.published_at < @before
               AND v.number IS DISTINCT FROM d.live_version AND v.number IS DISTINCT FROM d.latest_version
               AND NOT EXISTS (SELECT 1 FROM prism_studio.apps a WHERE a.workspace_id = v.workspace_id AND a.design_id = v.design_id AND a.live_version = v.number)
               AND NOT EXISTS (SELECT 1 FROM prism_studio.app_live_history h JOIN prism_studio.apps a ON a.id = h.app_id
                                WHERE a.workspace_id = v.workspace_id AND a.design_id = v.design_id AND h.state = 'pending' AND (h.to_version = v.number OR h.from_version = v.number))
               AND NOT EXISTS (SELECT 1 FROM prism_studio.run_links l WHERE l.workspace_id = v.workspace_id AND l.design_version_id = v.id)
               AND NOT EXISTS (SELECT 1 FROM prism_studio.design_versions o WHERE o.workspace_id = v.workspace_id AND o.id <> v.id
                                AND (o.pins -> 'designs' ->> d.slug) = v.number::text)
            RETURNING v.id
            """))
        {
            delete.Parameters.AddWithValue("w", workspace.Value);
            delete.Parameters.AddWithValue("before", now.AddDays(-days));
            await using var reader = await delete.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                removed.Add(reader.GetGuid(0));
            }
        }

        if (removed.Count > 0)
        {
            await using var artefacts = tx.Command("DELETE FROM prism_studio.published_artefacts WHERE workspace_id = @w AND design_version_id = ANY(@versions)");
            artefacts.Parameters.AddWithValue("w", workspace.Value);
            artefacts.Parameters.AddWithValue("versions", removed.ToArray());
            await artefacts.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return removed.Count;
    }
}
