using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>The flow compiler (T6.2; L04, section 5): each row of the resolution table; unreachable nodes left out; an inline agent's second
/// artefact; the mode, limits, type versions and the version.</summary>
public sealed class FlowCompilerTests
{
    internal static ResolvedReferences References { get; } = Compiling.References with
    {
        Designs = new Dictionary<string, ResolvedDesign>(Compiling.References.Designs)
        {
            ["triage-agent"] = new("triage-agent", CanvasKind.Agent, 3)
            {
                Artefacts = [new ArtefactRef(ArtefactKind.Agent, "support--triage-agent", new string('a', 64))],
                AgentPlan = Compiling.Writer with { Name = "support--triage-agent" },
            },
            ["care-team"] = new("care-team", CanvasKind.Team, 2) { Artefacts = [new ArtefactRef(ArtefactKind.Agent, "support--care-team", new string('b', 64))] },
            ["review-team"] = new("review-team", CanvasKind.Team, 5) { Artefacts = [new ArtefactRef(ArtefactKind.Workflow, "support--review-team", "5.0.0")] },
            ["intake"] = new("intake", CanvasKind.Flow, 7) { Artefacts = [new ArtefactRef(ArtefactKind.Workflow, "support--intake", "7.0.0")] },
        }.ToFrozenDictionary(),
    };

    internal static CompilationResult Compile(string json, PublicationMode mode = PublicationMode.Publish, int? number = 4)
    {
        var document = CanvasReader.Read(json).Document!;
        return new FlowCompiler().Compile(new CompilationInput
        {
            Workspace = Compiling.Workspace,
            SolutionSlug = "support",
            DesignSlug = "triage",
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = References,
            Nodes = Compiling.Nodes,
            Mode = mode,
            VersionNumber = number,
        });
    }

    private static string Flow(string nodes, string edges = "", string settings = "{}") =>
        "{\"schemaVersion\":\"2.0\",\"kind\":\"flow\",\"settings\":" + settings + ",\"nodes\":[{\"id\":\"begin\",\"type\":\"begin\",\"config\":{\"mode\":\"task\"}}"
        + (nodes.Length > 0 ? "," + nodes : "") + "],\"edges\":[" + edges + "]}";

    private static FlowPlanNode Node(CompilationResult result, string id) => result.Entry!.FlowPlan!.Graph.Nodes.Single(n => n.Id == id);

    [Fact]
    public void An_agent_by_reference_names_its_entry_artefact()
    {
        var node = Node(Compile(Flow("""{"id":"a","type":"agent","config":{"design":"triage-agent","prompt":"{{sys.query}}"}}""", """{"from":"begin","to":"a"}""")), "a");

        node.Type.Should().Be("agent");
        node.Config.GetProperty("agent").GetString().Should().Be("support--triage-agent");
        node.Config.GetProperty("agentVersion").GetString().Should().Be(new string('a', 64));
        node.Config.TryGetProperty("design", out _).Should().BeFalse();
        node.Config.GetProperty("prompt").GetString().Should().Be("{{sys.query}}");
        node.References.Single().Should().Be(new ResolvedRef("agent", "support--triage-agent") { Version = new string('a', 64) });
    }

    [Fact]
    public void An_agent_set_up_in_the_node_gives_a_second_artefact_that_the_node_refers_to()
    {
        var result = Compile(Flow("""{"id":"inline","type":"agent","config":{"instructions":"Sort it.","model":"default","prompt":"x"}}""", """{"from":"begin","to":"inline"}"""));

        var agent = result.Artefacts.Should().ContainSingle(a => a.Ref.Kind == ArtefactKind.Agent).Which;
        agent.Ref.Name.Should().Be(ArtefactNames.Inline("support", "triage", "inline"));
        agent.AgentPlan!.Instructions.Should().Be("Sort it.");
        var node = Node(result, "inline");
        node.Config.GetProperty("agent").GetString().Should().Be(agent.Ref.Name);
        node.Config.GetProperty("agentVersion").GetString().Should().Be(agent.Ref.Version);
        node.Config.TryGetProperty("instructions", out _).Should().BeFalse("the inline configuration moved to the agent plan");
        node.Config.GetProperty("prompt").GetString().Should().Be("x");
    }

    [Fact]
    public void A_team_is_an_agent_node_when_it_compiled_to_an_agent_and_a_subflow_when_to_a_workflow()
    {
        var result = Compile(Flow("""{"id":"care","type":"team","config":{"design":"care-team","question":"q"}},{"id":"review","type":"team","config":{"design":"review-team"}}""",
            """{"from":"begin","to":"care"},{"from":"care","to":"review"}"""));

        var care = Node(result, "care");
        care.Type.Should().Be("agent");
        care.Config.GetProperty("agent").GetString().Should().Be("support--care-team");
        care.Config.GetProperty("prompt").GetString().Should().Be("q");
        var review = Node(result, "review");
        review.Type.Should().Be("subflow");
        review.Config.GetProperty("flow").GetString().Should().Be("support--review-team");
        review.Config.GetProperty("flowVersion").GetString().Should().Be("5.0.0");
        review.References.Single().Kind.Should().Be("workflow");
    }

