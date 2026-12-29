using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Nodes;

/// <summary>The conformance cases every node type must pass, Studio's and an extension's alike (T5.3, <c>NodeTypeContractTests</c>): a
/// well-formed id and category, a configuration schema that is a schema whose defaults satisfy it and whose annotations are known, ports
/// and values that are unique and typed, and pointers that point at arrays of the schema.</summary>
public static partial class NodeDescriptorRules
{
    private static readonly HashSet<string> SchemaTypes = new(StringComparer.Ordinal) { "object", "array", "string", "number", "integer", "boolean", "null" };

    /// <summary>What is wrong with one descriptor; empty when it conforms.</summary>
    public static IReadOnlyList<string> Check(NodeDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var faults = new List<string>();
        void Fault(string text) => faults.Add($"{descriptor.TypeId}: {text}");

        if (!TypeIdPattern().IsMatch(descriptor.TypeId))
        {
            Fault("the type id is lower case letters, digits, '-' and '.', and starts with a letter");
        }

        if (string.IsNullOrWhiteSpace(descriptor.DisplayName))
        {
            Fault("it has no display name");
        }

        if (!NodeCategories.All.Any(c => c.Id == descriptor.Category))
        {
            Fault($"the category '{descriptor.Category}' is not one the catalogue knows");
        }

        if (descriptor.Kinds.Count == 0 || descriptor.Kinds.Distinct().Count() != descriptor.Kinds.Count)
        {
            Fault("it names each kind it belongs to once, and at least one");
        }

        if (string.IsNullOrWhiteSpace(descriptor.TypeVersion) || string.IsNullOrWhiteSpace(descriptor.Provider))
        {
            Fault("it has a type version and a provider");
        }

        CheckSchema(descriptor, Fault);
        CheckPorts(descriptor, Fault);
        CheckValues(descriptor, Fault);
        CheckRole(descriptor, Fault);
        return faults;
    }

    /// <summary>What is wrong with a set of descriptors together: each one's faults, and an attachment's port that no hub of its kind has.</summary>
    public static IReadOnlyList<string> Check(IReadOnlyList<NodeDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var faults = descriptors.SelectMany(Check).ToList();
        foreach (var attachment in descriptors.Where(d => d.Role == NodeRole.Attachment && d.Kinds.Contains(CanvasKind.Agent)))
        {
            var port = attachment.UiHints.GetValueOrDefault("port");
            var hubs = descriptors.Where(d => d.Role == NodeRole.Hub && d.Kinds.Contains(CanvasKind.Agent)).ToList();
            if (port is null || !hubs.Any(h => h.Inputs.Any(i => i.Name == port)))
            {
                faults.Add($"{attachment.TypeId}: an attachment names, in uiHints.port, a port of the agent canvas's hub");
            }
        }

        return faults;
    }

    private static void CheckSchema(NodeDescriptor descriptor, Action<string> fault)
    {
        var schema = descriptor.ConfigSchema;
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "object")
        {
            fault("its configuration schema is an object schema");
            return;
        }

        foreach (var problem in SchemaAnnotations.Check(schema))
        {
            fault($"at '{problem.Pointer}', {problem.Message}");
        }

