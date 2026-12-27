using System.Net.Http.Headers;
using System.Text.Json;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Channels;

/// <summary>
/// WhatsApp through the Business Cloud API (WP-8.7, FR-CH-002): the webhook's subscription check answered when its
/// verify token matches, and each notification checked against the app secret (<c>X-Hub-Signature-256</c>, HMAC-SHA256
/// of the body). Only the text of the messages sent to the channel's phone number is read; each sender is a
/// conversation, always addressed to the assistant. Answers are text messages; WhatsApp allows them only within 24 hours
/// of the person's last message, and a refusal for that reason is permanent, as no retry can change it.
/// </summary>
public sealed class WhatsAppChannel(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IChatChannel
{
    /// <summary>The id of the channel.</summary>
    public const string Id = "whatsapp";

    /// <summary>The error WhatsApp gives for a message outside the 24-hour window.</summary>
    public const string OutsideWindow = "131047";

    private const string DefaultApi = "https://graph.facebook.com/v21.0";

    private static readonly string[] _throttled = ["4", "80007", "130429", "131048", "131056"];

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "WhatsApp (Business Cloud API)",
        Transport = ChannelTransport.Webhook,
        MaximumMessageLength = 4096,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "phoneNumberId":{"type":"string","title":"Phone number id"},
              "accessToken":{"type":"string","format":"secret","title":"Access token"},
              "appSecret":{"type":"string","format":"secret","title":"App secret"},
              "verifyToken":{"type":"string","format":"secret","title":"Verify token of the webhook"},
              "apiBaseUrl":{"type":"string","title":"API address","default":"https://graph.facebook.com/v21.0"}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var values = await ChannelSupport.SecretsAsync(secrets, config, "accessToken", cancellationToken).ConfigureAwait(false);
        if (ChannelSupport.Missing(config, values, ["phoneNumberId"], ["accessToken", "appSecret", "verifyToken"]) is { Count: > 0 } missing)
        {
            return ValidationOutcome.Invalid([.. missing]);
        }

        try
        {
            using var client = ChannelSupport.Client(clients, Id);
            var url = $"{ChannelSupport.BaseUrl(config, "apiBaseUrl", DefaultApi)}/{Uri.EscapeDataString(ChannelSupport.Setting(config, "phoneNumberId")!)}?fields=display_phone_number";
            await ChannelSupport.SendAsync(client, HttpMethod.Get, url, null, new AuthenticationHeaderValue("Bearer", values["accessToken"]), clock, cancellationToken, Refine).ConfigureAwait(false);
            return ValidationOutcome.Valid;
        }
        catch (PortException failure)
        {
            return ValidationOutcome.Invalid(new ValidationIssue("accessToken", failure.Message));
        }
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) =>
        throw new PermanentPortException("WhatsApp delivers messages to the channel's webhook.");

    /// <inheritdoc />
    public async Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inbox);
        var values = await ChannelSupport.SecretsAsync(secrets, config, "accessToken", cancellationToken).ConfigureAwait(false);
        if (string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            return request.Query.TryGetValue("hub.mode", out var mode) && mode == "subscribe"
                && values.TryGetValue("verifyToken", out var verify) && ChannelSupport.SameText(verify, request.Query.GetValueOrDefault("hub.verify_token"))
                ? WebhookReply.Text(request.Query.GetValueOrDefault("hub.challenge") ?? string.Empty)
                : new WebhookReply(403);
        }

        if (!values.TryGetValue("appSecret", out var appSecret)
            || !ChannelSupport.SameText(Signature(appSecret, request.Body.Span), ChannelSupport.Header(request, "X-Hub-Signature-256")))
        {
            return WebhookReply.Unauthorized;
        }

        if (ChannelSupport.ParseBody(request.Body) is not { } body)
        {
            return new WebhookReply(400);
        }

        foreach (var message in Read(body, ChannelSupport.Setting(config, "phoneNumberId")))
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
        var values = await ChannelSupport.SecretsAsync(secrets, config, "accessToken", cancellationToken).ConfigureAwait(false);
        if (!values.TryGetValue("accessToken", out var token) || ChannelSupport.Setting(config, "phoneNumberId") is not { } phone)
        {
            throw new AuthenticationPortException("WhatsApp needs the phone number id and the access token.");
        }

        using var client = ChannelSupport.Client(clients, Id);
        var url = $"{ChannelSupport.BaseUrl(config, "apiBaseUrl", DefaultApi)}/{Uri.EscapeDataString(phone)}/messages";
        await ChannelSupport.SendAsync(client, HttpMethod.Post, url, new
        {
            messaging_product = "whatsapp",
            recipient_type = "individual",
            to = message.ConversationKey,
            type = "text",
            text = new { preview_url = false, body = message.Text },
            context = message.ReplyToMessageId is { } replied ? new { message_id = replied } : null,
        }, new AuthenticationHeaderValue("Bearer", token), clock, cancellationToken, Refine).ConfigureAwait(false);
    }

    /// <summary>WhatsApp's signature of a body: <c>sha256=</c> and the hex HMAC-SHA256 under the app secret.</summary>
    public static string Signature(string appSecret, ReadOnlySpan<byte> body) => "sha256=" + ChannelSupport.HmacHex(appSecret, body);

    /// <summary>The text messages of a notification sent to <paramref name="phoneNumberId"/>, each sender its own conversation.</summary>
    public static IEnumerable<InboundMessage> Read(JsonElement body, string? phoneNumberId)
    {
        foreach (var value in ChannelSupport.Items(body, "entry").SelectMany(entry => ChannelSupport.Items(entry, "changes")).Select(change => ChannelSupport.Child(change, "value")).OfType<JsonElement>())
        {
            if (phoneNumberId is not null && ChannelSupport.Child(value, "metadata") is { } metadata && ChannelSupport.Text(metadata, "phone_number_id") != phoneNumberId)
            {
                continue;
            }

            var names = ChannelSupport.Items(value, "contacts")
                .Select(contact => (Id: ChannelSupport.Text(contact, "wa_id"), Name: ChannelSupport.Child(contact, "profile") is { } profile ? ChannelSupport.Text(profile, "name") : null))
                .Where(contact => contact.Id is not null)
                .GroupBy(contact => contact.Id!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.Ordinal);
            foreach (var item in ChannelSupport.Items(value, "messages"))
            {
                var text = ChannelSupport.Text(item, "type") switch
                {
                    "text" => ChannelSupport.Child(item, "text") is { } content ? ChannelSupport.Text(content, "body") : null,
                    "button" => ChannelSupport.Child(item, "button") is { } button ? ChannelSupport.Text(button, "text") : null,
                    _ => null,
                };
                if (text is null || ChannelSupport.Text(item, "from") is not { } from || ChannelSupport.Text(item, "id") is not { } id)
                {
                    continue;
                }

                yield return new InboundMessage
                {
                    MessageId = id,
                    ConversationKey = from,
                    SenderId = from,
                    SenderName = names.GetValueOrDefault(from),
                    Text = text.Trim(),
                    ReceivedAt = ChannelSupport.FromUnixSeconds(ChannelSupport.Text(item, "timestamp"), TimeProvider.System),
                };
            }
        }
    }

    // WhatsApp says why in its body's error code: the 24-hour window, a rate limit, or a refused token.
    private static PortException? Refine(JsonElement body)
    {
        if (ChannelSupport.Child(body, "error") is not { } error || ChannelSupport.Text(error, "code") is not { } code)
        {
            return null;
        }

        return code switch
        {
            OutsideWindow => new PermanentPortException("WhatsApp allows an answer only within 24 hours of the person's last message (131047)."),
            "190" => new AuthenticationPortException("WhatsApp refused the access token (190)."),
            _ when _throttled.Contains(code, StringComparer.Ordinal) => new ThrottledPortException($"WhatsApp asks to wait ({code}).", ConnectorHttp.DefaultRetryAfter),
            _ => null,
        };
    }
}
