using System.Globalization;
using System.Text;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The filters of the run list (T11.1; L09, section 3.3; design 09, section 2.1). Each is optional; a page is newest first.</summary>
public sealed record RunListQuery
{
    /// <summary>Of one app.</summary>
    public Guid? App { get; init; }

    /// <summary>Of one design.</summary>
    public Guid? Design { get; init; }

    /// <summary>Of the designs of a slug.</summary>
    public string? DesignSlug { get; init; }

    /// <summary>Of one version of the design, by its number.</summary>
    public int? Version { get; init; }

    /// <summary>Started by one principal: <c>user:…</c>, <c>app:…</c>, a key's subject.</summary>
    public string? StartedBy { get; init; }

    /// <summary>Ended with one of these final statuses (<c>completed</c>, <c>failed</c>, <c>cancelled</c>, <c>expired</c>; <c>failed</c> takes a run that
    /// did not start too); null for any.</summary>
    public IReadOnlyList<string>? Ended { get; init; }

    /// <summary>True for the runs that have not ended in their link: running, waiting or suspended in their component.</summary>
    public bool Open { get; init; }

    /// <summary>Live, test or evaluation.</summary>
    public RunMode? Mode { get; init; }

    /// <summary>What started it.</summary>
    public RunTrigger? Trigger { get; init; }

    /// <summary>Started at or after.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Started before.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>Cost at least; a run whose cost is not known is not matched.</summary>
    public decimal? MinCost { get; init; }

    /// <summary>Cost at most.</summary>
    public decimal? MaxCost { get; init; }

    /// <summary>The page's cursor.</summary>
    public string? Cursor { get; init; }

    /// <summary>At most, from 1 to 500.</summary>
    public int Limit { get; init; } = 50;
}

/// <summary>A run of the list: its link, with its design's slug and kind and its version's number, read with it.</summary>
/// <param name="Link">The link.</param>
public sealed record RunListItem(RunLink Link)
{
    /// <summary>The design's slug.</summary>
    public string? DesignSlug { get; init; }

    /// <summary>The design's kind: agent, team, flow or context.</summary>
    public string? DesignKind { get; init; }

    /// <summary>The number of the version it ran; null for a test of a draft.</summary>
    public int? Version { get; init; }

    /// <summary>The app's slug.</summary>
    public string? AppSlug { get; init; }

    /// <summary>The design's solution.</summary>
    public Guid? Solution { get; init; }

    /// <summary>The design's solution's slug.</summary>
    public string? SolutionSlug { get; init; }
}

/// <summary>A page of the run list.</summary>
/// <param name="Items">The runs, newest first.</param>
/// <param name="NextCursor">The next page's cursor; null on the last.</param>
public sealed record RunListPage(IReadOnlyList<RunListItem> Items, string? NextCursor);

/// <summary>The run list of a workspace over <c>run_links</c> (T11.1), with the design and the version each run ran read in the same query.</summary>
public interface IRunList
{
    /// <summary>A page of the workspace's runs, newest first.</summary>
    ValueTask<RunListPage> ListAsync(WorkspaceId workspace, RunListQuery query, CancellationToken ct);

    /// <summary>One run as the list shows it; null when the workspace has none.</summary>
    ValueTask<RunListItem?> GetAsync(WorkspaceId workspace, RunId run, CancellationToken ct);

    /// <summary>Takes a run's ending off its link, for a flow taken up again from its last checkpoint: the follower records the new ending.</summary>
    ValueTask ReopenAsync(WorkspaceId workspace, RunId run, CancellationToken ct);
}

/// <summary>The run list on Studio's schema, under the workspace's row-level security, on the indexes of L02, section 10, and those of
/// <c>0024_run_list</c>: by app, design, version, starter and status, and the workspace's newest.</summary>
public sealed class PostgreSqlRunList(StudioDataSource source) : IRunList
{
    private const string Columns = "l.run_id, l.component, l.component_ref, l.app_id, l.design_id, l.design_version_id, l.artefact_kind, l.artefact_name, l.artefact_version, "
                                   + "l.session_id, l.mode, l.trigger, l.started_by_kind, l.started_by, l.started_at, l.final_status, l.finished_at, l.cost, "
                                   + "d.slug, d.kind, v.number, a.slug, d.solution_id, s.slug";

