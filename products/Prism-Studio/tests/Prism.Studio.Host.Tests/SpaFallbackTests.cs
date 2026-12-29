using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>T13.1: the host serves the web client's build (L10, sections 12 and 15). A deep link answers the application's page; the API's
/// prefixes are never shadowed; hashed assets are cached for good and pages not at all; every page carries the content security policy.</summary>
public sealed class SpaFallbackTests : IAsyncDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("prism-studio-web-");
    private WebApplication? app;

    private async Task<HttpClient> StartAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "index.html"), "<!doctype html><title>Prism AI Studio</title>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "embed.html"), "<!doctype html><title>Embedded chat</title>", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(root.FullName, "assets"));
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "assets", "app-3f9a1c.js"), "export {};", TestContext.Current.CancellationToken);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        app = builder.Build();
        app.UsePrismStudioWebClient(root.FullName);
        app.MapGet("/api/v1/workspaces/acme/inbox", () => "the api");
        app.MapGet("/health/live", () => "alive");
        app.MapGet("/openapi/v1.json", () => "{}");
        app.MapGet("/.well-known/jwks.json", () => "{}");
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app.GetTestClient();
    }

    private static Task<HttpResponseMessage> Get(HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("/")]
    [InlineData("/w/acme/solutions/support/designs/intake")]
    [InlineData("/w/acme/inbox")]
    public async Task A_deep_link_answers_the_application_page_with_its_policy(string path)
    {
        var client = await StartAsync();

        var response = await Get(client, path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("<title>Prism AI Studio</title>");
        PolicyOf(response).Should().Be(StudioWebClient.ApplicationPolicy);
        response.Headers.CacheControl!.NoStore.Should().BeTrue("a page carries a nonce of its own");
    }

    [Fact]
    public async Task The_policy_allows_script_and_style_from_the_origin_only_and_no_frame()
    {
        StudioWebClient.ApplicationPolicy.Should().Contain("script-src 'self';").And.Contain("style-src 'self';").And.Contain("frame-ancestors 'none'")
            .And.NotContain("unsafe-inline").And.NotContain("unsafe-eval");
        var client = await StartAsync();

        var page = await Get(client, "/index.html");

        PolicyOf(page).Should().Be(StudioWebClient.ApplicationPolicy);
    }

    [Fact]
    public async Task Each_page_gets_a_fresh_nonce_written_into_its_meta_element_which_its_policy_allows_for_style_elements_and_an_asset_gets_none()
    {
        var client = await StartAsync();
        // A page is read at each request: the build's placeholder, as Vite leaves it in index.html.
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "index.html"),
            $"<!doctype html><meta name=\"csp-nonce\" content=\"{StudioWebClient.NoncePlaceholder}\" /><title>Prism AI Studio</title>", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "assets", "app-3f9a1c.js"), $"// {StudioWebClient.NoncePlaceholder}", TestContext.Current.CancellationToken);

        var first = await Get(client, "/");
        var second = await Get(client, "/solutions");
        var asset = await Get(client, "/assets/app-3f9a1c.js");

        string NonceOf(HttpResponseMessage response) =>
            System.Text.RegularExpressions.Regex.Match(response.Headers.GetValues("Content-Security-Policy").Single(), "style-src 'self' 'nonce-([^']+)'").Groups[1].Value;
        var nonce = NonceOf(first);
        nonce.Should().NotBeNullOrEmpty();
        Convert.FromBase64String(nonce).Should().HaveCount(16);
        (await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain($"content=\"{nonce}\"").And.NotContain(StudioWebClient.NoncePlaceholder);
        NonceOf(second).Should().NotBe(nonce, "each page has its own");
        asset.Headers.Contains("Content-Security-Policy").Should().BeFalse();
        (await asset.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain(StudioWebClient.NoncePlaceholder, "an asset is served as it is");
        StudioWebClient.WithNonce(StudioWebClient.EmbedPolicy, "abc").Should().Contain("style-src 'self' 'nonce-abc';");
    }

    /// <summary>A page's policy without its nonce, which is fresh for each page.</summary>
    internal static string PolicyOf(HttpResponseMessage response) =>
        System.Text.RegularExpressions.Regex.Replace(response.Headers.GetValues("Content-Security-Policy").Single(), " 'nonce-[^']+'", string.Empty);

    [Theory]
    [InlineData("/api/v1/workspaces/acme/nothing")]
    [InlineData("/api")]
    [InlineData("/health/nothing")]
    [InlineData("/openapi/v2.json")]
    [InlineData("/.well-known/nothing")]
    [InlineData("/assets/gone-0000.js")]
    public async Task The_api_and_missing_files_are_never_answered_with_a_page(string path)
    {
        var client = await StartAsync();

        var response = await Get(client, path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("studio.not_found");
    }

    [Fact]
    public async Task Routes_under_the_reserved_prefixes_still_answer()
    {
        var client = await StartAsync();

        (await (await Get(client, "/api/v1/workspaces/acme/inbox")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be("the api");
        (await Get(client, "/health/live")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Get(client, "/openapi/v1.json")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Get(client, "/.well-known/jwks.json")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Hashed_assets_are_cached_for_good()
    {
        var client = await StartAsync();

        var asset = await Get(client, "/assets/app-3f9a1c.js");

        asset.StatusCode.Should().Be(HttpStatusCode.OK);
        asset.Headers.CacheControl!.ToString().Should().Contain("immutable").And.Contain("max-age=31536000");
    }

    [Theory]
    [InlineData("/embed")]
    [InlineData("/embed/support-chat")]
    [InlineData("/embed.html")]
    public async Task The_embedded_page_has_its_own_entry_and_policy(string path)
    {
        var client = await StartAsync();

        var response = await Get(client, path);

        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("Embedded chat");
        PolicyOf(response).Should().Be(StudioWebClient.EmbedPolicy);
    }

    [Fact]
    public async Task Only_a_read_is_answered_with_a_page()
    {
        var client = await StartAsync();

        var posted = await client.PostAsync(new Uri("/w/acme", UriKind.Relative), new StringContent(""), TestContext.Current.CancellationToken);

        posted.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public void The_build_is_found_where_configured_and_not_served_where_there_is_none()
    {
        var empty = Directory.CreateTempSubdirectory("prism-studio-noweb-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "index.html"), "<!doctype html>");
            StudioWebClient.Locate(Configured(root.FullName)).Should().Be(root.FullName);
            StudioWebClient.Locate(Configured(empty.FullName)).Should().BeNull();
        }
        finally
        {
            empty.Delete(recursive: true);
        }

        static IConfiguration Configured(string path) =>
            new ConfigurationBuilder().AddInMemoryCollection([new KeyValuePair<string, string?>(StudioWebClient.PathKey, path)]).Build();
    }

    [Theory]
    [InlineData("/api/v1/x", true)]
    [InlineData("/API/v1/x", true)]
    [InlineData("/apis", false)]
    [InlineData("/healthy", false)]
    [InlineData("/w/acme", false)]
    public void The_reserved_prefixes_are_whole_segments(string path, bool reserved) =>
        StudioWebClient.IsReserved(path).Should().Be(reserved);

    public async ValueTask DisposeAsync()
    {
        if (app is not null)
        {
            await app.DisposeAsync();
        }

        root.Delete(recursive: true);
    }
}

/// <summary>T13.1: the role <c>design</c> serves the client beside the API; a host without it serves the API alone. (A host of the role design alone does not start yet: the run routes need the apps role's runner; STATUS, open items.)</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WebClientRoleTests(PostgreSqlFixture postgres)
{
    [Theory]
    [InlineData("design,apps", true)]
    [InlineData("apps", false)]
    public async Task The_design_role_serves_the_client_and_the_api_stays_the_api(string roles, bool serves)
    {
        var web = Directory.CreateTempSubdirectory("prism-studio-web-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(web.FullName, "index.html"), "<!doctype html><title>Prism AI Studio</title>", TestContext.Current.CancellationToken);
            var (_, app) = await postgres.CreateMigratedDatabaseAsync();
            var builder = HostCompositionTests.Builder(
                ("Prism:Studio:Host:Roles", roles),
                ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
                (StudioWebClient.PathKey, web.FullName),
                ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
                ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
                ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
                ("Prism:Studio:Development:Keys:0:Key", "dev-builder-0123456789abcdef"),
                ("Prism:Studio:Development:Keys:0:Workspace", "acme"));
            builder.AddPrismStudioHost();
            await using var host = builder.Build();
            host.MapPrismStudioHost();
            await host.StartAsync(TestContext.Current.CancellationToken);
            var client = host.GetTestClient();

            var page = await client.GetAsync(new Uri("/w/acme/inbox", UriKind.Relative), TestContext.Current.CancellationToken);
            var api = await client.GetAsync(new Uri("/api/v1/workspaces/acme/inbox", UriKind.Relative), TestContext.Current.CancellationToken);

            if (serves)
            {
                page.StatusCode.Should().Be(HttpStatusCode.OK);
                page.Headers.Contains("Content-Security-Policy").Should().BeTrue();
            }
            else
            {
                page.StatusCode.Should().Be(HttpStatusCode.NotFound);
            }

            api.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the client's fallback never answers an API route");
            (await api.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("studio.auth.required");
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            web.Delete(recursive: true);
        }
    }
}
