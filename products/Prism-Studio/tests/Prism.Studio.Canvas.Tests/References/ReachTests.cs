using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>Reach (T5.4; L03, section 2.3): one document for each of <c>CNV-401</c> to <c>CNV-407</c> and <c>CNV-411</c>, and the neighbour
/// that is allowed.</summary>
public sealed class ReachTests
{
    internal static readonly NodeCatalogue Catalogue = NodeCatalogue.From([BuiltInNodes.Instance]);

    internal static CanvasDocument Flow(string nodes, string edges = "[]", string kind = "flow", string variables = "{}") =>
        CanvasReader.Read($$"""{"schemaVersion":"2.0","kind":"{{kind}}","variables":{{variables}},"nodes":{{nodes}},"edges":{{edges}}}""").Document!;

    private static IReadOnlyList<ReferenceSite> Sites(CanvasDocument document) => Reach.Analyse(document, Catalogue);

    private static string? CodeOf(CanvasDocument document, string nodeId) => Sites(document).Single(s => s.NodeId == nodeId).Code;

    private const string Begin = """{"id":"begin","type":"begin"}""";

    private static string Message(string id, string text) => "{\"id\":\"" + id + "\",\"type\":\"message\",\"config\":{\"text\":\"" + text + "\"}}";

    [Fact]
    public void A_node_on_every_path_is_in_reach()
    {
        var document = Flow($"[{Begin},{{\"id\":\"a\",\"type\":\"agent\"}},{Message("m", "{{a.text}}")}]", """[{"from":"begin","to":"a"},{"from":"a","to":"m"}]""");

        CodeOf(document, "m").Should().BeNull();
        Sites(document).Single().Type.Should().Be("string");
    }

    [Fact]
    public void CNV_401_a_node_that_never_runs_before()
    {
        var document = Flow($"[{Begin},{Message("m", "{{a.text}}")},{{\"id\":\"a\",\"type\":\"agent\"}}]", """[{"from":"begin","to":"m"},{"from":"m","to":"a"}]""");

        CodeOf(document, "m").Should().Be("CNV-401");
        CodeOf(Flow($"[{Begin},{Message("m", "{{ghost.text}}")}]", """[{"from":"begin","to":"m"}]"""), "m").Should().Be("CNV-401", "a node the document lacks never runs");
    }

    [Fact]
    public void CNV_402_a_node_on_some_paths_only()
    {
        var document = Flow(
            $"[{Begin},{{\"id\":\"route\",\"type\":\"switch\",\"config\":{{\"cases\":[{{\"name\":\"yes\",\"rule\":{{\"left\":\"{{{{sys.query}}}}\",\"operator\":\"is_empty\"}}}}]}}}},{{\"id\":\"a\",\"type\":\"agent\"}},{Message("m", "{{a.text}}")}]",
            """[{"from":"begin","to":"route"},{"from":"route","port":"yes","to":"a"},{"from":"a","to":"m"},{"from":"route","port":"else","to":"m"}]""");

        CodeOf(document, "m").Should().Be("CNV-402");
    }

    [Fact]
    public void CNV_403_a_node_of_an_enclosing_graph_that_does_not_run_before_the_container()
    {
        var body = $$"""{"nodes":[{{Message("inner", "{{a.text}}")}}],"edges":[]}""";
        var late = Flow($"[{Begin},{{\"id\":\"box\",\"type\":\"iteration\",\"config\":{{\"items\":\"{{{{sys.files}}}}\"}},\"body\":{body}}},{{\"id\":\"a\",\"type\":\"agent\"}}]",
            """[{"from":"begin","to":"box"},{"from":"box","to":"a"}]""");
        var early = Flow($"[{Begin},{{\"id\":\"a\",\"type\":\"agent\"}},{{\"id\":\"box\",\"type\":\"iteration\",\"config\":{{\"items\":\"{{{{sys.files}}}}\"}},\"body\":{body}}}]",
            """[{"from":"begin","to":"a"},{"from":"a","to":"box"}]""");

        CodeOf(late, "inner").Should().Be("CNV-403");
        CodeOf(early, "inner").Should().BeNull("a node before the container is in reach inside its body");
    }

    [Fact]
    public void CNV_404_a_node_that_refers_to_itself()
    {
        CodeOf(Flow($"[{Begin},{Message("m", "{{m.text}}")}]", """[{"from":"begin","to":"m"}]"""), "m").Should().Be("CNV-404");
    }

