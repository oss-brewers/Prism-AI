using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.5: an app's principal carries <c>app_principal_scope</c>, the datasets of the context layers its design uses, written at publication
/// (L07, section 8), so that an embedded visitor or a key retrieves within them and no further.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AppScopeTests(PostgreSqlFixture postgres)
{
    private static JsonNode Agent(bool knowledge) => JsonNode.Parse(knowledge
        ? """
          {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{"instructions":"Answer from the handbook.","model":"default"}},
           {"id":"k","type":"knowledge","config":{"layer":"kb","mode":"provider","onFailure":"say"}}],"edges":[{"from":"k","to":"agent"}]}
          """
        : """
          {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{"instructions":"Answer from memory alone.","model":"default"}}],"edges":[]}
          """)!;

    [Fact]
    public async Task A_publication_writes_the_datasets_of_the_designs_layers_on_its_apps()
    {
        var (rig, _, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        var helper = $"{ContextLayers.Acme}/solutions/support/designs/helper";
        (await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());
        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var connection = new NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(ContextLayers.Ct);
            await using var insert = new NpgsqlCommand("""
                INSERT INTO prism_studio.apps (id, workspace_id, solution_id, design_id, slug, name, kind, owner_user_id, created_at, updated_at)
                SELECT gen_random_uuid(), 'acme', d.solution_id, d.id, 'helpdesk', 'Helpdesk', 'chat', gen_random_uuid(), now(), now() FROM prism_studio.designs d WHERE d.slug = 'helper'
                """, connection);
            await insert.ExecuteNonQueryAsync(ContextLayers.Ct);
        }

        await ContextLayers.PublishAsync(builder, helper, Agent(knowledge: true));
        var scope = JsonElement.Parse((await ContextLayers.TextAsync(rig, "SELECT app_principal_scope FROM prism_studio.apps WHERE slug = 'helpdesk'"))!);
        scope.GetProperty("datasets").EnumerateArray().Select(d => d.GetString()).Should().Equal("ds_handbook");

        // The design's next version uses no layer: its apps' principal reads nothing.
        await ContextLayers.PublishAsync(builder, helper, Agent(knowledge: false));
        (await ContextLayers.TextAsync(rig, "SELECT app_principal_scope FROM prism_studio.apps WHERE slug = 'helpdesk'")).Should().Be("{}");
    }
}
