using System.Text.Json;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Tests;

/// <summary>T11.5: a case of an evaluation set is a test run through the app runner, with the mode and the trigger <c>evaluation</c>, followed to its
/// end; what it did is read from the component; a case started again with its key follows the run it started; a run that waits for a person is
/// cancelled and seen waiting.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class EvaluationCaseRunnerTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Principal Builder() =>
        new Principal(Make.Acme, "user:" + RunnerRig.Ana, PrincipalKind.User).WithPermissions(PermissionMap.Components.SelectMany(c => PermissionMap.ForSystem("evaluation", c)));

    [Fact]
    public async Task A_case_runs_as_an_evaluation_and_a_second_start_with_its_key_follows_the_same_run()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        rig.Agents.AddAgent(new FakeAgent("support--helper", "v3") { Output = "Order 7 has shipped." });
        var runner = new EvaluationCaseRunner(rig.Runner, rig.Agents, rig.Links, TimeProvider.System) { PollInterval = TimeSpan.FromMilliseconds(10) };
        var design = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var request = new EvaluationCaseRun(Builder(), design, new ArtefactRef(ArtefactKind.Agent, "support--helper", "v3"), "Where is order 7?")
        {
            History = [new EvaluationTurn("user", "Hello."), new EvaluationTurn("assistant", "Hello!")],
            DesignVersion = version,
            Version = 3,
            IdempotencyKey = "evaluation:run-1:case-1",
        };

        var observed = (await runner.RunAsync(request, Ct)).Value!;

        (observed.Status, observed.EndReason, observed.Output).Should().Be(("Completed", "Completed", "Order 7 has shipped."));
        observed.Steps.Should().Be(1);
        var link = (await rig.Links.GetAsync(Make.Acme, observed.Run!.Value, Ct))!;
        (link.Mode, link.Trigger, link.Version, link.DesignVersion, link.App, link.Session).Should().Be((RunMode.Evaluation, RunTrigger.Evaluation, 3, version, null, null));
        link.FinalStatus.Should().Be("Completed");
        var start = rig.Agents.StartOf(Make.Acme, observed.Run.Value)!;
        start.Metadata["prism.studio.mode"].Should().Be("evaluation");
        start.Metadata["prism.studio.version"].Should().Be("3");
        start.Input.Select(m => m.Text).Should().Equal("Hello.", "Hello!", "Where is order 7?");
        start.User.Should().Be("user:" + RunnerRig.Ana);

        var again = (await runner.RunAsync(request, Ct)).Value!;
        again.Run.Should().Be(observed.Run, "a case taken up again follows the run it started");
    }

    [Fact]
    public async Task A_run_that_waits_for_a_person_is_cancelled_and_seen_waiting()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        var runner = new EvaluationCaseRunner(rig.Runner, rig.Agents, rig.Links, TimeProvider.System) { PollInterval = TimeSpan.FromMilliseconds(10) };

        var observed = (await runner.RunAsync(new EvaluationCaseRun(Builder(), Guid.CreateVersion7(), new ArtefactRef(ArtefactKind.Agent, "support--triage", "v1"), "Refund it."), Ct)).Value!;

        observed.Status.Should().Be("WaitingForInput");
        observed.EndReason.Should().BeNull();
        (await rig.Agents.GetRunAsync(Builder(), observed.Run!.Value, Ct))!.Status.Should().Be("Cancelled", "an evaluation leaves nothing waiting in the inbox");
    }

    [Fact]
    public async Task What_the_run_did_is_read_from_the_component()
    {
        await using var rig = await RunnerRig.CreateAsync(postgres);
        rig.Agents.AddAgent(new FakeAgent("support--tools", "v1") { Output = "Refunded [1]." });
        var agents = Substitute.For<IAgentPlane>();
        async ValueTask<AgentRunStarted> StartAndRecordAsync(Principal by, AgentRunStart start)
        {
            var started = await rig.Agents.StartRunAsync(by, start, Ct);
            rig.Agents.Recorded(Make.Acme, new AgentRunRecord(start.Run, "support--tools", "Completed")
            {
                AgentVersion = "v1",
                ToolCalls = [new AgentToolCallRecord(0, "c1", "find_order") { Result = JsonElement.Parse("\"Order 42\"") }, new AgentToolCallRecord(1, "c2", "refund_order")],
                Sources = [new AgentSourceRecord(1, "doc-1") { DocumentName = "Refund policy" }],
                InputTokens = 900,
                OutputTokens = 100,
                Cost = 0.004m,
                Currency = "USD",
            }, [
                new ComponentEvent(1, "step.started", DateTimeOffset.UtcNow, JsonElement.Parse("""{"step": 0}""")),
                new ComponentEvent(2, "step.started", DateTimeOffset.UtcNow, JsonElement.Parse("""{"step": 1}""")),
                new ComponentEvent(3, "citations", DateTimeOffset.UtcNow, JsonElement.Parse("""{"citations": [{"start": 0, "end": 8, "sources": [1, 4]}]}""")),
            ]);
            return started;
        }

        agents.StartRunAsync(Arg.Any<Principal>(), Arg.Any<AgentRunStart>(), Arg.Any<CancellationToken>()).Returns(call => StartAndRecordAsync(call.Arg<Principal>(), call.Arg<AgentRunStart>()));
        agents.GetRunAsync(Arg.Any<Principal>(), Arg.Any<RunId>(), Arg.Any<CancellationToken>()).Returns(call => rig.Agents.GetRunAsync(call.Arg<Principal>(), call.Arg<RunId>(), Ct));
        agents.GetRunRecordAsync(Arg.Any<Principal>(), Arg.Any<RunId>(), Arg.Any<CancellationToken>()).Returns(call => rig.Agents.GetRunRecordAsync(call.Arg<Principal>(), call.Arg<RunId>(), Ct));
        agents.ReadEventsAsync(Arg.Any<Principal>(), Arg.Any<RunId>(), Arg.Any<long>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call => rig.Agents.ReadEventsAsync(call.Arg<Principal>(), call.Arg<RunId>(), 0, false, false, Ct));
        var runner = new AppRunner(rig.Apps, rig.Sessions, rig.Links, new PostgreSqlRunIdempotency(rig.Source, TimeProvider.System), new PostgreSqlWorkspaceStates(rig.Source),
            agents, TimeProvider.System);
        var cases = new EvaluationCaseRunner(runner, agents, rig.Links, TimeProvider.System) { PollInterval = TimeSpan.FromMilliseconds(10) };

        var observed = (await cases.RunAsync(new EvaluationCaseRun(Builder(), Guid.CreateVersion7(), new ArtefactRef(ArtefactKind.Agent, "support--tools", "v1"), "Refund order 42."), Ct)).Value!;

        observed.ToolsCalled.Should().Equal("find_order", "refund_order");
        observed.ToolResults.Should().Equal("Order 42");
        observed.Sources.Should().ContainSingle().Which.Identifiers.Should().Equal("doc-1", "Refund policy");
        observed.Cited.Should().Equal(1, 4);
        (observed.Steps, observed.Tokens, observed.Cost, observed.Currency).Should().Be((2, 1000L, 0.004m, "USD"));
    }

    [Fact]
    public void A_runs_end_is_named_as_the_component_names_it()
    {
        EvaluationCaseRunner.EndReasonOf("Failed", "run.step_limit").Should().Be("StepLimit");
        EvaluationCaseRunner.EndReasonOf("Failed", "model.unavailable").Should().Be("ModelFailed");
        EvaluationCaseRunner.EndReasonOf("Failed", "host.lost").Should().Be("HostFailed");
        EvaluationCaseRunner.EndReasonOf("Failed", "something.else").Should().BeNull();
        EvaluationCaseRunner.EndReasonOf("Completed", null).Should().Be("Completed");
        EvaluationCaseRunner.EndReasonOf("WaitingForApproval", null).Should().BeNull();
        EvaluationCaseRunner.Cited(JsonElement.Parse("""{"citations": [{"sources": [2, "x", 3]}, {"end": 4}]}""")).Should().Equal(2, 3);
    }
}
