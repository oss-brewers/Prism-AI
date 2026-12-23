using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: the verdicts written with a step's response (design 04, sections 5.3 and 5.6; design 08, section 4.1): a call of a tool
/// the agent does not have is denied, a call that a rule covers waits for the rule's approvers under a stable request id, and the others run.</summary>
[Trait("Category", "Unit")]
public sealed class StepCallScreenerTests
{
    private static readonly RunId Run = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e");

    [Fact]
    public void Each_call_of_a_response_gets_its_verdict_in_order()
    {
        var agent = new AgentBuilder("support").WithInstructions("You resolve order problems.").UseModel("scripted/helper")
            .AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).AddTool(Definition.Agents.Refund, ToolRisk.Destructive)
            .RequireApproval(r => r.ForRisk(ToolRisk.StateChanging).AssignTo("group:support-leads", "user:ana"))
            .Build();
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [
            new TextContent("Let me look."),
            new FunctionCallContent("c1", "find_order", new Dictionary<string, object?> { ["number"] = "42" }),
            new FunctionCallContent("c2", "refund_order", new Dictionary<string, object?> { ["number"] = "42", ["amount"] = 10 }),
            new FunctionCallContent("c3", "wipe_disk"),
        ]));

        var calls = StepCallScreener.Screen(agent, Run, 4, response);

        calls.Select(c => (c.CallId, c.Ordinal, c.Tool, c.Verdict, c.Risk)).Should().Equal(
            ("c1", 0, "find_order", ToolVerdict.Allow, ToolRisk.ReadOnly),
            ("c2", 1, "refund_order", ToolVerdict.Approval, ToolRisk.Destructive),
            ("c3", 2, "wipe_disk", ToolVerdict.Deny, ToolRisk.Destructive));
        (calls[0].VerdictReason, calls[0].ApprovalRef).Should().Be(((string?)null, (string?)null));
        calls[1].VerdictReason.Should().Be("A call of 'refund_order' needs the approval of group:support-leads, user:ana.");
        calls[1].ApprovalRef.Should().Be($"{Run}/4/c2");
        calls[2].VerdictReason.Should().Be("The agent 'support' has no tool 'wipe_disk'.");
        calls.Should().OnlyContain(c => c.Origin == ToolCallOrigin.Model);
        calls[1].Arguments.GetProperty("amount").GetInt32().Should().Be(10);
        calls[2].Arguments.GetRawText().Should().Be("{}", "a call without arguments is recorded with an empty object");
    }

    [Fact]
    public void A_response_with_no_call_has_nothing_to_screen()
    {
        var agent = new AgentBuilder("support").WithInstructions("x").UseModel("scripted/helper").Build();

        StepCallScreener.Screen(agent, Run, 0, new ChatResponse(new ChatMessage(ChatRole.Assistant, "Done."))).Should().BeEmpty();
    }
}
