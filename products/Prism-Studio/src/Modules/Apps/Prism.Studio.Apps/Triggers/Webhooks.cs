using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Management;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Triggers;

/// <summary>An app's webhook as its routes give it. The whole address holds the path token, which is shown once, when the webhook is made.</summary>
public sealed record WebhookView
{
    /// <summary>The address with the token cut after its first 12 characters.</summary>
    public required string Url { get; init; }

    /// <summary>The first 12 characters of the token, which find the webhook.</summary>
    public required string TokenPrefix { get; init; }

    /// <summary>Whether it starts runs.</summary>
    public required bool Enabled { get; init; }

    /// <summary>The methods it takes.</summary>
    public required IReadOnlyList<string> Methods { get; init; }

    /// <summary>How a call proves itself: none, token, basic, hmac or jwt.</summary>
    public required string Security { get; init; }

    /// <summary>The header of the token, for the kind token.</summary>
    public string? Header { get; init; }

    /// <summary>The user name, for the kind basic.</summary>
    public string? Username { get; init; }

    /// <summary>The issuer a token must name, for the kind jwt.</summary>
    public string? Issuer { get; init; }

    /// <summary>The audience a token must name, for the kind jwt.</summary>
    public string? Audience { get; init; }

    /// <summary>The addresses and ranges calls may come from; empty for any.</summary>
    public required IReadOnlyList<string> AllowedAddresses { get; init; }

    /// <summary>How old a signed call may be, in seconds.</summary>
    public required int ReplayWindowSeconds { get; init; }

    /// <summary><c>accepted</c>: answer at once with the run; <c>result</c>: wait for the run's result.</summary>
    public required string Respond { get; init; }

    /// <summary>How long <c>result</c> waits before it answers with the run.</summary>
    public required int ResultTimeoutSeconds { get; init; }

    /// <summary>Until when the secret before the last rotation is still accepted.</summary>
    public DateTimeOffset? PreviousSecretExpiresAt { get; init; }

    /// <summary>When it was made.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>When its secret was last made.</summary>
    public required DateTimeOffset RotatedAt { get; init; }
}

/// <summary>A webhook with what is shown once: the whole address when it was made, and its secret when it was made or rotated.</summary>
public sealed record WebhookCredentialsView
{
    /// <summary>The webhook.</summary>
    public required WebhookView Webhook { get; init; }

    /// <summary>The whole address, with the token; only when the webhook was made.</summary>
    public string? Url { get; init; }

    /// <summary>The secret: the token's value, the password, the HMAC key or the JWT key; absent for the kind none.</summary>
    public string? Secret { get; init; }
}

/// <summary>The body of <c>PUT …/apps/{app}/webhook</c>: on a new webhook what is absent takes its default; on a change it stays.</summary>
public sealed record WebhookBody
{
    /// <summary>The methods it takes; POST by default.</summary>
    public IReadOnlyList<string>? Methods { get; init; }

    /// <summary>none, token, basic, hmac (the default) or jwt; fixed once made.</summary>
    public string? Security { get; init; }

    /// <summary>The header of the token, for the kind token; <c>X-Prism-Token</c> by default.</summary>
    public string? Header { get; init; }

    /// <summary>The user name, for the kind basic.</summary>
    public string? Username { get; init; }

    /// <summary>The issuer a token must name, for the kind jwt.</summary>
    public string? Issuer { get; init; }

    /// <summary>The audience a token must name, for the kind jwt.</summary>
    public string? Audience { get; init; }

    /// <summary>Addresses and CIDR ranges calls may come from; any when empty. Required for the kind none.</summary>
    public IReadOnlyList<string>? AllowedAddresses { get; init; }

    /// <summary>How old a signed call may be, 1 to 3,600 seconds; 300 by default.</summary>
    public int? ReplayWindowSeconds { get; init; }

    /// <summary>accepted (the default) or result.</summary>
    public string? Respond { get; init; }

    /// <summary>How long result waits, 1 to 300 seconds; 30 by default.</summary>
    public int? ResultTimeoutSeconds { get; init; }

    /// <summary>Whether it starts runs.</summary>
    public bool? Enabled { get; init; }
}

/// <summary>The body of <c>POST …/apps/{app}/webhook:rotate</c>.</summary>
public sealed record RotateBody
{
    /// <summary>How long the secret before it is still accepted, 0 to 604,800 seconds; a day by default.</summary>
    public int? OverlapSeconds { get; init; }
}

/// <summary>A call of a webhook as its log gives it.</summary>
/// <param name="Id">The call.</param>
/// <param name="ReceivedAt">When it came.</param>
/// <param name="Method">Its method.</param>
/// <param name="SourceAddress">Where it came from.</param>
/// <param name="Status">The status it was answered with.</param>
/// <param name="Outcome">accepted, completed, refused, unauthorised, replayed, too_large, failed.</param>
/// <param name="Run">The run it started.</param>
public sealed record WebhookCallView(Guid Id, DateTimeOffset ReceivedAt, string Method, string? SourceAddress, int Status, string Outcome, string? Run);

