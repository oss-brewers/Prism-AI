using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>What the context compiler's tests share: a context layer from its nodes and edges, compiled as a publication or as a draft.</summary>
internal static class Layers
{
    public const string Design = "kb";

    public static readonly string Version = new('a', 64);

    public static ResolvedReferences References { get; } = new()
    {
        Skills = new Dictionary<string, SkillPlan> { ["contracts"] = new("contracts", Version), ["notes"] = new("notes", "7") }.ToFrozenDictionary(),
        SkillFiles = new Dictionary<string, IReadOnlyList<SkillFile>>
        {
            ["contracts"] = [new SkillFile("SKILL.md", new string('b', 64), "skill"), new SkillFile("refs/terms.md", new string('c', 64), "resource")],
        }.ToFrozenDictionary(),
    };

    public static string Doc(string nodes, string edges = "[]", string settings = """{"binding":"main"}""") =>
        $$$"""{"schemaVersion":"2.0","kind":"context","settings":{{{settings}}},"variables":{},"nodes":{{{nodes}}},"edges":{{{edges}}}}""";

    public static string Chain(params string[] ids) => string.Join(",", ids.Zip(ids.Skip(1)).Select(p => $$$"""{"from":"{{{p.First}}}","to":"{{{p.Second}}}"}"""));

    public static CanvasDocument Read(string json) => CanvasReader.Read(json).Document ?? throw new InvalidOperationException(CanvasReader.Read(json).Problem?.Message);

    public static ContextCompilation Compile(string json, ResolvedReferences? references = null, string design = Design)
    {
        var document = Read(json);
        return ContextCompiler.Plan(new CompilationInput
        {
            Workspace = Compiling.Workspace,
            SolutionSlug = "support",
            DesignSlug = design,
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = references ?? References,
            Nodes = Compiling.Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 1,
        });
    }

    public static JsonObject Body(ContextCompilation compiled, string name) => JsonNode.Parse(compiled.Plan.Templates.Single(t => t.Name == name).Body.GetRawText())!.AsObject();

    public static string Text(JsonNode? node) => node!.ToJsonString();

    /// <summary>A plan as text: its templates' bodies, requests and pins, for comparing two compilations.</summary>
    public static string Of(ContextPlan plan) => JsonSerializer.Serialize(plan, Options);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>The context compiler (T10.3; L04, section 6): for each row of the table, what it produces.</summary>
public sealed class ContextCompilerTests
{
    private const string Dataset = """{"id":"ds","type":"dataset","config":{"dataset":"handbook","embedding":"default"}}""";

    [Fact]
    public void A_dataset_node_is_a_dataset_request_by_its_name_with_its_embedding_model()
    {
        var plan = Layers.Compile(Layers.Doc($$$"""[{{{Dataset}}},{"id":"other","type":"dataset"},{"id":"same","type":"dataset","config":{"dataset":"handbook"}}]""")).Plan;

        plan.Binding.Should().Be("main");
        plan.Datasets.Select(d => (d.Name, d.EmbeddingModel)).Should().Equal(("handbook", "default:embedding"), ("other", null));
        plan.Templates.Should().BeEmpty("a dataset without stages ingests nothing of its own");
        plan.Pins.Should().BeEmpty();
    }

    [Fact]
    public void A_source_node_is_a_source_request_for_each_dataset_it_feeds_and_an_upload_is_none()
    {
        var plan = Layers.Compile(Layers.Doc($$$"""
            [{{{Dataset}}},{"id":"b","type":"dataset","config":{"dataset":"archive"}},
             {"id":"s3","type":"source","config":{"type":"connector","connector":"s3","s3":{"bucket":"docs"},"schedule":"0 * * * *"}},
             {"id":"web","type":"source","config":{"type":"urls","urls":["https://example.com/a"]}},
             {"id":"up","type":"source","config":{"type":"upload"}},{"id":"none","type":"source"}]
            """, $"[{Layers.Chain("s3", "ds")},{Layers.Chain("s3", "b")},{Layers.Chain("web", "ds")},{Layers.Chain("up", "ds")},{Layers.Chain("none", "ds")}]")).Plan;

        plan.Sources.Select(s => (s.Dataset, s.Connector, s.Settings.GetRawText(), s.Schedule)).Should().Equal(
            ("archive", "s3", """{"bucket":"docs"}""", "0 * * * *"),
            ("handbook", "s3", """{"bucket":"docs"}""", "0 * * * *"),
            ("handbook", "urls", """{"urls":["https://example.com/a"]}""", null));
    }

