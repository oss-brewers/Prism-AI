using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents;
using Prism.Agents.Mcp;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Planes.InProcess;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T8.3 at run time, against an MCP server on loopback: the agent plane reads a server's list through Prism-Agents' MCP client with the
/// hash Prism-Agents compares a pin with, so that what an administrator accepts in Studio is what the runtime lets through; an agent published
/// against the accepted list calls the server's tool; once the server lists anything else, the published agent is offered none of its tools.</summary>
[Trait("Category", "Runtime")]
public sealed class McpCatalogueRuntimeTests(McpDocsServer server) : IClassFixture<McpDocsServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Principal Refresher = new(new WorkspaceId("acme"), "system:mcp-refresh", PrincipalKind.System);

    private async Task<AgentTestHost> HostAsync(string? pin, params PublishedArtefact[] artefacts)
    {
        var host = await AgentTestHost.Create()
            .WithTenant("acme")
            .WithModel("chat", ScriptedSteps.ToolCall("docs__echo", new { text = "hello from the plan" }), ScriptedResponse.WithText("Done."), new ScriptedResponse { Text = "Done.", Repeat = true })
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

        // What the projection gives Prism-Agents for an accepted server (McpServerRow.Projection): its slug, address and the accepted hash.
        var current = await tenants.ReadSettingsAsync(tenant, null, Ct);
        await tenants.WriteSettingsAsync(tenant, (current?.Settings ?? new TenantSettings()) with
        {
            Tools = new ToolPolicy { McpServers = [new TenantMcpServer { Name = "docs", Url = server.Endpoint, DefaultRisk = ToolRisk.ReadOnly, PinnedToolsHash = pin }] },
        }, current?.Version ?? 0, "operator", Ct);
        return host;
    }

    private static InProcessAgentPlane Plane(AgentTestHost host) => new(new AgentServices(null!, null!, null!, null!, null!, null!, null!, [])
    {
        Mcp = host.Services.GetRequiredService<McpConnectionPool>(),
    }, TimeProvider.System);

    private static PublishedArtefact Agent(string pin) => Plans.Artefact(Plans.Minimal(p =>
    {
        p["name"] = "support--crm";
        p["model"] = new JsonObject { ["target"] = "scripted/chat" };
        p["mcp"] = new JsonArray(new JsonObject { ["server"] = "docs", ["pinnedToolsHash"] = pin, ["tools"] = new JsonArray("echo") });
    }));

    [Fact]
    public async Task The_plane_reads_the_list_with_the_hash_Prism_Agents_compares_a_pin_with()
    {
        await using var host = await HostAsync(null);
        var listed = await Plane(host).ListMcpToolsAsync(Refresher, new AgentMcpServer("docs", server.Endpoint), Ct);

        var registration = (await TenantMcpServers.ListAsync(host.Services, new TenantId("acme"), Ct)).Single();
        var provider = await McpToolProvider.CreateAsync(registration, host.Services.GetRequiredService<McpConnectionPool>(), new TenantId("acme"), Ct);
        listed.Hash.Should().Be(provider.ToolsHash);
        listed.Tools.Select(t => t.Name).Should().Contain(["add", "echo"]);
        var echo = listed.Tools.Single(t => t.Name == "echo");
        echo.Description.Should().Be("Echoes the text.", "the server's own text, read back from the block Prism-Agents shows a model");
        echo.InputSchema.GetProperty("properties").TryGetProperty("text", out _).Should().BeTrue();
        echo.Risk.Should().BeOneOf("ReadOnly", "StateChanging", "Destructive");
    }

    [Fact]
    public async Task An_agent_published_against_the_accepted_list_calls_its_tool_and_is_offered_none_once_the_server_lists_another()
    {
        string accepted;
        await using (var probe = await HostAsync(null))
        {
            accepted = (await Plane(probe).ListMcpToolsAsync(Refresher, new AgentMcpServer("docs", server.Endpoint), Ct)).Hash;
        }

        var agent = Agent(accepted);
        await using var host = await HostAsync(accepted, agent);
        await host.RunAsync(new RunRequest { Agent = agent.Ref.Name, AgentVersion = agent.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Echo something.")] }, Ct);
        host.Model("chat").Requests[0].Options!.Tools!.Select(t => t.Name).Should().Equal("docs__echo");
        var result = host.Model("chat").Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        result.Result!.ToString().Should().Contain("hello from the plan", "the tool was called on the server");

        // The server lists another tool: a runtime that reads its list now (a new connection; a connection's list is kept for
        // Prism:Agents:Mcp:ToolListRefresh) withholds the server's tools from the agent pinned to the accepted list.
        server.AddTool("later");
        await using var later = await HostAsync(accepted, agent);
        await later.RunAsync(new RunRequest { Agent = agent.Ref.Name, AgentVersion = agent.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Again.")] }, Ct);
        (later.Model("chat").Requests[0].Options?.Tools ?? []).Should().BeEmpty("the server's list no longer has the accepted hash");
    }
}
