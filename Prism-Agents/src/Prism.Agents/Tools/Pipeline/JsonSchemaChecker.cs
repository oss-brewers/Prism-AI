using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>Checks a tool call's arguments against the tool's schema (design 06, section 4.1; TOOL-2): the subset of JSON Schema that tool
/// schemas use, <c>type</c> (one or a list), <c>properties</c>, <c>required</c>, <c>additionalProperties</c> (a boolean or a schema),
/// <c>enum</c>, <c>const</c>, <c>minimum</c>, <c>maximum</c>, <c>exclusiveMinimum</c>, <c>exclusiveMaximum</c>, <c>minLength</c>,
/// <c>maxLength</c>, <c>pattern</c>, <c>items</c>, <c>minItems</c> and <c>maxItems</c>. A keyword outside the subset is ignored. Each fault
/// names the JSON pointer of the value it is about, in words the model can act on.</summary>
/// <remarks>Extracted from Prism-RAG's <c>JsonSchemaChecker</c> (design 06, section 12). One rule is added for tool arguments: an object whose
/// schema lists its properties takes no other, unless <c>additionalProperties</c> allows it, so that a model that invents an argument is told
/// (plan 03, WP-2.2). Prism-RAG's checker took any property its schema did not list.</remarks>
internal static class JsonSchemaChecker
{
    /// <summary>The longest a pattern may take to match one string: a pattern that backtracks without end fails the value rather than hang the
    /// run.</summary>
    internal static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    private const int MaxCachedPatterns = 512;

    // The patterns of the schemas in use, compiled once; null for one that no regular-expression syntax of .NET accepts.
    private static readonly ConcurrentDictionary<string, Regex?> Patterns = new(StringComparer.Ordinal);

    /// <summary>The faults of a call's arguments; none when they meet the schema.</summary>
    /// <param name="schema">The tool's schema.</param>
    /// <param name="value">The arguments.</param>
    /// <returns>The faults, in order.</returns>
    public static IReadOnlyList<string> Check(JsonElement schema, JsonElement value)
    {
        var faults = new List<string>();
        Check(schema, value, string.Empty, faults);
        return faults;
    }

    private static void Check(JsonElement schema, JsonElement value, string path, List<string> faults)
    {
        if (schema.ValueKind == JsonValueKind.False)
        {
            faults.Add($"{Where(path)} is not allowed.");
            return;
        }

        if (schema.ValueKind != JsonValueKind.Object)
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
                CheckObject(schema, value, path, faults);
                break;
            case JsonValueKind.Array:
                CheckArray(schema, value, path, faults);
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

                if (schema.TryGetProperty("pattern", out var pattern) && pattern.ValueKind == JsonValueKind.String)
                {
                    CheckPattern(pattern.GetString()!, value.GetString()!, path, faults);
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

    private static void CheckObject(JsonElement schema, JsonElement value, string path, List<string> faults)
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
                Check(propertySchema, property.Value, child, faults);
            }
            else if (additional.ValueKind is JsonValueKind.False or JsonValueKind.Object)
            {
                Check(additional, property.Value, child, faults);
            }
            else if (properties.ValueKind == JsonValueKind.Object && additional.ValueKind != JsonValueKind.True)
            {
                faults.Add($"{Where(child)} is not an argument of the tool.");
            }
        }
    }

    // JSON Schema's pattern: an ECMA-262 regular expression that may match anywhere in the string (it is not anchored). .NET's ECMAScript option
    // gives ECMA-262's behaviour where they differ (\d and \w are ASCII, octal and back references read as ECMA-262 reads them); a pattern it
    // refuses, such as one with a Unicode property \p{L}, which ECMA-262 has with its u flag, is read with .NET's own syntax. Fails closed: a
    // pattern neither accepts, and a match that runs out of time, are faults of the value.
    private static void CheckPattern(string pattern, string text, string path, List<string> faults)
    {
        if (Compiled(pattern) is not { } regex)
        {
            faults.Add($"{Where(path)} cannot be checked: the schema's pattern /{pattern}/ is not a regular expression.");
            return;
        }

        try
        {
            if (!regex.IsMatch(text))
            {
                faults.Add($"{Where(path)} must match the pattern /{pattern}/.");
            }
        }
        catch (RegexMatchTimeoutException)
        {
            faults.Add($"{Where(path)} could not be checked against the pattern /{pattern}/ in time.");
        }
    }

    private static Regex? Compiled(string pattern)
    {
        if (Patterns.TryGetValue(pattern, out var cached))
        {
            return cached;
        }

        var regex = Create(pattern, RegexOptions.ECMAScript) ?? Create(pattern, RegexOptions.CultureInvariant);
        if (Patterns.Count >= MaxCachedPatterns)
        {
            Patterns.Clear();
        }

        Patterns.TryAdd(pattern, regex);
        return regex;
    }

    private static Regex? Create(string pattern, RegexOptions options)
    {
        try
        {
            return new Regex(pattern, options, PatternTimeout);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static void CheckArray(JsonElement schema, JsonElement value, string path, List<string> faults)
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
                Check(items, item, Child(path, index.ToString(CultureInfo.InvariantCulture)), faults);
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

    private static string Where(string path) => path.Length == 0 ? "The arguments" : $"'{path}'";
}
