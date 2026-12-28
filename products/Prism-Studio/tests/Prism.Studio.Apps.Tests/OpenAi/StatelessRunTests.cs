using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Artefacts;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Apps.Tests.OpenAi;

/// <summary>T9.5, component: a run with no session (L07, section 9): the input's history is the conversation, of a flow as of an agent; no session
/// is stored and no transcript written; its follower ends the run all the same.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class StatelessRunTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_flow_run_with_no_session_has_the_inputs_history_and_leaves_no_session()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var app = Make.App(slug: "flow", design: DesignKind.Flow);
        app.SetAccess(AppAccess.Members, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Workflow, "support--flow", "1.0.0"), DateTimeOffset.UtcNow);
        await rig.Apps.AddAsync(app, Ct);

        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Where is it?")
        {
            History = [new AppTurn("user", "Order A-7"), new AppTurn("assistant", "Noted.")],
        })
        { Stateless = true }, Ct)).Value!;

        started.Session.Should().BeNull();
        var link = (await rig.Links.GetAsync(Make.Acme, started.Run, Ct))!;
        link.Session.Should().BeNull();
        var context = (await rig.Runs.ReadEventsAsync(RunnerRig.Member().Principal, link.ComponentRef, 0, false, Ct).ToListAsync(Ct))
            .First(e => e.Type == "workflow.started").Payload.GetProperty("context");
        context.GetProperty("history").EnumerateArray().Select(t => (t.GetProperty("role").GetString(), t.GetProperty("content").GetString()))
            .Should().Equal(("user", "Order A-7"), ("assistant", "Noted."));
        context.GetProperty("session").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        var components = new RunComponents(rig.Agents, rig.Links, new AgentsEventProjector(), rig.Runs);
        var follower = new RunFollower(rig.Apps, components, new RunTurnWriter(rig.Sessions, rig.Links, TimeProvider.System));
        (await follower.FollowAsync(new FollowedRun(Make.Acme, started.Run, app.Id, null), Ct)).Should().Be(FollowOutcome.Ended);
        (await rig.Links.GetAsync(Make.Acme, started.Run, Ct))!.FinalStatus.Should().Be("completed");
    }

    [Fact]
    public async Task An_agent_run_with_no_session_gets_the_history_before_the_message()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        rig.Agents.AddAgent(new FakeAgent("support--plain", "v1") { Output = "It shipped." });
        var app = Make.App(slug: "plain");
        app.SetAccess(AppAccess.Members, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--plain", "v1"), DateTimeOffset.UtcNow);
        await rig.Apps.AddAsync(app, Ct);

        var started = (await rig.Runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), RunnerRig.Member(), new AppInput("Where is it?")
        {
            History = [new AppTurn("user", "Order A-7"), new AppTurn("assistant", "Noted.")],
        })
        { Stateless = true }, Ct)).Value!;

        started.Session.Should().BeNull();
        rig.Agents.StartOf(Make.Acme, started.Run)!.Input.Select(m => (m.Role.Value, m.Text))
            .Should().Equal(("user", "Order A-7"), ("assistant", "Noted."), ("user", "Where is it?"));
        (await rig.Links.GetAsync(Make.Acme, started.Run, Ct))!.Session.Should().BeNull();
    }
}
