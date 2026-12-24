using System.Text;
using CsCheck;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Tests.Canvas;

[Trait("Category", "Unit")]
public sealed class CanvasCompilerRoutingTests
{
    private readonly StubLog _log = new();

    private CompiledWorkflow Compile(CanvasDocument document, NodeCatalog? catalog = null) =>
        new CanvasCompiler(catalog ?? Stubs.Catalog(_log)).Compile(document, WorkspaceId.New(), new EmptyServices());

    private static string Switch(string port) => $$$"""{"id":"begin","type":"begin"},{"id":"route","type":"switch","config":{"port":"{{{port}}}"}},{"id":"a","type":"message"},{"id":"b","type":"message"},{"id":"c","type":"message"}""";

    private const string SwitchEdges = """{"from":"begin","to":"route"},{"from":"route","port":"yes","to":"a"},{"from":"route","port":"no","to":"b"},{"from":"route","to":"c"}""";

    [Theory]
    [InlineData("yes", "a")]
    [InlineData("no", "b")]
    [InlineData("default", "c")]
    public async Task A_switch__activates_only_the_edges_of_the_port_it_chose(string port, string reached)
    {
        var events = await Stubs.RunAsync(Compile(Stubs.Agent(Switch(port), SwitchEdges)));

        _log.Calls.Should().Equal("begin", "route", reached);
        Stubs.Completed(events).Should().Contain($"route:{port}");
    }

    [Fact]
    public async Task Two_edges_from_one_port__fan_out()
    {
        var events = await Stubs.RunAsync(Compile(Stubs.Agent(Switch("yes"), """{"from":"begin","to":"route"},{"from":"route","port":"yes","to":"a"},{"from":"route","port":"yes","to":"b"},{"from":"route","port":"no","to":"c"}""")));

        _log.Calls.Should().BeEquivalentTo(["begin", "route", "a", "b"]);
        events.OfType<NodeStartedEvent>().Where(started => started.NodeId is "a" or "b").Select(started => started.Step).Should().Equal(3, 3);
    }

    [Fact]
    public async Task A_node_with_only_an_error_edge__does_not_take_it_when_it_succeeds()
    {
        var compiled = Compile(Stubs.Agent(
            """{"id":"begin","type":"begin"},{"id":"call","type":"message","config":{"onError":{"action":"branch"}}},{"id":"handler","type":"message"}""",
            """{"from":"begin","to":"call"},{"from":"call","port":"error","to":"handler"}"""));

        await Stubs.RunAsync(compiled);

        _log.Calls.Should().Equal("begin", "call");
    }

    [Fact]
    public async Task A_switch_whose_only_edges_leave_one_case__goes_nowhere_on_another()
    {
        await Stubs.RunAsync(Compile(Stubs.Agent("""{"id":"begin","type":"begin"},{"id":"route","type":"switch","config":{"port":"no"}},{"id":"a","type":"message"}""", """{"from":"begin","to":"route"},{"from":"route","port":"yes","to":"a"}""")));

        _log.Calls.Should().Equal("begin", "route");
    }

    [Fact]
    public void Compilation__is_deterministic()
    {
        var document = Stubs.Agent(Switch("yes"), SwitchEdges);

        var first = Compile(document);
        var second = Compile(document);

        first.Workflow.ToMermaidString().Should().Be(second.Workflow.ToMermaidString());
        first.NodeMap.Should().Equal(second.NodeMap);
        first.DefinitionHash.Should().Be(second.DefinitionHash);
        first.NodeMap["route"].Should().Be("switch:route");
    }

    [Fact]
    public async Task A_container__runs_its_body_inside_the_graph__and_continues_from_its_exit()
    {
        var catalog = Stubs.Catalog(_log, [new StubContainerCompiler("group")], more: [new StubNodeFactory("group", NodeCategory.Agent, _log)]);
        var compiled = Compile(
            Stubs.Agent(
                """{"id":"begin","type":"begin"},{"id":"g","type":"group","body":{"nodes":[{"id":"e","type":"message"},{"id":"f","type":"message"},{"id":"h","type":"message"}],"edges":[{"from":"e","to":"f"},{"from":"e","to":"h"}]}},{"id":"after","type":"message"}""",
                """{"from":"begin","to":"g"},{"from":"g","to":"after"}"""),
            catalog);

        await Stubs.RunAsync(compiled);

        _log.Calls.Take(3).Should().Equal("begin", "g", "e");
        _log.Calls.Skip(3).Take(2).Should().BeEquivalentTo(["f", "h"]);
        _log.Calls.Skip(5).Should().Equal("after", "after");
        compiled.NodeMap.Keys.Should().BeEquivalentTo(["begin", "g", "e", "f", "h", "after"]);
    }

