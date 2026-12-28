using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Plugins.Channels;

namespace Prism.Studio.Channels.Tests;

/// <summary>An inbox that records what a platform delivers.</summary>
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
        var until = DateTimeOffset.UtcNow.AddSeconds(10);
        while (_messages.Count < count && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(20, cancellationToken);
        }
    }
}

/// <summary>What TCK-CHANNEL needs of a platform under test: the platform, a configuration of it, and a scripted far end that can sign, forge and
/// push messages, limit a send and show what it received.</summary>
public abstract class ChannelFixture : IAsyncLifetime
{
    public abstract IChatChannel Channel { get; }

    public abstract ChannelConfig Config { get; }

    /// <summary>What the far end received, by conversation.</summary>
    public abstract IReadOnlyList<(string Conversation, string Text)> Received { get; }

    /// <summary>The edits the far end received.</summary>
    public abstract IReadOnlyList<(string Conversation, string Message, string Text)> Edits { get; }

    /// <summary>A webhook call the platform signed; null for a platform without a webhook, or one that has no unaddressed message.</summary>
    public abstract InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed);

    /// <summary>A webhook call that is not the platform's; null for a platform without a webhook.</summary>
    public abstract InboundHttpRequest? ForgedMessage(string conversation, string text);

    /// <summary>Pushes a message over an open connection; false for a platform without one.</summary>
    public virtual Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>Makes the far end limit the next send.</summary>
    public abstract Task<bool> ThrottleNextAsync(CancellationToken cancellationToken);

    public abstract ValueTask InitializeAsync();

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// TCK-CHANNEL (T9.6; moved from Prism-RAG's conformance kit): what every platform of the channel port does. Its descriptor is well formed and its
/// secret settings are named in its schema; a webhook platform delivers a signed message once with its conversation, refuses a forged one with
/// <c>401</c>, and marks a group's message that does not address the app; a long-lived platform delivers a pushed message and closes when disposed;
/// a message sent reaches its conversation and is named for an edit; an edit, where the platform can, replaces the text; a limited send is a
/// throttled failure with its wait; and settings without their secrets are invalid, naming each.
/// </summary>
public abstract class ChatChannelConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ChannelFixture
{
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Unique(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..12];

    [Fact]
    public void The_descriptor__is_well_formed__and_names_its_secret_settings_in_its_schema()
    {
        var descriptor = Fixture.Channel.Descriptor;

        descriptor.Id.Should().MatchRegex("^[a-z][a-z0-9-]*$");
        descriptor.DisplayName.Should().NotBeNullOrWhiteSpace();
        descriptor.MaximumMessageLength.Should().BeInRange(500, 100_000);
        descriptor.ConfigSchema.GetProperty("type").GetString().Should().Be("object");
        ChannelCatalog.SecretFields(descriptor.ConfigSchema).Should().NotBeEmpty("a platform's credentials are secret settings");
    }

    [Fact]
    public async Task A_signed_message__is_delivered_once_with_its_conversation__and_a_forged_one_is_refused_with_401()
    {
        var conversation = Unique("c");
        if (Fixture.SignedMessage(conversation, "hello", addressed: true) is not { } signed)
        {
            Assert.Skip("The platform has no webhook.");
            return;
        }

        var inbox = new RecordingInbox();
        var reply = await Fixture.Channel.HandleWebhookAsync(Fixture.Config, signed, inbox, Ct);
        var forged = await Fixture.Channel.HandleWebhookAsync(Fixture.Config, Fixture.ForgedMessage(conversation, "evil")!, inbox, Ct);

        reply.StatusCode.Should().Be(200);
        inbox.Messages.Should().ContainSingle().Which.Should().Match<InboundMessage>(m => m.ConversationKey.StartsWith(conversation) && m.Text == "hello" && m.IsAddressedToAssistant);
        forged.StatusCode.Should().Be(401);
        inbox.Messages.Should().ContainSingle("a forged call delivers nothing");
    }

