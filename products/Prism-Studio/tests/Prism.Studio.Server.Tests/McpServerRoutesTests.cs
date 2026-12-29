using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T8.3 through the routes: a design that names an MCP server does not publish until its list is accepted; once accepted, the plan pins
/// the accepted hash and the accepted tools; a list that changed refuses a new publication with <c>studio.mcp.tools_changed</c> until it is
/// accepted again, and leaves the published plan as it was; a server a live version pins is not deleted.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class McpServerRoutesTests(PostgreSqlFixture postgres)
{
    /// <summary>The address of the double's server: a public address, which the outbound guard lets through without resolving a name.</summary>
    public const string Url = "https://93.184.216.34/mcp";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static McpToolInfo Tool(string name, string description, string risk = "ReadOnly") =>
        new(name, risk) { Description = description, InputSchema = JsonElement.Parse("""{"type":"object","properties":{"id":{"type":"string"}}}""") };

    private static object Agent() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[]
        {
            new { id = "agent", type = "agent", config = new { instructions = "Help the customer.", model = "default" } },
            new { id = "crm", type = "mcp-server", config = new { server = "crm" } },
        },
        edges = new object[] { new { from = "crm", to = "agent", port = "tools" } },
    };

    private static async Task<JsonElement> PlanAsync(ServerRig rig, int version)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT a.content FROM prism_studio.published_artefacts a JOIN prism_studio.design_versions v ON v.id = a.design_version_id WHERE v.number = @n AND a.kind = 'agent'
            """, connection);
        command.Parameters.AddWithValue("n", version);
        return JsonElement.Parse(Encoding.UTF8.GetString((byte[])(await command.ExecuteScalarAsync(Ct))!));
    }

    [Fact]
    public async Task A_published_agent_pins_the_accepted_list_and_a_changed_list_refuses_a_new_publication_until_it_is_accepted()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        rig.Agents.McpServers[Url] = [Tool("find_customer", "Finds a customer."), Tool("update_address", "Updates an address.", "StateChanging")];

        var (created, server) = await rig.SendAsync(HttpMethod.Post, "mcp-servers", ServerRig.Admin, new { name = "CRM", url = Url });
        created.StatusCode.Should().Be(HttpStatusCode.Created, server.ToString());
        server.GetProperty("slug").GetString().Should().Be("crm");
        (await rig.SendAsync(HttpMethod.Post, "mcp-servers", ServerRig.Builder, new { name = "Other", url = Url })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig);
        var hash = await PublishRoutesTests.SaveAsync(ada, design, Agent());
        var (_, unaccepted) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });
        unaccepted.GetProperty("findings").EnumerateArray().Should().Contain(f => f.GetProperty("code").GetString() == "CNV-503", "a server not accepted offers nothing");
        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash })).Response.StatusCode.Should().NotBe(HttpStatusCode.Created);

        var (refreshed, read) = await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:refresh", ServerRig.Admin);
        refreshed.StatusCode.Should().Be(HttpStatusCode.OK, read.ToString());
        read.GetProperty("pending").GetProperty("added").GetArrayLength().Should().Be(2);
        var first = read.GetProperty("toolsHash").GetString()!;
        var (accepted, view) = await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:accept-tools", ServerRig.Admin, new { tools = new[] { "find_customer", "update_address" } });
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("acceptedToolsHash").GetString().Should().Be(first);

        var (published, version) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        published.StatusCode.Should().Be(HttpStatusCode.Created, version.ToString());
        var mcp = (await PlanAsync(rig, 1)).GetProperty("mcp").EnumerateArray().Single();
        mcp.GetProperty("server").GetString().Should().Be("crm");
        mcp.GetProperty("pinnedToolsHash").GetString().Should().Be(first);
        mcp.GetProperty("tools").EnumerateArray().Select(t => t.GetString()).Should().Equal("find_customer", "update_address");

        rig.Agents.McpServers[Url] = [Tool("find_customer", "Finds a customer."), Tool("merge_customers", "Merges two customers.", "Destructive")];
        var (_, changed) = await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:refresh", ServerRig.Admin);
        changed.GetProperty("pending").GetProperty("removed").EnumerateArray().Select(t => t.GetString()).Should().Equal("update_address");
        var (refused, problem) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.McpToolsChanged);
        (await PlanAsync(rig, 1)).GetProperty("mcp")[0].GetProperty("pinnedToolsHash").GetString().Should().Be(first, "a published plan never changes");

        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(Ct);
            await using var live = new NpgsqlCommand("UPDATE prism_studio.designs SET live_version = 1 WHERE id IN (SELECT design_id FROM prism_studio.design_versions WHERE pins -> 'mcpServers' ? 'crm')", connection);
            await live.ExecuteNonQueryAsync(Ct);
        }

        var (inUse, used) = await rig.SendAsync(HttpMethod.Delete, "mcp-servers/crm", ServerRig.Admin);
        inUse.StatusCode.Should().Be(HttpStatusCode.Conflict, used.ToString());
        used.GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueInUse);

        var (stale, staleProblem) = await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:accept-tools", ServerRig.Admin, new { toolsHash = first });
        (stale.StatusCode, staleProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, StudioErrors.McpToolsChanged));
        (await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:accept-tools", ServerRig.Admin, new { toolsHash = changed.GetProperty("toolsHash").GetString() })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (again, next) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        again.StatusCode.Should().Be(HttpStatusCode.Created, next.ToString());
        (await PlanAsync(rig, 2)).GetProperty("mcp")[0].GetProperty("tools").EnumerateArray().Select(t => t.GetString()).Should().Equal("find_customer", "merge_customers");

        var (listed, list) = await rig.SendAsync(HttpMethod.Get, "mcp-servers", ServerRig.Builder);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        list.GetProperty("items").EnumerateArray().Single().GetProperty("tools").GetArrayLength().Should().Be(2);
        (await rig.SendAsync(HttpMethod.Get, "mcp-servers", ServerRig.Key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_server_on_a_host_the_policy_does_not_allow_is_reported_by_CNV_603()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        rig.Agents.McpServers[Url] = [Tool("find_customer", "Finds a customer.")];
        (await rig.SendAsync(HttpMethod.Post, "mcp-servers", ServerRig.Admin, new { slug = "crm", url = Url })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:refresh", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:accept-tools", ServerRig.Admin, new { })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig);
        var hash = await PublishRoutesTests.SaveAsync(ada, design, Agent());
        var (_, clean) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });
        clean.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("code").GetString()).Should().NotContain(["CNV-503", "CNV-603"]);

        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { mcpHosts = new[] { "*.example.com" } } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, outside) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });
        outside.GetProperty("findings").EnumerateArray().Should().Contain(f => f.GetProperty("code").GetString() == "CNV-603");
        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "mcp-servers", ServerRig.Builder);
        listed.GetProperty("items")[0].GetProperty("allowed").GetBoolean().Should().BeFalse();
    }
}
