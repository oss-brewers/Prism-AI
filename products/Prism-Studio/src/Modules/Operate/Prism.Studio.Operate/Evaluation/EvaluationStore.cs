using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>An evaluation set as its table keeps it, with the number of its cases and its latest run.</summary>
/// <param name="Id">The set.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Slug">Its slug, unique in the workspace.</param>
/// <param name="Name">Its name.</param>
public sealed record EvaluationSetRow(Guid Id, WorkspaceId Workspace, string Slug, string Name)
{
    /// <summary>The solution of the design it evaluates.</summary>
    public required Guid SolutionId { get; init; }

    /// <summary>The solution's slug.</summary>
    public required string SolutionSlug { get; init; }

    /// <summary>The design it evaluates.</summary>
    public required Guid DesignId { get; init; }

    /// <summary>The design's slug.</summary>
    public required string DesignSlug { get; init; }

    /// <summary>The agent the component's files name, kept for their export.</summary>
    public string? Agent { get; init; }

    /// <summary>The model-graded evaluators the set asks for.</summary>
    public IReadOnlyList<string> Graders { get; init; } = [];

    /// <summary>The share of cases a run must pass, 0 to 1.</summary>
    public decimal MinPassRate { get; init; } = 1m;

    /// <summary>Who made it.</summary>
    public string CreatedBy { get; init; } = string.Empty;

    /// <summary>When it was made.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>How many cases it has.</summary>
    public int Cases { get; init; }

    /// <summary>Its latest run.</summary>
    public EvaluationRunRow? LastRun { get; init; }
}

/// <summary>A case as its table keeps it.</summary>
/// <param name="Id">The case.</param>
/// <param name="Set">Its set.</param>
/// <param name="Ordinal">Its place in the set.</param>
/// <param name="Form">The case in the component's form.</param>
public sealed record EvaluationCaseRow(Guid Id, Guid Set, int Ordinal, EvaluationCaseForm Form)
{
    /// <summary>Whether a run of the set runs it.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The run it was saved from, for a case saved from a run.</summary>
    public string? SourceRun { get; init; }

    /// <summary>When it was added.</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>A run of a set as its table keeps it.</summary>
/// <param name="Id">The run.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Set">Its set.</param>
/// <param name="State"><c>queued</c>, <c>running</c>, <c>passed</c>, <c>failed</c> or <c>cancelled</c>.</param>
public sealed record EvaluationRunRow(Guid Id, WorkspaceId Workspace, Guid Set, string State)
{
    /// <summary>The version's number, for a run of a version; null for a draft.</summary>
    public int? Version { get; init; }

    /// <summary>The design's version.</summary>
    public Guid? DesignVersion { get; init; }

    /// <summary>The draft's hash, for a run of a draft.</summary>
    public string? DocumentHash { get; init; }

    /// <summary>The entry artefact each case runs.</summary>
    public required ArtefactRef Entry { get; init; }

    /// <summary>The share of cases it must pass, as the set said when it started.</summary>
    public decimal MinPassRate { get; init; } = 1m;

    /// <summary>The cases that passed.</summary>
    public int Passed { get; init; }

    /// <summary>The cases that failed or ended in an error.</summary>
    public int Failed { get; init; }

    /// <summary>The cases that could not be graded.</summary>
    public int NotGraded { get; init; }

    /// <summary>The cases it runs.</summary>
    public int Total { get; init; }

    /// <summary>The cases it was started with, in the set's order.</summary>
    public IReadOnlyList<Guid> CaseIds { get; init; } = [];

    /// <summary>What its cases cost; null when none had a known cost.</summary>
    public decimal? Cost { get; init; }

    /// <summary>Whether a cancellation was asked for.</summary>
    public bool CancelRequested { get; init; }

    /// <summary>Why it could not run.</summary>
    public string? Error { get; init; }

    /// <summary>Who started it, as their subject.</summary>
    public string StartedBy { get; init; } = string.Empty;

    /// <summary>When it was started.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When it finished.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>The cases that have a result.</summary>
    public int Done { get; init; }