    private const string Ingestion = """
        [{"id":"ds","type":"dataset","config":{"dataset":"handbook"}},
         {"id":"r","type":"route","config":{"match":{"all":[{"left":"{{item.mediaType}}","operator":"in","right":["application/pdf","text/*"]},
           {"left":"{{item.path}}","operator":"matches","right":"^policies/(?:.*/)?[^/]*\\.pdf$"},
           {"left":"{{item.metadata.region}}","operator":"equals","right":"uk"},
           {"any":[{"left":"{{item.metadata.team}}","operator":"in","right":["hr","legal"]},{"left":"{{item.metadata.owner}}","operator":"is_not_empty"}]}]}}},
         {"id":"p","type":"parse","config":{"parser":"layout","layout":{"ocr":true}}},
         {"id":"c","type":"chunk","config":{"chunker":"token","token":{"chunkSize":512}}},
         {"id":"f1","type":"function","config":{"function":"clean@1"}},
         {"id":"f2","type":"function","config":{"function":"redact@2","use":"apply"}},
         {"id":"e","type":"enrich","config":{"enricher":"keywords","keywords":{"count":5},"enrichers":[{"enricher":"summary"}]}},
         {"id":"x","type":"extract","config":{"template":"builtin/claims@1","also":["builtin/timeline-events@1"]}},
         {"id":"k","type":"compile","config":{"template":"builtin/standard@1"}},
         {"id":"m","type":"embed","config":{"fields":["text"],"filenameWeight":0.1}},
         {"id":"f3","type":"function","config":{"function":"tag@1"}},
         {"id":"i","type":"index"}]
        """;

    private static readonly string IngestionEdges = $"[{Layers.Chain("ds", "r", "p", "c", "e", "x", "k", "m", "i")},{Layers.Chain("f2", "c")},{Layers.Chain("f1", "c")},{Layers.Chain("f3", "m")}]";

    [Fact]
    public void A_route_and_its_stages_are_one_ingestion_template_with_its_match_plugins_and_functions()
    {
        var compiled = Layers.Compile(Layers.Doc(Ingestion, IngestionEdges));
        var body = Layers.Body(compiled, "kb-r");

        Layers.Text(body).Should().Be("""
            {"template":"prism.rag/1.0","kind":"ingestion","name":"kb-r","match":{"path":"policies/**/*.pdf","mediaTypes":["application/pdf","text/*"],"metadata":{"all":[{"key":"region","operator":"=","value":"uk"}],"any":[{"key":"team","operator":"in","value":["hr","legal"]},{"key":"owner","operator":"is not empty"}]}},"stages":{"parse":{"parser":"layout","ocr":true},"chunk":{"chunker":"token","chunkSize":512,"apply":["clean@1","redact@2"]},"enrich":[{"enricher":"keywords","count":5},{"enricher":"summary"}],"extract":["builtin/claims@1","builtin/timeline-events@1"],"compile":"builtin/standard@1","embed":{"fields":["text"],"filenameWeight":0.1,"apply":["tag@1"]},"index":{}}}
            """.Trim());
        compiled.Plan.Pins.Should().ContainSingle().Which.Templates.Should().Equal("kb-r");
        compiled.Plan.Templates.Should().ContainSingle("an extraction or compilation named by its template is Prism-RAG's, not the layer's");

        var origins = compiled.Origins.Select(o => (o.TemplatePointer, o.NodeId, o.NodePointer)).ToList();
        origins.Should().Contain([
            (string.Empty, "r", string.Empty), ("/match", "r", string.Empty), ("/stages/parse/parser", "p", "/config/parser"), ("/stages/parse/ocr", "p", "/config/layout/ocr"),
            ("/stages/chunk/apply/0", "f1", "/config/function"), ("/stages/chunk/apply/1", "f2", "/config/function"), ("/stages/enrich/1", "e", "/config/enrichers/0"),
            ("/stages/extract/1", "x", "/config/also/0"), ("/stages/embed", "m", "/config"), ("/stages/embed/apply/0", "f3", "/config/function")]);
    }

    [Fact]
    public void A_match_leaves_out_what_it_cannot_say_and_says_which_parts_those_are()
    {
        static (string Match, List<string> Left) Of(string rule)
        {
            var left = new List<string>();
            return (ContextCompiler.Builder.Match(JsonElement.Parse(rule), left).ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), left);
        }

