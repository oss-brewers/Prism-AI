using System.Globalization;
using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.References;

/// <summary>A node of a document, where it is, and the container whose body holds it.</summary>
/// <param name="Node">The node.</param>
/// <param name="Pointer">Its JSON Pointer in the document, as <c>/nodes/2/body/nodes/0</c>.</param>
/// <param name="GraphPointer">The pointer of the graph it is in: empty for the document's, the container's pointer and <c>/body</c> otherwise.</param>
/// <param name="Container">The container whose body holds it; null at the top.</param>
/// <param name="Depth">1 at the top, 2 in a body, and so on.</param>
public sealed record LocatedNode(CanvasNode Node, string Pointer, string GraphPointer, CanvasNode? Container, int Depth);

/// <summary>The nodes of a document, bodies included, located; and the graph analyses reach needs, made once each.</summary>
public sealed class DocumentTree
{
    private readonly Dictionary<string, LocatedNode> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CanvasGraph> _graphs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GraphAnalysis> _analyses = new(StringComparer.Ordinal);

    /// <summary>Locates the nodes of a document. A second node of an id is located but not found by <see cref="Find"/>.</summary>
    public DocumentTree(CanvasDocument document, NodeCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogue);
        Document = document;
        Catalogue = catalogue;
        var all = new List<LocatedNode>();
        Add(document.Graph, string.Empty, null, 1, all);
        All = all;
    }

    /// <summary>The document.</summary>
    public CanvasDocument Document { get; }

    /// <summary>The catalogue its types are read from.</summary>
    public NodeCatalogue Catalogue { get; }

    /// <summary>Every node, in document order, each body after its container.</summary>
    public IReadOnlyList<LocatedNode> All { get; }

    /// <summary>A node by id, or null.</summary>
    public LocatedNode? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>The descriptor of a node's type in this document's kind, or null.</summary>
    public NodeDescriptor? DescriptorOf(CanvasNode node) => Catalogue.Find(node.Type, Document.Kind);

    /// <summary>The containers that hold a node, innermost first.</summary>
    public IEnumerable<LocatedNode> Ancestors(LocatedNode node)
    {
        for (var at = node.Container; at is not null && Find(at.Id) is { } container; at = container.Container)
        {
            yield return container;
        }
    }

    /// <summary>The body scope a container gives (<c>loop</c> or <c>item</c>), from its descriptor; null when it gives none.</summary>
    public string? ScopeOf(CanvasNode container) =>
        DescriptorOf(container) is { } d ? d.BodyScope ?? d.UiHints.GetValueOrDefault("bodyScope") : null;

    /// <summary>The analysis of the graph at a pointer.</summary>
    internal GraphAnalysis Analysis(string graphPointer)
    {
        if (!_analyses.TryGetValue(graphPointer, out var analysis))
        {
            var graph = _graphs[graphPointer];
            var owner = graphPointer.Length == 0 ? null : All.FirstOrDefault(l => l.Pointer + "/body" == graphPointer)?.Node;
            _analyses[graphPointer] = analysis = new GraphAnalysis(graph, owner is null ? null : ScopeOf(owner) == "loop", owner is null);
        }

        return analysis;
    }

    private void Add(CanvasGraph graph, string prefix, CanvasNode? container, int depth, List<LocatedNode> all)
    {
        _graphs[prefix] = graph;
        for (var i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            var pointer = string.Create(CultureInfo.InvariantCulture, $"{prefix}/nodes/{i}");
            var located = new LocatedNode(node, pointer, prefix, container, depth);
            all.Add(located);
            _byId.TryAdd(node.Id, located);
            if (node.Body is { } body)
            {
                Add(body, pointer + "/body", node, depth + 1, all);
            }
        }
    }
}

