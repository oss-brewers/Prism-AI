using System.Net;
using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>Iteration (FR-AGT-017) on the API host's run service: each item a child run of its body (WP-6.7).</summary>
[Trait("Category", "Component")]
[Collection(NodesDatabaseCollection.Name)]
public sealed class IterationNodeTests(NodesHost fixture) : IClassFixture<NodesHost>
{
    private static string IterationCanvas(object config, object[] body, object[] edges) => Canvas(
        [
            Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json", required = true } } }),
            Container("each", "iteration", config, body, edges),
            Node("done", "message", new { text = "done" }),
        ],
        [Edge("begin", "each"), Edge("each", "done")],
        new { conversation = new[] { new { key = "total", type = "number" } } });

    private static readonly object[] _shout = [Node("shout", "text", new { operation = "merge", text = "{{item}}! (of {{sys.query}})" })];

    private static readonly object[] _shouted = [new { name = "shouted", value = "{{shout.text}}" }];

    private async Task<(IReadOnlyList<string> Completed, JsonElement Outputs, string Text)> RunAsync(string canvas, object list)
    {
        var agent = await fixture.PublishedAgentAsync(canvas);
        var (status, _, text) = await fixture.SendAsync(HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "q", inputs = new { list } });
        status.Should().Be(HttpStatusCode.OK, text);
        var (types, data) = NodesHost.Events(text);
        var run = data[0].GetProperty("run").GetString();
        var (_, trace, traceText) = await fixture.SendAsync(HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run}/trace");
        var entries = trace.GetProperty("nodes").EnumerateArray().ToList();
        var each = entries.LastOrDefault(entry => entry.GetProperty("nodeId").GetString() == "each");
        var outputs = each.ValueKind == JsonValueKind.Object && each.TryGetProperty("outputs", out var summary) && summary.ValueKind == JsonValueKind.String
            ? JsonDocument.Parse(summary.GetString()!).RootElement.Clone()
            : default;
        return ([.. data.Where((_, index) => types[index] == "node.completed").Select(item => item.GetProperty("nodeId").GetString()!)], outputs, text + "\n" + traceText);
    }

    [Fact]
    public async Task One_after_another__the_outputs_are_in_the_items_order__and_each_body_reads_its_item_and_the_parents_variables()
    {
        var (completed, outputs, text) = await RunAsync(IterationCanvas(new { items = "{{begin.list}}", outputs = _shouted }, _shout, []), new[] { "a", "b", "c" });

        outputs.GetProperty("shouted").EnumerateArray().Select(item => item.GetString()).Should().Equal(["a! (of q)", "b! (of q)", "c! (of q)"], text);
        completed.Should().EndWith("done");
    }

    [Fact]
    public async Task Four_at_once__the_outputs_keep_the_items_order()
    {
        var items = Enumerable.Range(0, 8).Select(index => $"i{index}").ToArray();

        var (_, outputs, text) = await RunAsync(IterationCanvas(new { items = "{{begin.list}}", maxConcurrency = 4, outputs = _shouted }, _shout, []), items);

        outputs.GetProperty("shouted").EnumerateArray().Select(item => item.GetString()![..2]).Should().Equal(items, text);
    }

    [Fact]
    public async Task An_empty_array__gives_empty_outputs__and_the_run_goes_on()
    {
        var (completed, outputs, text) = await RunAsync(IterationCanvas(new { items = "{{begin.list}}", outputs = _shouted }, _shout, []), Array.Empty<string>());

        outputs.GetProperty("shouted").GetArrayLength().Should().Be(0, text);
        outputs.GetProperty("errors").GetArrayLength().Should().Be(0);
        completed.Should().EndWith("done");
    }

    [Fact]
    public async Task A_failed_item__fails_the_node__or_with_collect_gives_null_and_is_listed()
    {
        object[] body = [Node("add", "variable-assigner", new { assignments = new[] { new { variable = "conv.total", operation = "add", value = "{{item}}" } } })];
        object[] seen = [new { name = "seen", value = "{{item}}" }];

        var (failing, _, failingText) = await RunAsync(IterationCanvas(new { items = "{{begin.list}}", outputs = seen }, body, []), new object[] { 1, "x", 3 });
        var (collected, outputs, collectedText) = await RunAsync(IterationCanvas(new { items = "{{begin.list}}", onItemFailure = "collect", outputs = seen }, body, []), new object[] { 1, "x", 3 });

        failing.Should().NotContain("done", failingText);
        failingText.Should().Contain(IterationNodeFactory.ItemFailedCode);
        outputs.GetProperty("seen").EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Null ? -1 : item.GetInt32()).Should().Equal([1, -1, 3], collectedText);
        outputs.GetProperty("errors").EnumerateArray().Single().GetProperty("index").GetInt32().Should().Be(1);
        collected.Should().EndWith("done");
    }
}

