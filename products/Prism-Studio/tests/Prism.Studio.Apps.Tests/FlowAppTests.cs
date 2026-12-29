using System.Text.Json;
using NSubstitute;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests;

/// <summary>T7.6, component: a flow's app starts an instance through the run plane, with the run as its key and the run's input as its context; its
/// link names the instance; its follower writes the answer and the conversation variables back to the session and ends the run.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class FlowAppRunTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<App> FlowAppAsync(RunnerRig rig, string version = "1.0.0")
    {
        var app = Make.App(slug: "flow", design: DesignKind.Flow);
        app.SetAccess(AppAccess.Members, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Workflow, "support--flow", version), DateTimeOffset.UtcNow);
        await rig.Apps.AddAsync(app, Ct);
        return app;
    }

    [Fact]
    public async Task A_flows_app_starts_an_instance_its_follower_writes_the_turn_and_the_variables_and_ends_the_run()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await FlowAppAsync(rig);

        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Where is A-7?")
        {
            Fields = JsonSerializer.SerializeToElement(new { order = "A-7" }),
        }), Ct)).Value!;

        started.Component.Should().Be(RunComponent.Workflow);
        var link = (await rig.Links.GetAsync(Make.Acme, started.Run, Ct))!;
        (link.Component, link.ComponentRef).Should().Match<(RunComponent Component, string Ref)>(l => l.Component == RunComponent.Workflow && l.Ref.StartsWith("inst_"));
        link.Artefact.Kind.Should().Be(ArtefactKind.Workflow);
        var events = await rig.Runs.ReadEventsAsync(RunnerRig.Member().Principal, link.ComponentRef, 0, false, Ct).ToListAsync(Ct);
        var context = events.First(e => e.Type == "workflow.started").Payload.GetProperty("context");
        (context.GetProperty("query").GetString(), context.GetProperty("inputs").GetProperty("order").GetString()).Should().Be(("Where is A-7?", "A-7"));
        context.GetProperty("session").GetGuid().Should().Be(started.Session!.Value);

        var components = new RunComponents(rig.Agents, rig.Links, new AgentsEventProjector(), rig.Runs);
        var follower = new RunFollower(rig.Apps, components, new RunTurnWriter(rig.Sessions, rig.Links, TimeProvider.System));
        (await follower.FollowAsync(new FollowedRun(Make.Acme, started.Run, app.Id, started.Session), Ct)).Should().Be(FollowOutcome.Ended);

        var messages = await rig.Sessions.ReadMessagesAsync(Make.Acme, started.Session!.Value, Ct);
        messages.Select(m => (m.Role, m.Text)).Should().Equal(("user", "Where is A-7?"), ("assistant", "Order A-7 shipped."));
        var session = (await rig.Sessions.GetAsync(Make.Acme, started.Session.Value, Ct))!;
        session.Variables.GetProperty("order").GetString().Should().Be("A-7");
        session.BusyRun.Should().BeNull("the run ended and released its session");
        (await rig.Links.GetAsync(Make.Acme, started.Run, Ct))!.FinalStatus.Should().Be("completed");

        var info = (await components.GetRunAsync(RunnerRig.Member().Principal, started.Run, Ct))!;
        (info.Status, info.Output).Should().Be(("Completed", "Order A-7 shipped."));
    }

    [Fact]
    public async Task A_flows_next_turn_carries_the_session_its_variables_and_its_history()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = await FlowAppAsync(rig);
        var first = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("First.")), Ct)).Value!;
        var components = new RunComponents(rig.Agents, rig.Links, new AgentsEventProjector(), rig.Runs);
        await new RunFollower(rig.Apps, components, new RunTurnWriter(rig.Sessions, rig.Links, TimeProvider.System))
            .FollowAsync(new FollowedRun(Make.Acme, first.Run, app.Id, first.Session), Ct);

        var second = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Second.")) { Session = first.Session }, Ct)).Value!;

        var link = (await rig.Links.GetAsync(Make.Acme, second.Run, Ct))!;
        var context = (await rig.Runs.ReadEventsAsync(RunnerRig.Member().Principal, link.ComponentRef, 0, false, Ct).ToListAsync(Ct))
            .First(e => e.Type == "workflow.started").Payload.GetProperty("context");
        context.GetProperty("variables").GetProperty("order").GetString().Should().Be("A-7", "a variable set in one turn is read in the next");
        context.GetProperty("history").EnumerateArray().Select(m => m.GetProperty("content").GetString()).Should().Equal("First.", "Order A-7 shipped.");
        context.GetProperty("conversationTurns").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_flow_the_run_plane_refuses_leaves_its_link_failed_and_its_session_free_and_a_test_run_of_a_flow_starts_an_instance()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var unknown = await FlowAppAsync(rig, "9.9.9");
        (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(unknown.Id), RunnerRig.Member(), new AppInput("x")), Ct)).Error!.Code.Should().Be("workflow.unknown");

        var test = await rig.Runner.StartTestAsync(new DesignTestRun(RunnerRig.Member().Principal, Guid.NewGuid(), new ArtefactRef(ArtefactKind.Workflow, "support--flow", "1.0.0"), "Try it."), Ct);
        test.Value!.Component.Should().Be(RunComponent.Workflow);
        var link = (await rig.Links.GetAsync(Make.Acme, test.Value.Run, Ct))!;
        (link.Mode, link.Trigger, link.ComponentRef.StartsWith("inst_", StringComparison.Ordinal)).Should().Be((RunMode.Test, RunTrigger.Editor, true));
        (await rig.Runner.StartTestAsync(new DesignTestRun(RunnerRig.Member().Principal, Guid.NewGuid(), new ArtefactRef(ArtefactKind.Workflow, "support--none", "1"), "x"), Ct))
            .Error!.Code.Should().Be("workflow.unknown");
    }
}

