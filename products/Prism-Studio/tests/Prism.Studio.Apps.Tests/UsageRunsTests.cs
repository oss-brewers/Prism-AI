using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>T11.3: the links of the runs the gateway's ledger names, read a page of runs at a time for usage by app and by design: each run's app,
/// design and the version it ran (the published version's number, or the live version the link recorded), and whether it was a test; a run
/// without a link, or another workspace's, is left out; a child run without a link counts under the run that started it.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class UsageRunsTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource _data = null!;
    private StudioDataSource _source = null!;
    private Guid _solution;
    private Guid _triage;
    private Guid _v4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        _data = NpgsqlDataSource.Create(app);
        _source = new StudioDataSource(_data);
        (_solution, _triage, _v4) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES
                ('acme', 'Acme', 'active', gen_random_uuid(), now(), now()), ('globex', 'Globex', 'active', gen_random_uuid(), now(), now());
            INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by)
                VALUES (@sol, 'acme', 'support', 'Support', gen_random_uuid(), now(), now(), gen_random_uuid());
            INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, owner_user_id, created_at, updated_at, updated_by) VALUES
                (@triage, 'acme', @sol, 'agent', 'triage', 'Triage', gen_random_uuid(), now(), now(), gen_random_uuid());
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
                VALUES (@v4, 'acme', @triage, 4, '{}', repeat('a', 64), '{}', '[]', 1, 'test', gen_random_uuid(), now());
            """, connection);
        seed.Parameters.AddWithValue("sol", _solution);
        seed.Parameters.AddWithValue("triage", _triage);
        seed.Parameters.AddWithValue("v4", _v4);
        await seed.ExecuteNonQueryAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await _data.DisposeAsync();

    private static RunLink Link(App? app, Guid design, string run, Guid? version = null, int? live = null, RunMode mode = RunMode.Live, WorkspaceId? workspace = null) =>
        new(new RunId(run), workspace ?? Make.Acme, RunComponent.Agents, run)
        {
            App = app?.Id,
            Design = design,
            DesignVersion = version,
            Version = live,
            Artefact = new ArtefactRef(ArtefactKind.Agent, "support--triage", "v1"),
            Mode = mode,
            Trigger = mode == RunMode.Test ? RunTrigger.Editor : RunTrigger.Chat,
            StartedByKind = "user",
            StartedBy = "user:ana",
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        };

    [Fact]
    public async Task A_page_of_runs_comes_back_with_its_app_design_version_and_mode()
    {
        var apps = new PostgreSqlAppStore(_source);
        var chat = App.Create(Guid.CreateVersion7(), Make.Acme, _solution, _triage, DesignKind.Agent, "support-chat", "Support chat", AppKind.Chat, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        await apps.AddAsync(chat, Ct);
        var links = new PostgreSqlRunLinkStore(_source, TimeProvider.System);
        await links.BeginAsync(Link(chat, _triage, "run_published", version: _v4), null, null, Ct);
        await links.BeginAsync(Link(chat, _triage, "run_live", live: 2), null, null, Ct);
        await links.BeginAsync(Link(null, _triage, "run_test", mode: RunMode.Test), null, null, Ct);
        var other = App.Create(Guid.CreateVersion7(), Make.Globex, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, "other", "Other", AppKind.Api, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        await links.BeginAsync(Link(other, other.DesignId, "run_globex", workspace: Make.Globex), null, null, Ct);

        var found = await new PostgreSqlUsageRuns(_source).FindAsync(Make.Acme, ["run_published", "run_live", "run_test", "run_globex", "run_gone", ""], Ct);

        found.Keys.Should().BeEquivalentTo(["run_published", "run_live", "run_test"], "a run without a link, and another workspace's, is left out");
        var published = found["run_published"];
        (published.App, published.AppSlug, published.AppName, published.Design, published.DesignSlug, published.DesignName, published.Version, published.Mode)
            .Should().Be((chat.Id, "support-chat", "Support chat", _triage, "triage", "Triage", 4, RunMode.Live));
        found["run_live"].Version.Should().Be(2, "the live version the link recorded when no published version is named");
        (found["run_test"].App, found["run_test"].Version, found["run_test"].Mode).Should().Be((null, null, RunMode.Test));
    }

    [Fact]
    public async Task A_child_run_without_a_link_counts_under_the_run_that_started_it__however_deep__and_a_record_is_kept_once()
    {
        var apps = new PostgreSqlAppStore(_source);
        var chat = App.Create(Guid.CreateVersion7(), Make.Acme, _solution, _triage, DesignKind.Agent, "team-chat", "Team chat", AppKind.Chat, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        await apps.AddAsync(chat, Ct);
        var links = new PostgreSqlRunLinkStore(_source, TimeProvider.System);
        await links.BeginAsync(Link(chat, _triage, "run_team", version: _v4), null, null, Ct);
        await links.BeginAsync(Link(null, _triage, "run_tried", mode: RunMode.Test), null, null, Ct);
        var children = new PostgreSqlRunChildren(_source, TimeProvider.System);
        await children.RecordAsync(Make.Acme, new RunId("run_team"), "run_member", Ct);
        await children.RecordAsync(Make.Acme, new RunId("run_team"), "run_member", Ct);
        await children.RecordAsync(Make.Acme, new RunId("run_member"), "run_helper", Ct);
        await children.RecordAsync(Make.Acme, new RunId("run_tried"), "run_tried_member", Ct);
        await children.RecordAsync(Make.Acme, new RunId("run_team"), "run_team", Ct);
        await children.RecordAsync(Make.Globex, new RunId("run_elsewhere"), "run_stray", Ct);

        var found = await new PostgreSqlUsageRuns(_source).FindAsync(Make.Acme, ["run_team", "run_member", "run_helper", "run_tried_member", "run_stray", "run_orphan"], Ct);

        found.Keys.Should().BeEquivalentTo(["run_team", "run_member", "run_helper", "run_tried_member"], "a run with neither a link nor a parent, and another workspace's, is left out");
        foreach (var child in new[] { "run_member", "run_helper" })
        {
            (found[child].Run, found[child].App, found[child].Design, found[child].Version, found[child].Mode).Should().Be((child, chat.Id, _triage, 4, RunMode.Live));
        }

        found["run_tried_member"].Mode.Should().Be(RunMode.Test, "a test's member is part of the test");
        await using var tx = await _source.BeginForAsync(Make.Acme, Ct);
        await using var count = tx.Command("SELECT count(*) FROM prism_studio.run_children");
        ((long)(await count.ExecuteScalarAsync(Ct))!).Should().Be(3, "a repeat and a run as its own child record nothing");
    }

    [Fact]
    public async Task More_than_a_page_of_runs_is_refused()
    {
        var runs = Enumerable.Range(0, IUsageRuns.PageSize + 1).Select(i => $"run_{i}").ToList();
        await FluentActions.Awaiting(async () => await new PostgreSqlUsageRuns(_source).FindAsync(Make.Acme, runs, Ct)).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }
}
