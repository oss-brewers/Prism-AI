using PrismRag.Abstractions.Models;
using Microsoft.Extensions.AI;
using PrismRag.Models.Gateway;

namespace PrismRag.Models.Tests;

/// <summary>
/// The gateway's own limits and estimates: the smallest and largest values each option takes and the words that refuse the
/// rest at start-up, the estimate of a conversation's tokens, and the counter a pipeline has taking over from the estimate.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GatewayBasicsEdgeTests
{
    [Fact]
    public void The_options_at_their_limits__are_taken()
    {
        var lowest = new GatewayOptions { MaxToolIterations = 1, InteractiveMaxWait = TimeSpan.Zero, UsageCapacity = 1, UsageBatchSize = 1, UsageFlushInterval = TimeSpan.FromTicks(1), UsageSinkRetries = 0, EmbeddingConcurrency = 1 };
        var highest = new GatewayOptions { MaxToolIterations = 100 };

        new GatewayOptionsValidator().Validate(null, lowest).Succeeded.Should().BeTrue();
        new GatewayOptionsValidator().Validate(null, highest).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void The_options_past_their_limits__are_refused_each_in_words_under_the_section()
    {
        var result = new GatewayOptionsValidator().Validate(null, new GatewayOptions { MaxToolIterations = 101, InteractiveMaxWait = TimeSpan.FromTicks(-1), UsageCapacity = 0, UsageBatchSize = 0, UsageFlushInterval = TimeSpan.Zero, UsageSinkRetries = -1, EmbeddingConcurrency = 0 });

        result.Failures.Should().Equal(
            $"{GatewayOptions.Section}: MaxToolIterations must be from 1 to 100.",
            $"{GatewayOptions.Section}: InteractiveMaxWait cannot be negative.",
            $"{GatewayOptions.Section}: UsageCapacity must be at least 1.",
            $"{GatewayOptions.Section}: UsageBatchSize must be at least 1.",
            $"{GatewayOptions.Section}: UsageFlushInterval must be longer than zero.",
            $"{GatewayOptions.Section}: UsageSinkRetries cannot be negative.",
            $"{GatewayOptions.Section}: EmbeddingConcurrency must be at least 1.");
        FluentActions.Invoking(() => new GatewayOptionsValidator().Validate(null, null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_conversation__is_estimated_as_the_sum_of_its_messages__each_with_four_tokens_of_framing()
    {
        ChatMessage[] messages = [new(ChatRole.User, "abcdef"), new(ChatRole.Assistant, "abc"), new(ChatRole.User, string.Empty)];

        TokenEstimate.Of(messages).Should().Be((2 + 4) + (1 + 4) + (0 + 4));
        TokenEstimate.Of("abcd").Should().Be(2, "a token for every three characters, rounded up");
        TokenEstimate.Of((string?)null).Should().Be(0);
    }

    [Fact]
    public void A_counter__when_the_pipeline_has_one__counts_instead_of_the_estimate()
    {
        var counter = new FixedCounter();
        ChatMessage[] messages = [new(ChatRole.User, "abcdef")];

        TokenEstimate.Of("abcdef", counter).Should().Be(1000);
        TokenEstimate.Of((string?)null, counter).Should().Be(1000);
        TokenEstimate.Of(messages, counter).Should().Be(2000);
        TokenEstimate.Of("abcdef", null).Should().Be(2);
        TokenEstimate.Of(messages, null).Should().Be(6);
        counter.Counted.Should().Equal("abcdef", string.Empty);
    }

    [Fact]
    public void The_workspaces_opt_in_to_recording_content__is_off_until_it_is_turned_on()
    {
        TelemetryContentPolicy.WorkspaceOptIn.Name.Should().Be("telemetry.capture_model_content");
        TelemetryContentPolicy.WorkspaceOptIn.Default.Should().BeFalse();
        TelemetryContentPolicy.WorkspaceOptIn.Description.Should().NotBeNullOrWhiteSpace();
    }

    private sealed class FixedCounter : ITokenCounter
    {
        public List<string> Counted { get; } = [];

        public string Name => "fixed";

        public bool IsApproximate => false;

        public int Count(string text)
        {
            Counted.Add(text);
            return 1000;
        }

        public int Count(IEnumerable<ChatMessage> messages) => 2000;

        public string Truncate(string text, int maxTokens) => text;

        public IReadOnlyList<Range> Split(string text, int maxTokens) => [];
    }
}
