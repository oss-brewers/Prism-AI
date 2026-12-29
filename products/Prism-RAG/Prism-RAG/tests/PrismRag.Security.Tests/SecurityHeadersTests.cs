using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The security headers and content security policy on every class of response the API host gives (WP-9.10, threats T7
/// and T8): the API's answers and problems, an unhandled error, a refusal for too many requests or too large a body, a
/// stream, a download, the health probe, the API description, the older root and MCP; and the cookies' flags and the cross-origin policy.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class SecurityHeadersTests(PostgresFixture server) : IAsyncLifetime
{
    private const string ListedOrigin = "https://portal.example.com";

    private SecurityHost _host = null!;
    private Caller _owner = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
        {
            Settings = new Dictionary<string, string?> { [$"{CrossOriginOptions.Section}:AllowedOrigins:0"] = ListedOrigin },
            Endpoints = app => app.MapGet("/rag/v1/security-suite/failure", (HttpContext _) => Results.Content(Fails()))
                .AllowAnonymousBecause("The security suite's route that fails, to see the headers of an unhandled error."),
        });
        _owner = await _host.SignUpAsync("headers");
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    public static TheoryData<string> ApiResponseClasses => ["json", "problem-401", "problem-404", "error-500", "problem-413", "stream", "download", "health", "openapi", "legacy-root", "mcp", "preflight-refused"];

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
    public async Task No_answer__sets_a_cookie__as_credentials_travel_in_a_header_only()
    {
        using var open = await GetAsync("/health/live");
        using var signedIn = await _owner.SendAsync(HttpMethod.Get, "/rag/v1/datasets");
        using var refused = await GetAsync("/rag/v1/datasets");

        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        new[] { open, signedIn, refused }.SelectMany(Cookies).Should().BeEmpty("Prism-RAG keeps no session (C3.4)");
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
                return Expect(await _owner.SendAsync(HttpMethod.Get, "/rag/v1/whoami"), HttpStatusCode.OK);
            case "problem-401":
                return Expect(await (await _host.AnonymousAsync()).SendAsync(HttpMethod.Get, "/rag/v1/whoami"), HttpStatusCode.Unauthorized);
            case "problem-404":
                return Expect(await _owner.SendAsync(HttpMethod.Get, "/rag/v1/no-such-route"), HttpStatusCode.NotFound);
            case "error-500":
                var failed = Expect(await GetAsync("/rag/v1/security-suite/failure"), HttpStatusCode.InternalServerError);
                (await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().NotContain("/etc/secret").And.NotContain("InvalidOperationException");
                return failed;
            case "problem-413":
                using (var large = new ByteArrayContent(new byte[(2 * 1024 * 1024) + 1]))
                {
                    large.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    return Expect(await _owner.SendAsync(HttpMethod.Post, "/rag/v1/datasets", large), HttpStatusCode.RequestEntityTooLarge);
                }

            case "stream":
                var (dataset, _) = await DatasetAsync();
                return Expect(await _owner.SendAsync(HttpMethod.Get, $"/rag/v1/datasets/{dataset}/events"), HttpStatusCode.OK);
            case "download":
                var (withDocument, document) = await DatasetAsync(withDocument: true);
                return Expect(await _owner.SendAsync(HttpMethod.Get, $"/rag/v1/datasets/{withDocument}/documents/{document}/content"), HttpStatusCode.OK);
            case "health":
                return Expect(await GetAsync("/health/live"), HttpStatusCode.OK);
            case "openapi":
                return Expect(await GetAsync("/openapi/v1.json"), HttpStatusCode.OK);
            case "legacy-root":
                // The older root of the reference host (C6.6), which goes on under /rag/v1.
                var key = await _host.KeyAsync(_owner, await PersonalWorkspaceAsync(), "datasets:read");
                return Expect(await key.SendAsync(HttpMethod.Get, "/api/v1/datasets"), HttpStatusCode.OK);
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
        using var request = new HttpRequestMessage(HttpMethod.Options, "/rag/v1/datasets");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization, content-type");
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private Task<TenantId> PersonalWorkspaceAsync() => SecurityHost.PersonalWorkspaceAsync(_owner);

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
}
