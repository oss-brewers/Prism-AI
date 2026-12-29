using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Plugins.Channels;

/// <summary>
/// Telegram (moved from Prism-RAG; T9.6): a bot's updates at the channel's webhook, each carrying the secret token the channel derives from the bot
/// token and its own identifier (<c>X-Telegram-Bot-Api-Secret-Token</c>), or, made with the long-lived transport, fetched by long polling
/// (<c>getUpdates</c>). When the setting <c>webhookBaseUrl</c> is given, enabling the channel registers its webhook with that secret; the polling
/// platform removes any webhook instead. A private chat is addressed to the bot; in a group, a message that names the bot or answers one of its
/// messages is. A forum topic is its own conversation (<c>chat/topic</c>). Answers are plain text, edited with <c>editMessageText</c>, and a
/// request's buttons are an inline keyboard of links.
/// </summary>
public sealed class TelegramChannel : IChatChannel
{
    /// <summary>The identifier of the webhook platform.</summary>
    public const string Id = "telegram";

    /// <summary>The identifier of the polling platform.</summary>
    public const string PollingId = "telegram-polling";

    private const string DefaultApi = "https://api.telegram.org";

    private static readonly string[] MessagesOnly = ["message"];

    private static readonly ConcurrentDictionary<string, string> Usernames = new(StringComparer.Ordinal);

    private readonly GuardedHttpClientFactory _clients;
    private readonly TimeProvider _clock;

    /// <summary>The webhook platform.</summary>
    public TelegramChannel(GuardedHttpClientFactory clients, TimeProvider clock)
        : this(clients, clock, ChannelTransport.Webhook)
    {
    }

