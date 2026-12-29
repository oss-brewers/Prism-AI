using Microsoft.Extensions.Configuration;

namespace Prism.Studio.Host.Tests;

/// <summary>T12.3, L11, section 1: the start-up validation of a host whose parts run apart: each role with the planes it needs, the HTTP reader of
/// artefacts and the serving of the components' APIs; every problem names its key.</summary>
public sealed class HttpBindingOptionsTests
{
    private static StudioHostSettings Read(params (string Key, string Value)[] values) =>
        StudioHostSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value))).Build());

    private static IReadOnlyList<string> Problems(params (string Key, string Value)[] values) =>
        FluentActions.Invoking(() => Read(values)).Should().Throw<StudioConfigurationException>().Which.Problems;

    private static readonly (string, string)[] DesignOverHttp =
    [
        ("Prism:Studio:Host:Roles", "design"),
        ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://runtime:8080/"),
        ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://runtime:8080/"),
        ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://runtime:8080/"),
    ];

    [Fact]
    public void A_design_part_with_every_plane_over_HTTP_loads_no_component()
    {
        var settings = Read([.. DesignOverHttp, ("Prism:Studio:Host:PublicAddress", "https://studio.example"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db"),
            ("Prism:Studio:Planes:Agent:PathBase", "/agents-api/"), ("Prism:Studio:Planes:Agent:Retries", "1"), ("Prism:Studio:Planes:Agent:BreakerFailures", "3"),
            ("Prism:Studio:Planes:Agent:BreakerOpenFor", "00:00:05"), ("Prism:Studio:Planes:Agent:MaxConcurrentCalls", "8")]);
        settings.LoadsComponents.Should().BeFalse();
        settings.UsesHttpPlanes.Should().BeTrue();
        settings.Agent.PathBase.Should().Be("agents-api");
        settings.Agent.Retries.Should().Be(1);
        settings.Agent.BreakerFailures.Should().Be(3);
        settings.Agent.BreakerOpenFor.Should().Be(TimeSpan.FromSeconds(5));
        settings.Agent.MaxConcurrentCalls.Should().Be(8);
        var http = HttpPlaneComposition.Options(settings.Agent, HttpPlaneComposition.AgentsPath);
        http.PathBase.Should().Be("agents-api");
        http.Address.Should().Be(new Uri("http://runtime:8080/"));
        HttpPlaneComposition.Options(settings.Model).PathBase.Should().BeNull();
    }

    [Fact]
    public void A_plane_over_HTTP_needs_the_key_ring_and_the_issuer()
    {
        var problems = Problems(DesignOverHttp);
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Stores:PostgreSql:ConnectionString' is required: a plane bound over HTTP", StringComparison.Ordinal));
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Host:PublicAddress' is required", StringComparison.Ordinal));
    }

    [Fact]
    public void A_plane_over_HTTP_without_an_address_names_the_key() =>
        Problems(("Prism:Studio:Host:Roles", "apps"), ("Prism:Studio:Planes:Agent:Binding", "Http"))
            .Should().Contain(p => p.Contains("'Prism:Studio:Planes:Agent:Address' is required when the binding is Http", StringComparison.Ordinal));

    [Fact]
    public void A_runtime_that_reads_artefacts_over_HTTP_needs_the_design_parts_address()
    {
        var problems = Problems(("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db"),
            ("Prism:Studio:Artefacts:Reader", "Http"), ("Prism:Studio:Artefacts:Subject", " "));
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Artefacts:DesignPart' is required", StringComparison.Ordinal));
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Artefacts:Subject' is empty", StringComparison.Ordinal));

        var settings = Read(("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db"),
            ("Prism:Studio:Artefacts:Reader", "http"), ("Prism:Studio:Artefacts:DesignPart", "http://design:8080/"), ("Prism:Studio:Artefacts:Subject", "runtime-a"));
        settings.Artefacts.Reader.Should().Be(ArtefactReaderKind.Http);
        settings.Artefacts.Subject.Should().Be("runtime-a");
    }

    [Fact]
    public void A_reader_that_is_not_one_and_numbers_that_are_not_are_named()
    {
        var problems = Problems(("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Artefacts:Reader", "Disk"), ("Prism:Studio:Planes:Run:Retries", "-1"));
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Artefacts:Reader' is 'Disk'", StringComparison.Ordinal));
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Planes:Run:Retries' is '-1'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_runtime_hosts_are_read_as_a_list_or_as_text()
    {
        var settings = Read(("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db"), ("Prism:Studio:Artefacts:RuntimeHosts:0", "runtime-a"), ("Prism:Studio:Artefacts:RuntimeHosts:1", "runtime-b"));
        settings.Artefacts.RuntimeHosts.Should().Equal("runtime-a", "runtime-b");
        Read(("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db"),
            ("Prism:Studio:Artefacts:RuntimeHosts", "runtime-a; runtime-b")).Artefacts.RuntimeHosts.Should().Equal("runtime-a", "runtime-b");
    }

    [Fact]
    public void Only_a_runtime_host_with_an_issuer_serves_the_components_APIs()
    {
        var problems = Problems(("Prism:Studio:Host:Roles", "scheduler"), ("Prism:Studio:Runtime:ServeComponentApis", "true"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db"));
        problems.Should().Contain(p => p.Contains("on a host without the role 'runtime'", StringComparison.Ordinal));
        problems.Should().Contain(p => p.Contains("'Prism:Studio:Host:PublicAddress' is required when 'Prism:Studio:Runtime:ServeComponentApis' is true", StringComparison.Ordinal));
        Read(("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Runtime:ServeComponentApis", "true"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db")).ServesComponentApis.Should().BeTrue();
    }
}

/// <summary>T12.3, T12.4, L11, section 2: a part of the Compose file of the parts apart composes alone with every plane over HTTP, and loads no
/// component. The scheduler and channels roles compose Studio's modules for their leased work and serve no route of Studio's.</summary>
public sealed class PartsCompositionTests
{
    [Theory]
    [InlineData("design")]
    [InlineData("apps")]
    [InlineData("scheduler")]
    [InlineData("channels")]
    public void A_part_composes_alone_with_its_planes_over_HTTP(string role)
    {
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", role),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db.invalid;Database=prism;Username=u;Password=p"),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://runtime:8080/"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://runtime:8080/"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://runtime:8080/"));
        builder.AddPrismStudioHost();
        using var host = builder.Build();
        host.Services.GetService(typeof(Prism.Agents.IAgentRunner)).Should().BeNull();
        host.Services.GetService(typeof(Planes.IAgentPlane)).Should().BeOfType<Planes.Http.HttpAgentPlane>();
    }

    [Fact]
    public async Task The_scheduler_part_dispatches_schedules_and_serves_no_route_of_studios()
    {
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "scheduler"),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db.invalid;Database=prism;Username=u;Password=p"),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://runtime:8080/"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://runtime:8080/"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://runtime:8080/"));
        builder.AddPrismStudioHost();
        builder.Services.Should().Contain(d => d.ImplementationType == typeof(Apps.Triggers.TriggerWorkService));
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        var endpoints = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)host).DataSources.SelectMany(s => s.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? string.Empty).ToList();
        endpoints.Should().NotContain(p => p.StartsWith("/api", StringComparison.Ordinal)).And.Contain("/health/ready/scheduler");
    }
}
