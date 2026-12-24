using System.Globalization;
using System.Text.Json;

// Lifted from Prism-RAG src/BuildingBlocks/PrismRag.Abstractions.Agents/JsonSchemaChecker.cs; only the namespace changed.
namespace Prism.Agents.Spikes.Tools;

/// <summary>
/// Checks a JSON value against the subset of JSON Schema that node configurations use: <c>type</c> (one or a list),
/// <c>properties</c>, <c>required</c>, <c>additionalProperties</c> (a boolean or a schema), <c>enum</c>, <c>const</c>,
/// <c>minimum</c>, <c>maximum</c>, <c>exclusiveMinimum</c>, <c>exclusiveMaximum</c>, <c>minLength</c>, <c>maxLength</c>,
/// <c>items</c>, <c>minItems</c> and <c>maxItems</c>. A keyword outside the subset is ignored. Each fault names the
/// JSON pointer of the value it is about.
/// </summary>
public static class JsonSchemaChecker
{
    /// <summary>The faults of a value; none when it meets the schema.</summary>
    public static IReadOnlyList<string> Check(JsonElement schema, JsonElement value) => Check(schema, value, deferred: null);

    /// <summary>
    /// The faults of a value; none when it meets the schema. A value the predicate defers, such as a reference a canvas
    /// resolves when it runs, is not checked against its schema here, only against a schema that allows nothing.
    /// </summary>
    public static IReadOnlyList<string> Check(JsonElement schema, JsonElement value, Func<JsonElement, bool>? deferred)
    {
        var faults = new List<string>();
        Check(schema, value, string.Empty, faults, deferred);
        return faults;
    }

    private static void Check(JsonElement schema, JsonElement value, string path, List<string> faults, Func<JsonElement, bool>? deferred)
    {
        if (schema.ValueKind == JsonValueKind.False)
        {
            faults.Add($"{Where(path)} is not allowed.");
            return;
        }

        if (schema.ValueKind != JsonValueKind.Object || (deferred is not null && deferred(value)))
        {
            return;
        }

        // A type that is neither a name nor a list of names is not one of the subset, and is ignored like any other.
        if (schema.TryGetProperty("type", out var type) && Types(type).ToList() is { Count: > 0 } names && !names.Any(name => IsOfType(value, name)))
        {
            faults.Add($"{Where(path)} must be {string.Join(" or ", names)}.");
            return;
        }

        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(constant, value))
        {
            faults.Add($"{Where(path)} must be {constant.GetRawText()}.");
        }

        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array
            && !options.EnumerateArray().Any(option => JsonElement.DeepEquals(option, value)))
        {
            faults.Add($"{Where(path)} must be one of {string.Join(", ", options.EnumerateArray().Select(option => option.GetRawText()))}.");
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                CheckObject(schema, value, path, faults, deferred);
                break;
            case JsonValueKind.Array:
                CheckArray(schema, value, path, faults, deferred);
                break;
            case JsonValueKind.String:
                var length = new StringInfo(value.GetString()!).LengthInTextElements;
                if (Number(schema, "minLength") is { } shortest && length < shortest)
                {
                    faults.Add($"{Where(path)} must have at least {shortest} characters.");
                }

                if (Number(schema, "maxLength") is { } longest && length > longest)
                {
                    faults.Add($"{Where(path)} must have at most {longest} characters.");
                }

                break;
            case JsonValueKind.Number:
                var number = value.GetDouble();
                Bound(Number(schema, "minimum"), bound => number < bound, "at least", path, faults);
                Bound(Number(schema, "maximum"), bound => number > bound, "at most", path, faults);
                Bound(Number(schema, "exclusiveMinimum"), bound => number <= bound, "more than", path, faults);
                Bound(Number(schema, "exclusiveMaximum"), bound => number >= bound, "less than", path, faults);
                break;
        }
    }

    private static void CheckObject(JsonElement schema, JsonElement value, string path, List<string> faults, Func<JsonElement, bool>? deferred)
    {
        var properties = schema.TryGetProperty("properties", out var declared) && declared.ValueKind == JsonValueKind.Object ? declared : default;
        if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in required.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!))
            {
                if (!value.TryGetProperty(name, out _))
                {
                    faults.Add($"{Where(Child(path, name))} is required.");
                }
            }
        }

        var additional = schema.TryGetProperty("additionalProperties", out var rule) ? rule : default;
        foreach (var property in value.EnumerateObject())
        {
            var child = Child(path, property.Name);
            if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(property.Name, out var propertySchema))
            {
                Check(propertySchema, property.Value, child, faults, deferred);
            }
            else if (additional.ValueKind is JsonValueKind.False or JsonValueKind.Object)
            {
                Check(additional, property.Value, child, faults, deferred);
            }
        }
    }

    private static void CheckArray(JsonElement schema, JsonElement value, string path, List<string> faults, Func<JsonElement, bool>? deferred)
    {
        var count = value.GetArrayLength();
        if (Number(schema, "minItems") is { } fewest && count < fewest)
        {
            faults.Add($"{Where(path)} must have at least {fewest} items.");
        }

        if (Number(schema, "maxItems") is { } most && count > most)
        {
            faults.Add($"{Where(path)} must have at most {most} items.");
        }

        if (schema.TryGetProperty("items", out var items))
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                Check(items, item, Child(path, index.ToString(CultureInfo.InvariantCulture)), faults, deferred);
                index++;
            }
        }
    }

    private static void Bound(double? bound, Func<double, bool> breaks, string relation, string path, List<string> faults)
    {
        if (bound is { } limit && breaks(limit))
        {
            faults.Add($"{Where(path)} must be {relation} {limit.ToString(CultureInfo.InvariantCulture)}.");
        }
    }

    private static IEnumerable<string> Types(JsonElement type) => type.ValueKind switch
    {
        JsonValueKind.String => [type.GetString()!],
        JsonValueKind.Array => type.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!),
        _ => [],
    };

    private static bool IsOfType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && Math.Floor(number) == number,
        _ => true,
    };

    private static double? Number(JsonElement schema, string keyword) =>
        schema.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static string Child(string path, string name) => $"{path}/{name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)}";

    private static string Where(string path) => path.Length == 0 ? "The configuration" : $"'{path}'";
}
