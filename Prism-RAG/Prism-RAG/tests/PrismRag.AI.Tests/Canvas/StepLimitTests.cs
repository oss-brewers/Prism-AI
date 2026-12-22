using Microsoft.Agents.AI.Workflows;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// The step limit counts every node a run starts, in the run's state, so that it holds when many nodes start in one
/// superstep, when a node is reached by several paths, and across checkpoints and resumes (design document 04, section
/// 6.6; D-R1-29).
/// </summary>
[Trait("Category", "Unit")]
public sealed class StepLimitTests
{
    // Begin activates x and y, which both activate z: five starts, and no path longer than three nodes.
    private const string DiamondNodes = """{"id":"begin","type":"begin"},{"id":"x","type":"message"},{"id":"y","type":"message"},{"id":"z","type":"message"}""";

    private const string DiamondEdges = """{"from":"begin","to":"x"},{"from":"begin","to":"y"},{"from":"x","to":"z"},{"from":"y","to":"z"}""";

    private readonly StubLog _log = new();

    private CompiledWorkflow Compile(string nodes, string edges, int limit) =>
        new CanvasCompiler(Stubs.Catalog(_log, limits: new RunLimits(limit))).Compile(Stubs.Agent(nodes, edges), WorkspaceId.New(), EmptyServices.Instance);

    private CompiledWorkflow CompileForRun(int limit, RunId run, WorkspaceId workspace) =>
        new CanvasCompiler(Stubs.Catalog(_log, limits: new RunLimits(limit))).CompileForRun(Stubs.Agent(DiamondNodes, DiamondEdges), workspace, EmptyServices.Instance, new RunActivationContext(run, workspace, EnvironmentVariables.Empty));

    [Fact]
    public async Task A_node_reached_by_two_paths__counts_once_for_each_start()
    {
        var within = await Stubs.RunAsync(Compile(DiamondNodes, DiamondEdges, limit: 5));
        var past = await Stubs.RunAsync(Compile(DiamondNodes, DiamondEdges, limit: 4));

        within.OfType<NodeStartedEvent>().Should().HaveCount(5);
        within.OfType<NodeFailedEvent>().Should().BeEmpty();
        within.OfType<NodeStartedEvent>().Max(started => started.Step).Should().Be(3, "the step of an activation is still the length of its path");
        past.OfType<NodeStartedEvent>().Should().HaveCount(4);
        past.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Should().Match<NodeFailedEvent>(failed => failed.NodeId == "z" && failed.Code == RunLimits.StepLimitCode);
        past.Should().Contain(workflowEvent => workflowEvent is ExecutorFailedEvent || workflowEvent is WorkflowErrorEvent);
    }

    [Fact]
    public async Task Nodes_that_start_in_one_superstep__never_go_past_the_limit_together()
    {
        const string Nodes = """{"id":"begin","type":"begin"},{"id":"a","type":"message"},{"id":"b","type":"message"},{"id":"c","type":"message"},{"id":"d","type":"message"},{"id":"e","type":"message"}""";
        const string Edges = """{"from":"begin","to":"a"},{"from":"begin","to":"b"},{"from":"begin","to":"c"},{"from":"begin","to":"d"},{"from":"begin","to":"e"}""";

        var events = await Stubs.RunAsync(Compile(Nodes, Edges, limit: 3));

        events.OfType<NodeStartedEvent>().Should().HaveCount(3);
        events.OfType<NodeFailedEvent>().Should().HaveCount(3).And.OnlyContain(failed => failed.Code == RunLimits.StepLimitCode && failed.NodeId != "begin");
        _log.Calls.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_run_resumed_from_a_checkpoint_on_another_replica__counts_the_starts_made_before_it()
    {
        var store = new InMemoryCheckpointStore();
        var run = RunId.New();
        var workspace = WorkspaceId.New();
        var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store));
        var halted = await RunUntilStartsAsync(environment, CompileForRun(limit: 100, run, workspace), run, starts: 3);

        // A workflow compiled anew, as another replica compiles it: its counter in memory starts empty.
        var past = await ResumeAsync(environment, CompileForRun(limit: 4, run, workspace), halted);
        var within = await ResumeAsync(environment, CompileForRun(limit: 5, run, workspace), halted);

