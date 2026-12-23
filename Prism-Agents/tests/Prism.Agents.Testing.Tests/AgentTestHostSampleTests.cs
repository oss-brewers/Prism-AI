using Microsoft.Extensions.AI;

namespace Prism.Agents.Testing.Tests;

/// <summary>WP-0.7, exit criterion 4 of phase 0: a test that builds a host, scripts one tool call and one answer, and asserts on the calls.
/// The runner arrives with phase 1; until then the framework's function-invoking client stands in for the step.</summary>
[Trait("Category", "Component")]
public sealed class AgentTestHostSampleTests
{
    [Fact]
    public async Task A_host_scripts_one_tool_call_and_one_answer_and_the_calls_can_be_asserted()
    {
        var refund = new FakeTool("refund_order", "Refunds an order.").Returns("Refunded ORD-1.");
        await using var host = await AgentTestHost.Create()
            .WithModel("support-model",
                ScriptedSteps.ToolCall("refund_order", new { order = "ORD-1" }),
                ScriptedSteps.Answer("Your order ORD-1 is refunded."))
            .WithTool(refund)
            .BuildAsync(TestContext.Current.CancellationToken);

        using var client = new FunctionInvokingChatClient(await host.ChatAsync("support-model", TestContext.Current.CancellationToken));
        var response = await client.GetResponseAsync("Refund order ORD-1.", new ChatOptions { Tools = [.. host.Tools] }, TestContext.Current.CancellationToken);

        response.Text.Should().Be("Your order ORD-1 is refunded.");
        host.Tool<FakeTool>("refund_order").Calls.Should().ContainSingle().Which.Arguments["order"]!.ToString().Should().Be("ORD-1");
        host.Model("support-model").Requests.Should().HaveCount(2);
        host.Model("support-model").Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Should().ContainSingle().Which.Result!.ToString().Should().Contain("Refunded ORD-1.");
        host.Model("support-model").Remaining.Should().Be(0);
        var missing = () => host.Tool<FakeTool>("no_such_tool");
        missing.Should().Throw<InvalidOperationException>();
    }
}