        Of("""{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}""").Should().Match<(string Match, List<string> Left)>(r => r.Match == """{"mediaTypes":["application/pdf"]}""" && r.Left.Count == 0);
        Of("""{"any":[{"left":"{{item.mediaType}}","operator":"equals","right":"text/plain"}]}""").Match.Should().Be("""{"mediaTypes":["text/plain"]}""");
        Of("""{"any":[{"left":"{{item.metadata.a}}","operator":"equals","right":1},{"left":"{{item.metadata.b}}","operator":"lt","right":2}]}""").Match
            .Should().Be("""{"metadata":{"any":[{"key":"a","operator":"=","value":1},{"key":"b","operator":"<","value":2}]}}""");
        Of("""{"all":[{"all":[{"left":"{{item.metadata.a}}","operator":"gte","right":1}]}]}""").Match.Should().Be("""{"metadata":{"all":[{"key":"a","operator":"≥","value":1}]}}""");

        Of("""{"all":[{"left":"{{item.type}}","operator":"equals","right":"pdf"},{"left":"{{item.mediaType}}","operator":"equals","right":"a/b"},{"left":"{{item.mediaType}}","operator":"equals","right":"c/d"}]}""")
            .Should().Match<(string Match, List<string> Left)>(r => r.Match == """{"mediaTypes":["a/b"]}""" && r.Left.SequenceEqual(new[] { "/all/0", "/all/2" }));
        Of("""{"all":[{"left":"{{item.path}}","operator":"matches","right":"^a(b|c)$"},{"left":"{{item.metadata.x}}","operator":"matches","right":"y"}]}""").Left.Should().Equal("/all/0", "/all/1");
        Of("""{"all":[{"any":[{"left":"{{item.metadata.a}}","operator":"equals","right":1}]},{"any":[{"left":"{{item.metadata.b}}","operator":"equals","right":2}]}]}""").Left.Should().Equal("/all/1");
        Of("""{"all":[{"any":[{"left":"{{item.mediaType}}","operator":"equals","right":"a/b"},{"any":[]}]}]}""").Left.Should().Equal("/all/0/any/0", "/all/0/any/1");
        Of("""{"all":[{"all":[{"any":[]}]},5]}""").Left.Should().Equal("/all/0/all/0", "/all/1");
        Of("""{"any":[{"left":"{{item.path}}","operator":"matches","right":"^a$"},{"left":"{{item.metadata.}}","operator":"equals","right":1}]}""").Left.Should().Equal("/any/0", "/any/1");
        Of("""{"left":"{{item.mediaType}}","operator":"in","right":["a/b",3]}""").Left.Should().Equal(string.Empty);
        Of("""{"neither":true}""").Left.Should().Equal(string.Empty);
        Of("""[]""").Left.Should().Equal(string.Empty);
    }

    private const string Extract = """
        {"id":"x","type":"extract","config":{"scope":"document","target":"artifact","artifactKind":"timeline","skill":"contracts","onInvalid":"drop","model":"default",
          "instructions":"Find the parties.","fields":[{"name":"party","type":"text","required":true,"description":"Who signs"}]}}
        """;

    private const string Functions = """
        {"id":"g1","type":"function","config":{"function":"names@1","use":"map","field":"party"}},{"id":"g2","type":"function","config":{"function":"titles@1","use":"map","field":"party"}},
        {"id":"g3","type":"function","config":{"function":"lookup@1","use":"tools"}},{"id":"g4","type":"function","config":{"function":"check@2"}},
        {"id":"g5","type":"function","config":{"function":"more@1","use":"map","field":"party"}}
        """;

