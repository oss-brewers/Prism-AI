using System.Net;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Endpoints;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The names and attributes of every cookie the host issues and clears (D-R1-07): with the <c>__Host-</c> prefix, and
/// so <c>Secure</c>, <c>Path=/</c> and no <c>Domain</c>, where plain HTTP is not allowed; unprefixed, over plain HTTP,
/// where the deployment opts in to it. The flow passes through the anti-forgery cookie, the session cookie, the
/// sign-in waiting for a second factor, a passkey ceremony and sign-out.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class HostCookieTests(PostgresFixture server)
{
    private static readonly string[] _names =
    [
        AuthEndpoints.AntiforgeryCookie,
        SessionCookie.Name,
        MfaCookies.Pending,
        MfaCookies.Ceremony,
    ];

    [Fact]
    public async Task Where_plain_HTTP_is_not_allowed__every_cookie__takes_the_Host_prefix_and_meets_its_rules()
    {
        await using var host = await IdentityApiHost.StartAsync(server);

        var all = await IssueEveryCookieAsync(host);
        var cookies = all.Where(cookie => NameOf(cookie) != ReadableForgery).ToList();

        // The forgery token's readable half (L08, section 1.1) keeps its plain name, which the web client reads; it is secure, strict and readable.
        all.Where(cookie => NameOf(cookie) == ReadableForgery).Should().NotBeEmpty().And.AllSatisfy(cookie =>
            AttributesOf(cookie).Should().Contain("SECURE").And.Contain("SAMESITE=STRICT").And.NotContain("HTTPONLY"));
        cookies.Select(NameOf).Distinct().Should().BeEquivalentTo(_names.Select(name => HostCookies.Prefix + name));
        cookies.Should().AllSatisfy(cookie =>
        {
            var attributes = AttributesOf(cookie);
            attributes.Should().Contain("SECURE", "a __Host- cookie must be secure: {0}", cookie);
            attributes.Should().Contain("PATH=/", "a __Host- cookie must be on the whole site: {0}", cookie);
            attributes.Should().NotContain(attribute => attribute.StartsWith("DOMAIN=", StringComparison.Ordinal), "a __Host- cookie names no domain: {0}", cookie);
            attributes.Should().Contain("HTTPONLY");
        });
    }

    [Fact]
    public async Task Where_plain_HTTP_is_allowed__the_cookies_keep_their_names__and_a_session_works_over_HTTP()
    {
        await using var host = await IdentityApiHost.StartAsync(server, allowPlainHttp: true);

        var cookies = (await IssueEveryCookieAsync(host)).Where(cookie => NameOf(cookie) != ReadableForgery).ToList();

        host.BaseAddress.Should().StartWith("http://");
        cookies.Select(NameOf).Distinct().Should().BeEquivalentTo(_names);
        cookies.Should().AllSatisfy(cookie =>
        {
            AttributesOf(cookie).Should().NotContain("SECURE", "a browser would drop a secure cookie set over plain HTTP: {0}", cookie);
            AttributesOf(cookie).Should().Contain("HTTPONLY");
        });
    }

    /// <summary>Signs up, sets up a second factor, signs in with it, begins a passkey ceremony and signs out; returns every cookie set.</summary>
    private static async Task<IReadOnlyList<string>> IssueEveryCookieAsync(IdentityApiHost host)
    {
        var account = await host.SignUpAsync("Cookie jar");
        var (_, codes) = await IdentityApiHost.EnrolTotpAsync(account.Browser);
        var (browser, password) = await host.SignInAsync(account.Email);
        var finished = await browser.PostAsync("/api/v1/auth/mfa", new { method = "recovery", code = codes[0] });
        await browser.RefreshAntiforgeryAsync();
        var ceremony = await browser.PostAsync("/api/v1/me/passkeys/options", null);
        var signedOut = await browser.PostAsync("/api/v1/auth/sign-out", null);
        var me = await browser.GetAsync("/api/v1/me");

        password.StatusCode.Should().Be(HttpStatusCode.OK);
        (await IdentityApiHost.ReadAsync<System.Text.Json.JsonElement>(password)).GetProperty("mfaRequired").GetBoolean().Should().BeTrue();
        finished.StatusCode.Should().Be(HttpStatusCode.OK);
        ceremony.StatusCode.Should().Be(HttpStatusCode.OK);
        signedOut.StatusCode.Should().Be(HttpStatusCode.NoContent);
        me.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        return [.. account.Browser.SetCookies, .. browser.SetCookies];
    }

    private const string ReadableForgery = "prism-studio-csrf";

    private static string NameOf(string setCookie) => setCookie[..setCookie.IndexOf('=', StringComparison.Ordinal)];

    private static string[] AttributesOf(string setCookie) =>
        [.. setCookie.Split(';').Skip(1).Select(attribute => attribute.Trim().ToUpperInvariant())];
}
