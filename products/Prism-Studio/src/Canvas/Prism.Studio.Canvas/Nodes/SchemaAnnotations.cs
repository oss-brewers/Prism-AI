using System.Collections.Frozen;
using System.Text.Json;

namespace Prism.Studio.Canvas.Nodes;

/// <summary>What a field's <c>x-accepts</c> says it takes (L03, section 2.4): a kind, and for some kinds what of it.</summary>
/// <param name="Kind">One of <see cref="SchemaAnnotations.AcceptsKinds"/>.</param>
/// <param name="Arguments">For <c>design</c>, the kinds of design; for <c>catalogue</c>, the kind of item; for <c>model</c>, the kind of
/// model; empty for the others.</param>
public sealed record AcceptsSpec(string Kind, IReadOnlyList<string> Arguments)
{
    /// <summary>Reads an <c>x-accepts</c> value, or null when it is not one the list knows.</summary>
    public static AcceptsSpec? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var colon = text.IndexOf(':', StringComparison.Ordinal);
        var kind = colon < 0 ? text : text[..colon];
        string[] arguments = colon < 0 ? [] : text[(colon + 1)..].Split(',', StringSplitOptions.TrimEntries);
        if (!SchemaAnnotations.AcceptsKinds.Contains(kind))
        {
            return null;
        }

        var allowed = kind switch
        {
            "design" => SchemaAnnotations.DesignKinds,
            "catalogue" => SchemaAnnotations.CatalogueKinds,
            "model" => SchemaAnnotations.ModelKinds,
            _ => null,
        };

        if (allowed is null)
        {
            return arguments.Length == 0 ? new AcceptsSpec(kind, []) : null;
        }

        return arguments.Length > 0 && arguments.All(allowed.Contains) && (kind == "design" || arguments.Length == 1) ? new AcceptsSpec(kind, arguments) : null;
    }
}

/// <summary>The annotations one field of a configuration schema carries.</summary>
/// <param name="Pointer">The field, as a JSON Pointer into the node's configuration; the items of an array are <c>*</c>, as
/// <c>/cases/*/rule</c>.</param>
public sealed record FieldAnnotations(string Pointer)
{
    /// <summary>What the field takes (<c>x-accepts</c>).</summary>
    public AcceptsSpec? Accepts { get; init; }

    /// <summary>The editor of the field (<c>x-editor</c>), such as <c>code</c> or <c>schema</c>.</summary>
    public string? Editor { get; init; }

    /// <summary>Its place in the panel (<c>x-order</c>).</summary>
    public int? Order { get; init; }

    /// <summary>The panel's group it is in (<c>x-group</c>).</summary>
    public string? Group { get; init; }

    /// <summary>When it is shown (<c>x-visible-when</c>): a rule over the node's other fields.</summary>
    public JsonElement? VisibleWhen { get; init; }

    /// <summary>Where its options come from (<c>x-options-from</c>), such as <c>context:parsers</c>.</summary>
    public string? OptionsFrom { get; init; }

    /// <summary>True when it sits in the panel's collapsed section (<c>x-advanced</c>).</summary>
    public bool Advanced { get; init; }
}

/// <summary>The annotations of a configuration schema (T5.3; L01, section 3), which the reference picker, the panel and the validator
/// share: one reading of them, here.</summary>
public static class SchemaAnnotations
{
    /// <summary>Every annotation a schema may carry.</summary>
    public static IReadOnlySet<string> Known { get; } = FrozenSet.Create(StringComparer.Ordinal,
        "x-accepts", "x-editor", "x-order", "x-group", "x-visible-when", "x-options-from", "x-advanced");

    /// <summary>The kinds of <c>x-accepts</c>.</summary>
    public static IReadOnlySet<string> AcceptsKinds { get; } = FrozenSet.Create(StringComparer.Ordinal,
        "reference", "template", "rule", "credential", "design", "catalogue", "model", "dataset");

    /// <summary>The kinds of design a field may accept.</summary>
    public static IReadOnlySet<string> DesignKinds { get; } = FrozenSet.Create(StringComparer.Ordinal, "agent", "team", "flow", "context");

