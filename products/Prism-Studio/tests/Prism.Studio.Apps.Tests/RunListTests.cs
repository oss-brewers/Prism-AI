using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>T11.1: the run list over <c>run_links</c>: each filter, pages that are stable, the design and the version each run ran read with it, and
/// at a million links the plan of every filter on an index of the table, never a scan of it (L02, section 10).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunListTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource _data = null!;
    private StudioDataSource _source = null!;
    private string _owner = null!;
    private Guid _solution;
    private Guid _intake;
    private Guid _triage;
    private Guid _v1;
    private Guid _v2;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        _owner = owner;
        _data = NpgsqlDataSource.Create(app);
        _source = new StudioDataSource(_data);
        (_solution, _intake, _triage, _v1, _v2) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var connection = new NpgsqlConnection(_owner);
        await connection.OpenAsync(Ct);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES
                ('acme', 'Acme', 'active', gen_random_uuid(), now(), now()), ('globex', 'Globex', 'active', gen_random_uuid(), now(), now());
            INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by)
                VALUES (@sol, 'acme', 'support', 'Support', gen_random_uuid(), now(), now(), gen_random_uuid());
            INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, owner_user_id, created_at, updated_at, updated_by) VALUES
                (@intake, 'acme', @sol, 'flow', 'intake', 'Intake', gen_random_uuid(), now(), now(), gen_random_uuid()),
                (@triage, 'acme', @sol, 'agent', 'triage', 'Triage', gen_random_uuid(), now(), now(), gen_random_uuid());
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
                VALUES (@v1, 'acme', @intake, 1, '{}', repeat('a', 64), '{}', '[]', 1, 'test', gen_random_uuid(), now()),
                       (@v2, 'acme', @intake, 2, '{}', repeat('b', 64), '{}', '[]', 1, 'test', gen_random_uuid(), now());
            """, connection);
        seed.Parameters.AddWithValue("sol", _solution);
        seed.Parameters.AddWithValue("intake", _intake);
        seed.Parameters.AddWithValue("triage", _triage);
        seed.Parameters.AddWithValue("v1", _v1);
        seed.Parameters.AddWithValue("v2", _v2);
        await seed.ExecuteNonQueryAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await _data.DisposeAsync();

    private App NewApp(string slug, Guid design, DesignKind kind) =>
        App.Create(Guid.CreateVersion7(), Make.Acme, _solution, design, kind, slug, slug, AppKind.Api, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;

    private static RunLink Link(App app, string run, DateTimeOffset at, Guid? version = null, string by = "user:ana", RunMode mode = RunMode.Live, RunTrigger trigger = RunTrigger.Api) =>
        new(new RunId(run), app.Workspace, RunComponent.Workflow, run)
        {
            App = app.Id,
            Design = app.DesignId,
            DesignVersion = version,
            Artefact = new ArtefactRef(ArtefactKind.Workflow, "support--intake", "v1"),
            Mode = mode,
            Trigger = trigger,
            StartedByKind = "user",
            StartedBy = by,
            StartedAt = at,
        };

    // Eight runs a minute apart, newest last: two apps, two versions, two starters, each mode and trigger, each ending.
    private async Task<(App Intake, App Triage, DateTimeOffset At)> SeedAsync()
    {
        var apps = new PostgreSqlAppStore(_source);
        var intake = NewApp("intake-app", _intake, DesignKind.Flow);
        var triage = NewApp("triage-app", _triage, DesignKind.Agent);
        await apps.AddAsync(intake, Ct);
        await apps.AddAsync(triage, Ct);
        var links = new PostgreSqlRunLinkStore(_source, TimeProvider.System);
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        var runs = new (RunLink Link, string? Status, decimal? Cost)[]
        {
            (Link(intake, "run_1", at, _v1), "completed", 0.0100m),
            (Link(intake, "run_2", at.AddMinutes(1), _v1, by: "user:bob"), "failed", 0.0020m),
            (Link(intake, "run_3", at.AddMinutes(2), _v2, mode: RunMode.Test, trigger: RunTrigger.Editor), "completed", null),
            (Link(intake, "run_4", at.AddMinutes(3), _v2, trigger: RunTrigger.Schedule), null, null),
            (Link(triage, "run_5", at.AddMinutes(4), by: "user:bob", trigger: RunTrigger.Chat), "cancelled", 0.5000m),
            (Link(triage, "run_6", at.AddMinutes(5), mode: RunMode.Evaluation, trigger: RunTrigger.Evaluation), Running.AppRunner.FailedToStart, null),
            (Link(triage, "run_7", at.AddMinutes(6)), null, null),
            (Link(triage, "run_8", at.AddMinutes(7), trigger: RunTrigger.Webhook), "completed", 1.2500m),
        };
        foreach (var (link, status, cost) in runs)
        {
            await links.BeginAsync(link, null, null, Ct);
            if (status is not null)
            {
                await links.FinishAsync(Make.Acme, link.Run, status, link.StartedAt.AddSeconds(30), cost, Ct);
            }
        }

        await links.BeginAsync(Link(NewApp("other", _intake, DesignKind.Flow), "run_globex", at) with { Workspace = Make.Globex }, null, null, Ct);
        return (intake, triage, at);
    }

    private async Task<string[]> RunsAsync(RunListQuery query) =>
        [.. (await new PostgreSqlRunList(_source).ListAsync(Make.Acme, query, Ct)).Items.Select(i => i.Link.Run.Value)];

    [Fact]
    public async Task Each_filter_finds_its_runs_newest_first_in_the_workspace_alone()
    {
        var (intake, triage, at) = await SeedAsync();

        (await RunsAsync(new RunListQuery())).Should().Equal("run_8", "run_7", "run_6", "run_5", "run_4", "run_3", "run_2", "run_1");
        (await RunsAsync(new RunListQuery { App = intake.Id })).Should().Equal("run_4", "run_3", "run_2", "run_1");
        (await RunsAsync(new RunListQuery { Design = _triage })).Should().Equal("run_8", "run_7", "run_6", "run_5");
        (await RunsAsync(new RunListQuery { DesignSlug = "intake" })).Should().Equal("run_4", "run_3", "run_2", "run_1");
        (await RunsAsync(new RunListQuery { Design = _intake, Version = 1 })).Should().Equal("run_2", "run_1");
        (await RunsAsync(new RunListQuery { Version = 2 })).Should().Equal("run_4", "run_3");
        (await RunsAsync(new RunListQuery { StartedBy = "user:bob" })).Should().Equal("run_5", "run_2");
        (await RunsAsync(new RunListQuery { Ended = ["completed"] })).Should().Equal("run_8", "run_3", "run_1");
        (await RunsAsync(new RunListQuery { Ended = ["failed"] })).Should().Equal(new[] { "run_6", "run_2" }, "a run that did not start failed");
        (await RunsAsync(new RunListQuery { Open = true })).Should().Equal("run_7", "run_4");
        (await RunsAsync(new RunListQuery { Mode = RunMode.Test })).Should().Equal("run_3");
        (await RunsAsync(new RunListQuery { Mode = RunMode.Live })).Should().Equal("run_8", "run_7", "run_5", "run_4", "run_2", "run_1");
        (await RunsAsync(new RunListQuery { Trigger = RunTrigger.Schedule })).Should().Equal("run_4");
        (await RunsAsync(new RunListQuery { From = at.AddMinutes(2), To = at.AddMinutes(5) })).Should().Equal("run_5", "run_4", "run_3");
        (await RunsAsync(new RunListQuery { MinCost = 0.01m })).Should().Equal("run_8", "run_5", "run_1");
        (await RunsAsync(new RunListQuery { MaxCost = 0.01m })).Should().Equal(new[] { "run_2", "run_1" }, "an unknown cost is matched by no bound");
        (await RunsAsync(new RunListQuery { App = triage.Id, Ended = ["completed"], MinCost = 1m })).Should().Equal("run_8");
        (await new PostgreSqlRunList(_source).ListAsync(Make.Globex, new RunListQuery(), Ct)).Items.Select(i => i.Link.Run.Value).Should().Equal("run_globex");
    }

    [Fact]
    public async Task A_run_comes_with_its_design_and_the_version_it_ran_and_pages_are_stable()
    {
        await SeedAsync();
        var list = new PostgreSqlRunList(_source);

        var one = await list.GetAsync(Make.Acme, new RunId("run_2"), Ct);
        one!.DesignSlug.Should().Be("intake");
        one.DesignKind.Should().Be("flow");
        one.Version.Should().Be(1);
        one.AppSlug.Should().Be("intake-app");
        one.SolutionSlug.Should().Be("support");
        one.Link.FinalStatus.Should().Be("failed");
        one.Link.Cost.Should().Be(0.0020m);
        (await list.GetAsync(Make.Acme, new RunId("run_7"), Ct))!.Version.Should().BeNull("a run without a version is a test of a draft or an app of the development command");

        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await list.ListAsync(Make.Acme, new RunListQuery { Limit = 3, Cursor = cursor }, Ct);
            page.Items.Should().HaveCountLessThanOrEqualTo(3);
            seen.AddRange(page.Items.Select(i => i.Link.Run.Value));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        seen.Should().Equal("run_8", "run_7", "run_6", "run_5", "run_4", "run_3", "run_2", "run_1");
        PostgreSqlRunList.Cursor.Parse("not a cursor").Should().BeNull();
    }

    [Fact]
    public async Task A_run_taken_up_again_has_its_ending_taken_off_its_link()
    {
        await SeedAsync();
        var list = new PostgreSqlRunList(_source);

        await list.ReopenAsync(Make.Acme, new RunId("run_2"), Ct);

        var reopened = await list.GetAsync(Make.Acme, new RunId("run_2"), Ct);
        reopened!.Link.FinalStatus.Should().BeNull();
        reopened.Link.FinishedAt.Should().BeNull();
        (await RunsAsync(new RunListQuery { Open = true })).Should().Contain("run_2");
    }

    [Fact]
    public async Task At_a_million_links_every_filter_reads_an_index_of_the_table_and_never_scans_it()
    {
        var (intake, triage, at) = await SeedAsync();
        await using (var tx = await _source.BeginForAsync(Make.Acme, Ct))
        {
            await using var fill = tx.Command("""
                INSERT INTO prism_studio.run_links (workspace_id, run_id, component, component_ref, app_id, design_id, design_version_id, artefact_kind, artefact_name,
                                                    artefact_version, mode, trigger, started_by_kind, started_by, started_at, final_status, finished_at, cost)
                SELECT 'acme', 'bulk_' || i, 'workflow', 'bulk_' || i,
                       CASE i % 4 WHEN 0 THEN @intake_app WHEN 1 THEN @triage_app ELSE gen_random_uuid() END,
                       CASE i % 2 WHEN 0 THEN @intake ELSE @triage END,
                       CASE i % 4 WHEN 0 THEN @v1 WHEN 2 THEN @v2 END,
                       'workflow', 'support--intake', 'v1',
                       CASE WHEN i % 10 = 0 THEN 'test' ELSE 'live' END,
                       CASE i % 3 WHEN 0 THEN 'api' WHEN 1 THEN 'chat' ELSE 'schedule' END,
                       'user', 'user:' || (i % 500),
                       date_trunc('month', now()) + (i % 40000) * interval '1 second',
                       CASE WHEN i % 50 = 0 THEN NULL WHEN i % 7 = 0 THEN 'failed' ELSE 'completed' END,
                       CASE WHEN i % 50 = 0 THEN NULL ELSE date_trunc('month', now()) + (i % 40000) * interval '1 second' + interval '5 seconds' END,
                       CASE WHEN i % 50 = 0 THEN NULL ELSE (i % 1000) / 1000.0 END
                  FROM generate_series(1, 1000000) AS i
                """);
            fill.CommandTimeout = 600;
            fill.Parameters.AddWithValue("intake_app", intake.Id);
            fill.Parameters.AddWithValue("triage_app", triage.Id);
            fill.Parameters.AddWithValue("intake", _intake);
            fill.Parameters.AddWithValue("triage", _triage);
            fill.Parameters.AddWithValue("v1", _v1);
            fill.Parameters.AddWithValue("v2", _v2);
            await fill.ExecuteNonQueryAsync(Ct);
            await tx.CommitAsync(Ct);
        }

        await using (var owner = new NpgsqlConnection(_owner))
        {
            await owner.OpenAsync(Ct);
            await using var analyse = new NpgsqlCommand("ANALYZE prism_studio.run_links", owner) { CommandTimeout = 600 };
            await analyse.ExecuteNonQueryAsync(Ct);
        }

        var queries = new Dictionary<string, RunListQuery>(StringComparer.Ordinal)
        {
            ["newest"] = new(),
            ["app"] = new() { App = intake.Id },
            ["design"] = new() { Design = _intake },
            ["design slug"] = new() { DesignSlug = "triage" },
            ["version"] = new() { Design = _intake, Version = 2 },
            ["starter"] = new() { StartedBy = "user:42" },
            ["ended"] = new() { Ended = ["failed"] },
            ["open"] = new() { Open = true },
            ["mode"] = new() { Mode = RunMode.Test },
            ["trigger"] = new() { Trigger = RunTrigger.Schedule },
            ["period"] = new() { From = at.AddDays(-40), To = DateTimeOffset.UtcNow.AddDays(40) },
            // The costliest runs: a bound that a few of the runs pass, as a person looking for what spent most sets it.
            ["cost"] = new() { MinCost = 0.995m },
            ["app and status"] = new() { App = triage.Id, Ended = ["completed"] },
            ["next page"] = new() { App = intake.Id, Cursor = PostgreSqlRunList.Cursor.Of(Link(intake, "bulk_500000", DateTimeOffset.UtcNow)) },
        };
        foreach (var (name, query) in queries)
        {
            var (sql, parameters) = PostgreSqlRunList.Build(Make.Acme, query);
            await using var tx = await _source.BeginForAsync(Make.Acme, Ct);
            await using var explain = tx.Command("EXPLAIN " + sql);
            foreach (var parameter in parameters)
            {
                explain.Parameters.Add(parameter);
            }

            var plan = new List<string>();
            await using (var reader = await explain.ExecuteReaderAsync(Ct))
            {
                while (await reader.ReadAsync(Ct))
                {
                    plan.Add(reader.GetString(0));
                }
            }

            var text = string.Join('\n', plan);
            text.Should().Contain("Index", $"the filter '{name}' reads an index of run_links:\n{text}");
            text.Should().NotContain("Seq Scan on run_links", $"the filter '{name}' never scans run_links:\n{text}");
        }
    }
}
