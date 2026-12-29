using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>The importer (T10.3; L04, section 6): a canvas drawn from templates compiles back to the same templates, the same identity, over templates
/// generated within what the canvas expresses and over Prism-RAG's built-in templates (<c>tests/fixtures/context/builtin</c>).</summary>
public sealed class ImporterRoundTripTests
{
    private static readonly string Builtin = Validation.ValidatorParityTests.Source("tests", "fixtures", "context", "builtin");

    private static TemplateDocument Template(JsonNode body) =>
        new(body["kind"]!.GetValue<string>(), body["name"]!.GetValue<string>(), JsonElement.Parse(body.ToJsonString()));

    private static TemplateDocument Fixture(string file) => Template(JsonNode.Parse(File.ReadAllText(Path.Combine(Builtin, file + ".json")))!);

    public static TheoryData<string> Fixtures => [.. Directory.GetFiles(Builtin, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)];

    /// <summary>Imports templates, compiles the canvas, and answers each template given with the one compiled under its name.</summary>
    private static IEnumerable<(TemplateDocument Given, JsonObject Resolved, TemplateDocument Compiled)> RoundTrip(ContextImport import)
    {
        var canvas = ContextCanvasImporter.Import(import);
        var compiled = ContextCompiler.Draft(canvas, import.Design);
        foreach (var given in import.Templates)
        {
            var back = compiled.Plan.Templates.Where(t => t.Name == given.Name && t.Kind == given.Kind).ToList();
            back.Should().ContainSingle($"the canvas compiles '{given.Name}' back once: {string.Join(", ", compiled.Plan.Templates.Select(t => t.Name))}");
            yield return (given, ContextCanvasImporter.Resolve(given, import.Templates), back[0]);
        }
    }

    private static void SameIdentity(ContextImport import)
    {
        foreach (var (given, resolved, compiled) in RoundTrip(import))
        {
            compiled.Kind.Should().Be(given.Kind);
            TemplateForm.Identity(compiled.Body).Should().Be(TemplateForm.Identity(JsonElement.Parse(resolved.ToJsonString())),
                $"'{given.Name}' compiles back to itself: {resolved.ToJsonString()} became {compiled.Body.GetRawText()}");
        }
    }

    [Fact]
    public void There_are_prism_rags_28_built_in_templates() => Fixtures.Should().HaveCount(28);

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Each_built_in_template_imports_and_compiles_back_to_itself(string file)
    {
        // enriched extends general: it is drawn resolved, from the two.
        List<TemplateDocument> templates = file == "ingestion-enriched" ? [Fixture(file), Fixture("ingestion-general")] : [Fixture(file)];

        SameIdentity(new ContextImport { Design = "layer", Templates = templates });
    }

    [Fact]
    public void All_built_in_templates_with_datasets_pins_memories_and_sources_import_as_one_layer_and_compile_back()
    {
        var templates = Fixtures.Select(r => Fixture(r.Data)).ToList();
        var import = new ContextImport
        {
            Design = "library",
            Binding = "rag",
            Templates = templates,
            Datasets = [new DatasetRequest("docs") { EmbeddingModel = "route:embeddings" }, new DatasetRequest("mail")],
            Pins = [new DatasetPin("docs") { Templates = ["builtin/paper", "builtin/general", "shared/elsewhere@2"] }, new DatasetPin("mail") { Templates = ["builtin/email@1"] }],
            Memories = [new MemoryRequest("people") { Extraction = "builtin/memory-items", Settings = JsonElement.Parse("""{"retention":30}""") }],
            Sources =
            [
                new SourceRequest("docs", "s3") { Settings = JsonElement.Parse("""{"bucket":"b"}"""), Schedule = "@daily" },
                new SourceRequest("docs", "urls") { Settings = JsonElement.Parse("""{"urls":["https://example.com"]}""") },
                new SourceRequest("mail", "imap"),
            ],
        };

        SameIdentity(import);

        var canvas = ContextCanvasImporter.Import(import);
        var plan = ContextCompiler.Draft(canvas, "library").Plan;
        plan.Binding.Should().Be("rag");
        plan.Pins.Select(p => (p.Dataset, string.Join(",", p.Templates))).Should().Equal(("docs", "builtin/paper,builtin/general,shared/elsewhere@2"), ("mail", "builtin/email"));
        plan.Datasets.Select(d => (d.Name, d.EmbeddingModel)).Should().Equal(("docs", "route:embeddings"), ("mail", null));
        plan.Memories.Should().ContainSingle().Which.Should().Match<MemoryRequest>(m => m.Name == "people" && m.Extraction == "builtin/memory-items" && m.Settings.GetRawText() == """{"retention":30}""");
        plan.Sources.Select(s => (s.Dataset, s.Connector, s.Settings.GetRawText(), s.Schedule)).Should().BeEquivalentTo(new[]
        {
            ("docs", "s3", """{"bucket":"b"}""", (string?)"@daily"), ("docs", "urls", """{"urls":["https://example.com"]}""", null), ("mail", "imap", "{}", null),
        });

        var findings = new CanvasValidator().Validate(JsonNode.Parse(CanvasWriter.Text(canvas)), new ValidationContext
        {
            Nodes = Compiling.Nodes,
            Capabilities = new HashSet<string> { NodeCapabilities.Context },
        }, ValidationPasses.ClientSide).Findings;
        findings.Where(f => f.Severity == FindingSeverity.Error && f.Code is "CNV-101" or "CNV-102" or "CNV-103" or "CNV-201").Should().BeEmpty("the drawn canvas is a well-formed document");
    }

