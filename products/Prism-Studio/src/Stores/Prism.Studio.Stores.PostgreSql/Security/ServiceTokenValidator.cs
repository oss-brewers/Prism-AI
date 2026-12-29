using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Prism.Studio.Stores.PostgreSql.Security;

/// <summary>A service token that verified, and the principal it stands for (L06, section 2.2).</summary>
/// <param name="Principal">The workspace, subject, kind, groups and permissions the token carries.</param>
/// <param name="Audience">The token's audience.</param>
/// <param name="ExpiresAt">When it expires.</param>
public sealed record VerifiedServiceToken(Principal Principal, string Audience, DateTimeOffset ExpiresAt);

/// <summary>Verifies Studio's service tokens by the keys the host publishes (L06, section 2.2): ES256 by a key of the ring that has not retired, the
/// issuer, one of the audiences the caller accepts, a lifetime that has not ended and is at most five minutes long. The keys are read again at most
/// once a minute, and at once for a key the reader has not seen, so that a rotation is followed. It serves the runtime's routes of the design part
/// (L09, section 7) and a runtime host that serves the components' APIs to planes bound over HTTP.</summary>
public sealed class ServiceTokenValidator(Func<CancellationToken, ValueTask<IReadOnlyList<SigningKeyView>>> keys, string issuer, TimeProvider time) : IDisposable
{
    /// <summary>The longest lifetime a token may have.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);

    /// <summary>The tolerance of the clocks of two hosts.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FrozenDictionary<string, JsonElement> _keys = FrozenDictionary<string, JsonElement>.Empty;
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;

    /// <summary>Verifies against the ring of a host that shares Studio's schema.</summary>
    public ServiceTokenValidator(SigningKeyRing ring, string issuer, TimeProvider time)
        : this((ring ?? throw new ArgumentNullException(nameof(ring))).PublishedAsync, issuer, time)
    {
    }

    /// <summary>The token's principal when it verifies for one of <paramref name="audiences"/>; null otherwise, without saying why to the caller.</summary>
    public async ValueTask<VerifiedServiceToken?> ValidateAsync(string? token, IReadOnlyCollection<string> audiences, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(audiences);
        var parts = token?.Split('.');
        if (parts is not { Length: 3 })
        {
            return null;
        }

        JsonElement header, payload;
        byte[] signature;
        try
        {
            header = JsonElement.Parse(Decode(parts[0]));
            payload = JsonElement.Parse(Decode(parts[1]));
            signature = Decode(parts[2]);
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }

        if (Text(header, "alg") != "ES256" || Text(header, "kid") is not { } kid || await KeyAsync(kid, ct) is not { } jwk)
        {
            return null;
        }

        using (var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Decode(Text(jwk, "x") ?? string.Empty), Y = Decode(Text(jwk, "y") ?? string.Empty) },
        }))
        {
            if (!key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return null;
            }
        }

        var now = time.GetUtcNow();
        if (Text(payload, "iss") != issuer || Text(payload, "aud") is not { } audience || !audiences.Contains(audience)
            || Number(payload, "exp") is not { } exp || Number(payload, "iat") is not { } iat)
        {
            return null;
        }

        var expires = DateTimeOffset.FromUnixTimeSeconds(exp);
        var issued = DateTimeOffset.FromUnixTimeSeconds(iat);
        if (expires + ClockSkew < now || issued - ClockSkew > now || expires - issued > MaxLifetime)
        {
            return null;
        }

        if (Text(payload, "tenant_id") is not { } tenant || !WorkspaceId.TryParse(tenant, out var workspace) || Text(payload, "sub") is not { Length: > 0 } subject
            || !Enum.TryParse<PrincipalKind>(Text(payload, "prism_principal_kind"), ignoreCase: true, out var kind))
        {
            return null;
        }

        var principal = new Principal(workspace, subject, kind) { Groups = Strings(payload, "groups") }.WithPermissions(Strings(payload, "prism_permission"));
        return new VerifiedServiceToken(principal, audience, expires);
    }

    private async ValueTask<JsonElement?> KeyAsync(string kid, CancellationToken ct)
    {
        if (_keys.TryGetValue(kid, out var known) && time.GetUtcNow() - _readAt < Refresh)
        {
            return known;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (!_keys.ContainsKey(kid) || time.GetUtcNow() - _readAt >= Refresh)
            {
                var published = await keys(ct);
                _keys = published.ToFrozenDictionary(k => k.Kid, k => JsonElement.Parse(k.PublicJwk.ToJsonString()), StringComparer.Ordinal);
                _readAt = time.GetUtcNow();
            }

            return _keys.TryGetValue(kid, out var key) ? key : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static string[] Strings(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
            : [];

    private static byte[] Decode(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }
}
