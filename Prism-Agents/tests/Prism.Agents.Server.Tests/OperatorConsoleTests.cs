using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace Prism.Agents.Server.Tests;

/// <summary>WP-8.11, <c>OperatorConsoleTests</c> (design 11, section 9.1; DX-6): <see cref="PrismAgentsOperatorConsole.MapPrismAgentsOperatorConsole"/>
/// serves the built console under its path, with the prefix of the routes written into its index, a fallback for deep links, long caching of hashed
/// bundles only, and a strict content security policy; it refuses a folder with no console, and shadows no route of the host.</summary>
[Trait("Category", "Component")]
public sealed class OperatorConsoleTests : IDisposable
{
    private const string IndexMarker = "<!-- console index -->";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "prism-agents-console-" + Guid.NewGuid().ToString("N"));

    public OperatorConsoleTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "assets"));
        File.WriteAllText(Path.Combine(_root, "index.html"),
            $"<!doctype html><html><head><meta name=\"prism-agents-api\" content=\"/agents-api\" /></head><body>{IndexMarker}<div id=\"root\"></div></body></html>");
        File.WriteAllText(Path.Combine(_root, "assets", "index-abc123.js"), "console.log('console');");
        File.WriteAllText(Path.Combine(_root, "favicon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private async Task<(WebApplication App, HttpClient Http)> StartAsync(string apiPrefix = "/agents-api", string path = PrismAgentsOperatorConsole.DefaultPath)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapPrismAgentsOperatorConsole(_root, apiPrefix, path);
        app.MapGet("/agents-api/runs", () => "runs"); // stands for the routes of Prism-Agents, which the console must not shadow
        await app.StartAsync(Ct);
        return (app, app.GetTestClient());
    }

    [Fact]
    public async Task It_serves_the_index_with_the_prefix_of_the_routes_its_files_and_a_deep_link_with_the_security_headers()
    {
        var (app, http) = await StartAsync(apiPrefix: "/api/agents/");
        await using var _ = app;

        using var index = await http.GetAsync("/console/", Ct);
        var page = await index.Content.ReadAsStringAsync(Ct);
        index.StatusCode.Should().Be(HttpStatusCode.OK);
        page.Should().Contain(IndexMarker).And.Contain("<meta name=\"prism-agents-api\" content=\"/api/agents\" />", "the console calls the routes where the host mapped them");
        index.Headers.CacheControl!.NoCache.Should().BeTrue();
        AssertSecurityHeaders(index);

        using var named = await http.GetAsync("/console/index.html", Ct);
        (await named.Content.ReadAsStringAsync(Ct)).Should().Be(page, "the index is never served as it was built");

        using var asset = await http.GetAsync("/console/assets/index-abc123.js", Ct);
        asset.StatusCode.Should().Be(HttpStatusCode.OK);
        asset.Headers.CacheControl!.ToString().Should().Contain("immutable");
        AssertSecurityHeaders(asset);

        using var deep = await http.GetAsync("/console/runs/run_01J0ABC.def?tab=events", Ct);
        deep.StatusCode.Should().Be(HttpStatusCode.OK);
        deep.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await deep.Content.ReadAsStringAsync(Ct)).Should().Be(page, "an identifier with a dot is a deep link, not a file");
        AssertSecurityHeaders(deep);

        (await http.GetAsync("/console/favicon.svg", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await http.PostAsync("/console/runs", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await http.GetStringAsync("/agents-api/runs", Ct)).Should().Be("runs", "the console shadows no route of the host");
    }

    [Fact]
    public async Task A_missing_asset_is_a_404_and_not_the_index()
    {
        var (app, http) = await StartAsync();
        await using var _ = app;
        (await http.GetAsync("/console/assets/gone-000.js", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_path_without_its_slash_redirects_to_the_path_with_it_and_another_path_may_be_given()
    {
        var (app, http) = await StartAsync(path: "/ops/");
        await using var _ = app;

        using var response = await http.GetAsync("/ops?x=1", Ct);
        using var served = await http.GetAsync("/ops/tenants", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().Should().Be("/ops/?x=1");
        (await served.Content.ReadAsStringAsync(Ct)).Should().Contain(IndexMarker);
        (await http.GetAsync("/console/", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_folder_without_a_built_console_or_an_index_that_is_not_the_consoles_is_refused_and_says_why()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        await File.WriteAllTextAsync(Path.Combine(other, "index.html"), "<!doctype html><html></html>", Ct);

        FluentActions.Invoking(() => app.MapPrismAgentsOperatorConsole(Path.Combine(_root, "missing"), "/agents-api")).Should()
            .Throw<InvalidOperationException>().WithMessage("*not built*");
        FluentActions.Invoking(() => app.MapPrismAgentsOperatorConsole(other, "/agents-api")).Should()
            .Throw<InvalidOperationException>().WithMessage("*prism-agents-api*");
    }

    [Fact]
    public async Task A_prefix_is_written_html_encoded()
    {
        var (app, http) = await StartAsync(apiPrefix: "/a\"><script>x</script>");
        await using var _ = app;
        var page = await http.GetStringAsync("/console/", Ct);
        page.Should().NotContain("<script>x</script>").And.Contain("&quot;&gt;&lt;script&gt;");
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        csp.Should().Contain("default-src 'self'").And.Contain("connect-src 'self'").And.Contain("frame-ancestors 'none'")
            .And.NotContain("unsafe-inline").And.NotContain("unsafe-eval");
        response.Headers.GetValues("X-Content-Type-Options").Single().Should().Be("nosniff");
        response.Headers.GetValues("Referrer-Policy").Single().Should().Be("no-referrer");
        response.Headers.GetValues("X-Frame-Options").Single().Should().Be("DENY");
    }
}
