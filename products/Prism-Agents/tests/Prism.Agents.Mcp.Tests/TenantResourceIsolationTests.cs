using System.Text.Json;
using Prism.Agents.Tenancy;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7, TEN-7: connections to MCP servers are held per tenant (design 06, section 7). Two tenants with the same server name hold
/// distinct connections and credentials, and a call of one never uses the other's connection; a server whose credential is the deployment's
/// sends that one credential, still over each tenant's own connection. Joins the class of WP-3.5 for clients (STATUS.md, section 4).</summary>
[Trait("Category", "Component")]
public sealed class TenantResourceIsolationTests
{
    [Fact]
    public async Task Two_tenants_with_the_same_server_name_hold_distinct_connections_and_credentials()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync(tenant: TenantA);
        var header = (await provider.CreateToolsAsync(new(TenantA, RunId.New(rig.Clock), "support", null, rig.Services), Ct)).Single(f => f.Name == "test__header");

        var a = await rig.InvokeAsync(header, tenant: TenantA);
        var b = await rig.InvokeAsync(header, tenant: TenantB);

        Text(a).Should().Be("Bearer tenant-a-token-3e9d");
        Text(b).Should().Be("Bearer tenant-b-token-a42b");
        (rig.Pool.CountOf(TenantA), rig.Pool.CountOf(TenantB)).Should().Be((1, 1));
        rig.Pool.ClientsOf(TenantA).Single().Should().NotBeSameAs(rig.Pool.ClientsOf(TenantB).Single());
        rig.Secrets.Reads.Should().Contain([(TenantA.Value, "mcp-token"), (TenantB.Value, "mcp-token")]).And.NotContain((null, "mcp-token"));
    }

    [Fact]
    public async Task A_call_of_one_tenant_never_uses_the_others_connection()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync(tenant: TenantA);
        var header = await rig.FunctionAsync(provider, "test__header", TenantA);
        await rig.InvokeAsync(header, tenant: TenantB);
        var clientA = rig.Pool.ClientsOf(TenantA).Single();
        var clientB = rig.Pool.ClientsOf(TenantB).Single();

        var answers = new List<(TenantId Tenant, string Header)>();
        foreach (var tenant in new[] { TenantA, TenantB, TenantB, TenantA, TenantA, TenantB })
        {
            answers.Add((tenant, Text(await rig.InvokeAsync(header, tenant: tenant))));
        }

        answers.Where(x => x.Tenant == TenantA).Should().OnlyContain(x => x.Header == "Bearer tenant-a-token-3e9d");
        answers.Where(x => x.Tenant == TenantB).Should().OnlyContain(x => x.Header == "Bearer tenant-b-token-a42b");
        rig.Pool.ClientsOf(TenantA).Should().ContainSingle().Which.Should().BeSameAs(clientA);
        rig.Pool.ClientsOf(TenantB).Should().ContainSingle().Which.Should().BeSameAs(clientB);
        rig.Pool.Connections.Should().Be(2);
    }

    [Fact]
    public async Task A_deployment_credential_is_sent_by_each_tenants_own_connection()
    {
        await using var rig = await StartAsync();
        var shared = rig.Registration() with { CredentialScope = McpCredentialScope.Deployment };
        var header = await rig.FunctionAsync(await rig.ProviderAsync(shared, TenantA), "test__header", TenantA);

        var a = await rig.InvokeAsync(header, tenant: TenantA);
        var b = await rig.InvokeAsync(header, tenant: TenantB);

        (Text(a), Text(b)).Should().Be(("Bearer deployment-token-55c0", "Bearer deployment-token-55c0"));
        (rig.Pool.CountOf(TenantA), rig.Pool.CountOf(TenantB)).Should().Be((1, 1));
    }

    internal static string Text(object? result) => result switch
    {
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } json => json.GetString()!,
        _ => JsonSerializer.Serialize(result),
    };
}
