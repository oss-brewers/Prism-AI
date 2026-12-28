using System.Globalization;
using System.Text.Json;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Validation.Rules;

/// <summary>What the structural rules share: ports, hints and pointers.</summary>
internal static class Structure
{
    public const string Begin = "begin";

    public static string? Hint(NodeDescriptor? descriptor, string name) => descriptor?.UiHints.GetValueOrDefault(name);

    /// <summary>The ports a node has: the type's outputs, one for each item of its configured outputs (named by the item's <c>port</c>, else
    /// its <c>name</c>, else <c>case-n</c>), and <c>error</c> when its error policy branches.</summary>
    public static List<string> OutputPorts(NodeDescriptor descriptor, JsonElement config)
    {
        var ports = descriptor.Outputs.Select(o => o.Name).ToList();
        if (descriptor.ConfiguredOutputs is { } pointer && At(config, pointer) is { ValueKind: JsonValueKind.Array } items)
        {
            var i = 0;
            foreach (var item in items.EnumerateArray())
            {
                i++;
                var name = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()!
                    : item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!
                    : string.Create(CultureInfo.InvariantCulture, $"case-{i}");
                if (!ports.Contains(name))
                {
                    ports.Insert(0, name);
                }
            }
        }

        if (OnError(config) is { } onError && onError.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String && action.GetString() == "branch" && !ports.Contains(CanvasEdge.ErrorPort))
        {
            ports.Add(CanvasEdge.ErrorPort);
        }

        return ports;
    }

    public static bool HasPort(NodeDescriptor descriptor, JsonElement config, string port)
    {
        var ports = OutputPorts(descriptor, config);
        return ports.Contains(port) || (port == CanvasEdge.DefaultPort && ports is [CanvasEdge.DefaultPort]);
    }

    public static JsonElement? OnError(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("onError", out var onError) && onError.ValueKind != JsonValueKind.Null ? onError : null;

    public static JsonElement? At(JsonElement value, string pointer)
    {
        var at = value;
        foreach (var segment in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal), out at))
            {
                return null;
            }
        }

        return at;
    }

    public static string NodePointer(string prefix, CanvasGraph graph, string id) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix}/nodes/{graph.Nodes.ToList().FindIndex(n => n.Id == id)}");
}

/// <summary>CNV-201: every edge's <c>from</c> and <c>to</c> exist in the same graph.</summary>
internal sealed class EdgeEndsRule() : CanvasRule("CNV-201", 2, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        foreach (var (graph, prefix, _) in context.Graphs())
        {
            var ids = graph.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < graph.Edges.Count; i++)
            {
                var edge = graph.Edges[i];
                if (!ids.Contains(edge.From) || !ids.Contains(edge.To))
                {
                    context.Add(ids.Contains(edge.From) ? edge.From : null, string.Create(CultureInfo.InvariantCulture, $"{prefix}/edges/{i}"));
                }
            }
        }
    }
}

/// <summary>CNV-202: an edge's port is one the source node has, by its descriptor and configuration (attachments of an agent have none).</summary>
internal sealed class EdgePortRule() : CanvasRule("CNV-202", 2, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        if (context.Kind == CanvasKind.Agent)
        {
            return;
        }

        foreach (var (graph, prefix, _) in context.Graphs())
        {
            var byId = graph.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            for (var i = 0; i < graph.Edges.Count; i++)
            {
                var edge = graph.Edges[i];
                if (byId.TryGetValue(edge.From, out var source) && byId.ContainsKey(edge.To) && context.DescriptorOf(source) is { } descriptor && !Structure.HasPort(descriptor, source.Config, edge.SourcePort))
                {
                    context.Add(edge.From, string.Create(CultureInfo.InvariantCulture, $"{prefix}/edges/{i}"), ("port", edge.SourcePort));
                }
            }
        }
    }
}

