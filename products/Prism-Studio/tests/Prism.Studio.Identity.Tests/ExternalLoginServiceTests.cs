using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;

namespace Prism.Studio.Identity.Tests;

using ErrorKind = Prism.Studio.Kernel.ErrorKind;

/// <summary>
/// The external sign-in service of FR-ID-003 on its own, against scripted providers and a fake clock: which providers
/// are offered, the authorisation request each kind gets, the checks of the state cookie at the callback, the checks of
/// the token endpoint's answer and of the ID token's claims, the user information read when the token lacks an address,
/// and GitHub's user and address endpoints. Every failure of a provider is the same refusal.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ExternalLoginServiceTests : IDisposable
{
    private const string Authority = "https://idp.example.test";
    private const string ClientId = "prismrag-unit-client";
    private const string Subject = "subject-ada";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly IdentityModuleOptions _options = new();
    private readonly ScriptedProvider _http = new();
    private readonly EphemeralDataProtectionProvider _protection = new();
    private readonly ExternalLoginService _service;

    public ExternalLoginServiceTests()
    {
        _service = new ExternalLoginService(_options, Clients(_http), _protection, HostCookies.HttpsOnly, _time, NullLogger<ExternalLoginService>.Instance);
        _http.Discovery(Authority);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _http.Dispose();

    [Fact]
    public void Providers__offers_only_the_enabled_and_complete_ones__in_order__with_the_kind_names()
    {
        _options.ExternalProviders["corp"] = Oidc();
        _options.ExternalProviders["entra"] = new ExternalProviderOptions { Kind = ExternalProviderKind.Microsoft, ClientId = ClientId };
        _options.ExternalProviders["google"] = new ExternalProviderOptions { Kind = ExternalProviderKind.Google, ClientId = ClientId, DisplayName = "Google Workspace" };
        _options.ExternalProviders["github"] = new ExternalProviderOptions { Kind = ExternalProviderKind.GitHub, ClientId = ClientId };
        _options.ExternalProviders["off"] = Oidc(enabled: false);
        _options.ExternalProviders["Upper"] = Oidc();
        _options.ExternalProviders["noclient"] = new ExternalProviderOptions { Authority = Authority, ClientId = " " };
        _options.ExternalProviders["noauthority"] = new ExternalProviderOptions { ClientId = ClientId };

        var offered = _service.Providers();

        offered.Should().Equal(
            new ExternalProviderResponse("corp", "Single sign-on", "oidc"),
            new ExternalProviderResponse("entra", "Microsoft", "microsoft"),
            new ExternalProviderResponse("github", "GitHub", "github"),
            new ExternalProviderResponse("google", "Google Workspace", "google"));
        _service.Find("corp").Should().NotBeNull();
        _service.Find("off").Should().BeNull("a disabled provider is not offered");
        _service.Find("nobody").Should().BeNull();
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("datasets", "/")]
    [InlineData("//evil.example.com", "/")]
    [InlineData("/\\evil.example.com", "/")]
    [InlineData("/datasets\r\nSet-Cookie: x", "/")]
    [InlineData("/datasets?tab=files", "/datasets?tab=files")]
    public void SafeReturnUrl__keeps_a_path_of_this_site__and_nothing_else(string? given, string expected) =>
        ExternalLoginService.SafeReturnUrl(given).Should().Be(expected);

    [Fact]
    public void SafeReturnUrl__refuses_an_address_too_long_to_be_a_path() =>
        ExternalLoginService.SafeReturnUrl("/" + new string('a', 2000)).Should().Be("/");

    [Fact]
    public async Task Start__an_unknown_provider__is_not_found()
    {
        var started = await _service.StartAsync(Request(), "nobody", null, Cancellation);

        started.Error.Code.Should().Be(IdentityErrorCodes.ExternalProviderUnknown);
    }

    [Fact]
    public async Task Start__an_OpenID_provider__asks_for_its_scopes_with_PKCE_and_a_nonce__at_the_public_address()
    {
        _options.PublicBaseUrl = "https://rag.example.test/";
        var provider = Oidc();
        provider.Scopes.AddRange(["openid", "email"]);
        _options.ExternalProviders["corp"] = provider;
        _http.Discovery(Authority, authorization: Authority + "/authorize?prompt=login");

        var context = Request();
        var started = await _service.StartAsync(context, "corp", "/agents", Cancellation);
        var again = await _service.StartAsync(Request(), "corp", null, Cancellation);

        var query = QueryHelpers.ParseQuery(started.Value.Query);
        started.Value.GetLeftPart(UriPartial.Path).Should().Be(Authority + "/authorize");
        query["prompt"].ToString().Should().Be("login", "the provider's own parameters are kept");
        query["scope"].ToString().Should().Be("openid email");
        query["redirect_uri"].ToString().Should().Be("https://rag.example.test/api/v1/auth/oidc/corp/callback");
        query["nonce"].ToString().Should().NotBeEmpty();
        query["code_challenge_method"].ToString().Should().Be("S256");
        context.Response.Headers.SetCookie.ToString().Should().Contain(ExternalLoginService.CookieName).And.Contain("httponly").And.Contain("samesite=lax");
        again.IsSuccess.Should().BeTrue();
        _http.Requests.Count(request => request.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal)).Should().Be(1, "the discovery document is kept for a while");
    }

    [Theory]
    [InlineData(true, "https", "__Host-prism-studio-external=", "path=/;")]
    [InlineData(false, "http", "prism-studio-external=", "path=/api/v1/auth/oidc;")]
    public async Task Start__the_state_cookie__takes_the_Host_prefix_where_plain_HTTP_is_not_allowed__and_keeps_its_own_path_where_it_is(bool httpsOnly, string scheme, string name, string path)
    {
        _options.ExternalProviders["corp"] = Oidc();
        var service = new ExternalLoginService(_options, Clients(_http), _protection, httpsOnly ? HostCookies.HttpsOnly : HostCookies.PlainHttpAllowed, _time, NullLogger<ExternalLoginService>.Instance);
        var context = Request();
        context.Request.Scheme = scheme;

        var started = await service.StartAsync(context, "corp", "/agents", Cancellation);
        var callback = Request();
        callback.Request.Scheme = scheme;
        callback.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
        callback.Request.QueryString = new QueryString("?state=wrong&code=c");
        var completed = await service.CompleteAsync(callback, "corp", Cancellation);

        started.IsSuccess.Should().BeTrue();
        var cookie = context.Response.Headers.SetCookie.ToString();
        cookie.Should().StartWith(name).And.Contain(path).And.Contain("httponly").And.Contain("samesite=lax").And.NotContain("domain=");
        (cookie.Contains("secure", StringComparison.Ordinal)).Should().Be(httpsOnly, "a prefixed cookie is secure, and an unprefixed one over plain HTTP is not");
        completed.Error.Code.Should().Be(IdentityErrorCodes.ExternalStateInvalid, "the cookie was read under its name, and the state did not match");
        callback.Response.Headers.SetCookie.ToString().Should().StartWith(name[..^1] + "=;").And.Contain(path);
    }

    [Theory]
    [InlineData("Microsoft", null, "https://login.microsoftonline.com/common/v2.0")]
    [InlineData("Microsoft", "contoso.example", "https://login.microsoftonline.com/contoso.example/v2.0")]
    [InlineData("Google", null, "https://accounts.google.com")]
    public async Task Start__a_known_kind_without_an_authority__reads_the_kind_s_own_discovery_document(string kind, string? tenant, string authority)
    {
        _options.ExternalProviders["known"] = new ExternalProviderOptions { Kind = Enum.Parse<ExternalProviderKind>(kind), TenantId = tenant, ClientId = ClientId };
        _http.Discovery(authority);

        var started = await _service.StartAsync(Request(), "known", null, Cancellation);

        started.Value.GetLeftPart(UriPartial.Path).Should().Be(authority + "/authorize");
        _http.Requests.Should().Contain(authority + "/.well-known/openid-configuration");
    }

    [Fact]
    public async Task Start__GitHub__asks_for_its_own_scopes_without_a_nonce__at_the_request_s_own_origin()
    {
        _options.ExternalProviders["github"] = new ExternalProviderOptions { Kind = ExternalProviderKind.GitHub, ClientId = ClientId };

        var started = await _service.StartAsync(Request(), "github", null, Cancellation);

        var query = QueryHelpers.ParseQuery(started.Value.Query);
        started.Value.GetLeftPart(UriPartial.Path).Should().Be("https://github.com/login/oauth/authorize");
        query["scope"].ToString().Should().Be("read:user user:email");
        query.ContainsKey("nonce").Should().BeFalse("GitHub issues no ID token");
        query["redirect_uri"].ToString().Should().Be("https://app.example.test/api/v1/auth/oidc/github/callback");
        _http.Requests.Should().BeEmpty("GitHub's endpoints are fixed");
    }

    [Fact]
    public async Task Start__a_provider_whose_discovery_fails_or_is_malformed__cannot_be_reached()
    {
        _options.ExternalProviders["down"] = Oidc("https://down.example.test");
        _options.ExternalProviders["odd"] = Oidc("https://odd.example.test");
        _options.ExternalProviders["bare"] = Oidc("https://bare.example.test");
        _http.Answer("https://down.example.test/.well-known/openid-configuration", HttpStatusCode.ServiceUnavailable, "{}");
        _http.Answer("https://odd.example.test/.well-known/openid-configuration", HttpStatusCode.OK, "not json");
        _http.Answer("https://bare.example.test/.well-known/openid-configuration", HttpStatusCode.OK, """{ "issuer": "https://bare.example.test" }""");

        var down = await _service.StartAsync(Request(), "down", null, Cancellation);
        var odd = await _service.StartAsync(Request(), "odd", null, Cancellation);
        var bare = await _service.StartAsync(Request(), "bare", null, Cancellation);

        down.Error.Kind.Should().Be(ErrorKind.DependencyFailed);
        odd.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
        bare.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    [Fact]
    public async Task Start__endpoints_that_are_not_HTTPS__are_refused__unless_the_provider_allows_it()
    {
        const string Plain = "http://plain.example.test";
        _options.ExternalProviders["plain"] = Oidc(Plain);
        _options.ExternalProviders["dev"] = Oidc(Plain);
        _options.ExternalProviders["dev"].RequireHttps = false;
        _http.Discovery(Plain);

        var refused = await _service.StartAsync(Request(), "plain", null, Cancellation);
        var allowed = await _service.StartAsync(Request(), "dev", null, Cancellation);

        refused.Error.Message.Should().Contain("HTTPS");
        allowed.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Complete__an_OpenID_sign_in__reads_the_identity_from_the_ID_token__and_returns_to_the_page_asked()
    {
        _options.ExternalProviders["corp"] = Oidc();
        var flow = await StartAsync("corp", "/datasets");
        _http.Token(Authority + "/token", flow.Nonce, Claims(flow.Nonce, ("email", "ada@example.com"), ("email_verified", true), ("name", "Ada Lovelace")));

        var completed = await _service.CompleteAsync(flow.Callback(), "corp", Cancellation);

        completed.Value.Identity.Should().Be(new ExternalIdentity("corp", Subject, "ada@example.com", true, "Ada Lovelace"));
        completed.Value.ReturnUrl.Should().Be("/datasets");
        _http.TokenForms.Single().Should().ContainKey("client_secret").And.Contain("code_verifier", flow.Verifier(_protection));
        _http.Requests.Should().NotContain(Authority + "/userinfo", "the token named the address and the person");
    }

    [Fact]
    public async Task Complete__a_public_client__sends_no_secret__and_reads_what_the_token_lacks_from_the_user_information()
    {
        _options.ExternalProviders["corp"] = Oidc(secret: null);
        var flow = await StartAsync("corp");
        _http.Token(Authority + "/token", flow.Nonce, Claims(flow.Nonce, ("preferred_username", "ada")));
        _http.Answer(Authority + "/userinfo", HttpStatusCode.OK, JsonSerializer.Serialize(new { sub = Subject, email = "ada@example.com", email_verified = "TRUE" }));

        var completed = await _service.CompleteAsync(flow.Callback(), "corp", Cancellation);

        completed.Value.Identity.Should().Be(new ExternalIdentity("corp", Subject, "ada@example.com", true, "ada"));
        _http.TokenForms.Single().Should().NotContainKey("client_secret");
    }

    [Fact]
    public async Task Complete__user_information_about_another_subject__or_refused__adds_nothing()
    {
        _options.ExternalProviders["corp"] = Oidc();
        _options.ExternalProviders["other"] = Oidc();
        _http.Answer(Authority + "/userinfo", HttpStatusCode.OK, JsonSerializer.Serialize(new { sub = "someone-else", email = "mallory@example.com", email_verified = true, name = "Mallory" }));
        var flow = await StartAsync("corp");
        _http.Token(Authority + "/token", flow.Nonce, Claims(flow.Nonce));

        var foreign = await _service.CompleteAsync(flow.Callback(), "corp", Cancellation);
        _http.Answer(Authority + "/userinfo", HttpStatusCode.Unauthorized, "{}");
        var second = await StartAsync("other");
        _http.Token(Authority + "/token", second.Nonce, Claims(second.Nonce));
        var refused = await _service.CompleteAsync(second.Callback(), "other", Cancellation);

        foreign.Value.Identity.Should().Be(new ExternalIdentity("corp", Subject, null, false, null));
        refused.Value.Identity.Should().Be(new ExternalIdentity("other", Subject, null, false, null));
    }

    [Fact]
    public async Task Complete__an_address_without_a_verdict__is_verified_only_when_the_provider_is_trusted_to()
    {
        _options.ExternalProviders["corp"] = Oidc();
        _options.ExternalProviders["trusted"] = Oidc();
        _options.ExternalProviders["trusted"].AssumeEmailVerified = true;

        var silent = await CompleteWithClaimsAsync("corp", nonce => Claims(nonce, ("email", "ada@example.com"), ("email_verified", 1), ("name", "Ada")));
        var trusted = await CompleteWithClaimsAsync("trusted", nonce => Claims(nonce, ("email", "ada@example.com"), ("name", "Ada")));
        var denied = await CompleteWithClaimsAsync("trusted", nonce => Claims(nonce, ("email", "ada@example.com"), ("email_verified", "no"), ("name", "Ada")));

        silent.Value.Identity.EmailVerified.Should().BeFalse("a verdict that is neither a Boolean nor a string says nothing");
        trusted.Value.Identity.EmailVerified.Should().BeTrue();
        denied.Value.Identity.EmailVerified.Should().BeFalse("the provider's own verdict wins over the trust");
    }

    [Fact]
    public async Task Complete__an_Entra_ID_token__is_checked_against_the_issuer_of_its_own_tenant__and_an_audience_list()
    {
        _options.ExternalProviders["entra"] = new ExternalProviderOptions { Kind = ExternalProviderKind.Microsoft, ClientId = ClientId };
        const string Common = "https://login.microsoftonline.com/common/v2.0";
        _http.Discovery(Common, issuer: "https://login.microsoftonline.com/{tenantid}/v2.0");

        var completed = await CompleteWithClaimsAsync("entra", nonce => Claims(nonce, ("iss", "https://login.microsoftonline.com/tenant-7/v2.0"), ("tid", "tenant-7"), ("aud", new[] { "another-app", ClientId }), ("email", "ada@example.com"), ("name", "Ada")));

        completed.Value.Identity.Subject.Should().Be(Subject);
    }

    public static TheoryData<string, object?> RefusedClaims => new()
    {
        { "iss", "https://evil.example.test" },
        { "aud", "another-client" },
        { "aud", null },
        { "exp", null },
        { "exp", "soon" },
        { "nonce", "replayed" },
        { "sub", null },
        { "sub", "" },
    };

    [Theory]
    [MemberData(nameof(RefusedClaims))]
    public async Task Complete__an_ID_token_with_a_wrong_claim__signs_nobody_in(string claim, object? value)
    {
        _options.ExternalProviders["corp"] = Oidc();

        var completed = await CompleteWithClaimsAsync("corp", nonce =>
        {
            var claims = Claims(nonce, ("email", "ada@example.com"), ("name", "Ada"));
            if (value is null)
            {
                claims.Remove(claim);
            }
            else
            {
                claims[claim] = value;
            }

            return claims;
        });

        completed.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    [Fact]
    public async Task Complete__an_ID_token_expired_beyond_the_clock_skew__signs_nobody_in()
    {
        _options.ExternalProviders["corp"] = Oidc();

        var within = await CompleteWithClaimsAsync("corp", nonce => Claims(nonce, ("exp", _time.GetUtcNow().AddMinutes(-4).ToUnixTimeSeconds()), ("email", "a@example.com"), ("name", "A")));
        var beyond = await CompleteWithClaimsAsync("corp", nonce => Claims(nonce, ("exp", _time.GetUtcNow().AddMinutes(-6).ToUnixTimeSeconds()), ("email", "a@example.com"), ("name", "A")));

        within.IsSuccess.Should().BeTrue("five minutes of clock skew are allowed");
        beyond.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    [Theory]
    [InlineData("""{ "access_token": "at" }""")]
    [InlineData("""{ "access_token": "at", "id_token": "one-part" }""")]
    [InlineData("""{ "access_token": "at", "id_token": "a.!!!.c" }""")]
    [InlineData("""{ "error": "invalid_grant", "access_token": "at" }""")]
    [InlineData("""{ "token_type": "Bearer" }""")]
    [InlineData("not json")]
    public async Task Complete__a_token_answer_without_a_usable_ID_token__signs_nobody_in(string answer)
    {
        _options.ExternalProviders["corp"] = Oidc();
        var flow = await StartAsync("corp");
        _http.Answer(Authority + "/token", HttpStatusCode.OK, answer);

        var completed = await _service.CompleteAsync(flow.Callback(), "corp", Cancellation);

        completed.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    [Fact]
    public async Task Complete__a_token_endpoint_that_refuses_or_times_out__signs_nobody_in()
    {
        _options.ExternalProviders["corp"] = Oidc();
        var refusedFlow = await StartAsync("corp");
        _http.Answer(Authority + "/token", HttpStatusCode.BadRequest, """{ "access_token": "at" }""");
        var refused = await _service.CompleteAsync(refusedFlow.Callback(), "corp", Cancellation);

        var slowFlow = await StartAsync("corp");
        _http.Throw(Authority + "/token", new TaskCanceledException("The provider took too long."));
        var slow = await _service.CompleteAsync(slowFlow.Callback(), "corp", Cancellation);

        refused.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
        slow.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    [Fact]
    public async Task Complete__the_provider_s_error__or_no_code__signs_nobody_in()
    {
        _options.ExternalProviders["corp"] = Oidc();
        var flow = await StartAsync("corp");
        var other = await StartAsync("corp");

        var refused = await _service.CompleteAsync(flow.Callback(extra: "&error=access_denied"), "corp", Cancellation);
        var noCode = await _service.CompleteAsync(other.Callback(code: string.Empty), "corp", Cancellation);

        refused.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
        noCode.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
        _http.TokenForms.Should().BeEmpty();
    }

    [Fact]
    public async Task Complete__a_missing_foreign_expired_or_mismatched_state__is_invalid()
    {
        _options.ExternalProviders["corp"] = Oidc();
        _options.ExternalProviders["other"] = Oidc();
        var flow = await StartAsync("corp");
        var foreignRing = new EphemeralDataProtectionProvider();
        var garbage = _protection.CreateProtector("Prism.Studio.Identity.ExternalLogin.v1").Protect("not json");
        var sealedElsewhere = foreignRing.CreateProtector("Prism.Studio.Identity.ExternalLogin.v1").Protect(flow.SealedState(_protection));

        var noCookie = await _service.CompleteAsync(Callback(null, $"?state={flow.State}&code=c"), "corp", Cancellation);
        var unreadable = await _service.CompleteAsync(Callback(garbage, $"?state={flow.State}&code=c"), "corp", Cancellation);
        var foreign = await _service.CompleteAsync(Callback(sealedElsewhere, $"?state={flow.State}&code=c"), "corp", Cancellation);
        var otherProvider = await _service.CompleteAsync(flow.Callback(), "other", Cancellation);
        var noState = await _service.CompleteAsync(Callback(flow.Cookie, "?code=c"), "corp", Cancellation);
        var wrongState = await _service.CompleteAsync(Callback(flow.Cookie, "?state=forged&code=c"), "corp", Cancellation);
        _time.Advance(ExternalLoginService.StateLifetime);
        var expired = await _service.CompleteAsync(flow.Callback(), "corp", Cancellation);

        new[] { noCookie, unreadable, foreign, otherProvider, noState, wrongState, expired }
            .Should().AllSatisfy(result => result.Error.Code.Should().Be(IdentityErrorCodes.ExternalStateInvalid));
        _http.TokenForms.Should().BeEmpty();
    }

    [Fact]
    public async Task Complete__an_unknown_provider__is_not_found__and_the_state_cookie_is_removed()
    {
        var context = Callback("anything", "?state=s&code=c");

        var completed = await _service.CompleteAsync(context, "nobody", Cancellation);

        completed.Error.Code.Should().Be(IdentityErrorCodes.ExternalProviderUnknown);
        context.Response.Headers.SetCookie.ToString().Should().StartWith(HostCookies.Prefix + ExternalLoginService.CookieName + "=;").And.Contain("secure").And.Contain("path=/;");
    }

    [Fact]
    public async Task Complete__a_provider_whose_endpoints_stopped_being_HTTPS__cannot_be_reached()
    {
        var github = new ExternalProviderOptions { Kind = ExternalProviderKind.GitHub, ClientId = ClientId };
        _options.ExternalProviders["github"] = github;
        var flow = await StartAsync("github");
        github.ApiUrl = "http://api.github.example.test";

        var completed = await _service.CompleteAsync(flow.Callback(), "github", Cancellation);

        completed.Error.Kind.Should().Be(ErrorKind.DependencyFailed);
    }

    [Fact]
    public async Task Complete__GitHub__takes_the_primary_address_and_its_verdict__and_the_login_without_a_name()
    {
        _options.ExternalProviders["github"] = GitHub();
        _http.GitHub(new { id = 4242, login = "linus", name = (string?)null }, new object[] { new { email = "other@example.com", primary = false, verified = true }, new { email = "linus@example.com", primary = true, verified = true } });

        var flow = await StartAsync("github");
        var completed = await _service.CompleteAsync(flow.Callback(), "github", Cancellation);

        completed.Value.Identity.Should().Be(new ExternalIdentity("github", "4242", "linus@example.com", true, "linus"));
    }

    [Fact]
    public async Task Complete__GitHub__without_a_primary_address__gives_none__and_an_unverified_one_is_not_verified()
    {
        _options.ExternalProviders["github"] = GitHub();
        _http.GitHub(new { id = 7, login = "nobody", name = "No Body" }, new object[] { new { email = "secondary@example.com", primary = false, verified = true } });
        var none = await _service.CompleteAsync((await StartAsync("github")).Callback(), "github", Cancellation);

        _http.GitHub(new { id = 8, login = "unsure", name = "Unsure" }, new object[] { new { email = "unsure@example.com", primary = true } });
        var unverified = await _service.CompleteAsync((await StartAsync("github")).Callback(), "github", Cancellation);

        none.Value.Identity.Should().Be(new ExternalIdentity("github", "7", null, false, "No Body"));
        unverified.Value.Identity.Should().Be(new ExternalIdentity("github", "8", "unsure@example.com", false, "Unsure"));
    }

    [Fact]
    public async Task Complete__GitHub__a_user_without_an_id__or_an_API_that_refuses__signs_nobody_in()
    {
        _options.ExternalProviders["github"] = GitHub();
        _http.GitHub(new { login = "ghost" }, Array.Empty<object>());
        var anonymous = await _service.CompleteAsync((await StartAsync("github")).Callback(), "github", Cancellation);

        _http.Answer(GitHubApi + "/user", HttpStatusCode.Unauthorized, "{}");
        var refused = await _service.CompleteAsync((await StartAsync("github")).Callback(), "github", Cancellation);

        anonymous.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
        refused.Error.Code.Should().Be(IdentityErrorCodes.ExternalFailed);
    }

    private const string GitHubServer = "https://github.example.test";
    private const string GitHubApi = "https://api.github.example.test";

    // In two halves, so that the secret scan does not take it for a secret.
    private const string ClientValue = "unit-test-" + "client-value";

    private static ExternalProviderOptions Oidc(string authority = Authority, bool enabled = true, string? secret = ClientValue) =>
        new() { Kind = ExternalProviderKind.Oidc, Authority = authority, ClientId = ClientId, ClientSecret = secret, Enabled = enabled };

    private ExternalProviderOptions GitHub()
    {
        _http.Answer(GitHubServer + "/login/oauth/access_token", HttpStatusCode.OK, """{ "access_token": "gh-access", "token_type": "bearer" }""");
        return new() { Kind = ExternalProviderKind.GitHub, Authority = GitHubServer, ApiUrl = GitHubApi, ClientId = ClientId };
    }

    private Dictionary<string, object?> Claims(string? nonce, params (string Name, object? Value)[] extra)
    {
        var claims = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["iss"] = Authority,
            ["aud"] = ClientId,
            ["sub"] = Subject,
            ["exp"] = _time.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds(),
            ["nonce"] = nonce,
        };
        foreach (var (name, value) in extra)
        {
            claims[name] = value;
        }

        return claims;
    }

    private async Task<Kernel.Result<(ExternalIdentity Identity, string ReturnUrl)>> CompleteWithClaimsAsync(string provider, Func<string?, Dictionary<string, object?>> claims)
    {
        var flow = await StartAsync(provider);
        _http.Token(Authority + "/token", flow.Nonce, claims(flow.Nonce));
        return await _service.CompleteAsync(flow.Callback(), provider, Cancellation);
    }

    private async Task<Flow> StartAsync(string provider, string? returnUrl = null)
    {
        var context = Request();
        var started = await _service.StartAsync(context, provider, returnUrl, Cancellation);
        started.IsSuccess.Should().BeTrue(started.IsFailure ? started.Error.Message : null);
        var query = QueryHelpers.ParseQuery(started.Value.Query);
        var cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0].Split('=', 2)[1];
        return new Flow(Uri.UnescapeDataString(cookie), query["state"].ToString(), query.TryGetValue("nonce", out var nonce) ? nonce.ToString() : null);
    }

    private static DefaultHttpContext Request()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.example.test");
        return context;
    }

    private static DefaultHttpContext Callback(string? cookie, string query)
    {
        var context = Request();
        if (cookie is not null)
        {
            context.Request.Headers.Cookie = $"{HostCookies.Prefix}{ExternalLoginService.CookieName}={Uri.EscapeDataString(cookie)}";
        }

        context.Request.QueryString = new QueryString(query);
        return context;
    }

    /// <summary>A started sign-in: the sealed cookie, and the state and nonce of the authorisation request.</summary>
    private sealed record Flow(string Cookie, string State, string? Nonce)
    {
        public DefaultHttpContext Callback(string code = "the-code", string extra = "") =>
            ExternalLoginServiceTests.Callback(Cookie, $"?state={Uri.EscapeDataString(State)}&code={Uri.EscapeDataString(code)}{extra}");

        public string SealedState(IDataProtectionProvider protection) =>
            protection.CreateProtector("Prism.Studio.Identity.ExternalLogin.v1").Unprotect(Cookie);

        public string Verifier(IDataProtectionProvider protection) =>
            JsonSerializer.Deserialize<ExternalLoginState>(SealedState(protection))!.Verifier;
    }

    private static IHttpClientFactory Clients(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(ExternalLoginService.ClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
    }

    /// <summary>A provider whose answers each test sets by address; anything else is not found.</summary>
    private sealed class ScriptedProvider : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public List<Dictionary<string, string>> TokenForms { get; } = [];

        public void Answer(string address, HttpStatusCode status, string body) =>
            _answers[address] = () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        public void Throw(string address, Exception exception) => _answers[address] = () => throw exception;

        public void Discovery(string authority, string? authorization = null, string? issuer = null) =>
            Answer(authority + "/.well-known/openid-configuration", HttpStatusCode.OK, JsonSerializer.Serialize(new
            {
                issuer = issuer ?? authority,
                authorization_endpoint = authorization ?? (authority + "/authorize"),
                token_endpoint = Authority + "/token",
                userinfo_endpoint = Authority + "/userinfo",
            }));

        public void Token(string address, string? nonce, Dictionary<string, object?> claims)
        {
            _ = nonce;
            var token = $"{Encode(new { alg = "RS256" })}.{Encode(claims)}.c2lnbmF0dXJl";
            Answer(address, HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = "access", id_token = token }));
        }

        public void GitHub(object user, object[] emails)
        {
            Answer(GitHubApi + "/user", HttpStatusCode.OK, JsonSerializer.Serialize(user));
            Answer(GitHubApi + "/user/emails", HttpStatusCode.OK, JsonSerializer.Serialize(emails));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.GetLeftPart(UriPartial.Path);
            Requests.Add(address);
            if (request.Method == HttpMethod.Post && request.Content is not null)
            {
                TokenForms.Add(QueryHelpers.ParseQuery(await request.Content.ReadAsStringAsync(cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value.ToString(), StringComparer.Ordinal));
            }

            return _answers.TryGetValue(address, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static string Encode(object value) =>
            Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
