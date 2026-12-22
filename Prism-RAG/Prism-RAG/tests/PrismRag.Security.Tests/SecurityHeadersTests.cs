using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Api;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The security headers and content security policy on every class of response the API host gives (WP-9.10, threats T7
/// and T8): the API's answers and problems, an unhandled error, a refusal for too many requests or too large a body, a
/// stream, a download, the health probe, the API description, the compatible surfaces, the web client's entry page, its
/// files and its public pages; and the cookies' flags and the cross-origin policy.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class SecurityHeadersTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Asset = "assets/index-Bx81Qd2s.js";
    private const string ListedOrigin = "https://portal.example.com";
    private const string Shop = "https://shop.example.com";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("prismrag-headers-").FullName;
    private SecurityHost _host = null!;
    private Caller _owner = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "index.html"), $"<!doctype html><html><head><meta name=\"csp-nonce\" content=\"{StaticClient.NoncePlaceholder}\" /></head><body></body></html>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_webRoot, Asset), "console.log('client');", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(_webRoot, "embed"));
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "embed", "v1.js"), "(function () { /* the widget */ })();", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "favicon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" />", TestContext.Current.CancellationToken);
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
        {
            WebRoot = _webRoot,
            Settings = new Dictionary<string, string?> { [$"{CrossOriginOptions.Section}:AllowedOrigins:0"] = ListedOrigin },
            Endpoints = app => app.MapGet("/api/v1/security-suite/failure", (HttpContext _) => Results.Content(Fails()))
                .AllowAnonymousBecause("The security suite's route that fails, to see the headers of an unhandled error."),
        });
        _owner = await _host.SignUpAsync("headers");
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        Directory.Delete(_webRoot, recursive: true);
    }

    public static TheoryData<string> ApiResponseClasses => ["json", "problem-401", "problem-404", "error-500", "problem-413", "stream", "download", "health", "openapi", "openai", "mcp", "preflight-refused"];

    [Theory]
    [MemberData(nameof(ApiResponseClasses))]
    public async Task Every_response_class_of_the_API__carries_the_headers_and_the_policy_that_runs_nothing(string responseClass)
    {
        using var response = await ResponseOfAsync(responseClass);

        ExpectCommonHeaders(response, responseClass);
        Header(response, "Content-Security-Policy").Should().Be(SecurityHeadersMiddleware.DefaultContentSecurityPolicy, responseClass);
        Header(response, "X-Frame-Options").Should().Be("DENY", responseClass);
        if (responseClass is not ("health" or "openapi"))
        {
            // A stream sets its own no-cache, which no cache stores either.
            Header(response, "Cache-Control").Should().ContainAny(responseClass == "stream" ? ["no-store", "no-cache"] : ["no-store"], $"{responseClass}: the API's answers hold a workspace's data");
        }
    }

    [Fact]
    public async Task A_download__is_an_attachment_the_browser_may_not_sniff()
    {
        using var response = await ResponseOfAsync("download");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
    }

    [Fact]
    public async Task The_entry_page__has_its_own_strict_policy_with_a_new_nonce__and_is_never_framed()
    {
        using var first = await GetAsync("/");
        using var second = await GetAsync("/settings");

        ExpectCommonHeaders(first, "entry page");
        var policy = Header(first, "Content-Security-Policy");
        policy.Should().Contain("script-src 'self'").And.NotContain("unsafe-inline").And.NotContain("unsafe-eval");
        policy.Should().Contain("style-src 'self' 'nonce-").And.Contain("object-src 'none'").And.Contain("frame-ancestors 'none'").And.Contain("base-uri 'self'");
        policy.Should().Contain("img-src 'self' data: blob:", "avatars and previews are shown from blob: addresses").And.Contain("media-src 'self' blob:").And.Contain("frame-src 'self' blob:").And.Contain("worker-src 'self'");
        Header(second, "Content-Security-Policy").Should().NotBe(policy, "every response has a nonce of its own");
        Header(first, "X-Frame-Options").Should().Be("DENY");
        Header(first, "Permissions-Policy").Should().Contain("camera=()").And.Contain("microphone=(self)");
    }

    [Fact]
    public async Task A_public_page__may_be_framed_only_by_the_origins_its_token_allows()
    {
        var token = await EmbedTokenAsync();

        using var framed = await GetAsync($"/public/chat?token={Uri.EscapeDataString(token)}");
        using var forged = await GetAsync("/public/chat?token=not-a-token");

        Header(framed, "Content-Security-Policy").Should().Contain($"frame-ancestors 'self' {Shop}");
        framed.Headers.Contains("X-Frame-Options").Should().BeFalse("the policy names who may frame the page, which the header would contradict");
        Header(forged, "Content-Security-Policy").Should().Contain("frame-ancestors 'none'");
        Header(forged, "X-Frame-Options").Should().Be("DENY");
    }

    [Fact]
    public async Task The_embed_script__may_be_loaded_by_another_origin__and_the_widget_page_it_frames_names_who_may_frame_it()
    {
        var token = await EmbedTokenAsync();

        using var script = await SendAsync(HttpMethod.Get, "/embed/v1.js", origin: Shop);
        using var widget = await GetAsync($"/public/chat/ast_headers?token={Uri.EscapeDataString(token)}");

        // The shop's page loads the script from another origin: a same-origin resource policy would block it.
        script.StatusCode.Should().Be(HttpStatusCode.OK);
        Header(script, "Cross-Origin-Resource-Policy").Should().Be("cross-origin");
        Header(script, "X-Content-Type-Options").Should().Be("nosniff");
        script.Headers.Contains("Content-Security-Policy").Should().BeFalse();
        Header(widget, "Content-Security-Policy").Should().Contain($"frame-ancestors 'self' {Shop}");
        widget.Headers.Contains("X-Frame-Options").Should().BeFalse("the frame-ancestors of the page decide, which the header would contradict");
        Header(widget, "Cross-Origin-Resource-Policy").Should().Be("same-origin", "only the embed scripts are for other origins");
    }

    [Fact]
    public async Task The_clients_files__carry_the_headers__and_a_script_no_policy_of_its_own()
    {
        using var script = await GetAsync("/" + Asset);
        using var image = await GetAsync("/favicon.svg");

        script.StatusCode.Should().Be(HttpStatusCode.OK);
        ExpectCommonHeaders(script, "script");
        script.Headers.Contains("Content-Security-Policy").Should().BeFalse("a worker that runs it is governed by its page's policy");
        ExpectCommonHeaders(image, "image");
        Header(image, "Content-Security-Policy").Should().Be(SecurityHeadersMiddleware.DefaultContentSecurityPolicy, "an SVG opened on its own runs nothing");
    }

    [Fact]
    public async Task Hsts__is_sent_over_https_only()
    {
        using var secure = await GetAsync("/health/live");
        using var plain = _host.App.GetTestClient();
        plain.BaseAddress = new Uri("http://localhost");
        using var insecure = await plain.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);

        Header(secure, "Strict-Transport-Security").Should().Be("max-age=31536000; includeSubDomains");
        insecure.Headers.Contains("Strict-Transport-Security").Should().BeFalse();
    }

    [Fact]
    public async Task The_session_and_anti_forgery_cookies__are_host_prefixed_http_only_secure_and_same_site()
    {
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var antiforgery = await client.GetAsync(new Uri("/api/v1/auth/antiforgery", UriKind.Relative), TestContext.Current.CancellationToken);
        var token = (await antiforgery.Content.ReadFromJsonAsync<AntiforgeryResponse>(TestContext.Current.CancellationToken))!.Token;
        var cookie = Cookies(antiforgery).Single(value => value.StartsWith("__Host-prismrag_antiforgery=", StringComparison.Ordinal));
        using var signIn = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/sign-in") { Content = JsonContent.Create(new SignInRequest(_owner.Email, SecurityHost.Password)) };
        signIn.Headers.Add("X-CSRF-TOKEN", token);
        signIn.Headers.Add("Cookie", cookie.Split(';')[0]);
        using var signedIn = await client.SendAsync(signIn, TestContext.Current.CancellationToken);

        signedIn.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var session = Cookies(signedIn).Single(value => value.StartsWith("__Host-prismrag_session=", StringComparison.Ordinal)).ToUpperInvariant();
        session.Should().Contain("HTTPONLY").And.Contain("SECURE").And.Contain("SAMESITE=LAX").And.Contain("PATH=/;").And.NotContain("DOMAIN=");
        cookie.ToUpperInvariant().Should().Contain("HTTPONLY").And.Contain("SECURE").And.Contain("SAMESITE=STRICT").And.Contain("PATH=/;").And.NotContain("DOMAIN=");
        Cookies(antiforgery).Concat(Cookies(signedIn)).Should().OnlyContain(value => value.StartsWith("__Host-", StringComparison.Ordinal), "where plain HTTP is not allowed every cookie takes the prefix (D-R1-07)");
    }

    [Fact]
    public async Task Cross_origin__is_refused_by_default__and_a_listed_origin_is_admitted_without_credentials()
    {
        using var refused = await PreflightAsync("https://evil.example");
        using var listed = await PreflightAsync(ListedOrigin);
        using var listedGet = await SendAsync(HttpMethod.Get, "/health/live", origin: ListedOrigin);

        refused.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        Header(listed, "Access-Control-Allow-Origin").Should().Be(ListedOrigin);
        Header(listed, "Access-Control-Allow-Headers").Should().ContainEquivalentOf("authorization");
        listed.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse("a listed origin calls with a key, never with the session cookie");
        Header(listedGet, "Access-Control-Allow-Origin").Should().Be(ListedOrigin);
    }

    [Fact]
    public void A_listed_origin_that_is_not_one__is_refused_at_start_up()
    {
        var options = new CrossOriginOptions();
        options.AllowedOrigins.Add("*");
        options.AllowedOrigins.Add("https://portal.example.com/app");
        options.AllowedOrigins.Add(ListedOrigin);

        options.Problems().Should().HaveCount(2).And.AllSatisfy(problem => problem.Should().Contain(CrossOriginOptions.Section));
    }

    private static string Fails() => throw new InvalidOperationException("The security suite's failure, with a detail no caller may see: /etc/secret.");

    private static void ExpectCommonHeaders(HttpResponseMessage response, string responseClass)
    {
        Header(response, "X-Content-Type-Options").Should().Be("nosniff", responseClass);
        Header(response, "Referrer-Policy").Should().Be("no-referrer", responseClass);
        Header(response, "Cross-Origin-Opener-Policy").Should().Be("same-origin", responseClass);
        Header(response, "Cross-Origin-Resource-Policy").Should().Be("same-origin", responseClass);
        Header(response, "Permissions-Policy").Should().Be(SecurityHeadersMiddleware.PermissionsPolicy, responseClass);
        Header(response, "Strict-Transport-Security").Should().StartWith("max-age=", responseClass);
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values)
            : response.Content.Headers.TryGetValues(name, out var content) ? string.Join(", ", content)
            : string.Empty;

    private static IEnumerable<string> Cookies(HttpResponseMessage response) => response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    private async Task<HttpResponseMessage> ResponseOfAsync(string responseClass)
    {
        switch (responseClass)
        {
            case "json":
                return Expect(await _owner.SendAsync(HttpMethod.Get, "/api/v1/me"), HttpStatusCode.OK);
            case "problem-401":
                return Expect(await (await _host.AnonymousAsync()).SendAsync(HttpMethod.Get, "/api/v1/me"), HttpStatusCode.Unauthorized);
            case "problem-404":
                return Expect(await _owner.SendAsync(HttpMethod.Get, "/api/v1/no-such-route"), HttpStatusCode.NotFound);
            case "error-500":
                var failed = Expect(await GetAsync("/api/v1/security-suite/failure"), HttpStatusCode.InternalServerError);
                (await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().NotContain("/etc/secret").And.NotContain("InvalidOperationException");
                return failed;
            case "problem-413":
                using (var large = new ByteArrayContent(new byte[(2 * 1024 * 1024) + 1]))
                {
                    large.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    return Expect(await _owner.SendAsync(HttpMethod.Post, "/api/v1/workspaces", large), HttpStatusCode.RequestEntityTooLarge);
                }

            case "stream":
                var (dataset, _) = await DatasetAsync();
                return Expect(await _owner.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}/events"), HttpStatusCode.OK);
            case "download":
                var (withDocument, document) = await DatasetAsync(withDocument: true);
                return Expect(await _owner.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{withDocument}/documents/{document}/content"), HttpStatusCode.OK);
            case "health":
                return Expect(await GetAsync("/health/live"), HttpStatusCode.OK);
            case "openapi":
                return Expect(await GetAsync("/openapi/v1.json"), HttpStatusCode.OK);
            case "openai":
                var key = await _host.KeyAsync(_owner, await PersonalWorkspaceAsync(), "chat:use");
                return Expect(await key.SendAsync(HttpMethod.Get, "/openai/v1/models"), HttpStatusCode.OK);
            case "mcp":
                return Expect(await SendAsync(HttpMethod.Post, "/mcp", JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "initialize" })), HttpStatusCode.Unauthorized);
            default:
                return await PreflightAsync("https://evil.example");
        }
    }

    private static HttpResponseMessage Expect(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.Should().Be(status, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}");
        return response;
    }

    private Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content = null, string? origin = null)
    {
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> PreflightAsync(string origin)
    {
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/datasets");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization, content-type");
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<WorkspaceId> PersonalWorkspaceAsync() =>
        (await SecurityHost.ReadAsync<List<WorkspaceResponse>>(await _owner.SendAsync(HttpMethod.Get, "/api/v1/workspaces"))).Single().Id;

    private async Task<(string Dataset, string? Document)> DatasetAsync(bool withDocument = false)
    {
        var workspace = await PersonalWorkspaceAsync();
        if (!withDocument)
        {
            return ((await KnowledgeSeeds.DatasetAsync(_owner, workspace, "private")).Id, null);
        }

        var (dataset, document, _) = await DocumentSeeds.UploadAsync(_owner, workspace);
        return (dataset, document);
    }

    private async Task<string> EmbedTokenAsync()
    {
        var workspace = await PersonalWorkspaceAsync();
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(workspace, _owner.User, WorkspaceRole.Owner);
        var tokens = scope.ServiceProvider.GetRequiredService<IEmbedTokens>();
        var issued = await tokens.IssueAsync(_owner.User, workspace, new IssueEmbedTokenRequest("assistant", "ast_headers", [Shop], TimeProvider.System.GetUtcNow().AddHours(1)), TestContext.Current.CancellationToken);
        issued.IsSuccess.Should().BeTrue(issued.IsFailure ? issued.Error.Message : string.Empty);
        return issued.Value.Token;
    }
}
