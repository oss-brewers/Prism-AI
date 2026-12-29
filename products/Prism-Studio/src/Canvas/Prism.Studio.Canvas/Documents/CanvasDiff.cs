using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas;

/// <summary>One operation of a JSON Patch (RFC 6902): <c>add</c>, <c>remove</c> or <c>replace</c> at a pointer.</summary>
/// <param name="Op">The operation.</param>
/// <param name="Path">Where, as a JSON Pointer.</param>
/// <param name="Value">The new value, for add and replace.</param>
public sealed record PatchOperation(string Op, string Path, JsonNode? Value = null);

/// <summary>A change of an element: a node, an edge, a variable.</summary>
/// <param name="Id">The element: a node's id; an edge as <c>from:port-&gt;to</c>; a variable as <c>scope.key</c>.</param>
/// <param name="Change"><c>added</c>, <c>removed</c> or <c>changed</c>.</param>
public sealed record DiffItem(string Id, string Change)
{
    /// <summary>The container whose body holds it, as a path of ids; empty at the top.</summary>
    public string Within { get; init; } = string.Empty;

    /// <summary>For a node renamed, its name before.</summary>
    public string? RenamedFrom { get; init; }

    /// <summary>For a node whose type changed, its type before.</summary>
    public string? TypeFrom { get; init; }

    /// <summary>For a node or variable changed, the patch of its configuration or definition.</summary>
    public IReadOnlyList<PatchOperation> Patch { get; init; } = [];
}

/// <summary>What changed between two documents.</summary>
public sealed record CanvasDifference(IReadOnlyList<DiffItem> Nodes, IReadOnlyList<DiffItem> Edges, IReadOnlyList<DiffItem> Variables, IReadOnlyList<PatchOperation> Settings)
{
    /// <summary>True when nothing that decides behaviour changed.</summary>
    public bool IsEmpty => Nodes.Count == 0 && Edges.Count == 0 && Variables.Count == 0 && Settings.Count == 0;
}

/// <summary>The structural difference of two documents (T5.6; L03, section 4): nodes by id (added, removed, or changed: a patch of their
/// configuration, a rename, a change of type), edges by from, port and to, variables by scope and key, settings as a patch; a body recursively,
/// under its container. Layout is not compared.</summary>
public static class CanvasDiff
{
    /// <summary>What changed from one document to another.</summary>
    public static CanvasDifference Between(CanvasDocument from, CanvasDocument to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var nodes = new List<DiffItem>();
        var edges = new List<DiffItem>();
        Graph(from.Graph, to.Graph, string.Empty, nodes, edges);
        var variables = new List<DiffItem>();
        Variables("conversation", from.Variables.Conversation.Select(v => (v.Key, Node(v))), to.Variables.Conversation.Select(v => (v.Key, Node(v))), variables);
        Variables("environment", from.Variables.Environment.Select(v => (v.Key, Node(v))), to.Variables.Environment.Select(v => (v.Key, Node(v))), variables);
        var settings = new List<PatchOperation>();
        Patch(JsonNode.Parse(from.Settings.GetRawText()), JsonNode.Parse(to.Settings.GetRawText()), string.Empty, settings);
        return new CanvasDifference(nodes, edges, variables, settings);
    }

    /// <summary>The operations that turn one JSON value into another; empty when they are equal.</summary>
    public static IReadOnlyList<PatchOperation> Patch(JsonNode? from, JsonNode? to)
    {
        var operations = new List<PatchOperation>();
        Patch(from, to, string.Empty, operations);
        return operations;
    }

    private static void Graph(CanvasGraph from, CanvasGraph to, string within, List<DiffItem> nodes, List<DiffItem> edges)
    {
        var before = from.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var after = to.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (id, node) in after.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!before.TryGetValue(id, out var old))
            {
                nodes.Add(new DiffItem(id, "added") { Within = within });
                continue;
            }

            var patch = Patch(JsonNode.Parse(old.Config.GetRawText()), JsonNode.Parse(node.Config.GetRawText()));
            if (patch.Count > 0 || old.Name != node.Name || old.Type != node.Type)
            {
                nodes.Add(new DiffItem(id, "changed")
                {
                    Within = within,
                    Patch = patch,
                    RenamedFrom = old.Name != node.Name ? old.Name ?? string.Empty : null,
                    TypeFrom = old.Type != node.Type ? old.Type : null,
                });
            }

            Graph(old.Body ?? new CanvasGraph([], []), node.Body ?? new CanvasGraph([], []), within.Length == 0 ? id : $"{within}/{id}", nodes, edges);
        }

        foreach (var id in before.Keys.Where(id => !after.ContainsKey(id)).Order(StringComparer.Ordinal))
        {
            nodes.Add(new DiffItem(id, "removed") { Within = within });
        }

        var edgesBefore = from.Edges.Select(Key).ToHashSet(StringComparer.Ordinal);
        var edgesAfter = to.Edges.Select(Key).ToHashSet(StringComparer.Ordinal);
        edges.AddRange(edgesAfter.Where(e => !edgesBefore.Contains(e)).Order(StringComparer.Ordinal).Select(e => new DiffItem(e, "added") { Within = within }));
        edges.AddRange(edgesBefore.Where(e => !edgesAfter.Contains(e)).Order(StringComparer.Ordinal).Select(e => new DiffItem(e, "removed") { Within = within }));
    }

    private static string Key(CanvasEdge edge) => $"{edge.From}:{edge.SourcePort}->{edge.To}";

    private static void Variables(string scope, IEnumerable<(string Key, JsonNode? Value)> from, IEnumerable<(string Key, JsonNode? Value)> to, List<DiffItem> items)
    {
        var before = from.GroupBy(v => v.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        var after = to.GroupBy(v => v.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        foreach (var (key, value) in after.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!before.TryGetValue(key, out var old))
            {
                items.Add(new DiffItem($"{scope}.{key}", "added"));
            }
            else if (Patch(old, value) is { Count: > 0 } patch)
            {
                items.Add(new DiffItem($"{scope}.{key}", "changed") { Patch = patch });
            }
        }

        items.AddRange(before.Keys.Where(k => !after.ContainsKey(k)).Order(StringComparer.Ordinal).Select(k => new DiffItem($"{scope}.{k}", "removed")));
    }

    private static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, CanvasJsonOptions.Default);

    private static void Patch(JsonNode? from, JsonNode? to, string path, List<PatchOperation> operations)
    {
        if (JsonNode.DeepEquals(from, to))
        {
            return;
        }

        if (from is JsonObject a && to is JsonObject b)
        {
            foreach (var (name, value) in b.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var at = path + "/" + Escape(name);
                if (!a.TryGetPropertyValue(name, out var old))
                {
                    operations.Add(new PatchOperation("add", at, value?.DeepClone()));
                }
                else
                {
                    Patch(old, value, at, operations);
                }
            }

            foreach (var name in a.Select(p => p.Key).Where(name => !b.ContainsKey(name)).Order(StringComparer.Ordinal))
            {
                operations.Add(new PatchOperation("remove", path + "/" + Escape(name)));
            }

            return;
        }

        operations.Add(new PatchOperation("replace", path, to?.DeepClone()));
    }

    private static string Escape(string name) => name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
