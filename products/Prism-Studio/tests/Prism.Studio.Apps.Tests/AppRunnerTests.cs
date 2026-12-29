using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Tests;

/// <summary>A runner over a migrated database and the fake agent plane.</summary>
public sealed class RunnerRig : IAsyncDisposable
{
    private RunnerRig(NpgsqlDataSource data, string owner, bool follow)
    {
        Data = data;
        Owner = owner;
        Source = new StudioDataSource(data);
        Apps = new PostgreSqlAppStore(Source);
        Sessions = new PostgreSqlSessionStore(Source, TimeProvider.System);
        Links = new PostgreSqlRunLinkStore(Source, TimeProvider.System);
        Jobs = new PostgreSqlJobQueue(Source, TimeProvider.System);
        Runner = new AppRunner(Apps, Sessions, Links, new PostgreSqlRunIdempotency(Source, TimeProvider.System), new PostgreSqlWorkspaceStates(Source), Agents, TimeProvider.System,
            follow ? new Following.RunFollowQueue(Jobs) : null, runs: Runs);
    }

    public StudioDataSource Source { get; }

    public PostgreSqlJobQueue Jobs { get; }

    public NpgsqlDataSource Data { get; }

    public string Owner { get; }

    public PostgreSqlAppStore Apps { get; }

    public PostgreSqlSessionStore Sessions { get; }

    public PostgreSqlRunLinkStore Links { get; }

    public FakeAgentPlane Agents { get; } = new FakeAgentPlane().AddAgent(new FakeAgent("support--triage", "v1") { Question = "Which order?" });

    /// <summary>The flows the rig's runner starts (T7.6).</summary>
    public FakeRunPlane Runs { get; } = new FakeRunPlane().AddWorkflow(new FakeWorkflow("support--flow", "1.0.0")
    {
        Result = System.Text.Json.JsonSerializer.SerializeToElement(new { node = "say", text = "Order A-7 shipped.", output = new { text = "Order A-7 shipped." } }),
        Events = [("custom.conversation-variable-set", new { properties = new { Key = "order", Value = "A-7" } })],
    });

    public AppRunner Runner { get; }

    public static async Task<RunnerRig> CreateAsync(PostgreSqlFixture postgres, bool follow = false)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        var rig = new RunnerRig(NpgsqlDataSource.Create(app), owner, follow);
        await rig.WorkspaceAsync(Make.Acme, "active");
        return rig;
    }

    public async Task WorkspaceAsync(WorkspaceId workspace, string state)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@w, @w, @s, gen_random_uuid(), now(), now()) ON CONFLICT (id) DO UPDATE SET state = EXCLUDED.state", connection);
        command.Parameters.AddWithValue("w", workspace.Value);
        command.Parameters.AddWithValue("s", state);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<App> LiveAppAsync(AppAccess access = AppAccess.Members, string agent = "support--triage", string slug = "support")
    {
        var app = Make.App(slug: slug);
        app.SetAccess(access, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, agent, "v1"), DateTimeOffset.UtcNow);
        await Apps.AddAsync(app, CancellationToken.None);
        return app;
    }

    public static Caller Member(WorkspaceRole role = WorkspaceRole.Builder) =>
        new(CallerKind.Member, new Principal(Make.Acme, "user:" + Ana, PrincipalKind.User).WithPermissions(PermissionMap.For(role)));

    public static readonly Guid Ana = Guid.Parse("0195f0a0-0000-7000-8000-000000000001");

    public static Caller Key() => new(CallerKind.ApiKey, new Principal(Make.Acme, "key:dev-1", PrincipalKind.Service));

    public ValueTask DisposeAsync() => Data.DisposeAsync();
}

