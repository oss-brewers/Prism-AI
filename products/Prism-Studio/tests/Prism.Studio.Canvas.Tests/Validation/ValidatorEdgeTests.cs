using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Canvas.Tests.References;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Validation;

/// <summary>The edges of the rules (T5.5): malformed shapes of pass 1, the kinds' structures, configurations, references and their types, and
/// the solution and policy passes with what they read.</summary>
public sealed class ValidatorEdgeTests
{
    private static readonly HashSet<string> All = [NodeCapabilities.Context, NodeCapabilities.Sandbox, NodeCapabilities.Memory];

    private static IReadOnlyList<Finding> Validate(string json, Func<ValidationContext, ValidationContext>? change = null)
    {
        var context = new ValidationContext { Nodes = RuleTests.Catalogue, Capabilities = All };
        return new CanvasValidator().Validate(JsonNode.Parse(json), change is null ? context : change(context)).Findings;
    }

    private static IEnumerable<string> Codes(IReadOnlyList<Finding> findings) => findings.Select(f => f.Code);

    private static string Flow(string nodes, string edges = "[]", string extra = "") =>
        "{\"schemaVersion\":\"2.0\",\"kind\":\"flow\",\"nodes\":" + nodes + ",\"edges\":" + edges + extra + "}";

    private const string Begin = """{"id":"begin","type":"begin","config":{"mode":"task"}}""";