        Walk(schema, string.Empty, fault);
    }

    // Each subschema: its types are JSON Schema's, its required members exist, and its default satisfies it.
    private static void Walk(JsonElement schema, string pointer, Action<string> fault)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            fault($"at '{pointer}', a schema is an object");
            return;
        }

        if (schema.TryGetProperty("type", out var type))
        {
            var types = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()).ToList() : [type.GetString()];
            if (types.Count == 0 || types.Any(t => t is null || !SchemaTypes.Contains(t)))
            {
                fault($"at '{pointer}', the type is one of JSON Schema's");
            }
        }

        if (schema.TryGetProperty("default", out var defaultValue) && PlanSchema.Validate(schema, defaultValue) is { Count: > 0 } broken)
        {
            fault($"at '{pointer}', the default does not satisfy the schema: {broken[0].Message}");
        }

        var properties = schema.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var name in required.EnumerateArray().Select(r => r.GetString()))
            {
                if (properties.ValueKind != JsonValueKind.Object || name is null || !properties.TryGetProperty(name, out _))
                {
                    fault($"at '{pointer}', the required member '{name}' is not one of its properties");
                }
            }
        }

        if (properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                Walk(property.Value, pointer + "/" + property.Name, fault);
            }
        }

        if (schema.TryGetProperty("items", out var items))
        {
            Walk(items, pointer + "/*", fault);
        }
    }

    private static void CheckPorts(NodeDescriptor descriptor, Action<string> fault)
    {
        foreach (var (name, ports) in new[] { ("input", descriptor.Inputs), ("output", descriptor.Outputs) })
        {
            if (ports.Any(port => string.IsNullOrWhiteSpace(port.Name) || port.Name.Contains(':', StringComparison.Ordinal)))
            {
                fault($"an {name} port has a name, without a colon, which is a container's own");
            }

            if (ports.Select(port => port.Name).Distinct(StringComparer.Ordinal).Count() != ports.Count)
            {
                fault($"its {name} ports have unique names");
            }
        }

        if (descriptor.RequestPorts.Any(r => r is not (NodeRequestKinds.Input or NodeRequestKinds.Approval or NodeRequestKinds.Wait)))
        {
            fault("its request ports are input, approval or wait");
        }

        foreach (var (name, pointer) in new[] { ("configured outputs", descriptor.ConfiguredOutputs), ("configured values", descriptor.ConfiguredValues) })
        {
            if (pointer is not null && !PointsAtArray(descriptor.ConfigSchema, pointer))
            {
                fault($"its {name} point at an array of its configuration schema");
            }
        }
    }

    private static void CheckValues(NodeDescriptor descriptor, Action<string> fault)
    {
        foreach (var (name, values) in new[] { ("output", descriptor.OutputValues), ("body", descriptor.BodyValues) })
        {
            if (values.Any(v => !ValueNamePattern().IsMatch(v.Name)))
            {
                fault($"its {name} values are named as references are: a letter or '_', then letters, digits and '_'");
            }

            if (values.Any(v => !NodeValueTypes.All.Contains(v.Type)))
            {
                fault($"its {name} values have the types of L03, section 2.4");
            }

            if (values.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != values.Count)
            {
                fault($"its {name} values have unique names");
            }
        }
    }

    private static void CheckRole(NodeDescriptor descriptor, Action<string> fault)
    {
        if (descriptor.BodyScope is not null && (descriptor.Role != NodeRole.Container || descriptor.BodyScope is not ("loop" or "item")))
        {
            fault("a body scope, loop or item, belongs to a container");
        }

        if (descriptor.BodyScope is null && descriptor.BodyValues.Count > 0)
        {
            fault("body values need a body scope");
        }

        var allowed = descriptor.Role switch
        {
            NodeRole.Hub => [CanvasKind.Agent],
            NodeRole.Attachment => [CanvasKind.Agent, CanvasKind.Context],
            NodeRole.Member => [CanvasKind.Team],
            NodeRole.Container => [CanvasKind.Flow],
            NodeRole.Stage => [CanvasKind.Context],
            _ => Enum.GetValues<CanvasKind>(),
        };

        if (descriptor.Kinds.Any(k => !allowed.Contains(k)))
        {
            fault($"the role {descriptor.Role} belongs to the kinds {string.Join(", ", allowed.Select(CanvasSchema.Name))}");
        }
    }

    private static bool PointsAtArray(JsonElement schema, string pointer)
    {
        var at = schema;
        foreach (var segment in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!at.TryGetProperty("properties", out var properties) || !properties.TryGetProperty(segment, out at))
            {
                return false;
            }
        }

        return at.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "array";
    }

    [GeneratedRegex("^[a-z][a-z0-9.-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TypeIdPattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ValueNamePattern();
}
