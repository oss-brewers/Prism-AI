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
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=studio"));
        builder.AddPrismStudioHost();
        builder.Services.Where(FromComponent).Should().BeEmpty();
    }

    [Fact]
    public void A_design_part_apart_from_the_runtime_has_the_tool_sources_so_that_it_registers_and_tries_tools()
    {
        var builder = Builder(
            ("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://gateway"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://agents"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=studio"));
        builder.AddPrismStudioHost();
        using var provider = builder.Services.BuildServiceProvider();

        var kinds = provider.GetServices<Prism.Studio.Extensions.IToolSource>().Select(s => s.Kind).ToList();
        kinds.Should().Contain(["builtin", "http"]).And.OnlyHaveUniqueItems();
        kinds.Count.Should().BeGreaterThan(2, "the tool plugins' sources are there too");
        builder.Services.Where(FromComponent).Should().BeEmpty("the sources are Studio's own");
    }

    [Fact]
    public void Development_keys_stop_a_host_in_production()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration["Prism:Studio:Host:Roles"] = "apps";
        builder.Configuration["Prism:Studio:Stores:PostgreSql:ConnectionString"] = "Host=localhost;Database=unused";
        builder.Configuration["Prism:Studio:Development:Keys:0:Key"] = "dev-builder-0123456789abcdef";
        builder.Configuration["Prism:Studio:Development:Keys:0:Workspace"] = "acme";
        FluentActions.Invoking(() => builder.AddPrismStudioHost()).Should().Throw<StudioConfigurationException>().WithMessage("*Prism:Studio:Development:Keys*Production*");
    }

    [Theory]
    [InlineData("all", true)]
    [InlineData("design,apps", true)]
    [InlineData("runtime", false)]
    public void The_workspace_saga_runs_where_the_workspaces_and_the_planes_in_process_or_over_http_both_are(string roles, bool runs)
    {
        var builder = Builder(("Prism:Studio:Host:Roles", roles), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://gateway"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://agents"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=studio"));
        if (roles == "all")
        {
            builder = Builder(("Prism:Studio:Host:Roles", roles), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
                ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"));
        }

        builder.AddPrismStudioHost();
        builder.Services.Any(d => d.ServiceType == typeof(Workspaces.Lifecycle.WorkspaceSagaService)).Should().Be(runs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Prism_Agents_retention_is_on_by_default_only_with_its_management_login(bool management)
    {
        var builder = Builder(("Prism:Studio:Host:Roles", "all"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"));
        if (management)
        {
            builder.Configuration[StudioHostComposition.AgentsManagementConnection] = "Host=localhost;Database=unused;Username=m";
        }

        builder.AddPrismStudioHost();
        builder.Configuration[StudioHostComposition.AgentsRetentionInterval].Should().Be(management ? "01:00:00" : null);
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

        // A workspace's own address: on the public internet over https only (a provider's own, an Azure resource), never this host or its network.
        var guard = host.Services.GetRequiredService<Prism.Gateway.Hosting.IEndpointGuard>();
        guard.Should().BeOfType<Prism.Gateway.Security.PublicEndpointGuard>();
        guard.CheckAddress("acme", new Uri("https://api.anthropic.com/"), IPAddress.Parse("160.79.104.10")).Allowed.Should().BeTrue();
        guard.CheckAddress("acme", new Uri("https://models.internal/"), IPAddress.Parse("10.0.0.5")).Allowed.Should().BeFalse();
        guard.CheckAddress("acme", new Uri("https://localhost/"), IPAddress.Loopback).Allowed.Should().BeFalse();
        (await guard.CheckEndpointAsync("acme", new Uri("http://api.anthropic.com/"), TestContext.Current.CancellationToken)).Allowed.Should().BeFalse("plain http is refused");

        var client = host.GetTestClient();
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await ready.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        ready.StatusCode.Should().Be(HttpStatusCode.OK, body);
        (await client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_apps_role_serves_the_api_and_its_description()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "apps"),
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

        (await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        var refused = await client.GetAsync(new Uri("/api/v1/workspaces/acme/inbox", UriKind.Relative), TestContext.Current.CancellationToken);
        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("studio.auth.required");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/workspaces/acme/runs/run_none");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "dev-builder-0123456789abcdef");
        (await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }
}
