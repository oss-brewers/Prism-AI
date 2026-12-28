using PrismRag.Server;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace PrismRag.Api.Tests;

/// <summary>
/// The API behind the TLS proxy of the Standard profile (WP-8.11): the scheme and the client's address come from the
/// forwarded headers of a request from the proxy's network, and from no one else's.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ProxyHeadersTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_from_the_proxys_network__takes_its_scheme_and_client_from_the_headers__and_another_does_not()
    {
        await using var app = await StartAsync(("Prism:Rag:ForwardedHeaders:KnownNetworks:0", "172.31.250.0/24"));
        var server = app.GetTestServer();

        var proxied = await SendAsync(server, "172.31.250.5");
        var direct = await SendAsync(server, "10.0.0.7");

        proxied.Should().Be("https|203.0.113.9");
        direct.Should().Be("http|10.0.0.7", "only the proxy's network is trusted to say who the client is");
    }

    [Fact]
    public async Task A_known_proxy_by_address__is_trusted_as_its_network_would_be()
    {
        await using var app = await StartAsync(("Prism:Rag:ForwardedHeaders:KnownProxies:0", "172.31.250.5"));

        (await SendAsync(app.GetTestServer(), "172.31.250.5")).Should().Be("https|203.0.113.9");
        (await SendAsync(app.GetTestServer(), "172.31.250.6")).Should().Be("http|172.31.250.6");
    }

    [Fact]
    public void Without_a_proxy_or_network__the_headers_are_not_read__and_a_malformed_one_is_refused_by_its_setting()
    {
        ProxyHeaders.IsConfigured(new ConfigurationBuilder().Build()).Should().BeFalse();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Prism:Rag:ForwardedHeaders:KnownNetworks:0", "not a network")]).Build();

        var act = () => ProxyHeaders.Configure(new ServiceCollection(), configuration);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Prism:Rag:ForwardedHeaders:KnownNetworks*not a network*");
    }

    private static async Task<WebApplication> StartAsync(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        ProxyHeaders.Configure(builder.Services, builder.Configuration);
        var app = builder.Build();
        app.UseForwardedHeaders();
        app.MapGet("/", (HttpContext context) => $"{context.Request.Scheme}|{context.Connection.RemoteIpAddress}");
        await app.StartAsync(Cancellation);
        return app;
    }

    private static async Task<string> SendAsync(TestServer server, string from)
    {
        var context = await server.SendAsync(
            request =>
            {
                request.Connection.RemoteIpAddress = IPAddress.Parse(from);
                request.Request.Headers["X-Forwarded-Proto"] = "https";
                request.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
            },
            Cancellation);
        using var reader = new StreamReader(context.Response.Body);
        return await reader.ReadToEndAsync(Cancellation);
    }
}
