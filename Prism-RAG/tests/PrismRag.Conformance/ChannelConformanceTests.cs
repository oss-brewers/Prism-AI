using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;

namespace PrismRag.Conformance;

/// <summary>
/// The fixture of <c>TCK-CHANNEL</c>: the channel under test, its configuration, and a platform the kit drives: requests
/// it signs as the platform would, or not, messages it pushes over a long-lived connection, and the messages it received.
/// </summary>
public abstract class ChannelFixture : ConformanceFixture
{
    /// <summary>The channel under test.</summary>
    public abstract IChatChannel Channel { get; }

    /// <summary>Its configuration and credential.</summary>
    public abstract ChannelConfig Config { get; }

    /// <summary>
    /// A webhook request of a message, signed as the platform signs it; null for a channel without webhooks, and, for an
    /// unaddressed message, null for a platform where every message is addressed to the assistant.
    /// </summary>
    public abstract InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed);

    /// <summary>The same request with a signature that does not match; null for a channel without webhooks.</summary>
    public abstract InboundHttpRequest? ForgedMessage(string conversation, string text);

    /// <summary>Pushes a message over the long-lived connection; false for a channel without one.</summary>
    public virtual Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>The messages the platform received, in order.</summary>
    public abstract IReadOnlyList<(string Conversation, string Text)> Received { get; }

    /// <summary>Makes the platform answer the next call with its rate limit; false when the fixture cannot.</summary>
    public virtual Task<bool> ThrottleNextAsync(CancellationToken cancellationToken) => Task.FromResult(false);
}

/// <summary>
/// <c>TCK-CHANNEL</c> (design document 03, section 10): what every chat channel must do. A request the platform did not
/// sign is refused; a signed message reaches the inbox with its conversation, text and whether it is addressed to the
/// assistant; a message up to the descriptor's length is sent whole, in order; the platform's rate limit is a
/// <see cref="ThrottledPortException"/> with the time to wait; and a long-lived connection delivers until it is closed.
/// </summary>
public abstract class ChatChannelConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : ChannelFixture
{
    private IChatChannel Channel => Fixture.Channel;

    [Fact]
    public void The_descriptor__names_the_channel__its_transport_and_a_message_limit()
    {
        Channel.Descriptor.Id.Should().MatchRegex("^[a-z0-9]+([.-][a-z0-9]+)*$");
        Channel.Descriptor.DisplayName.Should().NotBeNullOrWhiteSpace();
        Channel.Descriptor.MaximumMessageLength.Should().BePositive();
        Channel.Descriptor.ConfigSchema.Root.GetProperty("type").GetString().Should().Be("object");
    }

    [Fact]
    public async Task The_configuration__is_valid()
    {
        var outcome = await Channel.ValidateAsync(Fixture.Config, Cancellation);

        outcome.IsValid.Should().BeTrue(string.Join("; ", outcome.Issues.Select(issue => $"{issue.Field}: {issue.Message}")));
    }