/// <summary>T3.2: the app runner's eight steps for an agent, and each of its refusals (L07, section 1).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AppRunnerTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppRunRequest Request(App app, Caller? caller = null, string text = "Where is my order?") => new(AppRef.ById(app.Id), caller ?? RunnerRig.Member(), new AppInput(text));

    [Fact]
    public async Task A_run_is_started_with_the_links_identifier_and_the_users_message_and_its_session_made()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await rig.LiveAppAsync();
        var started = (await rig.Runner.StartAsync(Request(app) with { IdempotencyKey = "k1" }, Ct)).Value;

        var start = rig.Agents.StartOf(Make.Acme, started.Run);
        start.Should().NotBeNull();
        start!.Agent.Should().Be("support--triage");
        start.Version.Should().Be("v1");
        start.IdempotencyKey.Should().Be(started.Run.Value);
        start.Metadata.Should().Contain("prism.studio.app", app.Id.ToString()).And.Contain("prism.studio.trigger", "api");
        var link = await rig.Links.GetAsync(Make.Acme, started.Run, Ct);
        link!.ComponentRef.Should().Be(started.Run.Value);
        link.App.Should().Be(app.Id);
        var session = await rig.Sessions.GetAsync(Make.Acme, started.Session!.Value, Ct);
        session!.BusyRun.Should().Be(started.Run.Value);
        session.ComponentSession.Should().Be(start.Session);
        session.Party.Should().Be(new SessionParty.User(RunnerRig.Ana));
        (await rig.Sessions.ReadMessagesAsync(Make.Acme, session.Id, Ct)).Single().Text.Should().Be("Where is my order?");
    }

    [Fact]
    public async Task A_repeated_key_returns_the_first_run_and_a_different_request_under_it_is_refused()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await rig.LiveAppAsync();
        var first = (await rig.Runner.StartAsync(Request(app) with { IdempotencyKey = "k1" }, Ct)).Value;
        var again = (await rig.Runner.StartAsync(Request(app) with { IdempotencyKey = "k1" }, Ct)).Value;
        again.Run.Should().Be(first.Run);
        again.Session.Should().Be(first.Session);
        again.Duplicate.Should().BeTrue();
        (await rig.Runner.StartAsync(Request(app, text: "Something else") with { IdempotencyKey = "k1" }, Ct)).Error!.Code.Should().Be("studio.idempotency.mismatch");
    }

    [Fact]
    public async Task A_second_turn_while_one_runs_is_busy()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await rig.LiveAppAsync();
        var first = (await rig.Runner.StartAsync(Request(app), Ct)).Value;
        var second = await rig.Runner.StartAsync(Request(app) with { Session = first.Session, IdempotencyKey = "k2" }, Ct);
        second.Error!.Code.Should().Be(StudioErrors.SessionBusy);
        (await rig.Runner.StartAsync(Request(app) with { Session = first.Session, IdempotencyKey = "k2" }, Ct)).Error!.Code.Should().Be(StudioErrors.SessionBusy);
        await rig.Sessions.ReleaseAsync(Make.Acme, first.Session!.Value, first.Run, Ct);
        var third = (await rig.Runner.StartAsync(Request(app) with { Session = first.Session }, Ct)).Value;
        rig.Agents.StartOf(Make.Acme, third.Run)!.Session.Should().Be(rig.Agents.StartOf(Make.Acme, first.Run)!.Session);
    }

    [Fact]
    public async Task A_failed_start_marks_the_link_and_leaves_no_busy_session()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await rig.LiveAppAsync(agent: "support--unknown");
        var failed = await rig.Runner.StartAsync(Request(app) with { IdempotencyKey = "k3" }, Ct);
        failed.Error!.Code.Should().Be("agent.unknown");
        var links = await rig.Links.ListByAppAsync(Make.Acme, app.Id, 10, Ct);
        links.Single().FinalStatus.Should().Be(AppRunner.FailedToStart);
        (await rig.Sessions.GetAsync(Make.Acme, links[0].Session!.Value, Ct))!.BusyRun.Should().BeNull();
        (await rig.Runner.StartAsync(Request(app) with { IdempotencyKey = "k3" }, Ct)).Error!.Code.Should().Be("agent.unknown", "a key whose request started nothing is not kept");
    }

    [Fact]
    public async Task Each_refusal_has_its_code()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var live = await rig.LiveAppAsync();
        (await rig.Runner.StartAsync(new AppRunRequest(AppRef.BySlug("nothing"), RunnerRig.Member(), new AppInput("x")), Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);

        var notLive = Make.App(slug: "draft");
        await rig.Apps.AddAsync(notLive, Ct);
        (await rig.Runner.StartAsync(Request(notLive), Ct)).Error!.Code.Should().Be(StudioErrors.AppNotLive);

        live.Disable(DateTimeOffset.UtcNow);
        await rig.Apps.UpdateAsync(live, Ct);
        (await rig.Runner.StartAsync(Request(live), Ct)).Error!.Code.Should().Be(StudioErrors.AppDisabled);
        live.Enable(DateTimeOffset.UtcNow);
        await rig.Apps.UpdateAsync(live, Ct);

        (await rig.Runner.StartAsync(Request(live) with { Version = 1 }, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        var builder = new Caller(CallerKind.Builder, RunnerRig.Member().Principal);
        (await rig.Runner.StartAsync(Request(live, builder) with { Version = 7 }, Ct)).Error!.Code.Should().Be(StudioErrors.AppVersionUnknown);
        (await rig.Runner.StartAsync(Request(live, builder) with { Version = 1 }, Ct)).IsSuccess.Should().BeTrue();
        (await rig.Runner.StartAsync(Request(live, RunnerRig.Key()), Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        (await rig.Runner.StartAsync(Request(live) with { Session = Guid.NewGuid() }, Ct)).Error!.Code.Should().Be(StudioErrors.NotFound);

        var named = await rig.LiveAppAsync(AppAccess.Named, slug: "named");
        (await rig.Runner.StartAsync(Request(named), Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);

        var flow = Make.App(slug: "flow", design: DesignKind.Flow);
        flow.PublishEntry(new AppEntry(ArtefactKind.Workflow, "support--flow", "v1"), DateTimeOffset.UtcNow);
        await rig.Apps.AddAsync(flow, Ct);
        (await rig.Runner.StartAsync(Request(flow), Ct)).Error!.Code.Should().Be("workflow.unknown", "a flow's app starts through the run plane, which knows no such version");

        await rig.WorkspaceAsync(Make.Acme, "suspended");
        (await rig.Runner.StartAsync(Request(live), Ct)).Error!.Code.Should().Be(StudioErrors.WorkspaceNotActive);
    }
}

/// <summary>T3.2: a run started for a member carries the member; one started for a key carries the app's principal <c>app:&lt;id&gt;</c>.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class AppPlaneIdentityTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_member_runs_as_themselves_and_a_key_as_the_app()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var members = await rig.LiveAppAsync(AppAccess.Members);
        var byMember = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(members.Id), RunnerRig.Member(), new AppInput("hi")), ct)).Value;
        byMember.Principal.Subject.Should().Be("user:" + RunnerRig.Ana);
        rig.Agents.StartOf(Make.Acme, byMember.Run)!.User.Should().Be("user:" + RunnerRig.Ana);

        var keyed = await rig.LiveAppAsync(AppAccess.Key, slug: "keyed");
        var byKey = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(keyed.Id), RunnerRig.Key(), new AppInput("hi")), ct)).Value;
        byKey.Principal.Should().Match<Principal>(p => p.Subject == $"app:{keyed.Id}" && p.Kind == PrincipalKind.App);
        byKey.Principal.Permissions.Should().BeEquivalentTo(["runs.start", "runs.read", "runs.read_content", "runs.answer", "rag.knowledge.read"]);
        rig.Agents.StartOf(Make.Acme, byKey.Run)!.User.Should().BeNull();
        (await rig.Sessions.GetAsync(Make.Acme, byKey.Session!.Value, ct))!.Party.Should().Be(new SessionParty.Visitor($"app:{keyed.Id}"));

        var scoped = await rig.LiveAppAsync(AppAccess.Members, slug: "scoped");
        (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(scoped.Id), RunnerRig.Key() with { KeyScope = [scoped.Id] }, new AppInput("hi")), ct)).IsSuccess.Should().BeTrue();
    }
}