/// <summary>A webhook as the call path reads it.</summary>
internal sealed record WebhookRow(Guid App, WorkspaceId Workspace, string TokenPrefix, byte[] TokenHash, IReadOnlyList<string> Methods, string Security, string? SecretName,
    string? PreviousSecretName, DateTimeOffset? PreviousExpiresAt, string? Header, string? Username, string? Issuer, string? Audience, IReadOnlyList<string> AllowedAddresses,
    int ReplayWindowSeconds, string Respond, int ResultTimeoutSeconds, bool Enabled, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset RotatedAt)
{
    public const string Columns = """
        app_id, workspace_id, token_prefix, token_hash, methods, security, secret_name, previous_secret_name, previous_expires_at, header, username, issuer, audience,
        allowed_addresses::text[], replay_window_seconds, respond, result_timeout_seconds, enabled, created_at, updated_at, rotated_at
        """;

    public static WebhookRow Read(NpgsqlDataReader r) => new(r.GetGuid(0), new WorkspaceId(r.GetString(1)), r.GetString(2), Convert.FromHexString(r.GetString(3)),
        r.GetFieldValue<string[]>(4), r.GetString(5), Opt(r, 6), Opt(r, 7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8), Opt(r, 9), Opt(r, 10), Opt(r, 11),
        Opt(r, 12), r.GetFieldValue<string[]>(13), r.GetInt32(14), r.GetString(15), r.GetInt32(16), r.GetBoolean(17), r.GetFieldValue<DateTimeOffset>(18),
        r.GetFieldValue<DateTimeOffset>(19), r.GetFieldValue<DateTimeOffset>(20));

    public WebhookView View() => new()
    {
        Url = WebhookService.HookPath + TokenPrefix + "…",
        TokenPrefix = TokenPrefix,
        Enabled = Enabled,
        Methods = Methods,
        Security = Security,
        Header = Header,
        Username = Username,
        Issuer = Issuer,
        Audience = Audience,
        AllowedAddresses = AllowedAddresses,
        ReplayWindowSeconds = ReplayWindowSeconds,
        Respond = Respond,
        ResultTimeoutSeconds = ResultTimeoutSeconds,
        PreviousSecretExpiresAt = PreviousExpiresAt,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        RotatedAt = RotatedAt,
    };

    private static string? Opt(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}

/// <summary>The security of a webhook call (L07, section 7.2, step 3): the kind's secret compared in constant time, under the current secret or,
/// during a rotation's overlap, the one before it. A failed check says why to the log, never to the caller.</summary>
public static class WebhookSecurity
{
    /// <summary>The header of the HMAC signature.</summary>
    public const string SignatureHeader = "X-Prism-Signature";

    /// <summary>The default header of the kind token.</summary>
    public const string TokenHeader = "X-Prism-Token";

    /// <summary>The kinds.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["none", "token", "basic", "hmac", "jwt"];

    /// <summary>What a check found: whether the call passed, why not, and what a replay is judged by: the signed time and the signature's hash.</summary>
    /// <param name="Passed">Whether the call passed.</param>
    /// <param name="Reason">Why it did not, for the log.</param>
    public sealed record Outcome(bool Passed, string? Reason)
    {
        /// <summary>The time the call was signed at, for the kind hmac.</summary>
        public long? Timestamp { get; init; }

        /// <summary>The hash of what proves the call, kept so that the same proof is refused a second time.</summary>
        public string? SignatureHash { get; init; }
    }

    /// <summary>Checks a call against a kind and its secrets: the current one first, then any other still valid.</summary>
    public static Outcome Check(string kind, IReadOnlyList<string> secrets, IHeaderDictionary headers, ReadOnlySpan<byte> body, DateTimeOffset now, string? header = null,
        string? username = null, string? issuer = null, string? audience = null)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(headers);
        return kind switch
        {
            "none" => new Outcome(true, null),
            "token" => secrets.Any(s => Same(headers[header ?? TokenHeader].ToString(), s)) ? new Outcome(true, null) : new Outcome(false, "token"),
            "basic" => Basic(headers.Authorization.ToString(), username, secrets),
            "hmac" => Hmac(headers[SignatureHeader].ToString(), secrets, body),
            "jwt" => Jwt(headers.Authorization.ToString(), secrets, now, issuer, audience),
            _ => new Outcome(false, "kind"),
        };
    }

    /// <summary>The parts of <c>X-Prism-Signature: t=&lt;unix seconds&gt;,v1=&lt;hex&gt;[,v1=&lt;hex&gt;…]</c>; null when it has no time or no signature.</summary>
    public static (long Timestamp, IReadOnlyList<string> Signatures)? ParseSignature(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2000)
        {
            return null;
        }

        long? timestamp = null;
        var signatures = new List<string>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            var (name, item) = (part[..equals], part[(equals + 1)..]);
            if (name == "t" && long.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out var t))
            {
                timestamp = t;
            }
            else if (name == "v1" && item.Length == 64)
            {
                signatures.Add(item.ToLowerInvariant());
            }
        }

        return timestamp is { } at && signatures.Count > 0 ? (at, signatures) : null;
    }

    private static Outcome Hmac(string header, IReadOnlyList<string> secrets, ReadOnlySpan<byte> body)
    {
        if (ParseSignature(header) is not { } parsed)
        {
            return new Outcome(false, "hmac header");
        }

        // Every pair is compared, so that the time taken says nothing of which matched.
        var matched = false;
        foreach (var secret in secrets)
        {
            var expected = TriggerSupport.Sign(secret, parsed.Timestamp, body);
            foreach (var presented in parsed.Signatures)
            {
                matched |= Same(presented, expected);
            }
        }

        return matched
            ? new Outcome(true, null) { Timestamp = parsed.Timestamp, SignatureHash = TriggerSupport.Sha256(header) }
            : new Outcome(false, "hmac signature");
    }

    private static Outcome Basic(string authorization, string? username, IReadOnlyList<string> secrets)
    {
        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return new Outcome(false, "basic");
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(authorization["Basic ".Length..].Trim()));
        }
        catch (FormatException)
        {
            return new Outcome(false, "basic");
        }

        var colon = decoded.IndexOf(':', StringComparison.Ordinal);
        // Both halves are compared whatever the first gives, so that the time taken says nothing of which is wrong.
        var user = Same(colon < 0 ? decoded : decoded[..colon], username);
        var password = false;
        foreach (var secret in secrets)
        {
            password |= Same(colon < 0 ? string.Empty : decoded[(colon + 1)..], secret);
        }

        return user & password ? new Outcome(true, null) : new Outcome(false, "basic");
    }

    // A token signed with HS256 under the webhook's secret, current, of its issuer and audience. The whole token's hash is the replay check.
    private static Outcome Jwt(string authorization, IReadOnlyList<string> secrets, DateTimeOffset now, string? issuer, string? audience)
    {
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return new Outcome(false, "jwt missing");
        }

        var token = authorization["Bearer ".Length..].Trim();
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return new Outcome(false, "jwt shape");
        }

        JsonElement header, claims;
        byte[] presented;
        try
        {
            header = JsonElement.Parse(Base64Url(parts[0]));
            claims = JsonElement.Parse(Base64Url(parts[1]));
            presented = Base64Url(parts[2]);
        }
        catch (Exception failure) when (failure is FormatException or JsonException)
        {
            return new Outcome(false, "jwt encoding");
        }

        if (header.ValueKind != JsonValueKind.Object || !header.TryGetProperty("alg", out var algorithm) || algorithm.GetString() != "HS256" || claims.ValueKind != JsonValueKind.Object)
        {
            return new Outcome(false, "jwt algorithm");
        }

        var signed = false;
        foreach (var secret in secrets)
        {
            signed |= CryptographicOperations.FixedTimeEquals(presented, HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(parts[0] + "." + parts[1])));
        }

        if (!signed)
        {
            return new Outcome(false, "jwt signature");
        }

        var seconds = now.ToUnixTimeSeconds();
        if (!claims.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expiry) || expiry < seconds
            || (claims.TryGetProperty("nbf", out var nbf) && nbf.TryGetInt64(out var start) && start > seconds + 60))
        {
            return new Outcome(false, "jwt time");
        }

        if (issuer is not null && !(claims.TryGetProperty("iss", out var iss) && iss.ValueKind == JsonValueKind.String && iss.GetString() == issuer))
        {
            return new Outcome(false, "jwt issuer");
        }

        if (audience is not null && !(claims.TryGetProperty("aud", out var aud)
            && (aud.ValueKind == JsonValueKind.String ? aud.GetString() == audience : aud.ValueKind == JsonValueKind.Array && aud.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.String && a.GetString() == audience))))
        {
            return new Outcome(false, "jwt audience");
        }

        return new Outcome(true, null) { SignatureHash = TriggerSupport.Sha256(token) };
    }

    /// <summary>Whether two texts are equal, in time that does not depend on where they differ; never for an empty one.</summary>
    public static bool Same(string? presented, string? expected) =>
        !string.IsNullOrEmpty(presented) && !string.IsNullOrEmpty(expected)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(presented)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    /// <summary>Whether an address is on an allow-list of addresses and CIDR ranges; any is when the list is empty.</summary>
    public static bool Admits(IReadOnlyList<string> allowed, IPAddress? client)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        if (allowed.Count == 0)
        {
            return true;
        }

        if (client is null)
        {
            return false;
        }

        var address = client.IsIPv4MappedToIPv6 ? client.MapToIPv4() : client;
        return allowed.Any(entry => TryRange(entry, out var range) && range.Contains(address));
    }

    /// <summary>An address or a CIDR range.</summary>
    public static bool TryRange(string? entry, out IPNetwork range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        if (IPNetwork.TryParse(entry.Trim(), out range))
        {
            return true;
        }

        if (IPAddress.TryParse(entry.Trim(), out var single))
        {
            range = new IPNetwork(single, single.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
            return true;
        }

        return false;
    }

    private static byte[] Base64Url(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));
}

