using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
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
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Tests;

/// <summary>A client that keeps the cookies the server sets, and sends the anti-forgery token on state-changing requests.</summary>
internal sealed class BrowserClient(HttpClient client) : IDisposable
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public IReadOnlyList<string> LastSetCookies { get; private set; } = [];

    /// <summary>Every <c>Set-Cookie</c> header the server has sent this browser, in order.</summary>
    public List<string> SetCookies { get; } = [];

    /// <summary>Headers sent with every request.</summary>
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A cookie as the browser holds it, as a Cookie header would carry it.</summary>
    public string? Cookie(string name) => _cookies.TryGetValue(name, out var value) ? $"{name}={value}" : null;

    public async Task<HttpResponseMessage> GetAsync(string path) => await SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

    public async Task<HttpResponseMessage> PostAsync(string path, object? body, bool withAntiforgery = true) =>
        await SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = body is null ? null : JsonContent.Create(body) }, withAntiforgery);

    public async Task<HttpResponseMessage> PatchAsync(string path, object body) =>
        await SendAsync(new HttpRequestMessage(HttpMethod.Patch, path) { Content = JsonContent.Create(body) }, withAntiforgery: true);

    public async Task<HttpResponseMessage> DeleteAsync(string path) => await SendAsync(new HttpRequestMessage(HttpMethod.Delete, path), withAntiforgery: true);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body) =>
        await SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) }, withAntiforgery: method != HttpMethod.Get);

    /// <summary>Sends content of any kind, such as a multipart upload, with the anti-forgery token.</summary>
    public async Task<HttpResponseMessage> SendContentAsync(HttpMethod method, string path, HttpContent content) =>
        await SendAsync(new HttpRequestMessage(method, path) { Content = content }, withAntiforgery: true);

    /// <summary>Fetches a forgery token as Studio's web client does (L08, section 1.1): GET /auth/options sets the readable cookie
    /// prism-studio-csrf, whose value goes back in X-CSRF-Token. The server issues a new one whenever the person signs in or out.</summary>
    public async Task RefreshAntiforgeryAsync() => (await GetAsync("/api/v1/auth/options")).EnsureSuccessStatusCode();

    public void Dispose() => client.Dispose();

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool withAntiforgery = false)
    {
        using (request)
        {
            if (_cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
            }

            foreach (var (name, value) in Headers)
            {
                request.Headers.Add(name, value);
            }

            if (withAntiforgery && _cookies.TryGetValue("prism-studio-csrf", out var forgery))
            {
                request.Headers.Add("X-CSRF-Token", Uri.UnescapeDataString(forgery));
            }

            var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            LastSetCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? [.. values] : [];
            SetCookies.AddRange(LastSetCookies);
            foreach (var header in LastSetCookies)
            {
                var pair = header.Split(';')[0];
                var separator = pair.IndexOf('=', StringComparison.Ordinal);
                var name = pair[..separator];
                var value = pair[(separator + 1)..];
                if (value.Length == 0 || header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                {
                    _cookies.Remove(name);
                }
                else
                {
                    _cookies[name] = value;
                }
            }

            return response;
        }
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class AuthEndpointsTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Password = "a long enough passphrase";

    private WebApplication _app = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var database = await IdentityHarness.MigratedDatabaseAsync(server);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Studio:Identity:Registration"] = "Open",
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddPrismRagTenancy();
        builder.Services.AddPrismRagPersistence(builder.Configuration, checkSchemaVersion: false);
        builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
        builder.Services.Replace(ServiceDescriptor.Singleton<IEmailSender>(new RecordingEmailSender(configured: false)));
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapIdentityEndpoints();
        await _app.StartAsync(Cancellation);

        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"), Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        var database = _app.Configuration.GetConnectionString("prismrag");
        await _app.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(database);
        Npgsql.NpgsqlConnection.ClearPool(connection);
    }

    [Fact]
    public async Task SignIn__sets_an_http_only_secure_same_site_cookie_and_opens_the_profile()
    {
        using var browser = await BrowserAsync();

        var signIn = await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest("priya@example.com", Password));
        var cookie = browser.LastSetCookies.Single(header => header.StartsWith("__Host-prism-studio=", StringComparison.Ordinal));
        var me = await browser.GetAsync("/api/v1/me");

        signIn.StatusCode.Should().Be(HttpStatusCode.OK);
        cookie.Should().ContainEquivalentOf("httponly").And.ContainEquivalentOf("secure").And.ContainEquivalentOf("samesite=lax").And.ContainEquivalentOf("path=/").And.NotContainEquivalentOf("domain=");
        me.StatusCode.Should().Be(HttpStatusCode.OK);
        (await me.Content.ReadFromJsonAsync<MeView>(Cancellation))!.Email.Should().Be("priya@example.com");
    }

    [Fact]
    public async Task SignIn__wrong_password__is_a_401_problem_with_the_uniform_code()
    {
        using var browser = await BrowserAsync();

        var response = await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest("priya@example.com", "wrong"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeOfAsync(response)).Should().Be(IdentityErrorCodes.InvalidCredentials);
        browser.LastSetCookies.Should().NotContain(header => header.Contains("prism-studio=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StateChange__without_the_antiforgery_token__is_refused()
    {
        using var browser = await BrowserAsync();

        var response = await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest("priya@example.com", Password), withAntiforgery: false);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response)).Should().Be(IdentityErrorCodes.AntiforgeryFailed);
    }

    [Fact]
    public async Task SignOut__revokes_the_session_so_the_old_cookie_opens_nothing()
    {
        using var browser = await BrowserAsync();
        await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest("priya@example.com", Password));
        await browser.RefreshAntiforgeryAsync();
        using var thief = _app.GetTestClient();
        thief.BaseAddress = new Uri("https://localhost");
        var stolen = browser.Cookie(HostCookies.Prefix + SessionCookie.Name)!;

        var signOut = await browser.PostAsync("/api/v1/auth/sign-out", null);
        using var replay = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        replay.Headers.Add("Cookie", stolen);
        var replayed = await thief.SendAsync(replay, Cancellation);

        signOut.StatusCode.Should().Be(HttpStatusCode.NoContent);
        replayed.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the server-side session is revoked, so a copied cookie is useless");
    }

    [Fact]
    public async Task Me__without_a_session__is_a_401_problem()
    {
        using var browser = await BrowserAsync();

        var response = await browser.GetAsync("/api/v1/me");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeOfAsync(response)).Should().Be(IdentityErrorCodes.Required);
    }

    [Fact]
    public async Task Me__profile_and_password__are_changed_by_the_signed_in_user()
    {
        using var browser = await BrowserAsync();
        await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest("priya@example.com", Password));
        await browser.RefreshAntiforgeryAsync();

        var patched = await browser.PatchAsync("/api/v1/me", new { name = "Priya S.", locale = "fr-FR" });
        var password = await browser.PostAsync("/api/v1/me/password", new ChangePasswordRequest(Password, "a different passphrase"));
        var weak = await browser.PostAsync("/api/v1/me/password", new ChangePasswordRequest("a different passphrase", "short"));

        var me = await patched.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Cancellation);
        me.GetProperty("name").GetString().Should().Be("Priya S.");
        me.GetProperty("locale").GetString().Should().Be("fr-FR");
        password.StatusCode.Should().Be(HttpStatusCode.NoContent);
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Anonymous_flows__register_reset_confirm_and_bootstrap__answer_as_designed()
    {
        using var browser = await BrowserAsync();

        var register = await browser.PostAsync("/api/v1/auth/register", new RegisterRequest("new@example.com", Password, "New"));
        var taken = await browser.PostAsync("/api/v1/auth/register", new RegisterRequest("priya@example.com", Password, "Again"));
        var weak = await browser.PostAsync("/api/v1/auth/register", new RegisterRequest("weak@example.com", "short", "Weak"));
        var resetRequest = await browser.PostAsync("/api/v1/auth/forgot-password", new { email = "nobody@example.com" });
        var reset = await browser.PostAsync("/api/v1/auth/password/reset", new PasswordResetRequest("not-a-token", Password));
        var confirm = await browser.PostAsync("/api/v1/auth/email/confirm", new ConfirmEmailRequest("not-a-token"));
        var bootstrap = await browser.PostAsync("/api/v1/auth/bootstrap", new BootstrapRequest("guess", "admin@example.com", Password, "Admin"));

        register.StatusCode.Should().Be(HttpStatusCode.Accepted);
        taken.StatusCode.Should().Be(HttpStatusCode.Accepted, "a taken address is answered as a new one");
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        resetRequest.StatusCode.Should().Be(HttpStatusCode.Accepted);
        reset.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        confirm.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        bootstrap.StatusCode.Should().Be(HttpStatusCode.Conflict, "users exist, so bootstrap is over");
    }

    [Fact]
    public async Task Options__say_who_may_register_and_that_bootstrap_is_over_once_users_exist()
    {
        using var browser = await BrowserAsync();

        var response = await browser.GetAsync("/api/v1/auth/options");
        var options = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        options.GetProperty("registration").GetString().Should().Be("open", "the host is started with Registration Open");
        options.GetProperty("bootstrap").GetBoolean().Should().BeFalse("users exist, so the web client offers no first-administrator page");
    }

    [Fact]
    public async Task PlainHttp__is_refused_outside_development()
    {
        using var client = _app.GetTestClient();
        client.BaseAddress = new Uri("http://localhost");

        var response = await client.PostAsJsonAsync("/api/v1/auth/sign-in", new SignInRequest("priya@example.com", Password), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response)).Should().Be(IdentityErrorCodes.HttpsRequired);
    }

    private async Task<BrowserClient> BrowserAsync()
    {
        var client = _app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        var browser = new BrowserClient(client);
        await browser.RefreshAntiforgeryAsync();
        return browser;
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
