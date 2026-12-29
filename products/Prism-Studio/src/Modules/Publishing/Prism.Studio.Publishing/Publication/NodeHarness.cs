using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Publishing.Publication;

/// <summary>A node of a flow cut out to run alone (L09, section 3.11): the one-node flow and the message its run starts with.</summary>
/// <param name="Document">The flow: the draft's begin, then the node, which ends it.</param>
/// <param name="Query">The run's message, <c>sys.query</c>.</param>
public sealed record NodeHarnessDocument(CanvasDocument Document, string Query);

/// <summary>
/// Cuts a node out of a flow's draft so that it runs alone (T6.6; L09, section 3.11): a flow of the draft's begin and the node, whose input is given as the
/// values of what its configuration refers to, by reference root. Each root other than <c>sys</c>, <c>conv</c> and <c>env</c> (another node's id, a
/// container's <c>loop</c> or <c>item</c>) becomes a conversation variable of the flow whose default is the value given, null when none is, and the
/// node's references to it are rewritten to that variable; its templates are otherwise kept, so that the node runs as its draft says. The values under
/// <c>conv</c> become the defaults of the variables the draft declares; <c>sys.query</c>, or else the <c>query</c> of the begin node's value, is the
/// run's message. An error branch, which leads out of the node, becomes a failure. Begin and containers do not run alone.
/// </summary>
public static class NodeHarness
{
    /// <summary>The code of a node that cannot run alone, or of a design that is not a flow (422).</summary>
    public const string NotRunnable = "studio.node.not_runnable";

    private const string ErrorPolicyProperty = "onError";

    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

    /// <summary>The flow that runs <paramref name="nodeId"/> of <paramref name="document"/> alone with <paramref name="input"/>.</summary>
    /// <param name="document">The draft.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="input">The values of what the node refers to, by reference root; null or undefined for none.</param>
    /// <param name="catalogue">The node catalogue, which says which types are containers.</param>
    public static Result<NodeHarnessDocument> Build(CanvasDocument document, string nodeId, JsonElement input, NodeCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(nodeId);
        ArgumentNullException.ThrowIfNull(catalogue);
        if (document.Kind != CanvasKind.Flow)
        {
            return Refused("Only a node of a flow runs alone; run an agent or a team whole with draft:run.");
        }

        if (input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            input = JsonSerializer.SerializeToElement(new Dictionary<string, object>());
        }
        else if (input.ValueKind != JsonValueKind.Object)
        {
            return Field("input", "The input is an object of values by reference root, such as { \"lookup\": { \"body\": ... } }.");
        }

        foreach (var scope in new[] { VariableRoots.System, VariableRoots.Conversation })
        {
            if (input.TryGetProperty(scope, out var values) && values.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            {
                return Field($"input.{scope}", $"The input's {scope} is an object of values by name.");
            }
        }

        if (Find(document.Nodes, nodeId) is not { } node)
        {
            return StudioErrors.Create(StudioErrors.NotFound, $"The draft has no node '{nodeId}'.") with { Fields = [new FieldError("node", "unknown", $"The draft has no node '{nodeId}'.")] };
        }

        if (node.Type == "begin")
        {
            return Refused("Begin starts a run and does not run alone; run the draft with draft:run.");
        }

        if (node.Body is not null || catalogue.Find(node.Type, CanvasKind.Flow)?.Role == NodeRole.Container)
        {
            return Refused($"'{nodeId}' is a container, whose body is other nodes; run those alone, or the draft with draft:run.");
        }

        // The roots the node reads that the one-node flow does not have, each to a conversation variable of its own.
        var declared = document.Variables.Conversation.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in References(node.Config).Select(r => r.Root).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (root is VariableRoots.System or VariableRoots.Conversation or VariableRoots.Environment)
            {
                continue;
            }

            var alias = "in_" + root.Replace('-', '_');
            for (var n = 2; declared.Contains(alias) || aliases.ContainsValue(alias); n++)
            {
                alias = $"in_{root.Replace('-', '_')}_{n.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            }

            aliases[root] = alias;
        }

        var conv = input.TryGetProperty(VariableRoots.Conversation, out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
        var variables = document.Variables.Conversation
            .Select(v => conv.ValueKind == JsonValueKind.Object && conv.TryGetProperty(v.Key, out var given) ? v with { Default = given.Clone() } : v)
            .Concat(aliases.Select(a =>
            {
                var value = input.TryGetProperty(a.Key, out var given) ? given.Clone() : Null;
                return new CanvasVariable(a.Value, TypeOf(value), value);
            }))
            .ToList();

        var config = Rewrite(JsonNode.Parse(node.Config.ValueKind == JsonValueKind.Undefined ? "{}" : node.Config.GetRawText()), aliases);
        if (config is JsonObject settings && settings[ErrorPolicyProperty] is JsonObject onError
            && onError["action"] is JsonValue action && action.TryGetValue<string>(out var then) && then == "branch")
        {
            onError["action"] = "fail";
        }

        var begin = document.Nodes.FirstOrDefault(n => n.Type == "begin");
        var beginId = begin?.Id ?? (nodeId == "begin" ? "start" : "begin");
        var beginConfig = new JsonObject();
        if (begin is not null && begin.Config.ValueKind == JsonValueKind.Object && begin.Config.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String)
        {
            beginConfig["mode"] = mode.GetString();
        }

        var harness = new CanvasDocument
        {
            Kind = CanvasKind.Flow,
            Settings = document.Settings,
            Variables = document.Variables with { Conversation = variables },
            Nodes =
            [
                new CanvasNode(beginId, "begin") { Name = begin?.Name, Config = JsonSerializer.SerializeToElement(beginConfig) },
                node with { Config = JsonSerializer.SerializeToElement(config), Body = null },
            ],
            Edges = [new CanvasEdge(beginId, nodeId)],
        };
        return new NodeHarnessDocument(harness, Query(input, beginId));
    }

    // sys.query as given, or else the query begin gave in an earlier run, which a trace records as its output.
    private static string Query(JsonElement input, string beginId)
    {
        if (input.TryGetProperty(VariableRoots.System, out var system) && system.ValueKind == JsonValueKind.Object
            && system.TryGetProperty("query", out var query) && query.ValueKind == JsonValueKind.String)
        {
            return query.GetString()!;
        }

        return input.TryGetProperty(beginId, out var begin) && begin.ValueKind == JsonValueKind.Object && begin.TryGetProperty("query", out var given)
            && given.ValueKind == JsonValueKind.String
            ? given.GetString()!
            : string.Empty;
    }

    // A node anywhere in the graph, inside containers' bodies too.
    private static CanvasNode? Find(IEnumerable<CanvasNode> nodes, string id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id)
            {
                return node;
            }

            if (node.Body is { } body && Find(body.Nodes, id) is { } inner)
            {
                return inner;
            }
        }

        return null;
    }

