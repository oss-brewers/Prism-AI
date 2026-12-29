using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;

namespace Prism.Studio.Plans;

/// <summary>Reads a flow plan (T6.2): its schema, edges that join nodes of their own graph, and, where the runtime pack says which, the node
/// type versions it supports. What breaks any is refused with its path.</summary>
public static class FlowPlanReader
{
    /// <summary>Reads a plan.</summary>
    /// <param name="utf8">Its bytes.</param>
    /// <param name="supported">The type versions the runtime pack supports, by type; null to check none.</param>
    /// <exception cref="PlanFormatException">The plan breaks its schema, an edge, or names a type version the pack does not support.</exception>
    public static FlowPlan Read(ReadOnlySpan<byte> utf8, IReadOnlyDictionary<string, IReadOnlySet<string>>? supported = null)
    {
        var errors = Validate(utf8, supported);
        if (errors.Count > 0)
        {
            throw new PlanFormatException(FlowPlan.Schema, errors);
        }

        return JsonSerializer.Deserialize<FlowPlan>(utf8, PlanJson.Options)!;
    }

    /// <summary>The places where a plan breaks its schema or its graph; empty when it holds.</summary>
    public static IReadOnlyList<PlanError> Validate(ReadOnlySpan<byte> utf8, IReadOnlyDictionary<string, IReadOnlySet<string>>? supported = null)
    {
        JsonElement plan;
        try
        {
            plan = JsonElement.Parse(utf8);
        }
        catch (JsonException exception)
        {
            return [new PlanError("$", $"is not JSON: {exception.Message}")];
        }

        var errors = PlanSchema.Validate(PlanSchema.Of(FlowPlan.Schema), plan).ToList();
        if (errors.Count == 0 && plan.TryGetProperty("graph", out var graph))
        {
            Graph(graph, "$.graph", supported, errors);
        }

        return errors;
    }

    private static void Graph(JsonElement graph, string path, IReadOnlyDictionary<string, IReadOnlySet<string>>? supported, List<PlanError> errors)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var node in graph.GetProperty("nodes").EnumerateArray())
        {
            var at = $"{path}.nodes[{index++}]";
            var id = node.GetProperty("id").GetString()!;
            if (!ids.Add(id))
            {
                errors.Add(new PlanError($"{at}.id", $"'{id}' is the id of another node of this graph"));
            }

            var type = node.GetProperty("type").GetString()!;
            var version = node.GetProperty("typeVersion").GetString()!;
            if (supported is not null && (!supported.TryGetValue(type, out var versions) || !versions.Contains(version)))
            {
                errors.Add(new PlanError($"{at}.typeVersion", $"version {version} of '{type}' is not one this runtime pack supports"));
            }

            if (node.TryGetProperty("body", out var body))
            {
                Graph(body, $"{at}.body", supported, errors);
            }
        }

        index = 0;
        foreach (var edge in graph.GetProperty("edges").EnumerateArray())
        {
            var at = $"{path}.edges[{index++}]";
            foreach (var end in new[] { "from", "to" })
            {
                if (!ids.Contains(edge.GetProperty(end).GetString()!))
                {
                    errors.Add(new PlanError($"{at}.{end}", $"names no node of this graph: '{edge.GetProperty(end).GetString()}'"));
                }
            }
        }
    }
}

/// <summary>Writes a flow plan as its canonical bytes (L03, section 1): the content of its artefact.</summary>
public static class FlowPlanWriter
{
    /// <summary>The canonical bytes of a plan.</summary>
    public static byte[] Write(FlowPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Canonical.Bytes(JsonSerializer.SerializeToNode(plan, PlanJson.Options));
    }
}
