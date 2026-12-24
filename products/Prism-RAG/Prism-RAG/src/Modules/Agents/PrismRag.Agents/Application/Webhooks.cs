using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Security;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>The deployment's settings of agent webhooks (<c>PrismRag:Agents:Webhooks</c>).</summary>
internal sealed class WebhookOptions
{
    /// <summary>The section of the settings.</summary>
    public const string Section = "PrismRag:Agents:Webhooks";

    /// <summary>
    /// The proxies (addresses or CIDR ranges) whose <c>X-Forwarded-For</c> is believed; a call from any other address is
    /// from that address, whatever its headers say.
    /// </summary>
    public IList<string> TrustedProxies { get; } = [];
}

/// <summary>The security of one webhook, as the validator checks it.</summary>
/// <param name="WebhookId">The webhook, which keys the replay cache.</param>
/// <param name="Scheme">Its scheme.</param>
/// <param name="Header">The header of the token or the signature.</param>
/// <param name="Username">The basic scheme's user name.</param>
/// <param name="ToleranceSeconds">How far an HMAC timestamp, or a JWT's times, may lie from the clock.</param>
/// <param name="Issuer">The issuer a JWT must name.</param>
/// <param name="Audience">The audience a JWT must name.</param>
internal sealed record WebhookSecurity(Guid WebhookId, string Scheme, string? Header, string? Username, int ToleranceSeconds, string? Issuer, string? Audience)
{
    public const string TokenHeader = "X-Webhook-Token";

    public const string SignatureHeader = "X-Signature";

    public const string TimestampHeader = "X-Timestamp";
}