    [Fact]
    public async Task Containers__nest()
    {
        var catalog = Stubs.Catalog(_log, [new StubContainerCompiler("group")], more: [new StubNodeFactory("group", NodeCategory.Agent, _log)]);
        var compiled = Compile(
            Stubs.Agent(
                """{"id":"begin","type":"begin"},{"id":"outer","type":"group","body":{"nodes":[{"id":"inner","type":"group","body":{"nodes":[{"id":"deep","type":"message"}],"edges":[]}}],"edges":[]}},{"id":"after","type":"message"}""",
                """{"from":"begin","to":"outer"},{"from":"outer","to":"after"}"""),
            catalog);

        var events = await Stubs.RunAsync(compiled);

        _log.Calls.Should().Equal("begin", "outer", "inner", "deep", "after");
        events.OfType<NodeStartedEvent>().Select(started => started.NodeId).Should().Equal("begin", "outer", "inner", "deep", "after");
    }

    [Fact]
    public async Task A_body_compiled_as_a_workflow_of_its_own__runs_from_its_input()
    {
        var container = new StubContainerCompiler("each", separate: true);
        var catalog = Stubs.Catalog(_log, [container], more: [new StubNodeFactory("each", NodeCategory.Agent, _log, bodyScope: VariableScopes.Item, bodyValues: [new NodeValue("item", NodeValueTypes.Object)])]);
        var compiled = Compile(
            Stubs.Agent(
                """{"id":"begin","type":"begin"},{"id":"each1","type":"each","body":{"nodes":[{"id":"first","type":"message","config":{"outputs":{"name":"{{item.name}}"}}},{"id":"second","type":"message"}],"edges":[{"from":"first","to":"second"}]}}""",
                """{"from":"begin","to":"each1"}"""),
            catalog);
        var body = container.Bodies["each1"];

        var events = await Stubs.RunForRunAsync(body, J.Of(new { item = 1 }));

        body.NodeMap.Keys.Should().BeEquivalentTo(["first", "second"]);
        body.DefinitionHash.Should().Be($"{compiled.DefinitionHash}:each1");
        Stubs.Completed(events).Should().Equal("first:default", "second:default");
        _log.Inputs["first"].GetProperty("outputs").GetProperty("name").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "the item scope is seeded by the iteration, which is not this stub");
    }

    [Fact]
    public void A_container_compiler_for_a_type_without_a_factory__or_twice__is_refused()
    {
        var orphan = () => Stubs.Catalog(_log, [new StubContainerCompiler("nothing")]);
        var twice = () => Stubs.Catalog(_log, [new StubContainerCompiler("group"), new StubContainerCompiler("group")], more: [new StubNodeFactory("group", NodeCategory.Agent, _log)]);

        orphan.Should().Throw<ArgumentException>().WithMessage("*nothing*");
        twice.Should().Throw<ArgumentException>().WithMessage("*group*");
    }
}

[Trait("Category", "Unit")]
public sealed class CompilerProperties
{
    // A random valid graph of stub nodes: each node after Begin has an edge from an earlier node, on the default port or
    // one of the switch's ports, so it is acyclic and every node is reachable.
    private static readonly Gen<(int Nodes, int[] Parents, int[] Ports, int[] Extra)> _graphs =
        Gen.Int[1, 40].SelectMany(count => Gen.Select(
            Gen.Int[0, 1000].Array[count],
            Gen.Int[0, 2].Array[count],
            Gen.Int[0, 1000].Array[count],
            (parents, ports, extra) => (count, parents, ports, extra)));

    // The step limits a run of a random graph is given: some below the paths of most graphs, some above.
    private static readonly Gen<int> _limits = Gen.Int[1, 600];

    // A node runs once for each activation that reaches it, so a node reached by several paths runs once per path. The step
    // limit counts every node the run starts (D-R1-29): a run of a graph whose paths are within the limit starts each node
    // once per path, with no failure, and a run of a graph with more paths starts exactly as many nodes as its limit and
    // fails with run.step_limit. Seed cIovQH0D9eE9 is a 40-node graph with 588 paths, which started 588 nodes under the
    // default limit of 500 while the limit bounded only the length of a path (D-R1-05, D-R1-29): it is a case of its own.
    [Fact]
    public void Random_valid_graphs__run_each_node_once_per_path__but_never_start_more_nodes_than_the_step_limit() =>
        _graphs.Select(_limits).Sample(pair => RunsWithinTheLimit(pair.Item1, pair.Item2), iter: 150);

    [Fact]
    public void Random_valid_graphs__under_the_default_step_limit__never_start_more_than_500_nodes() =>
        _graphs.Sample(graph => RunsWithinTheLimit(graph, RunLimits.DefaultMaximumSteps), iter: 60);

    [Fact]
    public void Graph_of_seed_cIovQH0D9eE9__stops_at_the_default_step_limit__not_at_its_588_paths() =>
        _graphs.Sample(graph => graph.Nodes == 40 && Paths(graph).Sum() == 588 && RunsWithinTheLimit(graph, RunLimits.DefaultMaximumSteps) && Started(graph, RunLimits.DefaultMaximumSteps) == 500, iter: 1, seed: "cIovQH0D9eE9");

