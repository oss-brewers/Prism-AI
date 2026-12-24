using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Orchestration;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Defs = Prism.Agents.Tests.Definition.Agents;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>WP-7.2 and WP-7.3: what a definition says of its delegates and handoffs, and the pieces that read it without a run: the checks made
/// when the agent is built (design 04, section 2.4), the configuration hash (section 2.1), the risk class the catalogue derives, the handoff
/// filter, the loop of handoffs, and the handoff a step's journal holds.</summary>
[Trait("Category", "Unit")]
public sealed class OrchestrationDefinitionTests
{
    [Fact]
    public void Delegates_and_handoffs_become_tools_of_the_agent()
    {
        var definition = Defs.Support().DelegateTo("researcher", "Finds sources.").HandOffTo("billing").WithHandoffHistory(HandoffHistory.KeepAll).Build();

        definition.Tools.Select(t => t.Name).Should().Equal("delegate_to_researcher", "handoff_to_billing");
        var delegation = definition.Tools[0].Descriptor;
        (delegation.Risk, delegation.Timeout, delegation.Description).Should().Be((ToolRisk.Destructive, OrchestrationTools.DelegationTimeout, "Finds sources."),
            "a class not set is destructive until the catalogue derives it");
        delegation.ParameterSchema.GetProperty("required")[0].GetString().Should().Be("task");
        definition.Tools[1].Descriptor.Risk.Should().Be(ToolRisk.ReadOnly);
        definition.Handoffs.Should().Equal("billing");
        (definition.HandoffHistory, definition.Delegates.Single().ToolName).Should().Be((HandoffHistory.KeepAll, "delegate_to_researcher"));
    }

    [Fact]
    public void A_delegates_settings_reach_its_tool()
    {
        var definition = Defs.Support().DelegateTo(new DelegateBinding { Agent = "researcher", Description = "Finds.", Risk = ToolRisk.ReadOnly, FailureEndsRun = true, MaxResultBytes = 1_024 }).Build();

        var descriptor = definition.Tools.Single().Descriptor;
        (descriptor.Risk, descriptor.ErrorsEndRun, descriptor.MaxResultBytes, descriptor.IsParallelSafe).Should().Be((ToolRisk.ReadOnly, true, 1_024, true));
    }

    [Fact]
    public void Every_mistake_of_delegates_and_handoffs_is_reported_when_the_agent_is_built()
    {
        var build = () => Defs.Support()
            .HandOffTo("support", "Not A Name", "billing", "billing")
            .DelegateTo(new DelegateBinding { Agent = "researcher", Description = " ", MaxResultBytes = 0 })
            .DelegateTo("researcher", "Again.")
            .DelegateTo("Bad Name", "Bad.")
            .Build();

        var errors = build.Should().Throw<AgentConfigurationException>().Which.Errors;
        errors.Should().Contain(e => e.Setting == "Handoffs[0]" && e.Message.Contains("hands off to itself"));
        errors.Should().Contain(e => e.Setting == "Handoffs[1]" && e.Message.Contains("not a valid agent name"));
        errors.Should().Contain(e => e.Setting == "Handoffs[3]" && e.Message.Contains("named twice"));
        errors.Should().Contain(e => e.Setting == "Delegates[0].Description");
        errors.Should().Contain(e => e.Setting == "Delegates[0].MaxResultBytes");
        errors.Should().Contain(e => e.Setting == "Delegates[1]" && e.Message.Contains("named twice"));
        errors.Should().Contain(e => e.Setting == "Delegates[2]" && e.Message.Contains("not a valid agent name"));
    }

    [Fact]
    public void A_definition_written_without_the_builder_must_carry_the_tools_of_its_delegates_and_handoffs()
    {
        var bare = Defs.Support().Build() with { Handoffs = ["billing"], Delegates = [new DelegateBinding { Agent = "researcher", Description = "Finds." }] };

        var errors = AgentDefinitionValidator.Check(bare, null);

        errors.Should().Contain(e => e.Setting == "Handoffs[0]" && e.Message.Contains("has no tool"));
        errors.Should().Contain(e => e.Setting == "Delegates[0]" && e.Message.Contains("has no tool"));
    }

