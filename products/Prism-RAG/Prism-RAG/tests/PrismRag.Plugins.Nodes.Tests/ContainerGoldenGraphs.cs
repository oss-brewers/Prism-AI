using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>The graphs the container compilers make, against golden files (WP-6.7).</summary>
[Trait("Category", "Unit")]
public sealed class ContainerGoldenGraphs
{
    private static readonly Dictionary<string, string> _canvases = new(StringComparer.Ordinal)
    {
        ["loop"] = Canvas(
            [Begin(), Container("rounds", "loop", new { maxCount = 3 }, [Node("tick", "text", new { operation = "merge", text = "{{loop.index}}" }), Node("tock", "text", new { operation = "merge", text = "x" })], [Edge("tick", "tock")]), Node("say", "message", new { text = "{{rounds.count}}" })],
            [Edge("begin", "rounds"), Edge("rounds", "say")]),
        ["parallel"] = Canvas(
            [Begin(), Container("both", "parallel", new { outputs = new[] { new { name = "a", value = "{{left.text}}" } } }, [Node("left", "text", new { operation = "merge", text = "l" }), Node("right", "text", new { operation = "merge", text = "r" })], []), Node("say", "message", new { text = "{{both.a}}" })],
            [Edge("begin", "both"), Edge("both", "say")]),
        ["iteration"] = Canvas(
            [Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }), Container("each", "iteration", new { items = "{{begin.list}}", outputs = new[] { new { name = "x", value = "{{shout.text}}" } } }, [Node("shout", "text", new { operation = "merge", text = "{{item}}!" })], []), Node("say", "message", new { text = "done" })],
            [Edge("begin", "each"), Edge("each", "say")]),
    };

    public static TheoryData<string> Names => [.. _canvases.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_container__compiles_to_the_graph_of_its_golden_file(string name)
    {
        var document = CanvasSerializer.Deserialize(_canvases[name]);
        var compiled = new CanvasCompiler(Catalog).Compile(document, WorkspaceId.New(), NoServices.Instance);
        Check($"{name}.mmd", compiled.Workflow.ToMermaidString().ReplaceLineEndings("\n"));
        if (name == "iteration")
        {
            var body = new CanvasCompiler(Catalog).CompileItemBody(document, "each", WorkspaceId.New(), NoServices.Instance);
            Check("iteration-body.mmd", body.Workflow.ToMermaidString().ReplaceLineEndings("\n"));
            body.DefinitionHash.Should().Be(ItemBodies.VersionOf(CanvasSerializer.DefinitionHash(document), "each"));
        }
    }

    [Fact]
    public void An_item_body_of_a_container_the_canvas_does_not_have__is_refused()
    {
        var document = CanvasSerializer.Deserialize(_canvases["iteration"]);

        FluentActions.Invoking(() => new CanvasCompiler(Catalog).CompileItemBody(document, "nothing", WorkspaceId.New(), NoServices.Instance)).Should().Throw<KeyNotFoundException>();
    }

    private static void Check(string file, string mermaid)
    {
        if (Environment.GetEnvironmentVariable("PRISM_RAG_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Golden", file), mermaid);
        }

        var golden = Path.Combine(AppContext.BaseDirectory, "Golden", file);
        File.Exists(golden).Should().BeTrue($"the golden file {file} exists; set PRISM_RAG_UPDATE_GOLDEN=1 to write it");
        mermaid.Should().Be(File.ReadAllText(golden).ReplaceLineEndings("\n"));
    }
}

/// <summary>What the container fixtures share: no platform services, and settings the schemas refuse.</summary>
public abstract class ContainerNodeFixture : NodeFactoryFixture
{
    public override IServiceProvider Services => NoServices.Instance;
}

public sealed class LoopNodeFixture : ContainerNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new LoopNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { maxCount = 3, variables = new[] { new { name = "n", type = "number", value = 1 } } });

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { maxCount = 0 });
}

public sealed class IterationNodeFixture : ContainerNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new IterationNodeFactory();

    // No items: the node finishes without starting a child run, which the kit's workflow has no run service for.
    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { items = Array.Empty<object>(), maxConcurrency = 2 });

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { maxConcurrency = 99 });
}

public sealed class ParallelNodeFixture : ContainerNodeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new ParallelNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { outputs = new[] { new { name = "a", value = "x" } } });

    public override JsonElement? InvalidConfig => JsonSerializer.SerializeToElement(new { outputs = "all" });
}

[Trait("Category", "Conformance")]
public sealed class LoopNodeConformance(LoopNodeFixture fixture) : NodeFactoryConformanceTests<LoopNodeFixture>(fixture), IClassFixture<LoopNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class IterationNodeConformance(IterationNodeFixture fixture) : NodeFactoryConformanceTests<IterationNodeFixture>(fixture), IClassFixture<IterationNodeFixture>;

[Trait("Category", "Conformance")]
public sealed class ParallelNodeConformance(ParallelNodeFixture fixture) : NodeFactoryConformanceTests<ParallelNodeFixture>(fixture), IClassFixture<ParallelNodeFixture>;