/// <summary>CNV-203: a node that takes input has an edge into it. A node of a body with none is one of the body's entries, which take their
/// input from the container: a parallel's branches each have one, and a body that may have only one is <c>CNV-208</c>'s.</summary>
internal sealed class InputConnectedRule() : CanvasRule("CNV-203", 2, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        if (context.Kind is CanvasKind.Team or CanvasKind.Agent)
        {
            return;
        }

        foreach (var (graph, prefix, owner) in context.Graphs())
        {
            for (var i = 0; i < graph.Nodes.Count; i++)
            {
                var node = graph.Nodes[i];
                if (owner is null && context.DescriptorOf(node) is { Inputs.Count: > 0 } && node.Type != Structure.Begin && !graph.Edges.Any(e => e.To == node.Id))
                {
                    context.Add(node.Id, string.Create(CultureInfo.InvariantCulture, $"{prefix}/nodes/{i}"));
                }
            }
        }
    }
}

/// <summary>CNV-204: a node type marked not repeatable appears once.</summary>
internal sealed class RepeatableRule() : CanvasRule("CNV-204", 2, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var located in context.Tree.All)
        {
            counts[located.Node.Type] = counts.GetValueOrDefault(located.Node.Type) + 1;
            if (context.DescriptorOf(located.Node) is { Repeatable: false } descriptor && counts[located.Node.Type] > 1)
            {
                context.Add(located.Node.Id, located.Pointer, ("type", descriptor.DisplayName));
            }
        }
    }
}

/// <summary>CNV-205: a flow has exactly one <c>begin</c>, at its top, with no edge into it.</summary>
internal sealed class BeginRule() : CanvasRule("CNV-205", 2, FindingSeverity.Error, true, CanvasKind.Flow)
{
    public override void Check(RuleContext context)
    {
        var graph = context.Document.Graph;
        var begins = graph.Nodes.Where(n => n.Type == Structure.Begin).ToList();
        if (begins.Count == 0)
        {
            context.Add(null, "/nodes");
        }

        foreach (var extra in begins.Skip(1))
        {
            context.Add(extra.Id, Structure.NodePointer(string.Empty, graph, extra.Id));
        }

        if (begins.FirstOrDefault() is { } begin && graph.Edges.Any(e => e.To == begin.Id))
        {
            context.Add(begin.Id, Structure.NodePointer(string.Empty, graph, begin.Id));
        }

        // A run begins once: a begin inside a body is one more.
        foreach (var inner in context.Tree.All.Where(l => l.Container is not null && l.Node.Type == Structure.Begin))
        {
            context.Add(inner.Node.Id, inner.Pointer);
        }
    }
}

/// <summary>CNV-206: every node of a flow is reachable from <c>begin</c> (a warning: unreachable nodes are not compiled).</summary>
internal sealed class ReachableRule() : CanvasRule("CNV-206", 2, FindingSeverity.Warning, true, CanvasKind.Flow)
{
    public override void Check(RuleContext context)
    {
        var graph = context.Document.Graph;
        if (graph.Nodes.FirstOrDefault(n => n.Type == Structure.Begin) is not { } begin)
        {
            return;
        }

        var reachable = FlowGraph.Of(graph).ReachableFrom(begin.Id);
        foreach (var node in graph.Nodes.Where(n => !reachable.Contains(n.Id)))
        {
            context.Add(node.Id, Structure.NodePointer(string.Empty, graph, node.Id));
        }
    }
}

