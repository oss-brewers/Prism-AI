using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Testing.Models;

namespace PrismRag.Testing.Tests.Models;

[Trait("Category", "Unit")]
public sealed class ScriptedChatClientTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly ChatMessage[] _question = [new(ChatRole.System, "Be brief."), new(ChatRole.User, "What grew?")];

    [Fact]
    public async Task GetResponse__returns_the_scripted_text()
    {
        using var client = new ScriptedChatClient().Reply("Revenue grew.");

        var response = await client.GetResponseAsync(_question, cancellationToken: Cancellation);

        response.Text.Should().Be("Revenue grew.");
        response.ModelId.Should().Be("scripted");
        response.FinishReason.Should().Be(ChatFinishReason.Stop);
        response.Usage!.InputTokenCount.Should().Be(4, "one token is counted for every four characters of the request");
        response.Usage.OutputTokenCount.Should().Be(3);
        client.VerifyExhausted();
    }

    [Fact]
    public async Task GetStreamingResponse__yields_the_scripted_chunks_in_order()
    {
        using var client = new ScriptedChatClient().ReplyStreaming("Rev", "enue ", "grew.");

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync(_question, cancellationToken: Cancellation))
        {
            updates.Add(update);
        }

        updates.Select(update => update.Text).Where(text => text.Length > 0).Should().Equal("Rev", "enue ", "grew.");
        updates[^1].FinishReason.Should().Be(ChatFinishReason.Stop);
        updates.Select(update => update.ResponseId).Distinct().Should().ContainSingle();
        updates.ToChatResponse().Usage!.OutputTokenCount.Should().Be(3);
        client.Requests.Should().ContainSingle().Which.Streaming.Should().BeTrue();
    }

    [Fact]
    public async Task GetResponse__on_a_streamed_turn__returns_the_chunks_joined()
    {
        using var client = new ScriptedChatClient().ReplyStreaming("Rev", "enue ", "grew.");

        (await client.GetResponseAsync(_question, cancellationToken: Cancellation)).Text.Should().Be("Revenue grew.");
    }

    [Fact]
    public async Task GetStreamingResponse__on_a_plain_turn__streams_the_whole_answer()
    {
        using var client = new ScriptedChatClient().Reply("Revenue grew.");

        var text = string.Empty;
        await foreach (var update in client.GetStreamingResponseAsync(_question, cancellationToken: Cancellation))
        {
            text += update.Text;
        }

        text.Should().Be("Revenue grew.");
    }

    [Fact]
    public async Task CallTool__emits_the_tool_call_and_the_next_turn_consumes_the_result()
    {
        using var scripted = new ScriptedChatClient()
            .CallTool("lookup_revenue", new Dictionary<string, object?> { ["year"] = 2026 })
            .Reply("Revenue was 42.");
        var lookup = AIFunctionFactory.Create((int year) => year == 2026 ? 42 : 0, "lookup_revenue");
        using var client = scripted.AsBuilder().UseFunctionInvocation().Build();

        var response = await client.GetResponseAsync(_question, new ChatOptions { Tools = [lookup] }, cancellationToken: Cancellation);

        response.Text.Should().Be("Revenue was 42.");
        scripted.VerifyRequestCount(2);
        var result = scripted.Requests[1].Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Should().ContainSingle().Subject;
        result.CallId.Should().Be("call_1");
        result.Result!.ToString().Should().Be("42");
        scripted.VerifyExhausted();
    }

    [Fact]
    public async Task Throw__makes_the_next_request_fail_with_the_scripted_error()
    {
        var error = new HttpRequestException("503 Service Unavailable");
        using var client = new ScriptedChatClient().Throw(error).Reply("Second try.");

        var first = () => client.GetResponseAsync(_question, cancellationToken: Cancellation);
        var streamed = async () =>
        {
            await foreach (var update in client.GetStreamingResponseAsync(_question, cancellationToken: Cancellation))
            {
                _ = update;
            }
        };

        (await first.Should().ThrowAsync<HttpRequestException>()).Which.Should().BeSameAs(error);
        await streamed.Should().NotThrowAsync("the error was one turn, and the next turn answers");
    }

    [Fact]
    public async Task Requests__records_the_messages_and_the_options_of_every_request()
    {
        using var client = new ScriptedChatClient().Reply("One.").Reply("Two.");
        var options = new ChatOptions { Temperature = 0.2f };

        await client.GetResponseAsync(_question, options, cancellationToken: Cancellation);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "And then?")], cancellationToken: Cancellation);

        client.Requests.Should().HaveCount(2);
        client.Requests[0].Messages.Select(message => message.Text).Should().Equal("Be brief.", "What grew?");
        client.Requests[0].Options.Should().BeSameAs(options);
        client.Requests[0].LastUserText.Should().Be("What grew?");
        client.Requests[1].Options.Should().BeNull();
        client.Requests[1].Streaming.Should().BeFalse();
        client.VerifyReceived("And then?");
    }

    [Fact]
    public async Task GetResponse__with_no_turn_left__fails_and_shows_the_request()
    {
        using var client = new ScriptedChatClient().Reply("Only one.");
        await client.GetResponseAsync(_question, cancellationToken: Cancellation);

        var act = () => client.GetResponseAsync(_question, cancellationToken: Cancellation);

        (await act.Should().ThrowAsync<ScriptedModelException>()).WithMessage("*no turn left for request 2*'What grew?'*");
    }

    [Fact]
    public async Task Delay__holds_the_answer_until_the_time_has_passed()
    {
        var time = new FakeTimeProvider();
        using var client = new ScriptedChatClient(time).Delay(TimeSpan.FromSeconds(30)).Reply("Late.").Reply("At once.");

        var late = client.GetResponseAsync(_question, cancellationToken: Cancellation);
        late.IsCompleted.Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(30));

        (await late).Text.Should().Be("Late.");
        (await client.GetResponseAsync(_question, cancellationToken: Cancellation)).Text.Should().Be("At once.", "a delay applies to one turn");
    }

    [Fact]
    public async Task Delay__is_cancelled_with_the_request()
    {
        using var client = new ScriptedChatClient(new FakeTimeProvider()).Delay(TimeSpan.FromMinutes(1)).Reply("Never.");
        using var cancellation = new CancellationTokenSource();

        var pending = client.GetResponseAsync(_question, cancellationToken: cancellation.Token);
        await cancellation.CancelAsync();

        await FluentActions.Awaiting(() => pending).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Verify__fails_with_a_message_that_says_what_happened()
    {
        using var client = new ScriptedChatClient().Reply("One.").Reply("Unused.");
        await client.GetResponseAsync(_question, cancellationToken: Cancellation);

        FluentActions.Invoking(client.VerifyExhausted).Should().Throw<ScriptedModelException>().WithMessage("*1 turn(s)*");
        FluentActions.Invoking(() => client.VerifyRequestCount(3)).Should().Throw<ScriptedModelException>().WithMessage("*1 request(s), not 3*");
        FluentActions.Invoking(() => client.VerifyReceived("refund")).Should().Throw<ScriptedModelException>().WithMessage("*'refund'*");
        client.RemainingTurns.Should().Be(1);
    }

    [Fact]
    public void GetService__returns_the_client_for_its_own_types_only()
    {
        using var client = new ScriptedChatClient();

        client.GetService(typeof(ScriptedChatClient)).Should().BeSameAs(client);
        client.GetService(typeof(IChatClient)).Should().BeSameAs(client);
        client.GetService(typeof(string)).Should().BeNull();
        client.GetService(typeof(IChatClient), "keyed").Should().BeNull();
    }
}