    [Fact]
    public void A_subflow_a_tool_code_and_the_context_nodes_are_resolved_by_the_table()
    {
        var result = Compile(Flow(
            """
            {"id":"sub","type":"subflow","config":{"design":"intake"}},
            {"id":"t","type":"tool","config":{"tool":"orders-lookup","arguments":{"id":"1"}}},
            {"id":"c","type":"code","config":{"profile":"standard","source":"print(1)"}},
            {"id":"r","type":"retrieval","config":{"layer":"handbook","query":"{{sys.query}}"}},
            {"id":"w","type":"memory-write","config":{"memory":"handbook","content":"x"}},
            {"id":"h","type":"http-request","config":{"url":"https://api.example.com","credential":"crm"}},
            {"id":"m","type":"model","config":{"model":"fast","prompt":"x"}}
            """,
            """{"from":"begin","to":"sub"},{"from":"sub","to":"t"},{"from":"t","to":"c"},{"from":"c","to":"r"},{"from":"r","to":"w"},{"from":"w","to":"h"},{"from":"h","to":"m"}"""));

        Node(result, "sub").Config.GetProperty("flow").GetString().Should().Be("support--intake");
        var tool = Node(result, "t");
        tool.Config.GetProperty("tool").GetProperty("descriptor").GetProperty("name").GetString().Should().Be("lookup_order", "a tool is an inline plan");
        tool.References.Single().Inline.Should().NotBeNull();
        var code = Node(result, "c");
        code.Config.GetProperty("sandbox").GetProperty("profile").GetString().Should().Be("standard");
        code.Config.GetProperty("sandbox").GetProperty("codeExecution").GetBoolean().Should().BeTrue();
        var retrieval = Node(result, "r");
        retrieval.Config.GetProperty("binding").GetString().Should().Be("main");
        retrieval.Config.GetProperty("retrieval").GetString().Should().Be("handbook--retrieval@1");
        retrieval.Config.GetProperty("datasets").EnumerateArray().Select(d => d.GetString()).Should().Equal(["handbook"], "the node retrieves from the layer's datasets (T10.6)");
        Node(result, "w").Config.GetProperty("memory").GetString().Should().Be("people");
        Node(result, "h").Config.GetProperty("credential").GetString().Should().Be("crm", "a credential stays a name");
        Node(result, "m").Config.GetProperty("model").GetString().Should().Be("fast", "a route stays as written");
    }

    [Fact]
    public void An_unreachable_node_is_absent_and_the_plan_has_its_mode_limits_type_versions_and_version()
    {
        var result = Compile(Flow("""{"id":"m","type":"message","config":{"text":"hi","onError":{"retries":2}}},{"id":"lost","type":"message","config":{"text":"x"}}""",
            """{"from":"begin","to":"m"}""", """{"limits":{"maxSteps":40}}"""));

        var plan = result.Entry!.FlowPlan!;
        plan.Graph.Nodes.Select(n => n.Id).Should().Equal("begin", "m");
        plan.Mode.Should().Be(FlowMode.Task);
        plan.Limits.MaxSteps.Should().Be(40);
        plan.Limits.MaxActiveTime.Should().Be(TimeSpan.FromMinutes(30), "the default where the settings give none");
        plan.Graph.Nodes.Should().AllSatisfy(n => n.TypeVersion.Should().Be("1"));
        plan.Graph.Nodes[1].Config.GetProperty("onError").GetProperty("retries").GetInt32().Should().Be(2, "onError is kept inside config");
        plan.Version.Should().Be("4.0.0");
        plan.Name.Should().Be("support--triage");
        result.Entry.Ref.Should().Be(new ArtefactRef(ArtefactKind.Workflow, "support--triage", "4.0.0"));
        var test = Compile(Flow(""), PublicationMode.Test, null).Entry!.FlowPlan!;
        test.Version.Should().MatchRegex("^0\\.0\\.0-test\\.[0-9a-f]{16}$");
        var act = () => Compile(Flow(""), PublicationMode.Publish, null);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_body_is_compiled_by_recursion()
    {
        var plan = Compile(Flow("""{"id":"each","type":"iteration","config":{"items":"{{sys.files}}"},"body":{"nodes":[{"id":"t","type":"tool","config":{"tool":"orders-lookup"}}],"edges":[]}}""",
            """{"from":"begin","to":"each"}""")).Entry!.FlowPlan!;

        plan.Graph.Nodes.Single(n => n.Id == "each").Body!.Nodes.Single().Config.GetProperty("tool").GetProperty("ref").GetString().Should().Be("orders-lookup");
    }

    [Fact]
    public void Any_permutation_of_nodes_edges_and_bodies_gives_the_same_plan()
    {
        const string document = """
            {"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"begin","type":"begin"},{"id":"a","type":"agent","config":{"design":"triage-agent"}},
              {"id":"loop","type":"loop","config":{"maxCount":2},"body":{"nodes":[{"id":"x","type":"message","config":{"text":"x"}},{"id":"y","type":"message","config":{"text":"y"}}],"edges":[{"from":"x","to":"y"}]}},
              {"id":"m","type":"message","config":{"text":"{{a.text}}"}}],
             "edges":[{"from":"begin","to":"a"},{"from":"a","to":"loop"},{"from":"loop","to":"m"}]}
            """;
        var expected = Compile(document).Entry!.Content.ToArray();
        Gen.Int.Array[4].Sample(keys =>
        {
            var json = JsonNode.Parse(document)!;
            json["nodes"] = new JsonArray([.. json["nodes"]!.AsArray().Select((n, i) => (n!.DeepClone(), keys[i])).OrderBy(p => p.Item2).Select(p => p.Item1)]);
            json["edges"] = new JsonArray([.. json["edges"]!.AsArray().Select(e => e!.DeepClone()).Reverse()]);

            Compile(json.ToJsonString()).Entry!.Content.ToArray().Should().Equal(expected);
        }, iter: 50);
    }
}

/// <summary>The flow plan reader (T6.2): every golden plan reads; an unknown type version and an edge to a missing node are refused with their
/// path.</summary>
public sealed class FlowPlanReaderTests
{
    private static byte[] Plan => FlowCompilerTests.Compile("""
        {"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"begin","type":"begin"},{"id":"m","type":"message","config":{"text":"hi"}}],"edges":[{"from":"begin","to":"m"}]}
        """).Entry!.Content.ToArray();