/// <summary>CNV-207: no cycle outside a <c>loop</c> body. The edges that close one on a walk from the entry are named.</summary>
internal sealed class CycleRule() : CanvasRule("CNV-207", 2, FindingSeverity.Error, true, CanvasKind.Flow)
{
    public override void Check(RuleContext context)
    {
        foreach (var (graph, prefix, owner) in context.Graphs())
        {
            if (owner is not null && context.Tree.ScopeOf(owner) == VariableRoots.Loop)
            {
                continue;
            }

            var ids = graph.Nodes.Select(n => n.Id).ToList();
            var known = ids.ToHashSet(StringComparer.Ordinal);
            var entry = owner is null ? graph.Nodes.FirstOrDefault(n => n.Type == Structure.Begin)?.Id : graph.Nodes.Count > 0 ? graph.Nodes[0].Id : null;
            var state = new Dictionary<string, bool>(StringComparer.Ordinal); // false open, true done
            var closing = new SortedSet<int>();

            void Visit(string id)
            {
                state[id] = false;
                for (var i = 0; i < graph.Edges.Count; i++)
                {
                    var edge = graph.Edges[i];
                    if (edge.From != id || !known.Contains(edge.To) || CanvasEdge.IsContainerPort(edge.Port))
                    {
                        continue;
                    }

                    if (state.TryGetValue(edge.To, out var done))
                    {
                        if (!done)
                        {
                            closing.Add(i);
                        }
                    }
                    else
                    {
                        Visit(edge.To);
                    }
                }

                state[id] = true;
            }

            foreach (var id in entry is null ? ids : [entry, .. ids.Where(n => n != entry)])
            {
                if (!state.ContainsKey(id))
                {
                    Visit(id);
                }
            }

            foreach (var i in closing)
            {
                context.Add(graph.Edges[i].From, string.Create(CultureInfo.InvariantCulture, $"{prefix}/edges/{i}"));
            }
        }
    }
}

/// <summary>CNV-208: a container has a body with at least one node; an <c>iteration</c> or <c>loop</c> body has one entry.</summary>
internal sealed class ContainerBodyRule() : CanvasRule("CNV-208", 2, FindingSeverity.Error, true, CanvasKind.Flow)
{
    public override void Check(RuleContext context)
    {
        foreach (var located in context.Tree.All)
        {
            if (context.DescriptorOf(located.Node) is not { Role: NodeRole.Container } descriptor)
            {
                continue;
            }

            var body = located.Node.Body;
            if (body is null || body.Nodes.Count == 0)
            {
                context.Add(located.Node.Id, located.Pointer);
            }
            else if (descriptor.BodyScope is not null && FlowGraph.Of(body).Sources.Count > 1)
            {
                context.Add(located.Node.Id, located.Pointer, ("entries", FlowGraph.Of(body).Sources.Count.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }
}

/// <summary>CNV-209: a conversational flow has a path from <c>begin</c> to a node whose output the person sees (a warning).</summary>
internal sealed class AnswersRule() : CanvasRule("CNV-209", 2, FindingSeverity.Warning, true, CanvasKind.Flow)
{
    public override void Check(RuleContext context)
    {
        var graph = context.Document.Graph;
        if (graph.Nodes.FirstOrDefault(n => n.Type == Structure.Begin) is not { } begin)
        {
            return;
        }

        var mode = begin.Config.ValueKind == JsonValueKind.Object && begin.Config.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "conversational";
        if (mode != "conversational")
        {
            return;
        }

        var reachable = FlowGraph.Of(graph).ReachableFrom(begin.Id);
        if (!graph.Nodes.Any(n => reachable.Contains(n.Id) && Structure.Hint(context.DescriptorOf(n), "answers") == "true"))
        {
            context.Add(begin.Id, Structure.NodePointer(string.Empty, graph, begin.Id));
        }
    }
}

/// <summary>CNV-210: an agent design has exactly one hub, the <c>agent</c> node.</summary>
internal sealed class HubRule() : CanvasRule("CNV-210", 2, FindingSeverity.Error, true, CanvasKind.Agent)
{
    public override void Check(RuleContext context)
    {
        var hubs = context.Document.Nodes.Select((n, i) => (n, i)).Where(x => context.DescriptorOf(x.n) is { Role: NodeRole.Hub }).ToList();
        if (hubs.Count == 0)
        {
            context.Add(null, "/nodes");
        }

        foreach (var (n, i) in hubs.Skip(1))
        {
            context.Add(n.Id, string.Create(CultureInfo.InvariantCulture, $"/nodes/{i}"));
        }
    }
}

/// <summary>CNV-211: every other node of an agent design is connected to the hub, by one edge from it to the hub, and to nothing else.</summary>
internal sealed class AttachmentRule() : CanvasRule("CNV-211", 2, FindingSeverity.Error, true, CanvasKind.Agent)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var hubs = document.Nodes.Where(n => context.DescriptorOf(n) is { Role: NodeRole.Hub }).ToList();
        if (hubs.Count != 1)
        {
            return;
        }

        var hub = hubs[0];
        for (var i = 0; i < document.Nodes.Count; i++)
        {
            var node = document.Nodes[i];
            if (node == hub || context.DescriptorOf(node) is not { } descriptor)
            {
                continue;
            }

            var port = descriptor.Role == NodeRole.Attachment ? Structure.Hint(descriptor, "port") : null;
            var touching = document.Edges.Where(e => e.From == node.Id || e.To == node.Id).ToList();
            if (port is null || touching.Count != 1 || touching[0].From != node.Id || touching[0].To != hub.Id)
            {
                context.Add(node.Id, string.Create(CultureInfo.InvariantCulture, $"/nodes/{i}"));
            }
        }
    }
}

/// <summary>CNV-212: at most one attachment on each of the hub's single ports (the sandbox).</summary>
internal sealed class SingleAttachmentRule() : CanvasRule("CNV-212", 2, FindingSeverity.Error, true, CanvasKind.Agent)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var hubs = document.Nodes.Where(n => context.DescriptorOf(n) is { Role: NodeRole.Hub }).ToList();
        if (hubs.Count != 1)
        {
            return;
        }

        var single = (Structure.Hint(context.DescriptorOf(hubs[0]), "single") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var port in single)
        {
            var on = document.Nodes.Where(n => n != hubs[0] && context.DescriptorOf(n) is { Role: NodeRole.Attachment } d && Structure.Hint(d, "port") == port).ToList();
            foreach (var extra in on.Skip(1))
            {
                context.Add(extra.Id, Structure.NodePointer(string.Empty, document.Graph, extra.Id), ("port", port));
            }
        }
    }
}

