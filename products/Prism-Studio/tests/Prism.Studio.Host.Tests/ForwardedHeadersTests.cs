using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Host.Tests;

/// <summary>Behind a proxy that ends TLS (L11, section 1; design 07, section 2): the host believes the forwarded headers of the proxies the
/// deployment names in <c>Prism:Studio:Http:ForwardedHeaders</c>, and of no other address; without the setting it reads none, and a request
/// that arrives over plain HTTP is refused its credentials as before.</summary>
public sealed class ForwardedHeadersTests : IAsyncDisposable
{
    private const string Proxy = "10.0.0.5", Stranger = "203.0.113.9";
    private static readonly (string, string) Roles = ("Prism:Studio:Host:Roles", "apps");
    private static readonly (string, string) Connection = ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db;Database=prism");
    private WebApplication? app;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The host's own pipeline (MapPrismStudioHost) in the environment Production, where credentials are refused over plain HTTP, with one
    // protected route behind it that answers what the request looks like. The test server gives a request no address: the filter, which runs
    // before the host's pipeline as the connection does, gives it the one the test names.
    private async Task<HttpClient> StartAsync(params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        foreach (var (key, value) in (IEnumerable<(string, string)>)[Roles, Connection, .. values])
        {
            builder.Configuration[key] = value;
        }

        builder.Services.AddSingleton(StudioHostSettings.Read(builder.Configuration));
        builder.Services.AddHealthChecks();
        builder.Services.AddAntiforgery();
        builder.Services.AddSingleton<IStartupFilter, ConnectionAddress>();
        app = builder.Build();
        app.MapPrismStudioHost();
        app.MapGroup("/api/v1/echo").Protected().MapGet("/", (HttpContext http) => Results.Json(new
        {
            scheme = http.Request.Scheme,
            host = http.Request.Host.Value,
            address = http.Connection.RemoteIpAddress?.ToString(),
            cookie = HostCookies.For(http.RequestServices.GetRequiredService<IConfiguration>(), http.RequestServices.GetRequiredService<IHostEnvironment>())
                .Options(http.Request, SameSiteMode.Lax, "/api").Secure,
        }));
        await app.StartAsync(Ct);
        return app.GetTestClient();
    }

    private sealed class ConnectionAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => pipeline =>
        {
            pipeline.Use(async (context, following) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Connection", out var from))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(from.ToString());
                    context.Request.Headers.Remove("X-Test-Connection");
                }

