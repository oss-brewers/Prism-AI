using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;

namespace PrismRag.Plugins.Connectors.Productivity;

/// <summary>
/// The OAuth 2.0 token calls of the productivity connectors: a code exchanged with its proof key, a refresh token
/// renewed, and an app's own client credentials or signed assertion. The token material a connector returns is a JSON
/// object (<c>access_token</c>, <c>refresh_token</c>, and the client and token endpoint it was given by), which the
/// platform keeps in the secret store and hands back by reference.
/// </summary>
internal static class OAuthTokens
{
    /// <summary>The token material of an answer of a token endpoint, with the client and endpoint to renew it at.</summary>
    public static ConnectorCredential Credential(JsonElement answer, string clientId, Uri tokenEndpoint, string? clientSecret, DateTimeOffset now, string? previousRefresh = null)
    {
        var access = answer.GetProperty("access_token").GetString() ?? throw new AuthenticationPortException("The token endpoint gave no access token.");
        var refresh = answer.TryGetProperty("refresh_token", out var given) ? given.GetString() : previousRefresh;
        var lifetime = answer.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 3600;
        var material = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["access_token"] = access,
            ["refresh_token"] = refresh,
            ["client_id"] = clientId,
            ["token_uri"] = tokenEndpoint.AbsoluteUri,
            ["client_secret"] = clientSecret,
        };
        return new ConnectorCredential(ConnectorAuthMethod.OAuth, new SecretRef(JsonSerializer.Serialize(material))) { ExpiresAt = now.AddSeconds(lifetime) };
    }

    /// <summary>Exchanges an authorisation code, with its proof key, at a token endpoint.</summary>
    public static async Task<ConnectorCredential> ExchangeAsync(HttpClient client, Uri tokenEndpoint, OAuthCallback callback, string clientId, string? clientSecret, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("code", callback.Code),
            new("redirect_uri", callback.RedirectUri.AbsoluteUri),
            new("client_id", clientId),
        };
        if (callback.CodeVerifier is { } verifier)
        {
            form.Add(new("code_verifier", verifier));
        }

        if (clientSecret is not null)
        {
            form.Add(new("client_secret", clientSecret));
        }

        using var answer = await PostAsync(client, tokenEndpoint, form, clock, cancellationToken).ConfigureAwait(false);
        return Credential(answer.RootElement, clientId, tokenEndpoint, clientSecret, clock.GetUtcNow());
    }

    /// <summary>Renews token material with its refresh token; a refusal means the grant was revoked.</summary>
    public static async Task<ConnectorCredential> RefreshAsync(HttpClient client, ISecretStore secrets, ConnectorCredential credential, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(credential);
        using var material = JsonDocument.Parse(await secrets.RevealAsync(credential.Secret, cancellationToken).ConfigureAwait(false));
        var root = material.RootElement;
        var refresh = root.TryGetProperty("refresh_token", out var token) ? token.GetString() : null;
        if (string.IsNullOrEmpty(refresh))
        {
            throw new AuthenticationPortException("The sign-in has no refresh token; sign in again.");
        }

        var clientId = root.GetProperty("client_id").GetString()!;
        var endpoint = new Uri(root.GetProperty("token_uri").GetString()!);
        var secret = root.TryGetProperty("client_secret", out var given) ? given.GetString() : null;
        var form = new List<KeyValuePair<string, string>> { new("grant_type", "refresh_token"), new("refresh_token", refresh), new("client_id", clientId) };
        if (secret is not null)
        {
            form.Add(new("client_secret", secret));
        }

        using var answer = await PostAsync(client, endpoint, form, clock, cancellationToken).ConfigureAwait(false);
        return Credential(answer.RootElement, clientId, endpoint, secret, clock.GetUtcNow(), refresh) with { Account = credential.Account };
    }

    /// <summary>The access token of OAuth token material.</summary>
    public static string AccessToken(string material)
    {
        try
        {
            using var document = JsonDocument.Parse(material);
            return document.RootElement.GetProperty("access_token").GetString() ?? throw new AuthenticationPortException("The sign-in holds no access token.");
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException)
        {
            throw new AuthenticationPortException("The sign-in is not token material; sign in again.");
        }
    }

    /// <summary>Posts a form to a token endpoint and reads its JSON answer; a refusal (400, 401) is an authentication failure.</summary>
    public static async Task<JsonDocument> PostAsync(HttpClient client, Uri endpoint, IEnumerable<KeyValuePair<string, string>> form, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) };
        try
        {
            return JsonDocument.Parse(await ConnectorSupport.TextAsync(client, request, clock, cancellationToken).ConfigureAwait(false));
        }
        catch (PermanentPortException failure)
        {
            // The token endpoints answer 400 to a code or refresh token that is no longer good.
            throw new AuthenticationPortException($"The token endpoint refused the grant: {failure.Message}");
        }
    }

    /// <summary>A JSON web token signed with RS256 under a PEM private key.</summary>
    public static string SignRs256(IReadOnlyDictionary<string, object> claims, string privateKeyPem)
    {
        static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var unsigned = $"{Encode(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""))}.{Encode(JsonSerializer.SerializeToUtf8Bytes(claims))}";
        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(privateKeyPem);
        }
        catch (Exception failure) when (failure is ArgumentException or CryptographicException)
        {
            throw new AuthenticationPortException($"The private key could not be read: {failure.Message}");
        }

        return $"{unsigned}.{Encode(rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))}";
    }

    /// <summary>A JSON property of a key file, or why the key file is not one.</summary>
    public static string Required(JsonElement key, string name) =>
        key.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new AuthenticationPortException($"The key has no {name}.");
}

/// <summary>Access tokens an app gets for itself (client credentials, a signed assertion), kept until shortly before they expire.</summary>
internal sealed class AppTokenCache(TimeProvider clock)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Token, DateTimeOffset Expires, TimeSpan Margin)> _tokens = new(StringComparer.Ordinal);

    public async Task<string> GetAsync(string key, Func<Task<(string Token, int Lifetime)>> fetch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_tokens.TryGetValue(key, out var kept) && kept.Expires - kept.Margin > clock.GetUtcNow())
            {
                return kept.Token;
            }
        }

        // Two callers at once may both fetch; the later token is kept.
        var (token, lifetime) = await fetch().ConfigureAwait(false);
        lock (_gate)
        {
            // A token is renewed five minutes before it expires, or halfway through a shorter life.
            var life = TimeSpan.FromSeconds(lifetime);
            _tokens[key] = (token, clock.GetUtcNow() + life, life / 2 < TimeSpan.FromMinutes(5) ? life / 2 : TimeSpan.FromMinutes(5));
        }

        return token;
    }
}