    // Every reference of a configuration's texts.
    private static IEnumerable<VariableReference> References(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => ReferenceParser.Parse(value.GetString()!).References,
        JsonValueKind.Object => value.EnumerateObject().SelectMany(p => References(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().SelectMany(References),
        _ => [],
    };

    // A configuration with each reference to an aliased root rewritten to its conversation variable: {{lookup.body}} to {{conv.in_lookup.body}}.
    private static JsonNode? Rewrite(JsonNode? value, IReadOnlyDictionary<string, string> aliases)
    {
        switch (value)
        {
            case JsonObject properties:
                foreach (var name in properties.Select(p => p.Key).ToList())
                {
                    properties[name] = Rewrite(properties[name], aliases);
                }

                return properties;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    items[i] = Rewrite(items[i], aliases);
                }

                return items;
            case JsonValue text when text.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(RewriteText(text.GetValue<string>(), aliases));
            default:
                return value;
        }
    }

    private static string RewriteText(string text, IReadOnlyDictionary<string, string> aliases)
    {
        var rewritten = text;
        foreach (var reference in ReferenceParser.Parse(text).References.Where(r => aliases.ContainsKey(r.Root)).OrderByDescending(r => r.Position))
        {
            if (reference.Position + reference.Root.Length <= rewritten.Length
                && string.CompareOrdinal(rewritten, reference.Position, reference.Root, 0, reference.Root.Length) == 0)
            {
                rewritten = string.Concat(rewritten.AsSpan(0, reference.Position), $"{VariableRoots.Conversation}.{aliases[reference.Root]}",
                    rewritten.AsSpan(reference.Position + reference.Root.Length));
            }
        }

        return rewritten;
    }

    private static string TypeOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => NodeValueTypes.String,
        JsonValueKind.Number => NodeValueTypes.Number,
        JsonValueKind.True or JsonValueKind.False => NodeValueTypes.Boolean,
        JsonValueKind.Object => NodeValueTypes.Object,
        JsonValueKind.Array => NodeValueTypes.Array,
        _ => NodeValueTypes.Any,
    };

    private static Error Refused(string message) =>
        new Error(NotRunnable, message, ErrorKind.Unprocessable) { Fields = [new FieldError("node", "not_runnable", message)] };

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}