    /// <summary>The kinds of catalogue item a field may accept.</summary>
    public static IReadOnlySet<string> CatalogueKinds { get; } = FrozenSet.Create(StringComparer.Ordinal,
        "tool", "mcp-server", "skill", "prompt", "guardrail", "sandbox", "context");

    /// <summary>The kinds of model a field may accept.</summary>
    public static IReadOnlySet<string> ModelKinds { get; } = FrozenSet.Create(StringComparer.Ordinal, "chat", "embedding", "rerank", "speech", "image");

    /// <summary>The fields of a schema that carry an annotation, in document order, nested objects and array items included.</summary>
    public static IReadOnlyList<FieldAnnotations> Read(JsonElement schema)
    {
        var fields = new List<FieldAnnotations>();
        Walk(schema, string.Empty, (pointer, field) =>
        {
            if (field.EnumerateObject().Any(p => Known.Contains(p.Name)))
            {
                fields.Add(Annotations(pointer, field));
            }
        });
        return fields;
    }

    /// <summary>The annotations of the field at a pointer, or null when it carries none.</summary>
    public static FieldAnnotations? At(JsonElement schema, string pointer) => Read(schema).FirstOrDefault(f => f.Pointer == pointer);

    /// <summary>What is wrong with a schema's annotations: a name the list does not know, or a value of the wrong form.</summary>
    public static IReadOnlyList<SchemaFault> Check(JsonElement schema)
    {
        var faults = new List<SchemaFault>();
        Walk(schema, string.Empty, (pointer, field) =>
        {
            foreach (var member in field.EnumerateObject().Where(p => p.Name.StartsWith("x-", StringComparison.Ordinal)))
            {
                var problem = member.Name switch
                {
                    _ when !Known.Contains(member.Name) => $"{member.Name} is not an annotation the list knows",
                    "x-accepts" when AcceptsSpec.Parse(member.Value.ValueKind == JsonValueKind.String ? member.Value.GetString() : null) is null =>
                        $"x-accepts \"{member.Value}\" is not one the list knows",
                    "x-order" when member.Value.ValueKind != JsonValueKind.Number || !member.Value.TryGetInt32(out _) => "x-order is a whole number",
                    "x-advanced" when member.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) => "x-advanced is true or false",
                    "x-visible-when" when member.Value.ValueKind != JsonValueKind.Object => "x-visible-when is an object",
                    "x-editor" or "x-group" or "x-options-from" when member.Value.ValueKind != JsonValueKind.String || member.Value.GetString()!.Length == 0 =>
                        $"{member.Name} is a name",
                    _ => null,
                };

                if (problem is not null)
                {
                    faults.Add(new SchemaFault(pointer, problem));
                }
            }
        });
        return faults;
    }

    private static FieldAnnotations Annotations(string pointer, JsonElement field) => new(pointer)
    {
        Accepts = field.TryGetProperty("x-accepts", out var a) && a.ValueKind == JsonValueKind.String ? AcceptsSpec.Parse(a.GetString()) : null,
        Editor = Text(field, "x-editor"),
        Order = field.TryGetProperty("x-order", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var order) ? order : null,
        Group = Text(field, "x-group"),
        VisibleWhen = field.TryGetProperty("x-visible-when", out var v) && v.ValueKind == JsonValueKind.Object ? v.Clone() : null,
        OptionsFrom = Text(field, "x-options-from"),
        Advanced = field.TryGetProperty("x-advanced", out var adv) && adv.ValueKind == JsonValueKind.True,
    };

    private static string? Text(JsonElement field, string name) =>
        field.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Every subschema that describes a field: the root, each property, each array's items, recursively.
    private static void Walk(JsonElement schema, string pointer, Action<string, JsonElement> visit)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        visit(pointer, schema);
        if (schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                Walk(property.Value, pointer + "/" + property.Name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal), visit);
            }
        }

        if (schema.TryGetProperty("items", out var items))
        {
            Walk(items, pointer + "/*", visit);
        }
    }
}
