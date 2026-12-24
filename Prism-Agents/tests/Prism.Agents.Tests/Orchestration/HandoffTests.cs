using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Orchestration.Delegations;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>WP-7.3: handoff (design 04, section 10.3; ORC-1; ADR-015). A handoff is a call of the tool <c>handoff_to_&lt;agent&gt;</c>, through
/// the tool pipeline; the step's commit makes the target the agent of the run and of the session, and the next step runs under the target's
/// definition. A later run of the session starts with the agent that holds it; a target that is not listed is denied; the target's handoff
/// filter shapes what it sees of earlier calls; a ping-pong ends with <c>LoopDetected</c>; a handoff counts against <c>MaxAgents</c>; events
/// name the agent before and after.</summary>
[Trait("Category", "Component")]
public sealed class HandoffTests
{
    [Fact]
    public async Task After_a_handoff_the_next_step_uses_the_new_agents_instructions_model_and_tools()
    {
        await using var rig = await TeamAsync([Handoff("h1")], a => a.HandOffTo("billing"), billingScript: [ScriptedSteps.Answer("I refunded it.")]);
        var cursor = await rig.Rig.StartAsync();

        Completion((await rig.Rig.RunAsync(cursor)).Last()).Output.Should().Be("I refunded it.");

        rig.Rig.Model.Requests.Should().ContainSingle("support answered one step");
        var billing = rig.Rig.Host.Model("billing").Requests.Should().ContainSingle().Subject;
        billing.Options!.Instructions.Should().Contain("You handle billing.").And.NotContain("You resolve order problems.");
        billing.Options.Tools!.Select(t => t.Name).Should().Equal("open_invoice");
        billing.Messages.Should().Contain(m => m.Role == ChatRole.User && m.Text == "Where is my order 42?", "the target continues the conversation");
        var run = await rig.Rig.RecordAsync(cursor);
        (run.AgentName, run.ActiveAgent, run.StepCount).Should().Be(("support", "billing", 2), "the same run, under the new agent");
        (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single().Should().Match<ToolCallView>(c => c.Tool == "handoff_to_billing" && c.State == ToolCallState.Completed);
        (await rig.Rig.ResultTextAsync(cursor, "h1")).Should().Contain("handed over to the agent 'billing'");
    }

    [Fact]
    public async Task The_sessions_active_agent_persists_to_the_next_run()
    {
        await using var rig = await TeamAsync([Handoff("h1"), ScriptedSteps.Answer("Researcher here.")], a => a.HandOffTo("billing"),
            billingScript: [ScriptedSteps.Answer("I refunded it."), ScriptedSteps.Answer("Invoice 7 is paid.")]);
        var first = await rig.Rig.StartAsync();
        await rig.Rig.RunAsync(first);
        var session = (await rig.Rig.RecordAsync(first)).Session;
        (await rig.Rig.Host.Services.GetRequiredService<ISessionStore>().GetAsync(first.Tenant, session, Ct))!.ActiveAgent.Should().Be("billing");

        var second = await StartAsync(rig, "support", session, "And invoice 7?");
        Completion((await rig.Rig.RunAsync(second)).Last()).Output.Should().Be("Invoice 7 is paid.");
        (await rig.Rig.RecordAsync(second)).AgentName.Should().Be("billing", "a request that names the agent the session began with goes to the agent that holds it");

        var third = await StartAsync(rig, "researcher", session, "Who are you?");
        Completion((await rig.Rig.RunAsync(third)).Last()).Output.Should().Be("Researcher here.");
        (await rig.Rig.Host.Services.GetRequiredService<ISessionStore>().GetAsync(first.Tenant, session, Ct))!.ActiveAgent.Should().Be("researcher",
            "a request that names another agent starts that agent, and the session follows it");
    }

    [Fact]
    public async Task A_handoff_to_an_agent_that_is_not_listed_is_denied()
    {
        await using var rig = await TeamAsync([Handoff("h1"), ScriptedSteps.Answer("I will handle it.")], billingScript: []);
        var cursor = await rig.Rig.StartAsync();

        Completion((await rig.Rig.RunAsync(cursor)).Last()).Output.Should().Be("I will handle it.");

        (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single().Verdict.Should().Be(ToolVerdict.Deny);
        (await rig.Rig.RecordAsync(cursor)).ActiveAgent.Should().Be("support");
        rig.Rig.Host.Model("billing").Requests.Should().BeEmpty();
    }

    public static TheoryData<HandoffHistory> Filters => [HandoffHistory.DropHandoffCalls, HandoffHistory.KeepAll, HandoffHistory.DropOtherAgentsToolCalls];

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task The_handoff_filter_shapes_the_history(HandoffHistory filter)
    {
        await using var rig = await TeamAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "f1"), Handoff("h1")], a => a.HandOffTo("billing"),
            billing: b => b.WithHandoffHistory(filter), billingScript: [ScriptedSteps.Answer("Billing here.")]);
        var cursor = await rig.Rig.StartAsync();