/// <summary>CNV-220: a team's nodes and connections fit its pattern (design 03, section 5).</summary>
internal sealed class TeamPatternRule() : CanvasRule("CNV-220", 2, FindingSeverity.Error, true, CanvasKind.Team)
{
    private static readonly Dictionary<string, string?> Heads = new(StringComparer.Ordinal)
    {
        ["supervisor"] = "lead",
        ["handoff"] = "entry",
        ["sequential"] = null,
        ["concurrent"] = "combine",
        ["group"] = "manager",
    };

    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var pattern = document.Settings.ValueKind == JsonValueKind.Object && document.Settings.TryGetProperty("pattern", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        if (pattern is null || !Heads.TryGetValue(pattern, out var head))
        {
            context.Add(null, "/settings/pattern");
            return;
        }

        string? RoleOf(CanvasNode n) => Structure.Hint(context.DescriptorOf(n), "teamRole");
        string Pointer(CanvasNode n) => string.Create(CultureInfo.InvariantCulture, $"/nodes/{document.Nodes.ToList().IndexOf(n)}");
        foreach (var role in new[] { "lead", "entry", "combine", "manager" })
        {
            var nodes = document.Nodes.Where(n => RoleOf(n) == role).ToList();
            var allowed = role == head ? 1 : 0;
            if (role == head && nodes.Count == 0)
            {
                context.Add(null, "/nodes", ("role", role));
            }

            foreach (var extra in nodes.Skip(allowed))
            {
                context.Add(extra.Id, Pointer(extra), ("role", role));
            }
        }

        var graph = FlowGraph.Of(document.Graph);
        if (pattern is "supervisor" or "sequential")
        {
            foreach (var n in document.Nodes.Where(n => graph.Predecessors(n.Id).Count > 1))
            {
                context.Add(n.Id, Pointer(n));
            }
        }

        if (pattern == "sequential")
        {
            foreach (var n in document.Nodes.Where(n => graph.Successors(n.Id).Count > 1))
            {
                context.Add(n.Id, Pointer(n));
            }
        }
    }
}