/// <summary>
/// The checks of a webhook call (FR-AGT-051, T12): the scheme's secret compared in constant time, an HMAC's timestamp
/// within the tolerance and its signature seen once in that window, a JWT's signature, times, issuer and audience, and
/// the client's address, read from <c>X-Forwarded-For</c> only when the call comes through a trusted proxy. A failed
/// check says why to the log, never to the caller.
/// </summary>
internal sealed class WebhookSecurityValidator(TimeProvider timeProvider, IOptions<WebhookOptions> options)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    /// <summary>The client's address: the last one in <c>X-Forwarded-For</c> no trusted proxy added, when the call comes from a trusted proxy.</summary>
    public IPAddress? ClientAddress(IPAddress? remote, string? forwardedFor)
    {
        if (remote is null || !IsTrusted(remote) || string.IsNullOrWhiteSpace(forwardedFor))
        {
            return remote;
        }

        var hops = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            if (!IPAddress.TryParse(hops[i], out var hop))
            {
                return remote;
            }

            if (!IsTrusted(hop))
            {
                return hop;
            }
        }

        return remote;
    }

    /// <summary>Whether an address is on the allow-list; any is when the list is empty.</summary>
    public static bool Admits(IReadOnlyList<string> allowList, IPAddress? client)
    {
        ArgumentNullException.ThrowIfNull(allowList);
        if (allowList.Count == 0)
        {
            return true;
        }

        if (client is null)
        {
            return false;
        }

        var address = client.IsIPv4MappedToIPv6 ? client.MapToIPv4() : client;
        return allowList.Any(entry => TryRange(entry, out var range) && range.Contains(address));
    }

    /// <summary>Whether an entry is an address or a CIDR range.</summary>
    public static bool TryRange(string entry, out IPNetwork range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        if (IPNetwork.TryParse(entry, out range))
        {
            return true;
        }

        if (IPAddress.TryParse(entry, out var single))
        {
            range = new IPNetwork(single, single.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
            return true;
        }

        return false;
    }

    /// <summary>Why the call fails the webhook's security, or null when it passes.</summary>
    public string? Check(WebhookSecurity security, string? secret, IHeaderDictionary headers, ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(headers);
        return security.Scheme switch
        {
            WebhookSecuritySchemes.None => null,
            WebhookSecuritySchemes.Token => Same(headers[security.Header ?? WebhookSecurity.TokenHeader].ToString(), secret) ? null : "token",
            WebhookSecuritySchemes.Basic => Basic(headers.Authorization.ToString(), security.Username, secret),
            WebhookSecuritySchemes.Hmac => Hmac(security, secret, headers, body),
            WebhookSecuritySchemes.Jwt => Jwt(security, secret, headers.Authorization.ToString()),
            _ => "scheme",
        };
    }

    /// <summary>The HMAC-SHA256 signature of a body at a timestamp, as hex.</summary>
    public static string Sign(string secret, long timestamp, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message.AsSpan(prefix.Length));
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
    }

    private static bool Same(string? presented, string? expected) =>
        !string.IsNullOrEmpty(presented) && !string.IsNullOrEmpty(expected)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(presented)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    private static string? Basic(string authorization, string? username, string? secret)
    {
        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return "basic";
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(authorization["Basic ".Length..].Trim()));
        }
        catch (FormatException)
        {
            return "basic";
        }

        var colon = decoded.IndexOf(':', StringComparison.Ordinal);
        // Both halves are compared whatever the first gives, so that the time taken says nothing of which is wrong.
        var user = Same(colon < 0 ? decoded : decoded[..colon], username);
        var password = Same(colon < 0 ? string.Empty : decoded[(colon + 1)..], secret);
        return user & password ? null : "basic";
    }

    private string? Hmac(WebhookSecurity security, string? secret, IHeaderDictionary headers, ReadOnlySpan<byte> body)
    {
        if (secret is null || !long.TryParse(headers[WebhookSecurity.TimestampHeader].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp))
        {
            return "hmac timestamp";
        }

        var now = timeProvider.GetUtcNow();
        if (Math.Abs(now.ToUnixTimeSeconds() - timestamp) > security.ToleranceSeconds)
        {
            return "hmac stale";
        }

        var presented = headers[security.Header ?? WebhookSecurity.SignatureHeader].ToString();
        presented = presented.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase) ? presented["sha256=".Length..] : presented;
        if (!Same(presented.ToUpperInvariant(), Sign(secret, timestamp, body).ToUpperInvariant()))
        {
            return "hmac signature";
        }

        return Once($"{security.WebhookId:N}:{presented.ToUpperInvariant()}", DateTimeOffset.FromUnixTimeSeconds(timestamp).AddSeconds(security.ToleranceSeconds), now) ? null : "hmac replay";
    }

    private string? Jwt(WebhookSecurity security, string? secret, string authorization)
    {
        if (secret is null || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return "jwt missing";
        }

        var parts = authorization["Bearer ".Length..].Trim().Split('.');
        if (parts.Length != 3)
        {
            return "jwt shape";
        }

        JsonElement header;
        JsonElement claims;
        try
        {
            header = JsonDocument.Parse(Base64Url(parts[0])).RootElement.Clone();
            claims = JsonDocument.Parse(Base64Url(parts[1])).RootElement.Clone();
        }
        catch (Exception failure) when (failure is FormatException or JsonException)
        {
            return "jwt encoding";
        }

        if (!header.TryGetProperty("alg", out var algorithm) || algorithm.GetString() != "HS256")
        {
            return "jwt algorithm";
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
        byte[] presented;
        try
        {
            presented = Base64Url(parts[2]);
        }
        catch (FormatException)
        {
            return "jwt encoding";
        }

        if (!CryptographicOperations.FixedTimeEquals(presented, expected))
        {
            return "jwt signature";
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        if (!claims.TryGetProperty("exp", out var expires) || !expires.TryGetInt64(out var expiry) || expiry < now - security.ToleranceSeconds
            || (claims.TryGetProperty("nbf", out var notBefore) && notBefore.TryGetInt64(out var start) && start > now + security.ToleranceSeconds))
        {
            return "jwt time";
        }

        if (security.Issuer is { } issuer && !(claims.TryGetProperty("iss", out var named) && named.GetString() == issuer))
        {
            return "jwt issuer";
        }

        if (security.Audience is { } audience && !(claims.TryGetProperty("aud", out var aud)
            && (aud.ValueKind == JsonValueKind.String ? aud.GetString() == audience : aud.ValueKind == JsonValueKind.Array && aud.EnumerateArray().Any(item => item.GetString() == audience))))
        {
            return "jwt audience";
        }

        return claims.TryGetProperty("jti", out var id) && id.GetString() is { } jti && !Once($"{security.WebhookId:N}:jti:{jti}", DateTimeOffset.FromUnixTimeSeconds(expiry), timeProvider.GetUtcNow())
            ? "jwt replay"
            : null;
    }

    // True the first time a key is seen before it expires; the cache forgets what expired as it grows.
    private bool Once(string key, DateTimeOffset expires, DateTimeOffset now)
    {
        if (_seen.Count > 10_000)
        {
            foreach (var (stale, _) in _seen.Where(pair => pair.Value < now).ToList())
            {
                _seen.TryRemove(stale, out _);
            }
        }

        return _seen.TryAdd(key, expires) || (_seen.TryGetValue(key, out var until) && until < now && _seen.TryUpdate(key, expires, until));
    }

    private bool IsTrusted(IPAddress address) => Admits([.. options.Value.TrustedProxies], address) && options.Value.TrustedProxies.Count > 0;

    private static byte[] Base64Url(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));
}

