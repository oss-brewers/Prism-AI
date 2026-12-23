using Microsoft.Extensions.AI;
using Prism.Gateway.Testing;

namespace Prism.Agents.Testing.Tests;

/// <summary>WP-0.7: Prism Gateway's scripted model, served through the gateway of <see cref="AgentTestHost"/> (EVL-1, GWY-8).</summary>
[Trait("Category", "Unit")]
public sealed class ScriptedChatClientTests
{
    [Fact]
    public async Task A_script_of_text_tool_calls_and_usage_is_returned_in_order()
    {
        await using var host = await AgentTestHost.Create()
            .WithModel("m",
                ScriptedSteps.ToolCall("lookup", new { order = "ORD-1" }).WithUsage(30, 4),
                ScriptedSteps.ToolCalls(("a", null, null), ("b", new Dictionary<string, object?> { ["x"] = 1 }, "my-call")),
                ScriptedSteps.Answer("Done.").WithUsage(50, 2))
            .BuildAsync(TestContext.Current.CancellationToken);
        var client = await host.ChatAsync("m", TestContext.Current.CancellationToken);

        var first = await client.GetResponseAsync("Find ORD-1.", cancellationToken: TestContext.Current.CancellationToken);
        var call = first.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        (call.Name, call.CallId).Should().Be(("lookup", "call_1_lookup"));
        call.Arguments.Should().ContainKey("order").WhoseValue!.ToString().Should().Be("ORD-1");
        (first.Usage!.InputTokenCount, first.Usage.OutputTokenCount, first.FinishReason).Should().Be((30L, 4L, ChatFinishReason.ToolCalls));

        var second = await client.GetResponseAsync("go on", cancellationToken: TestContext.Current.CancellationToken);
        second.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => (c.Name, c.CallId)).Should().Equal(("a", "call_1_a"), ("b", "my-call"));

        var third = await client.GetResponseAsync("and?", cancellationToken: TestContext.Current.CancellationToken);
        (third.Text, third.Usage!.TotalTokenCount).Should().Be(("Done.", 52L));
        host.Model("m").Remaining.Should().Be(0);
    }

    [Fact]
    public async Task The_streaming_path_yields_the_same_content_in_chunks()
    {
        await using var host = await AgentTestHost.Create().WithModel("m", ScriptedSteps.Answer("The answer is forty-two.").WithUsage(9, 6))
            .BuildAsync(TestContext.Current.CancellationToken);
        var client = await host.ChatAsync("m", TestContext.Current.CancellationToken);
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync("question", cancellationToken: TestContext.Current.CancellationToken))
        {
            updates.Add(update);
        }

        updates.Count(u => !string.IsNullOrEmpty(u.Text)).Should().BeGreaterThan(1, "the text arrives in chunks");
        var whole = updates.ToChatResponse();
        whole.Text.Should().Be("The answer is forty-two.");
        whole.Usage!.InputTokenCount.Should().Be(9);
        host.Model("m").Requests.Should().ContainSingle().Which.Streaming.Should().BeTrue();
    }

    [Fact]
    public async Task A_script_that_runs_out_fails_the_test_with_the_unexpected_request()
    {
        await using var host = await AgentTestHost.Create().WithModel("m", ScriptedSteps.Answer("only one")).BuildAsync(TestContext.Current.CancellationToken);
        var client = await host.ChatAsync("m", TestContext.Current.CancellationToken);
        await client.GetResponseAsync("first", cancellationToken: TestContext.Current.CancellationToken);
        var again = () => client.GetResponseAsync("a second question nobody scripted", cancellationToken: TestContext.Current.CancellationToken);
        var thrown = await again.Should().ThrowAsync<Exception>();
        thrown.Which.ToString().Should().Contain("ran out").And.Contain("a second question nobody scripted");
    }

    [Fact]
    public async Task The_requests_received_can_be_asserted()
    {
        await using var host = await AgentTestHost.Create().WithModel("m", ScriptedSteps.Answer("hi")).BuildAsync(TestContext.Current.CancellationToken);
        var client = await host.ChatAsync("m", TestContext.Current.CancellationToken);
        await client.GetResponseAsync([new ChatMessage(ChatRole.System, "Be brief."), new ChatMessage(ChatRole.User, "Hello?")],
            new ChatOptions { Temperature = 0.2f }, TestContext.Current.CancellationToken);
        var request = host.Model("m").Requests.Should().ContainSingle().Subject;
        request.LastUserText.Should().Be("Hello?");
        request.Messages.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User);
        request.Options!.Temperature.Should().Be(0.2f);
        request.Streaming.Should().BeFalse();
    }

    [Fact]
    public async Task More_answers_can_be_scripted_after_the_host_is_built()
    {
        await using var host = await AgentTestHost.Create().WithModel("m").BuildAsync(TestContext.Current.CancellationToken);
        host.Model("m").Enqueue(ScriptedResponse.WithText("late"));
        var client = await host.ChatAsync("m", TestContext.Current.CancellationToken);
        (await client.GetResponseAsync("q", cancellationToken: TestContext.Current.CancellationToken)).Text.Should().Be("late");
    }

    [Fact]
    public void The_step_helpers_refuse_what_cannot_be_a_step()
    {
        var none = () => ScriptedSteps.ToolCalls();
        none.Should().Throw<ArgumentException>();
        var nullCalls = () => ScriptedSteps.ToolCalls(null!);
        nullCalls.Should().Throw<ArgumentNullException>();
        var nullText = () => ScriptedSteps.Answer(null!);
        nullText.Should().Throw<ArgumentNullException>();
        var nullResponse = () => ((ScriptedResponse)null!).WithUsage(1, 1);
        nullResponse.Should().Throw<ArgumentNullException>();
        ScriptedSteps.ToolCall("t").ToolCalls.Should().ContainSingle().Which.Arguments.Should().BeEmpty();
    }
}