    /// <summary>The query of a page and its parameters, for its plan to be checked.</summary>
    public static (string Sql, IReadOnlyList<NpgsqlParameter> Parameters) Build(WorkspaceId workspace, RunListQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var where = new StringBuilder("l.workspace_id = @w");
        var parameters = new List<NpgsqlParameter> { new("w", workspace.Value) };
        void Add(string clause, string name, object value)
        {
            where.Append(" AND ").Append(clause);
            parameters.Add(new NpgsqlParameter(name, value));
        }

        if (query.App is { } app)
        {
            Add("l.app_id = @app", "app", app);
        }

        if (query.Design is { } design)
        {
            Add("l.design_id = @design", "design", design);
        }

        if (query.DesignSlug is { } slug)
        {
            Add("l.design_id IN (SELECT ds.id FROM prism_studio.designs ds WHERE ds.workspace_id = @w AND ds.slug = @design_slug)", "design_slug", slug);
        }

        if (query.Version is { } version)
        {
            Add("v.number = @version", "version", version);
        }

        if (query.StartedBy is { } by)
        {
            Add("l.started_by = @by", "by", by);
        }

        if (query.Open)
        {
            where.Append(" AND l.final_status IS NULL");
        }
        else if (query.Ended is { Count: > 0 } ended)
        {
            var statuses = ended.Contains("failed") ? [.. ended, AppRunnerStatuses.FailedToStart] : ended.ToArray();
            Add("l.final_status = ANY(@ended)", "ended", statuses);
        }

        if (query.Mode is { } mode)
        {
            Add("l.mode = @mode", "mode", AppKinds.Name(mode));
        }

        if (query.Trigger is { } trigger)
        {
            Add("l.trigger = @trigger", "trigger", AppKinds.Name(trigger));
        }

        if (query.From is { } from)
        {
            Add("l.started_at >= @from", "from", from);
        }

        if (query.To is { } to)
        {
            Add("l.started_at < @to", "to", to);
        }

        if (query.MinCost is { } min)
        {
            Add("l.cost >= @min", "min", min);
        }

        if (query.MaxCost is { } max)
        {
            Add("l.cost <= @max", "max", max);
        }

        if (Cursor.Parse(query.Cursor) is { } cursor)
        {
            where.Append(" AND (l.started_at, l.run_id) < (@cursor_at, @cursor_run)");
            parameters.Add(new NpgsqlParameter("cursor_at", cursor.At));
            parameters.Add(new NpgsqlParameter("cursor_run", cursor.Run));
        }

        parameters.Add(new NpgsqlParameter("limit", Math.Clamp(query.Limit, 1, 500) + 1));
        return ($"""
            SELECT {Columns}
              FROM prism_studio.run_links l
              LEFT JOIN prism_studio.designs d ON d.id = l.design_id
              LEFT JOIN prism_studio.design_versions v ON v.id = l.design_version_id
              LEFT JOIN prism_studio.apps a ON a.id = l.app_id
              LEFT JOIN prism_studio.solutions s ON s.id = d.solution_id
             WHERE {where}
             ORDER BY l.started_at DESC, l.run_id DESC
             LIMIT @limit
            """, parameters);
    }

    /// <inheritdoc />
    public async ValueTask<RunListPage> ListAsync(WorkspaceId workspace, RunListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (sql, parameters) = Build(workspace, query);
        var items = await ReadAsync(workspace, sql, parameters, ct);
        var limit = Math.Clamp(query.Limit, 1, 500);
        if (items.Count <= limit)
        {
            return new RunListPage(items, null);
        }

        var page = items.Take(limit).ToList();
        return new RunListPage(page, Cursor.Of(page[^1].Link));
    }