/// <summary>T6.5: an app's live version names a design version, whose entry the runner reads; the run's link records the version, so that an old
/// run opens on the canvas it ran. An app of the development command keeps its own entry.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class LiveDesignVersionTests(PostgreSqlFixture postgres)
{
    private sealed class Versions(Design.DesignVersionEntry? entry) : Design.IDesignVersions
    {
        public List<(Guid Design, int Number)> Asked { get; } = [];

        public ValueTask<Design.DesignVersionEntry?> EntryAsync(WorkspaceId workspace, Guid design, int number, CancellationToken ct)
        {
            Asked.Add((design, number));
            return ValueTask.FromResult(entry);
        }
    }

    [Fact]
    public async Task The_runner_runs_the_live_design_versions_entry_and_records_the_version_in_the_link()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var version = Guid.CreateVersion7();
        var versions = new Versions(new Design.DesignVersionEntry(version, new ArtefactRef(ArtefactKind.Agent, "support--triage", "v1")));
        var runner = new AppRunner(rig.Apps, rig.Sessions, rig.Links, new PostgreSqlRunIdempotency(rig.Source, TimeProvider.System), new PostgreSqlWorkspaceStates(rig.Source),
            rig.Agents, TimeProvider.System, versions: versions);
        var now = DateTimeOffset.UtcNow;
        var app = App.Restore(Guid.CreateVersion7(), Make.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), "desk", "Desk", AppKind.Api, 4, AppAccess.Members, false,
            Plans.PlanJson.EmptyObject, RunnerRig.Ana, now, now);
        await rig.Apps.AddAsync(app, ct);

        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Where is my order?")), ct);

        started.IsSuccess.Should().BeTrue(started.Error?.Message);
        versions.Asked.Should().Equal((app.DesignId, 4));
        rig.Agents.StartOf(Make.Acme, started.Value!.Run)!.Agent.Should().Be("support--triage");
        var link = await rig.Links.GetAsync(Make.Acme, started.Value.Run, ct);
        link!.DesignVersion.Should().Be(version);

        var gone = new AppRunner(rig.Apps, rig.Sessions, rig.Links, new PostgreSqlRunIdempotency(rig.Source, TimeProvider.System), new PostgreSqlWorkspaceStates(rig.Source),
            rig.Agents, TimeProvider.System, versions: new Versions(null));
        (await gone.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), ct)).Error!.Code.Should().Be(StudioErrors.AppNotLive);

        var developed = await rig.LiveAppAsync(slug: "developed");
        (await runner.StartAsync(new AppRunRequest(AppRef.ById(developed.Id), RunnerRig.Member(), new AppInput("x")), ct)).IsSuccess.Should().BeTrue();
        versions.Asked.Should().HaveCount(1, "an app of the development command keeps its own entry");
    }

    [Fact]
    public async Task The_link_records_the_live_version_read_at_the_start_and_a_builder_may_name_another()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var versions = new Versions(new Design.DesignVersionEntry(Guid.CreateVersion7(), new ArtefactRef(ArtefactKind.Agent, "support--triage", "v1")));
        var runner = new AppRunner(rig.Apps, rig.Sessions, rig.Links, new PostgreSqlRunIdempotency(rig.Source, TimeProvider.System), new PostgreSqlWorkspaceStates(rig.Source),
            rig.Agents, TimeProvider.System, versions: versions);
        var now = DateTimeOffset.UtcNow;
        var app = App.Restore(Guid.CreateVersion7(), Make.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), "desk", "Desk", AppKind.Api, 4, AppAccess.Members, false,
            Plans.PlanJson.EmptyObject, RunnerRig.Ana, now, now);
        await rig.Apps.AddAsync(app, ct);

        var live = await runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")), ct);
        (await rig.Links.GetAsync(Make.Acme, live.Value!.Run, ct))!.Version.Should().Be(4);
        rig.Agents.StartOf(Make.Acme, live.Value.Run)!.Metadata["prism.studio.version"].Should().Be("4");

        var builder = new Caller(CallerKind.Builder, RunnerRig.Member().Principal);
        var named = await runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), builder, new AppInput("x")) { Version = 2 }, ct);
        named.IsSuccess.Should().BeTrue(named.Error?.Message);
        versions.Asked.Should().EndWith((app.DesignId, 2));
        (await rig.Links.GetAsync(Make.Acme, named.Value!.Run, ct))!.Version.Should().Be(2);
        (await runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("x")) { Version = 2 }, ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
    }
}
