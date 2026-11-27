using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Canvas;

/// <summary>How much an issue matters: an error keeps the canvas from compiling.</summary>
public enum IssueSeverity
{
    /// <summary>The canvas cannot run.</summary>
    Error = 0,

    /// <summary>The canvas runs, but probably not as meant.</summary>
    Warning = 1,
}

/// <summary>One finding of the validator, as the editor lists it.</summary>
/// <param name="NodeId">The node it is about, or null for the canvas as a whole.</param>
/// <param name="Severity">How much it matters.</param>
/// <param name="Code">A stable code, such as <c>canvas.begin_missing</c>.</param>
/// <param name="Message">What is wrong, for a person.</param>
public sealed record ValidationIssue(string? NodeId, IssueSeverity Severity, string Code, string Message);

/// <summary>The stable codes of the validator's issues.</summary>
public static class CanvasIssueCodes
{
    /// <summary>The canvas has no Begin node.</summary>
    public const string BeginMissing = "canvas.begin_missing";

    /// <summary>The canvas has more than one Begin node.</summary>
    public const string BeginMultiple = "canvas.begin_multiple";

    /// <summary>Two nodes share an id.</summary>
    public const string NodeIdDuplicate = "canvas.node_id_duplicate";

    /// <summary>A node's type is not in the catalogue.</summary>
    public const string NodeTypeUnknown = "canvas.node_type_unknown";

    /// <summary>A node's type belongs to the other kind of canvas.</summary>
    public const string NodeKindMismatch = "canvas.node_kind_mismatch";

    /// <summary>A node cannot be reached from Begin.</summary>
    public const string NodeUnreachable = "canvas.node_unreachable";

    /// <summary>A node's factory found a fault.</summary>
    public const string NodeInvalid = "canvas.node_invalid";

    /// <summary>A node's configuration does not meet its schema.</summary>
    public const string ConfigInvalid = "canvas.config_invalid";

    /// <summary>An edge joins a node that does not exist.</summary>
    public const string EdgeNodeMissing = "canvas.edge_node_missing";

    /// <summary>An edge leaves from a port its node does not have.</summary>
    public const string EdgePortUnknown = "canvas.edge_port_unknown";

    /// <summary>The graph has a cycle outside a Loop body.</summary>
    public const string Cycle = "canvas.cycle";

    /// <summary>A pipeline has too many or too few nodes of a role.</summary>
    public const string PipelineCardinality = "canvas.pipeline_cardinality";

    /// <summary>A pipeline's nodes are in the wrong order.</summary>
    public const string PipelineOrder = "canvas.pipeline_order";
}

/// <summary>
/// The checklist of design document 04, section 4: exactly one Begin; every node of a known type the canvas's kind
/// may use; every edge between nodes that exist, from a port the source has; every node reachable from Begin; each
/// configuration meeting its node type's schema and the factory's own checks; no cycle outside a Loop body; and for a
/// pipeline the cardinality and order of FR-ING-020: one Parser, one chunker, one Indexer, at most one Transformer and
/// one Compiler, the chunker after the Parser and the Indexer last.
/// </summary>
/// <param name="catalog">The node types there are.</param>
public sealed class CanvasValidator(NodeCatalog catalog)
{
    /// <summary>The issues of a document; none when it may be compiled.</summary>
    public IReadOnlyList<ValidationIssue> Validate(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<ValidationIssue>();
        CheckGraph(document, document.Graph, issues, isBody: false);

        var begins = document.Nodes.Where(node => node.Type == PipelineNodeTypes.Begin).ToList();
        if (begins.Count == 0)
        {
            issues.Add(Error(null, CanvasIssueCodes.BeginMissing, "The canvas has no Begin node; every canvas starts at exactly one."));
        }
        else if (begins.Count > 1)
        {
            issues.AddRange(begins.Skip(1).Select(node => Error(node.Id, CanvasIssueCodes.BeginMultiple, "The canvas has more than one Begin node; it starts at exactly one.")));
        }
        else
        {
            var reached = Reachable(begins[0].Id, document.Edges);
            issues.AddRange(document.Nodes.Where(node => !reached.Contains(node.Id))
                .Select(node => Error(node.Id, CanvasIssueCodes.NodeUnreachable, $"The node '{node.Id}' cannot be reached from Begin.")));
        }

        if (Cycle(document.Nodes, document.Edges) is { } cycle)
        {
            issues.Add(Error(cycle[0], CanvasIssueCodes.Cycle, $"The nodes {string.Join(" → ", cycle)} form a cycle; a cycle is allowed only inside a Loop body."));
        }

        if (document.Kind == CanvasKind.Pipeline)
        {
            CheckPipeline(document, issues);
        }

        return issues;
    }

    private static ValidationIssue Error(string? nodeId, string code, string message) => new(nodeId, IssueSeverity.Error, code, message);

