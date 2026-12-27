using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>The structural difference of two documents (T5.6; L03, section 4): nodes, edges, variables and settings; layout ignored.</summary>
public sealed class CanvasDiffTests
{
    private static CanvasDocument Read(string json) => CanvasDocumentTests.Read(json);

    private const string Before = """
        {"schemaVersion":"2.0","kind":"flow","settings":{"limits":{"maxSteps":100}},
         "variables":{"conversation":[{"key":"tier"},{"key":"gone"}],"environment":[{"key":"region","value":"eu"}]},
         "nodes":[{"id":"begin","type":"begin"},{"id":"a","type":"agent","name":"Triage","config":{"prompt":"x","model":"default"}},{"id":"m","type":"message","config":{"text":"hi"}},
                  {"id":"loop","type":"loop","config":{"maxCount":3},"body":{"nodes":[{"id":"inner","type":"message","config":{"text":"a"}}],"edges":[]}}],
         "edges":[{"from":"begin","to":"a"},{"from":"a","to":"m"}],
         "layout":{"a":{"x":1,"y":1}}}
        """;

    private const string After = """
        {"schemaVersion":"2.0","kind":"flow","settings":{"limits":{"maxSteps":200}},
         "variables":{"conversation":[{"key":"tier","type":"number"},{"key":"fresh"}],"environment":[{"key":"region","value":"eu"}]},
         "nodes":[{"id":"begin","type":"begin"},{"id":"a","type":"model","name":"Sort","config":{"prompt":"y"}},{"id":"n","type":"message","config":{"text":"new"}},
                  {"id":"loop","type":"loop","config":{"maxCount":3},"body":{"nodes":[{"id":"inner","type":"message","config":{"text":"b"}}],"edges":[]}}],
         "edges":[{"from":"begin","to":"a"},{"from":"a","to":"n","port":"default"}],
         "layout":{"a":{"x":500,"y":9}}}
        """;

    [Fact]
    public void Nodes_are_compared_by_id_added_removed_or_changed()
    {
        var diff = CanvasDiff.Between(Read(Before), Read(After));

        diff.Nodes.Select(n => (n.Id, n.Change, n.Within)).Should().Equal(("a", "changed", ""), ("inner", "changed", "loop"), ("n", "added", ""), ("m", "removed", ""));
        var a = diff.Nodes[0];
        a.RenamedFrom.Should().Be("Triage");
        a.TypeFrom.Should().Be("agent");
        a.Patch.Select(p => (p.Op, p.Path)).Should().Equal(("replace", "/prompt"), ("remove", "/model"));
        a.Patch[0].Value!.GetValue<string>().Should().Be("y");
        diff.Nodes[1].Patch.Single().Path.Should().Be("/text", "a body is compared under its container");
    }

    [Fact]
    public void Edges_variables_and_settings_are_compared()
    {
        var diff = CanvasDiff.Between(Read(Before), Read(After));

        diff.Edges.Select(e => (e.Id, e.Change)).Should().Equal(("a:default->n", "added"), ("a:default->m", "removed"));
        diff.Variables.Select(v => (v.Id, v.Change)).Should().Equal(("conversation.fresh", "added"), ("conversation.tier", "changed"), ("conversation.gone", "removed"));
        diff.Variables[1].Patch.Single().Should().Be(new PatchOperation("replace", "/type", JsonValue.Create("number")) { Value = diff.Variables[1].Patch.Single().Value });
        diff.Settings.Single().Path.Should().Be("/limits/maxSteps");
        diff.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void Layout_is_not_compared()
    {
        var document = Read(Before);
        var moved = document with { Layout = System.Text.Json.JsonElement.Parse("""{"a":{"x":900,"y":900}}""") };

        CanvasDiff.Between(document, moved).IsEmpty.Should().BeTrue();
        CanvasDiff.Between(document, document).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void A_patch_turns_one_value_into_another()
    {
        CanvasDiff.Patch(JsonNode.Parse("""{"a":1,"b":{"c":[1,2]},"d~e":1}"""), JsonNode.Parse("""{"a":1,"b":{"c":[1,3]},"f/g":true}"""))
            .Select(p => (p.Op, p.Path)).Should().Equal(("replace", "/b/c"), ("add", "/f~1g"), ("remove", "/d~0e"));
        CanvasDiff.Patch(JsonNode.Parse("1"), JsonNode.Parse("\"x\"")).Single().Op.Should().Be("replace");
        CanvasDiff.Patch(null, null).Should().BeEmpty();
    }
}
