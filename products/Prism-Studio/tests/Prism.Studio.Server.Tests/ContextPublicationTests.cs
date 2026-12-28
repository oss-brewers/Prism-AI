using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Server.Tests;

/// <summary>A context layer of solution support, <c>kb</c>, bound to <c>main</c>, on a server whose context plane is a fake that answers as Prism-RAG
/// would: what the tests of T10.4 share.</summary>
internal static class ContextLayers
{
    public const string Acme = "/api/v1/workspaces/acme";

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A dataset with two routes, PDF files and the rest, and a retrieval strategy with its answer settings.</summary>
    public static JsonNode Layer(string chunker = "token", string strategy = "hybrid") => JsonNode.Parse("""
        {"schemaVersion":"2.0","kind":"context","settings":{"binding":"main"},"variables":{},
         "nodes":[{"id":"ds","type":"dataset","config":{"dataset":"handbook"}},
                  {"id":"r1","type":"route","config":{"match":{"all":[{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}]}}},
                  {"id":"p","type":"parse","config":{"parser":"layout"}},{"id":"c","type":"chunk","config":{"chunker":"CHUNKER"}},{"id":"i","type":"index"},
                  {"id":"r2","type":"route"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk","config":{"chunker":"token"}},{"id":"i2","type":"index"},
                  {"id":"s","type":"strategy","config":{"strategy":"STRATEGY"}},{"id":"a","type":"answer-settings","config":{"citations":"inline"}}],
         "edges":[{"from":"ds","to":"r1"},{"from":"r1","to":"p"},{"from":"p","to":"c"},{"from":"c","to":"i"},
                  {"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"},{"from":"s","to":"a"}]}
        """.Replace("CHUNKER", chunker, StringComparison.Ordinal).Replace("STRATEGY", strategy, StringComparison.Ordinal))!;

    public static FakeContextPlane Plane() => new FakeContextPlane
    {
        Catalogue = new ContextCatalogue { Strategies = [new ContextComponent("hybrid", "Hybrid"), new ContextComponent("graph", "Graph")] },
    }.Bind(ServerRig.Acme, "main");

    public static async Task<(ServerRig Rig, FakeContextPlane Plane, Browser Builder, Guid Id, string Design)> CreateAsync(PostgreSqlFixture postgres, FakeContextPlane? plane = null)
    {
        plane ??= Plane();
        var rig = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<IContextPlane>(plane));
        var (builder, id, design) = await PublishRoutesTests.DesignAsync(rig, design: "kb", kind: "context");
        return (rig, plane, builder, id, design);
    }

    public static async Task<JsonElement> PublishAsync(Browser builder, string design, JsonNode document, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var hash = await PublishRoutesTests.SaveAsync(builder, design, document);
        var (response, view) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        response.StatusCode.Should().Be(expected, view.ToString());
        return view;
    }

    public static async Task<string?> TextAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync(Ct)) switch { null or DBNull => null, var value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) };
    }

    public static async Task<long> CountAsync(ServerRig rig, string sql) => long.Parse((await TextAsync(rig, sql))!, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Runs a service of the server's as a builder, with the hooks a test sets.</summary>
    public static async Task<T> AsBuilderAsync<TService, T>(ServerRig rig, Guid user, Func<TService, Task<T>> act)
        where TService : notnull
    {
        using var scope = rig.App.Services.CreateScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:" + user.ToString("D"), PrincipalKind.User), WorkspaceRole.Builder))
        {
            return await act(scope.ServiceProvider.GetRequiredService<TService>());
        }
    }
}