    private void CheckGraph(CanvasDocument document, CanvasGraph graph, List<ValidationIssue> issues, bool isBody)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (!ids.Add(node.Id))
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeIdDuplicate, $"Two nodes have the id '{node.Id}'."));
            }
        }

        var context = new GraphValidationContext(
            document.Kind == CanvasKind.Pipeline ? NodeCategory.Ingestion : NodeCategory.Agent,
            [.. graph.Nodes.DistinctBy(node => node.Id, StringComparer.Ordinal).Select(Definition)],
            [.. graph.Edges.Select(edge => new GraphEdge(edge.From, edge.SourcePort, edge.To, "in"))]);

        foreach (var node in graph.Nodes)
        {
            if (catalog.Find(node.Type) is not { } factory)
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeTypeUnknown, $"The node type '{node.Type}' is not in the catalogue; enable the plugin that provides it."));
                continue;
            }

            if (!NodeCatalog.Allows(document.Kind, factory.Descriptor.Category))
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeKindMismatch, $"A node of the type '{node.Type}' cannot be used in a canvas of the kind {document.Kind}."));
            }

            issues.AddRange(JsonSchemaChecker.Check(factory.Descriptor.ConfigSchema.Root, node.Config)
                .Select(fault => Error(node.Id, CanvasIssueCodes.ConfigInvalid, fault)));

            var outcome = factory.Validate(Definition(node), context);
            issues.AddRange(outcome.Issues.Select(issue => Error(node.Id, CanvasIssueCodes.NodeInvalid, string.IsNullOrEmpty(issue.Field) ? issue.Message : $"{issue.Field}: {issue.Message}")));

            if (node.Body is { } body)
            {
                CheckGraph(document, body, issues, isBody: true);
            }
        }

        foreach (var edge in graph.Edges)
        {
            var source = graph.Nodes.FirstOrDefault(node => node.Id == edge.From);
            if (source is null || graph.Nodes.All(node => node.Id != edge.To))
            {
                issues.Add(Error(source?.Id, CanvasIssueCodes.EdgeNodeMissing, $"The edge from '{edge.From}' to '{edge.To}' joins a node that does not exist{(isBody ? " in its body" : string.Empty)}."));
                continue;
            }

            if (catalog.Find(source.Type) is { } factory && edge.Port is { } port
                && port != CanvasEdge.DefaultPort && factory.Descriptor.Outputs.All(output => output.Name != port))
            {
                issues.Add(Error(source.Id, CanvasIssueCodes.EdgePortUnknown, $"The node '{source.Id}' has no output port '{port}'."));
            }
        }
    }

    private static void CheckPipeline(CanvasDocument document, List<ValidationIssue> issues)
    {
        void Count(Func<string, bool> matches, int minimum, int maximum, string what)
        {
            var found = document.Nodes.Count(node => matches(node.Type));
            if (found < minimum || found > maximum)
            {
                var expected = minimum == maximum ? $"exactly {minimum}" : $"at most {maximum}";
                issues.Add(Error(null, CanvasIssueCodes.PipelineCardinality, $"A pipeline has {expected} {what}; this one has {found}."));
            }
        }

        Count(type => type == PipelineNodeTypes.Parser, 1, 1, "Parser");
        Count(PipelineNodeTypes.Chunkers.Contains, 1, 1, "chunker");
        Count(type => type == PipelineNodeTypes.Indexer, 1, 1, "Indexer");
        Count(type => type == PipelineNodeTypes.Transformer, 0, 1, "Transformer");
        Count(type => type == PipelineNodeTypes.Compiler, 0, 1, "Compiler");

        var parser = document.Nodes.FirstOrDefault(node => node.Type == PipelineNodeTypes.Parser);
        var fromParser = parser is null ? [] : Reachable(parser.Id, document.Edges);
        foreach (var chunker in document.Nodes.Where(node => PipelineNodeTypes.Chunkers.Contains(node.Type)))
        {
            if (parser is not null && !fromParser.Contains(chunker.Id))
            {
                issues.Add(Error(chunker.Id, CanvasIssueCodes.PipelineOrder, "The chunker must come after the Parser."));
            }
        }

        foreach (var indexer in document.Nodes.Where(node => node.Type == PipelineNodeTypes.Indexer))
        {
            if (document.Edges.Any(edge => edge.From == indexer.Id))
            {
                issues.Add(Error(indexer.Id, CanvasIssueCodes.PipelineOrder, "The Indexer must be the last node of a pipeline."));
            }
        }
    }

    private static NodeDefinition Definition(CanvasNode node) => new(node.Id, node.Type, node.Config) { DisplayName = node.Name };

    private static HashSet<string> Reachable(string start, IReadOnlyList<CanvasEdge> edges)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal) { start };
        var waiting = new Queue<string>([start]);
        while (waiting.TryDequeue(out var current))
        {
            foreach (var edge in edges.Where(edge => edge.From == current && reached.Add(edge.To)))
            {
                waiting.Enqueue(edge.To);
            }
        }

        return reached;
    }

    /// <summary>A cycle of the graph, as the node ids along it, or null.</summary>
    private static List<string>? Cycle(IReadOnlyList<CanvasNode> nodes, IReadOnlyList<CanvasEdge> edges)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();

        List<string>? Visit(string id)
        {
            state[id] = 1;
            path.Add(id);
            foreach (var next in edges.Where(edge => edge.From == id).Select(edge => edge.To))
            {
                if (state.GetValueOrDefault(next) == 1)
                {
                    return [.. path.Skip(path.IndexOf(next)), next];
                }

                if (state.GetValueOrDefault(next) == 0 && Visit(next) is { } found)
                {
                    return found;
                }
            }

            state[id] = 2;
            path.RemoveAt(path.Count - 1);
            return null;
        }

        foreach (var node in nodes)
        {
            if (state.GetValueOrDefault(node.Id) == 0 && Visit(node.Id) is { } cycle)
            {
                return cycle;
            }
        }

        return null;
    }
}
