using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Dispatching;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

using Error = Prism.Studio.Kernel.Error;

/// <summary>What an external identity provider is, which sets its defaults.</summary>
internal enum ExternalProviderKind
{
    /// <summary>Any OpenID Connect provider, found from its issuer's discovery document.</summary>
    Oidc,

    /// <summary>Microsoft Entra ID: OpenID Connect at <c>login.microsoftonline.com</c>, for a tenant or for any.</summary>
    Microsoft,

    /// <summary>Google: OpenID Connect at <c>accounts.google.com</c>.</summary>
    Google,

    /// <summary>GitHub: OAuth 2.0 with its user API, which says which addresses are verified.</summary>
    GitHub,
}

/// <summary>
/// One external identity provider (FR-ID-003), under <c>Prism:Studio:Identity:ExternalProviders:{id}</c>. The client secret
/// comes from the deployment's secret source (an environment variable or a mounted secret), never from a file in the
/// repository; a provider without one signs in as a public client, with PKCE alone.
/// </summary>
internal sealed class ExternalProviderOptions
{
    /// <summary>What the provider is.</summary>
    public ExternalProviderKind Kind { get; set; } = ExternalProviderKind.Oidc;

    /// <summary>The name on the sign-in button; the kind's name by default.</summary>
    public string? DisplayName { get; set; }

    /// <summary>False to keep the provider configured but not offered: its sign-ins are refused.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The issuer, for OpenID Connect: its discovery document is at <c>{Authority}/.well-known/openid-configuration</c>.
    /// For GitHub, the address of the server (<c>https://github.com</c> by default, or a GitHub Enterprise server).
    /// </summary>
    public string? Authority { get; set; }

    /// <summary>The Entra ID tenant, for Microsoft: a tenant id or domain, or <c>organizations</c> or <c>common</c> (the default).</summary>
    public string? TenantId { get; set; }

    /// <summary>The address of GitHub's API (<c>https://api.github.com</c> by default).</summary>
    public string? ApiUrl { get; set; }

    /// <summary>The client id the provider registered for this installation.</summary>
    public string? ClientId { get; set; }

    /// <summary>The client secret, for a confidential client; none for a public client.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>The scopes to ask for; the kind's by default (<c>openid email profile</c>, or <c>read:user user:email</c> for GitHub).</summary>
    public List<string> Scopes { get; } = [];

    /// <summary>
    /// Trust the address the provider gives when it does not say whether it verified it, as a single-tenant Entra ID
    /// directory, whose addresses its administrators set, may be trusted. Off by default: an address without
    /// <c>email_verified</c> creates and links nothing.
    /// </summary>
    public bool AssumeEmailVerified { get; set; }

    /// <summary>Create an account for a verified address that has none; when false, the provider only signs existing accounts in.</summary>
    public bool AllowRegistration { get; set; } = true;

    /// <summary>Whether the metadata and endpoints must be HTTPS; turned off only for a provider on a development machine.</summary>
    public bool RequireHttps { get; set; } = true;
}

/// <summary>An identity an external provider vouched for.</summary>
/// <param name="Provider">The provider's id in the settings.</param>
/// <param name="Subject">The provider's stable id for the person.</param>
/// <param name="Email">The address it gave, normalised later.</param>
/// <param name="EmailVerified">Whether it said it verified the address.</param>
/// <param name="DisplayName">The name it gave.</param>
internal sealed record ExternalIdentity(string Provider, string Subject, string? Email, bool EmailVerified, string? DisplayName);

/// <summary>Signs the person an external provider vouched for in: their linked account, the account of their verified address, or a new one.</summary>
internal sealed record ExternalSignInCommand(ExternalIdentity Identity, bool AllowRegistration) : ICommand<SignedInUser>;

