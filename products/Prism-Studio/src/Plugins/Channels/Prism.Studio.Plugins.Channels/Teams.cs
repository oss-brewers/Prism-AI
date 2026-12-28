using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Plugins.Channels;

/// <summary>
/// Microsoft Teams through the Bot Framework (moved from Prism-RAG; T9.6): the bot's messaging endpoint is the channel's webhook, and each activity
/// carries a token the channel verifies: signed with RS256 by a key the Bot Framework publishes (its OpenID metadata), issued by
/// <c>https://api.botframework.com</c> to the bot's app id, in date, and naming the same service address as the activity. A personal chat is
/// addressed to the bot; in a group chat or a channel, an activity that mentions it is. A conversation id, which includes the thread in a channel, is
/// the conversation. Answers are posted to the service address of the settings with a token of the bot's app, updated in place, and a request's
/// buttons are a hero card's links.
/// </summary>
public sealed partial class TeamsChannel(GuardedHttpClientFactory clients, TimeProvider clock) : IChatChannel
{
    /// <summary>The identifier of the platform.</summary>
    public const string Id = "teams";

    /// <summary>The issuer of the Bot Framework's tokens.</summary>
    public const string Issuer = "https://api.botframework.com";

    private const string DefaultMetadata = "https://login.botframework.com/v1/.well-known/openidconfiguration";
    private const string DefaultServiceUrl = "https://smba.trafficmanager.net/teams/";

    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Fetched, IReadOnlyDictionary<string, RSAParameters> Keys)> SigningKeys = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> Tokens = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Microsoft Teams",
        Transport = ChannelTransport.Webhook,
        MaximumMessageLength = 4000,
        SupportsMarkdown = true,
        SupportsMessageEdit = true,
        SupportsButtons = true,
        ConfigSchema = JsonElement.Parse("""
            {"type":"object","properties":{
              "appId":{"type":"string","title":"App id of the bot"},
              "appPassword":{"type":"string","format":"secret","title":"Client secret of the bot's app"},
              "tenantId":{"type":"string","title":"Tenant of a single-tenant bot","default":"botframework.com"},
              "serviceUrl":{"type":"string","title":"Service address answers are posted to","default":"https://smba.trafficmanager.net/teams/"},
              "openIdMetadataUrl":{"type":"string","title":"Bot Framework OpenID metadata","default":"https://login.botframework.com/v1/.well-known/openidconfiguration"},
              "tokenUrl":{"type":"string","title":"Token address (by default the tenant's)"}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ChannelValidation> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (ChannelSupport.Missing(config, ["appId"], ["appPassword"]) is { Length: > 0 } missing)
        {
            return ChannelValidation.Invalid(missing);
        }

        try
        {
            await AccessTokenAsync(config, fresh: true, cancellationToken).ConfigureAwait(false);
            return ChannelValidation.Valid;
        }
        catch (ChannelFailureException failure)
        {
            return ChannelValidation.Invalid(new ChannelIssue("appPassword", failure.Message));
        }
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) =>
        throw new ChannelFailureException(ChannelFailureKind.Permanent, "Teams delivers activities to the bot's messaging endpoint, the channel's webhook.");

    /// <inheritdoc />
    public async Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inbox);
        if (ChannelSupport.Setting(config, "appId") is not { } appId || ChannelSupport.Header(request, "Authorization") is not { } authorization
            || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || ChannelSupport.ParseBody(request.Body) is not { } activity)
        {
            return WebhookReply.Unauthorized;
        }

        var token = authorization["Bearer ".Length..].Trim();
        if (JwtHeaderKid(token) is not { } kid || await KeyAsync(config, kid, cancellationToken).ConfigureAwait(false) is not { } key
            || Verify(token, key, appId, clock.GetUtcNow()) is not { } claims
            || (ChannelSupport.Text(claims, "serviceurl") is { } serviceUrl && !string.Equals(serviceUrl.TrimEnd('/'), ChannelSupport.Text(activity, "serviceUrl")?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
        {
            return WebhookReply.Unauthorized;
        }

        if (Read(activity) is { } message)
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
        var answer = await CallAsync(config, HttpMethod.Post, $"/v3/conversations/{Uri.EscapeDataString(message.ConversationKey)}/activities", Activity(message), cancellationToken)
            .ConfigureAwait(false);
        return new SentMessage(message.ConversationKey, ChannelSupport.Text(answer, "id"));
    }

    /// <inheritdoc />
    public async Task EditAsync(ChannelConfig config, SentMessage sent, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(message);
        await CallAsync(config, HttpMethod.Put, $"/v3/conversations/{Uri.EscapeDataString(sent.ConversationKey)}/activities/{Uri.EscapeDataString(sent.MessageId ?? string.Empty)}",
            Activity(message), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The message of an activity: a <c>message</c> a person sent; null for anything else. A personal chat is addressed to the bot;
    /// elsewhere, an activity whose mentions name the bot (its recipient) is, the mention left out of the text.</summary>
    public static InboundMessage? Read(JsonElement activity)
    {
        if (ChannelSupport.Text(activity, "type") != "message" || ChannelSupport.Text(activity, "id") is not { } id
            || ChannelSupport.Child(activity, "conversation") is not { } conversation || ChannelSupport.Text(conversation, "id") is not { } key
            || ChannelSupport.Child(activity, "from") is not { } from || ChannelSupport.Text(from, "id") is not { } sender)
        {
            return null;
        }

        var bot = ChannelSupport.Child(activity, "recipient") is { } recipient ? ChannelSupport.Text(recipient, "id") : null;
        var personal = ChannelSupport.Text(conversation, "conversationType") is null or "personal";
        var mentioned = bot is not null && ChannelSupport.Items(activity, "entities").Any(entity =>
            ChannelSupport.Text(entity, "type") == "mention" && ChannelSupport.Child(entity, "mentioned") is { } named && ChannelSupport.Text(named, "id") == bot);
        return new InboundMessage
        {
            MessageId = id,
            ConversationKey = key,
            SenderId = sender,
            SenderName = ChannelSupport.Text(from, "name"),
            Text = Mention().Replace(ChannelSupport.Text(activity, "text") ?? string.Empty, string.Empty).Trim(),
            ReceivedAt = DateTimeOffset.TryParse(ChannelSupport.Text(activity, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : TimeProvider.System.GetUtcNow(),
            IsAddressedToAssistant = personal || mentioned,
        };
    }

    /// <summary>The claims of a token when it is an RS256 token signed by <paramref name="key"/>, issued by the Bot Framework to
    /// <paramref name="appId"/>, and in date at <paramref name="now"/> (five minutes' skew); null otherwise.</summary>
    public static JsonElement? Verify(string token, RSAParameters key, string appId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(token);
        var parts = token.Split('.');
        if (parts.Length != 3 || Decode(parts[0]) is not { } header || ChannelSupport.Text(header, "alg") != "RS256" || Decode(parts[1]) is not { } claims)
        {
            return null;
        }

        byte[] signature;
        try
        {
            signature = Base64Url.DecodeFromChars(parts[2]);
        }
        catch (FormatException)
        {
            return null;
        }

        using var rsa = RSA.Create(key);
        if (!rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
        {
            return null;
        }

        var audience = ChannelSupport.Child(claims, "aud") is { ValueKind: JsonValueKind.Array } many
            ? many.EnumerateArray().Any(item => item.GetString() == appId)
            : ChannelSupport.Text(claims, "aud") == appId;
        var expires = claims.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var expSeconds) ? DateTimeOffset.FromUnixTimeSeconds(expSeconds) : (DateTimeOffset?)null;
        var notBefore = claims.TryGetProperty("nbf", out var nbf) && nbf.TryGetInt64(out var nbfSeconds) ? DateTimeOffset.FromUnixTimeSeconds(nbfSeconds) : DateTimeOffset.MinValue;
        return ChannelSupport.Text(claims, "iss") == Issuer && audience && expires is { } until && until + Skew > now && notBefore - Skew <= now ? claims : null;
    }

    private static object Activity(OutboundMessage message) => new
    {
        type = "message",
        text = message.Text,
        textFormat = "markdown",
        replyToId = message.ReplyToMessageId,
        attachments = message.Buttons.Count == 0
            ? null
            : new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.hero",
                    content = new { buttons = message.Buttons.Select(button => new { type = "openUrl", title = button.Label, value = button.Url.ToString() }).ToArray() },
                },
            },
    };

    private static string? JwtHeaderKid(string token) =>
        token.Split('.') is { Length: 3 } parts && Decode(parts[0]) is { } header ? ChannelSupport.Text(header, "kid") : null;

    private static JsonElement? Decode(string part)
    {
        try
        {
            return ChannelSupport.ParseBody(Base64Url.DecodeFromChars(part));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<JsonElement> CallAsync(ChannelConfig config, HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        var token = await AccessTokenAsync(config, fresh: false, cancellationToken).ConfigureAwait(false);
        var service = ChannelSupport.BaseUrl(config, "serviceUrl", DefaultServiceUrl);
        return await ChannelSupport.SendAsync(clients, method, $"{service}{path}", body, new AuthenticationHeaderValue("Bearer", token), clock, cancellationToken).ConfigureAwait(false);
    }

    // The Bot Framework's signing keys, from its OpenID metadata, kept for a day; an unknown key id fetches them again at most every five minutes, so
    // that a rotated key is found and a forged id cannot make every request fetch them.
    private async Task<RSAParameters?> KeyAsync(ChannelConfig config, string kid, CancellationToken cancellationToken)
    {
        var metadata = ChannelSupport.Setting(config, "openIdMetadataUrl") ?? DefaultMetadata;
        var now = clock.GetUtcNow();
        if (SigningKeys.TryGetValue(metadata, out var known) && (known.Keys.ContainsKey(kid) ? now - known.Fetched < TimeSpan.FromDays(1) : now - known.Fetched < TimeSpan.FromMinutes(5)))
        {
            return known.Keys.TryGetValue(kid, out var key) ? key : null;
        }

        try
        {
            var document = await ChannelSupport.SendAsync(clients, HttpMethod.Get, metadata, null, null, clock, cancellationToken).ConfigureAwait(false);
            var jwks = ChannelSupport.Text(document, "jwks_uri") ?? throw new ChannelFailureException(ChannelFailureKind.Permanent, "The Bot Framework's metadata names no keys.");
            var set = await ChannelSupport.SendAsync(clients, HttpMethod.Get, jwks, null, null, clock, cancellationToken).ConfigureAwait(false);
            var keys = ChannelSupport.Items(set, "keys")
                .Where(item => ChannelSupport.Text(item, "kty") == "RSA" && ChannelSupport.Text(item, "kid") is not null && ChannelSupport.Text(item, "n") is not null && ChannelSupport.Text(item, "e") is not null)
                .GroupBy(item => ChannelSupport.Text(item, "kid")!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => new RSAParameters
                {
                    Modulus = Base64Url.DecodeFromChars(ChannelSupport.Text(group.First(), "n")!),
                    Exponent = Base64Url.DecodeFromChars(ChannelSupport.Text(group.First(), "e")!),
                }, StringComparer.Ordinal);
            SigningKeys[metadata] = (now, keys);
            return keys.TryGetValue(kid, out var found) ? found : null;
        }
        catch (ChannelFailureException)
        {
            return null;
        }
    }

    private async Task<string> AccessTokenAsync(ChannelConfig config, bool fresh, CancellationToken cancellationToken)
    {
        var appId = ChannelSupport.Setting(config, "appId") ?? throw new ChannelFailureException(ChannelFailureKind.Authentication, "Teams needs the bot's app id.");
        var password = ChannelSupport.RequireSecret(config, "appPassword", "Teams");
        var tokenUrl = ChannelSupport.Setting(config, "tokenUrl")
            ?? $"https://login.microsoftonline.com/{Uri.EscapeDataString(ChannelSupport.Setting(config, "tenantId") ?? "botframework.com")}/oauth2/v2.0/token";
        var cacheKey = $"{tokenUrl}|{appId}|{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(password)))}";
        var now = clock.GetUtcNow();
        if (!fresh && Tokens.TryGetValue(cacheKey, out var cached) && cached.Expires > now)
        {
            return cached.Token;
        }

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = appId,
            ["client_secret"] = password,
            ["scope"] = "https://api.botframework.com/.default",
        };
        var answer = await ChannelSupport.SendAsync(clients, HttpMethod.Post, tokenUrl, form, null, clock, cancellationToken, body =>
            ChannelSupport.Text(body, "error") is { } error ? ChannelSupport.Failure(ChannelFailureKind.Authentication, $"Microsoft Entra ID refused the bot's app ({error}).") : null).ConfigureAwait(false);
        var token = ChannelSupport.Text(answer, "access_token") ?? throw new ChannelFailureException(ChannelFailureKind.Authentication, "Microsoft Entra ID gave no token.");
        var lifetime = answer.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(30);
        Tokens[cacheKey] = (token, now + lifetime - TimeSpan.FromMinutes(5));
        return token;
    }

    [GeneratedRegex(@"<at>[^<]*</at>")]
    private static partial Regex Mention();
}