    [Fact]
    public void CNV_405_a_node_inside_a_container_that_does_not_hold_the_reader()
    {
        var body = $$"""{"nodes":[{"id":"inner","type":"agent"}],"edges":[]}""";
        var document = Flow($"[{Begin},{{\"id\":\"box\",\"type\":\"loop\",\"config\":{{\"maxCount\":2}},\"body\":{body}}},{Message("m", "{{inner.text}}")},{Message("n", "{{box.count}}")}]",
            """[{"from":"begin","to":"box"},{"from":"box","to":"m"},{"from":"m","to":"n"}]""");

        CodeOf(document, "m").Should().Be("CNV-405");
        CodeOf(document, "n").Should().BeNull("the container's own output is referred to by its id");
    }

    [Fact]
    public void CNV_406_a_branch_of_a_parallel_refers_to_another()
    {
        var body = $$"""{"nodes":[{"id":"left","type":"agent"},{{Message("lm", "{{right.text}}")}},{"id":"right","type":"agent"},{{Message("rm", "{{right.text}}")}}],"edges":[{"from":"left","to":"lm"},{"from":"right","to":"rm"}]}""";
        var document = Flow($"[{Begin},{{\"id\":\"both\",\"type\":\"parallel\",\"body\":{body}}}]", """[{"from":"begin","to":"both"}]""");

        CodeOf(document, "lm").Should().Be("CNV-406");
        CodeOf(document, "rm").Should().BeNull("a branch reads its own nodes");
    }

    [Fact]
    public void CNV_407_a_path_the_type_proves_absent()
    {
        var document = Flow($"[{Begin},{{\"id\":\"a\",\"type\":\"agent\"}},{Message("m", "{{a.colour}}")},{Message("n", "{{a.usage}}")}]",
            """[{"from":"begin","to":"a"},{"from":"a","to":"m"},{"from":"m","to":"n"}]""");

        CodeOf(document, "m").Should().Be("CNV-407");
        CodeOf(document, "n").Should().BeNull();
    }

    [Fact]
    public void CNV_407_a_path_a_structured_output_schema_proves_absent()
    {
        const string schema = """{"type":"object","properties":{"queue":{"type":"string"},"score":{"type":"number"}},"additionalProperties":false}""";
        var document = Flow($"[{Begin},{{\"id\":\"m1\",\"type\":\"model\",\"config\":{{\"prompt\":\"x\",\"output\":{{\"schema\":{schema}}}}}}},{Message("ok", "{{m1.structured.score}}")},{Message("bad", "{{m1.structured.colour}}")}]",
            """[{"from":"begin","to":"m1"},{"from":"m1","to":"ok"},{"from":"ok","to":"bad"}]""");

        CodeOf(document, "ok").Should().BeNull();
        Sites(document).Single(s => s.NodeId == "ok").Type.Should().Be("number");
        CodeOf(document, "bad").Should().Be("CNV-407");
    }

    [Fact]
    public void CNV_411_a_loop_or_item_reference_outside_its_container()
    {
        var body = $$"""{"nodes":[{{Message("inner", "{{item.value}} of {{item.index}}")}}],"edges":[]}""";
        var document = Flow($"[{Begin},{{\"id\":\"each\",\"type\":\"iteration\",\"config\":{{\"items\":\"{{{{sys.files}}}}\"}},\"body\":{body}}},{Message("m", "{{loop.index}}")}]",
            """[{"from":"begin","to":"each"},{"from":"each","to":"m"}]""");

        CodeOf(document, "m").Should().Be("CNV-411");
        Sites(document).Where(s => s.NodeId == "inner").Should().AllSatisfy(s => s.Code.Should().BeNull());
        Sites(document).Single(s => s.Reference.Text == "item.index").Type.Should().Be("number");
    }

    [Fact]
    public void A_loop_body_reads_its_variables_and_its_own_earlier_nodes_without_its_back_edge()
    {
        var body = $$"""{"nodes":[{"id":"draft","type":"agent"},{{Message("mark", "{{draft.text}} {{loop.done}}")}}],"edges":[{"from":"draft","to":"mark"},{"from":"mark","to":"draft"}]}""";
        var document = Flow($"[{Begin},{{\"id\":\"again\",\"type\":\"loop\",\"config\":{{\"maxCount\":3,\"variables\":[{{\"name\":\"done\",\"type\":\"boolean\"}}]}},\"body\":{body}}}]",
            """[{"from":"begin","to":"again"}]""");

        var sites = Sites(document);

        sites.Should().AllSatisfy(s => s.Code.Should().BeNull());
        sites.Single(s => s.Reference.Text == "loop.done").Type.Should().Be("boolean");
    }