    [Fact]
    public void An_extract_node_is_an_extraction_template_with_its_schema_pinned_skill_functions_and_model_and_its_route_lists_it()
    {
        var json = Layers.Doc($$$"""
            [{"id":"ds","type":"dataset","config":{"dataset":"contracts"}},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},{{{Extract}}},{"id":"i","type":"index"},{{{Functions}}}]
            """, $"[{Layers.Chain("ds", "p", "c", "x", "i")},{Layers.Chain("g1", "x")},{Layers.Chain("g2", "x")},{Layers.Chain("g3", "x")},{Layers.Chain("g4", "x")},{Layers.Chain("x", "g5")}]");
        var compiled = Layers.Compile(json);

        Layers.Text(Layers.Body(compiled, "kb-x")).Should().Be($$$"""
            {"template":"prism.rag/1.0","kind":"extraction","name":"kb-x","scope":"document","instructions":"Find the parties.","skill":"contracts@sha256:{{{Layers.Version}}}","output":{"target":"artifact:timeline","schema":{"type":"object","properties":{"party":{"type":"string","description":"Who signs"}},"required":["party"]}},"map":{"party":["names@1","titles@1","more@1"]},"tools":["lookup@1"],"validate":["check@2"],"onInvalid":"drop","model":"default:chat"}
            """.Trim());
        Layers.Body(compiled, "kb-ds")["stages"]!["extract"]!.ToJsonString().Should().Be("""["kb-x"]""", "a dataset with stages and no route is its own route");
        compiled.Plan.Templates.Select(t => t.Kind).Should().Equal("extraction", "ingestion");
        compiled.Plan.Skills.Should().ContainSingle().Which.Should().Match<SkillPackage>(s => s.Name == "contracts" && s.Version == Layers.Version && s.Files.Count == 2);
        compiled.Plan.Skills[0].Files.Select(f => f.Path).Should().Equal("SKILL.md", "refs/terms.md");
        compiled.Origins.Should().Contain(o => o.TemplatePointer == "/map/party" && o.NodeId == "g2").And.Contain(o => o.TemplatePointer == "/output/schema" && o.NodePointer == "/config/fields");
    }

    [Fact]
    public void A_skill_is_pinned_by_its_version_a_prism_rag_skill_is_as_written_and_a_draft_names_it_unpinned()
    {
        static string Skill(string skill, ResolvedReferences? references = null, bool draft = false)
        {
            var json = Layers.Doc($$$"""[{"id":"x","type":"extract","config":{"skill":"{{{skill}}}"}}]""");
            var compiled = draft ? ContextCompiler.Draft(Layers.Read(json), "kb") : Layers.Compile(json, references);
            return Layers.Body(compiled, "kb-x")["skill"]!.GetValue<string>();
        }

        Skill("notes").Should().Be("notes@7");
        Skill("builtin/claims").Should().Be("builtin/claims");
        Skill("contracts", draft: true).Should().Be("contracts");
        Layers.Compile(Layers.Doc("""[{"id":"x","type":"extract","config":{"skill":"builtin/claims@2"}}]""")).Plan.Skills.Should().BeEmpty();
        Layers.Compile(Layers.Doc("""[{"id":"x","type":"extract","config":{"skill":"notes"}}]""")).Plan.Skills.Should().ContainSingle().Which.Files.Should().BeEmpty();

        var unresolved = () => Skill("ghost");
        unresolved.Should().Throw<InvalidOperationException>().WithMessage("*skill 'ghost'*");
    }

    [Fact]
    public void A_schema_held_as_it_is_is_the_output_schema()
    {
        var compiled = Layers.Compile(Layers.Doc("""[{"id":"x","type":"extract","config":{"schema":{"type":"object","properties":{"n":{"type":["string","integer"]}}},"fields":[{"name":"ignored"}],"target":"metadata"}}]"""));

        Layers.Body(compiled, "kb-x")["output"]!.ToJsonString().Should().Be("""{"target":"metadata","schema":{"type":"object","properties":{"n":{"type":["string","integer"]}}}}""");
    }

    [Fact]
    public void A_compile_node_is_a_compilation_template_and_its_route_names_it()
    {
        var compiled = Layers.Compile(Layers.Doc("""
            [{"id":"ds","type":"dataset"},{"id":"p","type":"parse"},{"id":"c","type":"chunk"},
             {"id":"k","type":"compile","config":{"compiler":"graph","graph":{"depth":2},"scope":"dataset","compilers":[{"compiler":"wiki"}],"model":"default","quietPeriodSeconds":60}},
             {"id":"i","type":"index"},{"id":"k2","type":"compile","config":{}}]
            """, $"[{Layers.Chain("ds", "p", "c", "k", "i")}]"));

        Layers.Text(Layers.Body(compiled, "kb-k")).Should().Be("""
            {"template":"prism.rag/1.0","kind":"compilation","name":"kb-k","compilers":[{"compiler":"graph","depth":2,"scope":"dataset"},{"compiler":"wiki"}],"model":"default:chat","quietPeriodSeconds":60}
            """.Trim());
        Layers.Body(compiled, "kb-k2")["compilers"]!.ToJsonString().Should().Be("[]");
        Layers.Body(compiled, "kb-ds")["stages"]!["compile"]!.GetValue<string>().Should().Be("kb-k");
        compiled.Plan.Templates.Select(t => t.Name).Should().Equal("kb-k", "kb-k2", "kb-ds");
    }

