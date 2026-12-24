using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5, through the stages of WP-2.2: the verdicts written with a step's response (design 04, sections 5.3 and 5.6; design 08,
/// section 4.1): a call of a tool the agent does not have is denied, a call that a rule covers waits for the rule's approvers under a stable
/// request id, and the others run, each in the order of the response.</summary>
[Trait("Category", "Component")]
public sealed class StepCallScreenerTests
{
    private static readonly RunId Run = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e");

    [Fact]
    public async Task Each_call_of_a_response_gets_its_verdict_in_order()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.RequireApproval(r => r.ForRisk(ToolRisk.Destructive).AssignTo("group:support-leads", "user:ana")));
        var cursor = await rig.StartAsync();
        var run = await rig.RecordAsync(cursor);
        var agent = rig.Host.Services.GetRequiredService<IAgentCatalog>().Registered.Single(a => a.Definition.Name == "support").Definition;
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [
            new TextContent("Let me look."),
            new FunctionCallContent("c1", "find_order", new Dictionary<string, object?> { ["number"] = "42" }),
            new FunctionCallContent("c2", "close_account", new Dictionary<string, object?> { ["id"] = "7", ["reason"] = 10 }),
            new FunctionCallContent("c3", "wipe_disk"),
        ]));

        var calls = await StepCallScreener.ScreenAsync(rig.Host.Services, run, agent, 4, response, null, rig.Host.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Ct);

        calls.Select(c => (c.CallId, c.Ordinal, c.Tool, c.Verdict, c.Risk)).Should().Equal(
            ("c1", 0, "find_order", ToolVerdict.Allow, ToolRisk.ReadOnly),
            ("c2", 1, "close_account", ToolVerdict.Approval, ToolRisk.Destructive),
            ("c3", 2, "wipe_disk", ToolVerdict.Deny, ToolRisk.Destructive));
        (calls[0].VerdictReason, calls[0].ApprovalRef).Should().Be(((string?)null, (string?)null));
        calls[1].VerdictReason.Should().Be("A call of 'close_account' needs the approval of group:support-leads, user:ana.");
        calls[1].ApprovalRef.Should().Be($"{run.Id}/4/c2");
        calls[2].VerdictReason.Should().Be("tool.not_available: The tool 'wipe_disk' does not exist.");
        calls.Should().OnlyContain(c => c.Origin == ToolCallOrigin.Model);
        calls[1].Arguments.GetProperty("reason").GetInt32().Should().Be(10);
        calls[2].Arguments.GetRawText().Should().Be("{}", "a call without arguments is recorded with an empty object");
    }

    [Fact]
    public void A_response_with_no_call_has_nothing_to_screen()
    {
        StepCallScreener.Calls(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Done."))).Should().BeEmpty();
        StepCallScreener.RequestId(Run, 3, "c9").Should().Be($"{Run}/3/c9");
        StepCallScreener.Arguments(new FunctionCallContent("c1", "x")).GetRawText().Should().Be("{}");
    }
}
