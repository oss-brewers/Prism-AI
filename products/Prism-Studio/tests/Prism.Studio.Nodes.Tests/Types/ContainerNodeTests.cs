using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using static Prism.Studio.Nodes.Tests.NodesHarness;

namespace Prism.Studio.Nodes.Tests;

/// <summary>Loop (FR-AGT-018), in lockstep (WP-6.7).</summary>
[Trait("Category", "Unit")]
public sealed class LoopNodeTests
{
    private static object Counter(object? until = null, int maxCount = 10) => Container(
        "rounds",
        "loop",
        until is null
            ? new { variables = new object[] { new { name = "n", type = "number", value = 0 }, new { name = "log", type = "array" } }, maxCount }
            : new { variables = new object[] { new { name = "n", type = "number", value = 0 }, new { name = "log", type = "array" } }, maxCount, until },
        [Node("add", "variable-assigner", new { assignments = new object[] { new { variable = "loop.n", operation = "add", value = 1 }, new { variable = "loop.log", operation = "append", value = "{{loop.index}}" } } })],
        []);

    private static string LoopCanvas(object loop) => Flow(
        [Begin(), loop, Node("say", "message", new { text = "{{rounds.n}} after {{rounds.count}}" })],
        [Edge("begin", "rounds"), Edge("rounds", "say")]);

    private static object Until(string op, object right) => new { left = "{{loop.n}}", @operator = op == "greater_than_or_equal" ? "gte" : op, right };

    [Fact]
    public async Task The_loop_exits_when_its_condition_is_met__and_writes_its_variables_and_count()
    {
        var run = await RunAsync(LoopCanvas(Counter(Until("greater_than_or_equal", 3))));

        run.Failures.Should().BeEmpty();
        run.Content.Should().Be("3 after 3");
        run.Events.OfType<NodeCompletedEvent>().Count(completed => completed.NodeId == "add").Should().Be(3);
        run.Completed.Should().Contain("rounds:loop:body").And.EndWith("say:default");
    }

    [Fact]
    public async Task The_loop_stops_at_its_maximum_count__when_its_condition_never_holds()
    {
        var run = await RunAsync(LoopCanvas(Counter(Until("less_than", 0), maxCount: 4)));
        var without = await RunAsync(LoopCanvas(Counter(maxCount: 2)));

        run.Content.Should().Be("4 after 4");
        without.Content.Should().Be("2 after 2");
    }

    [Fact]
    public async Task Loop_variables__carry_from_round_to_round__and_index_counts_the_rounds()
    {
        var run = await RunAsync(Flow(
            [Begin(), Counter(maxCount: 3), Node("log", "variable-aggregator", new { sources = new[] { "{{rounds.log}}" } })],
            [Edge("begin", "rounds"), Edge("rounds", "log")]));

        run.Outputs("log").GetProperty("value").EnumerateArray().Select(item => item.GetInt32()).Should().Equal(0, 1, 2);
    }

    [Fact]
    public async Task A_loop_inside_a_loop__runs_its_rounds_in_each_round_of_the_outer()
    {
        var inner = Container("inner", "loop", new { maxCount = 2 }, [Node("tick", "text", new { operation = "merge", text = "{{loop.index}}" })], []);
        var outer = Container("outer", "loop", new { maxCount = 3 }, [inner], []);

        var run = await RunAsync(Flow([Begin(), outer, Node("say", "message", new { text = "{{outer.count}}" })], [Edge("begin", "outer"), Edge("outer", "say")]));

        run.Failures.Should().BeEmpty();
        run.Events.OfType<NodeCompletedEvent>().Count(completed => completed.NodeId == "tick").Should().Be(6);
        run.Content.Should().Be("3");
    }

}

/// <summary>Parallel (FR-AGT-019), in lockstep (WP-6.7).</summary>
[Trait("Category", "Unit")]
public sealed class ParallelNodeTests
{
    private static string ParallelCanvas(object config, object[] nodes, object[] edges, bool branches = false, string say = "{{both.left}}+{{both.right}}") => Flow(
        branches
            ? [Begin(), Container("both", "parallel", config, nodes, edges), Node("say", "message", new { text = say }), Node("fallback", "message", new { text = "a branch failed" })]
            : [Begin(), Container("both", "parallel", config, nodes, edges), Node("say", "message", new { text = say })],
        branches ? [Edge("begin", "both"), Edge("both", "say"), Edge("both", "fallback", "error")] : [Edge("begin", "both"), Edge("both", "say")],
        new { conversation = new[] { new { key = "total", type = "number" } } });

    private static readonly object[] _named = [new { name = "left", value = "{{l2.text}}" }, new { name = "right", value = "{{r1.text}}" }];

    private static readonly object _outputs = new { outputs = _named };

    [Fact]
    public async Task All_branches_run__and_the_join_waits_for_the_longest_before_going_on()
    {
        var run = await RunAsync(ParallelCanvas(
            _outputs,
            [Node("l1", "text", new { operation = "merge", text = "a" }), Node("l2", "text", new { operation = "merge", text = "{{l1.text}}b" }), Node("r1", "text", new { operation = "merge", text = "c" })],
            [Edge("l1", "l2")]));

        run.Failures.Should().BeEmpty();
        run.Content.Should().Be("ab+c");
        var order = run.Completed.ToList();
        order.IndexOf("say:default").Should().BeGreaterThan(order.IndexOf("l2:default")).And.BeGreaterThan(order.IndexOf("r1:default"));
        order.Count(item => item == "say:default").Should().Be(1);
    }

    [Fact]
    public async Task A_branch_that_ends_on_its_error_port__fails_the_run__or_takes_the_Parallels_error_port__as_its_policy_says()
    {
        // The assigner adds text to a number, which it refuses when it runs; its own policy ends its branch on its error port.
        object[] nodes = [Node("l2", "text", new { operation = "merge", text = "fine" }), Node("bad", "variable-assigner", new { assignments = new[] { new { variable = "conv.total", operation = "add", value = "x" } }, onError = new { action = "branch" } })];
        object[] edges = [];

        var failing = await RunAsync(ParallelCanvas(new { outputs = new[] { _named[0] } }, nodes, edges, say: "{{both.left}}"));
        var branching = await RunAsync(ParallelCanvas(new { outputs = new[] { _named[0] }, onError = new { action = "branch" } }, nodes, edges, branches: true, say: "{{both.left}}"));

        failing.Failures.Should().Contain(failure => failure.StartsWith(ParallelNodeFactory.BranchFailedCode, StringComparison.Ordinal));
        branching.Content.Should().Be("a branch failed");
        branching.Completed.Should().NotContain("say:default");
    }

}