/// <summary>The check of a webhook body against its schema: the required properties and their types, nested objects included.</summary>
internal static class WebhookSchema
{
    /// <summary>The fields that break the schema, with why.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Check(JsonElement schema, JsonElement body)
    {
        var failures = new List<KeyValuePair<string, string>>();
        Check(schema, body, "body", failures);
        return failures;
    }

    private static void Check(JsonElement schema, JsonElement value, string path, List<KeyValuePair<string, string>> failures)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("type", out var type) && type.GetString() is { } expected && !Fits(expected, value))
        {
            failures.Add(new(path, $"It is a {expected}."));
            return;
        }

        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array
            && !options.EnumerateArray().Any(option => option.GetRawText() == value.GetRawText()))
        {
            failures.Add(new(path, $"It is one of {string.Join(", ", options.EnumerateArray().Select(option => option.GetRawText()))}."));
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in required.EnumerateArray().Select(item => item.GetString()).OfType<string>().Where(name => !value.TryGetProperty(name, out _)))
            {
                failures.Add(new($"{path}.{name}", "It is required."));
            }
        }

        if (schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (value.TryGetProperty(property.Name, out var field))
                {
                    Check(property.Value, field, $"{path}.{property.Name}", failures);
                }
            }
        }
    }

    private static bool Fits(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };
}

/// <summary>
/// The webhooks of an agent (FR-AGT-051): made with a path token and a secret shown once, changed, rotated, revoked, and
/// their calls listed. Whoever may edit the agent manages them.
/// </summary>
internal sealed class Webhooks(AgentsDbContext context, IWorkspaceContext workspace, ISecretStore secrets, TimeProvider timeProvider)
{
    public const string HookPrefix = "/api/v1/hooks/agents/";

    public static readonly Error NotFound = Error.NotFound(AgentsErrors.WebhookNotFound, "The agent has no webhook of this id.");

    private static readonly HashSet<string> _methods = new(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE" };

    public async Task<IReadOnlyList<WebhookDto>> ListAsync(AgentId agentId, CancellationToken cancellationToken) =>
        [.. (await context.Webhooks.AsNoTracking().Where(webhook => webhook.AgentId == agentId && webhook.RevokedAt == null).OrderBy(webhook => webhook.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Dto)];

    public async Task<Result<WebhookDto>> GetAsync(AgentId agentId, Guid id, CancellationToken cancellationToken) =>
        await FindAsync(agentId, id, tracked: false, cancellationToken).ConfigureAwait(false) is { } webhook ? Dto(webhook) : NotFound;

    public async Task<Result<WebhookSecretDto>> CreateAsync(WorkspaceId workspaceId, AgentId agentId, CreateWebhookRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A webhook is made by a user.");
        }

        var scheme = request.Security ?? WebhookSecuritySchemes.Hmac;
        var webhook = new AgentWebhook(new IdFactory(timeProvider).NewGuid(), workspaceId, agentId, Random(32), scheme, user, timeProvider.GetUtcNow());
        var failures = new List<KeyValuePair<string, string>>();
        if (!WebhookSecuritySchemes.All.Contains(scheme))
        {
            failures.Add(new("security", $"The scheme is one of {string.Join(", ", WebhookSecuritySchemes.All)}."));
        }

        if (scheme == WebhookSecuritySchemes.Basic && string.IsNullOrWhiteSpace(request.Username))
        {
            failures.Add(new("username", "The basic scheme needs a user name."));
        }

        Apply(webhook, request.Methods ?? ["POST"], request.Header, request.Username, request.ToleranceSeconds, request.Issuer, request.Audience, request.IpAllowList, request.Schema, request.ResponseMode, request.BodyLimitBytes, request.FinalTimeoutSeconds, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.WebhookInvalid);
        }

        var secret = scheme == WebhookSecuritySchemes.None ? null : Random(32);
        webhook.Rotate(secret is null ? null : await StoreAsync(workspaceId, webhook.Id, secret, cancellationToken).ConfigureAwait(false), timeProvider.GetUtcNow());
        context.Webhooks.Add(webhook);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new WebhookSecretDto(Dto(webhook), secret);
    }

