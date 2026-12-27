using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;

/// <summary>An iteration runs its items as child runs of its body through the coordinator (T7.1; T7.3 implements it over Prism AI Workflow): a
/// resumed parent asks for the same children, the outputs are collected in the items' order, and a body's version names its container.</summary>
[Trait("Category", "Unit")]
public sealed class IterationExecutorTests
{
    [Fact]
    public async Task A_resumed_parent_asks_for_the_same_children_which_the_coordinator_re_attaches_to_instead_of_repeating()
    {
        var coordinator = new Recording();
        var services = new ServicesWith(coordinator);
        var flow = Flow(
            [Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }), Container("each", "iteration", new { items = "{{begin.list}}", outputs = new[] { new { name = "x", value = "{{item}}" } } }, [Node("t", "text", new { operation = "merge", text = "{{item}}" })], [])],
            [Edge("begin", "each")]);
        var document = Read(flow);
        var run = new RunActivationContext(RunId.New(TimeProvider.System), Acme, EnvironmentVariables.Empty) { Workflow = new ArtefactRef(ArtefactKind.Workflow, "support--intake", "1.0.0") };
        var input = new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list = new[] { "a", "b" } }) };

        await RunOnceAsync(document, run, input, services);
        await RunOnceAsync(document, run, input, services);

        coordinator.Asked.Should().HaveCount(2);
        coordinator.Asked.Select(asked => (asked.Parent, asked.NodeId)).Distinct().Should().ContainSingle("a resumed parent asks with the same run and node, so the children's ids are the same");
        coordinator.Asked[0].Children.Select(child => child.Workflow).Should().AllBeEquivalentTo(ItemBodies.Of(run, "each"));
        ItemBodyInput.From(coordinator.Asked[0].Children[1].Input).Should().Match<ItemBodyInput>(item => item.Index == 1 && item.Item.GetString() == "b");
    }

    [Fact]
    public async Task Without_a_coordinator_an_iteration_with_items_fails_and_one_without_items_gives_empty_outputs()
    {
        var flow = Flow(
            [Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }), Container("each", "iteration", new { items = "{{begin.list}}" }, [Node("t", "text", new { operation = "merge", text = "{{item}}" })], [])],
            [Edge("begin", "each")]);

        var empty = await RunAsync(flow, new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list = Array.Empty<string>() }) });
        var some = await RunAsync(flow, new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list = new[] { "a" } }) });
        var notAList = await RunAsync(flow, new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list = "a" }) });

        empty.Failures.Should().BeEmpty();
        some.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
        notAList.Failures.Should().ContainSingle().Which.Should().StartWith(IterationNodeFactory.ItemsInvalidCode);
    }

    [Fact]
    public void The_outputs_of_the_items_are_collected_in_their_order_with_null_for_a_failed_one()
    {
        var results = new[]
        {
            new ChildRunResult(1, ChildRunStatus.Failed, JsonSerializer.SerializeToElement(Array.Empty<object>())) { Error = "no" },
            new ChildRunResult(0, ChildRunStatus.Completed, JsonSerializer.SerializeToElement(new[] { new { x = "a" } })),
        };

        var outputs = IterationNodeFactory.Collect(["x", "y"], results);

        outputs.GetProperty("x").EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Null ? null : item.GetString()).Should().Equal("a", null);
        outputs.GetProperty("y").EnumerateArray().Should().OnlyContain(item => item.ValueKind == JsonValueKind.Null);
        outputs.GetProperty("errors").EnumerateArray().Single().GetProperty("index").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Item_body_versions_name_the_flow_version_and_the_container_nested_ones_included()
    {
        ItemBodies.VersionOf("h", "each").Should().Be("h:each");
        ItemBodies.VersionOf("h:outer", "inner").Should().Be("h:inner");
        ItemBodies.Parse("h:outer").Should().Be(("h", "outer"));
        ItemBodies.Parse("h").Should().Be(("h", (string?)null));
        FluentActions.Invoking(() => ItemBodies.Of(new RunActivationContext(RunId.New(TimeProvider.System), Acme, EnvironmentVariables.Empty), "each")).Should().Throw<InvalidOperationException>();
    }

    private static async Task RunOnceAsync(CanvasDocument document, RunActivationContext run, AgentRunInput input, IServiceProvider services)
    {
        var compiled = new CanvasCompiler(Factories).CompileForRun(document, run.Workspace, services, run);
        await using var execution = await Microsoft.Agents.AI.Workflows.InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, input.ToJson(), cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var _ in execution.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
        }
    }

    private sealed class Recording : IChildRunCoordinator
    {
        public List<(RunId Parent, string NodeId, IReadOnlyList<ChildRun> Children)> Asked { get; } = [];

        public Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options, CancellationToken cancellationToken)
        {
            Asked.Add((parent.Run, nodeId, children));
            return Task.FromResult<IReadOnlyList<ChildRunResult>>([.. children.Select((_, index) => new ChildRunResult(index, ChildRunStatus.Completed, JsonSerializer.SerializeToElement(new[] { new { x = "v" } })))]);
        }
    }

    private sealed class ServicesWith(IChildRunCoordinator coordinator) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IChildRunCoordinator) ? coordinator : null;
    }
}
