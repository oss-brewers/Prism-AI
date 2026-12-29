using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;

namespace Prism.Studio.Plans;

/// <summary>Reads an agent plan (T2.1; L01, section 5.1): its schema version first, then the JSON Schema of <c>prism.studio/agent/1</c>,
/// then the rules a schema cannot say, each error with its place.</summary>
public static class AgentPlanReader
{
    /// <summary>Reads a plan.</summary>
    /// <exception cref="PlanFormatException">The plan is not a valid <c>prism.studio/agent/1</c>.</exception>
    public static AgentPlan Read(ReadOnlySpan<byte> utf8)
    {
        var errors = Validate(utf8, out var document);
        using (document)
        {
            if (errors.Count > 0)
            {
                throw new PlanFormatException(AgentPlan.Schema, errors);
            }

            return document!.RootElement.Deserialize<AgentPlan>(PlanJson.Options)!;
        }
    }

    /// <summary>The errors of a plan; empty when it reads.</summary>
    public static IReadOnlyList<PlanError> Validate(ReadOnlySpan<byte> utf8)
    {
        var errors = Validate(utf8, out var document);
        document?.Dispose();
        return errors;
    }

    private static List<PlanError> Validate(ReadOnlySpan<byte> utf8, out JsonDocument? document)
    {
        document = null;
        try
        {
            document = JsonDocument.Parse(utf8.ToArray());
        }
        catch (JsonException exception)
        {
            return [new PlanError("$", $"is not JSON: {exception.Message}")];
        }

        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("plan", out var plan) && plan.ValueKind == JsonValueKind.String
            && plan.GetString() is { } schema && schema != AgentPlan.Schema)
        {
            return [new PlanError("$.plan", schema.StartsWith("prism.studio/agent/", StringComparison.Ordinal)
                ? $"is {schema}; this Studio reads {AgentPlan.Schema}"
                : $"is {schema}, not an agent plan")];
        }

        var errors = PlanSchema.Validate(PlanSchema.Of(AgentPlan.Schema), root).ToList();
        if (errors.Count == 0)
        {
            errors.AddRange(Rules(root));
        }

        return errors;
    }

    // What the schema cannot say.
    private static IEnumerable<PlanError> Rules(JsonElement root)
    {
        if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Object && output.GetProperty("mode").GetString() == "schema")
        {
            foreach (var part in new[] { "name", "schema" })
            {
                if (!output.TryGetProperty(part, out var value) || value.ValueKind == JsonValueKind.Null)
                {
                    yield return new PlanError($"$.output.{part}", "is required when the mode is schema");
                }
            }
        }

        if (root.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var tool in tools.EnumerateArray())
            {
                var name = tool.GetProperty("descriptor").GetProperty("name").GetString()!;
                if (!seen.Add(name))
                {
                    yield return new PlanError($"$.tools[{index}].descriptor.name", $"\"{name}\" is the name of an earlier tool");
                }

                index++;
            }
        }

        foreach (var part in new[] { "delegates", "handoffs" })
        {
            if (root.TryGetProperty(part, out var targets) && targets.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var target in targets.EnumerateArray())
                {
                    if (!ArtefactNames.IsPinned(target.GetProperty("agent").GetString()))
                    {
                        yield return new PlanError($"$.{part}[{index}].agent", "must be a pinned name (L05, section 3.3)");
                    }

                    index++;
                }
            }
        }
    }
}

/// <summary>Writes an agent plan as its canonical bytes (L03, section 1): the bytes a version is the hash of, and the content of its artefact.</summary>
public static class AgentPlanWriter
{
    /// <summary>The canonical bytes of a plan.</summary>
    public static byte[] Write(AgentPlan plan) => Canonical.Bytes(Node(plan));

    internal static JsonNode Node(AgentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.SerializeToNode(plan, PlanJson.Options)!;
    }
}

/// <summary>An agent artefact's version (design 04, section 2; STU-DEP-5): the SHA-256 of the workspace's slug and the canonical plan, so that
/// equal plans of one workspace have one version and the same plan in two workspaces has two.</summary>
public static class AgentPlanVersion
{
    /// <summary>The version of a plan in a workspace: 64 lower-case hexadecimal digits.</summary>
    public static string Of(WorkspaceId workspace, AgentPlan plan) => Canonical.HashFor(workspace, AgentPlanWriter.Node(plan));
}