/// <summary>T10.4: a context layer is published all or nothing (L04, sections 7 and 11). Step 7 stores the layer's templates in Prism-RAG and the
/// version records their identities and the pins, with nothing in <c>published_artefacts</c>; a repeat of an unchanged draft stores nothing again;
/// a failure after step 7 and before the commit leaves templates that the repeat adopts.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextPublicationTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_publication_records_the_templates_identities_and_pins_and_a_repeat_stores_nothing_again()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;

        var view = await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());

        view.GetProperty("version").GetProperty("number").GetInt32().Should().Be(1);
        view.GetProperty("entry").GetProperty("kind").GetString().Should().Be("context");
        view.GetProperty("entry").GetProperty("name").GetString().Should().Be("kb");
        view.GetProperty("artefacts").EnumerateArray().Select(a => (a.GetProperty("kind").GetString(), a.GetProperty("name").GetString()))
            .Should().Equal(("ingestion-template", "kb-r1"), ("ingestion-template", "kb-r2"), ("retrieval-template", "kb-s"));
        view.GetProperty("artefacts")[0].GetProperty("version").GetString().Should().StartWith("sha256:");

        var sent = plane.Published.Should().ContainSingle().Subject;
        sent.Binding.Should().Be("main");
        sent.Datasets.Should().ContainSingle().Which.Name.Should().Be("handbook");
        sent.Pins.Should().ContainSingle().Which.Templates.Should().Equal("kb-r1", "kb-r2");

        // The version holds what Prism-RAG gave: the templates' identities and the pins by dataset identifier and template reference.
        var artefacts = JsonElement.Parse((await ContextLayers.TextAsync(rig, "SELECT artefacts FROM prism_studio.design_versions"))!);
        artefacts.GetProperty("binding").GetString().Should().Be("main");
        artefacts.GetProperty("datasets").GetProperty("handbook").GetString().Should().Be("ds_handbook");
        var pin = artefacts.GetProperty("pins")[0];
        pin.GetProperty("dataset").GetString().Should().Be("ds_handbook");
        pin.GetProperty("templates").EnumerateArray().Select(t => t.GetString()).Should().OnlyContain(t => t!.Contains("@sha256:", StringComparison.Ordinal))
            .And.HaveCount(2);
        pin.GetProperty("templates")[0].GetString().Should().StartWith("kb-r1@sha256:");
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.published_artefacts")).Should().Be(0, "a context layer has nothing for the runtime pack to build");
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'studio.design.published'")).Should().Be(1);
        (await ContextLayers.TextAsync(rig, "SELECT latest_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().Be("1");
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().BeNull("a layer is made live in a second step");

        // The same draft again: the latest version, and nothing sent to Prism-RAG.
        var hash = view.GetProperty("version").GetProperty("documentHash").GetString();
        var (again, same) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        again.StatusCode.Should().Be(HttpStatusCode.OK, same.ToString());
        same.GetProperty("unchanged").GetBoolean().Should().BeTrue();
        same.GetProperty("entry").GetProperty("kind").GetString().Should().Be("context");
        same.GetProperty("artefacts").GetArrayLength().Should().Be(3);
        plane.Published.Should().HaveCount(1, "an unchanged draft is answered before step 7");

        // A changed draft is the next version, with its own identities.
        var next = await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer(chunker: "semantic"));
        next.GetProperty("version").GetProperty("number").GetInt32().Should().Be(2);
        next.GetProperty("artefacts")[0].GetProperty("version").GetString().Should().NotBe(view.GetProperty("artefacts")[0].GetProperty("version").GetString());
        next.GetProperty("artefacts")[1].GetProperty("version").GetString().Should().Be(view.GetProperty("artefacts")[1].GetProperty("version").GetString(), "an unchanged template keeps its identity");
    }

    [Fact]
    public async Task A_skill_the_layer_names_is_sent_with_its_files_from_studios_store_at_its_pinned_version()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        const string Skill = "---\nname: contracts\ndescription: Reads the parties and dates of a contract.\n---\n# Contracts\nRead the parties.\n";
        using (var import = rig.Request(HttpMethod.Post, "skills:import", ServerRig.Admin))
        {
            import.Content = new MultipartFormDataContent { { new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(Skill)), "file", "SKILL.md" } };
            var imported = await rig.Client.SendAsync(import, ContextLayers.Ct);
            imported.StatusCode.Should().Be(HttpStatusCode.Created, await imported.Content.ReadAsStringAsync(ContextLayers.Ct));
        }

        var layer = ContextLayers.Layer();
        layer["nodes"]!.AsArray().Add(new JsonObject { ["id"] = "x", ["type"] = "extract", ["config"] = new JsonObject { ["skill"] = "contracts", ["scope"] = "document", ["target"] = "metadata" } });
        var edges = layer["edges"]!.AsArray();
        edges.Remove(edges.Single(e => (string?)e!["from"] == "c" && (string?)e!["to"] == "i"));
        edges.Add(new JsonObject { ["from"] = "c", ["to"] = "x" });
        edges.Add(new JsonObject { ["from"] = "x", ["to"] = "i" });

        var view = await ContextLayers.PublishAsync(builder, design, layer);

        var sent = plane.Published.Should().ContainSingle().Subject;
        var skill = sent.Skills.Should().ContainSingle().Subject;
        skill.Name.Should().Be("contracts");
        var file = skill.Files.Should().ContainSingle().Subject;
        file.Path.Should().Be("SKILL.md");
        System.Text.Encoding.UTF8.GetString(file.Content!.Value.Span).Should().Be(Skill, "the publication reads the file's bytes from Studio's blobs");
        sent.Templates[0].Body.GetProperty("skill").GetString().Should().Be($"contracts@sha256:{skill.Version}");
        view.GetProperty("pins").GetProperty("skills").GetProperty("contracts").GetString().Should().Be(skill.Version);
        JsonElement.Parse((await ContextLayers.TextAsync(rig, "SELECT artefacts FROM prism_studio.design_versions"))!).GetProperty("skills").GetProperty("contracts").GetString()
            .Should().Be(skill.Version, "the fake stores a skill at the version it is sent at");
    }

    [Fact]
    public async Task A_failure_after_step_7_and_before_the_commit_leaves_templates_that_the_repeat_adopts()
    {
        var (rig, plane, builder, id, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        var hash = await PublishRoutesTests.SaveAsync(builder, design, ContextLayers.Layer());

        var failing = async () => await ContextLayers.AsBuilderAsync<Publisher, Result<PublicationView>>(rig, id, publisher =>
        {
            publisher.Fault = at => at == "inside" ? throw new InvalidOperationException("Injected inside the transaction.") : ValueTask.CompletedTask;
            return publisher.PublishAsync("support", "kb", new PublishBody { DraftHash = hash }, null, ContextLayers.Ct);
        });
        await failing.Should().ThrowAsync<InvalidOperationException>();
        plane.Published.Should().ContainSingle("step 7 ran before the transaction");
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0, "the transaction rolled back");

        var (repeated, view) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
        repeated.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        plane.Published.Should().HaveCount(2);
        var stored = plane.Published.Select(FakeContextPlane.Stored).ToList();
        stored[1].Templates.Should().Equal(stored[0].Templates, "Prism-RAG answers the templates the failed publication stored, by their content");
        view.GetProperty("artefacts").EnumerateArray().Select(a => a.GetProperty("version").GetString()).Should().Equal(stored[0].Templates.Select(t => t.Identity));
    }

    [Fact]
    public async Task A_context_layer_is_never_test_published_and_without_prism_rag_it_is_not_installed()
    {
        var (rig, _, builder, id, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        var hash = await PublishRoutesTests.SaveAsync(builder, design, ContextLayers.Layer());

        var test = await ContextLayers.AsBuilderAsync<Publisher, Result<TestPublication>>(rig, id, p => p.TestAsync("support", "kb", hash, ContextLayers.Ct));
        test.Error!.Code.Should().Be(StudioErrors.PlaneUnsupported);

        await using var bare = await ServerRig.CreateAsync(postgres);
        var (ada, _, layer) = await PublishRoutesTests.DesignAsync(bare, design: "kb", kind: "context");
        var draft = await PublishRoutesTests.SaveAsync(ada, layer, ContextLayers.Layer());
        var (refused, problem) = await ada.SendAsync(HttpMethod.Post, $"{layer}:publish", new { draftHash = draft });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.ContextNotInstalled);
    }

    [Fact]
    public async Task Prism_rag_unreachable_at_step_7_writes_nothing_and_is_retryable()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        plane.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"Prism-RAG did not answer {member}."));

        var hash = await PublishRoutesTests.SaveAsync(builder, design, ContextLayers.Layer());
        var (failed, problem) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });

        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.ContextUnavailable);
        problem.GetProperty("retryable").GetBoolean().Should().BeTrue();
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0);
    }
}

