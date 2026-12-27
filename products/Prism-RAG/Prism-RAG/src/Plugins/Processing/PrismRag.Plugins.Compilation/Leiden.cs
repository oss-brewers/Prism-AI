namespace PrismRag.Plugins.Compilation;

/// <summary>A weighted, undirected edge between two nodes of a graph, by their keys.</summary>
/// <param name="From">One end.</param>
/// <param name="To">The other end.</param>
/// <param name="Weight">Its weight, more than zero.</param>
public sealed record WeightedEdge(string From, string To, double Weight);

/// <summary>A community of one level of the hierarchy.</summary>
/// <param name="Level">Its level, 0 the finest.</param>
/// <param name="Members">The keys of the nodes of the graph it holds, in ordinal order.</param>
/// <param name="Children">At a level above 0, the indexes of the communities of the level below that it joins; empty at level 0.</param>
public sealed record DetectedCommunity(int Level, IReadOnlyList<string> Members, IReadOnlyList<int> Children);

/// <summary>
/// Community detection by the Leiden method (L07, section 3.4), written for the plugin so that it brings no dependency:
/// local moving of nodes by modularity gain, a refinement that splits every community into its connected parts (so that no
/// community is disconnected, the guarantee Leiden adds to Louvain), communities smaller than the least size merged into the
/// neighbour they are most joined to, then aggregation into a graph of communities for the next level. The order nodes are
/// visited in comes from a hash of the seed and each key, and ties go to the lower community, so that a fixed seed and a
/// fixed graph give the same partition on every run.
/// </summary>
public static class Leiden
{
    private const int MaximumPasses = 50;

    private const double Tolerance = 1e-12;

    /// <summary>The hierarchy of communities of a graph, level 0 the finest, up to the levels asked for.</summary>
    /// <param name="nodes">The nodes' keys; a node no edge names is a community of its own.</param>
    /// <param name="edges">The edges; the weights of edges between the same two nodes add up, and an edge to a node not given is left out.</param>
    /// <param name="seed">The seed of the visiting order.</param>
    /// <param name="levels">The most levels, from 1.</param>
    /// <param name="minSize">A community of fewer members is merged into the neighbour it is most joined to, when it has one.</param>
    /// <param name="resolution">The resolution of the modularity; above 1 gives smaller communities.</param>
    /// <param name="level0">
    /// The communities of level 0 when they are given rather than found, as an incremental run gives them (each node in one);
    /// the levels above are found from them. A node in none is a community of its own.
    /// </param>
    /// <returns>The communities of each level; a level stops the hierarchy when it joins nothing more.</returns>
    public static IReadOnlyList<IReadOnlyList<DetectedCommunity>> Detect(IEnumerable<string> nodes, IEnumerable<WeightedEdge> edges, ulong seed, int levels = 3, int minSize = 3, double resolution = 1.0, IReadOnlyList<IReadOnlyList<string>>? level0 = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);
        var keys = nodes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var index = keys.Select((key, position) => (key, position)).ToDictionary(entry => entry.key, entry => entry.position, StringComparer.Ordinal);
        var graph = new Graph(keys.Count);
        foreach (var edge in edges)
        {
            if (edge.Weight > 0 && index.TryGetValue(edge.From, out var from) && index.TryGetValue(edge.To, out var to))
            {
                graph.Add(from, to, edge.Weight);
            }
        }

        // The members of each node of the current graph, as indexes into the keys.
        List<List<int>> members = [.. keys.Select((_, position) => new List<int> { position })];
        var order = keys.Select((key, position) => (Position: position, Rank: Hash(seed, key))).OrderBy(entry => entry.Rank).ThenBy(entry => entry.Position).Select(entry => entry.Position).ToList();
        var hierarchy = new List<IReadOnlyList<DetectedCommunity>>();
        for (var level = 0; level < Math.Max(1, levels); level++)
        {
            var assignment = level == 0 && level0 is not null ? Given(level0, index, keys.Count) : Move(graph, order, resolution);
            if (level > 0 || level0 is null)
            {
                assignment = Refine(graph, assignment);
                assignment = MergeSmall(graph, assignment, members, minSize);
            }

            var groups = Groups(assignment);
            if (level > 0 && groups.Count == graph.Count)
            {
                break;
            }

            var communities = groups.Select(group => new DetectedCommunity(
                level,
                [.. group.SelectMany(node => members[node]).Select(position => keys[position]).Order(StringComparer.Ordinal)],
                level == 0 ? [] : [.. group])).ToList();

            // Communities are listed by their first member, so that their indexes do not depend on the visiting order.
            var sorted = communities.Select((community, position) => (Community: community, Group: groups[position]))
                .OrderBy(entry => entry.Community.Members[0], StringComparer.Ordinal).ToList();
            hierarchy.Add([.. sorted.Select(entry => entry.Community)]);
            if (groups.Count == 1)
            {
                break;
            }

            // The next level's graph: one node for each community, in the order listed.
            var next = new Graph(sorted.Count);
            var nodeOf = new int[graph.Count];
            for (var position = 0; position < sorted.Count; position++)
            {
                foreach (var node in sorted[position].Group)
                {
                    nodeOf[node] = position;
                }
            }

            foreach (var (from, to, weight) in graph.Edges())
            {
                next.Add(nodeOf[from], nodeOf[to], weight);
            }

            members = [.. sorted.Select(entry => entry.Group.SelectMany(node => members[node]).ToList())];
            var rank = order.Select((node, position) => (node, position)).ToDictionary(entry => entry.node, entry => entry.position);
            order = [.. Enumerable.Range(0, sorted.Count).OrderBy(position => sorted[position].Group.Min(node => rank[node]))];
            graph = next;
        }

