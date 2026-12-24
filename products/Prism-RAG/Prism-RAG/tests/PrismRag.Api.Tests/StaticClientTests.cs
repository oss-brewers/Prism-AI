using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;

namespace PrismRag.Api.Tests;

/// <summary>The host serves a built web client from its web root (design document 07, section 5).</summary>
[Trait("Category", "Component")]
public sealed partial class StaticClientTests : IDisposable
{
    private const string Asset = "assets/index-Bx81Qd2s.js";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("prismrag-wwwroot-").FullName;

    public StaticClientTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), $"<!doctype html><html><head><meta name=\"csp-nonce\" content=\"{StaticClient.NoncePlaceholder}\" /><script type=\"module\" src=\"/{Asset}\"></script></head><body></body></html>");
        File.WriteAllText(Path.Combine(_webRoot, Asset), "console.log('client');");
        File.WriteAllText(Path.Combine(_webRoot, "favicon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" />");
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_webRoot, recursive: true);

    [Theory]
    [InlineData("/")]
    [InlineData("/members")]
    [InlineData("/settings/api-keys")]
    [InlineData("/index.html")]
    public async Task Client_route__falls_back_to_the_entry_page(string path)
    {
        await using var app = await TestApi.StartAsync(webRoot: _webRoot);

        using var response = await app.GetTestClient().GetAsync(new Uri(path, UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync(Cancellation)).Should().Contain(Asset);
    }

    [Theory]
    [InlineData("/api/v1/no-such-route")]
    [InlineData("/api")]
    [InlineData("/openai/v1/no-such-route")]
    [InlineData("/mcp/no-such-route")]
    public async Task Api_route__never_falls_back(string path)
    {
        await using var app = await TestApi.StartAsync(webRoot: _webRoot);

        using var response = await app.GetTestClient().GetAsync(new Uri(path, UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Hashed_assets__are_cached_for_good_and_the_entry_page_is_not()
    {
        await using var app = await TestApi.StartAsync(webRoot: _webRoot);
        var client = app.GetTestClient();

        using var asset = await client.GetAsync(new Uri("/" + Asset, UriKind.Relative), Cancellation);
        using var unhashed = await client.GetAsync(new Uri("/favicon.svg", UriKind.Relative), Cancellation);
        using var entry = await client.GetAsync(new Uri("/", UriKind.Relative), Cancellation);
        using var missing = await client.GetAsync(new Uri("/assets/index-Missing0.js", UriKind.Relative), Cancellation);

        asset.StatusCode.Should().Be(HttpStatusCode.OK);
        asset.Headers.CacheControl!.ToString().Should().Be(StaticClient.ImmutableCaching);
        unhashed.Headers.CacheControl!.NoCache.Should().BeTrue();
        entry.Headers.CacheControl!.NoCache.Should().BeTrue();
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound, "a file that is not there is not answered with the entry page");
    }

    [Fact]
    public async Task Entry_page__has_a_content_security_policy_with_a_nonce_of_its_own()
    {
        await using var app = await TestApi.StartAsync(webRoot: _webRoot);
        var client = app.GetTestClient();

        var nonces = new List<string>();
        foreach (var _ in Enumerable.Range(0, 2))
        {
            using var response = await client.GetAsync(new Uri("/members", UriKind.Relative), Cancellation);
            var policy = string.Join(' ', response.Headers.GetValues("Content-Security-Policy"));
            var nonce = Nonce().Match(policy).Groups["nonce"].Value;
            nonce.Should().NotBeEmpty("the policy allows the styles that carry its nonce: {0}", policy);
            policy.Should().Contain("default-src 'self'").And.Contain("frame-ancestors 'none'").And.Contain("object-src 'none'");
            var body = await response.Content.ReadAsStringAsync(Cancellation);
            body.Should().Contain($"content=\"{nonce}\"", "the page gives the client the nonce to put on its styles").And.NotContain(StaticClient.NoncePlaceholder);
            nonces.Add(nonce);
        }

        nonces.Distinct().Should().HaveCount(2, "every response has a nonce of its own");
    }

    [Fact]
    public async Task Without_a_built_client__the_host_serves_no_pages()
    {
        await using var app = await TestApi.StartAsync();

        using var response = await app.GetTestClient().GetAsync(new Uri("/members", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/assets/index-Bx81Qd2s.js", true)]
    [InlineData("/assets/vendor-a1b2c3d4_e5.css", true)]
    [InlineData("/assets/logo-small.png", false)]
    [InlineData("/favicon.svg", false)]
    [InlineData("/index.html", false)]
    [InlineData("/third-party-library.js", false)]
    public void A_file__is_hashed_when_the_bundler_wrote_it_with_a_hash(string path, bool hashed) => StaticClient.IsHashed(new Microsoft.AspNetCore.Http.PathString(path)).Should().Be(hashed);

    [GeneratedRegex("'nonce-(?<nonce>[A-Za-z0-9+/=]+)'", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Nonce();
}