    internal TelegramChannel(GuardedHttpClientFactory clients, TimeProvider clock, ChannelTransport transport)
    {
        _clients = clients;
        _clock = clock;
        Descriptor = new ChannelDescriptor
        {
            Id = transport == ChannelTransport.LongLived ? PollingId : Id,
            DisplayName = transport == ChannelTransport.LongLived ? "Telegram (long polling)" : "Telegram",
            Transport = transport,
            MaximumMessageLength = 4096,
            SupportsMessageEdit = true,
            SupportsButtons = true,
            ConfigSchema = JsonElement.Parse(transport == ChannelTransport.LongLived
                ? """
                  {"type":"object","properties":{
                    "botToken":{"type":"string","format":"secret","title":"Bot token"},
                    "apiBaseUrl":{"type":"string","title":"API address","default":"https://api.telegram.org"}}}
                  """
                : """
                  {"type":"object","properties":{
                    "botToken":{"type":"string","format":"secret","title":"Bot token"},
                    "webhookBaseUrl":{"type":"string","title":"Public address of Prism AI Studio, to register the webhook when the channel is enabled"},
                    "apiBaseUrl":{"type":"string","title":"API address","default":"https://api.telegram.org"}}}
                  """),
        };
    }

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; }

    private bool Polling => Descriptor.Transport == ChannelTransport.LongLived;

    /// <summary>The secret token of a channel's webhook: the hex HMAC-SHA256 of the channel's identifier under the bot token.</summary>
    public static string WebhookSecret(string botToken, string channelId) => ChannelSupport.HmacHex(botToken, Encoding.UTF8.GetBytes($"prism-studio-telegram:{channelId}"));

    /// <inheritdoc />
    public async Task<ChannelValidation> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (ChannelSupport.Missing(config, [], ["botToken"]) is { Length: > 0 } missing)
        {
            return ChannelValidation.Invalid(missing);
        }

        var token = ChannelSupport.RequireSecret(config, "botToken", "Telegram");
        try
        {
            await UsernameAsync(config, token, cancellationToken).ConfigureAwait(false);
            if (Polling)
            {
                await CallAsync(config, token, "deleteWebhook", new { }, cancellationToken).ConfigureAwait(false);
            }
            else if (ChannelSupport.Setting(config, "webhookBaseUrl") is { } publicUrl)
            {
                await CallAsync(config, token, "setWebhook", new
                {
                    url = $"{publicUrl.TrimEnd('/')}/api/v1/hooks/channels/{config.ChannelId}",
                    secret_token = WebhookSecret(token, config.ChannelId),
                    allowed_updates = MessagesOnly,
                }, cancellationToken).ConfigureAwait(false);
            }

            return ChannelValidation.Valid;
        }
        catch (ChannelFailureException failure)
        {
            return ChannelValidation.Invalid(new ChannelIssue("botToken", failure.Message));
        }
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(inbox);
        if (!Polling)
        {
            throw new ChannelFailureException(ChannelFailureKind.Permanent, "The Telegram webhook platform receives updates at its webhook; use Telegram (long polling) for a connection.");
        }

        var token = ChannelSupport.RequireSecret(config, "botToken", "Telegram");
        var username = await UsernameAsync(config, token, cancellationToken).ConfigureAwait(false);
        return LoopConnection.Start(async closing =>
        {
            long offset = 0;
            while (true)
            {
                var answer = await CallAsync(config, token, "getUpdates", new { offset, timeout = 20, allowed_updates = MessagesOnly }, closing).ConfigureAwait(false);
                foreach (var update in ChannelSupport.Items(answer, "result"))
                {
                    if (update.TryGetProperty("update_id", out var id) && id.TryGetInt64(out var number))
                    {
                        offset = Math.Max(offset, number + 1);
                    }

                    if (Read(update, BotIdOf(token), username) is { } message)
                    {
                        await inbox.DeliverAsync(message, closing).ConfigureAwait(false);
                    }
                }
            }
        });
    }

    /// <inheritdoc />
    public async Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inbox);
        if (Polling)
        {
            return new WebhookReply(404);
        }

        if (ChannelSupport.Secret(config, "botToken") is not { } token
            || !ChannelSupport.SameText(WebhookSecret(token, config.ChannelId), ChannelSupport.Header(request, "X-Telegram-Bot-Api-Secret-Token")))
        {
            return WebhookReply.Unauthorized;
        }

        if (ChannelSupport.ParseBody(request.Body) is not { } update)
        {
            return new WebhookReply(400);
        }

        var username = Group(update) ? await UsernameAsync(config, token, cancellationToken).ConfigureAwait(false) : null;
        if (Read(update, BotIdOf(token), username) is { } message)
        {
            await inbox.DeliverAsync(message, cancellationToken).ConfigureAwait(false);
        }

        return WebhookReply.Accepted;
    }

    /// <inheritdoc />
    public async Task<SentMessage> SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);
        var token = ChannelSupport.RequireSecret(config, "botToken", "Telegram");
        var (chat, topic) = Split(message.ConversationKey);
        var answer = await CallAsync(config, token, "sendMessage", new
        {
            chat_id = chat,
            message_thread_id = topic,
            text = message.Text,
            link_preview_options = new { is_disabled = true },
            reply_parameters = message.ReplyToMessageId is { } replied && ReplyId(replied) is { } id ? new { message_id = id, allow_sending_without_reply = true } : null,
            reply_markup = Keyboard(message),
        }, cancellationToken).ConfigureAwait(false);
        return new SentMessage(message.ConversationKey, ChannelSupport.Child(answer, "result") is { } result ? ChannelSupport.Text(result, "message_id") : null);
    }

    /// <inheritdoc />
    public async Task EditAsync(ChannelConfig config, SentMessage sent, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(message);
        var token = ChannelSupport.RequireSecret(config, "botToken", "Telegram");
        var (chat, _) = Split(sent.ConversationKey);
        await CallAsync(config, token, "editMessageText", new
        {
            chat_id = chat,
            message_id = long.Parse(sent.MessageId ?? "0", CultureInfo.InvariantCulture),
            text = message.Text,
            link_preview_options = new { is_disabled = true },
            reply_markup = Keyboard(message),
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The message of an update: a person's text (or a caption) in a chat; null for anything else. A private chat is addressed to the bot;
    /// in a group, a message that names <c>@username</c> or answers the bot's message is.</summary>
    public static InboundMessage? Read(JsonElement update, string? botId, string? username)
    {
        if (ChannelSupport.Child(update, "message") is not { } item
            || ChannelSupport.Child(item, "chat") is not { } chat || ChannelSupport.Text(chat, "id") is not { } chatId
            || ChannelSupport.Child(item, "from") is not { } from || ChannelSupport.Text(from, "id") is not { } sender
            || (from.TryGetProperty("is_bot", out var isBot) && isBot.ValueKind == JsonValueKind.True)
            || (ChannelSupport.Text(item, "text") ?? ChannelSupport.Text(item, "caption")) is not { } text
            || ChannelSupport.Text(item, "message_id") is not { } messageId)
        {
            return null;
        }

        var mention = username is null ? null : $"@{username}";
        var answersBot = ChannelSupport.Child(item, "reply_to_message") is { } replied && ChannelSupport.Child(replied, "from") is { } author
            && botId is not null && ChannelSupport.Text(author, "id") == botId;
        var named = mention is not null && text.Contains(mention, StringComparison.OrdinalIgnoreCase);
        var topic = item.TryGetProperty("is_topic_message", out var isTopic) && isTopic.ValueKind == JsonValueKind.True ? ChannelSupport.Text(item, "message_thread_id") : null;
        return new InboundMessage
        {
            MessageId = $"{chatId}:{messageId}",
            ConversationKey = topic is null ? chatId : $"{chatId}/{topic}",
            SenderId = sender,
            SenderName = ChannelSupport.Text(from, "first_name"),
            Text = (named ? text.Replace(mention!, string.Empty, StringComparison.OrdinalIgnoreCase) : text).Trim(),
            ReceivedAt = ChannelSupport.FromUnixSeconds(ChannelSupport.Text(item, "date"), TimeProvider.System),
            IsAddressedToAssistant = ChannelSupport.Text(chat, "type") == "private" || named || answersBot,
        };
    }

    private static (string Chat, long? Topic) Split(string key)
    {
        var slash = key.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? (key, null) : (key[..slash], long.Parse(key[(slash + 1)..], CultureInfo.InvariantCulture));
    }

    // The message identifier of a platform's message identifier "chat:message".
    private static long? ReplyId(string messageId) =>
        long.TryParse(messageId[(messageId.LastIndexOf(':') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    private static object? Keyboard(OutboundMessage message) =>
        message.Buttons.Count == 0 ? null : new { inline_keyboard = new[] { message.Buttons.Select(button => new { text = button.Label, url = button.Url.ToString() }).ToArray() } };

    private static bool Group(JsonElement update) =>
        ChannelSupport.Child(update, "message") is { } item && ChannelSupport.Child(item, "chat") is { } chat && ChannelSupport.Text(chat, "type") != "private";

    private static string? BotIdOf(string token) => token.Split(':', 2)[0] is { Length: > 0 } id ? id : null;

    private async Task<string?> UsernameAsync(ChannelConfig config, string token, CancellationToken cancellationToken)
    {
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        if (Usernames.TryGetValue(key, out var known))
        {
            return known;
        }

        var me = await CallAsync(config, token, "getMe", new { }, cancellationToken).ConfigureAwait(false);
        var username = ChannelSupport.Child(me, "result") is { } result ? ChannelSupport.Text(result, "username") : null;
        if (username is not null)
        {
            Usernames[key] = username;
        }

        return username;
    }

    private async Task<JsonElement> CallAsync(ChannelConfig config, string token, string method, object body, CancellationToken cancellationToken)
    {
        var url = $"{ChannelSupport.BaseUrl(config, "apiBaseUrl", DefaultApi)}/bot{token}/{method}";
        var answer = await ChannelSupport.SendAsync(_clients, HttpMethod.Post, url, body, null, _clock, cancellationToken, Refine).ConfigureAwait(false);
        return answer.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
            ? answer
            : throw ChannelSupport.Failure(ChannelFailureKind.Permanent, $"Telegram refused {method}: {ChannelSupport.Text(answer, "description") ?? "no reason given"}.");
    }

    // Telegram says why in its body; a bot that was blocked or removed cannot be answered, which no retry changes.
    private static ChannelFailureException? Refine(JsonElement body) =>
        ChannelSupport.Text(body, "error_code") switch
        {
            "429" => ChannelSupport.Failure(ChannelFailureKind.Throttled, "Telegram asks to wait.", ChannelSupport.RetryAfterOf(body) ?? ChannelSupport.DefaultRetryAfter),
            "401" or "404" => ChannelSupport.Failure(ChannelFailureKind.Authentication, "Telegram refused the bot token."),
            "403" => ChannelSupport.Failure(ChannelFailureKind.Permanent, $"Telegram refused the message: {ChannelSupport.Text(body, "description")}."),
            _ => null,
        };
}

/// <summary>Telegram by long polling (T9.6): the <see cref="TelegramChannel"/> with <c>getUpdates</c>, held by the role <c>channels</c>, instead of
/// a webhook.</summary>
public sealed class TelegramPollingChannel(GuardedHttpClientFactory clients, TimeProvider clock) : IChatChannel
{
    private readonly TelegramChannel _inner = new(clients, clock, ChannelTransport.LongLived);

    /// <inheritdoc />
    public ChannelDescriptor Descriptor => _inner.Descriptor;

    /// <inheritdoc />
    public Task<ChannelValidation> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken) => _inner.ValidateAsync(config, cancellationToken);

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => _inner.ConnectAsync(config, inbox, cancellationToken);

    /// <inheritdoc />
    public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) =>
        _inner.HandleWebhookAsync(config, request, inbox, cancellationToken);

    /// <inheritdoc />
    public Task<SentMessage> SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken) => _inner.SendAsync(config, message, cancellationToken);

    /// <inheritdoc />
    public Task EditAsync(ChannelConfig config, SentMessage sent, OutboundMessage message, CancellationToken cancellationToken) =>
        _inner.EditAsync(config, sent, message, cancellationToken);
}