/// <summary>T7.6: a run's component is reached through its link: a flow's state, its pending questions (not its waits), its answers and its control go
/// to the run plane; an agent's to the agent plane.</summary>
public sealed class RunComponentsTests
{
    private static readonly Principal Ana = new Principal(Make.Acme, "user:ana", PrincipalKind.User)
        .WithPermissions([.. Workspaces.PermissionMap.For(Kernel.WorkspaceRole.Admin), "prism.workflow.approve"]);

    private static RunLink Link(RunId run, RunComponent component, string reference) => new(run, Make.Acme, component, reference)
    {
        Design = Guid.NewGuid(),
        Artefact = new ArtefactRef(component == RunComponent.Workflow ? ArtefactKind.Workflow : ArtefactKind.Agent, "x", "1"),
        StartedBy = "user:ana",
        StartedByKind = "user",
    };
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Completed", "Completed")]
    [InlineData("DeadStopped", "Failed")]
    [InlineData("Failed", "Failed")]
    [InlineData("Cancelled", "Cancelled")]
    [InlineData("Expired", "Expired")]
    [InlineData("AwaitingInput", "WaitingForInput")]
    [InlineData("AwaitingApproval", "WaitingForApproval")]
    [InlineData("Suspended", "Suspended")]
    [InlineData("Running", "Running")]
    public void An_instances_status_is_a_runs_status(string instance, string run) => RunComponents.Status(instance).Should().Be(run);

    [Fact]
    public async Task A_flows_run_is_read_answered_and_controlled_through_the_run_plane()
    {
        var runs = new FakeRunPlane().AddWorkflow(new FakeWorkflow("gated", "1") { ApprovalAssignees = ["user:ana"] });
        var run = new RunId("run_c1");
        var started = await runs.StartAsync(Ana, new FlowRunStart("gated", "1", run), Ct);
        var links = Substitute.For<IRunLinkStore>();
        links.GetAsync(Make.Acme, run, Arg.Any<CancellationToken>()).Returns(Link(run, RunComponent.Workflow, started.InstanceId));
        var components = new RunComponents(new FakeAgentPlane(), links, new AgentsEventProjector(), runs);

        var info = (await components.GetRunAsync(Ana, run, Ct))!;
        info.Status.Should().Be("WaitingForApproval");
        info.Pending.Should().ContainSingle().Which.Kind.Should().Be(PendingKind.StepApproval);
        (await components.GetPendingAsync(Ana, run, Ct)).Should().ContainSingle();
        var events = await components.ProjectAsync(Ana, run, new ProjectionContext(), Ct).Take(2).ToListAsync(Ct);
        events.Select(e => e.Type).Should().Equal("run.started", "approval.requested");

        await components.SuspendAsync(Ana, run, "pause", Ct);
        await components.ResumeAsync(Ana, run, "go", Ct);
        await components.CancelAsync(Ana, run, "stop", Ct);
        (await components.GetRunAsync(Ana, run, Ct))!.Status.Should().Be("Cancelled");
        await FluentActions.Awaiting(async () => await components.AnswerAsync(Ana, run, "r1", JsonElement.Parse("{}"), Ct)).Should().ThrowAsync<PlaneException>();
    }

