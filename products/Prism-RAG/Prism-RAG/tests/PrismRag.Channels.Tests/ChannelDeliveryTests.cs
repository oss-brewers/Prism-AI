using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Channels.Application;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Channels.Tests;

/// <summary>
/// How an answer is sent (FR-CH-006), on a clock the test moves: which part answers the message, the interval between
/// parts, the waits between attempts and how many there are, where a long answer is cut, and Markdown kept or made plain.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ChannelDeliveryTests
{
    private static readonly TimeSpan _moment = TimeSpan.FromMilliseconds(1);

    private readonly FakeTimeProvider _clock = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static ChannelConfig Config => new("channel-1", JsonDocument.Parse("{}").RootElement);

    private ChannelDispatcher Dispatcher(TimeSpan interval, int attempts = 3) =>
        new(Options.Create(new ChannelDispatchOptions { MinimumInterval = interval, Attempts = attempts, Backoff = TimeSpan.FromSeconds(1) }), _clock);

    [Fact]
    public async Task Only_the_first_part__answers_the_message__and_each_next_one_waits_the_whole_interval()
    {
        var channel = new SentChannel(maximum: 10);
        var interval = TimeSpan.FromSeconds(1);

        var sending = Dispatcher(interval).SendAsync(channel, Config, "c1", "aaaaaaaa bbbbbbbb cccccccc", "m1", Cancellation);
        await channel.TriedAsync(1);
        _clock.Advance(interval - _moment);
        await channel.StaysAtAsync(1);
        _clock.Advance(_moment);
        await channel.TriedAsync(2);
        _clock.Advance(interval);
        await sending;

        channel.Sent.Select(message => (message.ConversationKey, message.Text, message.ReplyToMessageId)).Should().Equal(
            ("c1", "aaaaaaaa", "m1"),
            ("c1", "bbbbbbbb", null),
            ("c1", "cccccccc", null));
    }

    [Fact]
    public async Task A_failure_that_lasts__is_tried_as_often_as_set__after_waits_that_double()
    {
        var channel = new SentChannel { Failure = () => new TransientPortException("The platform did not answer.") };

        var sending = Dispatcher(TimeSpan.Zero, attempts: 3).SendAsync(channel, Config, "c1", "hello", null, Cancellation);
        await channel.TriedAsync(1);
        await AfterAsync(channel, TimeSpan.FromSeconds(1), tried: 2);
        await AfterAsync(channel, TimeSpan.FromSeconds(2), tried: 3);

        await FluentActions.Awaiting(() => sending).Should().ThrowAsync<TransientPortException>();
        channel.Tried.Should().Be(3);
    }

    [Fact]
    public async Task A_platform_that_names_the_wait__is_given_that_one()
    {
        var channel = new SentChannel { Failure = () => new ThrottledPortException("The platform limits the messages sent.", TimeSpan.FromSeconds(7)) };

        var sending = Dispatcher(TimeSpan.Zero).SendAsync(channel, Config, "c1", "hello", null, Cancellation);
        await channel.TriedAsync(1);
        channel.Failure = null;
        await AfterAsync(channel, TimeSpan.FromSeconds(7), tried: 2);
        await sending;

        channel.Sent.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, "**Bold** and `code`")]
    [InlineData(false, "Bold and code")]
    public async Task Markdown__is_kept_for_a_platform_that_shows_it__and_made_plain_for_another(bool shown, string expected)
    {
        var channel = new SentChannel(markdown: shown);

        await Dispatcher(TimeSpan.Zero).SendAsync(channel, Config, "c1", "**Bold** and `code`", null, Cancellation);

        channel.Sent.Single().Text.Should().Be(expected);
    }

    [Theory]
    [InlineData("a text that just fits is whole", "aaaa bb", 7, new[] { "aaaa bb" })]
    [InlineData("nothing to send is no part", "  \n ", 10, new string[0])]
    [InlineData("a paragraph goes before a line", "aaaaaaaaaa\n\nbbb\ncc ddddd", 18, new[] { "aaaaaaaaaa", "bbb\ncc ddddd" })]
    [InlineData("a line goes before a sentence", "aaaaaaaaaa\nbb. cc ddddd", 18, new[] { "aaaaaaaaaa", "bb. cc ddddd" })]
    [InlineData("a sentence goes before a word", "aaaaaaaaaa. bb cc ddddd", 18, new[] { "aaaaaaaaaa.", "bb cc ddddd" })]
    [InlineData("a word is not cut", "aaaaaaaaaa bbbbbbbbbb", 18, new[] { "aaaaaaaaaa", "bbbbbbbbbb" })]
    [InlineData("a break in the first half is not used", "aaaaa bbbbbbbbb", 10, new[] { "aaaaa bbbb", "bbbbb" })]
    public void An_answer__is_cut_at_the_best_break_that_fits(string rule, string text, int maximum, string[] expected)
    {
        ChannelDispatcher.Split(text, maximum).Should().Equal(expected, rule);
    }

    [Fact]
    public void A_limit_below_one__is_refused()
    {
        FluentActions.Invoking(() => ChannelDispatcher.Split("text", 0)).Should().Throw<ArgumentOutOfRangeException>();
    }

    // Nothing is tried a moment before the wait is over, and something is once it is.
    private async Task AfterAsync(SentChannel channel, TimeSpan wait, int tried)
    {
        _clock.Advance(wait - _moment);
        await channel.StaysAtAsync(tried - 1);
        _clock.Advance(_moment);
        await channel.TriedAsync(tried);
    }

    /// <summary>A platform that keeps the whole message it is sent, and fails while it is told to.</summary>
    private sealed class SentChannel(int maximum = 100, bool markdown = true) : IChatChannel
    {
        private readonly ConcurrentQueue<OutboundMessage> _sent = new();
        private int _tried;

        public Func<Exception>? Failure { get; set; }

        public IReadOnlyList<OutboundMessage> Sent => [.. _sent];

        public int Tried => Volatile.Read(ref _tried);

        public ChannelDescriptor Descriptor { get; } = new()
        {
            Id = "sent",
            DisplayName = "Sent",
            Transport = ChannelTransport.Webhook,
            MaximumMessageLength = maximum,
            SupportsMarkdown = markdown,
            ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
        };

        public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _tried);
            if (Failure is { } failure)
            {
                throw failure();
            }

            _sent.Enqueue(message);
            return Task.CompletedTask;
        }

        public Task TriedAsync(int count) => Eventually.BecomesTrueAsync(() => Task.FromResult(Tried >= count), $"the platform is called {count} times", TimeSpan.FromSeconds(10), cancellationToken: Cancellation);

        public async Task StaysAtAsync(int count)
        {
            await Task.Delay(50, Cancellation);
            Tried.Should().Be(count);
        }

        public Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken) => Task.FromResult(ValidationOutcome.Valid);

        public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