/// <summary>
/// The OpenID Connect authorisation-code flow with PKCE (RFC 7636) for the configured providers (FR-ID-003; design
/// document 07, section 2), and GitHub's OAuth 2.0 flow, which has no ID token. The browser goes to the provider with a
/// random state, nonce and code challenge, kept in a short-lived cookie sealed by Data Protection; the callback must
/// bring back the same state, and the code is exchanged with the verifier. The ID token comes straight from the token
/// endpoint over TLS, so its issuer, audience, expiry and nonce are checked and the TLS connection stands for its
/// signature (OpenID Connect Core 1.0, section 3.1.3.7).
/// </summary>
internal sealed partial class ExternalLoginService(IdentityModuleOptions options, IHttpClientFactory clients, IDataProtectionProvider protection, HostCookies cookies, TimeProvider timeProvider, ILogger<ExternalLoginService> logger)
{
    /// <summary>The named HTTP client of the calls to the providers.</summary>
    public const string ClientName = "Prism.Studio.Identity.ExternalLogin";

    /// <summary>
    /// The cookie that carries the state of a sign-in from its start to its callback, without the <c>__Host-</c> prefix it
    /// takes where plain HTTP is not allowed (<see cref="HostCookies"/>); unprefixed, it is scoped to <see cref="CookiePath"/>.
    /// </summary>
    public const string CookieName = "prism-studio-external";

    /// <summary>The path of the external sign-in routes, to which the unprefixed state cookie is scoped.</summary>
    public const string CookiePath = "/api/v1/auth/external";

    /// <summary>How long a started sign-in may take.</summary>
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan _clockSkew = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _metadataLifetime = TimeSpan.FromHours(12);
    private readonly ConcurrentDictionary<string, (ProviderEndpoints Endpoints, DateTimeOffset FetchedAt)> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDataProtector _protector = protection.CreateProtector("Prism.Studio.Identity.ExternalLogin.v1");

