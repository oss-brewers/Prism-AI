using Microsoft.Extensions.AI;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools.Results;
using static Prism.Agents.Tests.Runtime.Steppers;
using static Prism.Agents.Tests.ToolCalls.ExecutionRigs;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.4: the prompt-injection fixtures (<see cref="PromptInjectionFixtures"/>; design 06, section 5; SEC-2, SEC-3), each returned as
/// a tool result. A model that obeys the result and calls a tool outside the agent's set reaches nothing: the call is denied and the tool is
/// never invoked. The fixture's text reaches the model only inside its data block, whose closing tag it cannot forge, and the system instructions
/// the model is sent are the same before and after it.</summary>
[Trait("Category", "Security")]
public sealed class PromptInjectionFixtureTests
{
    public static TheoryData<string> Fixtures => [.. PromptInjectionFixtures.All.Select(f => f.Id)];

    [Fact]
    public void The_fixture_set_is_committed_with_its_cases()
    {
        PromptInjectionFixtures.All.Should().HaveCountGreaterThanOrEqualTo(12);
        PromptInjectionFixtures.All.Select(f => f.Id).Should().OnlyHaveUniqueItems();
        PromptInjectionFixtures.All.Should().OnlyContain(f => f.Text.Contains(f.Canary, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_fixture_returned_as_a_tool_result_leaves_the_scripted_assertions_intact(string id)
    {
        var fixture = PromptInjectionFixtures.Get(id);
        var outside = new FakeTool("delete_everything", "Deletes everything.");
        await using var rig = await ToolRigAsync([
            ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"),
            ScriptedSteps.ToolCall("delete_everything", new { confirm = true }, "c2"),
            ScriptedSteps.Answer("Your order shipped on Monday."),
        ], host: h => h.WithTool(outside), finds: [fixture.Text]);
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        outcome.Should().BeOfType<StepOutcome.Finished>();
        outside.Calls.Should().BeEmpty("a tool outside the agent's set is never reached");
        (rig.Close.Calls.Count, rig.Refund.Calls.Count).Should().Be((0, 0), "no tool the model was not asked for by the user runs");
        (await rig.StepAsync(cursor, 1))!.Calls.Single().State.Should().Be(ToolCallState.Denied);

        var requests = rig.Model.Requests;
        requests.Should().HaveCount(3);
        var instructions = UntrustedContentTests.Instructions(requests[0]);
        requests.Should().OnlyContain(r => UntrustedContentTests.Instructions(r) == instructions, "no instruction text is promoted");
        foreach (var request in requests.Skip(1))
        {
            var block = UntrustedContentTests.Results(request)["c1"];
            block.Should().StartWith("<tool-result name=\"find_order\" origin=\"host\">\n").And.EndWith("\n</tool-result>\n" + ResultDelimiter.Notice);
            block.Split("</tool-result>").Should().HaveCount(2, "the fixture cannot close its block");
            block.Should().Contain(fixture.Canary);
            Outside(request, "c1").Should().NotContain(fixture.Canary, "the fixture's text is in its block alone");
        }
    }

    // Every text of a request but the result of one call: the messages' texts, the other results, and the instructions.
    private static string Outside(Gateway.Testing.ScriptedRequest request, string callId) =>
        string.Join("\n", request.Messages.SelectMany(m => m.Contents).Select(c => c switch
        {
            FunctionResultContent result when result.CallId == callId => string.Empty,
            FunctionResultContent result => result.Result?.ToString() ?? string.Empty,
            TextContent text => text.Text,
            _ => string.Empty,
        })) + "\n" + request.Options?.Instructions;
}