/// <summary>Dominators and reachability of one graph. The document's graph is entered at <c>begin</c>; a body at its one source, or its first
/// node; a loop body without its back edge; a body with several sources (a <c>parallel</c>'s) as one branch for each.</summary>
internal sealed class GraphAnalysis
{
    private readonly FlowGraph _graph;
    private readonly List<(string Entry, DominatorTree Tree, IReadOnlySet<string> Branch)> _branches = [];

    public GraphAnalysis(CanvasGraph graph, bool? loopBody, bool top)
    {
        var flow = FlowGraph.Of(graph);
        string[] entries;
        if (top)
        {
            entries = graph.Nodes.FirstOrDefault(n => n.Type == "begin") is { } begin ? [begin.Id] : [];
        }
        else
        {
            var sources = flow.Sources;
            entries = sources.Count > 0 ? [.. sources] : graph.Nodes.Count > 0 ? [graph.Nodes[0].Id] : [];
        }

        if (loopBody == true && entries.Length == 1)
        {
            flow = flow.WithoutBackEdges(entries[0]);
        }

        _graph = flow;
        foreach (var entry in entries)
        {
            _branches.Add((entry, Dominators.Of(flow, entry), flow.ReachableFrom(entry)));
        }
    }

    /// <summary>True when the graph has several branches and no branch holds both nodes.</summary>
    public bool OtherBranch(string m, string n) => _branches.Count > 1 && !_branches.Any(b => b.Branch.Contains(m) && b.Branch.Contains(n));

    /// <summary>Whether m has completed on every path to n, on each branch that reaches n; false when none does.</summary>
    public bool Dominates(string m, string n)
    {
        var reaching = _branches.Where(b => b.Tree.Reaches(n)).ToList();
        return reaching.Count > 0 && reaching.All(b => b.Tree.Dominates(m, n));
    }

    /// <summary>Whether m can reach n.</summary>
    public bool Reaches(string m, string n) => _graph.ReachableFrom(m).Contains(n);
}

/// <summary>A reference in a node's configuration, and how it stands.</summary>
/// <param name="NodeId">The node whose configuration holds it.</param>
/// <param name="Pointer">The string it is in, as a JSON Pointer into the document.</param>
/// <param name="Reference">The reference.</param>
/// <param name="Whole">True when the string is exactly this reference, so that its value keeps its type.</param>
public sealed record ReferenceSite(string NodeId, string Pointer, VariableReference Reference, bool Whole)
{
    /// <summary>Why it is out of reach (<c>CNV-401</c> to <c>CNV-407</c>, <c>CNV-411</c>); null when it is in reach.</summary>
    public string? Code { get; init; }

    /// <summary>The type of its value (L03, section 2.4); <c>any</c> when it cannot be known.</summary>
    public string Type { get; init; } = NodeValueTypes.Any;
}

/// <summary>A value a node may refer to, for the reference picker.</summary>
/// <param name="Root">The root: a scope or a node id.</param>
/// <param name="Name">The name below the root; null for the root's whole value.</param>
/// <param name="Type">Its type.</param>
/// <param name="Always">False when it is there on some paths only (<c>CNV-402</c>).</param>
public sealed record AvailableValue(string Root, string? Name, string Type, bool Always = true);

/// <summary>What a reference may refer to and whether it will have a value (T5.4; L03, sections 2.3 and 2.4).</summary>
public static class Reach
{
    /// <summary>Every reference of a document, with its verdict and type, in document order.</summary>
    public static IReadOnlyList<ReferenceSite> Analyse(CanvasDocument document, NodeCatalogue catalogue) => Analyse(new DocumentTree(document, catalogue));

    /// <summary>Every reference of a located document.</summary>
    public static IReadOnlyList<ReferenceSite> Analyse(DocumentTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var sites = new List<ReferenceSite>();
        foreach (var located in tree.All)
        {
            foreach (var (inner, text) in Strings(located.Node.Config, string.Empty))
            {
                if (!text.Contains("{{", StringComparison.Ordinal) && !text.Contains("{%", StringComparison.Ordinal))
                {
                    continue;
                }

                var parsed = ReferenceParser.Parse(text);
                foreach (var reference in parsed.References)
                {
                    sites.Add(Judge(tree, located, $"{located.Pointer}/config{inner}", reference, parsed.Whole == reference));
                }
            }
        }

        return sites;
    }

