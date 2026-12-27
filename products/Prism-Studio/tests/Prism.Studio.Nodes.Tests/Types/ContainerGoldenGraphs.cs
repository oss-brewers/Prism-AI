using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;

/// <summary>The graphs the container compilers make, against golden files (WP-6.7).</summary>
[Trait("Category", "Unit")]
public sealed class ContainerGoldenGraphs
{
    private static readonly Dictionary<string, string> _canvases = new(StringComparer.Ordinal)
    {
        ["loop"] = Flow(
            [Begin(), Container("rounds", "loop", new { maxCount = 3 }, [Node("tick", "text", new { operation = "merge", text = "{{loop.index}}" }), Node("tock", "text", new { operation = "merge", text = "x" })], [Edge("tick", "tock")]), Node("say", "message", new { text = "{{rounds.count}}" })],
            [Edge("begin", "rounds"), Edge("rounds", "say")]),
        ["parallel"] = Flow(
            [Begin(), Container("both", "parallel", new { outputs = new[] { new { name = "a", value = "{{left.text}}" } } }, [Node("left", "text", new { operation = "merge", text = "l" }), Node("right", "text", new { operation = "merge", text = "r" })], []), Node("say", "message", new { text = "{{both.a}}" })],
            [Edge("begin", "both"), Edge("both", "say")]),
        ["iteration"] = Flow(
            [Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }), Container("each", "iteration", new { items = "{{begin.list}}", outputs = new[] { new { name = "x", value = "{{shout.text}}" } } }, [Node("shout", "text", new { operation = "merge", text = "{{item}}!" })], []), Node("say", "message", new { text = "done" })],
            [Edge("begin", "each"), Edge("each", "say")]),
    };

    public static TheoryData<string> Names => [.. _canvases.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_container__compiles_to_the_graph_of_its_golden_file(string name)
    {
        var document = NodesHarness.Read(_canvases[name]);
        var compiled = new CanvasCompiler(Factories).Compile(document, NodesHarness.Acme, NoServices.Instance);
        Check($"{name}.mmd", compiled.Workflow.ToMermaidString().ReplaceLineEndings("\n"));
        if (name == "iteration")
        {
            var body = new CanvasCompiler(Factories).CompileItemBody(document, "each", NodesHarness.Acme, NoServices.Instance);
            Check("iteration-body.mmd", body.Workflow.ToMermaidString().ReplaceLineEndings("\n"));
            body.DefinitionHash.Should().Be(ItemBodies.VersionOf("test", "each"));
        }
    }

    [Fact]
    public void An_item_body_of_a_container_the_canvas_does_not_have__is_refused()
    {
        var document = NodesHarness.Read(_canvases["iteration"]);

        FluentActions.Invoking(() => new CanvasCompiler(Factories).CompileItemBody(document, "nothing", NodesHarness.Acme, NoServices.Instance)).Should().Throw<KeyNotFoundException>();
    }

    private static void Check(string file, string mermaid)
    {
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Golden", file), mermaid);
        }

        var golden = Path.Combine(AppContext.BaseDirectory, "Golden", file);
        File.Exists(golden).Should().BeTrue($"the golden file {file} exists; set PRISM_STUDIO_UPDATE_GOLDEN=1 to write it");
        mermaid.Should().Be(File.ReadAllText(golden).ReplaceLineEndings("\n"));
    }
}