    [Fact]
    public void A_strategy_with_its_answer_settings_is_a_retrieval_template_under_the_builders_name_where_given()
    {
        var compiled = Layers.Compile(Layers.Doc("""
            [{"id":"s","type":"strategy","config":{"strategy":"graph","graph":{"depth":1},"topK":5,"settings":{"keywordWeight":0.3},"datasets":["handbook"],"name":"support-search"}},
             {"id":"a","type":"answer-settings","config":{"model":"default","instructions":"Cite.","citations":"footnotes"}},
             {"id":"t","type":"strategy","config":{"strategy":"hybrid"}},{"id":"b","type":"answer-settings","config":{"citationRules":{"markers":true,"check":true}}},
             {"id":"u","type":"strategy","config":{"strategy":"settings"}},{"id":"v","type":"answer-settings","config":{"citations":"none"}},
             {"id":"w","type":"strategy","config":{"strategy":"naive","naive":5}},{"id":"z","type":"answer-settings","config":{"citations":"unknown"}}]
            """, $"[{Layers.Chain("s", "a")},{Layers.Chain("b", "t")},{Layers.Chain("u", "v")},{Layers.Chain("w", "z")}]"));

        Layers.Text(Layers.Body(compiled, "support-search")).Should().Be("""
            {"template":"prism.rag/1.0","kind":"retrieval","name":"support-search","strategy":"graph","datasets":["handbook"],"settings":{"keywordWeight":0.3,"topN":5},"graph":{"depth":1},"answer":{"model":"default:chat","instructions":"Cite.","citations":{"inline":false,"markers":true}}}
            """.Trim());
        Layers.Body(compiled, "kb-t")["answer"]!.ToJsonString().Should().Be("""{"citations":{"markers":true,"check":true}}""");
        Layers.Body(compiled, "kb-u").ContainsKey("settings").Should().BeFalse("a strategy's own section is never one of the node's fields");
        Layers.Body(compiled, "kb-u")["answer"]!.ToJsonString().Should().Be("""{"citations":{"markers":false}}""");
        Layers.Body(compiled, "kb-w").ContainsKey("naive").Should().BeFalse("a section is an object");
        Layers.Body(compiled, "kb-w")["answer"]!.ToJsonString().Should().Be("{}");
        compiled.Origins.Should().Contain(o => o.TemplatePointer == "/answer/model" && o.NodeId == "a").And.Contain(o => o.TemplatePointer == "/settings/topN" && o.NodePointer == "/config/topK");
    }

    [Fact]
    public void A_memory_node_is_a_memory_request_with_its_extraction_and_its_own_settings()
    {
        var plan = Layers.Compile(Layers.Doc("""[{"id":"m","type":"memory","config":{"name":"people","extraction":"people-items","retention":30}},{"id":"n","type":"memory"}]""")).Plan;

        plan.Memories.Select(m => (m.Name, m.Extraction, m.Settings.GetRawText())).Should().Equal(("people", "people-items", """{"retention":30}"""), ("kb-n", null, "{}"));
    }

    [Fact]
    public void The_routes_of_a_dataset_are_pinned_in_node_id_order_with_an_existing_template_by_its_name()
    {
        var compiled = Layers.Compile(Layers.Doc("""
            [{"id":"ds","type":"dataset","config":{"dataset":"handbook"}},{"id":"b-rest","type":"route"},{"id":"a-pdf","type":"route","config":{"match":{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}}},
             {"id":"a-mail","type":"route","config":{"template":"builtin/email@1"}},
             {"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"},
             {"id":"loose","type":"route","config":{"name":"spare"}},{"id":"p3","type":"parse"},
             {"id":"ds2","type":"dataset","config":{"dataset":"archive"}}]
            """, $"[{Layers.Chain("ds", "b-rest", "p1", "c1", "i1")},{Layers.Chain("ds", "a-pdf", "p2", "c2", "i2")},{Layers.Chain("ds", "a-mail")},{Layers.Chain("ds2", "a-pdf")},{Layers.Chain("loose", "p3")}]"));

        compiled.Plan.Pins.Select(p => (p.Dataset, string.Join(",", p.Templates))).Should().Equal(("archive", "kb-a-pdf"), ("handbook", "builtin/email@1,kb-a-pdf,kb-b-rest"));
        compiled.Plan.Templates.Select(t => t.Name).Should().Equal("kb-a-pdf", "kb-b-rest", "spare");
        compiled.Plan.Templates.Count(t => t.Name == "kb-a-pdf").Should().Be(1, "a route two datasets share is one template");
    }

