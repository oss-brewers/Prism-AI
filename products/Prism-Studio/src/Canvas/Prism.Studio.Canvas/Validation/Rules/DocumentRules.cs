using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Validation.Rules;

/// <summary>The document as sent, for pass 1: its graphs and nodes, read without assuming they are well formed.</summary>
internal static partial class Raw
{
    public static readonly string[] Kinds = ["agent", "team", "flow", "context"];

    /// <summary>The document has a known kind and arrays of nodes and edges: the other checks of pass 1 need it (as the client's do).</summary>
    public static bool Shaped(JsonObject json) =>
        json["kind"] is JsonValue kind && kind.TryGetValue<string>(out var k) && Kinds.Contains(k) && json["nodes"] is JsonArray && json["edges"] is JsonArray;

    public static IEnumerable<(JsonObject Graph, string Prefix)> Graphs(JsonObject graph, string prefix = "")
    {
        yield return (graph, prefix);
        if (graph["nodes"] is JsonArray nodes)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is JsonObject node && node["body"] is JsonObject body)
                {
                    foreach (var inner in Graphs(body, string.Create(CultureInfo.InvariantCulture, $"{prefix}/nodes/{i}/body")))
                    {
                        yield return inner;
                    }
                }
            }
        }
    }

    public static IEnumerable<(JsonNode? Node, string Pointer, int Depth)> Nodes(JsonObject graph, string prefix = "", int depth = 1)
    {
        if (graph["nodes"] is not JsonArray nodes)
        {
            yield break;
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            var pointer = string.Create(CultureInfo.InvariantCulture, $"{prefix}/nodes/{i}");
            yield return (nodes[i], pointer, depth);
            if (nodes[i] is JsonObject node && node["body"] is JsonObject body)
            {
                foreach (var inner in Nodes(body, pointer + "/body", depth + 1))
                {
                    yield return inner;
                }
            }
        }
    }

    public static string? Text(JsonNode? node, string member) =>
        node is JsonObject obj && obj[member] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    public static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    public static partial Regex KeyPattern();
}

/// <summary>CNV-101: the document matches the JSON Schema of 2.0. The client's checks first (a known kind, arrays of nodes and edges, string
/// ids, types and ends); then each fault of the schema at a place those do not cover.</summary>
internal sealed class DocumentSchemaRule() : CanvasRule("CNV-101", 1, FindingSeverity.Error, clientSide: true)
{
    private static readonly HashSet<string> Covered = new(StringComparer.Ordinal) { "id", "type", "from", "to" };

    public override void Check(RuleContext context)
    {
        var json = context.Json;
        if (!Raw.Shaped(json))
        {
            context.Add(null, string.Empty);
            return;
        }

        var flagged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (graph, prefix) in Raw.Graphs(json))
        {
            var edges = graph["edges"] as JsonArray ?? [];
            for (var i = 0; i < edges.Count; i++)
            {
                if (Raw.Text(edges[i], "from") is null || Raw.Text(edges[i], "to") is null)
                {
                    var pointer = string.Create(CultureInfo.InvariantCulture, $"{prefix}/edges/{i}");
                    flagged.Add(pointer);
                    context.Add(null, pointer);
                }
            }
        }

        foreach (var (node, pointer, _) in Raw.Nodes(json))
        {
            if (Raw.Text(node, "id") is null || Raw.Text(node, "type") is null)
            {
                flagged.Add(pointer);
                context.Add(null, pointer);
            }
        }

        foreach (var fault in CanvasSchema.CheckDocument(JsonSerializer.SerializeToElement(json)))
        {
            var last = fault.Pointer[(fault.Pointer.LastIndexOf('/') + 1)..];
            var parent = fault.Pointer[..Math.Max(0, fault.Pointer.LastIndexOf('/'))];
            if (fault.Pointer is "" or "/kind" or "/nodes" or "/edges" or "/schemaVersion" || flagged.Contains(parent) || (Covered.Contains(last) && flagged.Contains(parent)))
            {
                continue;
            }

            if (Covered.Contains(last))
            {
                continue;
            }

            context.Add(null, fault.Pointer, ("fault", fault.Message));
        }
    }
}

/// <summary>CNV-102: <c>schemaVersion</c> is one this library reads.</summary>
internal sealed class SchemaVersionRule() : CanvasRule("CNV-102", 1, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        var version = context.Json["schemaVersion"];
        if (!(version is JsonValue v && v.TryGetValue<string>(out var s) && s == CanvasDocument.CurrentSchemaVersion))
        {
            context.Add(null, "/schemaVersion", ("version", version is JsonValue text && text.TryGetValue<string>(out var t) ? t : version?.ToJsonString() ?? "undefined"));
        }
    }
}