    [Fact]
    public async Task A_group_message_that_does_not_address_the_app__is_marked_so()
    {
        if (Fixture.SignedMessage(Unique("g"), "lunch?", addressed: false) is not { } signed)
        {
            Assert.Skip("The platform has no webhook, or no message that is not to the app.");
            return;
        }

        var inbox = new RecordingInbox();
        await Fixture.Channel.HandleWebhookAsync(Fixture.Config, signed, inbox, Ct);

        inbox.Messages.Should().OnlyContain(m => !m.IsAddressedToAssistant);
    }

    [Fact]
    public async Task A_long_lived_platform__delivers_a_pushed_message__and_closes_when_disposed()
    {
        if (Fixture.Channel.Descriptor.Transport != ChannelTransport.LongLived)
        {
            Assert.Skip("The platform has a webhook.");
            return;
        }

        var inbox = new RecordingInbox();
        var connection = await Fixture.Channel.ConnectAsync(Fixture.Config, inbox, Ct);
        var conversation = Unique("p");
        (await Fixture.PushAsync(conversation, "pushed", Ct)).Should().BeTrue();
        await inbox.WaitForAsync(1, Ct);
        await connection.DisposeAsync();

        inbox.Messages.Should().Contain(m => m.ConversationKey == conversation && m.Text == "pushed");
        if (connection is IChannelConnection ended)
        {
            ended.Completion.IsCompleted.Should().BeTrue();
        }
    }

    [Fact]
    public async Task A_message_sent__reaches_its_conversation__and_is_named_for_an_edit()
    {
        var conversation = Unique("s");

        var sent = await Fixture.Channel.SendAsync(Fixture.Config, new OutboundMessage(conversation, "the answer"), Ct);

        Fixture.Received.Should().Contain(r => r.Conversation == conversation && r.Text.Contains("the answer"));
        sent.ConversationKey.Should().Be(conversation);
        sent.MessageId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task An_edit__replaces_the_text_where_the_platform_can()
    {
        var conversation = Unique("e");
        var sent = await Fixture.Channel.SendAsync(Fixture.Config, new OutboundMessage(conversation, "draft"), Ct);
        if (!Fixture.Channel.Descriptor.SupportsMessageEdit)
        {
            await Fixture.Channel.Invoking(c => c.EditAsync(Fixture.Config, sent, new OutboundMessage(conversation, "final"), Ct)).Should().ThrowAsync<NotSupportedException>();
            return;
        }

        await Fixture.Channel.EditAsync(Fixture.Config, sent, new OutboundMessage(conversation, "final"), Ct);

        Fixture.Edits.Should().Contain(e => e.Message == sent.MessageId && e.Text.Contains("final"));
    }

    [Fact]
    public async Task A_limited_send__is_a_throttled_failure_with_its_wait()
    {
        (await Fixture.ThrottleNextAsync(Ct)).Should().BeTrue();

        var failure = await Fixture.Channel.Invoking(c => c.SendAsync(Fixture.Config, new OutboundMessage(Unique("t"), "x"), Ct)).Should().ThrowAsync<ChannelFailureException>();

        failure.Which.Kind.Should().Be(ChannelFailureKind.Throttled);
        failure.Which.RetryAfter.Should().BeGreaterThan(TimeSpan.Zero);
        failure.Which.IsRetryable.Should().BeTrue();
    }

    [Fact]
    public async Task Settings_without_their_secrets__are_invalid__naming_each()
    {
        var bare = Fixture.Config with { Secrets = new Dictionary<string, string>() };

        var outcome = await Fixture.Channel.ValidateAsync(bare, Ct);

        outcome.IsValid.Should().BeFalse();
        outcome.Issues.Select(i => i.Field).Should().BeSubsetOf(ChannelCatalog.SecretFields(Fixture.Channel.Descriptor.ConfigSchema).Concat(["appId", "phoneNumberId"]));
    }
}

/// <summary>The fixture of a platform over the fake platforms: the server started, the channel's secret settings handed over as Studio reads them from
/// the secret store, and its settings pointed at the server.</summary>
public abstract class PlatformFixture(string platform) : ChannelFixture
{
    private ChannelConfig? _config;
    private IChatChannel? _channel;
    private long _sequence;