    [Fact]
    public void What_a_node_holds_under_extra_is_merged_over_its_template_last_and_a_null_removes_a_member()
    {
        var compiled = Layers.Compile(Layers.Doc("""
            [{"id":"s","type":"strategy","config":{"strategy":"hybrid","topK":3,"extra":{"name":"named","description":"Kept.","settings":{"topN":null,"rerank":true},"strategy":null}}}]
            """));

        Layers.Text(Layers.Body(compiled, "named")).Should().Be("""{"template":"prism.rag/1.0","kind":"retrieval","name":"named","settings":{"rerank":true},"description":"Kept."}""");
        compiled.Origins.Should().Contain(o => o.TemplatePointer == "/settings" && o.NodePointer == "/config/extra/settings");
    }

    [Fact]
    public void A_publication_compiles_to_no_artefact_and_the_plan_and_a_document_of_another_kind_to_no_template()
    {
        var document = Layers.Read(Layers.Doc("""[{"id":"s","type":"strategy","config":{"strategy":"hybrid"}}]"""));
        var result = new ContextCompiler().Compile(new CompilationInput
        {
            Workspace = Compiling.Workspace,
            SolutionSlug = "support",
            DesignSlug = "kb",
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = new ResolvedReferences(),
            Nodes = Compiling.Nodes,
            Mode = PublicationMode.Publish,
        });

        result.Artefacts.Should().BeEmpty();
        result.Context!.Plan.Templates.Should().ContainSingle().Which.Name.Should().Be("kb-s");
        new ContextCompiler().Kind.Should().Be(CanvasKind.Context);
        new ContextCompiler().Compile(document).Templates.Single().Name.Should().Be("layer-s", "pass 7 without a design names templates after the layer");
        ((IContextTemplateCompiler)new ContextCompiler()).Compile(document, "help").Templates.Single().Name.Should().Be("help-s");
        new ContextCompiler().Compile(CanvasReader.Read(Compiling.Agent()).Document!, "kb").Should().BeSameAs(ContextTemplates.None);
        NoContextTemplates.Instance.Compile(document).Should().BeSameAs(ContextTemplates.None);
        ContextCompiler.StageOrder("parse").Should().Be(1);
        ContextCompiler.StageOrder("index").Should().Be(7);
        ContextCompiler.StageOrder("transcribe").Should().Be(0);
    }

    [Fact]
    public void A_template_name_is_the_design_and_the_node_id_in_lower_case_at_most_64_long()
    {
        TemplateForm.Name("kb", "Route_1").Should().Be("kb-route-1");
        var name = TemplateForm.Name("a-design-with-a-rather-long-name", new string('n', 60));
        name.Should().HaveLength(64).And.StartWith("a-design-with-a-rather-long-name-nnn");
        TemplateForm.Name("a-design-with-a-rather-long-name", new string('m', 60)).Should().NotBe(name, "the end is a hash of the node id");
    }
}

/// <summary>What Studio knows of the form of a template (T10.3): its identity, its merge and difference, and a path's glob as a rule's pattern.</summary>
public sealed class TemplateFormTests
{
    [Fact]
    public void A_templates_identity_leaves_out_its_name_description_and_labels_and_the_order_of_its_members()
    {
        var one = TemplateForm.Identity(JsonElement.Parse("""{"template":"prism.rag/1.0","kind":"retrieval","name":"a","description":"x","labels":{"k":"v"},"strategy":"hybrid","settings":{"topN":5,"w":1}}"""));
        var two = TemplateForm.Identity(JsonElement.Parse("""{"settings":{"w":1,"topN":5},"strategy":"hybrid","kind":"retrieval","template":"prism.rag/1.0","name":"b"}"""));

        one.Should().HaveLength(64).And.Be(two);
        TemplateForm.Identity(JsonElement.Parse("""{"kind":"retrieval","strategy":"graph"}""")).Should().NotBe(one);
        TemplateForm.Identity(JsonElement.Parse("[1]")).Should().HaveLength(64);
    }