    [Fact]
    public void Scopes_and_other_kinds_are_not_node_references()
    {
        var variables = """{"conversation":[{"key":"tier","type":"number"}],"environment":[{"key":"region","value":"eu"}]}""";
        var flow = Flow($"[{Begin},{Message("m", "{{sys.query}} {{conv.tier}} {{env.region}} {{sys.nothing}}")}]", """[{"from":"begin","to":"m"}]""", variables: variables);
        var agent = Flow("""[{"id":"agent","type":"agent","config":{"instructions":"Use {{orders.result}} and {{sys.query}}","model":"default"}}]""", kind: "agent");

        Sites(flow).Should().AllSatisfy(s => s.Code.Should().BeNull("CNV-410 is the validator's, not reach's"));
        Sites(flow).Select(s => s.Type).Should().Equal("string", "number", "string", "any");
        Sites(agent).Should().AllSatisfy(s => s.Code.Should().BeNull("only a flow's nodes refer to one another"));
    }

    [Fact]
    public void A_whole_reference_is_marked_as_such()
    {
        var document = Flow($"[{Begin},{{\"id\":\"a\",\"type\":\"agent\"}},{{\"id\":\"set\",\"type\":\"variable-assigner\",\"config\":{{\"assignments\":[{{\"variable\":\"x\",\"operation\":\"set\",\"value\":\"{{{{a.text}}}}\"}}]}}}},{Message("m", "Said {{a.text}}")}]",
            """[{"from":"begin","to":"a"},{"from":"a","to":"set"},{"from":"set","to":"m"}]""");

        var sites = Sites(document);

        sites.Single(s => s.NodeId == "set").Whole.Should().BeTrue();
        sites.Single(s => s.NodeId == "set").Pointer.Should().Be("/nodes/2/config/assignments/0/value");
        sites.Single(s => s.NodeId == "m").Whole.Should().BeFalse();
    }

    [Fact]
    public void The_picker_offers_what_runs_before_always_or_on_some_paths()
    {
        var document = Flow(
            $"[{Begin},{{\"id\":\"route\",\"type\":\"switch\",\"config\":{{\"cases\":[]}}}},{{\"id\":\"a\",\"type\":\"agent\"}},{Message("m", "x")}]",
            """[{"from":"begin","to":"route"},{"from":"route","port":"yes","to":"a"},{"from":"a","to":"m"},{"from":"route","port":"else","to":"m"}]""",
            variables: """{"conversation":[{"key":"tier"}],"environment":[{"key":"key","secret":true,"credential":"c"},{"key":"region","value":"eu"}]}""");

        var values = Reach.Available(document, Catalogue, "m");

        values.Should().Contain(new AvailableValue("begin", "query", "string", true));
        values.Should().Contain(new AvailableValue("route", "case", "string", true));
        values.Should().Contain(new AvailableValue("a", "text", "string", false));
        values.Should().Contain(new AvailableValue("conv", "tier", "string"));
        values.Should().Contain(new AvailableValue("env", "region", "string")).And.NotContain(v => v.Root == "env" && v.Name == "key", "a secret is not offered to a template");
        values.Should().Contain(v => v.Root == "sys" && v.Name == "run_id");
        Reach.Available(document, Catalogue, "nothing").Should().BeEmpty();
    }

    [Fact]
    public void Inside_a_body_the_picker_offers_the_scope_and_what_runs_before_the_container()
    {
        var body = $$"""{"nodes":[{{Message("inner", "x")}}],"edges":[]}""";
        var document = Flow($"[{Begin},{{\"id\":\"a\",\"type\":\"agent\"}},{{\"id\":\"each\",\"type\":\"iteration\",\"config\":{{\"items\":\"{{{{sys.files}}}}\"}},\"body\":{body}}}]",
            """[{"from":"begin","to":"a"},{"from":"a","to":"each"}]""");

        var values = Reach.Available(document, Catalogue, "inner");

        values.Should().Contain(new AvailableValue("item", "value", "any"));
        values.Should().Contain(new AvailableValue("item", "index", "number"));
        values.Should().Contain(new AvailableValue("a", "text", "string", true));
    }

    [Fact]
    public void The_strings_of_a_configuration_carry_their_pointers()
    {
        var config = JsonElement.Parse("""{"a":"x","b":[{"c":"y"}],"d~e/f":"z","n":3}""");

        Reach.Strings(config, string.Empty).Should().Equal(("/a", "x"), ("/b/0/c", "y"), ("/d~0e~1f", "z"));
    }
}
