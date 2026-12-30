using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Server.Tests;

/// <summary>A workspace's context bindings change and go (L09; design 12, section 6.12). An administrator renames one, or gives it another address of
/// the operator's list or another credential, checked as making one checks them; a new address or credential forgets what the last check found and
/// has the workspace's tenant made there. A binding is removed with its provisioning row, and not while a context layer's draft names it or a version
/// in use was published through it: <c>studio.catalogue.in_use</c>, naming the drafts, the versions and the apps.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextBindingChangeTests(PostgreSqlFixture postgres)
{
    private const string Rag = "https://rag.internal.example/";

    private const string Other = "https://rag-eu.internal.example/";

    private static readonly Dictionary<string, string?> Allowed = new()
    {
        ["Prism:Studio:Planes:Context:AllowedEndpoints:0"] = Rag,
        ["Prism:Studio:Planes:Context:AllowedEndpoints:1"] = Other,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ServerRig> RigAsync(PostgreSqlFixture postgres, FakeContextPlane plane, DeploymentPolicy? policy = null) =>
        ServerRig.CreateAsync(postgres, policy: policy, configure: s => s.AddSingleton<IContextPlane>(plane), settings: Allowed);

    [Fact]
    public async Task A_binding_is_renamed_and_given_another_address_or_credential_and_is_then_checked_anew()
    {
        var plane = new FakeContextPlane().Bind(ServerRig.Acme, "main");
        await using var rig = await RigAsync(postgres, plane);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin,
            new { id = "main", name = "Main knowledge", mode = "http", url = Rag + "rag", credentialSecret = "rag-key" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        plane.Health = new PlaneHealth(Reachable: true, Version: "1.0.0", Supported: true);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings/main:check", ServerRig.Admin)).Body.GetProperty("state").GetString().Should().Be("reachable");
        var wanted = await WantedAsync(rig, "main");

        // A new name alone: where it reaches is as it was, and so is what the last check found.
        var (renamed, view) = await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { name = "Handbooks" });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        (view.GetProperty("id").GetString(), view.GetProperty("name").GetString(), view.GetProperty("mode").GetString()).Should().Be(("main", "Handbooks", "http"));
        (view.GetProperty("url").GetString(), view.GetProperty("credentialSecret").GetString()).Should().Be((Rag + "rag", "rag-key"));
        (view.GetProperty("state").GetString(), view.GetProperty("version").GetString()).Should().Be(("reachable", "1.0.0"));
        (await WantedAsync(rig, "main")).Should().Be(wanted, "a name is nothing of the tenant in Prism-RAG");

        // Another address of the operator's list: the last check no longer holds, and the tenant is made there.
        var (moved, there) = await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { url = Other + "rag" });
        moved.StatusCode.Should().Be(HttpStatusCode.OK, there.ToString());
        (there.GetProperty("name").GetString(), there.GetProperty("url").GetString(), there.GetProperty("credentialSecret").GetString()).Should().Be(("Handbooks", Other + "rag", "rag-key"));
        there.GetProperty("state").GetString().Should().Be("unknown");
        there.TryGetProperty("version", out var version).Should().BeFalse(version.ToString());
        there.TryGetProperty("checkedAt", out var at).Should().BeFalse(at.ToString());
        (await WantedAsync(rig, "main")).Should().BeGreaterThan(wanted, "the saga makes the workspace's tenant at the new address");

        // Another credential, and none: an empty text takes it away.
        (await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { credentialSecret = "rag-key-2" })).Body.GetProperty("credentialSecret").GetString()
            .Should().Be("rag-key-2");
        var (_, bare) = await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { credentialSecret = "" });
        bare.TryGetProperty("credentialSecret", out var secret).Should().BeFalse(secret.ToString());
        bare.GetProperty("url").GetString().Should().Be(Other + "rag");
        var listed = (await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Viewer)).Body.GetProperty("items").EnumerateArray().Single();
        (listed.GetProperty("name").GetString(), listed.GetProperty("url").GetString()).Should().Be(("Handbooks", Other + "rag"));

        var records = (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 500 }, Ct))
            .Records.Select(r => r.Entry).Where(e => e.Action == "studio.catalogue.changed" && e.TargetKind == "context_binding" && e.TargetId == "main").ToList();
        records.Should().HaveCount(5, "the binding made, renamed, moved, and its credential changed twice");
        records.Count(e => e.Details!.GetValueOrDefault("renamed") == "true").Should().Be(1);
        records.Where(e => e.Details!.ContainsKey("renamed")).Count(e => e.Details!["before"] != e.Details!["after"]).Should().Be(3);
    }

    [Fact]
    public async Task A_change_is_checked_as_making_a_binding_is()
    {
        var policy = new DeploymentPolicy { Context = new ContextPolicy { AllowedBindings = ["main", "local"] } };
        await using var rig = await RigAsync(postgres, new FakeContextPlane(), policy);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "http", url = Rag })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "local", name = "Embedded", mode = "inprocess" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);

        foreach (var (binding, body, status, code, field) in new (string Binding, object Body, HttpStatusCode Status, string Code, string? Field)[]
        {
            ("main", new { }, HttpStatusCode.BadRequest, "studio.validation", "name"),
            ("main", new { name = "" }, HttpStatusCode.BadRequest, "studio.validation", "name"),
            ("main", new { name = new string('n', 101) }, HttpStatusCode.BadRequest, "studio.validation", "name"),
            ("main", new { url = "https://elsewhere.example/" }, HttpStatusCode.Forbidden, StudioErrors.AuthForbidden, "url"),
            ("main", new { url = "http://rag.internal.example/" }, HttpStatusCode.Forbidden, StudioErrors.AuthForbidden, "url"),
            ("main", new { url = "https://user:pw@rag.internal.example/" }, HttpStatusCode.BadRequest, "studio.validation", "url"),
            ("main", new { url = "rag.internal.example" }, HttpStatusCode.BadRequest, "studio.validation", "url"),
            ("main", new { credentialSecret = "Sk_Live/0123456789" }, HttpStatusCode.BadRequest, "studio.validation", "credentialSecret"),
            ("local", new { url = Rag }, HttpStatusCode.BadRequest, "studio.validation", "url"),
            ("local", new { credentialSecret = "rag-key" }, HttpStatusCode.BadRequest, "studio.validation", "credentialSecret"),
            ("nowhere", new { name = "Nowhere" }, HttpStatusCode.NotFound, StudioErrors.NotFound, null),
        })
        {
            var (refused, problem) = await rig.SendAsync(HttpMethod.Patch, $"context-bindings/{binding}", ServerRig.Admin, body);
            refused.StatusCode.Should().Be(status, $"{binding} {JsonSerializer.Serialize(body)}: {problem}");
            problem.GetProperty("code").GetString().Should().Be(code);
            if (field is not null)
            {
                problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be(field);
            }
        }

        (await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Builder, new { name = "Mine" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Delete, "context-bindings/main", ServerRig.Builder)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Delete, "context-bindings/nowhere", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var unchanged = (await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Viewer)).Body.GetProperty("items").EnumerateArray().Single(b => b.GetProperty("id").GetString() == "main");
        (unchanged.GetProperty("name").GetString(), unchanged.GetProperty("url").GetString()).Should().Be(("Main", Rag), "a refused change changes nothing");

        // An in-process binding is renamed; a policy that no longer allows a binding refuses a new address for it, and still lets it be renamed.
        (await rig.SendAsync(HttpMethod.Patch, "context-bindings/local", ServerRig.Admin, new { name = "In this host" })).Body.GetProperty("name").GetString().Should().Be("In this host");
        (await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { context = new { allowedBindings = new[] { "local" } } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { url = Other })).Body.GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueOutsidePolicy);
        (await rig.SendAsync(HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { name = "Old" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_binding_nothing_uses_is_removed_with_its_provisioning_row_and_one_in_use_is_refused_with_what_uses_it()
    {
        var (rig, _, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "inprocess" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "spare", name = "Spare", mode = "inprocess" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);

        // Nothing uses the spare one: it goes, with its provisioning row, and the other stays.
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.workspace_provisioning WHERE target = 'context:spare'")).Should().Be(1);
        var (removed, nothing) = await rig.SendAsync(HttpMethod.Delete, "context-bindings/spare", ServerRig.Admin);
        removed.StatusCode.Should().Be(HttpStatusCode.NoContent, nothing.ToString());
        (await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Viewer)).Body.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetString()).Should().Equal("main");
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.workspace_provisioning WHERE target = 'context:spare'")).Should().Be(0);
        (await rig.SendAsync(HttpMethod.Delete, "context-bindings/spare", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A context layer's draft names it.
        await PublishRoutesTests.SaveAsync(builder, design, ContextLayers.Layer());
        var drafted = await RefusedAsync(rig);
        drafted.GetProperty("detail").GetString().Should().Contain("support/kb");
        drafted.GetProperty("details").GetProperty("binding").GetString().Should().Be("main");
        drafted.GetProperty("details").GetProperty("drafts").GetString().Should().Be("support/kb");
        drafted.GetProperty("details").TryGetProperty("versions", out _).Should().BeFalse("nothing was published through it yet");

        // A version published through it and made live, while the draft names another binding.
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());
        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1 })).Body.GetProperty("activated").GetBoolean().Should().BeTrue();
        var elsewhere = ContextLayers.Layer();
        elsewhere["settings"]!["binding"] = "another";
        await PublishRoutesTests.SaveAsync(builder, design, elsewhere);
        var live = await RefusedAsync(rig);
        live.GetProperty("details").GetProperty("versions").GetString().Should().Be("support/kb@1");
        live.GetProperty("details").TryGetProperty("drafts", out _).Should().BeFalse("the draft names another binding now");
        live.GetProperty("details").TryGetProperty("apps", out _).Should().BeFalse();

        // An app that runs the version, the layer itself no longer live.
        await ContextLayers.TextAsync(rig, "UPDATE prism_studio.designs SET live_version = NULL WHERE slug = 'kb'");
        await ContextLayers.TextAsync(rig, """
            INSERT INTO prism_studio.apps (id, workspace_id, solution_id, design_id, slug, name, kind, live_version, owner_user_id, created_at, updated_at)
            SELECT gen_random_uuid(), 'acme', d.solution_id, d.id, 'find', 'Find', 'search', 1, d.owner_user_id, now(), now() FROM prism_studio.designs d WHERE d.slug = 'kb'
            """);
        var searched = await RefusedAsync(rig);
        searched.GetProperty("details").GetProperty("versions").GetString().Should().Be("support/kb@1");
        searched.GetProperty("details").GetProperty("apps").GetString().Should().Be("find");
        await ContextLayers.TextAsync(rig, "DELETE FROM prism_studio.apps WHERE slug = 'find'");

        // The live version of an agent of the solution pins the layer's version: its runs retrieve through the binding.
        await ContextLayers.TextAsync(rig, """
            WITH agent AS (
                INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, latest_version, live_version, owner_user_id, created_at, updated_at, updated_by)
                SELECT gen_random_uuid(), 'acme', d.solution_id, 'agent', 'desk', 'Desk', 1, 1, d.owner_user_id, now(), now(), d.owner_user_id FROM prism_studio.designs d WHERE d.slug = 'kb'
                RETURNING id, owner_user_id)
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
            SELECT gen_random_uuid(), 'acme', agent.id, 1, '{}', 'h1', '{"contextLayers":{"kb":1}}', '[]', 0, 'test', agent.owner_user_id, now() FROM agent
            """);
        var pinned = await RefusedAsync(rig);
        pinned.GetProperty("details").GetProperty("versions").GetString().Should().Be("support/kb@1");
        pinned.GetProperty("detail").GetString().Should().Contain("support/kb@1");

        // Nothing uses it any more: it goes, and the removal is recorded.
        await ContextLayers.TextAsync(rig, "UPDATE prism_studio.designs SET live_version = NULL WHERE slug = 'desk'");
        (await rig.SendAsync(HttpMethod.Delete, "context-bindings/main", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Viewer)).Body.GetProperty("items").GetArrayLength().Should().Be(0);
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.workspace_provisioning WHERE target LIKE 'context:%'")).Should().Be(0);
        var records = (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 500 }, Ct))
            .Records.Select(r => r.Entry).Where(e => e.Action == "studio.catalogue.changed" && e.TargetKind == "context_binding" && e.Details!.GetValueOrDefault("after") == "deleted").ToList();
        records.Select(e => e.TargetId).Should().BeEquivalentTo(["spare", "main"], "a refused removal records nothing");
    }

    // The refusal of the removal of main: 409 with the code tools and MCP servers answer, and what uses it.
    private static async Task<JsonElement> RefusedAsync(ServerRig rig)
    {
        var (refused, problem) = await rig.SendAsync(HttpMethod.Delete, "context-bindings/main", ServerRig.Admin);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueInUse);
        (await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Viewer)).Body.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetString())
            .Should().Contain("main", "a refused removal removes nothing");
        return problem;
    }

    private static async Task<long> WantedAsync(ServerRig rig, string binding) =>
        await ContextLayers.CountAsync(rig, $"SELECT wanted_version FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'context:{binding}'");
}