/// <summary>T10.4: a template Prism-RAG refuses leaves nothing published, with the finding on its node: at pass 7, before anything is stored, and at
/// step 7, when Prism-RAG's publication of a template refuses it.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextRejectionTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_template_prism_rag_refuses_at_pass_7_is_rejected_on_its_node_and_nothing_is_stored()
    {
        var plane = ContextLayers.Plane();
        plane.Findings = [new Canvas.Validation.Finding("TPL-210", Canvas.Validation.FindingSeverity.Error, null, "/templates/0/stages/chunk/chunker", "context.template.finding")
        {
            Arguments = new Dictionary<string, string> { ["template"] = "kb-r1", ["message"] = "No chunker 'semantic'." },
        }];
        var (rig, _, builder, _, design) = await ContextLayers.CreateAsync(postgres, plane);
        await using var owned = rig;

        var problem = await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer(chunker: "semantic"), HttpStatusCode.UnprocessableEntity);

        problem.GetProperty("code").GetString().Should().Be(StudioErrors.ContextRejected);
        var error = problem.GetProperty("errors").EnumerateArray().Should().ContainSingle().Subject;
        error.GetProperty("field").GetString().Should().Be("/nodes/3/config/chunker", "the finding lands on the chunk node of the route it came from");
        error.GetProperty("code").GetString().Should().Be("CNV-701");
        plane.Published.Should().BeEmpty();
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0);
    }

    [Fact]
    public async Task A_template_prism_rags_publication_refuses_is_rejected_on_its_node_and_no_version_is_written()
    {
        var plane = ContextLayers.Plane();
        plane.PublishResult = _ => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextRejected, "The template 'kb-r2' was refused by Prism-RAG: no chunker.") with
        {
            Fields = [new FieldError("/templates/1/stages/chunk/chunker", "TPL-210", "No chunker 'token' in this deployment.")],
            Details = new Dictionary<string, string> { ["component"] = "prism-rag", ["kind"] = "ingestion", ["name"] = "kb-r2" },
        });
        var (rig, _, builder, _, design) = await ContextLayers.CreateAsync(postgres, plane);
        await using var owned = rig;

        var problem = await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer(), HttpStatusCode.UnprocessableEntity);

        problem.GetProperty("code").GetString().Should().Be(StudioErrors.ContextRejected);
        problem.GetProperty("detail").GetString().Should().Contain("kb-r2");
        problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).Should().Equal("/nodes/7/config/chunker");
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.design_versions")).Should().Be(0);
        (await ContextLayers.TextAsync(rig, "SELECT latest_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().BeNull();
    }

    [Fact]
    public async Task A_finding_of_passes_1_to_6_is_the_designs_and_prism_rag_is_not_asked_to_store()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        var layer = ContextLayers.Layer();
        layer["edges"]!.AsArray().Add(new JsonObject { ["from"] = "s", ["to"] = "nowhere" });

        var problem = await ContextLayers.PublishAsync(builder, design, layer, HttpStatusCode.UnprocessableEntity);

        problem.GetProperty("code").GetString().Should().Be("studio.design.invalid");
        plane.Published.Should().BeEmpty();
    }
}