    public FakePlatforms Platforms { get; } = new();

    public static Infrastructure.Http.GuardedHttpClientFactory Clients => LocalClients.Local;

    public string ChannelId { get; } = Guid.NewGuid().ToString();

    public override IChatChannel Channel => _channel ??= Create();

    public override ChannelConfig Config => _config ?? throw new InvalidOperationException("The fixture was not started.");

    public override IReadOnlyList<(string Conversation, string Text)> Received => Platforms.Received(platform);

    public override IReadOnlyList<(string Conversation, string Message, string Text)> Edits => Platforms.Edits(platform);

    public long Next() => Interlocked.Increment(ref _sequence);

    public override async ValueTask InitializeAsync()
    {
        await Platforms.StartAsync();
        _config = ConfigOf(Settings(), SecretValues());
    }

    /// <summary>A configuration of this channel with other settings or secrets.</summary>
    public ChannelConfig ConfigOf(object settings, IReadOnlyDictionary<string, string> secrets) =>
        new(ChannelId, JsonSerializer.SerializeToElement(settings)) { Secrets = secrets };

    public override async ValueTask DisposeAsync()
    {
        await Platforms.DisposeAsync();
        await base.DisposeAsync();
    }

    public override Task<bool> ThrottleNextAsync(CancellationToken cancellationToken)
    {
        Platforms.ThrottleNext(platform, TimeSpan.FromSeconds(2));
        return Task.FromResult(true);
    }

    protected abstract IChatChannel Create();

    protected abstract object Settings();

    protected abstract IReadOnlyDictionary<string, string> SecretValues();

    protected static Dictionary<string, string> Headers(params (string Name, string Value)[] headers) =>
        headers.ToDictionary(header => header.Name, header => header.Value, StringComparer.OrdinalIgnoreCase);

    protected static string Now() => TimeProvider.System.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
}

public sealed class TeamsFixture() : PlatformFixture("teams")
{
    public string Service => Platforms.At("teams/service/");

    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => Activity(conversation, text, addressed, Platforms.TeamsToken(Service));

    public override InboundHttpRequest? ForgedMessage(string conversation, string text)
    {
        using var other = RSA.Create(2048);
        return Activity(conversation, text, addressed: true, Platforms.TeamsToken(Service, other));
    }

    public InboundHttpRequest Activity(string conversation, string text, bool addressed, string token, string? service = null) =>
        new("POST", "/", JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "message",
            id = $"t{Next()}",
            timestamp = TimeProvider.System.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            serviceUrl = service ?? Service,
            channelId = "msteams",
            from = new { id = "29:u1", name = "Dana" },
            conversation = new { id = conversation, conversationType = addressed ? "personal" : "groupChat" },
            recipient = new { id = "28:bot", name = "Prism" },
            text,
            entities = Array.Empty<object>(),
        }))
        {
            Headers = Headers(("Authorization", $"Bearer {token}")),
        };

    protected override IChatChannel Create() => new TeamsChannel(Clients, TimeProvider.System);

    protected override object Settings() => new
    {
        appId = FakePlatforms.TeamsAppId,
        serviceUrl = Service,
        openIdMetadataUrl = Platforms.At("teams/openid"),
        tokenUrl = Platforms.At("teams/token"),
    };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string> { ["appPassword"] = FakePlatforms.TeamsPassword };
}

public sealed class SlackFixture() : PlatformFixture("slack")
{
    public static readonly string SigningSecret = "slack-" + "signing-value";

    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => Event(conversation, text, addressed, SigningSecret);

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => Event(conversation, text, addressed: true, "another-value");

