using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T8.2: a tool edited after a publication does not change the published plan, and the canvas says the draft now uses a newer registration;
/// the catalogue's tools reach validation (CNV-503, CNV-602) and the resolver.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PinnedToolTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Tool(string url) => new
    {
        slug = "orders-cancel",
        name = "Cancel an order",
        description = "Cancels an order.",
        request = new { method = "POST", url },
        inputSchema = new { type = "object", properties = new { id = new { type = "string" } }, required = new[] { "id" } },
        risk = "Destructive",
    };

    private static object Agent() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[]
        {
            new { id = "agent", type = "agent", config = new { instructions = "Cancel the order the customer names.", model = "default" } },
            new { id = "cancel", type = "tool", config = new { tool = "orders-cancel" } },
        },
        edges = new object[] { new { from = "cancel", to = "agent", port = "tools" } },
    };

    private static async Task<string> PlanAsync(ServerRig rig, int version)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT a.content FROM prism_studio.published_artefacts a JOIN prism_studio.design_versions v ON v.id = a.design_version_id WHERE v.number = @n AND a.kind = 'agent'
            """, connection);
        command.Parameters.AddWithValue("n", version);
        return Encoding.UTF8.GetString((byte[])(await command.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task A_tool_edited_after_a_publication_leaves_the_published_plan_and_the_draft_is_told_of_the_newer_registration()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (created, tool) = await rig.SendAsync(HttpMethod.Post, "tools", ServerRig.Admin, Tool("https://orders.example/orders/{id}/cancel"));
        created.StatusCode.Should().Be(HttpStatusCode.Created, tool.ToString());
        var first = tool.GetProperty("registrationHash").GetString()!;
        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig);
        var hash = await PublishRoutesTests.SaveAsync(ada, design, Agent());

        var (published, version) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        published.StatusCode.Should().Be(HttpStatusCode.Created, version.ToString());
        var plan = JsonElement.Parse(await PlanAsync(rig, 1));
        var planned = plan.GetProperty("tools").EnumerateArray().Single();
        planned.GetProperty("hash").GetString().Should().Be(first);
        planned.GetProperty("source").GetProperty("settings").GetProperty("url").GetString().Should().Be("https://orders.example/orders/{id}/cancel");
        planned.GetProperty("descriptor").GetProperty("name").GetString().Should().Be("orders_cancel");

        var (edited, changed) = await rig.SendAsync(HttpMethod.Put, "tools/orders-cancel", ServerRig.Admin, Tool("https://orders.example/v2/orders/{id}/cancel"));
        edited.StatusCode.Should().Be(HttpStatusCode.OK, changed.ToString());
        var second = changed.GetProperty("registrationHash").GetString()!;
        second.Should().NotBe(first);

        (await PlanAsync(rig, 1)).Should().Be(plan.GetRawText(), "a published plan never changes");
        var (_, checklist) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });
        var newer = checklist.GetProperty("newer").EnumerateArray().Single();
        newer.GetProperty("kind").GetString().Should().Be("tool");
        newer.GetProperty("slug").GetString().Should().Be("orders-cancel");
        newer.GetProperty("pinned").GetString().Should().Be(first);
        newer.GetProperty("current").GetString().Should().Be(second);
        newer.GetProperty("version").GetInt32().Should().Be(1);

        var (again, next) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        again.StatusCode.Should().Be(HttpStatusCode.Created, next.ToString());
        next.GetProperty("version").GetProperty("number").GetInt32().Should().Be(2, "the same draft with a newer registration is a new version");
        JsonElement.Parse(await PlanAsync(rig, 2)).GetProperty("tools")[0].GetProperty("hash").GetString().Should().Be(second);
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash })).Body.GetProperty("newer").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Validation_and_publication_read_the_catalogue_a_tool_switched_off_or_above_the_policy_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        (await rig.SendAsync(HttpMethod.Post, "tools", ServerRig.Admin, Tool("https://orders.example/orders/{id}/cancel"))).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig);
        var hash = await PublishRoutesTests.SaveAsync(ada, design, Agent());

        (await rig.SendAsync(HttpMethod.Post, "tools/orders-cancel:disable", ServerRig.Admin)).Body.GetProperty("enabled").GetBoolean().Should().BeFalse();
        var (_, off) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });
        off.GetProperty("findings").EnumerateArray().Should().Contain(f => f.GetProperty("code").GetString() == "CNV-503");
        var (refused, problem) = await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());

        (await rig.SendAsync(HttpMethod.Post, "tools/orders-cancel:enable", ServerRig.Admin)).Body.GetProperty("enabled").GetBoolean().Should().BeTrue();
        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "StateChanging" } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, above) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });
        above.GetProperty("findings").EnumerateArray().Should().Contain(f => f.GetProperty("code").GetString() == "CNV-602");
        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "tools", ServerRig.Builder);
        var entry = listed.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("slug").GetString() == "orders-cancel");
        entry.GetProperty("allowed").GetBoolean().Should().BeFalse();

        (await rig.SendAsync(HttpMethod.Post, "tools", ServerRig.Builder, Tool("https://a.example/{id}"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Post, "tools/orders-cancel:test", ServerRig.Builder, new { arguments = new { id = "A-1" } })).Body.GetProperty("outcome").GetString().Should().Be("succeeded");
        (await rig.SendAsync(HttpMethod.Get, "tools", ServerRig.Key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