/// <summary>CNV-221: every member of a team is reachable from its lead or entry.</summary>
internal sealed class TeamReachRule() : CanvasRule("CNV-221", 2, FindingSeverity.Error, true, CanvasKind.Team)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var pattern = document.Settings.ValueKind == JsonValueKind.Object && document.Settings.TryGetProperty("pattern", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var head = pattern switch { "supervisor" => "lead", "handoff" => "entry", _ => null };
        if (head is null || document.Nodes.FirstOrDefault(n => Structure.Hint(context.DescriptorOf(n), "teamRole") == head) is not { } start)
        {
            return;
        }

        var reachable = FlowGraph.Of(document.Graph).ReachableFrom(start.Id);
        foreach (var n in document.Nodes.Where(n => !reachable.Contains(n.Id)))
        {
            context.Add(n.Id, Structure.NodePointer(string.Empty, document.Graph, n.Id));
        }
    }
}

/// <summary>CNV-230: no edge of a context layer joins its ingestion lane and its retrieval lane.</summary>
internal sealed class LaneRule() : CanvasRule("CNV-230", 2, FindingSeverity.Error, true, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        string? LaneOf(string id) => document.Nodes.FirstOrDefault(n => n.Id == id) is { } n ? Structure.Hint(context.DescriptorOf(n), "lane") : null;
        for (var i = 0; i < document.Edges.Count; i++)
        {
            var edge = document.Edges[i];
            if (LaneOf(edge.From) is { } a && LaneOf(edge.To) is { } b && a != b)
            {
                context.Add(edge.From, string.Create(CultureInfo.InvariantCulture, $"/edges/{i}"));
            }
        }
    }
}

/// <summary>CNV-231: along each route (or a dataset without routes) the stages appear in their fixed order, each at most once, with the
/// required ones (<c>parse</c>, <c>chunk</c>, <c>index</c>) present.</summary>
internal sealed class StageOrderRule() : CanvasRule("CNV-231", 2, FindingSeverity.Error, true, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var graph = FlowGraph.Of(document.Graph);
        var byId = document.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string? Hint(string id, string name) => byId.TryGetValue(id, out var n) ? Structure.Hint(context.DescriptorOf(n), name) : null;
        var required = context.Validation.Nodes.Of(CanvasKind.Context).Where(d => Structure.Hint(d, "stageRequired") == "true")
            .Select(d => int.Parse(Structure.Hint(d, "stage")!, CultureInfo.InvariantCulture)).ToList();
        var starts = document.Nodes.Where(n => Hint(n.Id, "route") == "true" || (Hint(n.Id, "source") == "true" && !graph.Successors(n.Id).Any(s => Hint(s, "route") == "true")));
        foreach (var start in starts)
        {
            var orders = new List<int>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var at = First(graph.Successors(start.Id)); at is not null && seen.Add(at); at = First(graph.Successors(at)))
            {
                if (Hint(at, "stage") is { } stage && int.TryParse(stage, NumberStyles.None, CultureInfo.InvariantCulture, out var order))
                {
                    orders.Add(order);
                }
            }

            var ordered = orders.Zip(orders.Skip(1)).All(pair => pair.Second > pair.First);
            static string? First(IReadOnlyList<string> list) => list.Count > 0 ? list[0] : null;
            if (!ordered || required.Any(r => !orders.Contains(r)))
            {
                context.Add(start.Id, Structure.NodePointer(string.Empty, document.Graph, start.Id));
            }
        }
    }
}