    /// <summary>The providers the sign-in page offers: configured, enabled and complete.</summary>
    public IReadOnlyList<ExternalProviderResponse> Providers() =>
        [.. options.ExternalProviders.Where(pair => Usable(pair.Key, pair.Value)).OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new ExternalProviderResponse(pair.Key, pair.Value.DisplayName ?? DefaultName(pair.Value.Kind), KindName(pair.Value.Kind)))];

    /// <summary>The settings of an offered provider, or null.</summary>
    public ExternalProviderOptions? Find(string provider) =>
        options.ExternalProviders.TryGetValue(provider, out var found) && Usable(provider, found) ? found : null;

    /// <summary>A path of this site to return to after signing in; anything else, another site included, is the home page.</summary>
    public static string SafeReturnUrl(string? returnUrl) =>
        returnUrl is { Length: > 0 and <= 2000 } given && given[0] == '/' && !given.StartsWith("//", StringComparison.Ordinal) && !given.StartsWith("/\\", StringComparison.Ordinal) && !given.Any(char.IsControl)
            ? given
            : "/";

    /// <summary>Starts a sign-in: the provider's authorisation address to send the browser to, with the state cookie set.</summary>
    public async Task<Kernel.Result<Uri>> StartAsync(HttpContext context, string provider, string? returnUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Find(provider) is not { } settings)
        {
            return UnknownProvider;
        }

        var endpoints = await EndpointsAsync(provider, settings, cancellationToken).ConfigureAwait(false);
        if (endpoints.IsFailure)
        {
            return endpoints.Error;
        }

        var state = new ExternalLoginState(provider, Random(), Random(64), settings.Kind == ExternalProviderKind.GitHub ? null : Random(), SafeReturnUrl(returnUrl), timeProvider.GetUtcNow() + StateLifetime);
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["response_type"] = "code",
            ["client_id"] = settings.ClientId!,
            ["redirect_uri"] = CallbackOf(context, provider),
            ["scope"] = string.Join(' ', Scopes(settings)),
            ["state"] = state.State,
            ["code_challenge"] = Challenge(state.Verifier),
            ["code_challenge_method"] = "S256",
        };
        if (state.Nonce is { } nonce)
        {
            query["nonce"] = nonce;
        }

        // The provider sends the browser back with a top-level GET from its own site, which a lax cookie goes with.
        context.Response.Cookies.Append(cookies.Name(CookieName), _protector.Protect(JsonSerializer.Serialize(state)), cookies.Options(context.Request, SameSiteMode.Lax, CookiePath, StateLifetime));
        return new Uri(endpoints.Value.Authorization + (endpoints.Value.Authorization.Contains('?', StringComparison.Ordinal) ? "&" : "?")
            + string.Join('&', query.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")));
    }

    /// <summary>
    /// Completes a sign-in at the callback: the state must be the one of the cookie this browser got at the start, which is
    /// removed; the code is exchanged with the verifier, and the identity read and checked.
    /// </summary>
    public async Task<Kernel.Result<(ExternalIdentity Identity, string ReturnUrl)>> CompleteAsync(HttpContext context, string provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sealedState = context.Request.Cookies[cookies.Name(CookieName)];
        context.Response.Cookies.Delete(cookies.Name(CookieName), cookies.Options(context.Request, SameSiteMode.Lax, CookiePath));
        if (Find(provider) is not { } settings)
        {
            return UnknownProvider;
        }

        var state = Unseal(sealedState);
        var returned = context.Request.Query["state"].ToString();
        if (state is null || state.Provider != provider || state.ExpiresAt <= timeProvider.GetUtcNow() || returned.Length == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state.State), Encoding.UTF8.GetBytes(returned)))
        {
            return StateInvalid;
        }

        if (context.Request.Query["error"].ToString() is { Length: > 0 } refused)
        {
            LogRefused(logger, provider, refused);
            return Failed;
        }

        var code = context.Request.Query["code"].ToString();
        var endpoints = await EndpointsAsync(provider, settings, cancellationToken).ConfigureAwait(false);
        if (code.Length == 0 || endpoints.IsFailure)
        {
            return endpoints.IsFailure ? endpoints.Error : Failed;
        }

        try
        {
            var tokens = await ExchangeAsync(settings, endpoints.Value, code, state.Verifier, CallbackOf(context, provider), cancellationToken).ConfigureAwait(false);
            var identity = settings.Kind == ExternalProviderKind.GitHub
                ? await GitHubIdentityAsync(provider, endpoints.Value, tokens, cancellationToken).ConfigureAwait(false)
                : await OidcIdentityAsync(provider, settings, endpoints.Value, tokens, state.Nonce, cancellationToken).ConfigureAwait(false);
            return identity is null ? Failed : (identity, state.ReturnUrl);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or FormatException or InvalidOperationException or KeyNotFoundException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, provider, exception.GetType().Name);
            return Failed;
        }
    }

    private static Error UnknownProvider => Error.NotFound(IdentityErrorCodes.ExternalProviderUnknown, "This sign-in provider is not offered.");

    private static Error StateInvalid => Error.Validation(IdentityErrorCodes.ExternalStateInvalid, "The sign-in did not start here, or took too long. Start again.");

    private static Error Failed => Error.Unauthenticated(IdentityErrorCodes.ExternalFailed, "The provider did not sign you in. Try again, or sign in another way.");

    private static bool Usable(string id, ExternalProviderOptions provider) =>
        provider.Enabled && ProviderId().IsMatch(id) && !string.IsNullOrWhiteSpace(provider.ClientId)
        && (provider.Kind is not ExternalProviderKind.Oidc || Uri.TryCreate(provider.Authority, UriKind.Absolute, out _));

    private static string KindName(ExternalProviderKind kind) => kind switch
    {
        ExternalProviderKind.Microsoft => "microsoft",
        ExternalProviderKind.Google => "google",
        ExternalProviderKind.GitHub => "github",
        _ => "oidc",
    };

    private static string DefaultName(ExternalProviderKind kind) => kind switch
    {
        ExternalProviderKind.Microsoft => "Microsoft",
        ExternalProviderKind.Google => "Google",
        ExternalProviderKind.GitHub => "GitHub",
        _ => "Single sign-on",
    };

    private static List<string> Scopes(ExternalProviderOptions provider) =>
        provider.Scopes.Count > 0 ? provider.Scopes
        : provider.Kind == ExternalProviderKind.GitHub ? ["read:user", "user:email"]
        : ["openid", "email", "profile"];

    private static string Random(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string CallbackOf(HttpContext context, string provider)
    {
        var origin = options.PublicBaseUrl is { Length: > 0 } configured ? configured.TrimEnd('/') : $"{context.Request.Scheme}://{context.Request.Host}";
        return $"{origin}/api/v1/auth/external/{Uri.EscapeDataString(provider)}/callback";
    }

    private ExternalLoginState? Unseal(string? sealedState)
    {
        if (string.IsNullOrEmpty(sealedState))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ExternalLoginState>(_protector.Unprotect(sealedState));
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    // The provider's endpoints: GitHub's are fixed; an OpenID Connect provider's come from its discovery document, kept for a while.
    private async Task<Kernel.Result<ProviderEndpoints>> EndpointsAsync(string id, ExternalProviderOptions provider, CancellationToken cancellationToken)
    {
        if (provider.Kind == ExternalProviderKind.GitHub)
        {
            var server = (provider.Authority ?? "https://github.com").TrimEnd('/');
            var api = (provider.ApiUrl ?? "https://api.github.com").TrimEnd('/');
            return CheckHttps(provider, new ProviderEndpoints(server, $"{server}/login/oauth/authorize", $"{server}/login/oauth/access_token", $"{api}/user", $"{api}/user/emails"));
        }

        if (_metadata.TryGetValue(id, out var cached) && timeProvider.GetUtcNow() - cached.FetchedAt < _metadataLifetime)
        {
            return cached.Endpoints;
        }

        var authority = (provider.Authority ?? provider.Kind switch
        {
            ExternalProviderKind.Microsoft => $"https://login.microsoftonline.com/{provider.TenantId ?? "common"}/v2.0",
            ExternalProviderKind.Google => "https://accounts.google.com",
            _ => string.Empty,
        }).TrimEnd('/');
        try
        {
            using var client = clients.CreateClient(ClientName);
            using var document = JsonDocument.Parse(await client.GetStringAsync(new Uri($"{authority}/.well-known/openid-configuration"), cancellationToken).ConfigureAwait(false));
            var root = document.RootElement;
            var endpoints = new ProviderEndpoints(
                root.GetProperty("issuer").GetString()!,
                root.GetProperty("authorization_endpoint").GetString()!,
                root.GetProperty("token_endpoint").GetString()!,
                root.TryGetProperty("userinfo_endpoint", out var userInfo) ? userInfo.GetString() : null,
                Emails: null);
            var checkedEndpoints = CheckHttps(provider, endpoints);
            if (checkedEndpoints.IsSuccess)
            {
                _metadata[id] = (endpoints, timeProvider.GetUtcNow());
            }

            return checkedEndpoints;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            LogMetadataFailed(logger, id, exception.GetType().Name);
            return Error.DependencyFailed(IdentityErrorCodes.ExternalFailed, "The sign-in provider cannot be reached. Try again later.");
        }
    }

    private static Kernel.Result<ProviderEndpoints> CheckHttps(ExternalProviderOptions provider, ProviderEndpoints endpoints)
    {
        string?[] addresses = [endpoints.Authorization, endpoints.Token, endpoints.UserInfo, endpoints.Emails];
        return !provider.RequireHttps || addresses.All(address => address is null || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ? endpoints
            : Error.DependencyFailed(IdentityErrorCodes.ExternalFailed, "The sign-in provider's endpoints are not HTTPS.");
    }

    private async Task<TokenAnswer> ExchangeAsync(ExternalProviderOptions provider, ProviderEndpoints endpoints, string code, string verifier, string redirect, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirect,
            ["client_id"] = provider.ClientId!,
            ["code_verifier"] = verifier,
        };
        if (!string.IsNullOrEmpty(provider.ClientSecret))
        {
            form["client_secret"] = provider.ClientSecret;
        }

        using var client = clients.CreateClient(ClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoints.Token) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!response.IsSuccessStatusCode || root.TryGetProperty("error", out _) || !root.TryGetProperty("access_token", out var access))
        {
            throw new InvalidOperationException("The token endpoint refused the code.");
        }

        return new TokenAnswer(access.GetString()!, root.TryGetProperty("id_token", out var id) ? id.GetString() : null);
    }

    private async Task<ExternalIdentity?> OidcIdentityAsync(string id, ExternalProviderOptions provider, ProviderEndpoints endpoints, TokenAnswer tokens, string? nonce, CancellationToken cancellationToken)
    {
        if (tokens.IdToken is not { } idToken)
        {
            return null;
        }

        var parts = idToken.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        using var payload = JsonDocument.Parse(FromBase64Url(parts[1]));
        var claims = payload.RootElement;
        var now = timeProvider.GetUtcNow();
        var issuer = String(claims, "iss");
        var expected = endpoints.Issuer.Replace("{tenantid}", String(claims, "tid") ?? "{tenantid}", StringComparison.Ordinal);
        var audience = claims.TryGetProperty("aud", out var aud)
            ? aud.ValueKind == JsonValueKind.Array ? aud.EnumerateArray().Select(value => value.GetString()).ToList() : [aud.GetString()]
            : [];
        var expires = claims.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : DateTimeOffset.MinValue;
        if (issuer != expected || !audience.Contains(provider.ClientId) || expires + _clockSkew <= now || String(claims, "nonce") != nonce || String(claims, "sub") is not { Length: > 0 } subject)
        {
            LogTokenRejected(logger, id);
            return null;
        }

        var email = String(claims, "email");
        var verified = Verified(claims);
        var name = String(claims, "name");
        if ((email is null || name is null) && endpoints.UserInfo is { } userInfo)
        {
            using var client = clients.CreateClient(ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, userInfo);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var info = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                // The user information must be about the subject of the ID token.
                if (String(info.RootElement, "sub") == subject)
                {
                    email ??= String(info.RootElement, "email");
                    verified ??= Verified(info.RootElement);
                    name ??= String(info.RootElement, "name");
                }
            }
        }

        return new ExternalIdentity(id, subject, email, verified ?? (provider.AssumeEmailVerified && email is not null), name ?? String(claims, "preferred_username"));
    }

    private async Task<ExternalIdentity?> GitHubIdentityAsync(string id, ProviderEndpoints endpoints, TokenAnswer tokens, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient(ClientName);
        using var user = JsonDocument.Parse(await GitHubGetAsync(client, endpoints.UserInfo!, tokens.AccessToken, cancellationToken).ConfigureAwait(false));
        var subject = user.RootElement.TryGetProperty("id", out var number) ? number.ToString() : null;
        if (string.IsNullOrEmpty(subject))
        {
            return null;
        }

        // GitHub says which of the user's addresses are verified; the primary one is taken if it is.
        using var emails = JsonDocument.Parse(await GitHubGetAsync(client, endpoints.Emails!, tokens.AccessToken, cancellationToken).ConfigureAwait(false));
        var primary = emails.RootElement.EnumerateArray().FirstOrDefault(entry => entry.TryGetProperty("primary", out var flag) && flag.ValueKind == JsonValueKind.True);
        var email = primary.ValueKind == JsonValueKind.Object ? String(primary, "email") : null;
        var verified = primary.ValueKind == JsonValueKind.Object && primary.TryGetProperty("verified", out var flagged) && flagged.ValueKind == JsonValueKind.True;
        return new ExternalIdentity(id, subject, email, verified, String(user.RootElement, "name") ?? String(user.RootElement, "login"));
    }

    private static async Task<string> GitHubGetAsync(HttpClient client, string address, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("PrismStudio/1.0");
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool? Verified(JsonElement claims) =>
        claims.TryGetProperty("email_verified", out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase),
            _ => null,
        }
        : null;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex ProviderId();

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "The sign-in provider {Provider} answered with the error {Error}.")]
    private static partial void LogRefused(ILogger logger, string provider, string error);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "A sign-in through {Provider} failed: {Failure}.")]
    private static partial void LogFailed(ILogger logger, string provider, string failure);

    [LoggerMessage(EventId = 22, Level = LogLevel.Warning, Message = "The metadata of the sign-in provider {Provider} could not be read: {Failure}.")]
    private static partial void LogMetadataFailed(ILogger logger, string provider, string failure);

    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "The ID token of the sign-in provider {Provider} was refused: its issuer, audience, expiry or nonce is wrong.")]
    private static partial void LogTokenRejected(ILogger logger, string provider);

    private sealed record ProviderEndpoints(string Issuer, string Authorization, string Token, string? UserInfo, string? Emails);

    private sealed record TokenAnswer(string AccessToken, string? IdToken);
}

