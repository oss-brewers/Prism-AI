using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Plugins.Channels;

namespace Prism.Studio.Channels.Tests;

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

    public override IReadOnlyList<string> RequiredSettings => ["appId", "phoneNumberId"];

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
