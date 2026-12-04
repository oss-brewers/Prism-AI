using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Channels;

/// <summary>
/// Telegram (WP-8.7, FR-CH-002): a bot's updates at the channel's webhook, each carrying the secret token the channel
/// derives from the bot token and its own id (<c>X-Telegram-Bot-Api-Secret-Token</c>), or, made with the long-lived
/// transport, fetched by long polling (<c>getUpdates</c>). When the setting <c>webhookBaseUrl</c> is given, enabling the
/// channel registers its webhook with that secret; the polling channel removes any webhook instead. A private chat is
/// addressed to the bot; in a group, a message that names the bot or answers one of its messages is. A forum topic is
/// its own conversation (<c>chat/topic</c>). Answers are sent as plain text.
/// </summary>
public sealed class TelegramChannel : IChatChannel
{
    /// <summary>The id of the webhook channel.</summary>
    public const string Id = "telegram";

    /// <summary>The id of the polling channel.</summary>
    public const string PollingId = "telegram-polling";

    private const string DefaultApi = "https://api.telegram.org";

    private static readonly string[] _messagesOnly = ["message"];

    private static readonly ConcurrentDictionary<string, string> _usernames = new(StringComparer.Ordinal);

    private readonly IGuardedHttpClientFactory _clients;
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _clock;

    /// <summary>The webhook channel.</summary>
    public TelegramChannel(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock)
        : this(clients, secrets, clock, ChannelTransport.Webhook)
    {
    }

