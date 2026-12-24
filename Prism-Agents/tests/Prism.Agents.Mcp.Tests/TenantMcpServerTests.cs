using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>A tenant's own MCP servers (design 09, section 2; design 06, section 7; WP-2.7's note): the directory hands the registration a tenant
/// keeps in its settings to the provider, over Streamable HTTP and with the tenant's own secrets; a server at a host the deployment does not
/// list is not in the directory, and asking for it, or for a server the tenant does not have, is <c>tool.not_available</c>.</summary>
[Trait("Category", "Component")]
public sealed class TenantMcpServerTests
{
    private static async Task RegisterAsync(McpRig rig, TenantId tenant, params TenantMcpServer[] servers)
    {
        var tenants = rig.Services.GetRequiredService<ITenantStore>();
        await tenants.CreateAsync(tenant, new NewTenant { CreatedAt = rig.Clock.GetUtcNow() }, Ct);
        await tenants.WriteSettingsAsync(tenant, new TenantSettings { Tools = new ToolPolicy { McpServers = servers } }, 0, "operator", Ct);
    }

    private static TenantMcpServer Crm(McpRig rig) => new()
    {
        Name = "crm",
        Url = rig.Server.Endpoint,
        Headers = new Dictionary<string, string> { ["Authorization"] = "mcp-token" },
        DefaultRisk = ToolRisk.ReadOnly,
    };

    [Fact]
    public async Task A_tenants_server_at_a_listed_host_is_offered_with_the_tenants_own_secret()
    {
        await using var rig = await StartAsync(agents: o => o.Tools.McpServerHosts.Add("127.0.0.1"));
        await RegisterAsync(rig, TenantA, Crm(rig));

        var provider = await TenantMcpServers.CreateProviderAsync(rig.Services, TenantA, "crm", Ct);
        var header = await rig.InvokeAsync(await rig.FunctionAsync(provider, "crm__header", TenantA), new { name = "Authorization" }, TenantA);

        provider.Server.Should().Match<McpServerRegistration>(s => s.Transport == McpTransportKind.StreamableHttp && s.CredentialScope == McpCredentialScope.Tenant
            && s.DefaultRisk == ToolRisk.ReadOnly);
        provider.Describe().Select(d => d.Name).Should().Contain("crm__echo");
        header!.ToString().Should().Contain("tenant-a-token", "a tenant's server takes the tenant's own secret");
    }

    [Fact]
    public async Task A_server_at_a_host_the_deployment_does_not_list_is_not_offered()
    {
        await using var rig = await StartAsync(agents: o => o.Tools.McpServerHosts.Add("mcp.example.com"));
        await RegisterAsync(rig, TenantA, Crm(rig));

        (await TenantMcpServers.ListAsync(rig.Services, TenantA, Ct)).Should().BeEmpty();
        var create = () => TenantMcpServers.CreateProviderAsync(rig.Services, TenantA, "crm", Ct);
        (await create.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ToolNotAvailable);
    }

    [Fact]
    public async Task Another_tenant_does_not_have_a_tenants_server()
    {
        await using var rig = await StartAsync(agents: o => o.Tools.McpServerHosts.Add("127.0.0.1"));
        await RegisterAsync(rig, TenantA, Crm(rig));

        var create = () => TenantMcpServers.CreateProviderAsync(rig.Services, TenantB, "crm", Ct);

        (await create.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ToolNotAvailable);
        TenantMcpServers.Registration(Crm(rig)).Should().Match<McpServerRegistration>(r => r.Name == "crm" && r.Url == rig.Server.Endpoint && r.Headers["Authorization"] == "mcp-token");
    }
}