    public async Task<Result<WebhookDto>> UpdateAsync(AgentId agentId, Guid id, UpdateWebhookRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindAsync(agentId, id, tracked: true, cancellationToken).ConfigureAwait(false) is not { } webhook)
        {
            return NotFound;
        }

        var failures = new List<KeyValuePair<string, string>>();
        if (webhook.Security == WebhookSecuritySchemes.Basic && request.Username is { } name && string.IsNullOrWhiteSpace(name))
        {
            failures.Add(new("username", "The basic scheme needs a user name."));
        }

        Apply(webhook, request.Methods, request.Header, request.Username, request.ToleranceSeconds, request.Issuer, request.Audience, request.IpAllowList, request.Schema, request.ResponseMode, request.BodyLimitBytes, request.FinalTimeoutSeconds, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.WebhookInvalid);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(webhook);
    }

    /// <summary>Makes a new secret, shown once; the old one stops working at once.</summary>
    public async Task<Result<WebhookSecretDto>> RotateAsync(WorkspaceId workspaceId, AgentId agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, tracked: true, cancellationToken).ConfigureAwait(false) is not { } webhook)
        {
            return NotFound;
        }

        var secret = webhook.Security == WebhookSecuritySchemes.None ? null : Random(32);
        var old = webhook.Rotate(secret is null ? null : await StoreAsync(workspaceId, webhook.Id, secret, cancellationToken).ConfigureAwait(false), timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (old is not null)
        {
            await secrets.DeleteAsync(new SecretRef(old), cancellationToken).ConfigureAwait(false);
        }

        return new WebhookSecretDto(Dto(webhook), secret);
    }

    /// <summary>Revokes it: its path answers as if it had never been, and its secret is deleted; its calls stay in the log.</summary>
    public async Task<Result> RevokeAsync(AgentId agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, tracked: true, cancellationToken).ConfigureAwait(false) is not { } webhook)
        {
            return NotFound;
        }

        webhook.Revoke(timeProvider.GetUtcNow());
        var old = webhook.Rotate(null, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (old is not null)
        {
            await secrets.DeleteAsync(new SecretRef(old), cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>The webhook's latest calls, newest first.</summary>
    public async Task<Result<IReadOnlyList<WebhookCallDto>>> CallsAsync(AgentId agentId, Guid id, int limit, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, tracked: false, cancellationToken).ConfigureAwait(false) is null)
        {
            return NotFound;
        }

        var calls = await context.WebhookCalls.AsNoTracking().Where(call => call.WebhookId == id).OrderByDescending(call => call.At).ThenByDescending(call => call.Id)
            .Take(Math.Clamp(limit, 1, 500)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<WebhookCallDto>>([.. calls.Select(call => new WebhookCallDto(call.At, call.Method, call.Source, call.Status, call.Outcome, call.RunId, call.LatencyMs))]);
    }

    public static WebhookDto Dto(AgentWebhook webhook) => new(
        webhook.Id,
        webhook.AgentId,
        HookPrefix + webhook.AgentId + "/" + webhook.PathToken,
        JsonSerializer.Deserialize<string[]>(webhook.Methods) ?? [],
        webhook.Security,
        webhook.Header,
        webhook.Username,
        webhook.ToleranceSeconds,
        webhook.Issuer,
        webhook.Audience,
        JsonSerializer.Deserialize<string[]>(webhook.IpAllowList) ?? [],
        webhook.Schema is { } schema ? JsonDocument.Parse(schema).RootElement.Clone() : null,
        webhook.ResponseMode,
        webhook.BodyLimitBytes,
        webhook.FinalTimeoutSeconds,
        webhook.CreatedAt,
        webhook.RotatedAt);

    private static string Random(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void Apply(AgentWebhook webhook, IReadOnlyList<string>? methods, string? header, string? username, int? tolerance, string? issuer, string? audience,
        IReadOnlyList<string>? ipAllowList, JsonElement? schema, string? responseMode, int? bodyLimit, int? finalTimeout, List<KeyValuePair<string, string>> failures)
    {
        if (methods is not null)
        {
            var upper = methods.Select(method => method.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
            if (upper.Length == 0 || upper.Any(method => !_methods.Contains(method)))
            {
                failures.Add(new("methods", "The methods are some of GET, POST, PUT, PATCH and DELETE."));
            }

            webhook.Methods = JsonSerializer.Serialize(upper);
        }

        if (header is not null)
        {
            if (header.Length is 0 or > 100 || header.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
            {
                failures.Add(new("header", "A header name is letters, digits, hyphens and underscores."));
            }

            webhook.Header = header;
        }

        webhook.Username = username ?? webhook.Username;
        if (tolerance is { } seconds)
        {
            if (seconds is < 1 or > 3600)
            {
                failures.Add(new("toleranceSeconds", "Choose from 1 to 3,600 seconds."));
            }

            webhook.ToleranceSeconds = seconds;
        }

        webhook.Issuer = issuer ?? webhook.Issuer;
        webhook.Audience = audience ?? webhook.Audience;
        if (ipAllowList is not null)
        {
            if (ipAllowList.Any(entry => !WebhookSecurityValidator.TryRange(entry, out _)))
            {
                failures.Add(new("ipAllowList", "Each entry is an address or a CIDR range, such as 203.0.113.0/24."));
            }

            webhook.IpAllowList = JsonSerializer.Serialize(ipAllowList);
        }

        if (schema is { } given)
        {
            if (given.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            {
                failures.Add(new("schema", "The schema is a JSON object."));
            }

            webhook.Schema = given.ValueKind == JsonValueKind.Object ? given.GetRawText() : null;
        }

        if (responseMode is not null)
        {
            if (responseMode is not (WebhookResponseModes.Accepted or WebhookResponseModes.Final))
            {
                failures.Add(new("responseMode", "The response mode is accepted or final."));
            }

            webhook.ResponseMode = responseMode;
        }

        if (bodyLimit is { } limit)
        {
            if (limit is < 1 or > 10 * 1024 * 1024)
            {
                failures.Add(new("bodyLimitBytes", "Choose from 1 byte to 10 MiB."));
            }

            webhook.BodyLimitBytes = limit;
        }

        if (finalTimeout is { } wait)
        {
            if (wait is < 1 or > 300)
            {
                failures.Add(new("finalTimeoutSeconds", "Choose from 1 to 300 seconds."));
            }

            webhook.FinalTimeoutSeconds = wait;
        }
    }

    private async Task<string> StoreAsync(WorkspaceId workspaceId, Guid webhook, string secret, CancellationToken cancellationToken) =>
        (await secrets.StoreAsync(SecretScope.ForWorkspace(workspaceId), $"agent-webhook/{webhook:N}/{timeProvider.GetUtcNow().ToUnixTimeMilliseconds()}", secret, cancellationToken).ConfigureAwait(false)).Value;

    private Task<AgentWebhook?> FindAsync(AgentId agentId, Guid id, bool tracked, CancellationToken cancellationToken) =>
        (tracked ? context.Webhooks : context.Webhooks.AsNoTracking()).FirstOrDefaultAsync(webhook => webhook.Id == id && webhook.AgentId == agentId && webhook.RevokedAt == null, cancellationToken);
}