    internal TelegramChannel(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock, ChannelTransport transport)
    {
        _clients = clients;
        _secrets = secrets;
        _clock = clock;
        Descriptor = new()
        {
            Id = transport == ChannelTransport.LongLived ? PollingId : Id,
            DisplayName = transport == ChannelTransport.LongLived ? "Telegram (long polling)" : "Telegram",
            Transport = transport,
            MaximumMessageLength = 4096,
            ConfigSchema = JsonSchemaDocument.Parse(transport == ChannelTransport.LongLived
                ? """
                  {"type":"object","properties":{
                    "botToken":{"type":"string","format":"secret","title":"Bot token"},
                    "apiBaseUrl":{"type":"string","title":"API address","default":"https://api.telegram.org"}}}
                  """
                : """
                  {"type":"object","properties":{
                    "botToken":{"type":"string","format":"secret","title":"Bot token"},
                    "webhookBaseUrl":{"type":"string","title":"Public address of Prism-RAG, to register the webhook when the channel is enabled"},
                    "apiBaseUrl":{"type":"string","title":"API address","default":"https://api.telegram.org"}}}
                  """),
        };
    }

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; }

    private bool Polling => Descriptor.Transport == ChannelTransport.LongLived;

    /// <summary>The secret token of a channel's webhook: the hex HMAC-SHA256 of the channel's id under the bot token.</summary>
    public static string WebhookSecret(string botToken, string channelId) => ChannelSupport.HmacHex(botToken, Encoding.UTF8.GetBytes($"prismrag-telegram:{channelId}"));

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var values = await ChannelSupport.SecretsAsync(_secrets, config, "botToken", cancellationToken).ConfigureAwait(false);
        if (ChannelSupport.Missing(config, values, [], ["botToken"]) is { Count: > 0 } missing)
        {
            return ValidationOutcome.Invalid([.. missing]);
        }

        var token = values["botToken"];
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
                    allowed_updates = _messagesOnly,
                }, cancellationToken).ConfigureAwait(false);
            }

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
        if (!Polling)
        {
            throw new PermanentPortException("The Telegram webhook channel receives updates at its webhook; use Telegram (long polling) for a connection.");
        }

        var values = await ChannelSupport.SecretsAsync(_secrets, config, "botToken", cancellationToken).ConfigureAwait(false);
        if (!values.TryGetValue("botToken", out var token))
        {
            throw new AuthenticationPortException("Telegram needs the bot token.");
        }

        var username = await UsernameAsync(config, token, cancellationToken).ConfigureAwait(false);
        return LoopConnection.Start(async closing =>
        {
            long offset = 0;
            while (true)
            {
                var answer = await CallAsync(config, token, "getUpdates", new { offset, timeout = 20, allowed_updates = _messagesOnly }, closing).ConfigureAwait(false);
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
        var values = await ChannelSupport.SecretsAsync(_secrets, config, "botToken", cancellationToken).ConfigureAwait(false);
        if (Polling || !values.TryGetValue("botToken", out var token)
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
    public async Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);
        var values = await ChannelSupport.SecretsAsync(_secrets, config, "botToken", cancellationToken).ConfigureAwait(false);
        if (!values.TryGetValue("botToken", out var token))
        {
            throw new AuthenticationPortException("Telegram needs the bot token.");
        }

        var slash = message.ConversationKey.IndexOf('/', StringComparison.Ordinal);
        var chat = slash < 0 ? message.ConversationKey : message.ConversationKey[..slash];
        long? topic = slash < 0 ? null : long.Parse(message.ConversationKey[(slash + 1)..], CultureInfo.InvariantCulture);
        await CallAsync(config, token, "sendMessage", new { chat_id = chat, message_thread_id = topic, text = message.Text, link_preview_options = new { is_disabled = true } }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The message of an update: a person's text (or a caption) in a chat; null for anything else. A private chat is
    /// addressed to the bot; in a group, a message that names <c>@username</c> or answers the bot's message is.
    /// </summary>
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

    private static bool Group(JsonElement update) =>
        ChannelSupport.Child(update, "message") is { } item && ChannelSupport.Child(item, "chat") is { } chat && ChannelSupport.Text(chat, "type") != "private";

    private static string? BotIdOf(string token) => token.Split(':', 2)[0] is { Length: > 0 } id ? id : null;

    private async Task<string?> UsernameAsync(ChannelConfig config, string token, CancellationToken cancellationToken)
    {
        var key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        if (_usernames.TryGetValue(key, out var known))
        {
            return known;
        }

        var me = await CallAsync(config, token, "getMe", new { }, cancellationToken).ConfigureAwait(false);
        var username = ChannelSupport.Child(me, "result") is { } result ? ChannelSupport.Text(result, "username") : null;
        if (username is not null)
        {
            _usernames[key] = username;
        }

        return username;
    }

    private async Task<JsonElement> CallAsync(ChannelConfig config, string token, string method, object body, CancellationToken cancellationToken)
    {
        using var client = ChannelSupport.Client(_clients, Descriptor.Id);
        var url = $"{ChannelSupport.BaseUrl(config, "apiBaseUrl", DefaultApi)}/bot{token}/{method}";
        var answer = await ChannelSupport.SendAsync(client, HttpMethod.Post, url, body, null, _clock, cancellationToken, Refine).ConfigureAwait(false);
        return answer.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
            ? answer
            : throw new PermanentPortException($"Telegram refused {method}: {ChannelSupport.Text(answer, "description") ?? "no reason given"}.");
    }

    // Telegram says why in its body; a bot that was blocked or removed cannot be answered, which no retry changes.
    private static PortException? Refine(JsonElement body) =>
        ChannelSupport.Text(body, "error_code") switch
        {
            "429" => new ThrottledPortException("Telegram asks to wait.", ChannelSupport.RetryAfterOf(body) ?? ConnectorHttp.DefaultRetryAfter),
            "401" or "404" => new AuthenticationPortException("Telegram refused the bot token."),
            "403" => new PermanentPortException($"Telegram refused the message: {ChannelSupport.Text(body, "description")}."),
            _ => null,
        };
}

/// <summary>Telegram by long polling (WP-8.7): the <see cref="TelegramChannel"/> with <c>getUpdates</c> instead of a webhook.</summary>
public sealed class TelegramPollingChannel(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IChatChannel
{
    private readonly TelegramChannel _inner = new(clients, secrets, clock, ChannelTransport.LongLived);

    /// <inheritdoc />
    public ChannelDescriptor Descriptor => _inner.Descriptor;

    /// <inheritdoc />
    public Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken) => _inner.ValidateAsync(config, cancellationToken);

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => _inner.ConnectAsync(config, inbox, cancellationToken);

    /// <inheritdoc />
    public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) =>
        Task.FromResult(new WebhookReply(404));

    /// <inheritdoc />
    public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken) => _inner.SendAsync(config, message, cancellationToken);
}
