using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Plugins.Channels;

/// <summary>
/// Slack (moved from Prism-RAG; T9.6): the Events API at the channel's webhook, each request checked against the app's signing secret (<c>v0</c>
/// HMAC-SHA256 of the timestamp and body, at most five minutes old), or, made with the long-lived transport, Socket Mode over the app-level token. A
/// direct message is addressed to the app; in a channel, a message that mentions the bot is, and each top-level message starts a thread that is its
/// own conversation (<c>channel/thread</c>). Answers are posted with <c>chat.postMessage</c> into the thread, Markdown made Slack's, edited with
/// <c>chat.update</c>, and a request's buttons are link buttons of a block.
/// </summary>
public sealed partial class SlackChannel : IChatChannel
{
    /// <summary>The identifier of the Events API platform.</summary>
    public const string Id = "slack";

    /// <summary>The identifier of the Socket Mode platform.</summary>
    public const string SocketId = "slack-socket";

    private static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(5);

    private static readonly string[] Refused = ["invalid_auth", "not_authed", "account_inactive", "token_revoked", "token_expired", "missing_scope", "not_allowed_token_type"];

    private readonly GuardedHttpClientFactory _clients;
    private readonly TimeProvider _clock;

    /// <summary>The Events API platform.</summary>
    public SlackChannel(GuardedHttpClientFactory clients, TimeProvider clock)
        : this(clients, clock, ChannelTransport.Webhook)
    {
    }