/// <summary>An app's webhook (T9.4; design 06, section 7.3): one for an app of kind webhook, made with a path token and a secret shown once, changed,
/// its secret rotated with an overlap, deleted, and its calls listed. Whoever may edit the app manages it; each change is audited.</summary>
public sealed class WebhookService(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, ProtectedSecretStore secrets, TimeProvider time)
{
    /// <summary>The path of the calls.</summary>
    public const string HookPath = "/api/v1/hooks/apps/";

    /// <summary>The audit actions.</summary>
    public const string CreatedAction = "studio.webhook.created", ChangedAction = "studio.webhook.changed", RotatedAction = "studio.webhook.rotated",
        DeletedAction = "studio.webhook.deleted";

    private static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE" };

    /// <summary>The app's webhook.</summary>
    public async Task<Result<WebhookView>> GetAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        return await ReadAsync(tx, found.Value!.App.Id, ct) is { } row ? row.View() : StudioErrors.Create(StudioErrors.NotFound, "The app has no webhook.");
    }

    /// <summary>Makes the app's webhook, answering with its address and secret once; or changes it.</summary>
    public async Task<Result<(WebhookCredentialsView View, bool Created)>> PutAsync(string app, WebhookBody? body, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        if (found.Value!.App.Kind != AppKind.Webhook)
        {
            return AppRecords.Field("app", "Only an app of kind webhook has a webhook.", "kind");
        }

        body ??= new WebhookBody();
        var principal = context.RequirePrincipal();
        var appId = found.Value.App.Id;
        var now = AppRecords.Micro(time.GetUtcNow());
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        var current = await ReadAsync(tx, appId, ct, forUpdate: true);
        var checkedBody = Check(body, current);
        if (!checkedBody.IsSuccess)
        {
            return checkedBody.Error!;
        }

        var s = checkedBody.Value!;
        if (current is null)
        {
            var prefix = NewPrefix();
            var token = prefix + TriggerSupport.NewSecret();
            string? secret = null, secretName = null;
            if (s.Security != "none")
            {
                secret = TriggerSupport.NewSecret();
                secretName = TriggerSupport.SecretName("webhook", appId, now);
                await TriggerSupport.WriteSecretAsync(tx, secrets, principal.Workspace, secretName, secret, $"The secret of the webhook of the app {found.Value.App.Slug}.", now, ct);
            }

            await using (var insert = tx.Command("""
                INSERT INTO prism_studio.webhooks (app_id, workspace_id, token_prefix, token_hash, methods, security, secret_name, header, username, issuer, audience,
                    allowed_addresses, replay_window_seconds, respond, result_timeout_seconds, enabled, created_by, created_at, updated_at, rotated_at)
                VALUES (@app, @w, @prefix, @hash, @methods, @security, @secret, @header, @username, @issuer, @audience, @addresses::cidr[], @window, @respond, @timeout,
                    @enabled, @by, @now, @now, @now)
                """))
            {
                insert.Parameters.AddWithValue("app", appId);
                insert.Parameters.AddWithValue("w", principal.Workspace.Value);
                insert.Parameters.AddWithValue("prefix", prefix);
                insert.Parameters.AddWithValue("hash", TriggerSupport.Sha256(token));
                insert.Parameters.AddWithValue("security", s.Security);
                insert.Parameters.Add(new NpgsqlParameter("secret", NpgsqlDbType.Text) { Value = (object?)secretName ?? DBNull.Value });
                Bind(insert, s);
                insert.Parameters.AddWithValue("by", AppRecords.PersonOf(principal));
                insert.Parameters.AddWithValue("now", now);
                await insert.ExecuteNonQueryAsync(ct);
            }

            await TriggerSupport.AuditAsync(tx, principal, CreatedAction, ResourceKinds.App, appId.ToString("D"),
                new Dictionary<string, string> { ["security"] = s.Security, ["respond"] = s.Respond, ["prefix"] = prefix }, now, ct);
            var made = (await ReadAsync(tx, appId, ct))!;
            await tx.CommitAsync(ct);
            return (new WebhookCredentialsView { Webhook = made.View(), Url = HookPath + token, Secret = secret }, true);
        }

        await using (var update = tx.Command("""
            UPDATE prism_studio.webhooks
               SET methods = @methods, header = @header, username = @username, issuer = @issuer, audience = @audience, allowed_addresses = @addresses::cidr[],
                   replay_window_seconds = @window, respond = @respond, result_timeout_seconds = @timeout, enabled = @enabled, updated_at = @now
             WHERE app_id = @app
            """))
        {
            update.Parameters.AddWithValue("app", appId);
            Bind(update, s);
            update.Parameters.AddWithValue("now", now);
            await update.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, ChangedAction, ResourceKinds.App, appId.ToString("D"),
            new Dictionary<string, string> { ["respond"] = s.Respond, ["enabled"] = s.Enabled ? "true" : "false", ["methods"] = string.Join(',', s.Methods) }, now, ct);
        var changed = (await ReadAsync(tx, appId, ct))!;
        await tx.CommitAsync(ct);
        return (new WebhookCredentialsView { Webhook = changed.View() }, false);
    }

    /// <summary>Makes a new secret, shown once; the one before it is accepted for the overlap, so that the other system can change over.</summary>
    public async Task<Result<WebhookCredentialsView>> RotateAsync(string app, RotateBody? body, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var overlap = body?.OverlapSeconds ?? 86_400;
        if (overlap is < 0 or > 604_800)
        {
            return AppRecords.Field("overlapSeconds", "The overlap is 0 to 604,800 seconds.");
        }

        var principal = context.RequirePrincipal();
        var appId = found.Value!.App.Id;
        var now = AppRecords.Micro(time.GetUtcNow());
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        if (await ReadAsync(tx, appId, ct, forUpdate: true) is not { } current)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The app has no webhook.");
        }

        if (current.Security == "none")
        {
            return AppRecords.Field("security", "A webhook of the kind none has no secret to rotate.", "kind");
        }

        var secret = TriggerSupport.NewSecret();
        var name = TriggerSupport.SecretName("webhook", appId, now);
        await TriggerSupport.WriteSecretAsync(tx, secrets, principal.Workspace, name, secret, $"The secret of the webhook of the app {found.Value.App.Slug}.", now, ct);
        await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, current.PreviousSecretName, ct);
        var keepPrevious = overlap > 0 ? current.SecretName : null;
        if (keepPrevious is null)
        {
            await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, current.SecretName, ct);
        }

        await using (var update = tx.Command("""
            UPDATE prism_studio.webhooks SET secret_name = @secret, previous_secret_name = @previous, previous_expires_at = @expires, rotated_at = @now, updated_at = @now
             WHERE app_id = @app
            """))
        {
            update.Parameters.AddWithValue("app", appId);
            update.Parameters.AddWithValue("secret", name);
            update.Parameters.Add(new NpgsqlParameter("previous", NpgsqlDbType.Text) { Value = (object?)keepPrevious ?? DBNull.Value });
            update.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = keepPrevious is null ? DBNull.Value : now.AddSeconds(overlap) });
            update.Parameters.AddWithValue("now", now);
            await update.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, RotatedAction, ResourceKinds.App, appId.ToString("D"),
            new Dictionary<string, string> { ["overlapSeconds"] = overlap.ToString(CultureInfo.InvariantCulture) }, now, ct);
        var rotated = (await ReadAsync(tx, appId, ct))!;
        await tx.CommitAsync(ct);
        return new WebhookCredentialsView { Webhook = rotated.View(), Secret = secret };
    }

    /// <summary>Deletes the app's webhook and its secrets: its address answers as an unknown one from then on. Its calls stay in the log.</summary>
    public async Task<Result<bool>> DeleteAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var principal = context.RequirePrincipal();
        var appId = found.Value!.App.Id;
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        if (await ReadAsync(tx, appId, ct, forUpdate: true) is not { } current)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The app has no webhook.");
        }

        await using (var delete = tx.Command("DELETE FROM prism_studio.webhooks WHERE app_id = @app"))
        {
            delete.Parameters.AddWithValue("app", appId);
            await delete.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, current.SecretName, ct);
        await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, current.PreviousSecretName, ct);
        await TriggerSupport.AuditAsync(tx, principal, DeletedAction, ResourceKinds.App, appId.ToString("D"),
            new Dictionary<string, string> { ["prefix"] = current.TokenPrefix }, AppRecords.Micro(time.GetUtcNow()), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>The webhook's latest calls, newest first.</summary>
    public async Task<Result<Kernel.Paging.Page<WebhookCallView>>> CallsAsync(string app, int limit, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        await using var read = tx.Command("""
            SELECT id, received_at, method, host(source_address), status, outcome, run_id FROM prism_studio.webhook_calls
             WHERE app_id = @app ORDER BY received_at DESC, id DESC LIMIT @limit
            """);
        read.Parameters.AddWithValue("app", found.Value!.App.Id);
        read.Parameters.AddWithValue("limit", limit);
        var calls = new List<WebhookCallView>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            calls.Add(new WebhookCallView(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return new Kernel.Paging.Page<WebhookCallView>(calls, null);
    }

    internal static async Task<WebhookRow?> ReadAsync(StudioTransaction tx, Guid app, CancellationToken ct, bool forUpdate = false)
    {
        await using var read = tx.Command($"SELECT {WebhookRow.Columns} FROM prism_studio.webhooks WHERE app_id = @app{(forUpdate ? " FOR UPDATE" : string.Empty)}");
        read.Parameters.AddWithValue("app", app);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? WebhookRow.Read(reader) : null;
    }

    private sealed record Settings(IReadOnlyList<string> Methods, string Security, string? Header, string? Username, string? Issuer, string? Audience,
        IReadOnlyList<string> Addresses, int Window, string Respond, int Timeout, bool Enabled);

    private static void Bind(NpgsqlCommand command, Settings s)
    {
        command.Parameters.Add(new NpgsqlParameter("methods", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = s.Methods.ToArray() });
        command.Parameters.Add(new NpgsqlParameter("header", NpgsqlDbType.Text) { Value = (object?)s.Header ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("username", NpgsqlDbType.Text) { Value = (object?)s.Username ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("issuer", NpgsqlDbType.Text) { Value = (object?)s.Issuer ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("audience", NpgsqlDbType.Text) { Value = (object?)s.Audience ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("addresses", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = s.Addresses.ToArray() });
        command.Parameters.AddWithValue("window", s.Window);
        command.Parameters.AddWithValue("respond", s.Respond);
        command.Parameters.AddWithValue("timeout", s.Timeout);
        command.Parameters.AddWithValue("enabled", s.Enabled);
    }

    // The body over the current settings, checked field by field.
    private static Result<Settings> Check(WebhookBody body, WebhookRow? current)
    {
        var fields = new List<FieldError>();
        var security = body.Security?.Trim() ?? current?.Security ?? "hmac";
        if (!WebhookSecurity.Kinds.Contains(security))
        {
            fields.Add(new FieldError("security", "invalid", "security is none, token, basic, hmac or jwt."));
        }
        else if (current is not null && security != current.Security)
        {
            fields.Add(new FieldError("security", "fixed", "A webhook's kind of security is fixed when it is made; delete it and make another to change it."));
        }

        var methods = body.Methods?.Select(m => m.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray() ?? [.. current?.Methods ?? ["POST"]];
        if (methods.Length == 0 || methods.Any(m => !AllowedMethods.Contains(m)))
        {
            fields.Add(new FieldError("methods", "invalid", "The methods are some of GET, POST, PUT, PATCH and DELETE."));
        }

        var header = body.Header?.Trim() ?? current?.Header;
        if (header is not null && (header.Length is 0 or > 100 || header.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))))
        {
            fields.Add(new FieldError("header", "invalid", "A header's name is letters, digits, hyphens and underscores."));
        }

        var username = body.Username?.Trim() ?? current?.Username;
        if (security == "basic" && string.IsNullOrWhiteSpace(username))
        {
            fields.Add(new FieldError("username", "required", "The kind basic needs a user name."));
        }

        var addresses = body.AllowedAddresses?.Select(a => a.Trim()).ToArray() ?? [.. current?.AllowedAddresses ?? []];
        if (addresses.Any(a => !WebhookSecurity.TryRange(a, out _)) || addresses.Length > 50)
        {
            fields.Add(new FieldError("allowedAddresses", "invalid", "Each is an address or a CIDR range, such as 203.0.113.0/24; at most 50."));
        }

        // A webhook that asks for no proof is reached only from the addresses its owner names.
        if (security == "none" && addresses.Length == 0)
        {
            fields.Add(new FieldError("allowedAddresses", "required", "A webhook of the kind none takes calls only from the addresses it names."));
        }

        var window = body.ReplayWindowSeconds ?? current?.ReplayWindowSeconds ?? 300;
        if (window is < 1 or > 3600)
        {
            fields.Add(new FieldError("replayWindowSeconds", "invalid", "The replay window is 1 to 3,600 seconds."));
        }

        var respond = body.Respond?.Trim() ?? current?.Respond ?? "accepted";
        if (respond is not ("accepted" or "result"))
        {
            fields.Add(new FieldError("respond", "invalid", "respond is accepted or result."));
        }

        var timeout = body.ResultTimeoutSeconds ?? current?.ResultTimeoutSeconds ?? 30;
        if (timeout is < 1 or > 300)
        {
            fields.Add(new FieldError("resultTimeoutSeconds", "invalid", "The result's timeout is 1 to 300 seconds."));
        }

        if (fields.Count > 0)
        {
            return new Error("studio.validation", "The webhook is not valid.", ErrorKind.Validation) { Fields = fields };
        }

        return new Settings(methods, security, header, username, body.Issuer?.Trim() ?? current?.Issuer, body.Audience?.Trim() ?? current?.Audience, addresses, window,
            respond, timeout, body.Enabled ?? current?.Enabled ?? true);
    }

    private static string NewPrefix()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        return string.Create(12, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            }
        });
    }
}

/// <summary>A call of an app's webhook (L07, section 7.2): <c>POST /api/v1/hooks/apps/{token}</c>, outside the workspace's prefix and any session.
/// The seven steps: the token by its prefix and its hash in constant time; the method and the source address; the kind of security; the replay
/// window with the unique index on the signature's hash; the body's limit; the start as the app's own principal; and the answer, at once with the run
/// or after its result. Every call that found a webhook is logged.</summary>
public sealed partial class WebhookCalls(StudioDataSource source, SystemScope system, ProtectedSecretStore secrets, IAppRunner runner, RunComponents components,
    TimeProvider time, ILogger<WebhookCalls> logger)
{
    /// <summary>The largest body taken.</summary>
    public const int MaxBody = 1024 * 1024;

    private static readonly byte[] Nothing = new byte[32];

    /// <summary>Handles a call.</summary>
    public async Task<IResult> HandleAsync(HttpContext http, string token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);

        // 1. The token: its first 12 characters find the row, the hash of the whole is compared in constant time. An unknown token, a wrong one and
        // a disabled webhook answer alike.
        var hook = token is { Length: > 12 and <= 200 } ? await FindAsync(token[..12], ct) : null;
        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty));
        var matches = CryptographicOperations.FixedTimeEquals(presented, hook?.TokenHash ?? Nothing);
        if (hook is null || !matches || !hook.Enabled)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such webhook.").ToProblem();
        }

        var now = time.GetUtcNow();
        var method = http.Request.Method.ToUpperInvariant();
        var address = http.Connection.RemoteIpAddress;

        // 2. The method and the source address.
        if (!hook.Methods.Contains(method, StringComparer.Ordinal))
        {
            await LogAsync(hook, null, now, method, address, StatusCodes.Status405MethodNotAllowed, "refused", null, ct);
            return Problem(new Error("studio.webhook.method", $"The webhook does not take {method}.", ErrorKind.Validation), StatusCodes.Status405MethodNotAllowed);
        }

        if (!WebhookSecurity.Admits(hook.AllowedAddresses, address))
        {
            await LogAsync(hook, null, now, method, address, StatusCodes.Status403Forbidden, "refused", null, ct);
            return StudioErrors.Create(StudioErrors.AuthForbidden, "The webhook does not take calls from this address.").ToProblem();
        }

        // 5, read first, since the signature is over the raw body: at most 1 MB.
        var body = await ReadBodyAsync(http.Request, ct);
        if (body is null)
        {
            await LogAsync(hook, null, now, method, address, StatusCodes.Status413PayloadTooLarge, "too_large", null, ct);
            return new Error("studio.webhook.too_large", "The body is larger than 1 MB.", ErrorKind.TooLarge).ToProblem();
        }

        // 3. The kind of security, under the current secret and, during a rotation's overlap, the one before it.
        var keys = new List<string>();
        if (hook.SecretName is { } current && await secrets.ReadAsync(hook.Workspace, current, ct) is { } value)
        {
            keys.Add(value);
        }

        if (hook.PreviousSecretName is { } previous && hook.PreviousExpiresAt > now && await secrets.ReadAsync(hook.Workspace, previous, ct) is { } before)
        {
            keys.Add(before);
        }

        var check = WebhookSecurity.Check(hook.Security, keys, http.Request.Headers, body, now, hook.Header, hook.Username, hook.Issuer, hook.Audience);
        if (!check.Passed)
        {
            LogRefused(logger, hook.App, check.Reason ?? "security");
            await LogAsync(hook, null, now, method, address, StatusCodes.Status401Unauthorized, "unauthorised", null, ct);
            return StudioErrors.Create(StudioErrors.WebhookSignature, "The call's credentials or signature are not valid.").ToProblem();
        }

        // 4. Replay: a signed time within the window, and a signature not seen before for this app (the unique index refuses a second row).
        if (check.Timestamp is { } signedAt && Math.Abs(now.ToUnixTimeSeconds() - signedAt) > hook.ReplayWindowSeconds)
        {
            await LogAsync(hook, null, now, method, address, StatusCodes.Status409Conflict, "replayed", null, ct);
            return StudioErrors.Create(StudioErrors.WebhookReplay, "The call's signed time is outside the webhook's replay window.").ToProblem();
        }

        var call = Guid.CreateVersion7(now);
        if (!await LogAsync(hook, check.SignatureHash, now, method, address, StatusCodes.Status202Accepted, "received", null, ct, call))
        {
            await LogAsync(hook, null, now, method, address, StatusCodes.Status409Conflict, "replayed", null, ct);
            return StudioErrors.Create(StudioErrors.WebhookReplay, "The call was received before.").ToProblem();
        }

        // 6. The start, as the app's own principal: a JSON object is the fields, anything else the message.
        var wait = hook.Respond == "result";
        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(hook.App), TriggerSupport.CallerFor(hook.Workspace, hook.App), InputOf(body))
        {
            Trigger = RunTrigger.Webhook,
            Detached = !wait,
        }, ct);
        if (!started.IsSuccess)
        {
            var problem = started.Error!;
            await OutcomeAsync(hook.Workspace, call, StudioErrors.StatusOf(problem.Kind), "failed", null, ct);
            return problem.ToProblem();
        }

        var run = started.Value!;

        // 7. The answer: at once with the run; or the run's result, up to the timeout, and then the run.
        if (!wait)
        {
            await OutcomeAsync(hook.Workspace, call, StatusCodes.Status202Accepted, "accepted", run.Run.Value, ct);
            return Results.Json(new WebhookAccepted(run.Run.Value, "accepted"), statusCode: StatusCodes.Status202Accepted);
        }

        var result = await WaitAsync(run, TimeSpan.FromSeconds(hook.ResultTimeoutSeconds), ct);
        if (result is null)
        {
            await OutcomeAsync(hook.Workspace, call, StatusCodes.Status202Accepted, "accepted", run.Run.Value, ct);
            return Results.Json(new WebhookAccepted(run.Run.Value, "running"), statusCode: StatusCodes.Status202Accepted);
        }

        await OutcomeAsync(hook.Workspace, call, StatusCodes.Status200OK, "completed", run.Run.Value, ct);
        return Results.Json(result, statusCode: StatusCodes.Status200OK);
    }

    /// <summary>A run's input from a webhook's body (step 5): a JSON object as the fields, anything else as the message.</summary>
    public static AppInput InputOf(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length > 0)
        {
            try
            {
                var document = JsonElement.Parse(body);
                if (document.ValueKind == JsonValueKind.Object)
                {
                    return TriggerSupport.InputOf(document);
                }
            }
            catch (JsonException)
            {
            }
        }

        return new AppInput(Encoding.UTF8.GetString(body));
    }

    // The run's result: its final text and its status, once it ends within the timeout; null when it has not.
    private async Task<WebhookResult?> WaitAsync(StartedRun run, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var reader = run.Principal.WithPermissions(["runs.read", "runs.read_content"]);
        string? text = null;
        JsonElement? output = null;
        try
        {
            await foreach (var item in components.ProjectAsync(reader, run.Run, new ProjectionContext(), limit.Token))
            {
                switch (item.Type)
                {
                    case "message.completed":
                        text = item.Data.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : text;
                        output = item.Data.TryGetProperty("structuredOutput", out var o) && o.ValueKind != JsonValueKind.Null ? o.Clone() : output;
                        break;
                    case "run.completed" or "run.failed" or "run.cancelled":
                        return new WebhookResult(run.Run.Value, item.Type["run.".Length..], text, output)
                        {
                            Error = item.Type == "run.completed" ? null : item.Data.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null,
                        };
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }

        return null;
    }

    private async Task<WebhookRow?> FindAsync(string prefix, CancellationToken ct)
    {
        using (system.Begin("webhook-call"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command($"SELECT {WebhookRow.Columns} FROM prism_studio.webhooks WHERE token_prefix = @prefix");
            read.Parameters.AddWithValue("prefix", prefix);
            await using var reader = await read.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? WebhookRow.Read(reader) : null;
        }
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBody)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBody)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    // Logs a call; false when its signature's hash was seen before for the app.
    private async Task<bool> LogAsync(WebhookRow hook, string? signature, DateTimeOffset at, string method, IPAddress? address, int status, string outcome, string? run,
        CancellationToken ct, Guid? id = null)
    {
        await using var tx = await source.BeginForAsync(hook.Workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.webhook_calls (id, workspace_id, app_id, signature_hash, received_at, source_address, method, status, outcome, run_id)
            VALUES (@id, @w, @app, @signature, @at, @address::inet, @method, @status, @outcome, @run)
            ON CONFLICT (app_id, signature_hash) DO NOTHING
            """);
        insert.Parameters.AddWithValue("id", id ?? Guid.CreateVersion7(at));
        insert.Parameters.AddWithValue("w", hook.Workspace.Value);
        insert.Parameters.AddWithValue("app", hook.App);
        insert.Parameters.Add(new NpgsqlParameter("signature", NpgsqlDbType.Text) { Value = (object?)signature ?? DBNull.Value });
        insert.Parameters.AddWithValue("at", at);
        insert.Parameters.Add(new NpgsqlParameter("address", NpgsqlDbType.Text) { Value = (object?)address?.ToString() ?? DBNull.Value });
        insert.Parameters.AddWithValue("method", method);
        insert.Parameters.AddWithValue("status", status);
        insert.Parameters.AddWithValue("outcome", outcome);
        insert.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Text) { Value = (object?)run ?? DBNull.Value });
        var added = await insert.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return added;
    }

    private async Task OutcomeAsync(WorkspaceId workspace, Guid call, int status, string outcome, string? run, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("UPDATE prism_studio.webhook_calls SET status = @status, outcome = @outcome, run_id = @run WHERE id = @id");
        update.Parameters.AddWithValue("id", call);
        update.Parameters.AddWithValue("status", status);
        update.Parameters.AddWithValue("outcome", outcome);
        update.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Text) { Value = (object?)run ?? DBNull.Value });
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static IResult Problem(Error error, int status)
    {
        var problem = ProblemMapping.ToProblemDetails(error);
        problem.Status = status;
        return Results.Problem(problem);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "A call of the webhook of the app {App} was refused ({Reason}).")]
    private static partial void LogRefused(ILogger logger, Guid app, string reason);
}

/// <summary>The answer to a webhook's call that does not wait, or whose run did not end within the timeout.</summary>
/// <param name="Run">The run.</param>
/// <param name="Status"><c>accepted</c>, or <c>running</c> after the timeout.</param>
public sealed record WebhookAccepted(string Run, string Status);

/// <summary>The answer to a webhook's call whose run ended within the timeout.</summary>
/// <param name="Run">The run.</param>
/// <param name="Status">completed, failed or cancelled.</param>
/// <param name="Output">The run's final text.</param>
/// <param name="StructuredOutput">Its structured output, where the design gives one.</param>
public sealed record WebhookResult(string Run, string Status, string? Output, JsonElement? StructuredOutput)
{
    /// <summary>The code a run that did not complete ended with.</summary>
    public string? Error { get; init; }
}
