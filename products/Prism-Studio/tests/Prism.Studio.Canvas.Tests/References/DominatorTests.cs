using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>Dominators by Cooper, Harvey and Kennedy's algorithm (T5.4): tables of graphs, among them diamonds, nested branches and loops.</summary>
public sealed class DominatorTests
{
    private static FlowGraph Graph(string edges)
    {
        var pairs = edges.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('>')).Select(p => (p[0], p[1])).ToList();
        var nodes = pairs.SelectMany(p => new[] { p.Item1, p.Item2 }).Distinct().ToList();
        return FlowGraph.Of(nodes, pairs);
    }

    public static TheoryData<string, string, string> Idoms => new()
    {
        // edges, node, its immediate dominator
        { "a>b b>c", "c", "b" },
        { "a>b a>c b>d c>d", "d", "a" },                      // a diamond
        { "a>b a>c b>d c>d d>e", "e", "d" },
        { "a>b b>c b>d c>e d>e e>f a>f", "f", "a" },          // a diamond inside a diamond
        { "a>b b>c c>b c>d", "d", "c" },                      // a loop
        { "a>b b>c c>d d>b b>e", "e", "b" },                  // a loop with its exit at the head
        { "a>b a>c b>d c>e d>f e>f f>g b>g", "g", "a" },
        { "a>b b>c b>d d>c", "c", "b" },
    };

    [Theory]
    [MemberData(nameof(Idoms))]
    public void Each_node_has_its_immediate_dominator(string edges, string node, string idom)
    {
        var tree = Dominators.Of(Graph(edges), "a");

        tree.ImmediateDominator(node).Should().Be(idom);
        tree.Dominates(idom, node).Should().BeTrue();
        tree.Dominates("a", node).Should().BeTrue("the entry dominates every node it reaches");
        tree.Dominates(node, node).Should().BeTrue("a node dominates itself");
    }

    [Fact]
    public void In_a_diamond_neither_branch_dominates_the_join()
    {
        var tree = Dominators.Of(Graph("a>b a>c b>d c>d"), "a");

        tree.Dominates("b", "d").Should().BeFalse();
        tree.Dominates("c", "d").Should().BeFalse();
        tree.Dominates("d", "b").Should().BeFalse();
        tree.ImmediateDominator("a").Should().Be("a");
        tree.Entry.Should().Be("a");
    }

    [Fact]
    public void A_node_the_entry_does_not_reach_is_dominated_by_nothing()
    {
        var graph = FlowGraph.Of(["a", "b", "x"], [("a", "b"), ("x", "b")]);
        var tree = Dominators.Of(graph, "a");

        tree.Reaches("x").Should().BeFalse();
        tree.ImmediateDominator("x").Should().BeNull();
        tree.Dominates("a", "x").Should().BeFalse();
        tree.ImmediateDominator("b").Should().Be("a", "an edge from an unreached node is not a path from the entry");
    }

    [Fact]
    public void An_entry_the_graph_lacks_gives_an_empty_tree()
    {
        var tree = Dominators.Of(Graph("a>b"), "z");

        tree.Reaches("a").Should().BeFalse();
        tree.Dominates("a", "b").Should().BeFalse();
    }

    [Fact]
    public void A_chain_of_a_thousand_nodes_does_not_exhaust_the_stack()
    {
        var nodes = Enumerable.Range(0, 1000).Select(i => $"n{i}").ToList();
        var graph = FlowGraph.Of(nodes, nodes.Zip(nodes.Skip(1)));

        var tree = Dominators.Of(graph, "n0");

        tree.ImmediateDominator("n999").Should().Be("n998");
        tree.Dominates("n0", "n999").Should().BeTrue();
    }

    [Fact]
    public void Without_back_edges_a_loop_is_a_chain()
    {
        var graph = Graph("a>b b>c c>a c>d");

        var acyclic = graph.WithoutBackEdges("a");

        acyclic.Successors("c").Should().Equal("d");
        acyclic.Predecessors("a").Should().BeEmpty();
        graph.Successors("c").Should().Equal("a", "d");
        acyclic.ReachableFrom("a").Should().BeEquivalentTo(["a", "b", "c", "d"]);
    }

    [Fact]
    public void A_documents_graph_leaves_out_edges_to_unknown_nodes_and_a_containers_own_ports()
    {
        var canvas = new CanvasGraph(
            [new CanvasNode("a", "t"), new CanvasNode("b", "t")],
            [new CanvasEdge("a", "b"), new CanvasEdge("a", "ghost"), new CanvasEdge("b", "a") { Port = "loop:next" }]);

        var graph = FlowGraph.Of(canvas);

        graph.Successors("a").Should().Equal("b");
        graph.Successors("b").Should().BeEmpty();
        graph.Sources.Should().Equal("a");
        graph.Successors("ghost").Should().BeEmpty();
        graph.ReachableFrom("ghost").Should().BeEmpty();
    }
}