    /// <inheritdoc />
    public async ValueTask<RunListItem?> GetAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        var items = await ReadAsync(workspace, $"""
            SELECT {Columns}
              FROM prism_studio.run_links l
              LEFT JOIN prism_studio.designs d ON d.id = l.design_id
              LEFT JOIN prism_studio.design_versions v ON v.id = l.design_version_id
              LEFT JOIN prism_studio.apps a ON a.id = l.app_id
              LEFT JOIN prism_studio.solutions s ON s.id = d.solution_id
             WHERE l.workspace_id = @w AND l.run_id = @run
            """, [new NpgsqlParameter("w", workspace.Value), new NpgsqlParameter("run", run.Value)], ct);
        return items.Count == 0 ? null : items[0];
    }

    /// <inheritdoc />
    public async ValueTask ReopenAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command("UPDATE prism_studio.run_links SET final_status = NULL, finished_at = NULL WHERE workspace_id = @w AND run_id = @run");
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("run", run.Value);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async ValueTask<List<RunListItem>> ReadAsync(WorkspaceId workspace, string sql, IReadOnlyList<NpgsqlParameter> parameters, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var command = tx.Command(sql);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }
        var items = new List<RunListItem>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var link = new RunLink(new RunId(reader.GetString(0)), workspace, AppKinds.Parse<RunComponent>(reader.GetString(1)), reader.GetString(2))
            {
                App = reader.IsDBNull(3) ? null : reader.GetGuid(3),
                Design = reader.GetGuid(4),
                DesignVersion = reader.IsDBNull(5) ? null : reader.GetGuid(5),
                Artefact = new ArtefactRef(reader.GetString(6) == "workflow" ? ArtefactKind.Workflow : ArtefactKind.Agent, reader.GetString(7), reader.GetString(8)),
                Session = reader.IsDBNull(9) ? null : reader.GetGuid(9),
                Mode = AppKinds.Parse<RunMode>(reader.GetString(10)),
                Trigger = AppKinds.Parse<RunTrigger>(reader.GetString(11)),
                StartedByKind = reader.GetString(12),
                StartedBy = reader.GetString(13),
                StartedAt = reader.GetFieldValue<DateTimeOffset>(14),
                FinalStatus = reader.IsDBNull(15) ? null : reader.GetString(15),
                FinishedAt = reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
                Cost = reader.IsDBNull(17) ? null : reader.GetDecimal(17),
            };
            items.Add(new RunListItem(link)
            {
                DesignSlug = reader.IsDBNull(18) ? null : reader.GetString(18),
                DesignKind = reader.IsDBNull(19) ? null : reader.GetString(19),
                Version = reader.IsDBNull(20) ? null : reader.GetInt32(20),
                AppSlug = reader.IsDBNull(21) ? null : reader.GetString(21),
                Solution = reader.IsDBNull(22) ? null : reader.GetGuid(22),
                SolutionSlug = reader.IsDBNull(23) ? null : reader.GetString(23),
            });
        }

        return items;
    }

    /// <summary>A page's cursor: the last run's start and identifier, opaque to a client.</summary>
    public readonly record struct Cursor(DateTimeOffset At, string Run)
    {
        /// <summary>The cursor after a link.</summary>
        public static string Of(RunLink link)
        {
            ArgumentNullException.ThrowIfNull(link);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{link.StartedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{link.Run.Value}"))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Reads a cursor; null for none or text that is not one.</summary>
        public static Cursor? Parse(string? text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 400)
            {
                return null;
            }

            try
            {
                var padded = text.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - (padded.Length % 4)) % 4);
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('|', 2);
                return parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                    ? new Cursor(new DateTimeOffset(ticks, TimeSpan.Zero), parts[1])
                    : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}

/// <summary>The statuses the app runner writes in a link.</summary>
internal static class AppRunnerStatuses
{
    /// <summary>A run that did not start.</summary>
    public const string FailedToStart = Running.AppRunner.FailedToStart;
}