    [Fact]
    public void Delegates_and_handoffs_are_in_the_hash_and_an_agent_without_them_keeps_its_hash()
    {
        var plain = AgentConfigurationHasher.ComputeHash(Defs.Support().Build());

        AgentConfigurationHasher.ComputeHash(Defs.Support().Build() with { Handoffs = [], Delegates = [] }).Should().Be(plain);
        var hashes = new[]
        {
            Defs.Support().HandOffTo("billing").Build(),
            Defs.Support().HandOffTo("billing").WithHandoffHistory(HandoffHistory.DropOtherAgentsToolCalls).Build(),
            Defs.Support().DelegateTo("researcher", "Finds.").Build(),
            Defs.Support().DelegateTo(new DelegateBinding { Agent = "researcher", Description = "Finds.", PassConversation = true }).Build(),
        }.Select(AgentConfigurationHasher.ComputeHash).ToList();
        hashes.Should().OnlyHaveUniqueItems().And.NotContain(plain);
        AgentConfigurationHasher.CanonicalForm(Defs.Support().DelegateTo("researcher", "Finds.").Build()).GetProperty("delegates")[0].GetProperty("agent").GetString()
            .Should().Be("researcher");
    }

    [Fact]
    public void The_catalogue_derives_a_delegates_risk_from_the_tools_its_agent_reaches()
    {
        var reader = Defs.Support("reader").AddTool(Defs.FindOrder, ToolRisk.ReadOnly).Build();
        var refunder = Defs.Support("refunder").AddTool(Defs.Refund, ToolRisk.StateChanging).DelegateTo("caller", "Calls back.").Build();
        var caller = Defs.Support("caller").DelegateTo("reader", "Reads.").DelegateTo("refunder", "Refunds.").DelegateTo("stranger", "Unknown.").HandOffTo("reader").Build();
        var agents = new[] { reader, refunder, caller }.ToDictionary(d => d.Name, StringComparer.Ordinal);

        var resolved = OrchestrationCatalog.Resolve(caller, agents);

        resolved.Tools.Single(t => t.Name == "delegate_to_reader").Descriptor.Risk.Should().Be(ToolRisk.ReadOnly);
        resolved.Tools.Single(t => t.Name == "delegate_to_refunder").Descriptor.Risk.Should().Be(ToolRisk.StateChanging, "a cycle back to the caller counts for nothing more");
        resolved.Tools.Single(t => t.Name == "delegate_to_stranger").Descriptor.Risk.Should().Be(ToolRisk.Destructive, "an agent the catalogue does not hold is destructive");
        resolved.Tools.Single(t => t.Name == "handoff_to_reader").Descriptor.Description.Should().NotContain("You resolve", "a target without a description adds nothing");
        OrchestrationCatalog.Resolve(reader, agents).Should().BeSameAs(reader, "an agent without delegates or handoffs is unchanged");
    }

    [Fact]
    public void The_handoff_of_a_step_is_read_from_its_journal()
    {
        var agent = Defs.Support().HandOffTo("billing", "returns").Build();
        StepRecord Step(params ToolCallView[] calls) => new()
        {
            Tenant = TenantId.Default,
            Run = new RunId("r"),
            Index = 0,
            State = StepState.Responded,
            Response = new ModelResponseRecord { AgentName = "support", Response = JsonElement.Parse("{}"), StartedAt = DateTimeOffset.UnixEpoch, RespondedAt = DateTimeOffset.UnixEpoch },
            ResponseSha256 = "x",
            Calls = calls,
        };
        ToolCallView Call(string id, string tool, ToolCallState state, int ordinal, string? error = null) => new()
        {
            Tenant = TenantId.Default,
            Run = new RunId("r"),
            Step = 0,
            CallId = id,
            Ordinal = ordinal,
            Tool = tool,
            Arguments = JsonElement.Parse("""{"reason":"refund"}"""),
            ArgumentsSha256 = "x",
            State = state,
            ErrorCode = error,
        };

        OrchestrationTools.HandoffOf(Step(Call("a", "handoff_to_billing", ToolCallState.Completed, 0), Call("b", "handoff_to_returns", ToolCallState.Completed, 1)), agent)
            .Should().Be(("returns", "b", "refund"), "the last handoff that completed holds");
        OrchestrationTools.HandoffOf(Step(Call("a", "handoff_to_billing", ToolCallState.Failed, 0, AgentErrorCodes.RunAgentLimit)), agent).Should().BeNull();
        OrchestrationTools.HandoffOf(Step(Call("a", "handoff_to_elsewhere", ToolCallState.Completed, 0)), agent).Should().BeNull("only the agent's own targets");
        OrchestrationTools.HandoffOf(Step(Call("a", "handoff_to_billing", ToolCallState.Completed, 0)), Defs.Support().Build()).Should().BeNull();
    }