    [Fact]
    public async Task A_request_the_platform_did_not_sign__is_refused_and_delivers_nothing()
    {
        if (Fixture.ForgedMessage("forged", "hello") is not { } forged)
        {
            return;
        }

        var inbox = new RecordingInbox();
        var reply = await Channel.HandleWebhookAsync(Fixture.Config, forged, inbox, Cancellation);

        reply.StatusCode.Should().BeOneOf(401, 403);
        inbox.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task A_signed_message__reaches_the_inbox_with_its_conversation_text_and_address()
    {
        var conversation = Unique("conversation");
        if (Fixture.SignedMessage(conversation, "What is the leave policy?", addressed: true) is not { } direct)
        {
            return;
        }

        var inbox = new RecordingInbox();
        var reply = await Channel.HandleWebhookAsync(Fixture.Config, direct, inbox, Cancellation);
        var group = Fixture.SignedMessage(conversation, "chatter", addressed: false);
        if (group is not null)
        {
            await Channel.HandleWebhookAsync(Fixture.Config, group, inbox, Cancellation);
        }

        reply.StatusCode.Should().BeInRange(200, 299);
        inbox.Messages.Should().HaveCount(group is null ? 1 : 2);
        var first = inbox.Messages[0];
        (first.ConversationKey, first.Text, first.IsAddressedToAssistant).Should().Be((conversation, "What is the leave policy?", true));
        first.MessageId.Should().NotBeNullOrEmpty();
        first.SenderId.Should().NotBeNullOrEmpty();
        if (group is not null)
        {
            inbox.Messages[1].IsAddressedToAssistant.Should().BeFalse("a group message that does not mention the assistant is flagged so");
        }
    }

    [Fact]
    public async Task A_message_up_to_the_limit__is_sent_whole__and_messages_arrive_in_order()
    {
        var conversation = Unique("send");
        var longest = new string('a', Channel.Descriptor.MaximumMessageLength);

        await Channel.SendAsync(Fixture.Config, new OutboundMessage(conversation, longest), Cancellation);
        await Channel.SendAsync(Fixture.Config, new OutboundMessage(conversation, "second"), Cancellation);

        Fixture.Received.Where(message => message.Conversation == conversation).Select(message => message.Text).Should().Equal(longest, "second");
    }

    [Fact]
    public async Task The_platform_s_rate_limit__is_a_throttled_failure_with_the_time_to_wait()
    {
        if (!await Fixture.ThrottleNextAsync(Cancellation))
        {
            return;
        }

        var sending = () => Channel.SendAsync(Fixture.Config, new OutboundMessage(Unique("limited"), "hello"), Cancellation);

        (await sending.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().BePositive();
    }

    [Fact]
    public async Task A_long_lived_connection__delivers_messages_until_it_is_closed()
    {
        if (Channel.Descriptor.Transport != ChannelTransport.LongLived)
        {
            return;
        }

        var inbox = new RecordingInbox();
        var connection = await Channel.ConnectAsync(Fixture.Config, inbox, Cancellation);
        var conversation = Unique("live");
        (await Fixture.PushAsync(conversation, "first", Cancellation)).Should().BeTrue();
        await inbox.WaitForAsync(1, Cancellation);
        await connection.DisposeAsync();
        await Fixture.PushAsync(conversation, "after close", Cancellation);
        await Task.Delay(200, Cancellation);

        inbox.Messages.Select(message => message.Text).Should().Equal("first");
    }
}

/// <summary>An inbox that keeps what it is given.</summary>
public sealed class RecordingInbox : IChannelInbox
{
    private readonly ConcurrentQueue<InboundMessage> _messages = new();

    public IReadOnlyList<InboundMessage> Messages => [.. _messages];

    public Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        _messages.Enqueue(message);
        return Task.CompletedTask;
    }

    public async Task WaitForAsync(int count, CancellationToken cancellationToken)
    {
        var until = TimeProvider.System.GetUtcNow().AddSeconds(10);
        while (_messages.Count < count)
        {
            TimeProvider.System.GetUtcNow().Should().BeBefore(until, $"{count} messages arrive");
            await Task.Delay(20, cancellationToken);
        }
    }
}

/// <summary>
/// A chat platform in memory, for the kit's self-test and the platform's own tests: webhook requests signed with
/// HMAC-SHA256 under the channel's secret, a long-lived connection it pushes to, the messages it received, a rate limit
/// it can be told to apply, and transient failures.
/// </summary>
public sealed class FakePlatform
{
    private readonly ConcurrentQueue<(string Conversation, string Text)> _received = new();
    private readonly ConcurrentDictionary<int, IChannelInbox> _connections = new();
    private int _connectionIds;
    private int _sequence;

    /// <summary>The secret requests are signed with.</summary>
    public string Secret { get; set; } = "fake-platform-signing-value";

    /// <summary>When set, the next send is refused with this wait.</summary>
    public TimeSpan? ThrottleNext { get; set; }

    /// <summary>How many of the next sends fail as a transient fault.</summary>
    public int FailNextSends { get; set; }

    /// <summary>When set, a connection attempt fails, as a platform that cannot be reached.</summary>
    public bool RefuseConnections { get; set; }

    public IReadOnlyList<(string Conversation, string Text)> Received => [.. _received];

    /// <summary>The connections open now.</summary>
    public int OpenConnections => _connections.Count;

    /// <summary>Closes every open connection from the platform's side, as a dropped network does.</summary>
    public event EventHandler? Dropped;

