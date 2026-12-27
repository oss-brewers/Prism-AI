namespace Prism.Studio.Canvas.References;

/// <summary>A graph of node ids with its edges both ways: a document's graph or a body, edges to unknown nodes left out.</summary>
public sealed class FlowGraph
{
    private static readonly IReadOnlyList<string> None = [];

    private readonly Dictionary<string, List<string>> _successors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _predecessors = new(StringComparer.Ordinal);

    private FlowGraph(IReadOnlyList<string> nodes)
    {
        Nodes = nodes;
        foreach (var node in nodes)
        {
            _successors.TryAdd(node, []);
            _predecessors.TryAdd(node, []);
        }
    }

    /// <summary>The nodes, in document order.</summary>
    public IReadOnlyList<string> Nodes { get; }

    /// <summary>The graph of a document's graph or a body. Edges by a container's own port (with a colon) are left out.</summary>
    public static FlowGraph Of(CanvasGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var result = new FlowGraph([.. graph.Nodes.Select(n => n.Id)]);
        foreach (var edge in graph.Edges.Where(e => !CanvasEdge.IsContainerPort(e.Port)))
        {
            result.Add(edge.From, edge.To);
        }

        return result;
    }

    /// <summary>A graph of ids and edges, for tests and tools.</summary>
    public static FlowGraph Of(IReadOnlyList<string> nodes, IEnumerable<(string From, string To)> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);
        var result = new FlowGraph(nodes);
        foreach (var (from, to) in edges)
        {
            result.Add(from, to);
        }

        return result;
    }

    /// <summary>The nodes an edge leaves a node for.</summary>
    public IReadOnlyList<string> Successors(string node) => _successors.TryGetValue(node, out var s) ? s : None;

    /// <summary>The nodes an edge enters a node from.</summary>
    public IReadOnlyList<string> Predecessors(string node) => _predecessors.TryGetValue(node, out var p) ? p : None;

    /// <summary>Whether the graph has a node.</summary>
    public bool Contains(string node) => _successors.ContainsKey(node);

    /// <summary>The nodes no edge enters, in document order: a graph's possible entries.</summary>
    public IReadOnlyList<string> Sources => [.. Nodes.Where(n => Predecessors(n).Count == 0)];

    /// <summary>Every node reachable from a start, the start included.</summary>
    public IReadOnlySet<string> ReachableFrom(string start)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!Contains(start))
        {
            return seen;
        }

        var stack = new Stack<string>([start]);
        while (stack.TryPop(out var node))
        {
            if (seen.Add(node))
            {
                foreach (var next in Successors(node))
                {
                    stack.Push(next);
                }
            }
        }

        return seen;
    }

    /// <summary>The graph without the edges that close a cycle on a depth-first walk from the entry: a loop body with its back edge removed
    /// (L03, section 2.3).</summary>
    public FlowGraph WithoutBackEdges(string entry)
    {
        var back = new HashSet<(string, string)>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1 on the path, 2 done
        void Visit(string node)
        {
            state[node] = 1;
            foreach (var next in Successors(node))
            {
                if (state.GetValueOrDefault(next) == 1)
                {
                    back.Add((node, next));
                }
                else if (!state.ContainsKey(next))
                {
                    Visit(next);
                }
            }

            state[node] = 2;
        }

        if (Contains(entry))
        {
            Visit(entry);
        }

        return Of(Nodes, Nodes.SelectMany(from => Successors(from).Select(to => (from, to))).Where(e => !back.Contains(e)));
    }

    private void Add(string from, string to)
    {
        if (_successors.TryGetValue(from, out var successors) && _predecessors.TryGetValue(to, out var predecessors))
        {
            successors.Add(to);
            predecessors.Add(from);
        }
    }
}

/// <summary>The dominators of a graph from its entry (T5.4): which nodes have completed on every path to a node.</summary>
public sealed class DominatorTree
{
    private readonly Dictionary<string, string> _idom;

    internal DominatorTree(string entry, Dictionary<string, string> idom)
    {
        Entry = entry;
        _idom = idom;
    }

    /// <summary>The entry.</summary>
    public string Entry { get; }

    /// <summary>Whether a node is reachable from the entry.</summary>
    public bool Reaches(string node) => _idom.ContainsKey(node);

    /// <summary>The immediate dominator of a node; the entry's is itself; null for a node the entry does not reach.</summary>
    public string? ImmediateDominator(string node) => _idom.GetValueOrDefault(node);

    /// <summary>Whether <paramref name="m"/> dominates <paramref name="n"/>: every path from the entry to n passes m. A node dominates itself.</summary>
    public bool Dominates(string m, string n)
    {
        if (!_idom.ContainsKey(n))
        {
            return false;
        }

        for (var at = n; ; at = _idom[at])
        {
            if (at == m)
            {
                return true;
            }

            if (_idom[at] == at)
            {
                return false;
            }
        }
    }
}

/// <summary>Dominators by Cooper, Harvey and Kennedy's iterative algorithm over the reverse post-order of a graph from its entry (L03, section
/// 2.3).</summary>
public static class Dominators
{
    /// <summary>The dominator tree of a graph from an entry.</summary>
    public static DominatorTree Of(FlowGraph graph, string entry)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(entry);
        var order = new List<string>();
        if (graph.Contains(entry))
        {
            PostOrder(graph, entry, order);
        }

        var postIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < order.Count; i++)
        {
            postIndex[order[i]] = i;
        }

        var idom = new Dictionary<string, string>(StringComparer.Ordinal);
        if (order.Count == 0)
        {
            return new DominatorTree(entry, idom);
        }

        idom[entry] = entry;
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var i = order.Count - 1; i >= 0; i--)
            {
                var node = order[i];
                if (node == entry)
                {
                    continue;
                }

                string? candidate = null;
                foreach (var predecessor in graph.Predecessors(node).Where(idom.ContainsKey))
                {
                    candidate = candidate is null ? predecessor : Intersect(predecessor, candidate, idom, postIndex);
                }

                if (candidate is not null && (!idom.TryGetValue(node, out var current) || current != candidate))
                {
                    idom[node] = candidate;
                    changed = true;
                }
            }
        }

        return new DominatorTree(entry, idom);
    }

    private static string Intersect(string a, string b, Dictionary<string, string> idom, Dictionary<string, int> postIndex)
    {
        while (a != b)
        {
            while (postIndex[a] < postIndex[b])
            {
                a = idom[a];
            }

            while (postIndex[b] < postIndex[a])
            {
                b = idom[b];
            }
        }

        return a;
    }

    // Iterative, so that a graph of a thousand nodes in a chain does not run out of stack.
    private static void PostOrder(FlowGraph graph, string entry, List<string> order)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { entry };
        var stack = new Stack<(string Node, int Next)>();
        stack.Push((entry, 0));
        while (stack.TryPop(out var frame))
        {
            var successors = graph.Successors(frame.Node);
            if (frame.Next < successors.Count)
            {
                stack.Push((frame.Node, frame.Next + 1));
                var next = successors[frame.Next];
                if (seen.Add(next))
                {
                    stack.Push((next, 0));
                }
            }
            else
            {
                order.Add(frame.Node);
            }
        }
    }
}
