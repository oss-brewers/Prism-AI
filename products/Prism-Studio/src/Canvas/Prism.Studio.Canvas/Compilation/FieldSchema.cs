using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>An <c>extract</c> node's field list as the JSON Schema of an extraction template's <c>output.schema</c>, and back (T10.3; L04,
/// section 6). A builder fills a form and never sees the schema.</summary>
/// <remarks>
/// A field is <c>{ "name", "type", "required"?, "description"?, "values"?, "items"?, "fields"? }</c>; its type is one of <see cref="Types"/>:
/// <c>text</c> is a string, <c>number</c> a number, <c>date</c> a string of the format <c>date</c>, <c>boolean</c> a boolean, <c>choice</c> a
/// string of the listed <c>values</c>, <c>list</c> an array of <c>items</c> (a field without a name; text when it says nothing), and
/// <c>group</c> an object of the nested <c>fields</c>. A type the list does not have is read as text. The description is what the model reads,
/// so it is kept; a required field is in its object's <c>required</c>, in the order of the fields.
/// </remarks>
public static class FieldSchema
{
    /// <summary>The types a field may have.</summary>
    public static IReadOnlySet<string> Types { get; } = FrozenSet.Create(StringComparer.Ordinal, "text", "number", "date", "boolean", "choice", "list", "group");

    /// <summary>The JSON Schema of a field list: an object with a property for each named field, in their order. A list that is not an array is
    /// an object with no property; a field without a name is left out, and of two fields of one name the first is kept.</summary>
    public static JsonElement ToJsonSchema(JsonElement fields) => JsonElement.Parse(ObjectOf(fields).ToJsonString());

    /// <summary>The field list a JSON Schema is the schema of, or null when the schema says more than a field list can: another keyword, a union
    /// of types, a format but <c>date</c>, a <c>required</c> out of the fields' order. <see cref="ToJsonSchema"/> of the answer is the schema
    /// itself, member for member.</summary>
    public static JsonElement? FromJsonSchema(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || FieldsOf(schema) is not { } fields)
        {
            return null;
        }

        var list = JsonElement.Parse(fields.ToJsonString());
        return Canonical.Text(JsonNode.Parse(ToJsonSchema(list).GetRawText())) == Canonical.Text(JsonNode.Parse(schema.GetRawText())) ? list : null;
    }

    // ---- fields to a schema ----

    internal static JsonObject ObjectOf(JsonElement fields)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        if (fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in fields.EnumerateArray())
            {
                if (Text(field, "name") is not { Length: > 0 } name || properties.ContainsKey(name))
                {
                    continue;
                }

                properties[name] = TypeOf(field);
                if (field.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True)
                {
                    required.Add(name);
                }
            }
        }

        var schema = new JsonObject { ["type"] = "object" };
        if (properties.Count > 0)
        {
            schema["properties"] = properties;
        }

        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return schema;
    }

    private static JsonObject TypeOf(JsonElement field)
    {
        var schema = (field.ValueKind == JsonValueKind.Object ? Text(field, "type") : null) switch
        {
            "number" => new JsonObject { ["type"] = "number" },
            "date" => new JsonObject { ["type"] = "string", ["format"] = "date" },
            "boolean" => new JsonObject { ["type"] = "boolean" },
            "choice" => new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray([.. (field.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : default)
                    .Where(i => i.ValueKind == JsonValueKind.String).Select(i => (JsonNode)i.GetString()!)]),
            },
            "list" => new JsonObject
            {
                ["type"] = "array",
                ["items"] = field.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object ? TypeOf(items) : new JsonObject { ["type"] = "string" },
            },
            "group" => ObjectOf(field.TryGetProperty("fields", out var nested) ? nested : default),
            _ => new JsonObject { ["type"] = "string" },
        };
        if (Text(field, "description") is { } description)
        {
            schema["description"] = description;
        }

        return schema;
    }

    // ---- a schema to fields ----

    private static readonly FrozenSet<string> ObjectKeywords = FrozenSet.Create(StringComparer.Ordinal, "type", "properties", "required", "description");

    private static JsonArray? FieldsOf(JsonElement schema)
    {
        if (Text(schema, "type") != "object" || schema.EnumerateObject().Any(p => !ObjectKeywords.Contains(p.Name)))
        {
            return null;
        }

        var fields = new JsonArray();
        if (schema.TryGetProperty("properties", out var properties))
        {
            if (properties.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var required = schema.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? i.GetString() : null).ToList()
                : [];
            foreach (var property in properties.EnumerateObject())
            {
                if (TypeFrom(property.Value) is not { } field)
                {
                    return null;
                }

                var named = new JsonObject { ["name"] = property.Name };
                foreach (var (key, value) in field)
                {
                    named[key] = value?.DeepClone();
                }

                if (required.Contains(property.Name))
                {
                    named["required"] = true;
                }

                fields.Add(named);
            }
        }

        return fields;
    }

    private static JsonObject? TypeFrom(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var field = Text(schema, "type") switch
        {
            "string" when schema.TryGetProperty("enum", out var values) => values.ValueKind == JsonValueKind.Array && values.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)
                ? new JsonObject { ["type"] = "choice", ["values"] = new JsonArray([.. values.EnumerateArray().Select(v => (JsonNode)v.GetString()!)]) }
                : null,
            "string" when schema.TryGetProperty("format", out var format) => Text(schema, "format") == "date" && format.ValueKind == JsonValueKind.String ? new JsonObject { ["type"] = "date" } : null,
            "string" => new JsonObject { ["type"] = "text" },
            "number" => new JsonObject { ["type"] = "number" },
            "boolean" => new JsonObject { ["type"] = "boolean" },
            "array" => schema.TryGetProperty("items", out var items) && TypeFrom(items) is { } item ? new JsonObject { ["type"] = "list", ["items"] = item } : null,
            "object" => FieldsOf(schema) is { } nested ? new JsonObject { ["type"] = "group", ["fields"] = nested } : null,
            _ => null,
        };
        if (field is not null && Text(schema, "description") is { } description)
        {
            field["description"] = description;
        }

        return field;
    }

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