        return hierarchy;
    }

    /// <summary>The modularity of an assignment of the nodes to communities, for the tests.</summary>
    /// <param name="nodes">The nodes' keys.</param>
    /// <param name="edges">The edges.</param>
    /// <param name="communities">The communities, each a set of keys.</param>
    /// <returns>The modularity, from -0.5 to 1.</returns>
    public static double Modularity(IEnumerable<string> nodes, IEnumerable<WeightedEdge> edges, IEnumerable<IReadOnlyCollection<string>> communities)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(communities);
        var keys = nodes.Distinct(StringComparer.Ordinal).ToList();
        var index = keys.Select((key, position) => (key, position)).ToDictionary(entry => entry.key, entry => entry.position, StringComparer.Ordinal);
        var graph = new Graph(keys.Count);
        foreach (var edge in edges.Where(edge => index.ContainsKey(edge.From) && index.ContainsKey(edge.To)))
        {
            graph.Add(index[edge.From], index[edge.To], edge.Weight);
        }

        var assignment = new int[keys.Count];
        var number = 0;
        foreach (var community in communities)
        {
            foreach (var key in community)
            {
                assignment[index[key]] = number;
            }

            number++;
        }

        return graph.Modularity(assignment, 1.0);
    }

    // Local moving: each node, in order, goes to the neighbouring community of the greatest modularity gain, until none moves.
    private static int[] Move(Graph graph, List<int> order, double resolution)
    {
        var assignment = Enumerable.Range(0, graph.Count).ToArray();
        var total = new double[graph.Count];
        for (var node = 0; node < graph.Count; node++)
        {
            total[node] = graph.Degree(node);
        }

        var twiceWeight = graph.TwiceWeight;
        if (twiceWeight <= 0)
        {
            return assignment;
        }

        for (var pass = 0; pass < MaximumPasses; pass++)
        {
            var moved = false;
            foreach (var node in order)
            {
                var own = assignment[node];
                var degree = graph.Degree(node);
                var links = new SortedDictionary<int, double>();
                foreach (var (neighbour, weight) in graph.Neighbours(node))
                {
                    if (neighbour != node)
                    {
                        links[assignment[neighbour]] = links.GetValueOrDefault(assignment[neighbour]) + weight;
                    }
                }

                total[own] -= degree;
                var best = own;
                var bestGain = links.GetValueOrDefault(own) - (resolution * total[own] * degree / twiceWeight);
                foreach (var (community, weight) in links)
                {
                    var gain = weight - (resolution * total[community] * degree / twiceWeight);
                    if (gain > bestGain + Tolerance)
                    {
                        best = community;
                        bestGain = gain;
                    }
                }

                total[best] += degree;
                if (best != own)
                {
                    assignment[node] = best;
                    moved = true;
                }
            }

            if (!moved)
            {
                break;
            }
        }

        return assignment;
    }

    // Refinement: a community that is not connected becomes one community for each connected part.
    private static int[] Refine(Graph graph, int[] assignment)
    {
        var refined = Enumerable.Repeat(-1, graph.Count).ToArray();
        var next = 0;
        for (var start = 0; start < graph.Count; start++)
        {
            if (refined[start] >= 0)
            {
                continue;
            }

            var queue = new Queue<int>([start]);
            refined[start] = next;
            while (queue.TryDequeue(out var node))
            {
                foreach (var (neighbour, _) in graph.Neighbours(node))
                {
                    if (refined[neighbour] < 0 && assignment[neighbour] == assignment[start])
                    {
                        refined[neighbour] = next;
                        queue.Enqueue(neighbour);
                    }
                }
            }

            next++;
        }

        return refined;
    }

    // A community of fewer members than the least size joins the neighbouring community it has the most weight to.
    private static int[] MergeSmall(Graph graph, int[] assignment, List<List<int>> members, int minSize)
    {
        var sizes = new Dictionary<int, int>();
        for (var node = 0; node < graph.Count; node++)
        {
            sizes[assignment[node]] = sizes.GetValueOrDefault(assignment[node]) + members[node].Count;
        }

        foreach (var small in sizes.Where(entry => entry.Value < minSize).OrderBy(entry => entry.Value).ThenBy(entry => entry.Key).Select(entry => entry.Key).ToList())
        {
            if (sizes.GetValueOrDefault(small) is var size && (size == 0 || size >= minSize))
            {
                continue;
            }

            var links = new SortedDictionary<int, double>();
            for (var node = 0; node < graph.Count; node++)
            {
                if (assignment[node] != small)
                {
                    continue;
                }

                foreach (var (neighbour, weight) in graph.Neighbours(node))
                {
                    if (assignment[neighbour] != small)
                    {
                        links[assignment[neighbour]] = links.GetValueOrDefault(assignment[neighbour]) + weight;
                    }
                }
            }

            if (links.Count == 0)
            {
                continue;
            }

            var target = links.MaxBy(entry => entry.Value).Key;
            for (var node = 0; node < graph.Count; node++)
            {
                if (assignment[node] == small)
                {
                    assignment[node] = target;
                }
            }

            sizes[target] += size;
            sizes[small] = 0;
        }

        return assignment;
    }

    // The assignment of given communities; a node in none, or a key not among the nodes, is left to itself.
    private static int[] Given(IReadOnlyList<IReadOnlyList<string>> communities, Dictionary<string, int> index, int count)
    {
        var assignment = Enumerable.Repeat(-1, count).ToArray();
        var number = 0;
        foreach (var community in communities)
        {
            foreach (var key in community)
            {
                if (index.TryGetValue(key, out var node) && assignment[node] < 0)
                {
                    assignment[node] = number;
                }
            }

            number++;
        }

        for (var node = 0; node < count; node++)
        {
            if (assignment[node] < 0)
            {
                assignment[node] = number++;
            }
        }

        return assignment;
    }

    private static List<List<int>> Groups(int[] assignment) =>
        [.. assignment.Select((community, node) => (community, node)).GroupBy(entry => entry.community).Select(group => group.Select(entry => entry.node).ToList())];

    // FNV-1a over the seed and the key: a stable rank, the same on every platform and run.
    private static ulong Hash(ulong seed, string key)
    {
        var hash = 14695981039346656037UL ^ seed;
        foreach (var character in key)
        {
            hash ^= character;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    /// <summary>A weighted, undirected graph by adjacency lists; a self-loop stands for the weight inside an aggregated node.</summary>
    private sealed class Graph(int count)
    {
        private readonly Dictionary<int, double>[] _adjacent = [.. Enumerable.Range(0, count).Select(_ => new Dictionary<int, double>())];

        public int Count => count;

        public double TwiceWeight { get; private set; }

        public void Add(int from, int to, double weight)
        {
            _adjacent[from][to] = _adjacent[from].GetValueOrDefault(to) + weight;
            if (from != to)
            {
                _adjacent[to][from] = _adjacent[to].GetValueOrDefault(from) + weight;
            }

            TwiceWeight += 2 * weight;
        }

        // A self-loop counts twice in the degree, as both its ends are the node.
        public double Degree(int node) => _adjacent[node].Sum(entry => entry.Key == node ? 2 * entry.Value : entry.Value);

        public IEnumerable<(int Neighbour, double Weight)> Neighbours(int node) => _adjacent[node].OrderBy(entry => entry.Key).Select(entry => (entry.Key, entry.Value));

        public IEnumerable<(int From, int To, double Weight)> Edges()
        {
            for (var node = 0; node < count; node++)
            {
                foreach (var (other, weight) in _adjacent[node])
                {
                    if (other >= node)
                    {
                        yield return (node, other, weight);
                    }
                }
            }
        }

        public double Modularity(int[] assignment, double resolution)
        {
            if (TwiceWeight <= 0)
            {
                return 0;
            }

            var inside = new Dictionary<int, double>();
            var totals = new Dictionary<int, double>();
            for (var node = 0; node < count; node++)
            {
                totals[assignment[node]] = totals.GetValueOrDefault(assignment[node]) + Degree(node);
            }

            foreach (var (from, to, weight) in Edges())
            {
                if (assignment[from] == assignment[to])
                {
                    inside[assignment[from]] = inside.GetValueOrDefault(assignment[from]) + (2 * weight);
                }
            }

            return totals.Keys.Sum(community => (inside.GetValueOrDefault(community) / TwiceWeight) - (resolution * Math.Pow(totals[community] / TwiceWeight, 2)));
        }
    }
}
