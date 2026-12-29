using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Planes;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.4: a context layer is made live in a second, deliberate step that says what it will re-ingest (L04, section 10). Re-ingesting every
/// document answers a preview of how many documents each dataset holds unless it is confirmed, and changes nothing; the pins are set in Prism-RAG
/// before <c>live_version</c> moves with its audit record, so that a repeat after a failure between the two completes.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ActivationTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Every_document_is_previewed_first_and_nothing_changes_without_confirm()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        plane.Documents["ds_handbook"] = 12;
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());

        var (previewed, preview) = await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1, reapply = "all-documents" });

        previewed.StatusCode.Should().Be(HttpStatusCode.OK, preview.ToString());
        preview.GetProperty("activated").GetBoolean().Should().BeFalse();
        preview.GetProperty("reapply").GetString().Should().Be("all-documents");
        var dataset = preview.GetProperty("datasets").EnumerateArray().Should().ContainSingle().Subject;
        dataset.GetProperty("dataset").GetString().Should().Be("ds_handbook");
        dataset.GetProperty("documents").GetInt64().Should().Be(12);
        plane.Activations.Should().BeEmpty("a preview changes nothing in Prism-RAG");
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().BeNull("nor in Studio");

        var (confirmed, done) = await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1, reapply = "all-documents", confirm = true });

        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, done.ToString());
        done.GetProperty("activated").GetBoolean().Should().BeTrue();
        done.TryGetProperty("previous", out var previous).Should().BeTrue();
        previous.ValueKind.Should().Be(JsonValueKind.Null);
        done.GetProperty("datasets")[0].GetProperty("reingesting").GetInt32().Should().Be(12, "re-ingestion is Prism-RAG's own operation, its runs followed through the forwarded routes");
        var (pins, reapply) = plane.Activations.Should().ContainSingle().Subject;
        reapply.Should().Be(ReapplyMode.AllDocuments);
        pins.Should().ContainSingle().Which.Templates.Should().HaveCount(2).And.OnlyContain(t => t.Contains("@sha256:", StringComparison.Ordinal));
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().Be("1");
        var entry = JsonElement.Parse((await ContextLayers.TextAsync(rig, $"SELECT entry FROM prism_studio.audit_outbox WHERE entry->>'action' = '{ContextActivation.ActivatedAction}'"))!);
        entry.GetProperty("details").GetProperty("number").GetString().Should().Be("1");
        entry.GetProperty("details").GetProperty("reapply").GetString().Should().Be("all-documents");

        var (design1, view) = await builder.SendAsync(HttpMethod.Get, design);
        design1.StatusCode.Should().Be(HttpStatusCode.OK);
        view.GetProperty("activeVersion").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task New_documents_only_is_activated_at_once_and_says_which_version_was_live()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer(chunker: "semantic"));

        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1 })).Body.GetProperty("activated").GetBoolean().Should().BeTrue();
        var (moved, view) = await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 2, reapply = "new-documents" });

        moved.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("previous").GetInt32().Should().Be(1);
        plane.Activations.Select(a => a.Reapply).Should().Equal(ReapplyMode.NewDocuments, ReapplyMode.NewDocuments);
        plane.Calls.Should().NotContain(c => c.Member == nameof(IContextPlane.PreviewActivationAsync));
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().Be("2");
    }

    [Fact]
    public async Task A_failure_between_prism_rag_and_studio_is_completed_by_a_repeat()
    {
        var (rig, plane, builder, id, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());

        var failing = async () => await ContextLayers.AsBuilderAsync<ContextActivation, Result<ActivationView>>(rig, id, activation =>
        {
            activation.Fault = () => throw new InvalidOperationException("Injected after Prism-RAG pinned the templates.");
            return activation.ActivateAsync("support", "kb", new ActivateBody { Version = 1 }, ContextLayers.Ct);
        });
        await failing.Should().ThrowAsync<InvalidOperationException>();
        plane.Activations.Should().ContainSingle("Prism-RAG pinned the templates");
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().BeNull();

        var (repeated, view) = await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1 });
        repeated.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        plane.Activations.Should().HaveCount(2, "the repeat pins again, which Prism-RAG finds done");
        plane.Activations.Last().Pins[0].Templates.Should().Equal(plane.Activations.First().Pins[0].Templates);
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().Be("1");
    }

    [Fact]
    public async Task Each_wrong_request_is_refused_and_prism_rags_failure_changes_nothing()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());

        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1, reapply = "some" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 9 })).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs/nobody:activate", new { version = 1 })).Response.StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        (await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        var (agent, refusal) = await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs/helper:activate", new { version = 1 });
        agent.StatusCode.Should().Be(HttpStatusCode.BadRequest, refusal.ToString());
        refusal.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("design");

        plane.Before = _ => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, "Prism-RAG did not answer."));
        var (down, problem) = await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1 });
        down.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, problem.ToString());
        problem.GetProperty("retryable").GetBoolean().Should().BeTrue();
        (await ContextLayers.TextAsync(rig, "SELECT live_version FROM prism_studio.designs WHERE slug = 'kb'")).Should().BeNull("if Prism-RAG fails, nothing changed");
    }
}

