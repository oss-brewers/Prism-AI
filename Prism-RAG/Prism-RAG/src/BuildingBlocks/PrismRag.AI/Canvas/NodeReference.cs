using System.Globalization;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Canvas;

/// <summary>
/// The reference of the node types (WP-6.17), written from their descriptors so that it says what the catalogue says:
/// for each type, what it does, its ports, the values it writes, its settings and, for a container, its body's
/// variables. The documentation's <c>reference/nodes.md</c> is this page.
/// </summary>
public static class NodeReference
{
    /// <summary>The page, in Markdown: the types of agent canvases, then those of pipelines, then those of both, each by name.</summary>
    /// <param name="descriptors">The descriptors of the node types; one per type id and category.</param>
    public static string Render(IEnumerable<NodeDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var all = descriptors.Where(descriptor => !Hidden(descriptor)).ToList();
        var page = new StringBuilder();
        page.Append("# Node reference\n\n");
        page.Append("**Level:** Intermediate → Advanced · **Status:** Available now — generated from the node types' descriptors; a test fails when this page and the catalogue differ\n\n");
        page.Append("## In short\n\n");
        page.Append("Every node type a canvas can use, as the catalogue (`GET /api/v1/catalog/nodes`) describes it: what it does, the ports an edge leaves from, the values later nodes reference as `{{nodeId.name}}`, and its settings. A container's body reads its own variables as `{{loop.name}}` or `{{item.name}}`.\n\n");
        foreach (var (category, title) in new[] { (NodeCategory.Agent, "Agent canvases"), (NodeCategory.Ingestion, "Ingestion pipelines"), (NodeCategory.Shared, "Both kinds of canvas") })
        {
            var types = all.Where(descriptor => descriptor.Category == category).OrderBy(descriptor => descriptor.DisplayName, StringComparer.Ordinal).ThenBy(descriptor => descriptor.TypeId, StringComparer.Ordinal).ToList();
            if (types.Count == 0)
            {
                continue;
            }

            page.Append("## ").Append(title).Append("\n\n");
            foreach (var type in types)
            {
                Type(page, type);
            }
        }

        return page.ToString();
    }

    // The canvas never shows a type its hints hide, such as the run service's debug seed.
    private static bool Hidden(NodeDescriptor descriptor) => descriptor.UiHints.TryGetValue(DebugSeedNodeFactory.HiddenHint, out var hidden) && hidden == "true";

    private static void Type(StringBuilder page, NodeDescriptor type)
    {
        page.Append("### ").Append(type.DisplayName).Append(" (`").Append(type.TypeId).Append("`)\n\n");
        if (!string.IsNullOrWhiteSpace(type.Description))
        {
            page.Append(type.Description.Trim()).Append("\n\n");
        }

        var facts = new List<string>();
        if (type.BodyScope is not null || type.UiHints.ContainsKey("container"))
        {
            facts.Add("is a container: its body is a graph of its own");
        }

        if (type.RequestPorts.Count > 0)
        {
            facts.Add($"may wait for a person: {string.Join(", ", type.RequestPorts)}");
        }

        if (type.RequiresSandbox)
        {
            facts.Add("runs code in the operator's sandbox");
        }

        if (!type.Repeatable)
        {
            facts.Add("asks for confirmation before repeating its effect after a recovery");
        }

        if (facts.Count > 0)
        {
            page.Append("It ").Append(string.Join("; ", facts)).Append(".\n\n");
        }

        var ports = type.Outputs.Select(port => $"`{port.Name}` ({port.DataType})").ToList();
        if (type.ConfiguredOutputs is not null)
        {
            ports.Add($"one per item of `{type.ConfiguredOutputs}`, by its name");
        }

        page.Append("**Ports:** ").Append(ports.Count == 0 ? "none" : string.Join(", ", ports));
        if (type.Inputs.Count > 0)
        {
            page.Append(" · **Input:** ").Append(string.Join(", ", type.Inputs.Select(port => $"`{port.Name}` ({port.DataType}{(port.AllowsMultiple ? ", several edges" : ", one edge")})")));
        }

        page.Append("\n\n");
        Values(page, "Writes", type.OutputValues, type.ConfiguredValues is null ? null : $"and one value per item of `{type.ConfiguredValues}`, by its name and type");
        if (type.BodyScope is not null)
        {
            Values(page, $"Its body reads (`{{{{{type.BodyScope}.…}}}}`)", type.BodyValues, null);
        }

        Settings(page, type.ConfigSchema.Root);
    }

    private static void Values(StringBuilder page, string title, IReadOnlyList<NodeValue> values, string? more)
    {
        if (values.Count == 0 && more is null)
        {
            return;
        }

        page.Append("**").Append(title).Append(":**");
        if (values.Count > 0)
        {
            page.Append("\n\n| Value | Type | Holds |\n|---|---|---|\n");
            foreach (var value in values)
            {
                page.Append("| `").Append(value.Name).Append("` | ").Append(value.Type).Append(" | ").Append(Cell(value.Description)).Append(" |\n");
            }
        }

        page.Append(more is null ? "\n" : $"{(values.Count > 0 ? "\n" : " ")}{char.ToUpper(more[0], CultureInfo.InvariantCulture)}{more[1..]}.\n\n");
    }

    private static void Settings(StringBuilder page, JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object || !properties.EnumerateObject().Any())
        {
            page.Append("**Settings:** none.\n\n");
            return;
        }

        var required = schema.TryGetProperty("required", out var names) && names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Select(name => name.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];
        page.Append("**Settings:**\n\n| Setting | Type | Required | What it is |\n|---|---|---|---|\n");
        foreach (var property in properties.EnumerateObject())
        {
            var value = property.Value;
            page.Append("| `").Append(property.Name).Append("` | ").Append(TypeOf(value)).Append(" | ").Append(required.Contains(property.Name) ? "yes" : "no").Append(" | ").Append(Cell(Describe(value))).Append(" |\n");
        }

        page.Append('\n');
    }

    private static string TypeOf(JsonElement property)
    {
        if (property.ValueKind != JsonValueKind.Object || !property.TryGetProperty("type", out var type))
        {
            return "any";
        }

        return type.ValueKind == JsonValueKind.Array ? string.Join(" or ", type.EnumerateArray().Select(item => item.GetString())) : type.GetString() ?? "any";
    }

    private static string Describe(JsonElement property)
    {
        if (property.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (var name in new[] { "title", "description" })
        {
            if (property.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(text.GetString()))
            {
                parts.Add(text.GetString()!.Trim());
            }
        }

        if (property.TryGetProperty("enum", out var choices) && choices.ValueKind == JsonValueKind.Array)
        {
            parts.Add("one of " + string.Join(", ", choices.EnumerateArray().Select(choice => $"`{choice}`")));
        }

        if (property.TryGetProperty("default", out var fallback))
        {
            parts.Add($"default `{fallback.GetRawText()}`");
        }

        if (property.TryGetProperty("x-prismrag-resource", out var resource) && resource.ValueKind == JsonValueKind.String)
        {
            parts.Add($"names a {resource.GetString()}");
        }

        return string.Join("; ", parts);
    }

    // A table cell: on one line, with its pipes escaped.
    private static string Cell(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : text.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal).Trim();
}