/// <summary>CNV-103: node ids are unique in the whole document, bodies included, match the id pattern, and are not a reserved root.</summary>
internal sealed class NodeIdRule() : CanvasRule("CNV-103", 1, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        if (!Raw.Shaped(context.Json))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (node, pointer, _) in Raw.Nodes(context.Json))
        {
            if (Raw.Text(node, "id") is not { } id || Raw.Text(node, "type") is null)
            {
                continue;
            }

            if (!Raw.IdPattern().IsMatch(id) || VariableRoots.All.Contains(id) || !seen.Add(id))
            {
                context.Add(id, pointer + "/id", ("id", id));
            }

            seen.Add(id);
        }
    }
}

/// <summary>CNV-104: at most 1,000 nodes, 4,000 edges, nesting of 6, and 2 MB in canonical form.</summary>
internal sealed class SizeRule() : CanvasRule("CNV-104", 1, FindingSeverity.Error, clientSide: true)
{
    public const int Nodes = 1000, Edges = 4000, Nesting = 6, Bytes = 2 * 1024 * 1024;

    public override void Check(RuleContext context)
    {
        if (!Raw.Shaped(context.Json))
        {
            return;
        }

        var count = 0;
        foreach (var (node, pointer, depth) in Raw.Nodes(context.Json))
        {
            count++;
            if (depth > Nesting && Raw.Text(node, "id") is { } id && Raw.Text(node, "type") is not null)
            {
                context.Add(id, pointer);
            }
        }

        var edges = Raw.Graphs(context.Json).Sum(g => (g.Graph["edges"] as JsonArray)?.Count ?? 0);
        if (count > Nodes || edges > Edges || Size(context.Json) > Bytes)
        {
            context.Add(null, string.Empty);
        }
    }

    private static long Size(JsonObject json)
    {
        try
        {
            return Canonical.Bytes(json, CanonicalForm.CanvasDocument).LongLength;
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }
}

/// <summary>CNV-105: variable keys are unique in their scope and match the name pattern.</summary>
internal sealed class VariableKeyRule() : CanvasRule("CNV-105", 1, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        if (!Raw.Shaped(context.Json))
        {
            return;
        }

        foreach (var scope in new[] { "conversation", "environment" })
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var entries = context.Json["variables"]?[scope] as JsonArray ?? [];
            for (var i = 0; i < entries.Count; i++)
            {
                var key = Raw.Text(entries[i], "key");
                if (key is null || !Raw.KeyPattern().IsMatch(key) || !keys.Add(key))
                {
                    context.Add(null, string.Create(CultureInfo.InvariantCulture, $"/variables/{scope}/{i}"), ("key", key ?? "undefined"));
                }
            }
        }
    }
}

/// <summary>CNV-106: a secret environment entry has a <c>credential</c> and no <c>value</c>; a plain one has no <c>credential</c>.</summary>
internal sealed class SecretEntryRule() : CanvasRule("CNV-106", 1, FindingSeverity.Error, clientSide: true)
{
    public override void Check(RuleContext context)
    {
        if (!Raw.Shaped(context.Json))
        {
            return;
        }

        var entries = context.Json["variables"]?["environment"] as JsonArray ?? [];
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not JsonObject entry)
            {
                continue;
            }

            var secret = entry["secret"] is JsonValue s && s.GetValueKind() == JsonValueKind.True;
            var bad = secret ? !entry.ContainsKey("credential") || entry.ContainsKey("value") : entry.ContainsKey("credential");
            if (bad)
            {
                context.Add(null, string.Create(CultureInfo.InvariantCulture, $"/variables/environment/{i}"), ("key", Raw.Text(entry, "key") ?? "undefined"));
            }
        }
    }
}

/// <summary>CNV-107: <c>settings</c> matches the schema of the document's kind.</summary>
internal sealed class SettingsRule() : CanvasRule("CNV-107", 1, FindingSeverity.Error, clientSide: false)
{
    public override void Check(RuleContext context)
    {
        if (!Raw.Shaped(context.Json) || context.Json["settings"] is not JsonObject settings)
        {
            return;
        }

        var kind = Enum.GetValues<CanvasKind>().First(k => CanvasSchema.Name(k) == Raw.Text(context.Json, "kind"));
        foreach (var fault in CanvasSchema.CheckSettings(kind, JsonSerializer.SerializeToElement(settings)))
        {
            context.Add(null, fault.Pointer, ("fault", fault.Message));
        }
    }
}
