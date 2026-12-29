using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prism.Studio.Plans;

/// <summary>A place in a plan that breaks its schema, and why.</summary>
/// <param name="Path">The place, as <c>$.tools[0].descriptor.risk</c>.</param>
/// <param name="Message">What a person reads.</param>
public sealed record PlanError(string Path, string Message);

/// <summary>A plan that cannot be read: each error names its place.</summary>
public sealed class PlanFormatException(string schema, IReadOnlyList<PlanError> errors)
    : Exception($"The plan is not a valid {schema}: " + string.Join("; ", errors.Take(5).Select(e => $"{e.Path}: {e.Message}")) + (errors.Count > 5 ? $"; and {errors.Count - 5} more" : string.Empty))
{
    /// <summary>The schema the plan was read against.</summary>
    public string Schema { get; } = schema;

    /// <summary>The errors, in document order.</summary>
    public IReadOnlyList<PlanError> Errors { get; } = errors;
}

/// <summary>The JSON Schemas of the plans, embedded, and the validator of the keywords they use: <c>type</c>, <c>required</c>,
/// <c>properties</c>, <c>items</c>, <c>enum</c>, <c>const</c>, <c>pattern</c>, <c>minLength</c>, <c>minimum</c>, <c>maximum</c>,
/// <c>additionalProperties</c> when false, and local <c>$ref</c>. A member whose value is null counts as missing, as the canonical form has
/// it (L03, section 1). Members the schema does not name are allowed unless it sets <c>additionalProperties</c> to false (the plans never
/// do, so that a plan of a later minor revision reads; a canvas's settings do).</summary>
public static class PlanSchema
{
    private static readonly Dictionary<string, JsonElement> Schemas = new(StringComparer.Ordinal);
    private static readonly Lock Gate = new();

    /// <summary>The JSON Schema document of a plan's schema, such as <c>prism.studio/agent/1</c>, as published with the package.</summary>
    /// <exception cref="ArgumentException">No schema of that name is embedded.</exception>
    public static JsonElement Of(string schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        lock (Gate)
        {
            if (!Schemas.TryGetValue(schema, out var document))
            {
                var resource = "Prism.Studio.Plans.Schemas." + schema["prism.studio/".Length..].Replace('/', '-') + ".schema.json";
                using var stream = typeof(PlanSchema).Assembly.GetManifestResourceStream(resource)
                                   ?? throw new ArgumentException($"There is no schema '{schema}'.", nameof(schema));
                Schemas[schema] = document = JsonDocument.Parse(stream).RootElement.Clone();
            }

            return document;
        }
    }

    /// <summary>The places where a value breaks a schema; empty when it holds.</summary>
    public static IReadOnlyList<PlanError> Validate(JsonElement schema, JsonElement value)
    {
        var errors = new List<PlanError>();
        Check(schema, schema, value, "$", errors);
        return errors;
    }

    private static void Check(JsonElement root, JsonElement schema, JsonElement value, string path, List<PlanError> errors)
    {
        if (schema.TryGetProperty("$ref", out var reference))
        {
            Check(root, Resolve(root, reference.GetString()!), value, path, errors);
            return;
        }

        if (schema.TryGetProperty("const", out var constant) && !JsonElement.DeepEquals(constant, value))
        {
            errors.Add(new PlanError(path, $"must be {constant.GetRawText()}"));
            return;
        }

        if (schema.TryGetProperty("enum", out var options) && !options.EnumerateArray().Any(o => JsonElement.DeepEquals(o, value)))
        {
            errors.Add(new PlanError(path, $"must be one of {string.Join(", ", options.EnumerateArray().Select(o => o.GetRawText()))}; it is {Shown(value)}"));
            return;
        }

        if (schema.TryGetProperty("type", out var type) && !HasType(type, value))
        {
            errors.Add(new PlanError(path, $"must be {(type.ValueKind == JsonValueKind.Array ? string.Join(" or ", type.EnumerateArray().Select(t => t.GetString())) : type.GetString())}; it is {Kind(value)}"));
            return;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                CheckString(schema, value.GetString()!, path, errors);
                break;
            case JsonValueKind.Number:
                CheckNumber(schema, value.GetDouble(), path, errors);
                break;
            case JsonValueKind.Object:
                CheckObject(root, schema, value, path, errors);
                break;
            case JsonValueKind.Array when schema.TryGetProperty("items", out var items):
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    Check(root, items, item, $"{path}[{index++}]", errors);
                }

                break;
        }
    }

    private static void CheckString(JsonElement schema, string text, string path, List<PlanError> errors)
    {
        if (schema.TryGetProperty("minLength", out var minLength) && text.Length < minLength.GetInt32())
        {
            errors.Add(new PlanError(path, minLength.GetInt32() == 1 ? "must not be empty" : $"must be at least {minLength.GetInt32()} characters"));
        }

        if (schema.TryGetProperty("pattern", out var pattern) && !Regex.IsMatch(text, pattern.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            errors.Add(new PlanError(path, $"must match {pattern.GetString()}; it is \"{text}\""));
        }
    }

    private static void CheckNumber(JsonElement schema, double number, string path, List<PlanError> errors)
    {
        if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDouble())
        {
            errors.Add(new PlanError(path, $"must be at least {minimum.GetDouble().ToString(CultureInfo.InvariantCulture)}"));
        }

        if (schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDouble())
        {
            errors.Add(new PlanError(path, $"must be at most {maximum.GetDouble().ToString(CultureInfo.InvariantCulture)}"));
        }
    }

    private static void CheckObject(JsonElement root, JsonElement schema, JsonElement value, string path, List<PlanError> errors)
    {
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var name in required.EnumerateArray().Select(r => r.GetString()!))
            {
                if (!value.TryGetProperty(name, out var member) || member.ValueKind == JsonValueKind.Null)
                {
                    errors.Add(new PlanError($"{path}.{name}", "is required"));
                }
            }
        }

        var hasProperties = schema.TryGetProperty("properties", out var properties);
        var closed = schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False;
        foreach (var member in value.EnumerateObject())
        {
            if (member.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (hasProperties && properties.TryGetProperty(member.Name, out var memberSchema))
            {
                Check(root, memberSchema, member.Value, $"{path}.{member.Name}", errors);
            }
            else if (closed)
            {
                errors.Add(new PlanError($"{path}.{member.Name}", "is not a member the schema knows"));
            }
        }
    }

    private static JsonElement Resolve(JsonElement root, string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Only local references are supported: '{reference}'.");
        }

        var target = root;
        foreach (var segment in reference[2..].Split('/'))
        {
            target = target.GetProperty(segment);
        }

        return target;
    }

    private static bool HasType(JsonElement type, JsonElement value) =>
        type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Any(t => Is(t.GetString()!, value)) : Is(type.GetString()!, value);

    private static bool Is(string type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && Math.Floor(d) == d,
        _ => false,
    };

    private static string Kind(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Number => "a number",
        JsonValueKind.String => "a string",
        JsonValueKind.Array => "an array",
        JsonValueKind.Object => "an object",
        _ => "null",
    };

    private static string Shown(JsonElement value) => value.ValueKind == JsonValueKind.String ? $"\"{value.GetString()}\"" : Kind(value);
}
