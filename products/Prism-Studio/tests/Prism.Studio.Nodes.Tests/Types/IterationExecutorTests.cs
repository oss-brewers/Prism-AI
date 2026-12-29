using System.Text.Json;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;

/// <summary>An iteration runs its items as child runs of its body: in a run that is a workflow instance it starts them itself and parks on its wait
/// <c>children</c>, starting the next as some end (T7.3); otherwise through the coordinator (T7.1). A resumed parent asks for the same children, the
/// outputs are collected in the items' order, and a body's version names its container.</summary>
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

    private static readonly RunActivationContext Parked = new(new RunId("run_parent"), Acme, EnvironmentVariables.Empty)
    {
        InstanceId = "inst-1",
        Workflow = new ArtefactRef(ArtefactKind.Workflow, "support--intake", "1.0.0"),
    };

    private static string Each(object config) => Flow(
        [Begin(new { mode = "task", inputs = new[] { new { name = "list", type = "json" } } }), Container("each", "iteration", config, [Node("t", "text", new { operation = "merge", text = "{{item}}" })], [])],
        [Edge("begin", "each")]);

    private static AgentRunInput List(params string[] items) => new() { Inputs = JsonSerializer.SerializeToElement(new { list = items }) };

    private static JsonElement Ended(params object[] children) => JsonSerializer.SerializeToElement(new { ended = children });

    private static object Done(string instance, object? result) => new { instance, status = "Completed", result };

    [Fact]
    public async Task In_a_workflow_instance_the_items_park_the_run_at_most_parallelism_at_once_and_their_outputs_come_in_the_items_order()
    {
        var launcher = new Launcher();
        var questions = new List<JsonElement>();

        var result = await RunAsync(Each(new { items = "{{begin.list}}", parallelism = 2, outputs = new[] { new { name = "x", value = "{{t.text}}" } } }), List("a", "b", "c", "d"), question =>
        {
            questions.Add(question.Clone());
            var running = NodeWaits.Texts(NodeWaits.Data(question), "instances");
            // The last running child ends first, so that the items end out of their order; the first answer names nothing that ended.
            return questions.Count == 1
                ? JsonSerializer.SerializeToElement(new { })
                : Ended(Done(running[^1], new[] { new { x = launcher.ItemOf(running[^1]) } }), Done("unknown", null));
        }, new Services(launcher), run: Parked);

        result.Failures.Should().BeEmpty();
        launcher.Started.Select(s => s.Key).Should().Equal("run_parent/each/2/0", "run_parent/each/2/1", "run_parent/each/2/2", "run_parent/each/2/3");
        launcher.Started.Should().AllSatisfy(s => ItemBodyInput.From(s.Input).Parent.Should().Be(new FlowParent("run_parent", "inst-1", "each")));
        launcher.Started.Select(s => s.Flow).Should().AllBeEquivalentTo(ItemBodies.Of(Parked, "each"));
        questions.Should().OnlyContain(q => NodeWaits.KindOf(q) == NodeWaits.Children && NodeWaits.NodeOf(q) == "each");
        questions.Select(q => NodeWaits.Texts(NodeWaits.Data(q), "instances").Count).Should().OnlyContain(count => count >= 1 && count <= 2);
        NodeWaits.Texts(NodeWaits.Data(questions[0]), "instances").Should().Equal(NodeWaits.Texts(NodeWaits.Data(questions[1]), "instances"), "an answer that names no running child changes nothing");
        result.Outputs("each").GetProperty("x").EnumerateArray().Select(x => x.GetString()).Should().Equal("a", "b", "c", "d");
        result.Completed.Should().Equal("begin:default", "each:default");
    }

    [Fact]
    public async Task A_failed_item_fails_the_node_and_no_further_item_starts()
    {
        var launcher = new Launcher();

        var result = await RunAsync(Each(new { items = "{{begin.list}}" }), List("a", "b", "c"), question =>
            Ended(new { instance = NodeWaits.Texts(NodeWaits.Data(question), "instances")[0], status = "DeadStopped", reason = "It broke." }), new Services(launcher), run: Parked);

        result.Failures.Should().ContainSingle().Which.Should().StartWith(IterationNodeFactory.ItemFailedCode).And.Contain("The item 0 failed");
        launcher.Started.Should().ContainSingle();
    }

    [Fact]
    public async Task With_items_skipped_a_failed_cancelled_or_unstarted_item_gives_null_and_is_listed_in_errors()
    {
        var launcher = new Launcher { Refused = 1 };

        var result = await RunAsync(Each(new { items = "{{begin.list}}", parallelism = 0, onItemError = "skip", outputs = new[] { new { name = "x", value = "{{t.text}}" } } }), List("a", "b", "c", "d", "e"), question =>
        {
            var instance = NodeWaits.Texts(NodeWaits.Data(question), "instances").Should().ContainSingle("0 runs the items one after another").Subject;
            return launcher.ItemOf(instance) switch
            {
                "a" => Ended(Done(instance, new { x = "a" })),
                "c" => Ended(new { instance, status = "Cancelled", reason = "Stopped." }),
                "d" => Ended(new { instance }),
                _ => Ended(new { instance, status = "Completed" }),
            };
        }, new Services(launcher), run: Parked);

        result.Failures.Should().BeEmpty();
        var outputs = result.Outputs("each");
        outputs.GetProperty("x").EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Null ? null : x.GetString()).Should().Equal("a", null, null, null, null);
        outputs.GetProperty("errors").EnumerateArray().Select(e => (e.GetProperty("index").GetInt32(), e.GetProperty("status").GetString(), e.GetProperty("error").GetString()))
            .Should().Equal((1, "Failed", "The child did not start: refused"), (2, "Cancelled", "Stopped."), (3, "Failed", "Failed"));
    }

    [Fact]
    public async Task An_answer_the_iteration_does_not_wait_for_fails_it()
    {
        var launcher = new Launcher();
        var services = new Services(launcher);

        var result = await RunAsync(Each(new { items = "{{begin.list}}" }), List("a"), question =>
        {
            services.Launcher = null;
            return Ended(Done(NodeWaits.Texts(NodeWaits.Data(question), "instances")[0], null));
        }, services, run: Parked);

        result.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
    }

    [Fact]
    public void A_waits_texts_are_the_strings_of_its_array_and_none_otherwise()
    {
        NodeWaits.Texts(JsonSerializer.SerializeToElement(new { instances = new object[] { "a", 1, "b" } }), "instances").Should().Equal("a", "b");
        NodeWaits.Texts(JsonSerializer.SerializeToElement(new { instances = "a" }), "instances").Should().BeEmpty();
        NodeWaits.Texts(JsonSerializer.SerializeToElement(new { other = new[] { "a" } }), "instances").Should().BeEmpty();
        NodeWaits.Texts(JsonSerializer.SerializeToElement(1), "instances").Should().BeEmpty();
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

    private sealed class Launcher : ISubflowLauncher
    {
        public List<(ArtefactRef Flow, JsonElement Input, string Key)> Started { get; } = [];

        // The index of the item whose start the launcher refuses, as a host refuses a flow it does not know.
        public int? Refused { get; init; }

        public string ItemOf(string instance) => ItemBodyInput.From(Started[int.Parse(instance["item-".Length..], System.Globalization.CultureInfo.InvariantCulture)].Input).Item.GetString()!;

        public ValueTask<string> StartAsync(RunActivationContext parent, ArtefactRef flow, JsonElement input, string key, CancellationToken cancellationToken)
        {
            if (ItemBodyInput.From(input).Index == Refused)
            {
                throw new NodeFailedException("subflow.refused", "refused");
            }

            Started.Add((flow, input.Clone(), key));
            return ValueTask.FromResult("item-" + (Started.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private sealed class Services(ISubflowLauncher launcher) : IServiceProvider
    {
        public ISubflowLauncher? Launcher { get; set; } = launcher;

        public object? GetService(Type serviceType) => serviceType == typeof(ISubflowLauncher) ? Launcher : null;
    }

    private sealed class ServicesWith(IChildRunCoordinator coordinator) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IChildRunCoordinator) ? coordinator : null;
    }
}
