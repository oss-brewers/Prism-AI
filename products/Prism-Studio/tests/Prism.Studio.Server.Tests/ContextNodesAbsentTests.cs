using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.6, STU-FLW-8 and STU-ORG-1: the context nodes of a flow require the capability <c>context</c>. Without a context layer the catalogue
/// lists none of them, a document that holds one is refused by <c>CNV-302</c>, and nothing of the context packages is loaded; with one, a flow's
/// retrieval node is compiled with its layer's datasets, which its apps' principal may then read.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextNodesAbsentTests(PostgreSqlFixture postgres)
{
    private static readonly string[] ContextTypes = ["retrieval", "answer", "memory-read", "memory-write"];

    private static JsonNode Flow(string type, object config) => new JsonObject
    {
        ["schemaVersion"] = "2.0",
        ["kind"] = "flow",
        ["variables"] = new JsonObject { ["conversation"] = new JsonArray(), ["environment"] = new JsonArray() },
        ["nodes"] = new JsonArray(
            new JsonObject { ["id"] = "begin", ["type"] = "begin", ["config"] = new JsonObject { ["mode"] = "conversational" } },
            new JsonObject { ["id"] = "ctx", ["type"] = type, ["config"] = JsonSerializer.SerializeToNode(config) },
            new JsonObject { ["id"] = "say", ["type"] = "message", ["config"] = new JsonObject { ["text"] = "done" } }),
        ["edges"] = new JsonArray(new JsonObject { ["from"] = "begin", ["to"] = "ctx" }, new JsonObject { ["from"] = "ctx", ["to"] = "say" }),
    };

    [Fact]
    public async Task Without_the_capability_the_catalogue_lists_none_a_document_holding_one_is_refused_and_nothing_is_loaded()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _, design) = await PublishRoutesTests.DesignAsync(rig, design: "desk", kind: "flow");

        var (_, flow) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=flow");
        var hash = await PublishRoutesTests.SaveAsync(builder, design, Flow("retrieval", new { layer = "kb" }));
        var (refused, problem) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });

        flow.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("typeId").GetString()).Should().NotContain(ContextTypes);
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        problem.GetProperty("errors").EnumerateArray().Select(f => f.GetProperty("code").GetString()).Should().Contain("CNV-302");
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name!).Should().NotContain("Prism.Studio.Nodes.Context");
    }

    [Fact]
    public async Task With_a_context_layer_a_flows_retrieval_is_compiled_with_its_layers_datasets_and_its_apps_may_read_them()
    {
        var (rig, _, builder, _, layer) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        await ContextLayers.PublishAsync(builder, layer, ContextLayers.Layer());
        (await builder.SendAsync(HttpMethod.Post, $"{layer}:activate", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs", new { slug = "desk", name = "Desk", kind = "flow" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        var desk = $"{ContextLayers.Acme}/solutions/support/designs/desk";
        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(ContextLayers.Ct);
            await using var insert = new NpgsqlCommand("""
                INSERT INTO prism_studio.apps (id, workspace_id, solution_id, design_id, slug, name, kind, owner_user_id, created_at, updated_at)
                SELECT gen_random_uuid(), 'acme', d.solution_id, d.id, 'desk-chat', 'Desk', 'chat', gen_random_uuid(), now(), now() FROM prism_studio.designs d WHERE d.slug = 'desk'
                """, connection);
            await insert.ExecuteNonQueryAsync(ContextLayers.Ct);
        }

        var (_, flow) = await rig.SendAsync(HttpMethod.Get, "catalog/nodes?kind=flow");
        await ContextLayers.PublishAsync(builder, desk, Flow("retrieval", new { layer = "kb", query = "{{sys.query}}" }));

        flow.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("typeId").GetString()).Should().Contain(ContextTypes);
        var plan = JsonElement.Parse((await ContextLayers.TextAsync(rig, "SELECT convert_from(content, 'UTF8') FROM prism_studio.published_artefacts WHERE name = 'support--desk'"))!);
        var node = plan.GetProperty("graph").GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == "ctx");
        (node.GetProperty("config").GetProperty("binding").GetString(), node.GetProperty("config").GetProperty("datasets")[0].GetString()).Should().Be(("main", "ds_handbook"));
        var scope = JsonElement.Parse((await ContextLayers.TextAsync(rig, "SELECT app_principal_scope FROM prism_studio.apps WHERE slug = 'desk-chat'"))!);
        scope.GetProperty("datasets").EnumerateArray().Select(d => d.GetString()).Should().Equal(["ds_handbook"], "a flow's retrieval node gives its layer's datasets to its apps' principal");
    }
}