    [Fact]
    public void Graph_of_seed_cIovQH0D9eE9__runs_its_588_paths__under_a_limit_above_them() =>
        _graphs.Sample(graph => RunsWithinTheLimit(graph, 588) && Started(graph, 588) == 588, iter: 1, seed: "cIovQH0D9eE9");

    private static bool RunsWithinTheLimit((int Nodes, int[] Parents, int[] Ports, int[] Extra) graph, int limit)
    {
        var events = Run(graph, limit);
        var started = events.OfType<NodeStartedEvent>().ToList();
        var failed = events.OfType<NodeFailedEvent>().ToList();
        var paths = Paths(graph);
        var total = paths.Sum();
        var runs = started.GroupBy(node => node.NodeId).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var shape = started.Count > 0 && started[0].NodeId == "begin"
            && started.All(node => node.Step <= graph.Nodes + 1)
            && Enumerable.Range(0, graph.Nodes + 1).All(index => runs.GetValueOrDefault(index == 0 ? "begin" : $"n{index}") <= paths[index]);
        return shape && (total <= limit
            ? failed.Count == 0 && Enumerable.Range(0, graph.Nodes + 1).All(index => runs.GetValueOrDefault(index == 0 ? "begin" : $"n{index}") == paths[index])
            : started.Count == limit && failed.Count > 0 && failed.All(failure => failure.Code == RunLimits.StepLimitCode));
    }

    private static int Started((int Nodes, int[] Parents, int[] Ports, int[] Extra) graph, int limit) => Run(graph, limit).OfType<NodeStartedEvent>().Count();

    private static List<WorkflowEvent> Run((int Nodes, int[] Parents, int[] Ports, int[] Extra) graph, int limit)
    {
        var compiled = new CanvasCompiler(Stubs.Catalog(new StubLog(), limits: new RunLimits(limit))).Compile(Build(graph), WorkspaceId.New(), new EmptyServices());
        return Stubs.RunAsync(compiled).GetAwaiter().GetResult();
    }

    // The paths from Begin to each node, Begin's own included: an edge is followed when its source continues on its port
    // (the default for a message node, the configured one for a switch).
    private static long[] Paths((int Nodes, int[] Parents, int[] Ports, int[] Extra) graph)
    {
        var ports = new[] { "yes", "no" };
        var paths = new long[graph.Nodes + 1];
        paths[0] = 1;
        long Along(int from) =>
            from == 0 || graph.Ports[from - 1] == 0 || PortOf(graph, from, ports) == ports[graph.Ports[from - 1] - 1] ? paths[from] : 0;
        for (var index = 1; index <= graph.Nodes; index++)
        {
            var parent = graph.Parents[index - 1] % index;
            var extra = graph.Extra[index - 1] % index;
            paths[index] = Along(parent) + (extra != parent ? Along(extra) : 0);
        }

        return paths;
    }

    private static CanvasDocument Build((int Nodes, int[] Parents, int[] Ports, int[] Extra) graph)
    {
        var nodes = new StringBuilder("""{"id":"begin","type":"begin"}""");
        var edges = new StringBuilder();
        var ports = new[] { "yes", "no" };
        for (var index = 1; index <= graph.Nodes; index++)
        {
            var isSwitch = graph.Ports[index - 1] > 0;
            nodes.Append(isSwitch
                ? $$$""",{"id":"n{{{index}}}","type":"switch","config":{"port":"{{{ports[graph.Ports[index - 1] - 1]}}}"}}"""
                : $$""",{"id":"n{{index}}","type":"message"}""");
            var parent = graph.Parents[index - 1] % index;
            var parentId = parent == 0 ? "begin" : $"n{parent}";
            Append(edges, parentId, $"n{index}", PortOf(graph, parent, ports));
            var extra = graph.Extra[index - 1] % index;
            if (extra != parent)
            {
                Append(edges, extra == 0 ? "begin" : $"n{extra}", $"n{index}", PortOf(graph, extra, ports));
            }
        }

        return Stubs.Agent(nodes.ToString(), edges.ToString());
    }

    private static string? PortOf((int Nodes, int[] Parents, int[] Ports, int[] Extra) graph, int node, string[] ports) =>
        node == 0 || graph.Ports[node - 1] == 0 ? null : ports[(node + graph.Extra[node - 1]) % 2];

    private static void Append(StringBuilder edges, string from, string to, string? port)
    {
        if (edges.Length > 0)
        {
            edges.Append(',');
        }

        edges.Append(port is null ? $$"""{"from":"{{from}}","to":"{{to}}"}""" : $$"""{"from":"{{from}}","port":"{{port}}","to":"{{to}}"}""");
    }
}
