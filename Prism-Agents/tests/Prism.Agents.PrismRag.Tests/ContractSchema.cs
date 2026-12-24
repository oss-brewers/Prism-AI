using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Agents.PrismRag;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>Reads the recorded contract (<see cref="PrismRagContract"/>): the operation a request matches, whether a JSON value meets a schema of it,
/// and the smallest value that does, from which the fake builds its answers.</summary>
internal static class ContractSchema
{
    private static JsonElement Schemas => PrismRagContract.Document.GetProperty("schemas");

    /// <summary>The operation of the contract a method and path match, as <c>METHOD /template</c>; null for one the contract does not name.</summary>
    public static string? Operation(string method, string path)
    {
        foreach (var template in PrismRagContract.Document.GetProperty("paths").EnumerateObject())
        {
            if (template.Value.TryGetProperty(method.ToLowerInvariant(), out _) && Matches(template.Name, path))
            {
                return $"{method.ToUpperInvariant()} {template.Name}";
            }
        }

        return null;
    }

    /// <summary>The schema of an operation's request body; null when it has none.</summary>
    public static JsonElement? RequestSchema(string operation)
    {
        var (method, template) = Split(operation);
        var op = PrismRagContract.Document.GetProperty("paths").GetProperty(template).GetProperty(method);
        return op.TryGetProperty("requestBody", out var body) ? body.GetProperty("content").GetProperty("application/json").GetProperty("schema") : null;
    }

    /// <summary>The schema of an operation's successful response; null when it has no body.</summary>
    public static JsonElement? ResponseSchema(string operation)
    {
        var (method, template) = Split(operation);
        var responses = PrismRagContract.Document.GetProperty("paths").GetProperty(template).GetProperty(method).GetProperty("responses");
        foreach (var code in new[] { "200", "202", "201" })
        {
            if (responses.TryGetProperty(code, out var response) && response.TryGetProperty("content", out var content))
            {
                return content.GetProperty("application/json").GetProperty("schema");
            }
        }

        return null;
    }

    /// <summary>A named schema of the contract.</summary>
    public static JsonElement Named(string name) => Schemas.GetProperty(name);

    /// <summary>What is wrong with a value against a schema; none when it meets it. Unknown fields are reported only where the schema forbids them
    /// and <paramref name="strict"/> asks.</summary>
    public static IReadOnlyList<string> Problems(JsonNode? value, JsonElement schema, bool strict, string at = "$")
    {
        var problems = new List<string>();
        Check(value, schema, strict, at, problems);
        return problems;
    }

    /// <summary>The smallest value that meets a named schema: its required fields, each null where it may be.</summary>
    public static JsonObject Sample(string name) => (JsonObject)Sample(Named(name))!;

    private static JsonNode? Sample(JsonElement schema)
    {
        schema = Resolve(schema);
        if (schema.TryGetProperty("oneOf", out var oneOf))
        {
            var alternatives = oneOf.EnumerateArray().ToList();
            return alternatives.Any(IsNull) ? null : Sample(alternatives[0]);
        }

        var types = Types(schema);
        if (types.Contains("null"))
        {
            return null;
        }

        return types.FirstOrDefault() switch
        {
            "object" or null when schema.TryGetProperty("properties", out var properties) => Object(schema, properties),
            "object" => new JsonObject(),
            "array" => new JsonArray(),
            "integer" or "number" => 0,
            "boolean" => false,
            _ => schema.TryGetProperty("format", out var format) ? format.GetString() switch
            {
                "uuid" => Guid.Empty.ToString(),
                "date-time" => "2026-12-01T00:00:00+00:00",
                "uri" => "https://example.com/",
                _ => "x",
            } : "x",
        };
    }

    private static JsonObject Object(JsonElement schema, JsonElement properties)
    {
        var o = new JsonObject();
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var name in required.EnumerateArray().Select(r => r.GetString()!))
            {
                o[name] = properties.TryGetProperty(name, out var property) ? Sample(property) : null;
            }
        }

        return o;
    }

    private static void Check(JsonNode? value, JsonElement schema, bool strict, string at, List<string> problems)
    {
        schema = Resolve(schema);
        if (schema.TryGetProperty("oneOf", out var oneOf))
        {
            if (!oneOf.EnumerateArray().Any(alternative => Problems(value, alternative, strict, at).Count == 0))
            {
                problems.Add($"{at}: matches no alternative");
            }

            return;
        }

        var types = Types(schema);
        if (value is null)
        {
            if (types.Count > 0 && !types.Contains("null"))
            {
                problems.Add($"{at}: is null");
            }

            return;
        }

        if (types.Count > 0 && !types.Any(t => Is(value, t)))
        {
            problems.Add($"{at}: is not {string.Join(" or ", types)}");
            return;
        }

        if (value is JsonObject o)
        {
            var properties = schema.TryGetProperty("properties", out var p) ? p : default;
            if (schema.TryGetProperty("required", out var required))
            {
                foreach (var name in required.EnumerateArray().Select(r => r.GetString()!).Where(n => !o.ContainsKey(n)))
                {
                    problems.Add($"{at}.{name}: required and missing");
                }
            }

            foreach (var (name, child) in o)
            {
                if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(name, out var property))
                {
                    Check(child, property, strict, $"{at}.{name}", problems);
                }
                else if (strict && schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False)
                {
                    problems.Add($"{at}.{name}: not in the schema");
                }
            }
        }
        else if (value is JsonArray a && schema.TryGetProperty("items", out var items))
        {
            for (var i = 0; i < a.Count; i++)
            {
                Check(a[i], items, strict, $"{at}[{i}]", problems);
            }
        }
    }

    private static bool Is(JsonNode value, string type) => type switch
    {
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => value is JsonValue s && s.GetValueKind() == JsonValueKind.String,
        "integer" => value is JsonValue n && n.GetValueKind() == JsonValueKind.Number && n.ToJsonString().All(c => char.IsDigit(c) || c == '-'),
        "number" => value is JsonValue m && m.GetValueKind() == JsonValueKind.Number,
        "boolean" => value is JsonValue b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "null" => false,
        _ => true,
    };

    private static List<string> Types(JsonElement schema) => !schema.TryGetProperty("type", out var type) ? []
        : type.ValueKind == JsonValueKind.Array ? [.. type.EnumerateArray().Select(t => t.GetString()!)] : [type.GetString()!];

    private static bool IsNull(JsonElement schema) => schema.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "null";

    private static JsonElement Resolve(JsonElement schema) =>
        schema.TryGetProperty("$ref", out var reference) ? Resolve(Schemas.GetProperty(reference.GetString()!.Split('/')[^1])) : schema;

    private static bool Matches(string template, string path)
    {
        var t = template.Split('/');
        var p = path.Split('/');
        return t.Length == p.Length && t.Zip(p).All(x => x.First.StartsWith('{') || string.Equals(x.First, x.Second, StringComparison.Ordinal));
    }

    private static (string Method, string Template) Split(string operation)
    {
        var space = operation.IndexOf(' ', StringComparison.Ordinal);
        return (operation[..space].ToLowerInvariant(), operation[(space + 1)..]);
    }
}
