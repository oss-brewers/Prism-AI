using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;

namespace PrismRag.Agents.Tests;

/// <summary>The MCP servers' routes and an Agent node's MCP tools, against an MCP server in the test process (WP-6.9).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class McpServerTests(AgentsHost fixture) : IClassFixture<AgentsHost>, IAsyncLifetime
{
    private McpTestServer? _server;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private McpTestServer Server => _server ?? throw new InvalidOperationException("Not started.");

    public async ValueTask InitializeAsync() => _server = await McpTestServer.StartAsync(Cancellation);

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_server_is_registered_tested_changed_and_deleted__and_its_header_values_are_never_returned()
    {
        using var owner = await fixture.OwnerAsync();
        var name = Name("docs");

        var (created, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name, transport = "http", url = Server.Endpoint, headers = new { Authorization = "Bearer mcp-header-secret" }, tools = new { slow = new { timeoutMs = 500 } } });
        var id = body.GetProperty("id").GetString();
        var (tested, test, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/mcp-servers/{id}:test");
        var (listedTools, tools, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/mcp-servers/{id}/tools");
        var (duplicate, duplicateBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name, transport = "http", url = Server.Endpoint });
        var (updated, updatedBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{id}", new { tools = new { echo = new { requireApproval = true } } });
        var (got, gotBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/mcp-servers/{id}");
        var (listed, list, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/mcp-servers");
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/mcp-servers/{id}");
        var (missing, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/mcp-servers/{id}");
        var (missingTest, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/mcp-servers/{id}:test");
        var (missingDelete, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/mcp-servers/{id}");
        var (missingUpdate, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{id}", new { name = "x" });

        created.Should().Be(HttpStatusCode.Created);
        body.GetProperty("headers").EnumerateArray().Select(header => header.GetString()).Should().ContainSingle().Which.Should().BeEquivalentTo("Authorization");
        body.ToString().Should().NotContain("mcp-header-secret");
        (tested, test.GetProperty("succeeded").GetBoolean()).Should().Be((HttpStatusCode.OK, true));
        test.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).Should().Contain(["echo", "add", "header"]);
        listedTools.Should().Be(HttpStatusCode.OK);
        tools.EnumerateArray().Single(tool => tool.GetProperty("name").GetString() == "add").GetProperty("schema").GetProperty("properties").TryGetProperty("a", out _).Should().BeTrue();
        Server.Authorization.Should().Be("Bearer mcp-header-secret", "the header's value is revealed into the connection only");
        (duplicate, duplicateBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, AgentsErrors.McpServerNameTaken));
        updated.Should().Be(HttpStatusCode.OK);
        updatedBody.GetProperty("tools").GetProperty("echo").GetProperty("requireApproval").GetBoolean().Should().BeTrue();
        (got, gotBody.GetProperty("name").GetString()).Should().Be((HttpStatusCode.OK, name));
        listed.Should().Be(HttpStatusCode.OK);
        list.EnumerateArray().Should().Contain(item => item.GetProperty("id").GetString() == id);
        list.ToString().Should().NotContain("mcp-header-secret");
        (deleted, missing, missingTest, missingDelete, missingUpdate).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task A_private_address__stdio__a_bad_name_and_an_unknown_transport__are_refused__and_a_server_that_does_not_answer_fails_its_test()
    {
        using var owner = await fixture.OwnerAsync();

        var (privateAddress, privateBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = Name("inside"), transport = "http", url = "http://10.1.2.3/mcp" });
        var (stdio, stdioBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = Name("local"), transport = "stdio", command = "node" });
        var (invalid, invalidBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = "no spaces", transport = "carrier-pigeon" });
        var (_, quiet, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = Name("quiet"), transport = "http", url = "http://127.0.0.1:1/mcp" });
        var (tested, test, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/mcp-servers/{quiet.GetProperty("id").GetString()}:test");
        var (toolsOfQuiet, quietTools, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/mcp-servers/{quiet.GetProperty("id").GetString()}/tools");
        var (badUpdate, badUpdateBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{quiet.GetProperty("id").GetString()}", new { url = "http://192.168.1.1/mcp" });

        (privateAddress, Fields(privateBody)).Should().Be((HttpStatusCode.BadRequest, "url"));
        privateBody.ToString().Should().Contain("private address");
        (stdio, Fields(stdioBody)).Should().Be((HttpStatusCode.BadRequest, "command"));
        invalid.Should().Be(HttpStatusCode.BadRequest);
        invalidBody.GetProperty("errors").EnumerateObject().Select(field => field.Name).Should().Contain(["name", "transport"]);
        (tested, test.GetProperty("succeeded").GetBoolean()).Should().Be((HttpStatusCode.OK, false));
        test.GetProperty("error").GetString().Should().NotBeNullOrEmpty();
        (toolsOfQuiet, quietTools.GetProperty("code").GetString()).Should().Be((HttpStatusCode.ServiceUnavailable, AgentsErrors.McpServerInvalid));
        (badUpdate, Fields(badUpdateBody)).Should().Be((HttpStatusCode.BadRequest, "url"));
    }

    [Fact]
    public async Task An_update__renames__readdresses_and_replaces_headers__refuses_a_taken_or_bad_name__and_a_stdio_server_is_found_by_id()
    {
        using var owner = await fixture.OwnerAsync();
        var (first, second, renamed, local) = (Name("upd-a"), Name("upd-b"), Name("upd-c"), Name("upd-io"));
        var (_, created, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = first, transport = "sse", url = "https://1.1.1.1/sse", headers = new { token = "first-header" } });
        await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = second, transport = "http", url = "https://1.0.0.1/mcp" });
        var (_, stdio, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name = local, transport = "stdio", command = "npx", arguments = new[] { "-y", "one" } });
        var id = created.GetProperty("id").GetString();

        var (taken, takenBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{id}", new { name = second });
        var (bad, badBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{id}", new { name = "no spaces" });
        var (updated, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{id}", new { name = renamed, url = "https://1.1.1.1/sse2", headers = new { key = "second-header" }, arguments = new[] { "ignored" } });
        var (stdioUpdated, stdioBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/mcp-servers/{stdio.GetProperty("id").GetString()}", new { arguments = new[] { "-y", "two" }, url = "https://1.1.1.1/ignored" });
        var found = await InScopeAsync(services => services.GetRequiredService<IMcpServerDirectory>().FindAsync(stdio.GetProperty("id").GetString()!, Cancellation));
        var missing = await InScopeAsync(services => services.GetRequiredService<IMcpServerDirectory>().FindAsync(IdFactory.System.NewGuid().ToString(), Cancellation));

        (taken, takenBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, AgentsErrors.McpServerNameTaken));
        (bad, Fields(badBody)).Should().Be((HttpStatusCode.BadRequest, "name"));
        updated.Should().Be(HttpStatusCode.OK);
        (body.GetProperty("name").GetString(), body.GetProperty("url").GetString()).Should().Be((renamed, "https://1.1.1.1/sse2"));
        body.GetProperty("headers").EnumerateArray().Select(header => header.GetString()).Should().Equal("key");
        stdioUpdated.Should().Be(HttpStatusCode.OK);
        stdioBody.GetProperty("url").ValueKind.Should().Be(JsonValueKind.Null, "a stdio server has no address");
        stdioBody.GetProperty("arguments").EnumerateArray().Select(arg => arg.GetString()).Should().Equal("-y", "two");
        found!.Transport.Should().Be(McpTransports.Stdio);
        (found.Url, found.Command, found.Arguments.Count).Should().Be((null, "npx", 2));
        missing.Should().BeNull();
    }

    [Fact]
    public async Task A_host_without_the_MCP_client__fails_an_activation_that_names_a_server__and_one_without_a_tool_list_gets_every_enabled_tool()
    {
        using var owner = await fixture.OwnerAsync();
        var name = Name("all");
        await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name, transport = "http", url = Server.Endpoint, tools = new { slow = new { enabled = false }, fail = new { enabled = false } } });
        var request = new AgentToolRequest(WorkspaceId.Parse(fixture.Team), RunId.New(), "agent", [JsonSerializer.SerializeToElement(new { server = name })]);

        var tools = await InScopeAsync(services => Activator(services).CreateAsync(request, Cancellation).AsTask());
        var failure = await FluentActions.Awaiting(() => InScopeAsync(services => new ToolActivator(
                new ToolCatalog([]), services.GetRequiredService<ToolCredentials>(), services.GetRequiredService<IGuardedHttpClientFactory>(), new WithoutMcp(services))
            .CreateAsync(request, Cancellation).AsTask())).Should().ThrowAsync<NodeFailedException>();

        tools.Select(tool => tool.Name).Should().BeEquivalentTo(["echo", "add", "header"]);
        failure.Which.Code.Should().Be(AgentsErrors.ToolUnknown);
        failure.Which.Message.Should().Contain("tools.mcp");
    }

    // A host's services as if the plugin tools.mcp were not enabled.
    private sealed class WithoutMcp(IServiceProvider inner) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IMcpToolSource) ? null : inner.GetService(serviceType);
    }

    [Fact]
    public async Task A_member_lists_servers__and_only_one_who_manages_integrations_changes_or_tests_them()
    {
        using var member = await fixture.MemberAsync("editor");

        var (listed, _, _) = await AgentsHost.SendAsync(member, HttpMethod.Get, "api/v1/mcp-servers");
        var (created, _, _) = await AgentsHost.SendAsync(member, HttpMethod.Post, "api/v1/mcp-servers", new { name = "mine", transport = "http", url = Server.Endpoint });
        var (exported, _, _) = await AgentsHost.SendAsync(member, HttpMethod.Get, "api/v1/mcp-servers:export");

        (listed, created, exported).Should().Be((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task An_agent_nodes_MCP_tools__are_activated_by_server_name__wrapped__and_an_unknown_server_fails_the_activation()
    {
        using var owner = await fixture.OwnerAsync();
        var name = Name("agent");
        await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers", new { name, transport = "http", url = Server.Endpoint, tools = new { add = new { requireApproval = true }, fail = new { enabled = false } } });
        var workspace = WorkspaceId.Parse(fixture.Team);
        var request = new AgentToolRequest(workspace, RunId.New(), "agent", [JsonSerializer.SerializeToElement(new { server = name, tools = new[] { "echo", "add", "fail" } })]);

        var tools = await InScopeAsync(services => Activator(services).CreateAsync(request, Cancellation).AsTask());
        var echoed = await ((AIFunction)tools.Single(tool => tool.Name == "echo")).InvokeAsync(new AIFunctionArguments { ["text"] = "through the server" }, Cancellation);
        var unknown = new AgentToolRequest(workspace, RunId.New(), "agent", [JsonSerializer.SerializeToElement(new { server = "no-such-server" })]);

        tools.Select(tool => tool.Name).Should().BeEquivalentTo(["echo", "add"]);
        tools.Single(tool => tool.Name == "add").Should().BeOfType<ApprovalRequiredAIFunction>();
        echoed!.ToString().Should().StartWith("<tool-result name=\"echo\">").And.Contain("through the server");
        (await FluentActions.Awaiting(() => InScopeAsync(services => Activator(services).CreateAsync(unknown, Cancellation).AsTask())).Should().ThrowAsync<NodeFailedException>())
            .Which.Code.Should().Be(AgentsErrors.McpServerNotFound);
    }

    internal static string Name(string prefix) => $"{prefix}-{IdFactory.System.NewGuid():N}"[..(prefix.Length + 9)];

    private static string Fields(JsonElement problem) => string.Join(",", problem.GetProperty("errors").EnumerateObject().Select(field => field.Name));

    private static ToolActivator Activator(IServiceProvider services) =>
        new(new ToolCatalog([]), services.GetRequiredService<ToolCredentials>(), services.GetRequiredService<IGuardedHttpClientFactory>(), services);

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using (WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), fixture.OwnerUser, WorkspaceRole.Owner))
        {
            await using var scope = fixture.Host.App.Services.CreateAsyncScope();
            return await work(scope.ServiceProvider);
        }
    }
}