    /// <summary>Whether it has ended.</summary>
    public bool Ended => State is EvaluationRunStates.Passed or EvaluationRunStates.Failed or EvaluationRunStates.Cancelled;
}

/// <summary>The states of a run of a set.</summary>
public static class EvaluationRunStates
{
    /// <summary>Waiting for its job.</summary>
    public const string Queued = "queued";

    /// <summary>Its cases run.</summary>
    public const string Running = "running";

    /// <summary>It passed the set's threshold.</summary>
    public const string Passed = "passed";

    /// <summary>It did not.</summary>
    public const string Failed = "failed";

    /// <summary>It was cancelled.</summary>
    public const string Cancelled = "cancelled";
}

/// <summary>The tables of evaluation (T11.5; L02, section 7): sets, cases, runs and results, each in its workspace.</summary>
/// <param name="source">The database.</param>
public sealed class EvaluationStore(StudioDataSource source)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private const string SetColumns = """
        s.id, s.workspace_id, s.slug, s.name, s.solution_id, s.solution_slug, s.design_id, s.design_slug, s.agent, s.graders, s.pass_rule::text,
        s.created_by, s.created_at, s.updated_at, (SELECT count(*) FROM prism_studio.evaluation_cases c WHERE c.set_id = s.id)::int
        """;

    private const string RunColumns = """
        r.id, r.workspace_id, r.set_id, r.state, r.version, r.design_version_id, r.document_hash, r.entry::text, r.min_pass_rate, r.passed, r.failed, r.not_graded,
        r.total, r.case_ids, r.cost, r.cancel_requested, r.error, r.started_by, r.started_at, r.finished_at,
        (SELECT count(*) FROM prism_studio.evaluation_results x WHERE x.run_id = r.id)::int
        """;

    /// <summary>Adds a set.</summary>
    /// <returns>False when the workspace has a set of that slug.</returns>
    public async ValueTask<bool> AddSetAsync(EvaluationSetRow set, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(set);
        await using var tx = await source.BeginForAsync(set.Workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.evaluation_sets (id, workspace_id, solution_id, solution_slug, design_id, design_slug, slug, name, agent, graders, pass_rule,
                created_by, created_at, updated_at)
            VALUES (@id, @w, @solution, @solution_slug, @design, @design_slug, @slug, @name, @agent, @graders, @rule::jsonb, @by, @at, @at)
            ON CONFLICT (workspace_id, slug) DO NOTHING
            """);
        insert.Parameters.AddWithValue("id", set.Id);
        insert.Parameters.AddWithValue("w", set.Workspace.Value);
        insert.Parameters.AddWithValue("solution", set.SolutionId);
        insert.Parameters.AddWithValue("solution_slug", set.SolutionSlug);
        insert.Parameters.AddWithValue("design", set.DesignId);
        insert.Parameters.AddWithValue("design_slug", set.DesignSlug);
        insert.Parameters.AddWithValue("slug", set.Slug);
        insert.Parameters.AddWithValue("name", set.Name);
        insert.Parameters.Add(new NpgsqlParameter("agent", NpgsqlDbType.Text) { Value = (object?)set.Agent ?? DBNull.Value });
        insert.Parameters.AddWithValue("graders", set.Graders.ToArray());
        insert.Parameters.AddWithValue("rule", Rule(set.MinPassRate));
        insert.Parameters.AddWithValue("by", set.CreatedBy);
        insert.Parameters.AddWithValue("at", set.CreatedAt);
        var added = await insert.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return added;
    }

    /// <summary>Changes a set's name, agent, graders and threshold.</summary>
    public async ValueTask UpdateSetAsync(EvaluationSetRow set, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(set);
        await using var tx = await source.BeginForAsync(set.Workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.evaluation_sets SET name = @name, agent = @agent, graders = @graders, pass_rule = @rule::jsonb, updated_at = @at WHERE id = @id
            """);
        update.Parameters.AddWithValue("id", set.Id);
        update.Parameters.AddWithValue("name", set.Name);
        update.Parameters.Add(new NpgsqlParameter("agent", NpgsqlDbType.Text) { Value = (object?)set.Agent ?? DBNull.Value });
        update.Parameters.AddWithValue("graders", set.Graders.ToArray());
        update.Parameters.AddWithValue("rule", Rule(set.MinPassRate));
        update.Parameters.AddWithValue("at", at);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The workspace's sets by slug, a page at a time, each with its latest run.</summary>
    public async ValueTask<(IReadOnlyList<EvaluationSetRow> Sets, bool More)> ListSetsAsync(WorkspaceId workspace, int offset, int limit, CancellationToken ct)
    {
        var sets = new List<EvaluationSetRow>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var read = tx.Command($"SELECT {SetColumns} FROM prism_studio.evaluation_sets s ORDER BY s.slug OFFSET @offset LIMIT @limit"))
        {
            read.Parameters.AddWithValue("offset", offset);
            read.Parameters.AddWithValue("limit", limit + 1);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                sets.Add(ReadSet(reader));
            }
        }