    [Fact]
    public void A_compiled_plan_reads_back()
    {
        var plan = FlowPlanReader.Read(Plan);

        plan.Name.Should().Be("support--triage");
        plan.Graph.Nodes.Should().HaveCount(2);
        FlowPlanWriter.Write(plan).Should().Equal(Plan, "the plan read and written back is the same bytes");
    }

    [Fact]
    public void An_unknown_type_version_and_an_edge_to_a_missing_node_are_refused_with_their_path()
    {
        var supported = new Dictionary<string, IReadOnlySet<string>> { ["begin"] = new HashSet<string> { "1" }, ["message"] = new HashSet<string> { "2" } };
        var version = () => FlowPlanReader.Read(Plan, supported);
        version.Should().Throw<PlanFormatException>().Which.Errors.Should().ContainSingle(e => e.Path == "$.graph.nodes[1].typeVersion");

        var json = JsonNode.Parse(Plan)!;
        json["graph"]!["edges"]![0]!["to"] = "ghost";
        var edge = () => FlowPlanReader.Read(Encoding.UTF8.GetBytes(json.ToJsonString()));
        edge.Should().Throw<PlanFormatException>().Which.Errors.Should().ContainSingle(e => e.Path == "$.graph.edges[0].to");

        FlowPlanReader.Validate("not json"u8).Should().ContainSingle();
        json["plan"] = "prism.studio/flow/9";
        FlowPlanReader.Validate(Encoding.UTF8.GetBytes(json.ToJsonString())).Should().Contain(e => e.Path == "$.plan");
    }
}

/// <summary>The golden flow canvases of T5.1 compile to the plans committed beside them. With <c>PRISM_STUDIO_UPDATE_GOLDEN=1</c> they are written again.</summary>
public sealed class FlowGoldenTests
{
    private static readonly string Folder = Validation.ValidatorParityTests.Source("tests", "fixtures", "canvases");

    public static TheoryData<string> Flows => [.. Directory.GetFiles(Folder, "flow-*.json")
        .Select(Path.GetFileName).Where(n => !n!.Contains(".canonical.", StringComparison.Ordinal) && !n.Contains(".plan.", StringComparison.Ordinal))
        .Select(n => n![..^".json".Length]).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Flows))]
    public void A_golden_flow_canvas_compiles_to_its_committed_plan(string name)
    {
        var references = FlowCompilerTests.References with
        {
            Designs = new Dictionary<string, ResolvedDesign>(FlowCompilerTests.References.Designs) { ["writer-agent"] = Compiling.References.Designs["writer-agent"] },
        };
        var document = CanvasReader.Read(File.ReadAllText(Path.Combine(Folder, name + ".json"))).Document!;
        var result = new FlowCompiler().Compile(new CompilationInput
        {
            Workspace = Compiling.Workspace,
            SolutionSlug = "support",
            DesignSlug = name,
            Document = document,
            DocumentHash = CanvasWriter.Hash(document),
            References = references,
            Nodes = Compiling.Nodes,
            Mode = PublicationMode.Publish,
            VersionNumber = 1,
        });
        var bytes = result.Entry!.Content.ToArray();
        var path = Path.Combine(Folder, name + ".plan.json");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllBytes(path, bytes);
        }

        bytes.Should().Equal(File.ReadAllBytes(path));
        FlowPlanReader.Read(bytes).Name.Should().Be($"support--{name}");
    }
}