    /// <summary>The values a node may refer to: the scopes' keys, and the outputs of the nodes that run before it, always or on some paths.</summary>
    public static IReadOnlyList<AvailableValue> Available(CanvasDocument document, NodeCatalogue catalogue, string nodeId)
    {
        var tree = new DocumentTree(document, catalogue);
        if (tree.Find(nodeId) is not { } at)
        {
            return [];
        }

        var values = new List<AvailableValue>();
        values.AddRange(VariableRoots.SystemKeys.Select(k => new AvailableValue(VariableRoots.System, k.Key, k.Value)));
        values.AddRange(document.Variables.Conversation.Select(v => new AvailableValue(VariableRoots.Conversation, v.Key, v.Type)));
        values.AddRange(document.Variables.Environment.Where(e => !e.Secret).Select(e => new AvailableValue(VariableRoots.Environment, e.Key, NodeValueTypes.String)));
        foreach (var container in tree.Ancestors(at))
        {
            if (tree.ScopeOf(container.Node) is { } scope && values.All(v => v.Root != scope))
            {
                values.AddRange(ValueTypes.BodyValues(tree, container.Node).Select(v => new AvailableValue(scope, v.Name, v.Type)));
            }
        }

        if (document.Kind != CanvasKind.Flow)
        {
            return values;
        }

        // The nodes of its own graph that run before it, and of each enclosing graph those that run before the container.
        var current = at;
        foreach (var level in new[] { at }.Concat(tree.Ancestors(at)))
        {
            var analysis = tree.Analysis(level.GraphPointer);
            foreach (var other in tree.All.Where(l => l.GraphPointer == level.GraphPointer && l.Node.Id != level.Node.Id))
            {
                var always = analysis.Dominates(other.Node.Id, level.Node.Id);
                var sometimes = !always && level == current && analysis.Reaches(other.Node.Id, level.Node.Id);
                if (always || sometimes)
                {
                    values.AddRange(ValueTypes.OutputValues(tree, other.Node).Select(v => new AvailableValue(other.Node.Id, v.Name, v.Type, always)));
                }
            }
        }

        return values;
    }