        var more = sets.Count > limit;
        var page = sets.Take(limit).ToList();
        for (var i = 0; i < page.Count; i++)
        {
            page[i] = page[i] with { LastRun = await LatestRunAsync(tx, page[i].Id, ct) };
        }

        return (page, more);
    }

    /// <summary>A set by its identifier or slug, with its latest run; null when the workspace has none.</summary>
    public async ValueTask<EvaluationSetRow?> FindSetAsync(WorkspaceId workspace, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        EvaluationSetRow? set;
        await using (var read = tx.Command($"SELECT {SetColumns} FROM prism_studio.evaluation_sets s WHERE {(Guid.TryParse(key, out _) ? "s.id = @id" : "s.slug = @slug")}"))
        {
            read.Parameters.AddWithValue("id", Guid.TryParse(key, out var id) ? id : Guid.Empty);
            read.Parameters.AddWithValue("slug", key);
            await using var reader = await read.ExecuteReaderAsync(ct);
            set = await reader.ReadAsync(ct) ? ReadSet(reader) : null;
        }

        return set is null ? null : set with { LastRun = await LatestRunAsync(tx, set.Id, ct) };
    }

    /// <summary>The sets among those named by identifier or slug.</summary>
    public async ValueTask<IReadOnlyList<EvaluationSetRef>> FindSetsAsync(WorkspaceId workspace, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(names);
        var ids = names.Select(n => Guid.TryParse(n, out var id) ? id : Guid.Empty).Where(g => g != Guid.Empty).ToArray();
        var found = new List<EvaluationSetRef>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT id, slug, design_id FROM prism_studio.evaluation_sets WHERE id = ANY(@ids) OR slug = ANY(@slugs)");
        read.Parameters.AddWithValue("ids", ids);
        read.Parameters.AddWithValue("slugs", names.ToArray());
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(new EvaluationSetRef(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2)));
        }

        return found;
    }

    /// <summary>Deletes a set with its cases, runs and results.</summary>
    public async ValueTask<bool> DeleteSetAsync(WorkspaceId workspace, Guid set, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.evaluation_sets WHERE id = @id");
        delete.Parameters.AddWithValue("id", set);
        var deleted = await delete.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>A set's cases in order, a page at a time; every case when <paramref name="limit"/> is null.</summary>
    public async ValueTask<IReadOnlyList<EvaluationCaseRow>> ListCasesAsync(WorkspaceId workspace, Guid set, int offset, int? limit, CancellationToken ct, IReadOnlyCollection<Guid>? only = null)
    {
        var cases = new List<EvaluationCaseRow>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"""
            SELECT id, set_id, ordinal, key, input, history::text, tags, expect::text, enabled, source_run, created_at FROM prism_studio.evaluation_cases
             WHERE set_id = @set{(only is null ? string.Empty : " AND id = ANY(@only)")} ORDER BY ordinal, id OFFSET @offset{(limit is null ? string.Empty : " LIMIT @limit")}
            """);
        read.Parameters.AddWithValue("set", set);
        read.Parameters.AddWithValue("offset", offset);
        read.Parameters.AddWithValue("limit", limit ?? 0);
        read.Parameters.AddWithValue("only", (only ?? []).ToArray());
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var history = JsonSerializer.Deserialize<List<EvaluationTurn>>(reader.GetString(5), Web) ?? [];
            JsonElement? expect = reader.IsDBNull(7) ? null : JsonElement.Parse(reader.GetString(7));
            cases.Add(new EvaluationCaseRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2),
                new EvaluationCaseForm(reader.GetString(3), reader.GetString(4)) { History = history, Tags = reader.GetFieldValue<string[]>(6), Expect = expect })
            {
                Enabled = reader.GetBoolean(8),
                SourceRun = reader.IsDBNull(9) ? null : reader.GetString(9),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(10),
            });
        }

        return cases;
    }

    /// <summary>Adds cases after the set's last, or in place of every case it has; the key of a case the set has already is refused.</summary>
    /// <returns>The cases added; null when a key is taken, with that key.</returns>
    public async ValueTask<(IReadOnlyList<EvaluationCaseRow>? Added, string? Taken)> AddCasesAsync(WorkspaceId workspace, Guid set, IReadOnlyList<EvaluationCaseForm> cases,
        bool replace, string? sourceRun, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cases);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var lockSet = tx.Command("SELECT id FROM prism_studio.evaluation_sets WHERE id = @set FOR UPDATE"))
        {
            lockSet.Parameters.AddWithValue("set", set);
            await lockSet.ExecuteNonQueryAsync(ct);
        }

        if (replace)
        {
            await using var clear = tx.Command("DELETE FROM prism_studio.evaluation_cases WHERE set_id = @set");
            clear.Parameters.AddWithValue("set", set);
            await clear.ExecuteNonQueryAsync(ct);
        }

        int next;
        await using (var last = tx.Command("SELECT coalesce(max(ordinal), 0) FROM prism_studio.evaluation_cases WHERE set_id = @set"))
        {
            last.Parameters.AddWithValue("set", set);
            next = (int)(await last.ExecuteScalarAsync(ct))! + 1;
        }

        var added = new List<EvaluationCaseRow>();
        foreach (var item in cases)
        {
            var row = new EvaluationCaseRow(Guid.CreateVersion7(at), set, next++, item) { SourceRun = sourceRun, CreatedAt = at };
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.evaluation_cases (id, workspace_id, set_id, ordinal, key, input, history, tags, expect, enabled, source_run, created_at)
                VALUES (@id, @w, @set, @ordinal, @key, @input, @history::jsonb, @tags, @expect::jsonb, true, @source, @at) ON CONFLICT (set_id, key) DO NOTHING
                """);
            insert.Parameters.AddWithValue("id", row.Id);
            insert.Parameters.AddWithValue("w", workspace.Value);
            insert.Parameters.AddWithValue("set", set);
            insert.Parameters.AddWithValue("ordinal", row.Ordinal);
            insert.Parameters.AddWithValue("key", item.Key);
            insert.Parameters.AddWithValue("input", item.Input);
            insert.Parameters.AddWithValue("history", JsonSerializer.Serialize(item.History, Web));
            insert.Parameters.AddWithValue("tags", item.Tags.ToArray());
            insert.Parameters.Add(new NpgsqlParameter("expect", NpgsqlDbType.Text) { Value = item.Expect is { } expect ? expect.GetRawText() : DBNull.Value });
            insert.Parameters.Add(new NpgsqlParameter("source", NpgsqlDbType.Text) { Value = (object?)sourceRun ?? DBNull.Value });
            insert.Parameters.AddWithValue("at", at);
            if (await insert.ExecuteNonQueryAsync(ct) != 1)
            {
                await tx.Transaction.RollbackAsync(ct);
                return (null, item.Key);
            }

            added.Add(row);
        }

        await using (var touch = tx.Command("UPDATE prism_studio.evaluation_sets SET updated_at = @at WHERE id = @set"))
        {
            touch.Parameters.AddWithValue("set", set);
            touch.Parameters.AddWithValue("at", at);
            await touch.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (added, null);
    }

    /// <summary>A case of a set, by its key or by its identifier; null when the set has none.</summary>
    public async ValueTask<EvaluationCaseRow?> FindCaseAsync(WorkspaceId workspace, Guid set, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT id, set_id, ordinal, key, input, history::text, tags, expect::text, enabled, source_run, created_at FROM prism_studio.evaluation_cases
             WHERE set_id = @set AND (key = @key OR id::text = @key) ORDER BY (key = @key) DESC LIMIT 1
            """);
        read.Parameters.AddWithValue("set", set);
        read.Parameters.AddWithValue("key", key);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        var history = JsonSerializer.Deserialize<List<EvaluationTurn>>(reader.GetString(5), Web) ?? [];
        JsonElement? expect = reader.IsDBNull(7) ? null : JsonElement.Parse(reader.GetString(7));
        return new EvaluationCaseRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2),
            new EvaluationCaseForm(reader.GetString(3), reader.GetString(4)) { History = history, Tags = reader.GetFieldValue<string[]>(6), Expect = expect })
        {
            Enabled = reader.GetBoolean(8),
            SourceRun = reader.IsDBNull(9) ? null : reader.GetString(9),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(10),
        };
    }

    /// <summary>Puts a case in the place of one the set has: its key, its input, its history, its tags, what is expected and whether a run runs it.
    /// Its identifier, its place in the set and the run it was saved from stay.</summary>
    /// <returns><c>replaced</c>; <c>missing</c> when the case has gone; <c>taken</c> when another case of the set has the new key.</returns>
    public async ValueTask<string> ReplaceCaseAsync(WorkspaceId workspace, Guid set, Guid id, EvaluationCaseForm form, bool enabled, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(form);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var lockSet = tx.Command("SELECT id FROM prism_studio.evaluation_sets WHERE id = @set FOR UPDATE"))
        {
            lockSet.Parameters.AddWithValue("set", set);
            await lockSet.ExecuteNonQueryAsync(ct);
        }

        await using (var other = tx.Command("SELECT 1 FROM prism_studio.evaluation_cases WHERE set_id = @set AND key = @key AND id <> @id"))
        {
            other.Parameters.AddWithValue("set", set);
            other.Parameters.AddWithValue("key", form.Key);
            other.Parameters.AddWithValue("id", id);
            if (await other.ExecuteScalarAsync(ct) is not null)
            {
                return "taken";
            }
        }

        await using (var update = tx.Command("""
            UPDATE prism_studio.evaluation_cases SET key = @key, input = @input, history = @history::jsonb, tags = @tags, expect = @expect::jsonb, enabled = @enabled
             WHERE set_id = @set AND id = @id
            """))
        {
            update.Parameters.AddWithValue("set", set);
            update.Parameters.AddWithValue("id", id);
            update.Parameters.AddWithValue("key", form.Key);
            update.Parameters.AddWithValue("input", form.Input);
            update.Parameters.AddWithValue("history", JsonSerializer.Serialize(form.History, Web));
            update.Parameters.AddWithValue("tags", form.Tags.ToArray());
            update.Parameters.Add(new NpgsqlParameter("expect", NpgsqlDbType.Text) { Value = form.Expect is { } expect ? expect.GetRawText() : DBNull.Value });
            update.Parameters.AddWithValue("enabled", enabled);
            if (await update.ExecuteNonQueryAsync(ct) != 1)
            {
                return "missing";
            }
        }

        await using (var touch = tx.Command("UPDATE prism_studio.evaluation_sets SET updated_at = @at WHERE id = @set"))
        {
            touch.Parameters.AddWithValue("set", set);
            touch.Parameters.AddWithValue("at", at);
            await touch.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return "replaced";
    }

    /// <summary>Deletes a case by its key.</summary>
    public async ValueTask<bool> DeleteCaseAsync(WorkspaceId workspace, Guid set, string key, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var delete = tx.Command("DELETE FROM prism_studio.evaluation_cases WHERE set_id = @set AND (key = @key OR id::text = @key)");
        delete.Parameters.AddWithValue("set", set);
        delete.Parameters.AddWithValue("key", key);
        var deleted = await delete.ExecuteNonQueryAsync(ct) > 0;
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>Adds a run, queued.</summary>
    public async ValueTask AddRunAsync(EvaluationRunRow run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        await using var tx = await source.BeginForAsync(run.Workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.evaluation_runs (id, workspace_id, set_id, design_version_id, version, document_hash, entry, min_pass_rate, state, total, case_ids,
                started_by, started_at)
            VALUES (@id, @w, @set, @dv, @version, @hash, @entry::jsonb, @rate, @state, @total, @cases, @by, @at)
            """);
        insert.Parameters.AddWithValue("id", run.Id);
        insert.Parameters.AddWithValue("w", run.Workspace.Value);
        insert.Parameters.AddWithValue("set", run.Set);
        insert.Parameters.Add(new NpgsqlParameter("dv", NpgsqlDbType.Uuid) { Value = (object?)run.DesignVersion ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = (object?)run.Version ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Text) { Value = (object?)run.DocumentHash ?? DBNull.Value });
        insert.Parameters.AddWithValue("entry", JsonSerializer.Serialize(run.Entry, Plans.PlanJson.Options));
        insert.Parameters.AddWithValue("rate", run.MinPassRate);
        insert.Parameters.AddWithValue("state", run.State);
        insert.Parameters.AddWithValue("total", run.Total);
        insert.Parameters.AddWithValue("cases", run.CaseIds.ToArray());
        insert.Parameters.AddWithValue("by", run.StartedBy);
        insert.Parameters.AddWithValue("at", run.StartedAt);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>A run; null when the workspace has none.</summary>
    public async ValueTask<EvaluationRunRow?> FindRunAsync(WorkspaceId workspace, Guid run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {RunColumns} FROM prism_studio.evaluation_runs r WHERE r.id = @id");
        read.Parameters.AddWithValue("id", run);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRun(reader) : null;
    }

    /// <summary>A set's runs, newest first, a page at a time.</summary>
    public async ValueTask<(IReadOnlyList<EvaluationRunRow> Runs, bool More)> ListRunsAsync(WorkspaceId workspace, Guid set, int offset, int limit, CancellationToken ct)
    {
        var runs = new List<EvaluationRunRow>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {RunColumns} FROM prism_studio.evaluation_runs r WHERE r.set_id = @set ORDER BY r.started_at DESC, r.id DESC OFFSET @offset LIMIT @limit");
        read.Parameters.AddWithValue("set", set);
        read.Parameters.AddWithValue("offset", offset);
        read.Parameters.AddWithValue("limit", limit + 1);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            runs.Add(ReadRun(reader));
        }

        return ([.. runs.Take(limit)], runs.Count > limit);
    }

    /// <summary>Marks a run running, unless it has ended.</summary>
    public async ValueTask<bool> StartRunAsync(WorkspaceId workspace, Guid run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("UPDATE prism_studio.evaluation_runs SET state = 'running' WHERE id = @id AND state IN ('queued', 'running')");
        update.Parameters.AddWithValue("id", run);
        var started = await update.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return started;
    }

    /// <summary>Ends a run with its counts, cost and state, from the results it has.</summary>
    public async ValueTask<EvaluationRunRow?> FinishRunAsync(WorkspaceId workspace, Guid run, bool cancelled, string? error, DateTimeOffset at, CancellationToken ct)
    {
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var update = tx.Command("""
                WITH counted AS (
                    SELECT count(*) FILTER (WHERE outcome = 'passed') AS passed,
                           count(*) FILTER (WHERE outcome IN ('failed', 'error')) AS failed,
                           count(*) FILTER (WHERE outcome = 'not_graded') AS not_graded,
                           sum(cost) AS cost
                      FROM prism_studio.evaluation_results WHERE run_id = @id)
                UPDATE prism_studio.evaluation_runs r
                   SET passed = c.passed, failed = c.failed, not_graded = c.not_graded, cost = c.cost, error = @error, finished_at = @at,
                       state = CASE WHEN @cancelled THEN 'cancelled'
                                    WHEN @error IS NOT NULL THEN 'failed'
                                    WHEN r.total > 0 AND c.passed::numeric / r.total >= r.min_pass_rate THEN 'passed'
                                    ELSE 'failed' END
                  FROM counted c
                 WHERE r.id = @id AND r.state IN ('queued', 'running')
                """);
            update.Parameters.AddWithValue("id", run);
            update.Parameters.AddWithValue("cancelled", cancelled);
            update.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = (object?)(error is { Length: > 1000 } ? error[..1000] : error) ?? DBNull.Value });
            update.Parameters.AddWithValue("at", at);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        return await FindRunAsync(workspace, run, ct);
    }

    /// <summary>Asks a run to stop: a queued run is cancelled at once, a running one at its next case.</summary>
    public async ValueTask RequestCancelAsync(WorkspaceId workspace, Guid run, DateTimeOffset at, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.evaluation_runs SET cancel_requested = true,
                   state = CASE WHEN state = 'queued' THEN 'cancelled' ELSE state END,
                   finished_at = CASE WHEN state = 'queued' THEN @at ELSE finished_at END
             WHERE id = @id AND state IN ('queued', 'running')
            """);
        update.Parameters.AddWithValue("id", run);
        update.Parameters.AddWithValue("at", at);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Whether a cancellation of the run was asked for.</summary>
    public async ValueTask<bool> CancelRequestedAsync(WorkspaceId workspace, Guid run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT cancel_requested FROM prism_studio.evaluation_runs WHERE id = @id");
        read.Parameters.AddWithValue("id", run);
        return await read.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>Records a case's result once: a result recorded before is kept.</summary>
    public async ValueTask AddResultAsync(WorkspaceId workspace, Guid run, CaseResult result, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.evaluation_results (run_id, case_id, workspace_id, case_key, input, outcome, checks, output, component_run_id, cost, duration_ms, finished_at)
            VALUES (@run, @case, @w, @key, @input, @outcome, @checks::jsonb, @output, @component, @cost, @duration, @at) ON CONFLICT (run_id, case_id) DO NOTHING
            """);
        insert.Parameters.AddWithValue("run", run);
        insert.Parameters.AddWithValue("case", result.Case);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("key", result.Key);
        insert.Parameters.AddWithValue("input", result.Input);
        insert.Parameters.AddWithValue("outcome", result.Outcome);
        insert.Parameters.AddWithValue("checks", JsonSerializer.Serialize(result.Checks, Web));
        insert.Parameters.Add(new NpgsqlParameter("output", NpgsqlDbType.Text) { Value = (object?)(result.Output is { Length: > 4000 } ? result.Output[..4000] : result.Output) ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("component", NpgsqlDbType.Text) { Value = (object?)result.Run ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("cost", NpgsqlDbType.Numeric) { Value = (object?)result.Cost ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("duration", NpgsqlDbType.Integer) { Value = (object?)result.DurationMs ?? DBNull.Value });
        insert.Parameters.AddWithValue("at", result.FinishedAt);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>A run's results, in the order of its cases.</summary>
    public async ValueTask<IReadOnlyList<CaseResult>> ListResultsAsync(WorkspaceId workspace, Guid run, CancellationToken ct)
    {
        var results = new List<CaseResult>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT x.case_id, x.case_key, x.input, x.outcome, x.checks::text, x.output, x.component_run_id, x.cost, x.duration_ms, x.finished_at
              FROM prism_studio.evaluation_results x JOIN prism_studio.evaluation_runs r ON r.id = x.run_id
             WHERE x.run_id = @run ORDER BY array_position(r.case_ids, x.case_id), x.case_key
            """);
        read.Parameters.AddWithValue("run", run);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new CaseResult(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                JsonSerializer.Deserialize<List<EvaluationCheck>>(reader.GetString(4), Web) ?? [])
            {
                Output = reader.IsDBNull(5) ? null : reader.GetString(5),
                Run = reader.IsDBNull(6) ? null : reader.GetString(6),
                Cost = reader.IsDBNull(7) ? null : reader.GetDecimal(7),
                DurationMs = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                FinishedAt = reader.GetFieldValue<DateTimeOffset>(9),
            });
        }

        return results;
    }

    /// <summary>The latest finished run of a set against a version.</summary>
    public async ValueTask<EvaluationRunRow?> LatestFinishedAsync(WorkspaceId workspace, Guid set, int version, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"""
            SELECT {RunColumns} FROM prism_studio.evaluation_runs r
             WHERE r.set_id = @set AND r.version = @version AND r.state IN ('passed', 'failed') ORDER BY r.finished_at DESC, r.id DESC LIMIT 1
            """);
        read.Parameters.AddWithValue("set", set);
        read.Parameters.AddWithValue("version", version);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRun(reader) : null;
    }

    private static async Task<EvaluationRunRow?> LatestRunAsync(StudioTransaction tx, Guid set, CancellationToken ct)
    {
        await using var read = tx.Command($"SELECT {RunColumns} FROM prism_studio.evaluation_runs r WHERE r.set_id = @set ORDER BY r.started_at DESC, r.id DESC LIMIT 1");
        read.Parameters.AddWithValue("set", set);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRun(reader) : null;
    }

    private static string Rule(decimal minPassRate) => JsonSerializer.Serialize(new { minPassRate });

    private static EvaluationSetRow ReadSet(NpgsqlDataReader reader)
    {
        using var rule = JsonDocument.Parse(reader.GetString(10));
        return new EvaluationSetRow(reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetString(2), reader.GetString(3))
        {
            SolutionId = reader.GetGuid(4),
            SolutionSlug = reader.GetString(5),
            DesignId = reader.GetGuid(6),
            DesignSlug = reader.GetString(7),
            Agent = reader.IsDBNull(8) ? null : reader.GetString(8),
            Graders = reader.GetFieldValue<string[]>(9),
            MinPassRate = rule.RootElement.TryGetProperty("minPassRate", out var rate) && rate.TryGetDecimal(out var value) ? value : 1m,
            CreatedBy = reader.GetString(11),
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(12),
            UpdatedAt = reader.GetFieldValue<DateTimeOffset>(13),
            Cases = reader.GetInt32(14),
        };
    }

    private static EvaluationRunRow ReadRun(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), new WorkspaceId(reader.GetString(1)), reader.GetGuid(2), reader.GetString(3))
        {
            Version = reader.IsDBNull(4) ? null : reader.GetInt32(4),
            DesignVersion = reader.IsDBNull(5) ? null : reader.GetGuid(5),
            DocumentHash = reader.IsDBNull(6) ? null : reader.GetString(6),
            Entry = JsonSerializer.Deserialize<ArtefactRef>(reader.GetString(7), Plans.PlanJson.Options)!,
            MinPassRate = reader.GetDecimal(8),
            Passed = reader.GetInt32(9),
            Failed = reader.GetInt32(10),
            NotGraded = reader.GetInt32(11),
            Total = reader.GetInt32(12),
            CaseIds = reader.GetFieldValue<Guid[]>(13),
            Cost = reader.IsDBNull(14) ? null : reader.GetDecimal(14),
            CancelRequested = reader.GetBoolean(15),
            Error = reader.IsDBNull(16) ? null : reader.GetString(16),
            StartedBy = reader.GetString(17),
            StartedAt = reader.GetFieldValue<DateTimeOffset>(18),
            FinishedAt = reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19),
            Done = reader.GetInt32(20),
        };

    /// <summary>A rate as a percentage, for a result in words.</summary>
    public static string Percent(decimal rate) => (rate * 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
