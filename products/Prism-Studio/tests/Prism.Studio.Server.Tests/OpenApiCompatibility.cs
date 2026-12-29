using System.Text.Json.Nodes;

namespace Prism.Studio.Server.Tests;

/// <summary>The breaking differences of an OpenAPI description from an earlier one (T12.7), judged as a client of the earlier one would meet them:
/// a path, an operation, a success response or a schema gone; a parameter or a property a request must now send; a property gone, its type changed
/// or a value of its enumeration gone. What only adds (a path, an operation, an optional parameter, a property, an enumeration value) is not
/// breaking. Each finding starts with its kind.</summary>
internal static class OpenApiCompatibility
{
    private static readonly string[] Methods = ["get", "put", "post", "delete", "patch", "head", "options"];

    public static IReadOnlyList<string> BreakingChanges(JsonNode baseline, JsonNode current)
    {
        var found = new List<string>();
        var basePaths = baseline["paths"]?.AsObject() ?? [];
        var currentPaths = current["paths"]?.AsObject() ?? [];
        foreach (var (path, item) in basePaths)
        {
            if (currentPaths[path] is not JsonObject now)
            {
                found.Add($"removed path {path}");
                continue;
            }

            foreach (var method in Methods)
            {
                if (item?[method] is not JsonObject before)
                {
                    continue;
                }

                if (now[method] is not JsonObject after)
                {
                    found.Add($"removed operation {method.ToUpperInvariant()} {path}");
                    continue;
                }

                CompareOperation($"{method.ToUpperInvariant()} {path}", before, after, found);
            }
        }

        var baseSchemas = baseline["components"]?["schemas"]?.AsObject() ?? [];
        var currentSchemas = current["components"]?["schemas"]?.AsObject() ?? [];
        foreach (var (name, schema) in baseSchemas)
        {
            if (currentSchemas[name] is not JsonObject now)
            {
                found.Add($"removed schema {name}");
                continue;
            }

            CompareSchema(name, schema as JsonObject, now, found);
        }

        return found;
    }

    private static void CompareOperation(string where, JsonObject before, JsonObject after, List<string> found)
    {
        var known = Parameters(before).ToDictionary(p => (p.Name, p.In), p => p.Required);
        foreach (var (Name, In, Required) in Parameters(after).Where(p => p.Required))
        {
            if (!known.TryGetValue((Name, In), out var wasRequired) || !wasRequired)
            {
                found.Add($"new required parameter {In} {Name} of {where}");
            }
        }

        foreach (var ((name, location), _) in known.Where(k => k.Key.In == "path"))
        {
            if (!Parameters(after).Any(p => p.Name == name && p.In == location))
            {
                found.Add($"removed parameter path {name} of {where}");
            }
        }

        if (after["requestBody"]?["required"]?.GetValue<bool>() == true && before["requestBody"]?["required"]?.GetValue<bool>() != true)
        {
            found.Add($"newly required request body of {where}");
        }

        foreach (var (type, _) in before["requestBody"]?["content"]?.AsObject() ?? [])
        {
            if (after["requestBody"]?["content"]?[type] is null)
            {
                found.Add($"removed request media type {type} of {where}");
            }
        }

        foreach (var (status, _) in before["responses"]?.AsObject() ?? [])
        {
            if (status.StartsWith('2') && after["responses"]?[status] is null)
            {
                found.Add($"removed success response {status} of {where}");
            }
        }
    }

    private static IEnumerable<(string Name, string In, bool Required)> Parameters(JsonObject operation) =>
        (operation["parameters"]?.AsArray() ?? []).OfType<JsonObject>()
        .Select(p => (p["name"]?.GetValue<string>() ?? "", p["in"]?.GetValue<string>() ?? "", p["required"]?.GetValue<bool>() == true));

    private static void CompareSchema(string where, JsonObject? before, JsonObject? after, List<string> found)
    {
        if (before is null || after is null)
        {
            return;
        }

        if (Shape(before) != Shape(after))
        {
            found.Add($"changed type of {where}: {Shape(before)} to {Shape(after)}");
            return;
        }

        var values = (after["enum"]?.AsArray() ?? []).Select(v => v?.ToJsonString()).ToHashSet();
        foreach (var value in before["enum"]?.AsArray() ?? [])
        {
            if (after["enum"] is not null && !values.Contains(value?.ToJsonString()))
            {
                found.Add($"removed enum value {value?.ToJsonString()} of {where}");
            }
        }

        var required = (before["required"]?.AsArray() ?? []).Select(r => r?.GetValue<string>()).ToHashSet();
        foreach (var name in (after["required"]?.AsArray() ?? []).Select(r => r?.GetValue<string>()))
        {
            if (!required.Contains(name))
            {
                found.Add($"newly required property {where}.{name}");
            }
        }

        foreach (var (name, property) in before["properties"]?.AsObject() ?? [])
        {
            if (after["properties"]?[name] is not JsonObject now)
            {
                found.Add($"removed property {where}.{name}");
                continue;
            }

            CompareSchema($"{where}.{name}", property as JsonObject, now, found);
        }

        CompareSchema($"{where}[]", before["items"] as JsonObject, after["items"] as JsonObject, found);
    }

    // A schema's kind: its reference, or its types as a sorted set; a schema with neither (a composition) has the empty shape.
    private static string Shape(JsonObject schema)
    {
        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            return reference;
        }

        return schema["type"] switch
        {
            JsonArray types => string.Join(",", types.Select(t => t?.GetValue<string>()).Order(StringComparer.Ordinal)),
            JsonValue type => type.GetValue<string>(),
            _ => "",
        };
    }
}