    public InboundHttpRequest Event(string conversation, string text, bool addressed, string secret, string? stamp = null, string user = "U1")
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "event_callback",
            team_id = "T1",
            authorizations = new[] { new { user_id = "UBOT" } },
            @event = new { type = "message", channel = conversation, channel_type = addressed ? "im" : "channel", user, text, ts = $"{Now()}.{Next():D6}" },
        });
        var time = stamp ?? Now();
        return new InboundHttpRequest("POST", "/", body)
        {
            Headers = Headers(("X-Slack-Request-Timestamp", time), ("X-Slack-Signature", SlackChannel.Signature(secret, time, body))),
        };
    }

    protected override IChatChannel Create() => new SlackChannel(Clients, TimeProvider.System);

    protected override object Settings() => new { apiBaseUrl = Platforms.At("slack/api") };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string> { ["botToken"] = FakePlatforms.BotToken, ["signingSecret"] = SigningSecret };
}

public sealed class SlackSocketFixture() : PlatformFixture("slack")
{
    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => null;

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => null;

    public override Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken) =>
        Platforms.PushAsync("slack", sequence => new
        {
            type = "events_api",
            envelope_id = $"e{sequence}",
            payload = new
            {
                type = "event_callback",
                authorizations = new[] { new { user_id = "UBOT" } },
                @event = new { type = "message", channel = conversation, channel_type = "im", user = "U1", text, ts = $"{Now()}.{sequence:D6}" },
            },
        }, cancellationToken);

    protected override IChatChannel Create() => new SlackSocketChannel(Clients, TimeProvider.System);

    protected override object Settings() => new { apiBaseUrl = Platforms.At("slack/api") };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string> { ["botToken"] = FakePlatforms.BotToken, ["appToken"] = FakePlatforms.AppToken };
}

public sealed class DiscordFixture() : PlatformFixture("discord")
{
    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => null;

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => null;

    public override Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken) =>
        Platforms.PushAsync("discord", sequence => new
        {
            op = 0,
            t = "MESSAGE_CREATE",
            s = sequence + 1,
            d = new
            {
                id = $"{sequence}",
                channel_id = conversation,
                author = new { id = "u1", username = "dana" },
                content = text,
                mentions = Array.Empty<object>(),
                timestamp = TimeProvider.System.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            },
        }, cancellationToken);

    protected override IChatChannel Create() => new DiscordChannel(Clients, TimeProvider.System);

    protected override object Settings() => new { apiBaseUrl = Platforms.At("discord/api") };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string> { ["botToken"] = FakePlatforms.BotToken };
}

public sealed class TelegramFixture() : PlatformFixture("telegram")
{
    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) =>
        Update(conversation, text, addressed ? "private" : "group", TelegramChannel.WebhookSecret(FakePlatforms.BotToken, ChannelId));

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => Update(conversation, text, "private", "not-the-secret");

    public InboundHttpRequest Update(string conversation, string text, string chatType, string secret) =>
        new("POST", "/", JsonSerializer.SerializeToUtf8Bytes(TelegramUpdates.Of(Next(), conversation, text, chatType)))
        {
            Headers = Headers(("X-Telegram-Bot-Api-Secret-Token", secret)),
        };

    protected override IChatChannel Create() => new TelegramChannel(Clients, TimeProvider.System);

    protected override object Settings() => new { apiBaseUrl = Platforms.At("telegram"), webhookBaseUrl = "https://studio.example" };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string> { ["botToken"] = FakePlatforms.BotToken };
}

public sealed class TelegramPollingFixture() : PlatformFixture("telegram")
{
    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) => null;

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => null;

    public override Task<bool> PushAsync(string conversation, string text, CancellationToken cancellationToken)
    {
        Platforms.QueueUpdate(TelegramUpdates.Of(Next(), conversation, text, "private"));
        return Task.FromResult(true);
    }

    protected override IChatChannel Create() => new TelegramPollingChannel(Clients, TimeProvider.System);

    protected override object Settings() => new { apiBaseUrl = Platforms.At("telegram") };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string> { ["botToken"] = FakePlatforms.BotToken };
}

public sealed class WhatsAppFixture() : PlatformFixture("whatsapp")
{
    public static readonly string AppSecret = "whatsapp-" + "app-secret";
    public static readonly string VerifyToken = "whatsapp-" + "verify-value";