        past.OfType<NodeStartedEvent>().Should().ContainSingle().Which.NodeId.Should().Be("z");
        past.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Should().Match<NodeFailedEvent>(failed => failed.NodeId == "z" && failed.Code == RunLimits.StepLimitCode);
        within.OfType<NodeStartedEvent>().Select(started => started.NodeId).Should().Equal("z", "z");
        within.OfType<NodeFailedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task A_workflow_restored_to_an_earlier_checkpoint__counts_from_that_checkpoints_starts()
    {
        var store = new InMemoryCheckpointStore();
        var run = RunId.New();
        var compiled = CompileForRun(limit: 5, run, WorkspaceId.New());
        var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store));
        var checkpoints = new List<(int Starts, CheckpointInfo Checkpoint)>();
        var starts = 0;
        await using (var streaming = await environment.RunStreamingAsync(compiled.Workflow, J.Of(new { query = "q" }), run.ToString(), TestContext.Current.CancellationToken))
        {
            await foreach (var workflowEvent in streaming.WatchStreamAsync(TestContext.Current.CancellationToken))
            {
                starts += workflowEvent is NodeStartedEvent ? 1 : 0;
                if (workflowEvent is SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } saved })
                {
                    checkpoints.Add((starts, saved));
                }
            }
        }

        // The same workflow, whose counter counted all five starts, goes back to where three had been made.
        var replayed = await ResumeAsync(environment, compiled, checkpoints.First(entry => entry.Starts == 3).Checkpoint);

        starts.Should().Be(5);
        replayed.OfType<NodeStartedEvent>().Select(started => started.NodeId).Should().Equal("z", "z");
        replayed.OfType<NodeFailedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task A_compiled_workflow_run_again__starts_counting_from_nothing()
    {
        var compiled = Compile(DiamondNodes, DiamondEdges, limit: 5);

        var first = await Stubs.RunAsync(compiled);
        var second = await Stubs.RunAsync(compiled);

        first.OfType<NodeStartedEvent>().Should().HaveCount(5);
        second.OfType<NodeStartedEvent>().Should().HaveCount(5);
        second.OfType<NodeFailedEvent>().Should().BeEmpty();
    }

    [Fact]
    public void The_counter__adds_the_starts_of_a_superstep_to_the_state__and_refuses_past_the_limit()
    {
        var counter = new RunStepCounter();

        counter.TryStart(0, 4).Should().Be(1, "a run that is starting");
        counter.TryStart(1, 4).Should().Be(2, "a new superstep: the state holds the first start");
        counter.TryStart(1, 4).Should().Be(3, "another start in the same superstep");
        counter.TryStart(1, 4).Should().Be(4);
        counter.TryStart(1, 4).Should().BeNull("the limit is reached");
        counter.TryStart(1, 4).Should().BeNull("a refused start is not counted, and the next is refused too");
        counter.TryStart(2, 4).Should().BeNull("the count holds starts the state does not, such as those of a superstep that failed");
        counter.Reset();
        counter.TryStart(2, 4).Should().Be(3, "after a restore the count begins again from the state");
        counter.TryStart(6, 10).Should().Be(7, "a state that holds more starts than the count is believed");
        counter.TryStart(0, 4).Should().Be(1, "a run of the same workflow that starts again");
        counter.TryStart(0, 0).Should().BeNull("a limit of none refuses every start");
    }

    [Fact]
    public void The_counter__knows_each_executor_once__and_refuses_a_negative_count()
    {
        var counter = new RunStepCounter();
        counter.Register("b:2");
        counter.Register("a:1");
        counter.Register("b:2");

        counter.Executors.Should().Equal("a:1", "b:2");
        counter.Invoking(steps => steps.TryStart(-1, 4)).Should().Throw<ArgumentOutOfRangeException>();
        counter.Invoking(steps => steps.Register(" ")).Should().Throw<ArgumentException>();
    }

    private static async Task<CheckpointInfo> RunUntilStartsAsync(IWorkflowExecutionEnvironment environment, CompiledWorkflow compiled, RunId run, int starts)
    {
        var seen = 0;
        await using var streaming = await environment.RunStreamingAsync(compiled.Workflow, J.Of(new { query = "q" }), run.ToString(), TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in streaming.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            seen += workflowEvent is NodeStartedEvent ? 1 : 0;
            if (workflowEvent is SuperStepCompletedEvent { CompletionInfo.Checkpoint: { } saved } && seen == starts)
            {
                return saved;
            }
        }

        throw new InvalidOperationException($"The run ended before it started {starts} nodes.");
    }

    private static async Task<List<WorkflowEvent>> ResumeAsync(IWorkflowExecutionEnvironment environment, CompiledWorkflow compiled, CheckpointInfo checkpoint)
    {
        var events = new List<WorkflowEvent>();
        await using var resumed = await environment.ResumeStreamingAsync(compiled.Workflow, checkpoint, TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in resumed.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
        }

        return events;
    }
}
