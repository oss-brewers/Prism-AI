using System.Diagnostics;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes.Tests;

/// <summary>T7.1: the executor base's limits from the plan (L05, sections 5 and 9): a deadline and a cost budget, each with its reason; and a
/// node that is cancelled returns within 2 seconds. The step and token limits, the error policy and the retries are the moved tests'.</summary>
[Trait("Category", "Unit")]
public sealed class ExecutorBaseTests
{
    private readonly StubLog _log = new();

    private const string Chain = """{"id":"begin","type":"begin"},{"id":"a","type":"message","config":{CONFIG_A}},{"id":"b","type":"message","config":{CONFIG_B}}""";

    private const string ChainEdges = """{"from":"begin","to":"a"},{"from":"a","to":"b"}""";

    private CompiledWorkflow Compile(string a, string b, RunLimits limits, TimeProvider? time = null) =>
        new CanvasCompiler(Stubs.Catalog(_log, time, limits)).Compile(
            Stubs.Agent(Chain.Replace("{CONFIG_A}", a, StringComparison.Ordinal).Replace("{CONFIG_B}", b, StringComparison.Ordinal), ChainEdges), NodesHarness.Acme, EmptyServices.Instance);

    [Fact]
    public async Task A_node_that_starts_after_the_run_s_deadline_fails_the_run_with_the_time_limit()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2027-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var compiled = Compile("""{"advance":120000}""", "{}", new RunLimits { Deadline = time.GetUtcNow().AddMinutes(1) }, time);

        var events = await Stubs.RunAsync(compiled);

        events.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Code.Should().Be(RunLimits.TimeLimitCode);
        _log.Calls.Should().Equal("begin", "a");
    }

    [Fact]
    public async Task A_run_that_spends_past_its_budget_fails_with_the_cost_limit_and_one_at_its_budget_starts_no_further_node()
    {
        var over = await Stubs.RunAsync(Compile("""{"cost":0.6}""", """{"cost":0.6}""", new RunLimits { MaximumCost = 1.0m }));

        over.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Code.Should().Be(RunLimits.CostLimitCode);

        var log = new StubLog();
        var spent = await Stubs.RunAsync(new CanvasCompiler(Stubs.Catalog(log, limits: new RunLimits { MaximumCost = 1.0m })).Compile(
            Stubs.Agent(Chain.Replace("{CONFIG_A}", """{"cost":1.0}""", StringComparison.Ordinal).Replace("{CONFIG_B}", "{}", StringComparison.Ordinal), ChainEdges),
            NodesHarness.Acme, EmptyServices.Instance));
        spent.OfType<NodeFailedEvent>().Should().ContainSingle().Which.Code.Should().Be(RunLimits.CostLimitCode);
        log.Calls.Should().Equal("begin", "a");
    }

    [Fact]
    public async Task A_run_within_its_limits_completes_every_node()
    {
        var events = await Stubs.RunAsync(Compile("""{"cost":0.2}""", """{"cost":0.2}""", new RunLimits { MaximumCost = 1.0m, Deadline = DateTimeOffset.UtcNow.AddHours(1) }));

        events.OfType<NodeFailedEvent>().Should().BeEmpty();
        Stubs.Completed(events).Should().Equal("begin:default", "a:default", "b:default");
    }

    [Fact]
    public async Task A_node_whose_run_is_cancelled_returns_within_two_seconds()
    {
        var compiled = Compile("""{"wait":60000}""", "{}", new RunLimits());
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, CompiledWorkflow.Start, cancellationToken: cancel.Token);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));

        var events = new List<WorkflowEvent>();
        try
        {
            await foreach (var workflowEvent in run.WatchStreamAsync(cancel.Token))
            {
                events.Add(workflowEvent);
            }
        }
        catch (OperationCanceledException)
        {
            // The stream may end by throwing, or quietly: either way it returns.
        }

        events.OfType<NodeCompletedEvent>().Select(e => e.NodeId).Should().NotContain("a", "the waiting node did not finish");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }
}