    // WhatsApp has no group the app is in without being addressed: every message is to it.
    public override InboundHttpRequest? SignedMessage(string conversation, string text, bool addressed) =>
        addressed ? Notification(conversation, text, AppSecret) : null;

    public override InboundHttpRequest? ForgedMessage(string conversation, string text) => Notification(conversation, text, "another-value");

    public InboundHttpRequest Notification(string conversation, string text, string secret, string phone = FakePlatforms.WhatsAppPhone, string type = "text", string? id = null)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            @object = "whatsapp_business_account",
            entry = new[]
            {
                new
                {
                    id = "waba",
                    changes = new[]
                    {
                        new
                        {
                            field = "messages",
                            value = new
                            {
                                messaging_product = "whatsapp",
                                metadata = new { display_phone_number = "+1 555 0001", phone_number_id = phone },
                                contacts = new[] { new { wa_id = conversation, profile = new { name = "Dana" } } },
                                messages = new object[]
                                {
                                    type == "text"
                                        ? new { from = conversation, id = id ?? $"wamid.{Next()}", timestamp = Now(), type, text = new { body = text } }
                                        : new { from = conversation, id = id ?? $"wamid.{Next()}", timestamp = Now(), type, image = new { id = "media-1" } },
                                },
                            },
                        },
                    },
                },
            },
        });
        return new InboundHttpRequest("POST", "/", body) { Headers = Headers(("X-Hub-Signature-256", WhatsAppChannel.Signature(secret, body))) };
    }

    protected override IChatChannel Create() => new WhatsAppChannel(Clients, TimeProvider.System);

    protected override object Settings() => new { phoneNumberId = FakePlatforms.WhatsAppPhone, apiBaseUrl = Platforms.At("whatsapp") };

    protected override IReadOnlyDictionary<string, string> SecretValues() => new Dictionary<string, string>
    {
        ["accessToken"] = FakePlatforms.BotToken,
        ["appSecret"] = AppSecret,
        ["verifyToken"] = VerifyToken,
    };
}

/// <summary>Telegram updates as the Bot API sends them.</summary>
public static class TelegramUpdates
{
    public static object Of(long id, string chat, string text, string chatType, object? replyTo = null, long? topic = null, bool fromBot = false) => new
    {
        update_id = id,
        message = new
        {
            message_id = id,
            date = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds(),
            chat = new { id = chat, type = chatType },
            from = new { id = fromBot ? 4242 : 7, is_bot = fromBot, first_name = "Dana" },
            text,
            reply_to_message = replyTo,
            is_topic_message = topic is not null,
            message_thread_id = topic,
        },
    };
}

[Trait("Category", "Contract")]
public sealed class TeamsConformance(TeamsFixture fixture) : ChatChannelConformanceTests<TeamsFixture>(fixture), IClassFixture<TeamsFixture>;

[Trait("Category", "Contract")]
public sealed class SlackConformance(SlackFixture fixture) : ChatChannelConformanceTests<SlackFixture>(fixture), IClassFixture<SlackFixture>;

[Trait("Category", "Contract")]
public sealed class SlackSocketConformance(SlackSocketFixture fixture) : ChatChannelConformanceTests<SlackSocketFixture>(fixture), IClassFixture<SlackSocketFixture>;

[Trait("Category", "Contract")]
public sealed class DiscordConformance(DiscordFixture fixture) : ChatChannelConformanceTests<DiscordFixture>(fixture), IClassFixture<DiscordFixture>;

[Trait("Category", "Contract")]
public sealed class TelegramConformance(TelegramFixture fixture) : ChatChannelConformanceTests<TelegramFixture>(fixture), IClassFixture<TelegramFixture>;

[Trait("Category", "Contract")]
public sealed class TelegramPollingConformance(TelegramPollingFixture fixture) : ChatChannelConformanceTests<TelegramPollingFixture>(fixture), IClassFixture<TelegramPollingFixture>;

[Trait("Category", "Contract")]
public sealed class WhatsAppConformance(WhatsAppFixture fixture) : ChatChannelConformanceTests<WhatsAppFixture>(fixture), IClassFixture<WhatsAppFixture>;
