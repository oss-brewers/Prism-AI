using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The runs the inbox's items wait in (T11.2): their links, with the app's and the design's slugs, under the workspace's row-level
/// security.</summary>
public sealed class PostgreSqlInboxRuns(StudioDataSource source) : IInboxRuns
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<RunId, InboxRunFacts>> FindAsync(WorkspaceId workspace, IReadOnlyCollection<RunId> runs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var found = new Dictionary<RunId, InboxRunFacts>();
        if (runs.Count == 0)
        {
            return found;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT l.run_id, l.component, l.component_ref, a.slug, d.slug, l.mode, l.started_by
            FROM prism_studio.run_links l
            LEFT JOIN prism_studio.apps a ON a.id = l.app_id
            LEFT JOIN prism_studio.designs d ON d.id = l.design_id
            WHERE l.workspace_id = @w AND l.run_id = ANY(@runs)
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("runs", runs.Select(r => r.Value).Distinct(StringComparer.Ordinal).ToArray());
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var run = new RunId(reader.GetString(0));
            found[run] = new InboxRunFacts(run, reader.GetString(1) == "workflow" ? RunComponent.Workflow : RunComponent.Agents, reader.GetString(2))
            {
                App = reader.IsDBNull(3) ? null : reader.GetString(3),
                Design = reader.IsDBNull(4) ? null : reader.GetString(4),
                Mode = reader.GetString(5) switch
                {
                    "test" => RunMode.Test,
                    "evaluation" => RunMode.Evaluation,
                    _ => RunMode.Live,
                },
                StartedBy = reader.GetString(6),
            };
        }

        return found;
    }
}