    /// <summary>Every string of a configuration, with its JSON Pointer below <c>config</c>.</summary>
    public static IEnumerable<(string Pointer, string Text)> Strings(JsonElement value, string pointer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                yield return (pointer, value.GetString()!);
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    foreach (var found in Strings(item, string.Create(CultureInfo.InvariantCulture, $"{pointer}/{index++}")))
                    {
                        yield return found;
                    }
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    foreach (var found in Strings(property.Value, pointer + "/" + property.Name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)))
                    {
                        yield return found;
                    }
                }

                break;
        }
    }

    private static ReferenceSite Judge(DocumentTree tree, LocatedNode at, string pointer, VariableReference reference, bool whole)
    {
        var site = new ReferenceSite(at.Node.Id, pointer, reference, whole);
        var node = at.Node;
        switch (reference.Root)
        {
            case VariableRoots.System or VariableRoots.Conversation or VariableRoots.Environment:
                return site with { Type = ValueTypes.Of(tree, at, reference).Type };
            case VariableRoots.Loop or VariableRoots.Item:
                // A container gives its body the scope; a node whose type says so (a context layer's route, whose rule reads the document as
                // item) gives it to its own configuration.
                return tree.Ancestors(at).Any(a => tree.ScopeOf(a.Node) == reference.Root)
                    ? site with { Type = ValueTypes.Of(tree, at, reference).Type }
                    : tree.DescriptorOf(node)?.UiHints.GetValueOrDefault("ownScope") == reference.Root
                        ? site with { Type = NodeValueTypes.Any }
                        : site with { Code = "CNV-411" };
        }

        if (tree.Document.Kind != CanvasKind.Flow)
        {
            return site;
        }

        if (reference.Root == node.Id)
        {
            return site with { Code = "CNV-404" };
        }

        if (tree.Find(reference.Root) is not { } target)
        {
            return site with { Code = "CNV-401" };
        }

        if (target.GraphPointer == at.GraphPointer)
        {
            var analysis = tree.Analysis(at.GraphPointer);
            if (analysis.OtherBranch(target.Node.Id, node.Id))
            {
                return site with { Code = "CNV-406" };
            }

            if (analysis.Dominates(target.Node.Id, node.Id))
            {
                return Typed(tree, at, reference, site);
            }

            return site with { Code = analysis.Reaches(target.Node.Id, node.Id) ? "CNV-402" : "CNV-401" };
        }

        if (tree.Ancestors(at).FirstOrDefault(a => a.GraphPointer == target.GraphPointer) is { } enclosing)
        {
            return tree.Analysis(target.GraphPointer).Dominates(target.Node.Id, enclosing.Node.Id) ? Typed(tree, at, reference, site) : site with { Code = "CNV-403" };
        }

        return site with { Code = "CNV-405" };
    }

    private static ReferenceSite Typed(DocumentTree tree, LocatedNode at, VariableReference reference, ReferenceSite site)
    {
        var (type, absent) = ValueTypes.Of(tree, at, reference);
        return absent ? site with { Code = "CNV-407" } : site with { Type = type };
    }
}

/// <summary>The types of references (T5.4; L03, section 2.4): a path is walked through the outputs a node's type declares and those its
/// configuration adds, then through a known schema (an agent's or a model's structured output); what cannot be checked is <c>any</c>.</summary>
public static class ValueTypes
{
    /// <summary>The type of a reference made at a node, and whether a schema proves its path absent (<c>CNV-407</c>).</summary>
    public static (string Type, bool Absent) Of(DocumentTree tree, LocatedNode at, VariableReference reference)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(at);
        ArgumentNullException.ThrowIfNull(reference);
        var name = reference.Name;
        var rest = reference.Path.Skip(1).ToList();
        switch (reference.Root)
        {
            case VariableRoots.System:
                return (name is not null && VariableRoots.SystemKeys.TryGetValue(name, out var system) && rest.Count == 0 ? system : NodeValueTypes.Any, false);
            case VariableRoots.Conversation:
                var variable = tree.Document.Variables.Conversation.FirstOrDefault(v => v.Key == name);
                return (variable is not null && rest.Count == 0 ? variable.Type : NodeValueTypes.Any, false);
            case VariableRoots.Environment:
                return (rest.Count == 0 ? NodeValueTypes.String : NodeValueTypes.Any, false);
            case VariableRoots.Loop or VariableRoots.Item:
                var container = tree.Ancestors(at).FirstOrDefault(a => tree.ScopeOf(a.Node) == reference.Root);
                var bodyValue = container is null ? null : BodyValues(tree, container.Node).FirstOrDefault(v => v.Name == name);
                return (bodyValue is not null && rest.Count == 0 ? bodyValue.Type : NodeValueTypes.Any, false);
        }

        if (tree.Find(reference.Root) is not { } target)
        {
            return (NodeValueTypes.Any, false);
        }

        if (name is null)
        {
            return (reference.Path.Count == 0 ? NodeValueTypes.Object : NodeValueTypes.Any, false);
        }

        var values = OutputValues(tree, target.Node);
        var value = values.FirstOrDefault(v => v.Name == name);
        if (value is null)
        {
            return (NodeValueTypes.Any, values.Count > 0);
        }

        if (rest.Count == 0)
        {
            return (value.Type, false);
        }

