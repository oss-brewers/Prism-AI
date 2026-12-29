using Microsoft.Extensions.Configuration;

namespace Prism.Studio.Host.Tests;

/// <summary>Each invalid configuration fails start-up with its key named (T0.4; L11, section 1).</summary>
public sealed class HostOptionsTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static readonly (string, string) Address = ("Prism:Studio:Host:PublicAddress", "https://studio.example");
    private static readonly (string, string) Connection = ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=db;Database=prism");

    private static StudioConfigurationException Fails(params (string Key, string Value)[] values) =>
        FluentActions.Invoking(() => StudioHostSettings.Read(Config(values))).Should().Throw<StudioConfigurationException>().Which;

    [Fact]
    public void The_design_role_needs_a_public_address() =>
        Fails(Connection).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Host:PublicAddress");

    [Fact]
    public void An_unknown_role_is_named() =>
        Fails(("Prism:Studio:Host:Roles", "apps,cooking"), Connection).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Host:Roles").And.Contain("cooking");

    [Fact]
    public void An_http_plane_needs_an_address() =>
        Fails(Address, Connection, ("Prism:Studio:Planes:Agent:Binding", "Http")).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Planes:Agent:Address");

    [Fact]
    public void A_binding_that_is_not_one_is_named() =>
        Fails(Address, Connection, ("Prism:Studio:Planes:Run:Binding", "Carrier pigeon")).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Planes:Run:Binding");

    [Fact]
    public void The_context_role_needs_the_context_plane() =>
        Fails(("Prism:Studio:Host:Roles", "runtime,context"), Connection).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Planes:Context:Enabled");

    [Fact]
    public void Loading_the_components_needs_a_connection_string() =>
        Fails(("Prism:Studio:Host:Roles", "runtime")).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Stores:PostgreSql:ConnectionString");

    [Fact]
    public void A_bad_address_and_a_bad_duration_are_named() =>
        Fails(("Prism:Studio:Host:PublicAddress", "not an address"), ("Prism:Studio:Host:ShutdownGrace", "soon"), Connection).Problems
            .Should().Contain(p => p.Contains("Prism:Studio:Host:PublicAddress")).And.Contain(p => p.Contains("Prism:Studio:Host:ShutdownGrace"));

    [Fact]
    public void Every_problem_is_reported_at_once() =>
        Fails(("Prism:Studio:Host:Roles", "design,nonsense"), ("Prism:Studio:Planes:Model:Binding", "Http")).Problems.Should().HaveCountGreaterThanOrEqualTo(3);

    [Fact]
    public void All_is_every_role_but_context_unless_the_context_plane_is_on()
    {
        StudioHostSettings.Read(Config(Address, Connection)).Roles.Should().Be(HostRoles.All);
        StudioHostSettings.Read(Config(Address, Connection, ("Prism:Studio:Planes:Context:Enabled", "true"))).Has(HostRoles.Context).Should().BeTrue();
    }

    [Fact]
    public void Design_alone_with_every_plane_over_http_loads_no_component()
    {
        var settings = StudioHostSettings.Read(Config(
            ("Prism:Studio:Host:Roles", "design"), Address,
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://gateway"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://agents"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"), Connection));
        settings.LoadsComponents.Should().BeFalse("the planes are reached over HTTP; the database only holds the key ring that signs their tokens");
    }

    [Fact]
    public void The_runtime_role_loads_the_components() =>
        StudioHostSettings.Read(Config(("Prism:Studio:Host:Roles", "runtime"), Connection)).LoadsComponents.Should().BeTrue();

    [Fact]
    public void Single_tenancy_on_a_public_address_stops_the_host_and_names_the_confirmation() =>
        Fails(Address, Connection, ("Prism:Studio:Tenancy:Mode", "Single"), ("Prism:Studio:Tenancy:SingleWorkspace", "eval"), ("ASPNETCORE_HTTP_PORTS", "8080"))
            .Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Tenancy:AllowSingleOutsideLoopback");

    [Fact]
    public void Single_tenancy_needs_the_database() =>
        Fails(("Prism:Studio:Host:Roles", "design"), Address, ("Prism:Studio:Tenancy:Mode", "Single"), ("Prism:Studio:Tenancy:SingleWorkspace", "eval"),
                ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://g"),
                ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://a"),
                ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://w"))
            .Problems.Should().Contain(p => p.Contains("Prism:Studio:Stores:PostgreSql:ConnectionString", StringComparison.Ordinal) && p.Contains("Tenancy:Mode", StringComparison.Ordinal));

    [Fact]
    public void The_listen_addresses_come_from_urls_or_ports()
    {
        StudioHostSettings.ListenAddresses(Config(("urls", "http://localhost:5000;http://0.0.0.0:6000"))).Should().HaveCount(2);
        StudioHostSettings.ListenAddresses(Config(("ASPNETCORE_HTTP_PORTS", "8080"))).Should().Equal("http://*:8080");
        StudioHostSettings.ListenAddresses(Config()).Should().Equal("http://localhost:5000");
    }
}
