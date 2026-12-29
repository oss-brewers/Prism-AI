using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.3: a context layer's draft tried before it is published (design 08, section 2.2). <c>…/draft:sample</c> runs a sample document through the
/// ingestion template of the route it takes and answers each stage in order, a failing stage with the stages before it; <c>…/draft:try-retrieval</c>
/// asks a question of one retrieval template, or two side by side; a draft's validation runs pass 7 through Prism-RAG, as warnings on the nodes.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class TemplateTestRouteTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static JsonNode Layer(string binding = "main") => JsonNode.Parse("""
        {"schemaVersion":"2.0","kind":"context","settings":{"binding":"BINDING"},"variables":{},
         "nodes":[{"id":"ds","type":"dataset","config":{"dataset":"handbook"}},
                  {"id":"r1","type":"route","config":{"match":{"all":[{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}]}}},
                  {"id":"p","type":"parse","config":{"parser":"layout"}},{"id":"c","type":"chunk","config":{"chunker":"token"}},{"id":"i","type":"index"},
                  {"id":"r2","type":"route"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk","config":{"chunker":"token"}},{"id":"i2","type":"index"},
                  {"id":"s","type":"strategy","config":{"strategy":"hybrid"}},{"id":"a","type":"answer-settings","config":{"citations":"inline"}},
                  {"id":"t","type":"strategy","config":{"strategy":"graph","datasets":["handbook"]}}],
         "edges":[{"from":"ds","to":"r1"},{"from":"r1","to":"p"},{"from":"p","to":"c"},{"from":"c","to":"i"},
                  {"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"},{"from":"s","to":"a"}]}
        """.Replace("BINDING", binding, StringComparison.Ordinal))!;

    private static FakeContextPlane Plane() => new FakeContextPlane
    {
        Catalogue = new ContextCatalogue { Strategies = [new ContextComponent("hybrid", "Hybrid"), new ContextComponent("graph", "Graph")] },
        TestResult = request => request.Template.Kind == "retrieval"
            ? new TemplateTestResult([
                new StageResult("retrieve", JsonElement.Parse("""{"chunks":[{"text":"Refunds take 14 days."}]}""")) { DurationMs = 9 },
                new StageResult("answer", JsonElement.Parse("""{"text":"Fourteen days."}"""))])
            : new TemplateTestResult([
                new StageResult("parse", JsonElement.Parse("""{"blocks":["Page 1",{"text":"Page 2"}]}""")) { Counters = new Dictionary<string, long> { ["blocks"] = 2 }, DurationMs = 4 },
                new StageResult("chunk", JsonElement.Parse("{}")) { Error = "The sample has no text.", Status = "failed" }]),
    }.Bind(ServerRig.Acme, "main");

    private async Task<(ServerRig Rig, FakeContextPlane Plane, Browser Builder, string Design)> LayerAsync(JsonNode? document = null)
    {
        var plane = Plane();
        var rig = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<IContextPlane>(plane));
        var (builder, _, design) = await PublishRoutesTests.DesignAsync(rig, design: "kb", kind: "context");
        await PublishRoutesTests.SaveAsync(builder, design, document ?? Layer());
        return (rig, plane, builder, design);
    }

    private static string? Field(JsonElement problem) => problem.GetProperty("errors")[0].GetProperty("field").GetString();

    private static MultipartFormDataContent Sample(string name, string text, string mediaType = "application/octet-stream", string? node = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(text));
        file.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(file, "file", name);
        if (node is not null)
        {
            form.Add(new StringContent(node), "node");
        }

        return form;
    }

    [Fact]
    public async Task A_samples_stages_are_answered_in_order_and_a_failing_stage_with_the_stages_before_it()
    {
        var (rig, plane, builder, design) = await LayerAsync();
        await using var owned = rig;

        var (response, body) = await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("Refund policy.pdf", "%PDF-1.7 refunds"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("document").GetString().Should().Be("Refund policy.pdf");
        body.GetProperty("template").GetString().Should().Be("kb-r1");
        body.GetProperty("route").GetString().Should().Be("r1");
        var stages = body.GetProperty("stages").EnumerateArray().ToList();
        stages.Select(s => (s.GetProperty("nodeId").GetString(), s.GetProperty("stage").GetString(), s.GetProperty("status").GetString())).Should().Equal(("p", "1", "succeeded"), ("c", "2", "failed"));
        stages[0].GetProperty("summary").GetString().Should().Be("2 blocks");
        stages[0].GetProperty("items").EnumerateArray().Select(i => i.GetString()).Should().Equal("Page 1", "Page 2");
        stages[0].GetProperty("durationMs").GetInt64().Should().Be(4);
        stages[1].GetProperty("error").GetString().Should().Be("The sample has no text.");
        stages[1].GetProperty("summary").GetString().Should().Be("The sample has no text.");

        plane.Tests.Should().ContainSingle();
        var sent = plane.Tests.Single();
        sent.Template.Name.Should().Be("kb-r1");
        sent.SampleName.Should().Be("Refund policy.pdf");
        sent.SampleMediaType.Should().Be("application/pdf", "a file sent without its type is known by its extension");
        Encoding.UTF8.GetString(sent.SampleContent!.Value.Span).Should().Be("%PDF-1.7 refunds");
        plane.Calls.Should().Contain(c => c.Member == nameof(IContextPlane.TestTemplateAsync) && c.Binding == "main" && c.By.Subject != null);
    }

    [Fact]
    public async Task A_sample_takes_the_route_its_media_type_or_the_named_node_chooses_and_a_bad_request_is_refused()
    {
        var (rig, plane, builder, design) = await LayerAsync();
        await using var owned = rig;

        (await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("notes.txt", "Refunds."))).Body.GetProperty("route").GetString().Should().Be("r2");
        (await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("scan.bin", "x", "application/pdf"))).Body.GetProperty("route").GetString().Should().Be("r1");
        (await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("a.pdf", "x", node: "c2"))).Body.GetProperty("template").GetString().Should().Be("kb-r2");
        plane.Tests.Select(t => t.SampleMediaType).Should().Equal("text/plain", "application/pdf", "application/pdf");

        var (unknown, problem) = await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("a.pdf", "x", node: "s"));
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Field(problem).Should().Be("node");

        var (json, _) = await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", new StringContent("{}", Encoding.UTF8, "application/json"));
        json.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType, "a sample is sent as a form");
        using var empty = new MultipartFormDataContent { { new StringContent("c2"), "node" } };
        var (noFile, why) = await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", empty);
        noFile.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Field(why).Should().Be("file");

        var (missing, _) = await builder.SendContentAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs/nothing/draft:sample", Sample("a.pdf", "x"));
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_drafts_own_extraction_is_tried_beside_its_route_and_its_stage_put_in_place_since_prism_rag_knows_only_published_ones()
    {
        var layer = JsonNode.Parse("""
            {"schemaVersion":"2.0","kind":"context","settings":{"binding":"main"},"variables":{},
             "nodes":[{"id":"ds","type":"dataset","config":{"dataset":"handbook"}},{"id":"r","type":"route"},{"id":"p","type":"parse"},
                      {"id":"c","type":"chunk","config":{"chunker":"token"}},
                      {"id":"f","type":"extract","config":{"scope":"document","target":"metadata","instructions":"Give the title.","fields":[{"name":"title","type":"string"}]}},
                      {"id":"i","type":"index"},{"id":"s","type":"strategy","config":{"strategy":"hybrid"}},{"id":"a","type":"answer-settings","config":{"citations":"inline"}}],
             "edges":[{"from":"ds","to":"r"},{"from":"r","to":"p"},{"from":"p","to":"c"},{"from":"c","to":"f"},{"from":"f","to":"i"},{"from":"s","to":"a"}]}
            """)!;
        var (rig, plane, builder, design) = await LayerAsync(layer);
        await using var owned = rig;
        plane.TestResult = request => request.Template.Kind == "extraction"
            ? new TemplateTestResult([
                new StageResult("chunk", JsonElement.Parse("{}")),
                new StageResult("extract", JsonElement.Parse("""{"items":[{"title":"Refunds"}]}""")) { DurationMs = 7 }])
            : new TemplateTestResult([
                new StageResult("parse", JsonElement.Parse("{}")),
                new StageResult("chunk", JsonElement.Parse("{}")),
                new StageResult("index", JsonElement.Parse("{}"))]);

        var (response, body) = await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("refunds.txt", "Refunds take 14 days.", "text/plain"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("stages").EnumerateArray().Select(s => (s.GetProperty("nodeId").GetString(), s.GetProperty("status").GetString()))
            .Should().Equal(("p", "succeeded"), ("c", "succeeded"), ("f", "succeeded"), ("i", "succeeded"));
        plane.Tests.Select(t => (t.Template.Kind, t.Template.Name)).Should().Equal(("ingestion", "kb-r"), ("extraction", "kb-f"));
        plane.Tests.First().Template.Body.GetProperty("stages").TryGetProperty("extract", out _).Should().BeFalse("Prism-RAG resolves an extract stage among published templates");

        // On a file that is not a text, Prism-RAG cannot try an extraction alone: the stage is skipped and says why.
        var (pdf, skipped) = await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("refunds.pdf", "%PDF-1.7", "application/pdf"));
        pdf.StatusCode.Should().Be(HttpStatusCode.OK, skipped.ToString());
        var stage = skipped.GetProperty("stages").EnumerateArray().Single(s => s.GetProperty("nodeId").GetString() == "f");
        stage.GetProperty("status").GetString().Should().Be("skipped");
        stage.GetProperty("warnings")[0].GetString().Should().Contain("once the layer is published");
    }

    [Fact]
    public async Task A_question_runs_through_one_retrieval_template_or_two_side_by_side_with_what_each_step_did()
    {
        var (rig, plane, builder, design) = await LayerAsync();
        await using var owned = rig;

        var (response, body) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:try-retrieval", new { question = "How long do refunds take?" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("question").GetString().Should().Be("How long do refunds take?");
        var trial = body.GetProperty("trials").EnumerateArray().Single();
        trial.GetProperty("nodeId").GetString().Should().Be("s");
        trial.GetProperty("template").GetString().Should().Be("kb-s");
        trial.GetProperty("steps").EnumerateArray().Select(s => (s.GetProperty("stage").GetString(), s.GetProperty("status").GetString())).Should().Equal(("retrieve", "succeeded"), ("answer", "succeeded"));
        trial.GetProperty("steps")[0].GetProperty("output").GetProperty("chunks")[0].GetProperty("text").GetString().Should().Be("Refunds take 14 days.");
        var asked = plane.Tests.Single();
        asked.SampleText.Should().Be("How long do refunds take?");
        asked.Datasets.Should().Equal(["handbook"], "a template that names no dataset is tried against the layer's");

        var (both, compared) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:try-retrieval", new { question = "Refunds?", node = "t", compare = "s" });
        both.StatusCode.Should().Be(HttpStatusCode.OK, compared.ToString());
        compared.GetProperty("trials").EnumerateArray().Select(t => t.GetProperty("template").GetString()).Should().Equal("kb-t", "kb-s");
        plane.Tests.Last().Datasets.Should().Equal(["handbook"]);
        plane.Tests.ElementAt(1).Datasets.Should().BeEmpty("a template that names its datasets is tried against them");

        (await builder.SendAsync(HttpMethod.Post, $"{design}/draft:try-retrieval", new { question = " " })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await builder.SendAsync(HttpMethod.Post, $"{design}/draft:try-retrieval", new { question = "Q", node = "p" })).Body.Should().Match<JsonElement>(b => Field(b) == "node");
        (await builder.SendAsync(HttpMethod.Post, $"{design}/draft:try-retrieval", new { question = "Q", compare = "nowhere" })).Body.Should().Match<JsonElement>(b => Field(b) == "compare");
    }

    [Fact]
    public async Task A_layer_without_a_binding_prism_rag_knows_or_a_design_of_another_kind_is_not_tried()
    {
        var (rig, _, builder, design) = await LayerAsync(Layer(binding: "elsewhere"));
        await using var owned = rig;

        var (unbound, problem) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:try-retrieval", new { question = "Q" });
        unbound.StatusCode.Should().Be(HttpStatusCode.NotFound, problem.ToString());
        (await builder.SendContentAsync(HttpMethod.Post, $"{design}/draft:sample", Sample("a.pdf", "x"))).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (agent, refusal) = await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs/helper/draft:try-retrieval", new { question = "Q" });
        agent.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Field(refusal).Should().Be("design");

        (await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = "empty", name = "Empty", kind = "context" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (unnamed, noBinding) = await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs/empty/draft:try-retrieval", new { question = "Q" });
        unnamed.StatusCode.Should().Be(HttpStatusCode.BadRequest, noBinding.ToString());
    }

    [Fact]
    public async Task A_drafts_validation_runs_pass_seven_and_lands_prism_rags_findings_on_the_nodes_as_warnings()
    {
        var (rig, plane, builder, design) = await LayerAsync();
        await using var owned = rig;
        plane.Findings = [new Finding("TPL-210", FindingSeverity.Error, null, "/templates/0/stages/chunk/chunker", "context.template.finding")
        {
            Arguments = new Dictionary<string, string> { ["template"] = "kb-r1", ["message"] = "No chunker 'token'." },
        }];

        var (response, body) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:validate");

        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("passesRun").EnumerateArray().Select(p => p.GetInt32()).Should().Equal(1, 2, 3, 4, 5, 6, 7);
        var finding = body.GetProperty("findings").EnumerateArray().Should().ContainSingle(f => f.GetProperty("code").GetString() == "CNV-701").Which;
        finding.GetProperty("severity").GetString().Should().Be("warning");
        finding.GetProperty("nodeId").GetString().Should().Be("c");
        finding.GetProperty("pointer").GetString().Should().Be("/nodes/3/config/chunker");
        plane.Calls.Should().Contain(c => c.Member == nameof(IContextPlane.ValidateTemplatesAsync));

        // A draft that fails the earlier passes is not sent to Prism-RAG.
        var broken = Layer();
        broken["edges"]!.AsArray().Clear();
        await PublishRoutesTests.SaveAsync(builder, design, broken);
        var calls = plane.Calls.Count(c => c.Member == nameof(IContextPlane.ValidateTemplatesAsync));
        var (_, again) = await builder.SendAsync(HttpMethod.Post, $"{design}/draft:validate");
        again.GetProperty("passesRun").EnumerateArray().Select(p => p.GetInt32()).Should().Equal(1, 2, 3, 4, 5, 6);
        plane.Calls.Count(c => c.Member == nameof(IContextPlane.ValidateTemplatesAsync)).Should().Be(calls);
    }
}
