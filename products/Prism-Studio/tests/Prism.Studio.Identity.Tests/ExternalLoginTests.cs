using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Dispatching;
using Prism.Studio.Infrastructure.Persistence;
using Prism.Studio.Infrastructure.Tenancy;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// External sign-in (FR-ID-003) against a scripted OpenID Connect provider and a scripted GitHub: the code flow with
/// PKCE creates a user or links the account of a verified address, an unverified address and a foreign state are
/// refused, and a disabled provider is neither offered nor started.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class ExternalLoginTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Password = "a long enough passphrase";

    private readonly FakeIdentityProvider _provider = new();
    private WebApplication _app = null!;
    private string _database = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await IdentityHarness.MigratedDatabaseAsync(server);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        const string Providers = "Prism:Studio:Identity:ExternalProviders";
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:prismrag"] = _database,
            ["Prism:Studio:Identity:Registration"] = "Open",
            [$"{Providers}:corp:Kind"] = "Oidc",
            [$"{Providers}:corp:DisplayName"] = "Corporate sign-in",
            [$"{Providers}:corp:Authority"] = FakeIdentityProvider.Authority,
            [$"{Providers}:corp:ClientId"] = FakeIdentityProvider.ClientId,
            [$"{Providers}:corp:ClientSecret"] = FakeIdentityProvider.ClientSecret,
            [$"{Providers}:github:Kind"] = "GitHub",
            [$"{Providers}:github:Authority"] = FakeIdentityProvider.GitHubServer,
            [$"{Providers}:github:ApiUrl"] = FakeIdentityProvider.GitHubApi,
            [$"{Providers}:github:ClientId"] = FakeIdentityProvider.ClientId,
            [$"{Providers}:github:ClientSecret"] = FakeIdentityProvider.ClientSecret,
            [$"{Providers}:retired:Kind"] = "Oidc",
            [$"{Providers}:retired:Authority"] = FakeIdentityProvider.Authority,
            [$"{Providers}:retired:ClientId"] = FakeIdentityProvider.ClientId,
            [$"{Providers}:retired:Enabled"] = "false",
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddPrismRagTenancy();
        builder.Services.AddPrismRagPersistence(builder.Configuration, checkSchemaVersion: false);
        builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
        builder.Services.Replace(ServiceDescriptor.Singleton<IEmailSender>(new RecordingEmailSender(configured: false)));
        builder.Services.AddHttpClient(ExternalLoginService.ClientName).ConfigurePrimaryHttpMessageHandler(() => _provider);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapIdentityEndpoints();
        await _app.StartAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _provider.Dispose();
        using var connection = new Npgsql.NpgsqlConnection(_database);
        Npgsql.NpgsqlConnection.ClearPool(connection);
    }

    [Fact]
    public async Task Code_flow_with_PKCE__creates_a_user_with_a_confirmed_address__and_signs_them_in()
    {
        using var browser = Browser();
        var person = new FakePerson("subject-ada", "ada@example.com", EmailVerified: true, "Ada Lovelace");

        var start = await browser.GetAsync("/api/v1/auth/oidc/corp?return=%2Fdatasets");
        var authorization = start.Headers.Location!;
        var query = QueryHelpers.ParseQuery(authorization.Query);
        var callback = await browser.GetAsync(_provider.Authorize(authorization, person).PathAndQuery);
        var me = await browser.GetAsync("/api/v1/me");

        start.StatusCode.Should().Be(HttpStatusCode.Redirect);
        authorization.GetLeftPart(UriPartial.Path).Should().Be(FakeIdentityProvider.Authority + "/authorize");
        query["code_challenge_method"].ToString().Should().Be("S256");
        query["code_challenge"].ToString().Should().NotBeEmpty();
        query["state"].ToString().Should().NotBeEmpty();
        query["nonce"].ToString().Should().NotBeEmpty();
        query["scope"].ToString().Should().Be("openid email profile");
        callback.StatusCode.Should().Be(HttpStatusCode.Redirect);
        callback.Headers.Location!.OriginalString.Should().Be("/datasets");
        browser.Cookie(HostCookies.Prefix + SessionCookie.Name).Should().NotBeNull();
        _provider.TokenRequests.Single()["code_verifier"].Should().HaveLength(86, "the verifier is 64 random bytes, base64url-encoded");
        var profile = (await me.Content.ReadFromJsonAsync<MeView>(Cancellation))!;
        (profile.Email, profile.Name).Should().Be(("ada@example.com", "Ada Lovelace"));
        (await CountAsync("SELECT count(*) FROM users WHERE email_confirmed AND email = 'ada@example.com'")).Should().Be(1);
        (await CountAsync("SELECT count(*) FROM user_logins WHERE provider = 'corp' AND provider_subject = 'subject-ada'")).Should().Be(1);
        (await CountAsync("SELECT count(*) FROM users WHERE password_hash IS NULL AND email = 'ada@example.com'")).Should().Be(1, "an account opened by a provider has no password");
    }

    [Fact]
    public async Task An_existing_address__is_linked_instead_of_duplicated__and_the_link_signs_in_again()
    {
        var existing = await RegisterAsync("grace@example.com", "Grace");
        var person = new FakePerson("subject-grace", "Grace@Example.com", EmailVerified: true, "Grace Hopper");

        using var first = Browser();
        await SignInExternallyAsync(first, "corp", person);
        var linked = (await (await first.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<MeView>(Cancellation))!;
        using var second = Browser();
        await SignInExternallyAsync(second, "corp", person with { Email = "renamed@example.com" });
        var again = (await (await second.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<MeView>(Cancellation))!;

        linked.Id.Should().Be(existing.Value);
        (await CountAsync("SELECT count(*) FROM users WHERE email_confirmed AND email = 'grace@example.com'")).Should().Be(1, "the provider verified the address");
        again.Id.Should().Be(existing.Value, "the provider's subject is linked to the account, whatever address it gives later");
        (await CountAsync("SELECT count(*) FROM users WHERE email = 'grace@example.com'")).Should().Be(1);
        (await CountAsync("SELECT count(*) FROM user_logins WHERE provider_subject = 'subject-grace'")).Should().Be(1);
    }

    [Fact]
    public async Task An_unverified_address__creates_and_links_nothing()
    {
        await RegisterAsync("victim@example.com", "Victim");
        using var unverified = Browser();
        using var silent = Browser();

        var refused = await SignInExternallyAsync(unverified, "corp", new FakePerson("subject-mallory", "victim@example.com", EmailVerified: false, "Mallory"));
        var unsaid = await SignInExternallyAsync(silent, "corp", new FakePerson("subject-trudy", "trudy@example.com", EmailVerified: null, "Trudy"));

        refused.Headers.Location!.OriginalString.Should().Be($"/sign-in?error={IdentityErrorCodes.ExternalEmailUnverified}");
        unsaid.Headers.Location!.OriginalString.Should().Be($"/sign-in?error={IdentityErrorCodes.ExternalEmailUnverified}", "an address the provider says nothing about is not trusted unless the operator says so");
        unverified.Cookie(HostCookies.Prefix + SessionCookie.Name).Should().BeNull();
        silent.Cookie(HostCookies.Prefix + SessionCookie.Name).Should().BeNull();
        (await CountAsync("SELECT count(*) FROM user_logins")).Should().Be(0);
        (await CountAsync("SELECT count(*) FROM users WHERE email = 'trudy@example.com'")).Should().Be(0);
    }

    [Fact]
    public async Task A_state_that_does_not_match__is_refused__as_is_a_callback_in_another_browser()
    {
        var person = new FakePerson("subject-eve", "eve@example.com", EmailVerified: true, "Eve");
        using var browser = Browser();
        var start = await browser.GetAsync("/api/v1/auth/oidc/corp");
        var callback = _provider.Authorize(start.Headers.Location!, person);
        var tampered = QueryHelpers.AddQueryString(callback.AbsolutePath, new Dictionary<string, string?>
        {
            ["code"] = QueryHelpers.ParseQuery(callback.Query)["code"].ToString(),
            ["state"] = "not-the-state",
        });

        var forged = await browser.GetAsync(tampered);
        using var other = Browser();
        var start2 = await browser.GetAsync("/api/v1/auth/oidc/corp");
        var elsewhere = await other.GetAsync(_provider.Authorize(start2.Headers.Location!, person).PathAndQuery);

        forged.Headers.Location!.OriginalString.Should().Be($"/sign-in?error={IdentityErrorCodes.ExternalStateInvalid}");
        elsewhere.Headers.Location!.OriginalString.Should().Be($"/sign-in?error={IdentityErrorCodes.ExternalStateInvalid}", "the state lives in the cookie of the browser that started");
        browser.Cookie(HostCookies.Prefix + SessionCookie.Name).Should().BeNull();
        other.Cookie(HostCookies.Prefix + SessionCookie.Name).Should().BeNull();
        _provider.TokenRequests.Should().BeEmpty("no code is exchanged for a sign-in that did not start here");
        (await CountAsync("SELECT count(*) FROM users WHERE email = 'eve@example.com'")).Should().Be(0);
    }

    [Fact]
    public async Task A_disabled_provider__is_not_offered_and_cannot_start()
    {
        using var browser = Browser();

        var offered = (await (await browser.GetAsync("/api/v1/auth/options")).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Cancellation)).GetProperty("providers").EnumerateArray().Select(provider => (provider.GetProperty("id").GetString(), provider.GetProperty("name").GetString())).ToList();
        var retired = await browser.GetAsync("/api/v1/auth/oidc/retired");
        var unknown = await browser.GetAsync("/api/v1/auth/oidc/nobody");
        var offsite = await browser.GetAsync("/api/v1/auth/oidc/corp?return=https%3A%2F%2Fevil.example.com");

        offered.Should().Equal(("corp", "Corporate sign-in"), ("github", "GitHub"));
        retired.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        offsite.StatusCode.Should().Be(HttpStatusCode.Redirect);
        ExternalLoginService.SafeReturnUrl("https://evil.example.com").Should().Be("/");
        ExternalLoginService.SafeReturnUrl("//evil.example.com/x").Should().Be("/");
        ExternalLoginService.SafeReturnUrl("/agents?tab=runs").Should().Be("/agents?tab=runs");
    }

    [Fact]
    public async Task GitHub__signs_in_with_the_primary_address_when_it_is_verified()
    {
        using var verified = Browser();
        using var unverified = Browser();

        var signedIn = await SignInExternallyAsync(verified, "github", new FakePerson("4242", "linus@example.com", EmailVerified: true, "Linus"));
        var profile = (await (await verified.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<MeView>(Cancellation))!;
        var refused = await SignInExternallyAsync(unverified, "github", new FakePerson("4343", "unverified@example.com", EmailVerified: false, "Unverified"));

        signedIn.Headers.Location!.OriginalString.Should().Be("/");
        (profile.Email, profile.Name).Should().Be(("linus@example.com", "Linus"));
        refused.Headers.Location!.OriginalString.Should().Be($"/sign-in?error={IdentityErrorCodes.ExternalEmailUnverified}");
        _provider.TokenRequests.Should().OnlyContain(request => request.ContainsKey("code_verifier"));
    }

    private BrowserClient Browser()
    {
        var client = _app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        return new BrowserClient(client);
    }

    private async Task<HttpResponseMessage> SignInExternallyAsync(BrowserClient browser, string provider, FakePerson person)
    {
        var start = await browser.GetAsync($"/api/v1/auth/oidc/{provider}");
        start.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return await browser.GetAsync(_provider.Authorize(start.Headers.Location!, person).PathAndQuery);
    }

    private async Task<Prism.Studio.Kernel.Ids.UserId> RegisterAsync(string email, string name)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var registered = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new RegisterUserCommand(email, Password, name), Cancellation);
        return registered.Value.Created!.Value;
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_database);
        await connection.OpenAsync(Cancellation);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Cancellation), System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>What the tests read of the client's <c>Me</c> (L09).</summary>
internal sealed record MeView(Guid Id, string Email, string Name);