/// <summary>The common server-list document in and out of a workspace (WP-6.9): registering checks addresses without connecting.</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class McpImportExportTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    [Fact]
    public async Task A_server_list_document__is_imported_and_exported__without_the_header_values()
    {
        using var owner = await fixture.OwnerAsync();
        var (http, sse, local) = (McpServerTests.Name("imp-http"), McpServerTests.Name("imp-sse"), McpServerTests.Name("imp-stdio"));
        var (streamable, typed) = (McpServerTests.Name("imp-stream"), McpServerTests.Name("imp-typed"));
        var document = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["mcpServers"] = new Dictionary<string, object>
            {
                [http] = new { url = "https://1.1.1.1/mcp", headers = new { Authorization = "Bearer imported-secret" } },
                [sse] = new { type = "sse", url = "https://1.0.0.1/mcp" },
                [local] = new { command = "npx", args = new[] { "-y", "server" } },
                [streamable] = new { type = "streamable-http", url = "https://1.1.1.1/stream", args = "not a list", headers = "not an object" },
                [typed] = new { type = "stdio", command = "node" },
            },
        });

        var (imported, result, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers:import", new { document });
        var (again, againResult, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers:import", new { document });
        var (malformed, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, "api/v1/mcp-servers:import", new { document = new { servers = 1 } });
        var (exported, export, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/mcp-servers:export");

        imported.Should().Be(HttpStatusCode.OK);
        result.GetProperty("created").EnumerateArray().Select(name => name.GetString()).Should().BeEquivalentTo([http, sse, local, streamable]);
        result.GetProperty("skipped").GetProperty(typed).GetString().Should().Contain("command", "the operator allows npx only");
        againResult.GetProperty("skipped").EnumerateObject().Select(entry => entry.Name).Should().Contain([http, sse]);
        again.Should().Be(HttpStatusCode.OK);
        malformed.Should().Be(HttpStatusCode.BadRequest);
        exported.Should().Be(HttpStatusCode.OK);
        var servers = export.GetProperty("mcpServers");
        servers.GetProperty(http).GetProperty("type").GetString().Should().Be("http");
        servers.GetProperty(http).GetProperty("headers").GetProperty("Authorization").GetString().Should().BeEmpty();
        servers.GetProperty(sse).GetProperty("type").GetString().Should().Be("sse");
        servers.GetProperty(streamable).GetProperty("type").GetString().Should().Be("http");
        servers.GetProperty(local).GetProperty("command").GetString().Should().Be("npx");
        servers.GetProperty(local).GetProperty("args").EnumerateArray().Select(arg => arg.GetString()).Should().Equal("-y", "server");
        export.ToString().Should().NotContain("imported-secret");
    }
}