/// <summary>CNV-232: of a dataset's routes, exactly one has no condition, and it is the last in the order the compiler tries them, their node ids
/// (T10.3). A condition is a rule (<c>match</c>) or a template's own match kept under <c>extra</c>; a route that uses an existing template has that
/// template's match, which the canvas does not judge.</summary>
internal sealed class LastRouteRule() : CanvasRule("CNV-232", 2, FindingSeverity.Error, false, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        foreach (var dataset in document.Nodes.Where(n => Structure.Hint(context.DescriptorOf(n), "source") == "true"))
        {
            var routes = document.Edges.Where(e => e.From == dataset.Id)
                .Select(e => document.Nodes.FirstOrDefault(n => n.Id == e.To))
                .OfType<CanvasNode>()
                .Where(n => Structure.Hint(context.DescriptorOf(n), "route") == "true")
                .DistinctBy(n => n.Id)
                .OrderBy(n => n.Id, StringComparer.Ordinal)
                .ToList();
            if (routes.Count == 0)
            {
                continue;
            }

            var open = routes.Where(r => !Conditional(r) && !Member(r.Config, "template", JsonValueKind.String)).ToList();
            if (open.Count > 1 || (open.Count == 0 && !routes.Any(r => Member(r.Config, "template", JsonValueKind.String))))
            {
                context.Add(dataset.Id, Structure.NodePointer(string.Empty, document.Graph, dataset.Id), ("open", open.Count.ToString(CultureInfo.InvariantCulture)));
            }
            else if (open.Count == 1 && open[0] != routes[^1])
            {
                context.Add(open[0].Id, Structure.NodePointer(string.Empty, document.Graph, open[0].Id));
            }
        }
    }

    private static bool Conditional(CanvasNode route) =>
        Member(route.Config, "match", JsonValueKind.Object)
        || (route.Config.ValueKind == JsonValueKind.Object && route.Config.TryGetProperty("extra", out var extra) && Member(extra, "match", JsonValueKind.Object));

    private static bool Member(JsonElement config, string name, JsonValueKind kind) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) && value.ValueKind == kind;
}

/// <summary>CNV-233: a context layer has a dataset, and every route starts at one.</summary>
internal sealed class DatasetRule() : CanvasRule("CNV-233", 2, FindingSeverity.Error, true, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var graph = FlowGraph.Of(document.Graph);
        string? Hint(CanvasNode n, string name) => Structure.Hint(context.DescriptorOf(n), name);
        if (!document.Nodes.Any(n => Hint(n, "source") == "true"))
        {
            context.Add(null, "/nodes");
        }

        foreach (var route in document.Nodes.Where(n => Hint(n, "route") == "true"))
        {
            if (!graph.Predecessors(route.Id).Any(p => document.Nodes.FirstOrDefault(n => n.Id == p) is { } source && Hint(source, "source") == "true"))
            {
                context.Add(route.Id, Structure.NodePointer(string.Empty, document.Graph, route.Id));
            }
        }
    }
}

/// <summary>CNV-234: a route's rule says only what a template's <c>match</c> can (T10.3): the media type equal to one or in a list, the path matching a
/// glob's pattern, and metadata conditions by the operators of Prism-RAG's filter, under the rule's <c>all</c> or one group of <c>any</c>. Each other
/// part, which the compiler would leave out of the template and so take more documents than drawn, is reported where it is.</summary>
internal sealed class RouteRuleRule() : CanvasRule("CNV-234", 2, FindingSeverity.Error, false, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        foreach (var route in document.Nodes.Where(n => Structure.Hint(context.DescriptorOf(n), "route") == "true"))
        {
            if (route.Config.ValueKind != JsonValueKind.Object || !route.Config.TryGetProperty("match", out var rule) || rule.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var unexpressed = new List<string>();
            _ = Compilation.ContextCompiler.Builder.Match(rule, unexpressed);
            var at = Structure.NodePointer(string.Empty, document.Graph, route.Id) + "/config/match";
            foreach (var pointer in unexpressed)
            {
                context.Add(route.Id, at + pointer);
            }
        }
    }
}
