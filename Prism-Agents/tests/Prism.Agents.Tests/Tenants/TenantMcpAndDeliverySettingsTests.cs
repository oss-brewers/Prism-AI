using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Tenants;

/// <summary>A tenant's own MCP servers and the destination of its lifecycle deliveries in its settings (design 09, section 2; design 06, section 7;
/// design 11, section 9). A tenant's servers are the intersection of its list and the deployment's (<c>Prism:Agents:Tools:McpServerHosts</c>):
/// a server at a host the deployment does not list is refused when written and left out when read; each server needs a name and an http or
/// https address, and a name once. A delivery URL needs an absolute address and the reference of its signing secret. Both are part of the
/// settings' equality, and a change of either is named in the audit record's fields.</summary>
[Trait("Category", "Unit")]
public sealed class TenantMcpAndDeliverySettingsTests
{
    private static readonly TenantMcpServer Crm = new() { Name = "crm", Url = new Uri("https://mcp.crm.example/mcp"), Headers = new Dictionary<string, string> { ["Authorization"] = "crm-key" } };

    private static DeploymentPolicy Deployment(params string[] hosts)
    {
        var options = new PrismAgentsOptions();
        options.Tools.McpServerHosts = [.. hosts];
        return DeploymentPolicy.From(options);
    }

    private static TenantSettings With(params TenantMcpServer[] servers) => new() { Tools = new ToolPolicy { McpServers = servers } };

    [Fact]
    public void A_server_at_a_host_the_deployment_lists_is_accepted_and_kept()
    {
        var deployment = Deployment("*.crm.example");

        SettingsNarrowing.Check(With(Crm), deployment).Should().BeEmpty();
        var (narrowed, clamped) = SettingsNarrowing.Narrow(With(Crm), deployment);
        narrowed.Tools.McpServers.Should().Equal(Crm);
        clamped.Should().BeEmpty();
    }

    [Fact]
    public void A_server_at_a_host_the_deployment_does_not_list_is_refused_on_write_and_left_out_on_read()
    {
        var deployment = Deployment("mcp.other.example");

        var error = SettingsNarrowing.Check(With(Crm), deployment).Should().ContainSingle().Subject;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.SettingsExceedsDeployment, "Tools:McpServers:0:Url"));
        var (narrowed, clamped) = SettingsNarrowing.Narrow(With(Crm), deployment);
        narrowed.Tools.McpServers.Should().BeEmpty();
        clamped.Should().Equal("Tools:McpServers:crm");
        SettingsNarrowing.Check(With(Crm), Deployment()).Should().ContainSingle("a deployment lists no host by default, so no tenant registers a server");
    }

    [Fact]
    public void A_server_needs_a_name_an_http_address_and_a_name_of_its_own()
    {
        var deployment = Deployment("*.crm.example");

        SettingsNarrowing.Check(With(Crm with { Url = new Uri("ftp://mcp.crm.example/") }), deployment).Should().ContainSingle()
            .Which.Setting.Should().Be("Tools:McpServers:0");
        SettingsNarrowing.Check(With(Crm with { Name = " " }), deployment).Should().ContainSingle().Which.Setting.Should().Be("Tools:McpServers:0");
        SettingsNarrowing.Check(With(Crm, Crm with { Url = new Uri("https://b.crm.example/") }), deployment).Should().ContainSingle()
            .Which.Setting.Should().Be("Tools:McpServers:crm");
    }

    [Fact]
    public void A_delivery_url_needs_an_absolute_address_and_its_signing_secret()
    {
        var deployment = Deployment();
        TenantSettings Delivering(string url, string? secret) => new() { LifecycleDeliveries = new LifecycleDeliverySettings { Url = new Uri(url, UriKind.RelativeOrAbsolute), SigningSecret = secret } };

        SettingsNarrowing.Check(Delivering("https://hooks.acme.example/runs", "acme-webhook"), deployment).Should().BeEmpty();
        SettingsNarrowing.Check(Delivering("/runs", "acme-webhook"), deployment).Should().ContainSingle().Which.Setting.Should().Be("LifecycleDeliveries:Url");
        SettingsNarrowing.Check(Delivering("https://hooks.acme.example/runs", null), deployment).Should().ContainSingle().Which.Setting.Should().Be("LifecycleDeliveries:SigningSecret");
        SettingsNarrowing.Check(new TenantSettings(), deployment).Should().BeEmpty("a tenant delivers nothing by default");
    }

    [Fact]
    public void Servers_hosts_and_deliveries_are_part_of_the_settings_equality_and_named_when_changed()
    {
        With(Crm).Should().Be(With(Crm with { Headers = new Dictionary<string, string> { ["authorization"] = "crm-key" } }), "headers are compared by value, names ignoring case");
        With(Crm).Should().NotBe(With(Crm with { DefaultRisk = ToolRisk.ReadOnly }));
        new TenantSettings { Tools = new ToolPolicy { HttpFetchHosts = ["docs.example.com"] } }.Should().Be(new TenantSettings { Tools = new ToolPolicy { HttpFetchHosts = ["DOCS.example.com"] } });
        new TenantSettings { Tools = new ToolPolicy { HttpFetchHosts = [] } }.Should().NotBe(new TenantSettings(), "an empty list reaches no host, no list reaches the tool's");

        var delivering = new TenantSettings { LifecycleDeliveries = new LifecycleDeliverySettings { Url = new Uri("https://hooks.acme.example/"), SigningSecret = "acme-webhook" } };
        SettingsNarrowing.ChangedFields(new TenantSettings(), delivering).Should().Equal(nameof(TenantSettings.LifecycleDeliveries));
        SettingsNarrowing.ChangedFields(new TenantSettings(), With(Crm)).Should().Equal(nameof(TenantSettings.Tools));
    }
}