    [Theory]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin"},7],"edges":[{"from":1,"to":"a"}]}""", "/edges/0")]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"loop","body":{"nodes":[{"id":"b","type":3}],"edges":[{"from":"b"}]}}],"edges":[]}""", "/nodes/0/body/nodes/0")]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin"}],"edges":[],"variables":{"conversation":[{"key":"k","type":"date"}]}}""", "/variables/conversation/0/type")]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":"x","edges":[]}""", "")]
    public void Pass_one_names_what_is_malformed(string json, string pointer)
    {
        Validate(json).Should().Contain(f => f.Code == "CNV-101" && f.Pointer == pointer);
    }

    [Fact]
    public void Pass_one_reads_versions_keys_secrets_and_sizes_however_they_are_written()
    {
        Validate("""{"schemaVersion":2,"kind":"flow","nodes":[],"edges":[]}""").Single(f => f.Code == "CNV-102").Arguments["version"].Should().Be("2");
        Validate("""{"kind":"flow","nodes":[],"edges":[]}""").Single(f => f.Code == "CNV-102").Arguments["version"].Should().Be("undefined");
        Validate(Flow($"[{Begin}]", extra: ""","variables":{"conversation":[{"type":"string"},5],"environment":[3,{"key":"p","credential":"c"}]}"""))
            .Select(f => (f.Code, f.Pointer)).Should().Contain([("CNV-105", "/variables/conversation/0"), ("CNV-106", "/variables/environment/1")]);
        var many = string.Join(",", Enumerable.Range(0, 1001).Select(i => "{\"id\":\"n" + (i).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"type\":\"message\",\"config\":{\"text\":\"x\"}}"));
        Validate(Flow($"[{Begin},{many}]")).Should().Contain(f => f.Code == "CNV-104" && f.Pointer == "");
        Validate(Flow($"[{Begin}]", extra: ""","settings":[]""")).Should().Contain(f => f.Code == "CNV-101" && f.Pointer == "/settings");
    }

    [Fact]
    public void A_flows_structure_names_every_begin_too_many_and_a_begin_with_an_edge_into_it()
    {
        var findings = Validate(Flow("[" + Begin + ",{\"id\":\"second\",\"type\":\"begin\",\"config\":{\"mode\":\"task\"}},{\"id\":\"m\",\"type\":\"message\",\"config\":{\"text\":\"x\"}}]",
            """[{"from":"m","to":"begin"},{"from":"begin","to":"m"}]"""));

        findings.Where(f => f.Code == "CNV-205").Select(f => f.NodeId).Should().BeEquivalentTo(["second", "begin"]);
    }

    [Fact]
    public void A_single_scope_body_with_two_entries_and_ports_by_name_case_and_error()
    {
        var body = """{"nodes":[{"id":"x","type":"message","config":{"text":"x"}},{"id":"y","type":"message","config":{"text":"y"}}],"edges":[]}""";
        Validate(Flow("[" + Begin + ",{\"id\":\"each\",\"type\":\"iteration\",\"config\":{\"items\":\"{{sys.files}}\"},\"body\":" + body + "}]", """[{"from":"begin","to":"each"}]"""))
            .Should().Contain(f => f.Code == "CNV-208" && f.Arguments["entries"] == "2");

        var ports = Validate(Flow("\n            [" + Begin + ",{\"id\":\"s\",\"type\":\"switch\",\"config\":{\"cases\":[{\"port\":\"p1\",\"rule\":{\"left\":\"{{sys.query}}\",\"operator\":\"is_empty\"}},{\"rule\":{\"left\":\"{{sys.query}}\",\"operator\":\"is_empty\"}}]}},\n             {\"id\":\"a\",\"type\":\"message\",\"config\":{\"text\":\"x\"}},{\"id\":\"b\",\"type\":\"message\",\"config\":{\"text\":\"x\"}},{\"id\":\"c\",\"type\":\"message\",\"config\":{\"text\":\"x\",\"onError\":{\"action\":\"branch\"}}},{\"id\":\"d\",\"type\":\"message\",\"config\":{\"text\":\"x\"}}]\n            ", """[{"from":"begin","to":"s"},{"from":"s","port":"p1","to":"a"},{"from":"s","port":"case-2","to":"b"},{"from":"s","port":"else","to":"c"},{"from":"c","port":"error","to":"d"}]"""));
        Codes(ports).Should().NotContain("CNV-202");
    }

    [Fact]
    public void An_agents_structure_names_hubs_too_many_and_attachments_on_no_port()
    {
        var findings = Validate("""
            {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"a1","type":"agent","config":{"instructions":"x","model":"default"}},{"id":"a2","type":"agent","config":{"instructions":"x","model":"default"}}],"edges":[]}
            """);

        findings.Should().Contain(f => f.Code == "CNV-210" && f.NodeId == "a2");
    }

    [Theory]
    [InlineData("""{"pattern":"sequential"}""", """[{"id":"m1","type":"member","config":{"design":"a"}},{"id":"m2","type":"member","config":{"design":"b"}},{"id":"m3","type":"member","config":{"design":"c"}}]""", """[{"from":"m1","to":"m2"},{"from":"m1","to":"m3"}]""", "m1")]
    [InlineData("""{"pattern":"supervisor"}""", """[{"id":"l1","type":"lead","config":{"design":"a"}},{"id":"l2","type":"lead","config":{"design":"b"}}]""", "[]", "l2")]
    [InlineData("""{"pattern":"handoff"}""", """[{"id":"e","type":"entry","config":{"design":"a"}},{"id":"m","type":"member","config":{"design":"b"}}]""", "[]", "m")]
    public void A_teams_structure_follows_its_pattern(string settings, string nodes, string edges, string node)
    {
        var json = "{\"schemaVersion\":\"2.0\",\"kind\":\"team\",\"settings\":" + settings + ",\"nodes\":" + nodes + ",\"edges\":" + edges + "}";

        Validate(json).Should().Contain(f => f.NodeId == node && (f.Code == "CNV-220" || f.Code == "CNV-221"));
    }

    [Fact]
    public void A_context_layers_open_route_comes_last()
    {
        var findings = Validate("""
            {"schemaVersion":"2.0","kind":"context","nodes":[{"id":"ds","type":"dataset","config":{"dataset":"d"}},{"id":"r1","type":"route"},{"id":"p1","type":"parse"},{"id":"c1","type":"chunk"},{"id":"i1","type":"index"},
              {"id":"r2","type":"route","config":{"match":{"left":"{{item.type}}","operator":"equals","right":"pdf"}}},{"id":"p2","type":"parse"},{"id":"c2","type":"chunk"},{"id":"i2","type":"index"}],
             "edges":[{"from":"ds","to":"r1"},{"from":"r1","to":"p1"},{"from":"p1","to":"c1"},{"from":"c1","to":"i1"},{"from":"ds","to":"r2"},{"from":"r2","to":"p2"},{"from":"p2","to":"c2"},{"from":"c2","to":"i2"}]}
            """);

        findings.Should().Contain(f => f.Code == "CNV-232" && f.NodeId == "r1");
    }

    [Fact]
    public void A_configuration_is_checked_against_its_schema_type_values_bounds_and_below()
    {
        var findings = Validate(Flow("\n            [{\"id\":\"begin\",\"type\":\"begin\",\"config\":{\"mode\":\"task\",\"inputs\":[{\"name\":\"x\",\"type\":\"colour\"}]}},\n             {\"id\":\"s\",\"type\":\"switch\",\"config\":{\"cases\":\"all\"}},\n             {\"id\":\"l1\",\"type\":\"loop\",\"config\":{\"maxCount\":0},\"body\":{\"nodes\":[{\"id\":\"x\",\"type\":\"message\",\"config\":{\"text\":\"x\",\"onError\":{\"action\":\"branch\"}}}],\"edges\":[]}},\n             {\"id\":\"l2\",\"type\":\"loop\",\"config\":{\"maxCount\":2.5},\"body\":{\"nodes\":[{\"id\":\"y\",\"type\":\"message\",\"config\":{\"text\":\"x\",\"onError\":5}}],\"edges\":[]}},\n             {\"id\":\"m\",\"type\":\"message\",\"config\":{\"text\":\"x\",\"onError\":{\"action\":\"default\",\"defaultOutputs\":{\"text\":\"none\"}}}}]\n            ", """[{"from":"begin","to":"s"},{"from":"s","port":"else","to":"l1"},{"from":"l1","to":"l2"},{"from":"l2","to":"m"}]"""));

        findings.Select(f => (f.Code, f.Pointer)).Should().Contain([
            ("CNV-303", "/nodes/0/config/inputs/0/type"), ("CNV-303", "/nodes/1/config/cases"), ("CNV-303", "/nodes/2/config/maxCount"), ("CNV-303", "/nodes/3/config/maxCount"),
            ("CNV-305", "/nodes/2/body/nodes/0/config/onError"), ("CNV-305", "/nodes/3/body/nodes/0/config/onError")]);
        findings.Should().NotContain(f => f.NodeId == "m" && f.Code == "CNV-305");
    }

    [Fact]
    public void A_type_version_of_another_type_and_a_type_without_a_list_are_left_alone()
    {
        Validate(Flow($"[{Begin}]"), c => c with { SupportedTypeVersions = new Dictionary<string, IReadOnlySet<string>> { ["message"] = new HashSet<string> { "1" } } })
            .Should().BeEmpty();
    }

    [Fact]
    public void Templates_rules_and_credentials_are_checked_in_the_fields_that_take_them()
    {
        var findings = Validate(Flow("\n            [" + Begin + ",\n             {\"id\":\"t\",\"type\":\"message\",\"config\":{\"text\":\"{{begin.query}}{% include 'x' %}\"}},\n             {\"id\":\"s\",\"type\":\"switch\",\"config\":{\"cases\":[{\"name\":\"c\",\"rule\":{\"left\":\"{{begin.files}}\",\"operator\":\"gt\",\"right\":3}}]}},\n             {\"id\":\"h\",\"type\":\"http-request\",\"config\":{\"url\":\"https://api.example.com\",\"credential\":\"{{env.key}}\"}}]\n            ", """[{"from":"begin","to":"t"},{"from":"t","to":"s"},{"from":"s","port":"else","to":"h"}]""",
            ""","variables":{"environment":[{"key":"key","secret":true,"credential":"c"}]}"""));

        findings.Should().Contain(f => f.Code == "CNV-409" && f.NodeId == "t" && f.Arguments["fault"].Contains("include", StringComparison.Ordinal));
        findings.Should().Contain(f => f.Code == "CNV-409" && f.Pointer == "/nodes/2/config/cases/0/rule/left");
        findings.Should().NotContain(f => f.Code == "CNV-408", "a credential field takes a secret");
    }

    [Fact]
    public void Reach_reads_a_scope_from_a_hint_enters_a_cyclic_body_and_lacks_entries_without_begin()
    {
        var hinted = ReachTests.Flow("""
            [{"id":"begin","type":"begin"},{"id":"loop","type":"loop","body":{"nodes":[{"id":"inner","type":"message","config":{"text":"{{loop.index}}"}}],"edges":[]}}]
            """, """[{"from":"begin","to":"loop"}]""");
        Reach.Analyse(hinted, ValidatorParityTests.Catalogue).Single().Code.Should().BeNull("the client's catalogue names the body scope in a hint");

        var cyclic = ReachTests.Flow("""
            [{"id":"begin","type":"begin"},{"id":"again","type":"loop","config":{"maxCount":2},"body":{"nodes":[{"id":"a","type":"agent"},{"id":"b","type":"message","config":{"text":"{{a.text}}"}}],"edges":[{"from":"a","to":"b"},{"from":"b","to":"a"}]}}]
            """, """[{"from":"begin","to":"again"}]""");
        Reach.Analyse(cyclic, ReachTests.Catalogue).Single().Code.Should().BeNull();

        var headless = ReachTests.Flow("""[{"id":"a","type":"agent"},{"id":"m","type":"message","config":{"text":"{{a.text}}"}}]""", """[{"from":"a","to":"m"}]""");
        Reach.Analyse(headless, ReachTests.Catalogue).Single().Code.Should().Be("CNV-402", "without begin the graph has no entry, so nothing runs on every path");
        Reach.Available(ReachTests.Flow("""[{"id":"agent","type":"agent"}]""", kind: "agent"), ReachTests.Catalogue, "agent").Should().OnlyContain(v => v.Root == "sys" || v.Root == "conv" || v.Root == "env");
    }

    [Fact]
    public void Types_walk_structured_outputs_arrays_and_scopes()
    {
        const string schema = """{"type":"object","properties":{"items":{"type":"array","items":{"type":"object","properties":{"n":{"type":"integer"}}}},"flag":{"type":"boolean"},"o":{"type":"object"},"s":{"type":"string"},"x":{}}}""";
        var document = ReachTests.Flow("\n            [{\"id\":\"begin\",\"type\":\"begin\"},{\"id\":\"m1\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"output\":{\"schema\":" + schema + "}}},\n             {\"id\":\"code\",\"type\":\"code\",\"config\":{\"source\":\"x\",\"outputs\":[{\"name\":\"a\"},{\"type\":\"number\"},7]}},\n             {\"id\":\"r\",\"type\":\"message\",\"config\":{\"text\":\"x\"}}]\n            ", """[{"from":"begin","to":"m1"},{"from":"m1","to":"code"},{"from":"code","to":"r"}]""",
            variables: """{"environment":[{"key":"k","value":"v"}]}""");
        var tree = new DocumentTree(document, ReachTests.Catalogue);
        string TypeOf(string reference) => ValueTypes.Of(tree, tree.Find("r")!, ReferenceParser.Parse("{{" + reference + "}}").Whole!).Type;

        TypeOf("m1.structured.items[0].n").Should().Be("number");
        TypeOf("m1.structured.flag").Should().Be("boolean");
        TypeOf("m1.structured.o").Should().Be("object");
        TypeOf("m1.structured.s").Should().Be("string");
        TypeOf("m1.structured.x").Should().Be("any");
        TypeOf("m1.structured.unknown").Should().Be("any", "a schema that does not close its properties proves nothing absent");
        TypeOf("m1.structured.s[0]").Should().Be("any");
        TypeOf("m1[0]").Should().Be("any");
        TypeOf("code.a").Should().Be("any");
        TypeOf("env.k.deeper").Should().Be("any");
        ValueTypes.OutputValues(tree, tree.Find("code")!.Node).Select(v => v.Name).Should().Equal("result", "a");
        ValueTypes.BodyValues(tree, new CanvasNode("x", "nope")).Should().BeEmpty();
        ValueTypes.Accepts(NodeValueTypes.File, NodeValueTypes.File).Should().BeTrue();
    }

    private sealed class Recorder : IPolicyJudge
    {
        public List<string> Asked { get; } = [];

        private List<Finding> Ask(string what)
        {
            Asked.Add(what);
            return [];
        }

        public IReadOnlyList<Finding> Model(string target) => Ask("model " + target);

        public IReadOnlyList<Finding> Tool(string name, string risk) => Ask($"tool {name} {risk}");

        public IReadOnlyList<Finding> McpServer(string host) => Ask("mcp " + host);

        public IReadOnlyList<Finding> Sandbox(string profile, string isolation, JsonElement limits) => Ask($"sandbox {profile} {isolation}");

        public IReadOnlyList<Finding> Limits(LimitSettings limits) => Ask($"limits {limits.MaxSteps}");

        public IReadOnlyList<string> RequiredGuardrails => [];

        public IReadOnlyList<Finding> Context(string binding) => Ask("context " + binding);

        public IReadOnlyList<Finding> Host(string host) => Ask("host " + host);
    }

    [Fact]
    public void The_policy_is_asked_about_every_model_target_however_it_is_written()
    {
        var judge = new Recorder();
        Validate(Flow("\n            [" + Begin + ",\n             {\"id\":\"a\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":\"default\"}},{\"id\":\"b\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":\"fast\"}},\n             {\"id\":\"c\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":\"openai/gpt\"}},{\"id\":\"d\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":{\"route\":\"cheap\"}}},\n             {\"id\":\"e\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":{\"target\":\"anthropic/claude\"}}},{\"id\":\"f\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":{\"default\":\"embedding\"}}},\n             {\"id\":\"g\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":{\"other\":1}}},{\"id\":\"h\",\"type\":\"model\",\"config\":{\"prompt\":\"x\",\"model\":\"\"}},\n             {\"id\":\"i\",\"type\":\"http-request\",\"config\":{\"url\":\"{{sys.query}}\"}},{\"id\":\"j\",\"type\":\"http-request\",\"config\":{\"url\":\"not a url\"}}]\n            ", """[{"from":"begin","to":"a"},{"from":"a","to":"b"},{"from":"b","to":"c"},{"from":"c","to":"d"},{"from":"d","to":"e"},{"from":"e","to":"f"},{"from":"f","to":"g"},{"from":"g","to":"h"},{"from":"h","to":"i"},{"from":"i","to":"j"}]"""),
            c => c with { Policy = judge });

        judge.Asked.Where(a => a.StartsWith("model", StringComparison.Ordinal)).Should().Equal(
            "model default:chat", "model route:fast", "model openai/gpt", "model route:cheap", "model anthropic/claude", "model default:embedding");
        judge.Asked.Should().NotContain(a => a.StartsWith("host", StringComparison.Ordinal), "an address that is a reference or not an address names no host");
    }

    [Fact]
    public void The_solution_and_catalogue_passes_read_what_they_are_given_and_skip_what_they_are_not()
    {
        var judge = new Recorder();
        var agent = """
            {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{"instructions":"x","model":"default","limits":{"maxSteps":9}}},
              {"id":"m","type":"mcp-server","config":{"server":"web","tools":["a","b"]}},{"id":"m2","type":"mcp-server","config":{"server":"web"}},
              {"id":"t","type":"tool","config":{"tool":"plain"}},{"id":"s","type":"skill","config":{"skill":"py"}},{"id":"box","type":"sandbox","config":{"profile":"p"}},
              {"id":"d","type":"delegate","config":{"design":"deep"}}],
             "edges":[{"from":"m","to":"agent"},{"from":"m2","to":"agent"},{"from":"t","to":"agent"},{"from":"s","to":"agent"},{"from":"box","to":"agent"},{"from":"d","to":"agent"}],
             "variables":{"environment":[{"key":"plain","value":"v"}]}}
            """;
        var findings = Validate(agent, c => c with
        {
            Policy = judge,
            Catalogue = new CatalogueIndex
            {
                Items = [new CatalogueItem("mcp-server", "web") { ModelNames = ["a", "c"] }, new CatalogueItem("tool", "plain"), new CatalogueItem("skill", "py") { HasScripts = true }, new CatalogueItem("sandbox", "p")],
            },
            Solution = new SolutionIndex
            {
                Current = "me",
                Designs = new Dictionary<string, SolutionDesign>
                {
                    ["deep"] = new("deep", CanvasKind.Agent) { References = ["mid", "gone"] },
                    ["mid"] = new("mid", CanvasKind.Agent) { References = ["me"] },
                },
            },
        });

        findings.Should().Contain(f => f.Code == "CNV-505" && f.Arguments["name"] == "a", "an MCP server's chosen tools and its accepted ones meet");
        findings.Should().Contain(f => f.Code == "CNV-502" && f.Arguments["cycle"] == "me → deep → mid → me");
        findings.Should().NotContain(f => f.Code == "CNV-507", "the agent has a sandbox");
        judge.Asked.Should().Contain("limits 9");
        judge.Asked.Should().NotContain(a => a.StartsWith("tool", StringComparison.Ordinal) || a.StartsWith("mcp", StringComparison.Ordinal) || a.StartsWith("sandbox", StringComparison.Ordinal),
            "what the catalogue gives no risk, host or isolation for is not asked");
    }
}
