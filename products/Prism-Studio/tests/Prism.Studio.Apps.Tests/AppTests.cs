using System.Text.Json;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;

internal static class Make
{
    public static readonly WorkspaceId Acme = new("acme");
    public static readonly WorkspaceId Globex = new("globex");

    public static App App(WorkspaceId? workspace = null, string slug = "support", AppKind kind = AppKind.Api, DesignKind design = DesignKind.Agent) =>
        Domain.App.Create(Guid.CreateVersion7(), workspace ?? Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), design, slug, "Support", kind, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;

    public static RunLink Link(App app, RunId run, Guid? session = null, string startedBy = "user:ana", DateTimeOffset? at = null) =>
        new(run, app.Workspace, RunComponent.Agents, run.Value)
        {
            App = app.Id,
            Design = app.DesignId,
            Artefact = new ArtefactRef(ArtefactKind.Agent, "support--triage", "v1"),
            Session = session,
            Mode = RunMode.Live,
            Trigger = RunTrigger.Api,
            StartedByKind = "user",
            StartedBy = startedBy,
            StartedAt = at ?? DateTimeOffset.UtcNow,
        };
}

/// <summary>T3.1: an app's kind serves only designs of fitting kinds, and a disabled or unpublished app starts nothing (design 06, section 1).</summary>
public sealed class AppTests
{
    [Theory]
    [InlineData(AppKind.Chat, DesignKind.Agent, true)]
    [InlineData(AppKind.Chat, DesignKind.Team, true)]
    [InlineData(AppKind.Chat, DesignKind.Flow, true)]
    [InlineData(AppKind.Chat, DesignKind.Context, false)]
    [InlineData(AppKind.Api, DesignKind.Context, true)]
    [InlineData(AppKind.Schedule, DesignKind.Team, false)]
    [InlineData(AppKind.Webhook, DesignKind.Flow, true)]
    [InlineData(AppKind.Channel, DesignKind.Agent, true)]
    [InlineData(AppKind.Channel, DesignKind.Context, false)]
    [InlineData(AppKind.Search, DesignKind.Context, true)]
    [InlineData(AppKind.Search, DesignKind.Agent, false)]
    public void A_kind_of_app_serves_only_fitting_designs(AppKind app, DesignKind design, bool serves)
    {
        AppKinds.Serves(app, design).Should().Be(serves);
        var created = Domain.App.Create(Guid.NewGuid(), Make.Acme, Guid.NewGuid(), Guid.NewGuid(), design, "support", "Support", app, Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        created.IsSuccess.Should().Be(serves);
        if (!serves)
        {
            created.Error!.Code.Should().Be(StudioErrors.DesignInvalid);
        }
    }

    [Theory]
    [InlineData("Bad Slug", "Support")]
    [InlineData("support", "")]
    public void A_slug_or_name_that_is_not_valid_is_refused(string slug, string name) =>
        Domain.App.Create(Guid.NewGuid(), Make.Acme, Guid.NewGuid(), Guid.NewGuid(), DesignKind.Agent, slug, name, AppKind.Api, Guid.NewGuid(), DateTimeOffset.UnixEpoch)
            .Error!.Kind.Should().Be(ErrorKind.Validation);

    [Fact]
    public void An_app_starts_its_live_entry_and_nothing_when_disabled_or_not_live()
    {
        var app = Make.App();
        app.Entry().Error!.Code.Should().Be(StudioErrors.AppNotLive);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--triage", "v1"), DateTimeOffset.UnixEpoch);
        app.LiveVersion.Should().Be(1);
        app.Entry().Value.Should().Be(new AppEntry(ArtefactKind.Agent, "support--triage", "v1"));
        app.PublishEntry(new AppEntry(ArtefactKind.Workflow, "support--flow", "v2"), DateTimeOffset.UnixEpoch);
        app.LiveVersion.Should().Be(2);
        app.Entry().Value.Kind.Should().Be(ArtefactKind.Workflow);
        app.Disable(DateTimeOffset.UnixEpoch);
        app.Entry().Error!.Code.Should().Be(StudioErrors.AppDisabled);
        app.Enable(DateTimeOffset.UnixEpoch);
        app.Entry().IsSuccess.Should().BeTrue();
        app.SetAccess(AppAccess.Link, DateTimeOffset.UnixEpoch);
        app.Access.Should().Be(AppAccess.Link);
    }

    [Fact]
    public void A_version_made_live_replaces_the_development_commands_entry_and_a_name_is_checked()
    {
        var app = Make.App();
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--triage", "v1"), DateTimeOffset.UnixEpoch);
        app.SetOption("cancelOnLeave", true, DateTimeOffset.UnixEpoch);

        app.SetLive(3, DateTimeOffset.UnixEpoch.AddMinutes(1));

        app.LiveVersion.Should().Be(3);
        app.UpdatedAt.Should().Be(DateTimeOffset.UnixEpoch.AddMinutes(1));
        app.Settings.TryGetProperty("entry", out _).Should().BeFalse("the live version's own entry is run from now on");
        app.Settings.GetProperty("cancelOnLeave").GetBoolean().Should().BeTrue();
        app.Entry().Error!.Code.Should().Be(StudioErrors.AppNotLive, "the entry comes from the design version, which the runner reads");
        FluentActions.Invoking(() => app.SetLive(0, DateTimeOffset.UnixEpoch)).Should().Throw<ArgumentOutOfRangeException>();
        app.Rename("  Front desk ", DateTimeOffset.UnixEpoch).IsSuccess.Should().BeTrue();
        app.Name.Should().Be("Front desk");
        app.Rename(" ", DateTimeOffset.UnixEpoch).Error!.Kind.Should().Be(ErrorKind.Validation);
    }

    [Fact]
    public void Names_of_kinds_round_trip()
    {
        AppKinds.Name(AppKind.Webhook).Should().Be("webhook");
        AppKinds.Parse<RunTrigger>("editor").Should().Be(RunTrigger.Editor);
    }
}

/// <summary>Stores of the Apps module on a migrated database.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AppStoreTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource _data = null!;
    private StudioDataSource _source = null!;
    private string _owner = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        _owner = owner;
        _data = NpgsqlDataSource.Create(app);
        _source = new StudioDataSource(_data);
    }

    public async ValueTask DisposeAsync() => await _data.DisposeAsync();

    [Fact]
    public async Task An_app_is_stored_found_by_slug_and_updated_and_slugs_are_unique_in_a_workspace()
    {
        var apps = new PostgreSqlAppStore(_source);
        var app = Make.App();
        (await apps.AddAsync(app, Ct)).Should().BeTrue();
        (await apps.AddAsync(Make.App(), Ct)).Should().BeFalse();
        (await apps.AddAsync(Make.App(Make.Globex), Ct)).Should().BeTrue();
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--triage", "v1"), DateTimeOffset.UtcNow);
        app.Disable(DateTimeOffset.UtcNow);
        await apps.UpdateAsync(app, Ct);
        var found = await apps.FindBySlugAsync(Make.Acme, "support", Ct);
        found!.Id.Should().Be(app.Id);
        found.LiveVersion.Should().Be(1);
        found.Disabled.Should().BeTrue();
        found.Settings.GetProperty("entry").GetProperty("name").GetString().Should().Be("support--triage");
        (await apps.GetAsync(Make.Globex, app.Id, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_session_is_taken_by_one_run_at_a_time_and_is_a_users_or_a_visitors()
    {
        var apps = new PostgreSqlAppStore(_source);
        var app = Make.App();
        await apps.AddAsync(app, Ct);
        var sessions = new PostgreSqlSessionStore(_source, TimeProvider.System);
        var session = new Session(Guid.CreateVersion7(), Make.Acme, app.Id, new SessionParty.User(Guid.CreateVersion7())) { CreatedAt = DateTimeOffset.UtcNow };
        await sessions.AddAsync(session, Ct);
        (await sessions.TryTakeAsync(Make.Acme, session.Id, new RunId("run_1"), Ct)).Should().BeTrue();
        (await sessions.TryTakeAsync(Make.Acme, session.Id, new RunId("run_2"), Ct)).Should().BeFalse();
        await sessions.ReleaseAsync(Make.Acme, session.Id, new RunId("run_2"), Ct);
        (await sessions.GetAsync(Make.Acme, session.Id, Ct))!.BusyRun.Should().Be("run_1");
        await sessions.ReleaseAsync(Make.Acme, session.Id, new RunId("run_1"), Ct);
        (await sessions.TryTakeAsync(Make.Acme, session.Id, new RunId("run_2"), Ct)).Should().BeTrue();
        await sessions.SetComponentSessionAsync(Make.Acme, session.Id, "ses_1", Ct);
        await sessions.SetComponentSessionAsync(Make.Acme, session.Id, "ses_2", Ct);
        (await sessions.GetAsync(Make.Acme, session.Id, Ct))!.ComponentSession.Should().Be("ses_1");

        var visitor = new Session(Guid.CreateVersion7(), Make.Acme, app.Id, new SessionParty.Visitor("v-1")) { Title = "Hi" };
        await sessions.AddAsync(visitor, Ct);
        (await sessions.GetAsync(Make.Acme, visitor.Id, Ct))!.Party.Should().Be(new SessionParty.Visitor("v-1"));
        (await sessions.GetAsync(Make.Globex, visitor.Id, Ct)).Should().BeNull();

        await using var owner = new NpgsqlConnection(_owner);
        await owner.OpenAsync(Ct);
        await using var both = new NpgsqlCommand("INSERT INTO prism_studio.sessions (id, workspace_id, app_id, user_id, visitor_id, created_at, last_activity_at) VALUES (gen_random_uuid(), 'acme', @a, gen_random_uuid(), 'v', now(), now())", owner);
        both.Parameters.AddWithValue("a", app.Id);
        await FluentActions.Awaiting(() => both.ExecuteNonQueryAsync(Ct)).Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task A_run_begins_with_its_session_its_message_and_its_link_in_one_transaction()
    {
        var apps = new PostgreSqlAppStore(_source);
        var app = Make.App();
        await apps.AddAsync(app, Ct);
        var sessions = new PostgreSqlSessionStore(_source, TimeProvider.System);
        var session = new Session(Guid.CreateVersion7(), Make.Acme, app.Id, new SessionParty.User(Guid.CreateVersion7()));
        await sessions.AddAsync(session, Ct);
        var links = new PostgreSqlRunLinkStore(_source, TimeProvider.System);

        (await links.BeginAsync(Make.Link(app, new RunId("run_1"), session.Id), new Message(Guid.CreateVersion7(), session.Id, "user", "Hello"), null, Ct)).Should().BeTrue();
        (await links.BeginAsync(Make.Link(app, new RunId("run_2"), session.Id), new Message(Guid.CreateVersion7(), session.Id, "user", "Again"), null, Ct)).Should().BeFalse();
        (await links.GetAsync(Make.Acme, new RunId("run_2"), Ct)).Should().BeNull();
        var transcript = await sessions.ReadMessagesAsync(Make.Acme, session.Id, Ct);
        transcript.Should().ContainSingle().Which.Should().Match<Message>(m => m.Ordinal == 1 && m.Text == "Hello" && m.Run == new RunId("run_1"));
        (await sessions.GetAsync(Make.Acme, session.Id, Ct))!.MessageCount.Should().Be(1);

        var link = await links.GetAsync(Make.Acme, new RunId("run_1"), Ct);
        link!.Session.Should().Be(session.Id);
        link.Artefact.Should().Be(new ArtefactRef(ArtefactKind.Agent, "support--triage", "v1"));
        await links.FinishAsync(Make.Acme, new RunId("run_1"), "completed", DateTimeOffset.UtcNow, 0.25m, Ct);
        await links.FinishAsync(Make.Acme, new RunId("run_1"), "failed", DateTimeOffset.UtcNow, null, Ct);
        var finished = await links.GetAsync(Make.Acme, new RunId("run_1"), Ct);
        finished!.FinalStatus.Should().Be("completed");
        finished.Cost.Should().Be(0.25m);
        (await links.GetAsync(Make.Globex, new RunId("run_1"), Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await links.BeginAsync(Make.Link(app, new RunId("run_9")), new Message(Guid.CreateVersion7(), Guid.CreateVersion7(), "user", "x"), null, Ct))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Runs_are_found_by_app_design_and_starter_newest_first_through_their_indexes()
    {
        var apps = new PostgreSqlAppStore(_source);
        var app = Make.App();
        await apps.AddAsync(app, Ct);
        var links = new PostgreSqlRunLinkStore(_source, TimeProvider.System);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 3; i++)
        {
            await links.BeginAsync(Make.Link(app, new RunId($"run_{i}"), startedBy: i == 1 ? "user:bob" : "user:ana", at: now.AddSeconds(i)), null, null, Ct);
        }

        (await links.ListByAppAsync(Make.Acme, app.Id, 10, Ct)).Select(l => l.Run.Value).Should().Equal("run_2", "run_1", "run_0");
        (await links.ListByDesignAsync(Make.Acme, app.DesignId, 2, Ct)).Should().HaveCount(2);
        (await links.ListByStarterAsync(Make.Acme, "user:bob", 10, Ct)).Select(l => l.Run.Value).Should().Equal("run_1");
        (await links.ListByAppAsync(Make.Globex, app.Id, 10, Ct)).Should().BeEmpty();

        foreach (var (where, column) in new[] { ("app_id = @k", "app_id"), ("design_id = @k", "design_id"), ("started_by = @k", "started_by") })
        {
            await using var tx = await _source.BeginForAsync(Make.Acme, Ct);
            await using (var off = tx.Command("SET LOCAL enable_seqscan = off"))
            {
                await off.ExecuteNonQueryAsync(Ct);
            }

            await using var explain = tx.Command("EXPLAIN " + PostgreSqlRunLinkStore.ListQuery(where));
            explain.Parameters.AddWithValue("w", "acme");
            explain.Parameters.AddWithValue("k", column == "started_by" ? "user:bob" : (object)app.Id);
            explain.Parameters.AddWithValue("limit", 50);
            var plan = string.Join('\n', await ReadAllAsync(explain));
            plan.Should().Contain("Index").And.Contain(column).And.NotContain("Seq Scan");
        }
    }

    private static async Task<List<string>> ReadAllAsync(NpgsqlCommand command)
    {
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    [Fact]
    public async Task Each_table_and_partition_of_the_module_has_forced_row_level_security()
    {
        await using var owner = new NpgsqlConnection(_owner);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT c.relname, c.relrowsecurity AND c.relforcerowsecurity FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p')
               AND (c.relname IN ('apps', 'app_live_history', 'sessions', 'messages', 'run_links') OR c.relname LIKE 'messages\_%' OR c.relname LIKE 'run\_links\_%')
            """, owner);
        var tables = new Dictionary<string, bool>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables[reader.GetString(0)] = reader.GetBoolean(1);
            }
        }

        tables.Keys.Should().Contain(["apps", "app_live_history", "sessions", "messages", "run_links"]);
        tables.Keys.Count(k => k.StartsWith("messages_", StringComparison.Ordinal)).Should().Be(3);
        tables.Keys.Count(k => k.StartsWith("run_links_", StringComparison.Ordinal)).Should().Be(3);
        tables.Should().OnlyContain(t => t.Value);
        await using var again = new NpgsqlCommand("SELECT prism_studio.create_month_partitions('run_links', current_date, 3)", owner);
        ((int)(await again.ExecuteScalarAsync(Ct))!).Should().Be(0);
    }
}