/// <summary>What a started sign-in keeps in its sealed cookie until the callback.</summary>
internal sealed record ExternalLoginState(string Provider, string State, string Verifier, string? Nonce, string ReturnUrl, DateTimeOffset ExpiresAt);

/// <summary>
/// Signs in the person an external provider vouched for (FR-ID-003): the account linked to the provider's subject; else
/// the account of the address, when the provider verified it, which is then linked; else a new account, when the
/// provider may register. An address the provider did not verify creates and links nothing.
/// </summary>
internal sealed class ExternalSignInHandler(IdentityDbContext users, TimeProvider timeProvider) : ICommandHandler<ExternalSignInCommand, SignedInUser>
{
    private static Error Refused => Error.Unauthenticated(IdentityErrorCodes.ExternalFailed, "This account cannot sign in now.");

    private static Error Unverified => Error.Forbidden(IdentityErrorCodes.ExternalEmailUnverified, "The provider did not confirm an email address for you, so no account can be opened or linked with it.");

    public async Task<Kernel.Result<SignedInUser>> HandleAsync(ExternalSignInCommand command, CancellationToken cancellationToken)
    {
        var identity = command.Identity;
        var now = timeProvider.GetUtcNow();
        var linked = await users.Logins.Where(login => login.Provider == identity.Provider && login.ProviderSubject == identity.Subject)
            .Select(login => login.UserId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (!linked.IsEmpty)
        {
            var known = await users.Users.SingleAsync(user => user.Id == linked, cancellationToken).ConfigureAwait(false);
            return await SignInAsync(known, now, cancellationToken).ConfigureAwait(false);
        }

        if (!identity.EmailVerified || EmailAddress.Normalise(identity.Email) is not { IsSuccess: true } address)
        {
            return Unverified;
        }

        var user = await users.Users.SingleOrDefaultAsync(candidate => candidate.Email == address.Value, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            if (!command.AllowRegistration)
            {
                return IdentityErrors.RegistrationClosed;
            }

            var created = User.CreateExternal(UserId.New(new IdFactory(timeProvider)), address.Value, identity.DisplayName, now);
            if (created.IsFailure)
            {
                return created.Error;
            }

            user = created.Value;
            users.Users.Add(user);
        }
        else if (user.Status != UserStatus.Active)
        {
            return Refused;
        }
        else
        {
            // The provider verified the address, so the account's address counts as confirmed too.
            user.ConfirmEmail();
        }

        users.Logins.Add(new UserLogin(new IdFactory(timeProvider).NewGuid(), user.Id, identity.Provider, identity.Subject));
        return await SignInAsync(user, now, cancellationToken).ConfigureAwait(false);
    }

    // An account with a second factor waits for it after the provider too (FR-ID-005).
    private async Task<Kernel.Result<SignedInUser>> SignInAsync(User user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!user.CanSignIn(now))
        {
            return Refused;
        }

        var secondFactors = await MfaService.MethodsAsync(users, user, cancellationToken).ConfigureAwait(false);
        if (secondFactors.Count == 0)
        {
            user.RecordSignIn(now);
        }

        return new SignedInUser(user.Id, user.Email, user.DisplayName, user.IsPlatformAdmin, secondFactors);
    }
}
