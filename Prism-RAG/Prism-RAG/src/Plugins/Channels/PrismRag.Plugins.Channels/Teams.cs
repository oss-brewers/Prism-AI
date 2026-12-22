using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Channels;

/// <summary>
/// Microsoft Teams through the Bot Framework (WP-8.7, FR-CH-002): the bot's messaging endpoint is the channel's webhook,
/// and each activity carries a token the channel verifies: signed with RS256 by a key the Bot Framework publishes (its
/// OpenID metadata), issued by <c>https://api.botframework.com</c> to the bot's app id, in date, and naming the same
/// service address as the activity. A personal chat is addressed to the bot; in a group chat or a channel, an activity
/// that mentions it is. A conversation id, which includes the thread in a channel, is the conversation. Answers are
/// posted to the service address of the settings (by default the global one) with a token of the bot's app.
/// </summary>
public sealed partial class TeamsChannel(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IChatChannel
{
    /// <summary>The id of the channel.</summary>
    public const string Id = "teams";

    /// <summary>The issuer of the Bot Framework's tokens.</summary>
    public const string Issuer = "https://api.botframework.com";

    private const string DefaultMetadata = "https://login.botframework.com/v1/.well-known/openidconfiguration";
    private const string DefaultServiceUrl = "https://smba.trafficmanager.net/teams/";

    private static readonly TimeSpan _skew = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Fetched, IReadOnlyDictionary<string, RSAParameters> Keys)> _signingKeys = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Microsoft Teams",
        Transport = ChannelTransport.Webhook,
        MaximumMessageLength = 4000,
        SupportsMarkdown = true,
        ConfigSchema = JsonSchemaDocument.Parse("""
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
    public async Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var values = await ChannelSupport.SecretsAsync(secrets, config, "appPassword", cancellationToken).ConfigureAwait(false);
        if (ChannelSupport.Missing(config, values, ["appId"], ["appPassword"]) is { Count: > 0 } missing)
        {
            return ValidationOutcome.Invalid([.. missing]);
        }

        try
        {
            await AccessTokenAsync(config, values["appPassword"], fresh: true, cancellationToken).ConfigureAwait(false);
            return ValidationOutcome.Valid;
        }
        catch (PortException failure)
        {
            return ValidationOutcome.Invalid(new ValidationIssue("appPassword", failure.Message));
        }
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) =>
        throw new PermanentPortException("Teams delivers activities to the bot's messaging endpoint, the channel's webhook.");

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
    public async Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);
        var values = await ChannelSupport.SecretsAsync(secrets, config, "appPassword", cancellationToken).ConfigureAwait(false);
        if (!values.TryGetValue("appPassword", out var password))
        {
            throw new AuthenticationPortException("Teams needs the client secret of the bot's app.");
        }

        var token = await AccessTokenAsync(config, password, fresh: false, cancellationToken).ConfigureAwait(false);
        var service = ChannelSupport.BaseUrl(config, "serviceUrl", DefaultServiceUrl);
        using var client = ChannelSupport.Client(clients, Id);
        await ChannelSupport.SendAsync(client, HttpMethod.Post, $"{service}/v3/conversations/{Uri.EscapeDataString(message.ConversationKey)}/activities", new
        {
            type = "message",
            text = message.Text,
            textFormat = "markdown",
            replyToId = message.ReplyToMessageId,
        }, new AuthenticationHeaderValue("Bearer", token), clock, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The message of an activity: a <c>message</c> a person sent; null for anything else. A personal chat is addressed
    /// to the bot; elsewhere, an activity whose mentions name the bot (its recipient) is, the mention left out of the text.
    /// </summary>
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
            ReceivedAt = DateTimeOffset.TryParse(ChannelSupport.Text(activity, "timestamp"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : TimeProvider.System.GetUtcNow(),
            IsAddressedToAssistant = personal || mentioned,
        };
    }

    /// <summary>
    /// The claims of a token when it is an RS256 token signed by <paramref name="key"/>, issued by the Bot Framework to
    /// <paramref name="appId"/>, and in date at <paramref name="now"/> (five minutes' skew); null otherwise.
    /// </summary>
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
        return ChannelSupport.Text(claims, "iss") == Issuer && audience && expires is { } until && until + _skew > now && notBefore - _skew <= now ? claims : null;
    }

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

    // The Bot Framework's signing keys, from its OpenID metadata, kept for a day; an unknown key id fetches them again
    // at most every five minutes, so that a rotated key is found and a forged id cannot make every request fetch them.
    private async Task<RSAParameters?> KeyAsync(ChannelConfig config, string kid, CancellationToken cancellationToken)
    {
        var metadata = ChannelSupport.Setting(config, "openIdMetadataUrl") ?? DefaultMetadata;
        var now = clock.GetUtcNow();
        if (_signingKeys.TryGetValue(metadata, out var known) && (known.Keys.ContainsKey(kid) ? now - known.Fetched < TimeSpan.FromDays(1) : now - known.Fetched < TimeSpan.FromMinutes(5)))
        {
            return known.Keys.TryGetValue(kid, out var key) ? key : null;
        }

        try
        {
            using var client = ChannelSupport.Client(clients, Id);
            var document = await ChannelSupport.SendAsync(client, HttpMethod.Get, metadata, null, null, clock, cancellationToken).ConfigureAwait(false);
            var jwks = ChannelSupport.Text(document, "jwks_uri") ?? throw new PermanentPortException("The Bot Framework's metadata names no keys.");
            var set = await ChannelSupport.SendAsync(client, HttpMethod.Get, jwks, null, null, clock, cancellationToken).ConfigureAwait(false);
            var keys = ChannelSupport.Items(set, "keys")
                .Where(item => ChannelSupport.Text(item, "kty") == "RSA" && ChannelSupport.Text(item, "kid") is not null && ChannelSupport.Text(item, "n") is not null && ChannelSupport.Text(item, "e") is not null)
                .GroupBy(item => ChannelSupport.Text(item, "kid")!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => new RSAParameters
                {
                    Modulus = Base64Url.DecodeFromChars(ChannelSupport.Text(group.First(), "n")!),
                    Exponent = Base64Url.DecodeFromChars(ChannelSupport.Text(group.First(), "e")!),
                }, StringComparer.Ordinal);
            _signingKeys[metadata] = (now, keys);
            return keys.TryGetValue(kid, out var found) ? found : null;
        }
        catch (PortException)
        {
            return null;
        }
    }

    private async Task<string> AccessTokenAsync(ChannelConfig config, string password, bool fresh, CancellationToken cancellationToken)
    {
        var appId = ChannelSupport.Setting(config, "appId") ?? throw new AuthenticationPortException("Teams needs the bot's app id.");
        var tokenUrl = ChannelSupport.Setting(config, "tokenUrl")
            ?? $"https://login.microsoftonline.com/{Uri.EscapeDataString(ChannelSupport.Setting(config, "tenantId") ?? "botframework.com")}/oauth2/v2.0/token";
        var cacheKey = $"{tokenUrl}|{appId}|{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(password)))}";
        var now = clock.GetUtcNow();
        if (!fresh && _tokens.TryGetValue(cacheKey, out var cached) && cached.Expires > now)
        {
            return cached.Token;
        }

        using var client = ChannelSupport.Client(clients, Id);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = appId,
            ["client_secret"] = password,
            ["scope"] = "https://api.botframework.com/.default",
        };
        var answer = await ChannelSupport.SendAsync(client, HttpMethod.Post, tokenUrl, form, null, clock, cancellationToken, body =>
            ChannelSupport.Text(body, "error") is { } error ? new AuthenticationPortException($"Microsoft Entra ID refused the bot's app ({error}).") : null).ConfigureAwait(false);
        var token = ChannelSupport.Text(answer, "access_token") ?? throw new AuthenticationPortException("Microsoft Entra ID gave no token.");
        var lifetime = answer.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(30);
        _tokens[cacheKey] = (token, now + lifetime - TimeSpan.FromMinutes(5));
        return token;
    }

    [GeneratedRegex(@"<at>[^<]*</at>")]
    private static partial Regex Mention();
}
