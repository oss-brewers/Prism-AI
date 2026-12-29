using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The links of the runs the gateway's ledger names (T11.3), with their app's and design's slugs and names and the version run, under the
/// workspace's row-level security. A page of runs is one query, on the primary key of each partition of <c>run_links</c>; a child run without a
/// link of its own is found through <c>run_children</c> under the run that started it.</summary>
public sealed class PostgreSqlUsageRuns(StudioDataSource source) : IUsageRuns
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, UsageRunFacts>> FindAsync(WorkspaceId workspace, IReadOnlyCollection<string> runs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(runs.Count, IUsageRuns.PageSize, nameof(runs));
        var found = new Dictionary<string, UsageRunFacts>(StringComparer.Ordinal);
        var wanted = runs.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.Ordinal).ToArray();
        if (wanted.Length == 0)
        {
            return found;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);

        // A run with a link of its own; else a child run (a team's member, a flow's agent node), counted under the nearest run above it that
        // has one (T11.3: run_children, at most eight levels up).
        await using var read = tx.Command("""
            WITH RECURSIVE up (run, owner, depth) AS (
                SELECT r, r, 0 FROM unnest(@runs::text[]) AS r
                UNION ALL
                SELECT up.run, c.run_id, up.depth + 1
                  FROM up JOIN prism_studio.run_children c ON c.workspace_id = @w AND c.child_run_id = up.owner
                 WHERE up.depth < 8)
            SELECT DISTINCT ON (up.run) up.run, l.app_id, a.slug, a.name, l.design_id, d.slug, d.name, coalesce(v.number, l.version), l.mode
              FROM up
              JOIN prism_studio.run_links l ON l.workspace_id = @w AND l.run_id = up.owner
              LEFT JOIN prism_studio.apps a ON a.id = l.app_id
              LEFT JOIN prism_studio.designs d ON d.id = l.design_id
              LEFT JOIN prism_studio.design_versions v ON v.id = l.design_version_id
             ORDER BY up.run, up.depth
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("runs", wanted);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var run = reader.GetString(0);
            found[run] = new UsageRunFacts(run)
            {
                App = reader.IsDBNull(1) ? null : reader.GetGuid(1),
                AppSlug = reader.IsDBNull(2) ? null : reader.GetString(2),
                AppName = reader.IsDBNull(3) ? null : reader.GetString(3),
                Design = reader.GetGuid(4),
                DesignSlug = reader.IsDBNull(5) ? null : reader.GetString(5),
                DesignName = reader.IsDBNull(6) ? null : reader.GetString(6),
                Version = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                Mode = AppKinds.Parse<RunMode>(reader.GetString(8)),
            };
        }

        return found;
    }
}
