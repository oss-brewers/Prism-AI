using System.Net;
using Microsoft.AspNetCore.TestHost;

namespace PrismRag.Api.Tests;

/// <summary>
/// The API host serves the API routes, the MCP endpoint and health, and no file (C3.1): the web client is Prism AI Studio's, so
/// even a web root that holds a built client is not served.
/// </summary>
[Trait("Category", "Component")]
public sealed class ApiHostTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/favicon.svg")]
    [InlineData("/datasets")]
    public async Task A_path_that_is_not_a_route__is_not_found__even_with_a_client_in_the_web_root(string path)
    {
        var webRoot = Directory.CreateTempSubdirectory("prismrag-host-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><html></html>", Cancellation);
            await File.WriteAllTextAsync(Path.Combine(webRoot, "favicon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" />", Cancellation);
            await using var app = await TestApi.StartAsync(webRoot: webRoot);
            using var client = app.GetTestClient();

            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Cancellation);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Health__is_still_served()
    {
        await using var app = await TestApi.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
