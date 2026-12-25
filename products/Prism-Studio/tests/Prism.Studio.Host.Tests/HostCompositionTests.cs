using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>The host composes the components for the roles that need them (T0.4; L11, section 2).</summary>
public sealed class HostCompositionTests
{
    private static readonly string[] ComponentAssemblies = ["Prism.Gateway", "Prism.Agents", "Prism.Workflows"];

    internal static WebApplicationBuilder Builder(params (string Key, string Value)[] values)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        foreach (var (key, value) in values)
        {
            builder.Configuration[key] = value;
        }

        return builder;
    }

    private static bool FromComponent(ServiceDescriptor d)
    {
        var assemblies = new[] { d.ServiceType.Assembly, d.ImplementationType?.Assembly, d.ImplementationInstance?.GetType().Assembly }
            .Where(a => a is not null).Select(a => a!.GetName().Name!);
        return assemblies.Any(name => ComponentAssemblies.Any(c => name == c || name.StartsWith(c + ".", StringComparison.Ordinal)));
    }

    [Fact]
    public void Design_alone_with_every_plane_over_http_registers_nothing_of_the_components()
    {
        var builder = Builder(
            ("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://gateway"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://agents"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"));
        builder.AddPrismStudioHost();
        builder.Services.Where(FromComponent).Should().BeEmpty();
    }

    [Fact]
    public void An_invalid_configuration_stops_the_host_before_it_starts() =>
        FluentActions.Invoking(() => Builder(("Prism:Studio:Host:Roles", "runtime")).AddPrismStudioHost())
            .Should().Throw<StudioConfigurationException>().WithMessage("*Prism:Studio:Stores:PostgreSql:ConnectionString*");
}

/// <summary>With the role runtime, against a migrated database, the three components' services resolve and the host reports ready.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class HostCompositionComponentTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task The_runtime_role_composes_the_three_components_and_is_ready()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"));
        builder.AddPrismStudioHost();
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(TestContext.Current.CancellationToken);

        host.Services.GetRequiredService<Prism.Gateway.IModelGateway>().Should().NotBeNull();
        host.Services.GetRequiredService<Prism.Agents.IAgentRunner>().Should().NotBeNull();

        var client = host.GetTestClient();
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await ready.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        ready.StatusCode.Should().Be(HttpStatusCode.OK, body);
        (await client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }
}
