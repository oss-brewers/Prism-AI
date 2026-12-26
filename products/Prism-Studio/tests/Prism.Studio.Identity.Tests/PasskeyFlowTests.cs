using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// Passkeys through ASP.NET Core Identity's passkey handler (FR-ID-005, WP-10.1), registered and asserted with a
/// software authenticator over the routes, as a browser's WebAuthn calls would: registration with a <c>none</c>
/// attestation, the assertion that finishes a sign-in, and the refusals of another site's origin, a replayed counter,
/// another user's ceremony and a removed passkey. The browser tier's virtual authenticator is not used: the component
/// tier checks the ceremony end to end against the framework's verification, which is what the platform adds.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class PasskeyFlowTests(PostgresFixture server) : IAsyncLifetime
{
    private IdentityApiHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await IdentityApiHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Registration_and_assertion__a_passkey_finishes_a_sign_in()
    {
        using var authenticator = new SoftwareAuthenticator();
        var account = await _host.SignUpAsync("Keyholder");

        var options = await OptionsAsync(account.Browser, "/api/v1/me/mfa/passkeys/options");
        var registered = await account.Browser.PostAsync("/api/v1/me/mfa/passkeys", new { credential = authenticator.Register(options), name = "Laptop" });
        var enrolment = await IdentityApiHost.ReadAsync<MfaEnrolmentResponse>(registered);
        await account.Browser.RefreshAntiforgeryAsync();
        var status = await IdentityApiHost.ReadAsync<MfaStatusResponse>(await account.Browser.GetAsync("/api/v1/me/mfa"));

        var (browser, password) = await _host.SignInAsync(account.Email);
        var methods = await IdentityApiHost.ReadAsync<SecondFactorMethodsResponse>(await browser.GetAsync("/api/v1/auth/second-factor"));
        var request = await OptionsAsync(browser, "/api/v1/auth/second-factor/passkey/options");
        var asserted = await browser.PostAsync("/api/v1/auth/second-factor/passkey", new { credential = authenticator.Assert(request) });
        var me = await browser.GetAsync("/api/v1/me");

        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        enrolment.Passkey!.Name.Should().Be("Laptop");
        enrolment.RecoveryCodes.Should().HaveCount(10, "a passkey as the first second factor issues the recovery codes");
        status.Passkeys.Should().ContainSingle().Which.Name.Should().Be("Laptop");
        options.GetProperty("rp").GetProperty("id").GetString().Should().Be("localhost");
        options.GetProperty("user").GetProperty("name").GetString().Should().Be(account.Email);
        (await IdentityApiHost.CodeOfAsync(password)).Should().Be(IdentityErrorCodes.SecondFactorRequired);
        methods.Methods.Should().Contain(SecondFactorMethods.Passkey);
        request.GetProperty("allowCredentials").EnumerateArray().Should().ContainSingle("the options allow only the user's own passkey");
        asserted.StatusCode.Should().Be(HttpStatusCode.NoContent, await asserted.Content.ReadAsStringAsync(Cancellation));
        me.StatusCode.Should().Be(HttpStatusCode.OK);
        (await IdentityApiHost.ReadAsync<MfaStatusResponse>(await browser.GetAsync("/api/v1/me/mfa"))).Passkeys.Single().LastUsedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Registration__from_another_sites_origin__is_refused()
    {
        using var authenticator = new SoftwareAuthenticator { Origin = "https://evil.example" };
        var account = await _host.SignUpAsync("Phished");

        var options = await OptionsAsync(account.Browser, "/api/v1/me/mfa/passkeys/options");
        var registered = await account.Browser.PostAsync("/api/v1/me/mfa/passkeys", new { credential = authenticator.Register(options) });

        registered.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IdentityApiHost.CodeOfAsync(registered)).Should().Be(IdentityErrorCodes.PasskeyInvalid);
    }

    [Fact]
    public async Task Registration__for_another_relying_party__is_refused()
    {
        using var authenticator = new SoftwareAuthenticator { RelyingParty = "evil.example" };
        var account = await _host.SignUpAsync("Elsewhere");

        var options = await OptionsAsync(account.Browser, "/api/v1/me/mfa/passkeys/options");
        var registered = await account.Browser.PostAsync("/api/v1/me/mfa/passkeys", new { credential = authenticator.Register(options) });

        (await IdentityApiHost.CodeOfAsync(registered)).Should().Be(IdentityErrorCodes.PasskeyInvalid);
    }

    [Fact]
    public async Task Registration__without_the_ceremonys_options__is_refused()
    {
        using var authenticator = new SoftwareAuthenticator();
        var account = await _host.SignUpAsync("Skipper");
        var options = await OptionsAsync(account.Browser, "/api/v1/me/mfa/passkeys/options");
        var credential = authenticator.Register(options);
        var replay = await account.Browser.PostAsync("/api/v1/me/mfa/passkeys", new { credential });

        var again = await account.Browser.PostAsync("/api/v1/me/mfa/passkeys", new { credential });

        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        (await IdentityApiHost.CodeOfAsync(again)).Should().Be(IdentityErrorCodes.PasskeyInvalid, "the ceremony's state is used once");
    }

    [Fact]
    public async Task Assertion__with_a_counter_not_above_the_last__is_refused_as_a_cloned_authenticator()
    {
        using var authenticator = new SoftwareAuthenticator();
        var account = await _host.SignUpAsync("Cloned");
        await RegisterAsync(account.Browser, authenticator);
        authenticator.SignCount = 5;
        await SignInWithPasskeyAsync(account.Email, authenticator);

        authenticator.SignCount = 3;
        var (browser, _) = await _host.SignInAsync(account.Email);
        var request = await OptionsAsync(browser, "/api/v1/auth/second-factor/passkey/options");
        var cloned = await browser.PostAsync("/api/v1/auth/second-factor/passkey", new { credential = authenticator.Assert(request) });

        cloned.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await IdentityApiHost.CodeOfAsync(cloned)).Should().Be(IdentityErrorCodes.SecondFactorInvalid);
    }

    [Fact]
    public async Task Assertion__of_another_users_passkey__does_not_sign_in_the_waiting_user()
    {
        using var mine = new SoftwareAuthenticator();
        using var theirs = new SoftwareAuthenticator();
        var victim = await _host.SignUpAsync("Victim");
        var attacker = await _host.SignUpAsync("Attacker");
        await RegisterAsync(victim.Browser, mine);
        await RegisterAsync(attacker.Browser, theirs);

        var (browser, _) = await _host.SignInAsync(victim.Email);
        var request = await OptionsAsync(browser, "/api/v1/auth/second-factor/passkey/options");
        var foreign = await browser.PostAsync("/api/v1/auth/second-factor/passkey", new { credential = theirs.Assert(JsonSerializer.SerializeToElement(new { challenge = request.GetProperty("challenge").GetString() })) });

        foreign.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await browser.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Removing_the_last_passkey__lets_the_user_sign_in_with_the_password_alone()
    {
        using var authenticator = new SoftwareAuthenticator();
        var account = await _host.SignUpAsync("Remover");
        var passkey = await RegisterAsync(account.Browser, authenticator);

        var removed = await account.Browser.DeleteAsync($"/api/v1/me/mfa/passkeys/{passkey}");
        var missing = await account.Browser.DeleteAsync($"/api/v1/me/mfa/passkeys/{passkey}");
        var (_, password) = await _host.SignInAsync(account.Email);

        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await IdentityApiHost.CodeOfAsync(missing)).Should().Be(IdentityErrorCodes.PasskeyNotFound);
        password.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static async Task<JsonElement> OptionsAsync(BrowserClient browser, string path)
    {
        var answer = await IdentityApiHost.ReadAsync<PasskeyOptionsResponse>(await browser.PostAsync(path, null));
        return answer.Options;
    }

    private static async Task<Guid> RegisterAsync(BrowserClient browser, SoftwareAuthenticator authenticator)
    {
        var options = await OptionsAsync(browser, "/api/v1/me/mfa/passkeys/options");
        var enrolment = await IdentityApiHost.ReadAsync<MfaEnrolmentResponse>(await browser.PostAsync("/api/v1/me/mfa/passkeys", new { credential = authenticator.Register(options), name = "Key" }));
        await browser.RefreshAntiforgeryAsync();
        return enrolment.Passkey!.Id;
    }

    private async Task SignInWithPasskeyAsync(string email, SoftwareAuthenticator authenticator)
    {
        var (browser, _) = await _host.SignInAsync(email);
        var request = await OptionsAsync(browser, "/api/v1/auth/second-factor/passkey/options");
        var answer = await browser.PostAsync("/api/v1/auth/second-factor/passkey", new { credential = (JsonNode)authenticator.Assert(request) });
        answer.StatusCode.Should().Be(HttpStatusCode.NoContent, await answer.Content.ReadAsStringAsync(Cancellation));
    }
}
