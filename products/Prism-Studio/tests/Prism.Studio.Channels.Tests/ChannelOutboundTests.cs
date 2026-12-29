using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Extensions;

namespace Prism.Studio.Channels.Tests;

/// <summary>A clock that moves only when told.</summary>
public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>T9.6, the outbound path of L07, section 10, with scripted platforms: an answer is shown while it is written, edited in place at most once a
/// second and then finalised; a long answer is split at the platform's limit; citations are a numbered list of links; an approval shows the
/// platform's buttons and always a link to the inbox, as a link in the text where the platform has no buttons; a failure is a short apology with its
/// code; a platform that asks to wait is waited on; and only the first part of an answer answers the message (moved from Prism-RAG's delivery
/// tests).</summary>
[Trait("Category", "Component")]
public sealed class ChannelOutboundTests : IAsyncLifetime
{
    private readonly TelegramFixture _telegram = new();
    private readonly WhatsAppFixture _whatsApp = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _telegram.InitializeAsync();
        await _whatsApp.InitializeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _telegram.DisposeAsync();
        await _whatsApp.DisposeAsync();
    }

    private static StudioEvent Event(string type, object data, string id = "") => new(id, type, JsonSerializer.SerializeToElement(data));

    private static ReplyTarget Target(string conversation) =>
        new(Guid.NewGuid(), conversation, null, request => new Uri($"https://studio.example/w/acme/inbox/ag:{request}"));

    private static async IAsyncEnumerable<StudioEvent> Script(IEnumerable<(StudioEvent Event, TimeSpan After)> script, ManualClock clock, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var (item, after) in script)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            clock.Advance(after);
            yield return item;
        }
    }

    private static ChannelReplier Replier(TimeProvider clock) =>
        new(new ChannelOptions { MinimumInterval = TimeSpan.Zero, Backoff = TimeSpan.FromMilliseconds(10) }, clock);

    [Fact]
    public async Task An_answer__is_edited_in_place_at_most_once_a_second__and_then_finalised()
    {
        var clock = new ManualClock();
        var events = Script(
        [
            (Event("run.started", new { runId = "run_1" }, "1.0"), TimeSpan.Zero),
            (Event("content.delta", new { text = "It " }), TimeSpan.FromSeconds(1)),
            (Event("content.delta", new { text = "shipped" }), TimeSpan.FromMilliseconds(300)),
            (Event("content.delta", new { text = " on" }), TimeSpan.FromMilliseconds(300)),
            (Event("content.delta", new { text = " Monday" }), TimeSpan.FromMilliseconds(600)),
            (Event("message.completed", new { text = "It shipped on Monday." }, "5.1"), TimeSpan.FromMilliseconds(100)),
            (Event("run.completed", new { runId = "run_1" }, "5.2"), TimeSpan.Zero),
        ], clock);

        var progress = await Replier(clock).ReplyAsync(_telegram.Channel, _telegram.Config, Target("801"), events, Ct);

        progress.Should().Be(new ReplyProgress("5.2", Ended: true));
        _telegram.Received.Where(r => r.Conversation == "801").Select(r => r.Text).Should().Equal("It");
        _telegram.Edits.Where(e => e.Conversation == "801").Select(e => e.Text).Should().Equal("It shipped on Monday", "It shipped on Monday.");
        _telegram.Edits.Where(e => e.Conversation == "801").Select(e => e.Message).Distinct().Should().ContainSingle("one message is edited in place");
    }

    [Fact]
    public async Task A_long_answer__is_split_at_the_platform_s_limit__and_its_citations_are_a_numbered_list_of_links()
    {
        var clock = new ManualClock();
        var paragraph = string.Join(' ', Enumerable.Repeat("The order left the warehouse and reached the carrier.", 30));
        var answer = string.Join("\n\n", Enumerable.Repeat(paragraph, 5));
        var citations = new { citations = new[] { new { start = 0, end = 10, sources = new[] { 1 } } }, sources = new[] { new { id = 1, documentName = "Shipping policy", sourceUrl = "https://docs.example/shipping" } } };
        var events = Script(
        [
            (Event("citations", citations, "3.0"), TimeSpan.Zero),
            (Event("message.completed", new { text = answer }, "3.1"), TimeSpan.Zero),
            (Event("run.completed", new { }, "3.2"), TimeSpan.Zero),
        ], clock);

        await Replier(clock).ReplyAsync(_whatsApp.Channel, _whatsApp.Config, Target("4470"), events, Ct);

        var parts = _whatsApp.Received.Where(r => r.Conversation == "4470").Select(r => r.Text).ToList();
        parts.Should().HaveCountGreaterThan(1).And.OnlyContain(p => p.Length <= _whatsApp.Channel.Descriptor.MaximumMessageLength);
        string.Join("\n\n", parts).Should().StartWith(paragraph).And.EndWith("Sources:\n[1] Shipping policy (https://docs.example/shipping)", "WhatsApp shows no Markdown");
        ChannelReplier.Compose("Yes.", JsonSerializer.SerializeToElement(citations)).Should().Be("Yes.\n\nSources:\n[1] [Shipping policy](https://docs.example/shipping)");
    }

    [Fact]
    public async Task An_approval__shows_buttons_and_a_link__and_a_platform_without_buttons_has_the_link_in_its_text()
    {
        var clock = new ManualClock();
        IEnumerable<(StudioEvent, TimeSpan)> Approval() =>
        [
            (Event("approval.requested", new { requestId = "req-1", tool = "issue_refund" }, "2.0"), TimeSpan.Zero),
        ];

        var telegram = await Replier(clock).ReplyAsync(_telegram.Channel, _telegram.Config, Target("802"), Script(Approval(), clock), Ct);
        await Replier(clock).ReplyAsync(_whatsApp.Channel, _whatsApp.Config, Target("4471"), Script(Approval(), clock), Ct);

        telegram.Should().Be(new ReplyProgress("2.0", Ended: false), "the run waits for its decision");
        var sent = _telegram.Platforms.LastBodies["telegram.sendMessage"];
        sent.GetProperty("text").GetString().Should().Contain("Waiting for approval of issue_refund").And.Contain("https://studio.example/w/acme/inbox/ag:req-1");
        var button = sent.GetProperty("reply_markup").GetProperty("inline_keyboard")[0][0];
        (button.GetProperty("text").GetString(), button.GetProperty("url").GetString()).Should().Be(("Open in the inbox", "https://studio.example/w/acme/inbox/ag:req-1"));
        _whatsApp.Received.Should().Contain(r => r.Conversation == "4471" && r.Text.Contains("Open in the inbox: https://studio.example/w/acme/inbox/ag:req-1"));
    }

    [Fact]
    public async Task A_failure__is_a_short_apology_with_its_code__and_a_platform_that_asks_to_wait_is_waited_on()
    {
        var clock = TimeProvider.System;
        _telegram.Platforms.ThrottleNext("telegram", TimeSpan.FromSeconds(1));
        var events = Script([(Event("run.failed", new { code = "studio.plane.unavailable" }, "4.0"), TimeSpan.Zero)], new ManualClock());

        var progress = await Replier(clock).ReplyAsync(_telegram.Channel, _telegram.Config, Target("803"), events, Ct);

        progress.Ended.Should().BeTrue();
        _telegram.Received.Where(r => r.Conversation == "803").Select(r => r.Text).Should().Equal("Sorry, I could not answer that (studio.plane.unavailable).");
    }

    [Fact]
    public void A_source_is_named_by_its_document_its_title_or_its_number__and_linked_where_it_has_a_link()
    {
        var citations = JsonSerializer.SerializeToElement(new
        {
            sources = new object[]
            {
                new { title = "Returns", link = "https://docs.example/returns" },
                new { documentName = "Price list" },
                new { id = 3 },
            },
        });

        ChannelReplier.Compose("See these.", citations).Should().Be("See these.\n\nSources:\n[1] [Returns](https://docs.example/returns)\n[2] Price list\n[3] Source 3");
        ChannelReplier.Compose("None.", JsonSerializer.SerializeToElement(new { sources = Array.Empty<object>() })).Should().Be("None.");
        ChannelReplier.Compose("Plain.", null).Should().Be("Plain.");
    }

    [Fact]
    public async Task A_snapshot_replaces_what_was_written__and_citations_on_the_final_message_are_listed_after_it()
    {
        var clock = new ManualClock();
        var citations = new { sources = new[] { new { id = 1, documentName = "Shipping policy", sourceUrl = "https://docs.example/shipping" } } };
        var events = Script(
        [
            (Event("run.started", new { runId = "run_7" }, "1.0"), TimeSpan.Zero),
            (Event("content.delta", new { text = "A first try" }), TimeSpan.FromMilliseconds(100)),
            (Event("message.snapshot", new { text = "" }), TimeSpan.FromMilliseconds(100)),
            (Event("content.delta", new { text = "It shipped." }), TimeSpan.FromMilliseconds(100)),
            (Event("message.completed", new { citations }, "4.1"), TimeSpan.FromMilliseconds(100)),
            (Event("run.completed", new { runId = "run_7" }, "4.2"), TimeSpan.Zero),
        ], clock);

        var progress = await Replier(clock).ReplyAsync(_telegram.Channel, _telegram.Config, Target("807"), events, Ct);

        progress.Should().Be(new ReplyProgress("4.2", Ended: true));
        // What was written first is shown at once, and the message is then edited in place to the answer after the snapshot, with its sources.
        _telegram.Received.Where(r => r.Conversation == "807").Select(r => r.Text).Should().Equal("A first try");
        var final = _telegram.Edits.Where(e => e.Conversation == "807").Select(e => e.Text).Last();
        final.Should().Contain("It shipped.").And.Contain("Shipping policy").And.NotContain("A first try");
    }

    [Fact]
    public void Text_is_split_at_a_paragraph_a_line_a_sentence_or_a_word__and_markdown_is_made_plain()
    {
        ChannelReplier.Split("one two three four", 9).Should().Equal("one two", "three", "four");
        ChannelReplier.Split("First sentence. Second one here.", 20).Should().Equal("First sentence.", "Second one here.");
        ChannelReplier.Split("aaaa\n\nbbbb", 8).Should().Equal("aaaa", "bbbb");
        ChannelReplier.Plain("# Leave\nTake **ten** days, see [the policy](https://hr.example). `x`").Should().Be("Leave\nTake ten days, see the policy (https://hr.example). x");
    }

    [Fact]
    public async Task Only_the_first_part_answers_the_message__markdown_is_kept_where_it_is_shown__and_a_failure_is_tried_again_with_waits_that_double()
    {
        var platform = new ScriptedPlatform(markdown: true, maximum: 600) { FailFirst = 2 };
        var replier = new ChannelReplier(new ChannelOptions { MinimumInterval = TimeSpan.Zero, Backoff = TimeSpan.FromMilliseconds(100), Attempts = 4 }, TimeProvider.System);
        var answer = "**Yes.** " + string.Join(' ', Enumerable.Repeat("It left the warehouse.", 40));
        var events = Script([(Event("message.completed", new { text = answer }, "1.0"), TimeSpan.Zero)], new ManualClock());

        await replier.ReplyAsync(platform, new ChannelConfig("c", JsonSerializer.SerializeToElement(new { })), new ReplyTarget(Guid.NewGuid(), "k", "m-1", _ => null), events, Ct);

        platform.Sent.Should().HaveCountGreaterThan(1);
        platform.Sent[0].ReplyToMessageId.Should().Be("m-1");
        platform.Sent.Skip(1).Should().OnlyContain(m => m.ReplyToMessageId == null);
        platform.Sent[0].Text.Should().StartWith("**Yes.**");
        platform.Attempts.Should().Be(platform.Sent.Count + 2);
        platform.Waits[1].Should().BeGreaterThanOrEqualTo(platform.Waits[0] * 1.5, "the second wait is about twice the first");
    }

    [Fact]
    public async Task A_failure_that_lasts__is_raised_after_the_attempts_set__and_a_limit_below_one_is_refused()
    {
        var platform = new ScriptedPlatform(markdown: false, maximum: 600) { FailFirst = 10 };
        var replier = new ChannelReplier(new ChannelOptions { MinimumInterval = TimeSpan.Zero, Backoff = TimeSpan.FromMilliseconds(5), Attempts = 3 }, TimeProvider.System);
        var events = Script([(Event("run.failed", new { code = "x" }, "1.0"), TimeSpan.Zero)], new ManualClock());

        await replier.Invoking(r => r.ReplyAsync(platform, new ChannelConfig("c", JsonSerializer.SerializeToElement(new { })), new ReplyTarget(Guid.NewGuid(), "k", null, _ => null), events, Ct))
            .Should().ThrowAsync<ChannelFailureException>();
        platform.Attempts.Should().Be(3);
        FluentActions.Invoking(() => ChannelReplier.Split("x", 0)).Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>A platform in memory that fails its first calls for now, and records what it was sent and when.</summary>
    private sealed class ScriptedPlatform(bool markdown, int maximum) : IChatChannel
    {
        private DateTimeOffset? _last;

        public int FailFirst { get; init; }

        public int Attempts { get; private set; }

        public List<OutboundMessage> Sent { get; } = [];

        public List<TimeSpan> Waits { get; } = [];

        public ChannelDescriptor Descriptor { get; } = new()
        {
            Id = "scripted",
            DisplayName = "Scripted",
            Transport = ChannelTransport.Webhook,
            MaximumMessageLength = maximum,
            SupportsMarkdown = markdown,
        };

        public Task<ChannelValidation> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken) => Task.FromResult(ChannelValidation.Valid);

        public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) =>
            Task.FromResult(WebhookReply.Accepted);

        public Task<SentMessage> SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
        {
            var now = DateTimeOffset.UtcNow;
            if (_last is { } last)
            {
                Waits.Add(now - last);
            }

            _last = now;
            if (++Attempts <= FailFirst)
            {
                throw new ChannelFailureException(ChannelFailureKind.Transient, "Not now.");
            }

            Sent.Add(message);
            return Task.FromResult(new SentMessage(message.ConversationKey, $"s{Sent.Count}"));
        }
    }
}
