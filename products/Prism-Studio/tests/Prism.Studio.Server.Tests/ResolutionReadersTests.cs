using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Kernel;
using Prism.Studio.Plans;
using Prism.Studio.Publishing.Resolution;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T6.4, component: the resolver over the real readers. A design resolves to its latest version with its entry's plan; a design the
/// builder may not read is not permitted; one without a version is unpublished; the catalogue's prompts, guardrail choices, sandbox profiles and
/// credentials resolve from their tables; the workspace's required guardrails come with them (L04, section 8).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ResolutionReadersTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static readonly AgentPlan Billing = new() { Name = "support--billing", Instructions = "Answer about invoices.", Model = new ModelPlan("default:chat") };

    [Fact]
    public async Task The_resolver_reads_designs_and_the_catalogue_as_the_builder_sees_them()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId) = await SignUpAsync(rig, "Ada");
        await MemberAsync(rig, adaId, "builder");
        var (_, cidId) = await SignUpAsync(rig, "Cid");
        await MemberAsync(rig, cidId, "builder");
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "support", name = "Support" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        foreach (var design in new[] { "billing", "drafty" })
        {
            (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = design, name = design, kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var bytes = AgentPlanWriter.Write(Billing);
        var version = AgentPlanVersion.Of(ServerRig.Acme, Billing);
        await ExecuteAsync(rig, """
            WITH d AS (SELECT id FROM prism_studio.designs WHERE slug = 'billing'),
                 v AS (INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
                       SELECT gen_random_uuid(), 'acme', d.id, 1, '{}'::jsonb, repeat('a', 64), '{}'::jsonb,
                              jsonb_build_array(jsonb_build_object('kind', 'agent', 'name', 'support--billing', 'version', @version::text)), 1, 'test', @by, now() FROM d
                       RETURNING id)
            INSERT INTO prism_studio.published_artefacts (workspace_id, kind, name, version, schema, content, content_hash, design_version_id, published_at)
            SELECT 'acme', 'agent', 'support--billing', @version, 'prism.studio/agent/1', @content, repeat('b', 64), v.id, now() FROM v;
            UPDATE prism_studio.designs SET latest_version = 1 WHERE slug = 'billing';
            INSERT INTO prism_studio.prompts (id, workspace_id, slug, name, latest_version, created_by, created_at, updated_at) VALUES (gen_random_uuid(), 'acme', 'greeting', 'Greeting', 2, 'test', now(), now());
            INSERT INTO prism_studio.prompt_versions (workspace_id, prompt_id, number, text, created_by, created_at)
            SELECT 'acme', id, n, 'Be kind, ' || n || '.', 'test', now() FROM prism_studio.prompts, generate_series(1, 2) n;
            INSERT INTO prism_studio.guardrail_choices (id, workspace_id, slug, guardrail, stage, required, registration_hash, created_by, created_at, updated_at)
            VALUES (gen_random_uuid(), 'acme', 'pii', 'pii.mask', 'output', false, 'g-hash', 'test', now(), now()),
                   (gen_random_uuid(), 'acme', 'shield', 'topic.allow', 'input', true, 'q-hash', 'test', now(), now());
            INSERT INTO prism_studio.sandbox_profiles (id, workspace_id, slug, isolation, limits, allowed_destinations, registration_hash, created_by, created_at, updated_at)
            VALUES (gen_random_uuid(), 'acme', 'small', 'SharedKernel', '{"wallClock":"00:00:30"}', '{b.example:443,a.example:443}', 'x-hash', 'test', now(), now());
            INSERT INTO prism_studio.secrets (workspace_id, name, created_by, created_at) VALUES ('acme', 'orders-key', 'test', now());
            """, ("version", version), ("by", adaId), ("content", bytes));

        var document = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"agent","nodes":[
              {"id":"agent","type":"agent","config":{"instructions":"Help.","model":"default","prompt":"greeting"}},
              {"id":"d","type":"delegate","config":{"design":"billing"}},
              {"id":"g","type":"guardrail","config":{"guardrail":"pii"}},
              {"id":"x","type":"sandbox","config":{"profile":"small"}},
              {"id":"t","type":"tool","config":{"tool":"orders","credential":"orders-key"}}],"edges":[]}
            """).Document!;

        var asAda = await ResolveAsync(rig, adaId, document);
        asAda.IsSuccess.Should().BeFalse("no tool is in the catalogue until T8.2");
        asAda.Error!.Fields.Select(f => (f.Field, f.Code)).Should().Equal(("/nodes/4/config/tool", "missing"));

        var withoutTool = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"agent","nodes":[
              {"id":"agent","type":"agent","config":{"instructions":"Help.","model":"default","prompt":"greeting"}},
              {"id":"d","type":"delegate","config":{"design":"billing"}},
              {"id":"g","type":"guardrail","config":{"guardrail":"pii"}},
              {"id":"x","type":"sandbox","config":{"profile":"small"}}],"edges":[]}
            """).Document!;
        var resolved = await ResolveAsync(rig, adaId, withoutTool);
        resolved.IsSuccess.Should().BeTrue(resolved.IsSuccess ? "" : string.Join("; ", resolved.Error!.Fields.Select(f => f.Field + " " + f.Message)));
        var references = resolved.Value!.References;
        references.Designs["billing"].Version.Should().Be(1);
        references.Designs["billing"].Entry.Version.Should().Be(version);
        references.Designs["billing"].AgentPlan!.Instructions.Should().Be("Answer about invoices.");
        references.Prompts["greeting"].Should().Be(new Canvas.Compilation.ResolvedPrompt("greeting", 2, "Be kind, 2."));
        references.Guardrails["pii"].Should().BeEquivalentTo(new GuardrailPlan("pii.mask", "g-hash", "output"), o => o.Excluding(g => g.Settings));
        references.RequiredGuardrails.Select(g => g.Id).Should().Equal("topic.allow");
        references.Sandboxes["small"].AllowedDestinations.Should().Equal("a.example:443", "b.example:443");
        resolved.Value.Pins.Designs["billing"].Should().Be(1);

        // Another builder who may read the solution but not the design is refused it; a design without a version is unpublished.
        await ExecuteAsync(rig, "UPDATE prism_studio.solutions SET sharing_scope = 'workspace'");
        var asCid = await ResolveAsync(rig, cidId, withoutTool);
        asCid.Error!.Fields.Should().ContainSingle(f => f.Field == "/nodes/1/config/design").Which.Code.Should().Be("not_permitted");
        var unpublished = await ResolveAsync(rig, adaId, CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{"instructions":"Help.","model":"default"}},
              {"id":"d","type":"delegate","config":{"design":"drafty"}},{"id":"e","type":"delegate","config":{"design":"nobody"}},
              {"id":"t","type":"tool","config":{"tool":"orders","credential":"absent"}}],"edges":[]}
            """).Document!);
        unpublished.Error!.Fields.Select(f => (f.Field, f.Code)).Should().Equal(
            ("/nodes/1/config/design", "unpublished"), ("/nodes/2/config/design", "missing"), ("/nodes/3/config/tool", "missing"), ("/nodes/3/config/credential", "missing"));
    }

    private static async Task<Result<ResolutionResult>> ResolveAsync(ServerRig rig, Guid user, CanvasDocument document)
    {
        using var scope = rig.App.Services.CreateScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
        {
            return await scope.ServiceProvider.GetRequiredService<ReferenceResolver>()
                .ResolveAsync(document, NodeCatalogue.From([BuiltInNodes.Instance]), new ResolutionScope(ResolutionMode.Publish, "support"), TestContext.Current.CancellationToken);
        }
    }
}
