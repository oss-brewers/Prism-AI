using System.ComponentModel;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Prism.Agents;
using Prism.Agents.Mcp;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;

namespace Prism.Studio.Runtime.Tests;

/// <summary>An MCP server on loopback over Streamable HTTP, with <c>echo</c> and <c>add</c>; a tool added later changes its list.</summary>
public sealed class McpDocsServer : IAsyncLifetime
{
    private WebApplication? _app;
    private readonly McpServerPrimitiveCollection<McpServerTool> _tools = [];

    public Uri Endpoint { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _tools.Add(McpServerTool.Create(([Description("The text.")] string text) => text, new McpServerToolCreateOptions { Name = "echo", Description = "Echoes the text." }));
        _tools.Add(McpServerTool.Create(([Description("A number.")] int a, [Description("Another.")] int b) => a + b, new McpServerToolCreateOptions { Name = "add", Description = "Adds." }));
        builder.Services.AddMcpServer(o => o.ToolCollection = _tools).WithHttpTransport();
        _app = builder.Build();
        _app.MapMcp("/mcp");
        await _app.StartAsync();
        Endpoint = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/mcp");
    }

    public void AddTool(string name) => _tools.Add(McpServerTool.Create(() => "new", new McpServerToolCreateOptions { Name = name, Description = "A new tool." }));

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

/// <summary>T2.4: a plan names an MCP server by name and gets its accepted tools under <c>&lt;server&gt;__&lt;tool&gt;</c>; a server whose tool list no
/// longer has the pinned hash offers none; a missing registration fails the build clearly.</summary>
[Trait("Category", "Runtime")]
public sealed class McpPlanTests(McpDocsServer server) : IClassFixture<McpDocsServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<AgentTestHost> HostAsync(params PublishedArtefact[] artefacts)
    {
        var host = await AgentTestHost.Create()
            .WithTenant("acme")
            .WithModel("chat", new ScriptedResponse { Text = "Done.", Repeat = true })
            .WithOptions(o =>
            {
                o.Tools.McpServerHosts.Add("127.0.0.1");
                o.Http.Outbound.AllowedHosts.Add("127.0.0.1");
                o.Http.Outbound.RequireTls = false;
            })
            .WithComposition(a => a.AddMcpTools())
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefacts))))
            .BuildAsync(Ct);
        var tenants = host.Services.GetRequiredService<ITenantStore>();
        var tenant = new TenantId("acme");
        if (await tenants.GetAsync(tenant, Ct) is null)
        {
            await tenants.CreateAsync(tenant, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        }

        var current = await tenants.ReadSettingsAsync(tenant, null, Ct);
        await tenants.WriteSettingsAsync(tenant, (current?.Settings ?? new TenantSettings()) with
        {
            Tools = new ToolPolicy { McpServers = [new TenantMcpServer { Name = "docs", Url = server.Endpoint, DefaultRisk = ToolRisk.ReadOnly }] },
        }, current?.Version ?? 0, "operator", Ct);
        return host;
    }

    private static PublishedArtefact Agent(string serverName, string pin, params string[] tools)
    {
        var mcp = new JsonObject { ["server"] = serverName, ["pinnedToolsHash"] = pin };
        if (tools.Length > 0)
        {
            mcp["tools"] = new JsonArray([.. tools.Select(t => (JsonNode)t)]);
        }

        return Plans.Artefact(Plans.Minimal(p =>
        {
            p["name"] = "support--docs-" + Math.Abs(pin.GetHashCode() % 1000) + tools.Length;
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["mcp"] = new JsonArray(mcp);
        }));
    }

    private static async Task<string> HashAsync(AgentTestHost host)
    {
        var registration = (await TenantMcpServers.ListAsync(host.Services, new TenantId("acme"), Ct)).Single();
        var provider = await McpToolProvider.CreateAsync(registration, host.Services.GetRequiredService<McpConnectionPool>(), new TenantId("acme"), Ct);
        return provider.ToolsHash;
    }

    private static async Task<IReadOnlyList<string>> ToolsOfferedAsync(AgentTestHost host, PublishedArtefact artefact)
    {
        await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Hi")] }, Ct);
        return [.. host.Model("chat").Requests[^1].Options?.Tools?.Select(t => t.Name) ?? []];
    }

    [Fact]
    public async Task The_accepted_tools_are_offered_under_the_servers_name()
    {
        await using var probe = await HostAsync();
        var hash = await HashAsync(probe);
        var only = Agent("docs", hash, "echo");
        var all = Agent("docs", hash);
        await using var host = await HostAsync(only, all);
        (await ToolsOfferedAsync(host, only)).Should().Equal("docs__echo");
        (await ToolsOfferedAsync(host, all)).Should().BeEquivalentTo("docs__echo", "docs__add");
    }

    [Fact]
    public async Task A_server_whose_list_changed_offers_none()
    {
        var stale = Agent("docs", "sha256:" + new string('0', 64));
        await using var host = await HostAsync(stale);
        (await ToolsOfferedAsync(host, stale)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_server_the_workspace_has_not_registered_fails_the_build_clearly()
    {
        var missing = Agent("crm", "sha256:" + new string('0', 64));
        await using var host = await HostAsync(missing);
        var build = () => new AgentPlanBuilderV1([], services: host.Services).BuildAsync(missing, Ct).AsTask();
        (await build.Should().ThrowAsync<AgentBuildException>()).Which.Error.Code.Should().Be(AgentPlanBuilderV1.McpNotRegistered);
        var unavailable = () => new AgentPlanBuilderV1([]).BuildAsync(missing, Ct).AsTask();
        (await unavailable.Should().ThrowAsync<AgentBuildException>()).Which.Error.Code.Should().Be(AgentPlanBuilderV1.McpUnavailable);
    }
}