    [Fact]
    public void A_template_named_after_the_design_is_drawn_on_the_node_of_that_id_and_its_route_draws_its_extraction_and_compilation()
    {
        var ingestion = Template(JsonNode.Parse("""
            {"template":"prism.rag/1.0","kind":"ingestion","name":"kb-r1","match":{"mediaTypes":["application/pdf"],"path":"a/**","metadata":{"all":[{"key":"k","operator":"=","value":"v"}],"any":[{"key":"t","operator":"in","value":["x"]}]}},
             "stages":{"parse":{"parser":"layout","apply":["clean@1"]},"chunk":{"chunker":"token","chunkSize":256},"enrich":[{"enricher":"keywords","count":3},{"enricher":"summary"}],"extract":["kb-x","builtin/claims@1"],"compile":"kb-k","embed":{"fields":["text"],"apply":["tag@1"]},"index":{}}}
            """)!);
        var extraction = Template(JsonNode.Parse("""
            {"template":"prism.rag/1.0","kind":"extraction","name":"kb-x","scope":"chunk","skill":"builtin/claims","output":{"target":"artifact:timeline","schema":{"type":"object","properties":{"a":{"type":"string"}}}},
             "map":{"a":["one@1","two@1"],"b":"three@1"},"tools":["look@1"],"validate":["check@1"],"onInvalid":"drop","model":"route:fast"}
            """)!);
        var compilation = Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"compilation","name":"kb-k","compilers":[{"compiler":"graph","scope":"dataset","depth":2},{"compiler":"wiki"}],"model":"vendor/model","quietPeriodSeconds":60}""")!);
        var retrieval = Template(JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"retrieval","name":"kb-s","strategy":"graph","settings":{"topN":5,"w":1},"graph":{"depth":1},"answer":{"model":"route:chat","instructions":"Cite.","citations":{"inline":false,"markers":true}}}""")!);
        var import = new ContextImport { Design = "kb", Templates = [ingestion, extraction, compilation, retrieval], Pins = [new DatasetPin("docs") { Templates = ["kb-r1"] }] };

        SameIdentity(import);
        var canvas = ContextCanvasImporter.Import(import);
        var byId = canvas.Nodes.ToDictionary(n => n.Id, n => n.Config.ValueKind == JsonValueKind.Undefined ? "{}" : n.Config.GetRawText());

        canvas.Nodes.Select(n => n.Id).Should().Contain(["r1", "r1-parse", "r1-chunk", "r1-enrich", "r1-extract", "r1-compile", "r1-embed", "r1-index", "s", "s-answer", "ds-docs"]);
        byId["r1"].Should().Contain("{{item.path}}").And.Contain("\"ignoreCase\":true").And.NotContain("extra");
        byId["r1-extract"].Should().Contain("\"name\":\"kb-x\"").And.Contain("\"also\":[\"builtin/claims@1\"]").And.Contain("\"artifactKind\":\"timeline\"");
        byId["r1-compile"].Should().Contain("\"compiler\":\"graph\"").And.Contain("\"graph\":{\"depth\":2}");
        byId["s"].Should().Contain("\"topK\":5").And.Contain("\"settings\":{\"w\":1}").And.NotContain("\"name\"");
        byId["s-answer"].Should().Contain("\"citations\":\"footnotes\"");
        canvas.Nodes.Count(n => n.Type == "function").Should().Be(7);
        canvas.Edges.Should().Contain(new CanvasEdge("ds-docs", "r1"));
    }

    [Fact]
    public void Routes_whose_ids_would_not_sort_as_the_pins_order_them_are_numbered()
    {
        static TemplateDocument Route(string name, string? match = null) =>
            new("ingestion", name, JsonElement.Parse("{\"template\":\"prism.rag/1.0\",\"kind\":\"ingestion\",\"name\":\"" + name + "\"," + (match is null ? string.Empty : "\"match\":" + match + ",")
                + "\"stages\":{\"parse\":{},\"chunk\":{\"chunker\":\"token\"},\"index\":{}}}"));

        var import = new ContextImport
        {
            Design = "kb",
            Templates = [Route("kb-zeta", """{"mediaTypes":["application/pdf"]}"""), Route("kb-alpha")],
            Pins = [new DatasetPin("docs") { Templates = ["kb-zeta", "elsewhere/one@1", "kb-alpha"] }],
        };

        var canvas = ContextCanvasImporter.Import(import);
        canvas.Nodes.Where(n => n.Type == "route").Select(n => n.Id).Order(StringComparer.Ordinal).Should().Equal("r001-zeta", "r002-use-elsewhere-one-1", "r003-alpha");
        ContextCompiler.Draft(canvas, "kb").Plan.Pins.Single().Templates.Should().Equal("kb-zeta", "elsewhere/one@1", "kb-alpha");
        SameIdentity(import);
    }

    [Fact]
    public void What_the_canvas_has_no_field_for_is_kept_under_extra_and_compiles_back()
    {
        var odd = Template(JsonNode.Parse("""
            {"template":"prism.rag/1.0","kind":"ingestion","name":"lib/odd","description":"Odd.","labels":{"a":"b"},"budgets":{"pages":10},
             "match":{"mediaTypes":["text/plain",5],"path":"[ab]/{x,y}","metadata":{"all":[{"key":"k","operator":"~","value":1},{"key":"","operator":"=","value":1}]}},
             "stages":{"parse":{"parser":"auto","apply":[1]},"chunk":{"chunker":"chunker","x":1},"enrich":[{"enricher":"keywords","apply":["a@1"]}],"extract":[],"compile":7,"embed":"text","transcribe":{}}}
            """)!);

        SameIdentity(new ContextImport { Design = "kb", Templates = [odd] });
        var route = ContextCanvasImporter.Import(new ContextImport { Design = "kb", Templates = [odd] }).Nodes.Single(n => n.Type == "route");
        route.Config.GetProperty("extra").TryGetProperty("budgets", out _).Should().BeTrue();
        route.Config.GetProperty("name").GetString().Should().Be("lib/odd");
    }

    [Fact]
    public void A_template_the_importer_cannot_draw_is_refused()
    {
        var unknown = new TemplateDocument("pipeline", "p", JsonElement.Parse("""{"kind":"pipeline"}"""));
        var orphan = new TemplateDocument("ingestion", "child", JsonElement.Parse("""{"kind":"ingestion","name":"child","extends":"parent@1"}"""));
        var loopA = new TemplateDocument("ingestion", "a", JsonElement.Parse("""{"kind":"ingestion","name":"a","extends":"b"}"""));
        var loopB = new TemplateDocument("ingestion", "b", JsonElement.Parse("""{"kind":"ingestion","name":"b","extends":"a"}"""));
        var array = new TemplateDocument("ingestion", "arr", JsonElement.Parse("[]"));

        ((Action)(() => ContextCanvasImporter.Import(new ContextImport { Design = "kb", Templates = [unknown] }))).Should().Throw<ArgumentException>().WithMessage("*pipeline*");
        ((Action)(() => ContextCanvasImporter.Import(new ContextImport { Design = "kb", Templates = [orphan] }))).Should().Throw<ArgumentException>().WithMessage("*parent@1*");
        ((Action)(() => ContextCanvasImporter.Resolve(loopA, [loopA, loopB]))).Should().Throw<ArgumentException>();
        ((Action)(() => ContextCanvasImporter.Resolve(array, []))).Should().Throw<ArgumentException>();
        ContextCanvasImporter.BaseName("name@sha256:abc").Should().Be("name");
        ContextCanvasImporter.BaseName("name").Should().Be("name");
    }

    [Fact]
    public void Any_template_within_what_the_canvas_expresses_imports_and_compiles_back_to_the_same_identity() =>
        Gen.Int.Sample(seed =>
        {
            var random = new Random(seed);
            var templates = Generated.Layer(random);
            SameIdentity(new ContextImport { Design = "kb", Templates = templates });
        }, iter: 300);

    /// <summary>Templates made from the parts a canvas has fields for, by a seeded generator.</summary>
    private static class Generated
    {
        private static T One<T>(Random random, params T[] items) => items[random.Next(items.Length)];

        private static bool Maybe(Random random) => random.Next(2) == 0;

        private static string Name(Random random, string prefix) => One(random, $"kb-{prefix}{random.Next(100)}", $"lib/{prefix}-{random.Next(100)}", $"{prefix}{random.Next(100)}");

        public static List<TemplateDocument> Layer(Random random)
        {
            var templates = new List<TemplateDocument>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            void Add(JsonObject body)
            {
                if (names.Add(body["kind"]!.GetValue<string>() + "/" + body["name"]!.GetValue<string>()))
                {
                    templates.Add(Template(body));
                }
            }

            var extractions = Enumerable.Range(0, random.Next(3)).Select(_ => Extraction(random)).ToList();
            extractions.ForEach(Add);
            var compilations = Enumerable.Range(0, random.Next(2)).Select(_ => Compilation(random)).ToList();
            compilations.ForEach(Add);
            for (var i = random.Next(1, 3); i > 0; i--)
            {
                Add(Ingestion(random, extractions, compilations));
            }

            for (var i = random.Next(2); i > 0; i--)
            {
                Add(Retrieval(random));
            }

            return templates;
        }

        private static JsonObject Head(Random random, string kind, string prefix)
        {
            var head = new JsonObject { ["template"] = TemplateForm.Format, ["kind"] = kind, ["name"] = Name(random, prefix) };
            if (Maybe(random))
            {
                head["description"] = "Generated.";
            }

            return head;
        }

        private static JsonObject Ingestion(Random random, List<JsonObject> extractions, List<JsonObject> compilations)
        {
            var body = Head(random, "ingestion", "route");
            if (Maybe(random))
            {
                var match = new JsonObject();
                if (Maybe(random))
                {
                    match["mediaTypes"] = new JsonArray([.. Enumerable.Range(0, random.Next(1, 3)).Select(_ => (JsonNode)One(random, "application/pdf", "text/*", "image/png"))]);
                }

                if (Maybe(random))
                {
                    match["path"] = One(random, "contracts/**", "**/*.pdf", "a?b/*.txt", "x (1).md");
                }

                if (Maybe(random))
                {
                    var metadata = new JsonObject();
                    foreach (var group in new[] { "all", "any" }.Where(_ => Maybe(random)))
                    {
                        metadata[group] = new JsonArray([.. Enumerable.Range(0, random.Next(1, 3)).Select(_ => (JsonNode)Condition(random))]);
                    }

                    match["metadata"] = metadata;
                }

                body["match"] = match;
            }

            var stages = new JsonObject { ["parse"] = Plugin(random, "parser", "auto", "layout"), ["chunk"] = Plugin(random, "chunker", "token", "one") };
            if (Maybe(random))
            {
                stages["enrich"] = new JsonArray([.. Enumerable.Range(0, random.Next(1, 3)).Select(_ => (JsonNode)Plugin(random, "enricher", "keywords", "summary"))]);
            }

            if (Maybe(random))
            {
                var listed = extractions.Select(e => e["name"]!.GetValue<string>()).Concat(["builtin/claims@1"]).Where(_ => Maybe(random)).ToList();
                stages["extract"] = new JsonArray([.. listed.Select(n => (JsonNode)n)]);
            }

            if (compilations.Count > 0 && Maybe(random))
            {
                stages["compile"] = compilations[0]["name"]!.GetValue<string>();
            }

            if (Maybe(random))
            {
                stages["embed"] = new JsonObject { ["fields"] = new JsonArray("text"), ["filenameWeight"] = 0.1 };
            }

            stages["index"] = Maybe(random) ? new JsonObject() : new JsonObject { ["batchSize"] = random.Next(1, 64) };
            body["stages"] = stages;
            return body;
        }

        private static JsonObject Condition(Random random)
        {
            var op = One(random, ContextCompiler.Operators.Values.ToArray());
            var condition = new JsonObject { ["key"] = One(random, "region", "team", "year"), ["operator"] = op };
            if (op is not ("is empty" or "is not empty"))
            {
                condition["value"] = op is "in" or "not in" ? new JsonArray("a", "b") : One<JsonNode>(random, "uk", 2024);
            }

            return condition;
        }

        private static JsonObject Plugin(Random random, string chooser, params string[] ids)
        {
            var stage = new JsonObject { [chooser] = One(random, ids) };
            if (Maybe(random))
            {
                stage["size"] = random.Next(1, 1000);
            }

            if (chooser != "enricher" && Maybe(random))
            {
                stage["apply"] = new JsonArray([.. Enumerable.Range(0, random.Next(1, 3)).Select(i => (JsonNode)$"fn{i}@1")]);
            }

            return stage;
        }

        private static JsonObject Extraction(Random random)
        {
            var body = Head(random, "extraction", "x");
            body["scope"] = One(random, "chunk", "document", "dataset", "message");
            if (Maybe(random))
            {
                body["skill"] = One(random, "builtin/claims", "builtin/memory-items@2");
            }
            else
            {
                body["instructions"] = "Extract it.";
            }

            var output = new JsonObject { ["target"] = One(random, "metadata", "claims", "artifact:timeline", "graph") };
            output["schema"] = Maybe(random)
                ? JsonNode.Parse(FieldSchema.ToJsonSchema(JsonElement.Parse("""[{"name":"a","type":"text","required":true},{"name":"b","type":"list","items":{"type":"group","fields":[{"name":"c","type":"date"}]}}]""")).GetRawText())
                : JsonNode.Parse("""{"type":"object","properties":{"n":{"type":["string","integer"]}}}""");
            body["output"] = output;
            if (Maybe(random))
            {
                body["map"] = new JsonObject { ["a"] = Maybe(random) ? "fix@1" : new JsonArray("fix@1", "more@2") };
            }

            if (Maybe(random))
            {
                body["tools"] = new JsonArray("look@1");
            }

            if (Maybe(random))
            {
                body["validate"] = new JsonArray("check@1", "again@1");
            }

            body["onInvalid"] = One(random, "drop", "repair-once", "fail");
            if (Maybe(random))
            {
                body["model"] = One(random, "route:fast", "vendor/model", "default:chat");
            }

            if (Maybe(random))
            {
                body["input"] = new JsonObject { ["select"] = "all", ["maxTokens"] = 8000 };
            }

            return body;
        }

        private static JsonObject Compilation(Random random)
        {
            var body = Head(random, "compilation", "k");
            body["compilers"] = new JsonArray([.. Enumerable.Range(0, random.Next(1, 3)).Select(_ =>
            {
                var compiler = new JsonObject { ["compiler"] = One(random, "compilation.graph", "compilation.wiki") };
                if (Maybe(random))
                {
                    compiler["scope"] = One(random, "document", "dataset");
                }

                if (Maybe(random))
                {
                    compiler["depth"] = random.Next(1, 4);
                }

                return (JsonNode)compiler;
            })]);
            if (Maybe(random))
            {
                body["model"] = "route:fast";
            }

            if (Maybe(random))
            {
                body["quietPeriodSeconds"] = random.Next(0, 600);
            }

            return body;
        }

        private static JsonObject Retrieval(Random random)
        {
            var body = Head(random, "retrieval", "s");
            var strategy = One(random, "hybrid", "graph", "agentic", "sql");
            body["strategy"] = strategy;
            if (Maybe(random))
            {
                body["datasets"] = new JsonArray("docs");
            }

            var settings = new JsonObject();
            if (Maybe(random))
            {
                settings["topN"] = random.Next(1, 120);
            }

            if (Maybe(random))
            {
                settings["keywordWeight"] = 0.3;
            }

            if (settings.Count > 0)
            {
                body["settings"] = settings;
            }

            if (Maybe(random))
            {
                body[strategy] = new JsonObject { ["depth"] = random.Next(1, 3) };
            }

            if (Maybe(random))
            {
                var answer = new JsonObject();
                if (Maybe(random))
                {
                    answer["model"] = One(random, "route:chat", "default:chat");
                }

                if (Maybe(random))
                {
                    answer["instructions"] = "Cite.";
                }

                if (Maybe(random))
                {
                    answer["citations"] = JsonNode.Parse(One(random, """{"markers":true}""", """{"inline":false,"markers":true}""", """{"markers":false}""", """{"markers":true,"check":true}"""));
                }

                body["answer"] = answer;
            }

            return body;
        }
    }
}