                await following(context);
            });
            next(pipeline);
        };
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> AskAsync(HttpClient client, string from, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://studio.internal:8080/api/v1/echo/"));
        request.Headers.Add("X-Test-Connection", from);
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        using var response = await client.SendAsync(request, Ct);
        return (response.StatusCode, JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct)));
    }

    private static readonly (string, string)[] Forwarded =
        [("X-Forwarded-Proto", "https"), ("X-Forwarded-Host", "studio.example"), ("X-Forwarded-For", "198.51.100.7")];

    [Fact]
    public async Task A_named_proxy_s_headers_give_the_caller_s_scheme_host_and_address()
    {
        var client = await StartAsync(("Prism:Studio:Http:ForwardedHeaders:KnownProxies:0", Proxy));

        var (status, body) = await AskAsync(client, Proxy, Forwarded);

        status.Should().Be(HttpStatusCode.OK, "the caller used HTTPS, which the proxy ended");
        body.GetProperty("scheme").GetString().Should().Be("https");
        body.GetProperty("host").GetString().Should().Be("studio.example");
        body.GetProperty("address").GetString().Should().Be("198.51.100.7", "limits and session records name the caller, not the proxy");
        body.GetProperty("cookie").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_proxy_in_a_named_network_is_believed()
    {
        var client = await StartAsync(("Prism:Studio:Http:ForwardedHeaders:KnownNetworks", "10.0.0.0/24; 192.168.7.0/24"));

        var (status, body) = await AskAsync(client, Proxy, Forwarded);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("address").GetString().Should().Be("198.51.100.7");
    }

    [Fact]
    public async Task The_headers_of_an_address_that_is_not_named_are_ignored()
    {
        var client = await StartAsync(("Prism:Studio:Http:ForwardedHeaders:KnownProxies:0", Proxy));

        var (status, body) = await AskAsync(client, Stranger, Forwarded);

        status.Should().Be(HttpStatusCode.BadRequest, "the request arrived over plain HTTP, whatever its headers claim");
        body.GetProperty("code").GetString().Should().Be(RequestProtectionCodes.HttpsRequired);
    }

    [Fact]
    public async Task The_loopback_address_is_not_believed_unless_it_is_named()
    {
        var client = await StartAsync(("Prism:Studio:Http:ForwardedHeaders:KnownProxies:0", Proxy));

        var (status, _) = await AskAsync(client, "127.0.0.1", Forwarded);

        status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Without_the_setting_no_forwarded_header_is_read()
    {
        var client = await StartAsync();

        var (status, body) = await AskAsync(client, Proxy, Forwarded);

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("code").GetString().Should().Be(RequestProtectionCodes.HttpsRequired);
        app!.Services.GetRequiredService<StudioHostSettings>().ForwardedHeaders.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task Only_as_many_proxies_as_the_limit_are_believed()
    {
        // One proxy by default: of two addresses in X-Forwarded-For the last is the caller the proxy saw; the first is the caller's own claim.
        var client = await StartAsync(("Prism:Studio:Http:ForwardedHeaders:KnownProxies:0", Proxy));

        var (_, body) = await AskAsync(client, Proxy, ("X-Forwarded-Proto", "https"), ("X-Forwarded-For", "192.0.2.66, 198.51.100.7"));

        body.GetProperty("address").GetString().Should().Be("198.51.100.7");
    }

    [Fact]
    public void A_value_that_is_no_address_network_or_count_stops_the_host_with_its_key()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [Roles.Item1] = Roles.Item2,
            [Connection.Item1] = Connection.Item2,
            ["Prism:Studio:Http:ForwardedHeaders:KnownProxies:0"] = "the-proxy",
            ["Prism:Studio:Http:ForwardedHeaders:KnownNetworks:0"] = "10.0.0.0/99",
            ["Prism:Studio:Http:ForwardedHeaders:ForwardLimit"] = "0",
        }).Build();

        var problems = FluentActions.Invoking(() => StudioHostSettings.Read(configuration)).Should().Throw<StudioConfigurationException>().Which.Problems;

        problems.Should().HaveCount(3);
        problems.Should().Contain(p => p.Contains("Prism:Studio:Http:ForwardedHeaders:KnownProxies") && p.Contains("the-proxy"));
        problems.Should().Contain(p => p.Contains("Prism:Studio:Http:ForwardedHeaders:KnownNetworks") && p.Contains("10.0.0.0/99"));
        problems.Should().Contain(p => p.Contains("Prism:Studio:Http:ForwardedHeaders:ForwardLimit"));
    }

    [Fact]
    public void The_host_composes_with_the_proxies_its_configuration_names()
    {
        var builder = HostCompositionTests.Builder(
            Roles, Connection,
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"), ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Http:ForwardedHeaders:KnownProxies", "10.0.0.5, ::1"), ("Prism:Studio:Http:ForwardedHeaders:ForwardLimit", "2"));

        var settings = builder.AddPrismStudioHost();

        settings.ForwardedHeaders.Enabled.Should().BeTrue();
        settings.ForwardedHeaders.KnownProxies.Should().Equal("10.0.0.5", "::1");
        var options = settings.ForwardedHeaders.ToOptions();
        options.KnownProxies.Should().Equal(IPAddress.Parse("10.0.0.5"), IPAddress.IPv6Loopback);
        options.KnownIPNetworks.Should().BeEmpty("the framework's loopback default is not the operator's word");
        options.ForwardLimit.Should().Be(2);
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null)
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
            await app.DisposeAsync();
        }
    }
}