    [Fact]
    public void A_difference_merged_over_what_it_was_taken_from_gives_the_target()
    {
        var target = JsonNode.Parse("""{"a":1,"b":{"c":2,"d":[1,2]},"e":null,"g":{"h":1}}""")!.AsObject();
        var current = JsonNode.Parse("""{"a":1,"b":{"c":3,"d":[1]},"f":true,"g":{"h":1},"i":null}""")!.AsObject();

        var patch = TemplateForm.Difference(target, current);
        patch.ToJsonString().Should().Be("""{"b":{"c":2,"d":[1,2]},"f":null}""");
        TemplateForm.Merge(current, patch);
        current.ToJsonString().Should().Be("""{"a":1,"b":{"c":2,"d":[1,2]},"g":{"h":1},"i":null}""");
        TemplateForm.Difference(target, target.DeepClone().AsObject()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("contracts/**", "^contracts/.*$")]
    [InlineData("**/*.pdf", "^(?:.*/)?[^/]*\\.pdf$")]
    [InlineData("a?c/file name (1).txt", "^a[^/]c/file\\ name\\ \\(1\\)\\.txt$")]
    [InlineData("", "^$")]
    public void A_glob_is_the_pattern_prism_rag_reads_it_as_and_back(string glob, string pattern)
    {
        TemplateForm.GlobPattern(glob).Should().Be(pattern);
        TemplateForm.GlobOf(pattern).Should().Be(glob);
    }

    [Theory]
    [InlineData("contracts/.*")]
    [InlineData("^a(b|c)$")]
    [InlineData("^a+$")]
    [InlineData("^a\\tb$")]
    [InlineData("^.*/$x")]
    [InlineData("^")]
    public void A_pattern_no_glob_gives_has_no_glob(string pattern) => TemplateForm.GlobOf(pattern).Should().BeNull();

    [Fact]
    public void Any_glob_reads_back_from_its_pattern() =>
        Gen.String[Gen.Char["ab/*?.-_ ()[]{}+^$|\\"], 0, 20].Sample(glob => TemplateForm.GlobOf(TemplateForm.GlobPattern(glob)).Should().Be(glob), iter: 500);
}

/// <summary>Determinism of the context compiler (T10.3): any permutation of a layer's nodes and edges gives the same plan, templates byte for byte.</summary>
public sealed class ContextCompilerDeterminismTests
{
    private static readonly string Folder = Validation.ValidatorParityTests.Source("tests", "fixtures", "canvases");

    [Theory]
    [InlineData("context-two-routes")]
    [InlineData("context-handbook")]
    public void Any_permutation_of_nodes_and_edges_gives_the_same_templates(string name)
    {
        var text = File.ReadAllText(Path.Combine(Folder, name + ".json"));
        var expected = Layers.Of(Layers.Compile(text).Plan);
        var count = JsonNode.Parse(text)!["nodes"]!.AsArray().Count;
        Gen.Int.Array[count].Select(Gen.Int.Array[64]).Sample((nodeKeys, edgeKeys) =>
        {
            var json = JsonNode.Parse(text)!;
            json["nodes"] = new JsonArray([.. json["nodes"]!.AsArray().Select((n, i) => (n!.DeepClone(), nodeKeys[i])).OrderBy(p => p.Item2).Select(p => p.Item1)]);
            json["edges"] = new JsonArray([.. json["edges"]!.AsArray().Select((e, i) => (e!.DeepClone(), edgeKeys[i])).OrderBy(p => p.Item2).Select(p => p.Item1)]);

            Layers.Of(Layers.Compile(json.ToJsonString()).Plan).Should().Be(expected);
        }, iter: 100);
    }
}

/// <summary>Each golden context canvas compiles to the templates committed beside it, <c>&lt;name&gt;.templates.json</c>, byte for byte (T10.3). With
/// <c>PRISM_STUDIO_UPDATE_GOLDEN=1</c> they are written again, for review. That each committed template passes Prism-RAG's validation is the contract
/// tier's (<c>ContextTemplateContractTests</c> in Planes.Context.Tests).</summary>
public sealed class ContextGoldenTests
{
    private static readonly string Folder = Validation.ValidatorParityTests.Source("tests", "fixtures", "canvases");