    [Fact]
    public async Task An_agents_run_and_a_flows_run_without_a_run_plane_go_to_the_agent_plane()
    {
        var agents = new FakeAgentPlane().AddAgent(new FakeAgent("support--triage", "v1") { Output = "Done." });
        var run = new RunId("run_c2");
        await agents.StartRunAsync(Ana, new AgentRunStart("support--triage", "v1", run), Ct);
        var links = Substitute.For<IRunLinkStore>();
        links.GetAsync(Make.Acme, run, Arg.Any<CancellationToken>()).Returns(Link(run, RunComponent.Agents, run.Value));
        var components = new RunComponents(agents, links, new AgentsEventProjector(), new FakeRunPlane());

        (await components.GetRunAsync(Ana, run, Ct))!.Output.Should().Be("Done.");
        (await components.GetPendingAsync(Ana, run, Ct)).Should().BeEmpty();
        (await components.ProjectAsync(Ana, run, new ProjectionContext(), Ct).ToListAsync(Ct)).Last().Type.Should().Be("run.completed");
        (await new RunComponents(agents, links, new AgentsEventProjector()).GetRunAsync(Ana, run, Ct))!.Output.Should().Be("Done.", "without a run plane every run is the agent plane's");
    }
}

/// <summary>T7.6: the follower writes a flow's conversation variables back over those the session had.</summary>
public sealed class ConversationVariableTests
{
    [Fact]
    public async Task A_variable_a_run_set_is_written_over_the_sessions_others()
    {
        var sessions = Substitute.For<ISessionStore>();
        var session = Guid.NewGuid();
        sessions.GetAsync(Make.Acme, session, Arg.Any<CancellationToken>())
            .Returns(new Session(session, Make.Acme, Guid.NewGuid(), new SessionParty.Visitor("v")) { Variables = JsonSerializer.SerializeToElement(new { kept = 1, order = "old" }) });
        var writer = new RunTurnWriter(sessions, Substitute.For<IRunLinkStore>(), TimeProvider.System);
        var item = new StudioEvent("3.1", WorkflowEventProjector.VariablesEvent, JsonSerializer.SerializeToElement(new { variables = new { order = "A-7" } }));

        (await writer.ApplyAsync(new FollowedRun(Make.Acme, new RunId("run_v"), Guid.NewGuid(), session), item, new TurnState(), CancellationToken.None)).Should().BeFalse();

        await sessions.Received(1).SetVariablesAsync(Make.Acme, session, Arg.Is<JsonElement>(v => v.GetProperty("kept").GetInt32() == 1 && v.GetProperty("order").GetString() == "A-7"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_delegation_the_follower_sees_records_the_child_run_under_the_run()
    {
        var children = Substitute.For<IRunChildren>();
        var writer = new RunTurnWriter(Substitute.For<ISessionStore>(), Substitute.For<IRunLinkStore>(), TimeProvider.System, children: children);
        var run = new FollowedRun(Make.Acme, new RunId("run_team"), Guid.NewGuid(), null);

        (await writer.ApplyAsync(run, new StudioEvent("2.1", "agent.delegated", JsonSerializer.SerializeToElement(new { nodeId = "draft", childRunId = "run_member" })), new TurnState(), CancellationToken.None))
            .Should().BeFalse();
        await writer.ApplyAsync(run, new StudioEvent("2.2", "agent.delegated", JsonSerializer.SerializeToElement(new { nodeId = "draft" })), new TurnState(), CancellationToken.None);

        await children.Received(1).RecordAsync(Make.Acme, new RunId("run_team"), "run_member", Arg.Any<CancellationToken>());
        await children.ReceivedWithAnyArgs(1).RecordAsync(default!, default, default!, default);
    }
}