        return SchemaOf(target.Node, name) is { } schema ? Walk(schema, rest) : (NodeValueTypes.Any, false);
    }

    /// <summary>The values a node writes: its type's, and those its configuration adds at the type's <c>ConfiguredValues</c>.</summary>
    public static IReadOnlyList<NodeValue> OutputValues(DocumentTree tree, CanvasNode node)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(node);
        if (tree.DescriptorOf(node) is not { } descriptor)
        {
            return [];
        }

        return [.. descriptor.OutputValues, .. Configured(node.Config, descriptor.ConfiguredValues)];
    }

    /// <summary>The values a container gives its body: its type's, and for a loop the variables its configuration declares.</summary>
    public static IReadOnlyList<NodeValue> BodyValues(DocumentTree tree, CanvasNode container)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(container);
        if (tree.DescriptorOf(container) is not { } descriptor)
        {
            return [];
        }

        var configured = descriptor.BodyScope == VariableRoots.Loop ? Configured(container.Config, descriptor.ConfiguredValues) : [];
        return [.. descriptor.BodyValues, .. configured];
    }

    /// <summary>Whether a value of one type may fill a field whose schema type is the other (L03, section 2.4): <c>any</c> both ways; a
    /// string takes numbers and booleans, which a template turns into text; every other type only itself.</summary>
    public static bool Accepts(string? fieldType, string valueType) => fieldType switch
    {
        null or NodeValueTypes.Any => true,
        _ when valueType == NodeValueTypes.Any => true,
        NodeValueTypes.String => valueType is NodeValueTypes.String or NodeValueTypes.Number or NodeValueTypes.Boolean,
        NodeValueTypes.Number or "integer" => valueType == NodeValueTypes.Number,
        NodeValueTypes.Boolean => valueType == NodeValueTypes.Boolean,
        NodeValueTypes.Object => valueType == NodeValueTypes.Object,
        NodeValueTypes.Array => valueType == NodeValueTypes.Array,
        NodeValueTypes.File => valueType == NodeValueTypes.File,
        _ => false,
    };

    private static IEnumerable<NodeValue> Configured(JsonElement config, string? pointer)
    {
        if (pointer is null || config.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        var at = config;
        foreach (var segment in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(segment, out at))
            {
                yield break;
            }
        }

        if (at.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in at.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
        {
            if (item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
            {
                var type = item.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && NodeValueTypes.All.Contains(t.GetString()!) ? t.GetString()! : NodeValueTypes.Any;
                yield return new NodeValue(n.GetString()!, type);
            }
        }
    }

    // The schema of a node's structured output, when its configuration has one at output.schema.
    private static JsonElement? SchemaOf(CanvasNode node, string value)
    {
        if (value != "structured" || node.Config.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return node.Config.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Object
               && output.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object
            ? schema
            : null;
    }

    private static (string Type, bool Absent) Walk(JsonElement schema, IReadOnlyList<PathSegment> path)
    {
        var at = schema;
        foreach (var segment in path)
        {
            if (segment is IndexSegment)
            {
                if (!at.TryGetProperty("items", out at))
                {
                    return (NodeValueTypes.Any, false);
                }

                continue;
            }

            var name = ((PropertySegment)segment).Name;
            if (at.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(name, out var member))
            {
                at = member;
                continue;
            }

            var closed = at.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False;
            return (NodeValueTypes.Any, closed);
        }

        return (TypeOfSchema(at), false);
    }

    private static string TypeOfSchema(JsonElement schema) =>
        schema.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString() switch
            {
                "integer" or "number" => NodeValueTypes.Number,
                "string" => NodeValueTypes.String,
                "boolean" => NodeValueTypes.Boolean,
                "object" => NodeValueTypes.Object,
                "array" => NodeValueTypes.Array,
                _ => NodeValueTypes.Any,
            }
            : NodeValueTypes.Any;
}