    public static TheoryData<string> Golden => [.. Directory.GetFiles(Folder, "context-*.json")
        .Select(Path.GetFileName).Where(n => n!.Split('.').Length == 2)
        .Select(n => n![..^".json".Length]).Order(StringComparer.Ordinal)];

    /// <summary>The templates of a layer as they are committed: their bodies, indented, one array.</summary>
    internal static byte[] Committed(ContextPlan plan)
    {
        var array = new JsonArray([.. plan.Templates.Select(t => JsonNode.Parse(t.Body.GetRawText()))]);
        return Encoding.UTF8.GetBytes(array.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n");
    }

    [Theory]
    [MemberData(nameof(Golden))]
    public void A_golden_context_canvas_compiles_to_its_committed_templates(string name)
    {
        var compiled = Layers.Compile(File.ReadAllText(Path.Combine(Folder, name + ".json")), design: name);
        var bytes = Committed(compiled.Plan);
        var path = Path.Combine(Folder, name + ".templates.json");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllBytes(path, bytes);
        }

        Encoding.UTF8.GetString(bytes).Should().Be(File.ReadAllText(path).ReplaceLineEndings("\n"));
        compiled.Plan.Templates.Should().AllSatisfy(t => t.Body.GetProperty("template").GetString().Should().Be(TemplateForm.Format));
    }

    [Fact]
    public void There_is_a_golden_context_canvas_with_routes_one_with_answer_settings_and_one_with_retrieval_only() =>
        Golden.Select(r => r.Data).Should().Contain(["context-two-routes", "context-handbook", "context-retrieval-only"]);
}

/// <summary>CNV-232 and CNV-234 as the compiler sees routes (T10.3): the last route is judged in node id order, the order the compiler tries them; a
/// route's rule says only what a template's match can.</summary>
public sealed class ContextRouteRuleTests
{
    private static IReadOnlyList<Finding> Validate(string json) =>
        new CanvasValidator().Validate(JsonNode.Parse(json), new ValidationContext { Nodes = Compiling.Nodes, Capabilities = new HashSet<string> { NodeCapabilities.Context } }).Findings;

    private static string TwoRoutes(string first, string second, string firstConfig, string secondConfig = "{}") => Layers.Doc($$$"""
        [{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"{{{first}}}","type":"route","config":{{{firstConfig}}}},{"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},
         {"id":"{{{second}}}","type":"route","config":{{{secondConfig}}}},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"}]
        """, $"[{Layers.Chain("ds", second, "p2", "c2", "i2")},{Layers.Chain("ds", first, "p1", "c1", "i1")}]");

    private const string Pdf = """{"match":{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}}""";

    [Fact]
    public void The_open_route_is_last_by_node_id_whatever_the_order_of_the_edges()
    {
        Validate(TwoRoutes("a", "b", Pdf)).Should().NotContain(f => f.Code == "CNV-232");
        Validate(TwoRoutes("b", "a", Pdf)).Should().ContainSingle(f => f.Code == "CNV-232").Which.NodeId.Should().Be("a");
        Validate(TwoRoutes("a", "b", """{"extra":{"match":{"path":"x/**"}}}""")).Should().NotContain(f => f.Code == "CNV-232", "a template's own match under extra is a condition");
        Validate(TwoRoutes("a", "b", """{"template":"builtin/email@1"}""", """{"template":"builtin/general@1"}""")).Should().NotContain(f => f.Code == "CNV-232",
            "a route of an existing template has its match, which the canvas does not judge");
        Validate(TwoRoutes("a", "b", Pdf, Pdf)).Should().ContainSingle(f => f.Code == "CNV-232").Which.Arguments["open"].Should().Be("0");
    }

    [Fact]
    public void A_condition_a_match_cannot_say_is_reported_where_it_is()
    {
        var findings = Validate(TwoRoutes("a", "b", """{"match":{"all":[{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"},{"left":"{{item.size}}","operator":"gt","right":5}]}}"""));

        findings.Where(f => f.Code == "CNV-234").Select(f => (f.NodeId, f.Pointer, f.Severity)).Should().Equal(("a", "/nodes/1/config/match/all/1", FindingSeverity.Error));
        Validate(TwoRoutes("a", "b", Pdf)).Should().NotContain(f => f.Code == "CNV-234");
        Validate(TwoRoutes("a", "b", """{"match":{"left":"{{item.path}}","operator":"matches","right":"^contracts/.*$","ignoreCase":true}}""")).Should().NotContain(f => f.Code == "CNV-234");
    }
}
