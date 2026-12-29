using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Prism.Studio.Identity.Tests;

/// <summary>A person the fake provider signs in.</summary>
/// <param name="Subject">The provider's id for them.</param>
/// <param name="Email">Their address, if the provider gives one.</param>
/// <param name="EmailVerified">Whether the provider says it verified the address; null to say nothing.</param>
/// <param name="Name">Their name.</param>
internal sealed record FakePerson(string Subject, string? Email, bool? EmailVerified, string Name);

/// <summary>
/// A scripted OpenID Connect provider, and a scripted GitHub, served in the test process as the primary handler of the
/// external sign-in client: the discovery document, the authorisation step a browser would take (here a method the test
/// calls with the person who signs in), the token endpoint, which checks the PKCE verifier against the challenge of the
/// authorisation request, the client and the redirect address, and the user information endpoints.
/// </summary>
internal sealed class FakeIdentityProvider : HttpMessageHandler
{
    public const string Authority = "https://idp.example.test";

    public const string GitHubServer = "https://github.example.test";

    public const string GitHubApi = "https://api.github.example.test";

    public const string ClientId = "prismrag-test-client";

    private readonly ConcurrentDictionary<string, Grant> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, FakePerson> _tokens = new(StringComparer.Ordinal);

    /// <summary>The secret the provider expects; made at run time, so that no literal looks like one.</summary>
    public static string ClientSecret { get; } = "secret-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

    /// <summary>What the token endpoint was sent, for the assertions.</summary>
    public ConcurrentQueue<IReadOnlyDictionary<string, string>> TokenRequests { get; } = new();

    /// <summary>
    /// The browser at the authorisation endpoint: the person signs in, and the provider answers with the redirect back to
    /// the platform's callback, with the code and the state of the request.
    /// </summary>
    public Uri Authorize(Uri authorizationRequest, FakePerson person)
    {
        ArgumentNullException.ThrowIfNull(authorizationRequest);
        var query = QueryHelpers.ParseQuery(authorizationRequest.Query);
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _codes[code] = new Grant(query["client_id"].ToString(), query["redirect_uri"].ToString(), query["code_challenge"].ToString(), query["code_challenge_method"].ToString(), query.TryGetValue("nonce", out var nonce) ? nonce.ToString() : null, person);
        return new Uri(QueryHelpers.AddQueryString(query["redirect_uri"].ToString(), new Dictionary<string, string?> { ["code"] = code, ["state"] = query["state"].ToString() }));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!.GetLeftPart(UriPartial.Path);
        return address switch
        {
            Authority + "/.well-known/openid-configuration" => Json(new
            {
                issuer = Authority,
                authorization_endpoint = Authority + "/authorize",
                token_endpoint = Authority + "/token",
                userinfo_endpoint = Authority + "/userinfo",
            }),
            Authority + "/token" or GitHubServer + "/login/oauth/access_token" => await TokenAsync(request, github: address.StartsWith(GitHubServer, StringComparison.Ordinal), cancellationToken),
            Authority + "/userinfo" => Bearer(request) is { } person
                ? Json(Claims(person))
                : new HttpResponseMessage(HttpStatusCode.Unauthorized),
            GitHubApi + "/user" => Bearer(request) is { } user
                ? Json(new { id = long.Parse(user.Subject, System.Globalization.CultureInfo.InvariantCulture), login = user.Name.Replace(' ', '-'), name = user.Name })
                : new HttpResponseMessage(HttpStatusCode.Unauthorized),
            GitHubApi + "/user/emails" => Bearer(request) is { } owner
                ? Json(new object[] { new { email = "other-" + owner.Email, primary = false, verified = true }, new { email = owner.Email, primary = true, verified = owner.EmailVerified ?? false } })
                : new HttpResponseMessage(HttpStatusCode.Unauthorized),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private async Task<HttpResponseMessage> TokenAsync(HttpRequestMessage request, bool github, CancellationToken cancellationToken)
    {
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value.ToString(), StringComparer.Ordinal);
        TokenRequests.Enqueue(form);
        if (!form.TryGetValue("code", out var code) || !_codes.TryRemove(code, out var grant))
        {
            return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        }

        // PKCE (RFC 7636): the verifier must hash to the challenge of the authorisation request.
        var verifier = form.GetValueOrDefault("code_verifier") ?? string.Empty;
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (grant.Method != "S256" || challenge != grant.Challenge || form.GetValueOrDefault("client_id") != grant.ClientId
            || form.GetValueOrDefault("redirect_uri") != grant.RedirectUri || form.GetValueOrDefault("client_secret") != ClientSecret || form.GetValueOrDefault("grant_type") != "authorization_code")
        {
            return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        }

        var access = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _tokens[access] = grant.Person;
        if (github)
        {
            return Json(new { access_token = access, token_type = "bearer" });
        }

        var claims = new Dictionary<string, object?>(Claims(grant.Person))
        {
            ["iss"] = Authority,
            ["aud"] = grant.ClientId,
            ["exp"] = TimeProvider.System.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds(),
            ["iat"] = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds(),
            ["nonce"] = grant.Nonce,
        };
        var idToken = $"{Encode(new { alg = "RS256", typ = "JWT" })}.{Encode(claims)}.c2lnbmF0dXJl";
        return Json(new { access_token = access, id_token = idToken, token_type = "Bearer" });
    }

    private FakePerson? Bearer(HttpRequestMessage request) =>
        request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } token } && _tokens.TryGetValue(token, out var person) ? person : null;

    private static Dictionary<string, object?> Claims(FakePerson person)
    {
        var claims = new Dictionary<string, object?> { ["sub"] = person.Subject, ["name"] = person.Name };
        if (person.Email is not null)
        {
            claims["email"] = person.Email;
        }

        if (person.EmailVerified is { } verified)
        {
            claims["email_verified"] = verified;
        }

        return claims;
    }

    private static string Encode(object value) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private sealed record Grant(string ClientId, string RedirectUri, string Challenge, string Method, string? Nonce, FakePerson Person);
}
