using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using PrismRag.AI.Agents;
using PrismRag.Infrastructure.Text;
using PrismRag.Testing.Models;

namespace PrismRag.AI.Tests.Agents;

/// <summary>The compaction an agent's settings choose (design document 04, section 3.4), and the guard of its context window.</summary>
[Trait("Category", "Unit")]
public sealed class CompactionSelectorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void A_window_size__is_a_sliding_window_of_that_many_turns()
    {
        var strategy = CompactionSelector.Select(new CompactionSettings(CompactionMode.Window, 6), contextWindow: 8_000);

        strategy.Should().BeOfType<SlidingWindowCompactionStrategy>().Which.MinimumPreservedTurns.Should().Be(6);
        FluentActions.Invoking(() => CompactionSelector.Select(new CompactionSettings(CompactionMode.Window), 8_000)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Automatic__is_the_pipeline_of_the_design__triggered_at_80_percent_of_the_input_budget()
    {
        using var summariser = new ScriptedChatClient();

        var withSummary = CompactionSelector.Select(new CompactionSettings(), contextWindow: 10_000, maxOutputTokens: 2_000, summariser);
        var without = CompactionSelector.Select(new CompactionSettings(), contextWindow: 10_000);

        withSummary.Should().BeOfType<PipelineCompactionStrategy>().Which.Strategies.Select(stage => stage.GetType())
            .Should().Equal(typeof(ToolResultCompactionStrategy), typeof(SummarizationCompactionStrategy), typeof(SlidingWindowCompactionStrategy), typeof(TruncationCompactionStrategy));
        without.Should().BeOfType<PipelineCompactionStrategy>().Which.Strategies.Should().HaveCount(3);
        CompactionSelector.Threshold(10_000, 2_000).Should().Be(6_400);
        CompactionSelector.InputBudget(100, 500).Should().Be(1, "the answer's tokens leave at least one for the request");
    }

    [Fact]
    public void Off__selects_nothing__and_no_provider()
    {
        CompactionSelector.Select(new CompactionSettings(CompactionMode.Off), 8_000).Should().BeNull();
        CompactionSelector.Provider(null).Should().BeNull();
        CompactionSelector.Provider(CompactionSelector.Select(new CompactionSettings(), 8_000)).Should().BeOfType<CompactionProvider>();
    }

    [Theory]
    [InlineData("off", null, CompactionMode.Off)]
    [InlineData("window", 4, CompactionMode.Window)]
    [InlineData(null, 4, CompactionMode.Window)]
    [InlineData("automatic", 4, CompactionMode.Automatic)]
    [InlineData(null, null, CompactionMode.Automatic)]
    [InlineData("window", null, CompactionMode.Automatic)]
    public void A_nodes_settings__choose_the_mode(string? mode, int? windowSize, CompactionMode expected) =>
        CompactionSettings.From(mode, windowSize).Mode.Should().Be(expected);

    [Fact]
    public async Task Off__a_request_over_the_window_fails_with_its_code__and_one_within_it_reaches_the_model()
    {
        using var model = new ScriptedChatClient().Reply("Fine.").ReplyStreaming("Fine.");
        using var guard = new ContextWindowGuard(model, budget: 50, FallbackTokenCounter.Instance.Count);
        var large = new ChatMessage(ChatRole.User, string.Join(' ', Enumerable.Repeat("word", 100)));
        var tool = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "lookup", new Dictionary<string, object?> { ["q"] = "x" })]);
        var result = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "found")]);

        var refused = () => guard.GetResponseAsync([large], cancellationToken: Cancellation);
        var refusedStreaming = async () =>
        {
            await foreach (var update in guard.GetStreamingResponseAsync([large], new ChatOptions { Instructions = "Be brief." }, Cancellation))
            {
                _ = update;
            }
        };

        await refused.Should().ThrowAsync<ContextWindowExceededException>();
        await refusedStreaming.Should().ThrowAsync<ContextWindowExceededException>();
        (await guard.GetResponseAsync([tool, result, new ChatMessage(ChatRole.User, "Hi")], cancellationToken: Cancellation)).Text.Should().Be("Fine.");
        var streamed = await guard.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Hi")], cancellationToken: Cancellation).ToChatResponseAsync(Cancellation);
        streamed.Text.Should().Be("Fine.");
        ContextWindowExceededException.Code.Should().Be(CompactionSelector.ContextExceededCode);
        new ContextWindowExceededException("m", new InvalidOperationException()).InnerException.Should().NotBeNull();
        new ContextWindowExceededException().Message.Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_window_of_two_turns__sends_the_model_the_last_two()
    {
        using var model = new ScriptedChatClient().Reply("Fine.");
        var agent = new AgentFactory().Create(model, new AgentSpec("helper") { ContextProviders = [CompactionSelector.Provider(CompactionSelector.Select(new CompactionSettings(CompactionMode.Window, 2), 8_000))!] });
        List<ChatMessage> history = [.. Enumerable.Range(0, 6).SelectMany(turn => new[] { new ChatMessage(ChatRole.User, $"q{turn}"), new ChatMessage(ChatRole.Assistant, $"a{turn}") }), new ChatMessage(ChatRole.User, "last")];

        await agent.RunAsync(history, cancellationToken: Cancellation);

        model.Requests.Single().Messages.Where(message => message.Role == ChatRole.User).Select(message => message.Text).Should().Equal("q5", "last");
    }
}