/// <summary>T10.4: an agent published against a context layer keeps the retrieval template identity it was published with after the layer's next
/// activation, until the agent is published again (L04, section 8: the row <c>catalogue:context</c>).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextPinTests(PostgreSqlFixture postgres)
{
    private static JsonNode Agent() => JsonNode.Parse("""
        {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{"instructions":"Answer from the handbook.","model":"default"}},
         {"id":"k","type":"knowledge","config":{"layer":"kb","mode":"provider"}}],"edges":[{"from":"k","to":"agent"}]}
        """)!;

    private static async Task<string?> RetrievalAsync(ServerRig rig, int number)
    {
        var content = await ContextLayers.TextAsync(rig, $"""
            SELECT convert_from(a.content, 'UTF8') FROM prism_studio.published_artefacts a
              JOIN prism_studio.design_versions v ON v.id = a.design_version_id JOIN prism_studio.designs d ON d.id = v.design_id
             WHERE d.slug = 'helper' AND v.number = {number}
            """);
        return JsonNode.Parse(content!)!["context"]![0]!["retrieval"]?.GetValue<string>();
    }

    [Fact]
    public async Task An_agent_keeps_the_retrieval_identity_it_was_published_with_until_it_is_published_again()
    {
        var (rig, _, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        var helper = $"{ContextLayers.Acme}/solutions/support/designs/helper";
        (await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);

        // A layer with no live version does not resolve for a publication.
        var first = await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());
        var unresolved = await ContextLayers.PublishAsync(builder, helper, Agent(), HttpStatusCode.UnprocessableEntity);
        unresolved.GetProperty("code").GetString().Should().BeOneOf("studio.publish.unresolved", "studio.design.invalid");

        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 1 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var agent = await ContextLayers.PublishAsync(builder, helper, Agent());
        agent.GetProperty("pins").GetProperty("contextLayers").GetProperty("kb").GetInt32().Should().Be(1);
        var pinned = await RetrievalAsync(rig, 1);
        pinned.Should().Be("kb-s@" + first.GetProperty("artefacts")[2].GetProperty("version").GetString());

        // The layer's next version, activated: the agent's version 1 still retrieves with the identity it was published with.
        var second = await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer(strategy: "graph"));
        (await builder.SendAsync(HttpMethod.Post, $"{design}:activate", new { version = 2 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await RetrievalAsync(rig, 1)).Should().Be(pinned);

        // Published again, unchanged as a draft: its pins differ, so it is a new version, with the layer's live identity.
        var again = await ContextLayers.PublishAsync(builder, helper, Agent());
        again.GetProperty("version").GetProperty("number").GetInt32().Should().Be(2);
        again.GetProperty("pins").GetProperty("contextLayers").GetProperty("kb").GetInt32().Should().Be(2);
        (await RetrievalAsync(rig, 2)).Should().Be("kb-s@" + second.GetProperty("artefacts")[2].GetProperty("version").GetString()).And.NotBe(pinned);
    }
}

/// <summary>T10.4, load (STU-PERF-3): the publication of a context layer takes at most 5 s of its own, the time Prism-RAG takes to store templates left
/// out (the context plane here answers at once).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Load")]
public sealed class ContextPublishLoadTests(PostgreSqlFixture postgres)
{
    // A layer of many datasets, each with a route of every stage, and a strategy per dataset.
    private static JsonNode Wide(int datasets, string chunker)
    {
        var nodes = new JsonArray();
        var edges = new JsonArray();
        for (var d = 0; d < datasets; d++)
        {
            var at = d.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
            nodes.Add(new JsonObject { ["id"] = $"ds{at}", ["type"] = "dataset", ["config"] = new JsonObject { ["dataset"] = $"set-{at}" } });
            nodes.Add(new JsonObject { ["id"] = $"p{at}", ["type"] = "parse", ["config"] = new JsonObject { ["parser"] = "layout" } });
            nodes.Add(new JsonObject { ["id"] = $"c{at}", ["type"] = "chunk", ["config"] = new JsonObject { ["chunker"] = chunker } });
            nodes.Add(new JsonObject { ["id"] = $"i{at}", ["type"] = "index" });
            nodes.Add(new JsonObject { ["id"] = $"s{at}", ["type"] = "strategy", ["config"] = new JsonObject { ["strategy"] = "hybrid", ["datasets"] = new JsonArray($"set-{at}") } });
            edges.Add(new JsonObject { ["from"] = $"ds{at}", ["to"] = $"p{at}" });
            edges.Add(new JsonObject { ["from"] = $"p{at}", ["to"] = $"c{at}" });
            edges.Add(new JsonObject { ["from"] = $"c{at}", ["to"] = $"i{at}" });
        }

        return new JsonObject { ["schemaVersion"] = "2.0", ["kind"] = "context", ["settings"] = new JsonObject { ["binding"] = "main" }, ["variables"] = new JsonObject(), ["nodes"] = nodes, ["edges"] = edges };
    }

    [Fact]
    public async Task A_context_layer_is_published_within_5_seconds_of_its_own_at_the_95th_percentile()
    {
        var (rig, plane, builder, _, design) = await ContextLayers.CreateAsync(postgres);
        await using var owned = rig;
        var times = new List<double>();
        for (var round = 0; round < 10; round++)
        {
            var hash = await PublishRoutesTests.SaveAsync(builder, design, Wide(20, $"token-{round}"));
            var clock = Stopwatch.StartNew();
            var (published, view) = await builder.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash });
            times.Add(clock.Elapsed.TotalMilliseconds);
            published.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        }

        plane.Published.Last().Templates.Should().HaveCount(40);
        times.Sort();
        var p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        TestContext.Current.TestOutputHelper?.WriteLine($"publication of a 100-node context layer: p50 {times[times.Count / 2]:F0} ms, p95 {p95:F0} ms");
        p95.Should().BeLessThan(5000);
    }
}