    internal SlackChannel(GuardedHttpClientFactory clients, TimeProvider clock, ChannelTransport transport)
    {
        _clients = clients;
        _clock = clock;
        Descriptor = new ChannelDescriptor
        {
            Id = transport == ChannelTransport.LongLived ? SocketId : Id,
            DisplayName = transport == ChannelTransport.LongLived ? "Slack (Socket Mode)" : "Slack",
            Transport = transport,
            MaximumMessageLength = 4000,
            SupportsMarkdown = true,
            SupportsMessageEdit = true,
            SupportsButtons = true,
            ConfigSchema = JsonElement.Parse(transport == ChannelTransport.LongLived
                ? """
                  {"type":"object","properties":{
                    "botToken":{"type":"string","format":"secret","title":"Bot token (xoxb-…)"},
                    "appToken":{"type":"string","format":"secret","title":"App-level token (xapp-…) with connections:write"},
                    "apiBaseUrl":{"type":"string","title":"API address","default":"https://slack.com/api"}}}
                  """
                : """
                  {"type":"object","properties":{
                    "botToken":{"type":"string","format":"secret","title":"Bot token (xoxb-…)"},
                    "signingSecret":{"type":"string","format":"secret","title":"Signing secret"},
                    "apiBaseUrl":{"type":"string","title":"API address","default":"https://slack.com/api"}}}
                  """),
        };
    }

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; }

    private bool Socket => Descriptor.Transport == ChannelTransport.LongLived;

    /// <inheritdoc />
    public async Task<ChannelValidation> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var missing = ChannelSupport.Missing(config, [], Socket ? ["botToken", "appToken"] : ["botToken", "signingSecret"]);
        if (missing.Length > 0)
        {
            return ChannelValidation.Invalid(missing);
        }

        try
        {
            await CallAsync(config, "auth.test", new { }, ChannelSupport.RequireSecret(config, "botToken", "Slack"), cancellationToken).ConfigureAwait(false);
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
        if (!Socket)
        {
            throw new ChannelFailureException(ChannelFailureKind.Permanent, "The Slack Events API receives messages at its webhook; use Slack (Socket Mode) for a connection.");
        }

        var appToken = ChannelSupport.RequireSecret(config, "appToken", "Slack Socket Mode");
        var opened = await CallAsync(config, "apps.connections.open", new { }, appToken, cancellationToken).ConfigureAwait(false);
        var url = ChannelSupport.Text(opened, "url") ?? throw new ChannelFailureException(ChannelFailureKind.Permanent, "Slack gave no Socket Mode address.");
        var lease = await SocketLease.OpenAsync(_clients, new Uri(url), cancellationToken).ConfigureAwait(false);
        return LoopConnection.Start(
            async token =>
            {
                while (await ChannelSupport.ReceiveAsync(lease.Socket, token).ConfigureAwait(false) is { } text)
                {
                    var envelope = ChannelSupport.ParseOrEmpty(text);
                    switch (ChannelSupport.Text(envelope, "type"))
                    {
                        case "disconnect":
                            throw new ChannelFailureException(ChannelFailureKind.Transient, "Slack asked the connection to be made again.");
                        case "events_api" when ChannelSupport.Text(envelope, "envelope_id") is { } envelopeId:
                            await lease.SendAsync(new { envelope_id = envelopeId }, token).ConfigureAwait(false);
                            if (ChannelSupport.Child(envelope, "payload") is { } payload && Read(payload) is { } message)
                            {
                                await inbox.DeliverAsync(message, token).ConfigureAwait(false);
                            }

                            break;
                    }
                }

                throw new ChannelFailureException(ChannelFailureKind.Transient, "Slack closed the connection.");
            },
            lease);
    }

    /// <inheritdoc />
    public async Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inbox);
        if (Socket)
        {
            return new WebhookReply(404);
        }

        if (ChannelSupport.Secret(config, "signingSecret") is not { } signingSecret || !Verify(signingSecret, request, _clock.GetUtcNow()))
        {
            return WebhookReply.Unauthorized;
        }

        if (ChannelSupport.ParseBody(request.Body) is not { } body)
        {
            return new WebhookReply(400);
        }

        if (ChannelSupport.Text(body, "type") == "url_verification")
        {
            return WebhookReply.Text(ChannelSupport.Text(body, "challenge") ?? string.Empty);
        }

        if (Read(body) is { } message)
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
        var (channel, thread) = Split(message.ConversationKey);
        var answer = await CallAsync(config, "chat.postMessage", new { channel, thread_ts = thread, text = ToSlack(message.Text), blocks = Blocks(message), unfurl_links = false },
            ChannelSupport.RequireSecret(config, "botToken", "Slack"), cancellationToken).ConfigureAwait(false);
        return new SentMessage(message.ConversationKey, ChannelSupport.Text(answer, "ts"));
    }

    /// <inheritdoc />
    public async Task EditAsync(ChannelConfig config, SentMessage sent, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(message);
        var (channel, _) = Split(sent.ConversationKey);
        await CallAsync(config, "chat.update", new { channel, ts = sent.MessageId, text = ToSlack(message.Text), blocks = Blocks(message) },
            ChannelSupport.RequireSecret(config, "botToken", "Slack"), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string?> SenderEmailAsync(ChannelConfig config, string senderId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        try
        {
            var answer = await CallAsync(config, "users.info", new { user = senderId }, ChannelSupport.RequireSecret(config, "botToken", "Slack"), cancellationToken).ConfigureAwait(false);
            return ChannelSupport.Child(answer, "user") is { } user && ChannelSupport.Child(user, "profile") is { } profile ? ChannelSupport.Text(profile, "email") : null;
        }
        catch (ChannelFailureException)
        {
            // The app may not read addresses (users:read.email): the sender is a visitor.
            return null;
        }
    }

    /// <summary>Whether a request carries Slack's signature of its body, made at most five minutes before <paramref name="now"/>.</summary>
    public static bool Verify(string signingSecret, InboundHttpRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ChannelSupport.Header(request, "X-Slack-Request-Timestamp") is not { } stamp
            || !long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || (now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > MaximumAge)
        {
            return false;
        }

        return ChannelSupport.SameText(Signature(signingSecret, stamp, request.Body.Span), ChannelSupport.Header(request, "X-Slack-Signature"));
    }

    /// <summary>Slack's signature of a body: <c>v0=</c> and the hex HMAC-SHA256 of <c>v0:timestamp:body</c>.</summary>
    public static string Signature(string signingSecret, string timestamp, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes($"v0:{timestamp}:");
        var data = new byte[prefix.Length + body.Length];
        prefix.CopyTo(data, 0);
        body.CopyTo(data.AsSpan(prefix.Length));
        return "v0=" + ChannelSupport.HmacHex(signingSecret, data);
    }

    /// <summary>The message of an <c>event_callback</c>: a <c>message</c> or <c>app_mention</c> event a person sent, without the edits, joins and
    /// bots' messages; null for anything else.</summary>
    public static InboundMessage? Read(JsonElement body)
    {
        if (ChannelSupport.Text(body, "type") != "event_callback" || ChannelSupport.Child(body, "event") is not { } item)
        {
            return null;
        }

        var kind = ChannelSupport.Text(item, "type");
        var subtype = ChannelSupport.Text(item, "subtype");
        if (kind is not ("message" or "app_mention") || subtype is not (null or "file_share" or "thread_broadcast")
            || ChannelSupport.Text(item, "bot_id") is not null
            || ChannelSupport.Text(item, "channel") is not { } channel || ChannelSupport.Text(item, "ts") is not { } ts
            || ChannelSupport.Text(item, "user") is not { } user)
        {
            return null;
        }

        var bot = ChannelSupport.Items(body, "authorizations").Select(authorization => ChannelSupport.Text(authorization, "user_id")).FirstOrDefault(id => id is not null);
        var text = ChannelSupport.Text(item, "text") ?? string.Empty;
        var direct = ChannelSupport.Text(item, "channel_type") == "im";
        var thread = ChannelSupport.Text(item, "thread_ts");
        var mentioned = kind == "app_mention" || (bot is not null && text.Contains($"<@{bot}>", StringComparison.Ordinal));
        return new InboundMessage
        {
            MessageId = $"{channel}:{ts}",
            ConversationKey = direct && thread is null ? channel : $"{channel}/{thread ?? ts}",
            SenderId = user,
            Text = Mention().Replace(text, string.Empty).Trim(),
            ReceivedAt = ChannelSupport.FromUnixSeconds(ts, TimeProvider.System),
            IsAddressedToAssistant = direct || mentioned,
        };
    }

    /// <summary>Markdown as Slack's <c>mrkdwn</c>: bold, links and headings; code is the same.</summary>
    public static string ToSlack(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var text = Heading().Replace(markdown, "*$1*");
        text = Bold().Replace(text, "*$1*");
        return Link().Replace(text, "<$2|$1>");
    }

    // A message with buttons is a section with its text and a block of link buttons; one without is text alone.
    private static object[]? Blocks(OutboundMessage message) => message.Buttons.Count == 0
        ? null
        :
        [
            new { type = "section", text = new { type = "mrkdwn", text = ToSlack(message.Text.Length > 3000 ? message.Text[..3000] : message.Text) } },
            new { type = "actions", elements = message.Buttons.Select(button => new { type = "button", text = new { type = "plain_text", text = button.Label }, url = button.Url.ToString() }).ToArray() },
        ];

    private static (string Channel, string? Thread) Split(string key)
    {
        var slash = key.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? (key, null) : (key[..slash], key[(slash + 1)..]);
    }

    private async Task<JsonElement> CallAsync(ChannelConfig config, string method, object body, string token, CancellationToken cancellationToken)
    {
        var url = $"{ChannelSupport.BaseUrl(config, "apiBaseUrl", "https://slack.com/api")}/{method}";
        var answer = await ChannelSupport.SendAsync(_clients, HttpMethod.Post, url, body, new AuthenticationHeaderValue("Bearer", token), _clock, cancellationToken).ConfigureAwait(false);
        if (answer.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            return answer;
        }

        var error = ChannelSupport.Text(answer, "error") ?? "unknown_error";
        throw error switch
        {
            "ratelimited" => ChannelSupport.Failure(ChannelFailureKind.Throttled, "Slack asks to wait.", ChannelSupport.DefaultRetryAfter),
            _ when Refused.Contains(error, StringComparer.Ordinal) => ChannelSupport.Failure(ChannelFailureKind.Authentication, $"Slack refused the token ({error})."),
            _ => ChannelSupport.Failure(ChannelFailureKind.Permanent, $"Slack refused the call to {method} ({error})."),
        };
    }

    [GeneratedRegex(@"<@[A-Z0-9]+>")]
    private static partial Regex Mention();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex(@"\[([^\]]+)\]\((https?://[^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"^#{1,6}\s+(.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading();
}

/// <summary>Slack over Socket Mode (T9.6): the <see cref="SlackChannel"/> with a connection, held by the role <c>channels</c>, instead of a
/// webhook.</summary>
public sealed class SlackSocketChannel(GuardedHttpClientFactory clients, TimeProvider clock) : IChatChannel
{
    private readonly SlackChannel _inner = new(clients, clock, ChannelTransport.LongLived);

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

    /// <inheritdoc />
    public Task<string?> SenderEmailAsync(ChannelConfig config, string senderId, CancellationToken cancellationToken) => _inner.SenderEmailAsync(config, senderId, cancellationToken);
}