/// <summary>The Iteration's own executor over a recording child run coordinator (WP-6.7).</summary>
[Trait("Category", "Unit")]
public sealed class IterationExecutorTests
{
    [Fact]
    public async Task A_resumed_parent__asks_for_the_same_children__which_the_coordinator_re_attaches_to_instead_of_repeating()
    {
        var coordinator = new Recording();
        var services = new ServicesWith(coordinator);
        var canvas = Canvas(
            [Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }), Container("each", "iteration", new { items = "{{begin.list}}", outputs = new[] { new { name = "x", value = "{{item}}" } } }, [Node("t", "text", new { operation = "merge", text = "{{item}}" })], [])],
            [Edge("begin", "each")]);
        var document = CanvasSerializer.Deserialize(canvas);
        var run = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty) { Workflow = new WorkflowRef("agt_x", CanvasSerializer.DefinitionHash(document), RunKind.Agent) };
        var input = new AgentRunInput { Inputs = JsonSerializer.SerializeToElement(new { list = new[] { "a", "b" } }) };

        await RunOnceAsync(document, run, input, services);
        await RunOnceAsync(document, run, input, services);

        coordinator.Asked.Should().HaveCount(2);
        coordinator.Asked.Select(asked => (asked.Parent, asked.NodeId)).Distinct().Should().ContainSingle("a resumed parent asks with the same run and node, so the children's ids are the same");
        coordinator.Asked[0].Children.Select(child => child.Workflow).Should().AllBeEquivalentTo(ItemBodies.Of(run, "each"));
        ItemBodyInput.From(coordinator.Asked[0].Children[1].Input).Should().Match<ItemBodyInput>(item => item.Index == 1 && item.Item.GetString() == "b");
    }

    [Fact]
    public void The_outputs_of_the_items__are_collected_in_their_order__with_null_for_a_failed_one()
    {
        var results = new[]
        {
            new ChildRunResult(1, RunId.New(), PrismRag.AI.Runs.RunStatus.Failed, JsonSerializer.SerializeToElement(Array.Empty<object>()), JsonSerializer.SerializeToElement(new { detail = "no" })),
            new ChildRunResult(0, RunId.New(), PrismRag.AI.Runs.RunStatus.Succeeded, JsonSerializer.SerializeToElement(new[] { new { x = "a" } }), null),
        };

        var outputs = IterationNodeFactory.Collect(["x", "y"], results);

        outputs.GetProperty("x").EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Null ? null : item.GetString()).Should().Equal("a", null);
        outputs.GetProperty("y").EnumerateArray().Should().OnlyContain(item => item.ValueKind == JsonValueKind.Null);
        outputs.GetProperty("errors").EnumerateArray().Single().GetProperty("index").GetInt32().Should().Be(1);
    }

    [Fact]
    public void Item_body_versions__name_the_canvas_version_and_the_container__nested_ones_included()
    {
        ItemBodies.VersionOf("h", "each").Should().Be("h:each");
        ItemBodies.VersionOf("h:outer", "inner").Should().Be("h:inner");
        ItemBodies.Parse("h:outer").Should().Be(("h", "outer"));
        ItemBodies.Parse("h").Should().Be(("h", (string?)null));
        FluentActions.Invoking(() => ItemBodies.Of(new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty), "each")).Should().Throw<InvalidOperationException>();
    }

    private static async Task RunOnceAsync(CanvasDocument document, RunActivationContext run, AgentRunInput input, IServiceProvider services)
    {
        var compiled = new CanvasCompiler(Catalog).CompileForRun(document, run.Workspace, services, run);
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
            return Task.FromResult<IReadOnlyList<ChildRunResult>>([.. children.Select((_, index) => new ChildRunResult(index, RunId.New(), PrismRag.AI.Runs.RunStatus.Succeeded, JsonSerializer.SerializeToElement(new[] { new { x = "v" } }), null))]);
        }
    }

    private sealed class ServicesWith(IChildRunCoordinator coordinator) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IChildRunCoordinator) ? coordinator : null;
    }
}