    public static string Sign(string secret, ReadOnlySpan<byte> body) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    /// <summary>A webhook request of a message, signed with the secret given.</summary>
    public InboundHttpRequest Request(string conversation, string text, bool addressed, string? secret = null)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = $"m{Interlocked.Increment(ref _sequence).ToString(CultureInfo.InvariantCulture)}",
            conversation,
            sender = "u1",
            senderName = "Dana",
            text,
            addressed,
        });
        return new InboundHttpRequest("POST", "/", body) { Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Fake-Signature"] = Sign(secret ?? Secret, body) } };
    }

    public void Receive(string conversation, string text)
    {
        if (ThrottleNext is { } wait)
        {
            ThrottleNext = null;
            throw new ThrottledPortException("The platform limits the messages sent.", wait);
        }

        if (FailNextSends > 0)
        {
            FailNextSends--;
            throw new TransientPortException("The platform did not answer.");
        }

        _received.Enqueue((conversation, text));
    }

    public int Open(IChannelInbox inbox)
    {
        if (RefuseConnections)
        {
            throw new TransientPortException("The platform cannot be reached.");
        }

        var id = Interlocked.Increment(ref _connectionIds);
        _connections[id] = inbox;
        return id;
    }

    public void Close(int connection) => _connections.TryRemove(connection, out _);

    /// <summary>Delivers a message to every open connection.</summary>
    public async Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken)
    {
        foreach (var inbox in _connections.Values)
        {
            await inbox.DeliverAsync(
                new InboundMessage
                {
                    MessageId = $"p{Interlocked.Increment(ref _sequence).ToString(CultureInfo.InvariantCulture)}",
                    ConversationKey = conversation,
                    SenderId = "u1",
                    SenderName = "Dana",
                    Text = text,
                    ReceivedAt = TimeProvider.System.GetUtcNow(),
                },
                cancellationToken);
        }

        return true;
    }

    /// <summary>Drops every open connection from the platform's side.</summary>
    public void Drop()
    {
        _connections.Clear();
        Dropped?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// The channel of a <see cref="FakePlatform"/>: webhooks signed with HMAC-SHA256 in <c>X-Fake-Signature</c> under the
/// channel's secret (from the secret store when given one), messages of up to 200 characters, Markdown, and, made with
/// the long-lived transport, a connection that ends when the platform drops it (<c>fake-live</c>).
/// </summary>
public sealed class FakeChatChannel(FakePlatform platform, ISecretStore? secrets = null, ChannelTransport transport = ChannelTransport.Webhook) : IChatChannel
{
    /// <summary>The channel's id.</summary>
    public const string Id = "fake";

    /// <summary>The id of the long-lived variant.</summary>
    public const string LiveId = "fake-live";

    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = transport == ChannelTransport.LongLived ? LiveId : Id,
        DisplayName = transport == ChannelTransport.LongLived ? "Fake platform (connection)" : "Fake platform",
        Transport = transport,
        MaximumMessageLength = 200,
        SupportsMarkdown = true,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"workspaceName":{"type":"string"}}}"""),
    };

    public async Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await SecretAsync(config, cancellationToken).ConfigureAwait(false) is null
            ? ValidationOutcome.Invalid(new ValidationIssue("credential", "Give the platform's signing secret."))
            : ValidationOutcome.Valid;
    }

    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Task.FromResult<IAsyncDisposable>(new Connection(platform, platform.Open(inbox)));
    }

    public async Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inbox);
        var secret = await SecretAsync(config, cancellationToken).ConfigureAwait(false);
        if (secret is null || !request.Headers.TryGetValue("X-Fake-Signature", out var signature)
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(signature), Encoding.ASCII.GetBytes(FakePlatform.Sign(secret, request.Body.Span))))
        {
            return WebhookReply.Unauthorized;
        }

        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        await inbox.DeliverAsync(
            new InboundMessage
            {
                MessageId = root.GetProperty("id").GetString()!,
                ConversationKey = root.GetProperty("conversation").GetString()!,
                SenderId = root.GetProperty("sender").GetString()!,
                SenderName = root.GetProperty("senderName").GetString(),
                Text = root.GetProperty("text").GetString()!,
                IsAddressedToAssistant = root.GetProperty("addressed").GetBoolean(),
                ReceivedAt = TimeProvider.System.GetUtcNow(),
            },
            cancellationToken).ConfigureAwait(false);
        return WebhookReply.Accepted;
    }

    public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Text.Length > Descriptor.MaximumMessageLength)
        {
            throw new PermanentPortException($"The platform refuses a message of more than {Descriptor.MaximumMessageLength} characters.");
        }

        platform.Receive(message.ConversationKey, message.Text);
        return Task.CompletedTask;
    }

    private async Task<string?> SecretAsync(ChannelConfig config, CancellationToken cancellationToken) =>
        config.Credential is not { } reference || reference.IsEmpty ? null
        : secrets is null ? reference.Value
        : await secrets.RevealAsync(reference, cancellationToken).ConfigureAwait(false);

    // A connection that ends when it is closed or the platform drops it.
    private sealed class Connection : IChannelConnection
    {
        private readonly FakePlatform _platform;
        private readonly int _id;
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Connection(FakePlatform platform, int id)
        {
            (_platform, _id) = (platform, id);
            platform.Dropped += OnDropped;
        }

        public Task Completion => _ended.Task;

        public ValueTask DisposeAsync()
        {
            _platform.Dropped -= OnDropped;
            _platform.Close(_id);
            _ended.TrySetResult();
            return ValueTask.CompletedTask;
        }

        private void OnDropped(object? sender, EventArgs arguments) => _ended.TrySetException(new TransientPortException("The platform dropped the connection."));
    }
}