        await rig.Rig.RunAsync(cursor);

        var seen = rig.Rig.Host.Model("billing").Requests.Single().Messages.SelectMany(m => m.Contents).ToList();
        var calls = seen.OfType<FunctionCallContent>().Select(c => c.CallId).ToList();
        var results = seen.OfType<FunctionResultContent>().Select(r => r.CallId).ToList();
        switch (filter)
        {
            case HandoffHistory.DropHandoffCalls:
                (calls, results).Should().BeEquivalentTo((new[] { "f1" }, new[] { "f1" }), "the handoff and its result are left out, every other call is seen");
                break;
            case HandoffHistory.KeepAll:
                (calls, results).Should().BeEquivalentTo((new[] { "f1", "h1" }, new[] { "f1", "h1" }));
                break;
            default:
                (calls, results).Should().BeEquivalentTo((Array.Empty<string>(), Array.Empty<string>()), "the other agent's calls are left out");
                break;
        }

        seen.OfType<TextContent>().Should().Contain(t => t.Text == "Where is my order 42?", "the messages are always seen");
        (await rig.Rig.HistoryAsync(cursor)).SelectMany(m => m.Contents).OfType<FunctionCallContent>().Should().HaveCount(2, "nothing stored changes");
    }

    [Fact]
    public async Task A_ping_pong_ends_with_LoopDetected()
    {
        await using var rig = await TeamAsync([Handoff("h1"), Handoff("h3"), Handoff("h5")], a => a.HandOffTo("billing"), billing: b => b.HandOffTo("support"),
            billingScript: [Handoff("h2", "support"), Handoff("h4", "support")]);
        var cursor = await rig.Rig.StartAsync();

        var completion = Completion((await rig.Rig.RunAsync(cursor)).Last());

        (completion.Reason, completion.Error!.Code).Should().Be((RunEndReason.LoopDetected, AgentErrorCodes.RunLoopDetected));
        completion.Error.Message.Should().Contain("handed the conversation to each other");
        (await rig.Rig.RecordAsync(cursor)).StepCount.Should().Be(3, "the run ends before it asks the model again");
    }

    [Fact]
    public async Task A_handoff_counts_against_MaxAgents()
    {
        await using var rig = await TeamAsync([Handoff("h1"), ScriptedSteps.Answer("I keep it.")], a => a.HandOffTo("billing").WithLimits(l => l with { MaxAgents = 1 }));
        var cursor = await rig.Rig.StartAsync();

        Completion((await rig.Rig.RunAsync(cursor)).Last()).Output.Should().Be("I keep it.");

        var call = (await rig.Rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.RunAgentLimit));
        (await rig.Rig.ResultTextAsync(cursor, "h1")).Should().Contain("MaxAgents");
        (await rig.Rig.RecordAsync(cursor)).ActiveAgent.Should().Be("support");
    }

    [Fact]
    public async Task Events_name_the_agent_before_and_after()
    {
        await using var rig = await TeamAsync([Handoff("h1")], a => a.HandOffTo("billing"), billingScript: [ScriptedSteps.Answer("I refunded it.")]);
        var cursor = await rig.Rig.StartAsync();
        var segment = new TestSegment();

        await rig.Rig.RunAsync(cursor, segment);

        var handoff = segment.Of<HandoffEvent>().Should().ContainSingle().Subject;
        (handoff.From, handoff.To, handoff.Agent, handoff.CallId, handoff.Reason, handoff.Step).Should().Be(("support", "billing", "support", "h1", "a refund", (int?)0));
        segment.Events.Where(e => e.Step == 0).Should().OnlyContain(e => e.Agent == "support");
        segment.Events.Where(e => e.Step == 1).Should().NotBeEmpty().And.OnlyContain(e => e.Agent == "billing");
        segment.Of<RunEndedEvent>().Single().Agent.Should().Be("billing");
        segment.Stored.Should().ContainInOrder("step.completed", "handoff", "step.started");
    }

    [Fact]
    public async Task A_handoff_target_must_be_registered_and_its_tool_tells_the_model_what_it_does()
    {
        await using var rig = await TeamAsync([], a => a.HandOffTo("billing"));
        var support = (await rig.Rig.Host.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, rig.Rig.Host.Tenant, Ct))!.Definition;

        var tool = support.Tools.Single(t => t.Name == "handoff_to_billing");
        (tool.Descriptor.Risk, tool.Descriptor.Description).Should().Be((Tools.ToolRisk.ReadOnly, tool.Function.Description));
        tool.Descriptor.Description.Should().Contain("handles invoices and refunds.");

        var unknown = async () => await Steppers.RigAsync([], a => a.HandOffTo("nobody"));
        (await unknown.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().Contain(e => e.Code == AgentErrorCodes.AgentTargetUnknown && e.Setting.EndsWith("Handoffs[0]", StringComparison.Ordinal));
        var self = () => new Prism.Agents.Definition.AgentBuilder("support").WithInstructions("x").UseModel("scripted/helper").HandOffTo("support").Build();
        self.Should().Throw<AgentConfigurationException>().Which.Errors.Should().Contain(e => e.Setting == "Handoffs[0]");
    }

    [Fact]
    public async Task The_frameworks_handoff_builder_accepts_governed_agents()
    {
        await using var rig = await TeamAsync([ScriptedSteps.Answer("Order 42 shipped on Monday.")], runHost: true);
        var support = rig.Rig.Host.Services.GetRequiredKeyedService<AIAgent>("support");
        var billing = rig.Rig.Host.Services.GetRequiredKeyedService<AIAgent>("billing");

        var workflow = AgentWorkflowBuilder.CreateHandoffBuilderWith(support).WithHandoffs(support, [billing]).Build();
        await using var run = await InProcessExecution.RunStreamingAsync(workflow, new List<ChatMessage> { new(ChatRole.User, "Where is order 42?") }, cancellationToken: Ct);
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var output = new List<ChatMessage>();
        await foreach (var e in run.WatchStreamAsync(timeout.Token))
        {
            if (e is WorkflowOutputEvent { Data: List<ChatMessage> messages })
            {
                output = messages;
            }
        }

        output.Should().Contain(m => m.Text == "Order 42 shipped on Monday.", "the governed turn answered");

        var runs = (await rig.Rig.Runs.ListAsync(rig.Rig.Host.Tenant, new RunQuery(), Ct)).Items;
        runs.Should().ContainSingle(r => r.AgentName == "support" && r.Status == RunStatus.Completed && r.Output == "Order 42 shipped on Monday.",
            "the turn was a governed run of the runner");
    }

    private static async Task<RunCursor> StartAsync(DelegationRig rig, string agent, SessionId session, string text)
    {
        var handle = await rig.Rig.Host.Runner.StartAsync(new RunRequest { Agent = agent, Session = session, Input = [Ask(text)] }, Ct);
        return RunCursor.Start(handle.Tenant, handle.Id);
    }
}