    [Fact]
    public void An_argument_is_read_as_text_whatever_form_it_comes_in()
    {
        var arguments = new AIFunctionArguments(new Dictionary<string, object?>
        {
            ["text"] = "plain",
            ["element"] = JsonElement.Parse("\"quoted\""),
            ["number"] = JsonElement.Parse("42"),
            ["null"] = JsonElement.Parse("null"),
            ["boxed"] = 7,
            ["none"] = null,
        });

        new[] { "text", "element", "number", "null", "boxed", "none", "absent" }.Select(n => OrchestrationTools.Text(arguments, n))
            .Should().Equal("plain", "quoted", "42", null, "7", null, null);
        var outside = () => OrchestrationTools.ContextOf(arguments, "delegate_to_researcher");
        outside.Should().Throw<InvalidOperationException>("a call made outside the pipeline has no context");
    }

    [Fact]
    public void The_handoff_filter_leaves_a_session_without_a_handoff_as_it_is()
    {
        var agent = Defs.Support().Build();
        List<ChatMessage> messages = [new(ChatRole.User, "Hi"), new(ChatRole.Assistant, [new FunctionCallContent("c1", "find_order")]), new(ChatRole.Tool, [new FunctionResultContent("c1", "found")])];

        HandoffHistoryFilter.Apply(agent, [], messages).Should().BeSameAs(messages);
        HandoffHistoryFilter.For(agent with { HandoffHistory = HandoffHistory.KeepAll }).Should().BeNull();
    }

    [Fact]
    public void A_loop_of_handoffs_is_two_agents_and_nothing_else_for_the_limit()
    {
        var run = new RunId("r");
        StoredMessage Calls(long seq, params string[] tools) => new()
        {
            Tenant = TenantId.Default,
            Session = new SessionId("s"),
            Seq = seq,
            Run = run,
            Step = (int)seq,
            Role = ChatRole.Assistant.Value,
            Content = SessionMessageCodec.Encode(new ChatMessage(ChatRole.Assistant, [.. tools.Select((t, i) => (AIContent)new FunctionCallContent($"c{seq}{i}", t))])),
            ContentSha256 = "x",
            CreatedAt = DateTimeOffset.UnixEpoch,
        };

        HandoffLoop.Check([Calls(0, "handoff_to_b"), Calls(1, "handoff_to_a"), Calls(2, "handoff_to_b")], run, 3)!.Reason.Should().Be(RunEndReason.LoopDetected);
        HandoffLoop.Check([Calls(0, "handoff_to_a"), Calls(1, "handoff_to_b")], run, 3).Should().BeNull("two handoffs are not a loop at a limit of three");
        HandoffLoop.Check([Calls(0, "handoff_to_b"), Calls(1, "handoff_to_c"), Calls(2, "handoff_to_d")], run, 3).Should().BeNull("three agents");
        HandoffLoop.Check([Calls(0, "handoff_to_b"), Calls(1, "find_order"), Calls(2, "handoff_to_b")], run, 2).Should().BeNull("another call between");
        HandoffLoop.Check([Calls(0, "handoff_to_b"), Calls(1, "handoff_to_b"), Calls(2, "handoff_to_b")], run, 3).Should().BeNull("the same target is the repeated-call check's");
        HandoffLoop.Check([Calls(0, "handoff_to_b"), Calls(1, "handoff_to_a"), Calls(2, "handoff_to_b")], new RunId("other"), 3).Should().BeNull("another run's calls");
    }
}
