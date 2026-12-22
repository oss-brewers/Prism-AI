using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Channels;

/// <summary>
/// Discord (WP-8.7, FR-CH-002): a bot on the gateway, a long-lived WebSocket that is identified with the bot token and
/// the guild-message, direct-message and message-content intents and kept alive with heartbeats; a gateway that asks
/// for a new connection ends this one, which the platform's runtime makes again. A direct message is addressed to the
/// bot; in a server, a message that mentions it is. A channel or thread is the conversation. Answers are posted with the
/// REST API, 2,000 characters at most, mentions disabled so that an answer cannot ping anyone.
/// </summary>
public sealed partial class DiscordChannel(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IChatChannel
{
    /// <summary>The id of the channel.</summary>
    public const string Id = "discord";

    /// <summary>The intents: guild messages, direct messages and message content.</summary>
    public const int Intents = (1 << 9) | (1 << 12) | (1 << 15);

    private const string DefaultApi = "https://discord.com/api/v10";

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Discord",
        Transport = ChannelTransport.LongLived,
        MaximumMessageLength = 2000,
        SupportsMarkdown = true,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "botToken":{"type":"string","format":"secret","title":"Bot token"},
              "apiBaseUrl":{"type":"string","title":"API address","default":"https://discord.com/api/v10"}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var values = await ChannelSupport.SecretsAsync(secrets, config, "botToken", cancellationToken).ConfigureAwait(false);
        if (ChannelSupport.Missing(config, values, [], ["botToken"]) is { Count: > 0 } missing)
        {
            return ValidationOutcome.Invalid([.. missing]);
        }

        try
        {
            await CallAsync(config, values["botToken"], HttpMethod.Get, "/users/@me", null, cancellationToken).ConfigureAwait(false);
            return ValidationOutcome.Valid;
        }
        catch (PortException failure)
        {
            return ValidationOutcome.Invalid(new ValidationIssue("botToken", failure.Message));
        }
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(inbox);
        var token = await TokenAsync(config, cancellationToken).ConfigureAwait(false);
        var gateway = await CallAsync(config, token, HttpMethod.Get, "/gateway/bot", null, cancellationToken).ConfigureAwait(false);
        var url = ChannelSupport.Text(gateway, "url") ?? throw new PermanentPortException("Discord gave no gateway address.");
        var lease = await SocketLease.OpenAsync(clients, new Uri($"{url.TrimEnd('/')}/?v=10&encoding=json"), cancellationToken).ConfigureAwait(false);
        return LoopConnection.Start(
            async closing =>
            {
                long? sequence = null;
                string? bot = null;
                using var beating = CancellationTokenSource.CreateLinkedTokenSource(closing);
                Task? heart = null;
                try
                {
                    while (await ChannelSupport.ReceiveAsync(lease.Socket, closing).ConfigureAwait(false) is { } text)
                    {
                        var frame = ChannelSupport.ParseOrEmpty(text);
                        if (frame.TryGetProperty("s", out var s) && s.TryGetInt64(out var number))
                        {
                            sequence = number;
                        }

                        switch (ChannelSupport.Text(frame, "op"))
                        {
                            case "10":
                                var interval = ChannelSupport.Child(frame, "d") is { } hello && hello.TryGetProperty("heartbeat_interval", out var every) && every.TryGetInt32(out var milliseconds) ? milliseconds : 41250;
                                heart = BeatAsync(TimeSpan.FromMilliseconds(interval), () => sequence, beating.Token);
                                await lease.SendAsync(new { op = 2, d = new { token, intents = Intents, properties = new { os = "linux", browser = "prismrag", device = "prismrag" } } }, closing).ConfigureAwait(false);
                                break;
                            case "1":
                                await lease.SendAsync(new { op = 1, d = sequence }, closing).ConfigureAwait(false);
                                break;
                            case "7":
                                throw new TransientPortException("Discord asked the connection to be made again.");
                            case "9":
                                throw new TransientPortException("Discord ended the session.");
                            case "0" when ChannelSupport.Text(frame, "t") == "READY":
                                bot = ChannelSupport.Child(frame, "d") is { } ready && ChannelSupport.Child(ready, "user") is { } user ? ChannelSupport.Text(user, "id") : null;
                                break;
                            case "0" when ChannelSupport.Text(frame, "t") == "MESSAGE_CREATE" && ChannelSupport.Child(frame, "d") is { } created:
                                if (Read(created, bot) is { } message)
                                {
                                    await inbox.DeliverAsync(message, closing).ConfigureAwait(false);
                                }

                                break;
                        }
                    }

                    throw new TransientPortException("Discord closed the connection.");
                }
                finally
                {
                    await beating.CancelAsync().ConfigureAwait(false);
                    if (heart is not null)
                    {
                        await heart.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                }

                async Task BeatAsync(TimeSpan interval, Func<long?> last, CancellationToken stop)
                {
                    using var timer = new PeriodicTimer(interval, clock);
                    while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
                    {
                        await lease.SendAsync(new { op = 1, d = last() }, stop).ConfigureAwait(false);
                    }
                }
            },
            lease);
    }

    /// <inheritdoc />
    public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) =>
        Task.FromResult(new WebhookReply(404));

    /// <inheritdoc />
    public async Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);
        var token = await TokenAsync(config, cancellationToken).ConfigureAwait(false);
        await CallAsync(config, token, HttpMethod.Post, $"/channels/{Uri.EscapeDataString(message.ConversationKey)}/messages", new
        {
            content = message.Text,
            allowed_mentions = new { parse = Array.Empty<string>() },
            message_reference = message.ReplyToMessageId is { } replied ? new { message_id = replied, fail_if_not_exists = false } : null,
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The message of a <c>MESSAGE_CREATE</c> event a person sent; null for a bot's. A message without a server is a
    /// direct one and addressed to the bot; in a server, one that mentions <paramref name="bot"/> is.
    /// </summary>
    public static InboundMessage? Read(JsonElement created, string? bot)
    {
        if (ChannelSupport.Child(created, "author") is not { } author || ChannelSupport.Text(author, "id") is not { } sender
            || (author.TryGetProperty("bot", out var isBot) && isBot.ValueKind == JsonValueKind.True)
            || ChannelSupport.Text(created, "id") is not { } id || ChannelSupport.Text(created, "channel_id") is not { } channel)
        {
            return null;
        }

        var text = ChannelSupport.Text(created, "content") ?? string.Empty;
        var mentioned = bot is not null && ChannelSupport.Items(created, "mentions").Any(mention => ChannelSupport.Text(mention, "id") == bot);
        return new InboundMessage
        {
            MessageId = id,
            ConversationKey = channel,
            SenderId = sender,
            SenderName = ChannelSupport.Text(author, "global_name") ?? ChannelSupport.Text(author, "username"),
            Text = Mention().Replace(text, string.Empty).Trim(),
            ReceivedAt = DateTimeOffset.TryParse(ChannelSupport.Text(created, "timestamp"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : TimeProvider.System.GetUtcNow(),
            IsAddressedToAssistant = ChannelSupport.Text(created, "guild_id") is null || mentioned,
        };
    }

    private async Task<string> TokenAsync(ChannelConfig config, CancellationToken cancellationToken) =>
        (await ChannelSupport.SecretsAsync(secrets, config, "botToken", cancellationToken).ConfigureAwait(false)).TryGetValue("botToken", out var token)
            ? token
            : throw new AuthenticationPortException("Discord needs the bot token.");

    private async Task<JsonElement> CallAsync(ChannelConfig config, string token, HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var client = ChannelSupport.Client(clients, Id);
        var url = $"{ChannelSupport.BaseUrl(config, "apiBaseUrl", DefaultApi)}{path}";
        var authorization = new AuthenticationHeaderValue("Bot", token);
        return await ChannelSupport.SendAsync(client, method, url, body, authorization, clock, cancellationToken, Refine).ConfigureAwait(false);
    }

    // Discord's rate limit gives its wait in the body, in seconds with a fraction.
    private static PortException? Refine(JsonElement body) =>
        ChannelSupport.RetryAfterOf(body) is { } wait ? new ThrottledPortException("Discord asks to wait.", wait) : null;

    [GeneratedRegex(@"<@!?\d+>")]
    private static partial Regex Mention();
}
