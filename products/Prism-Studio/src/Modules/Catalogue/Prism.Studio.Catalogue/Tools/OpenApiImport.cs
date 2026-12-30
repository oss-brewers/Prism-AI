using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Prism.Studio.Catalogue.Tools;

/// <summary>An operation of an OpenAPI description, as the import lists it.</summary>
/// <param name="Id">Its <c>operationId</c>, or one made from its method and path when it has none.</param>
/// <param name="Method">The HTTP method, in upper case.</param>
/// <param name="Path">The path, as the description writes it.</param>
/// <param name="Summary">Its summary, when it has one.</param>
/// <param name="Risk">The risk its method suggests: <c>ReadOnly</c> for GET, <c>Destructive</c> for DELETE, <c>StateChanging</c> otherwise.</param>
public sealed record OpenApiOperationView(string Id, string Method, string Path, string? Summary, string Risk);

/// <summary>An operation read as an <c>http</c> source's settings and the schema of its arguments.</summary>
/// <param name="Operation">The operation.</param>
/// <param name="Settings">The <c>http</c> source's settings.</param>
/// <param name="ParameterSchema">The JSON Schema of the tool's arguments.</param>
/// <param name="Description">What the model reads: the operation's summary and description.</param>
public sealed record OpenApiTool(OpenApiOperationView Operation, JsonElement Settings, JsonElement ParameterSchema, string Description);

/// <summary>Reads an OpenAPI 3 description in JSON (T8.2; L05, section 7): its operations, and one operation as the settings of an <c>http</c>
/// tool, each parameter placed where the description puts it (path, query, header) and each property of a JSON body as a field of the body
/// template. <c>$ref</c> is followed within the document; a cycle stops at the repeated schema, which becomes an unconstrained value.</summary>
public static partial class OpenApiImport
{
    private static readonly string[] Methods = ["get", "put", "post", "delete", "patch"];

    /// <summary>The deepest a schema is followed.</summary>
    public const int MaxDepth = 32;

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NotArgument();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    /// <summary>Parses a description; null with the reason when it is not an OpenAPI 3 document in JSON.</summary>
    public static (JsonObject? Document, string? Problem) Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return (null, "The description must be OpenAPI 3 in JSON; a YAML description is to be converted to JSON first.");
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (JsonException failure)
        {
            return (null, $"The description is not valid JSON: {failure.Message}");
        }

        if (node is not JsonObject document || document["openapi"] is not JsonValue version || !version.TryGetValue<string>(out var v) || !v.StartsWith('3'))
        {
            return (null, "The description is not an OpenAPI 3 document: it has no 'openapi' member of version 3.");
        }

        return document["paths"] is JsonObject ? (document, null) : (null, "The description has no paths.");
    }

    /// <summary>The description's title, when it has one.</summary>
    public static string? Title(JsonObject document) => document["info"]?["title"] is JsonValue t && t.TryGetValue<string>(out var title) ? title : null;

    /// <summary>The addresses of its servers, in order.</summary>
    public static IReadOnlyList<string> Servers(JsonObject document) =>
        document["servers"] is JsonArray servers
            ? [.. servers.Select(s => s?["url"] is JsonValue u && u.TryGetValue<string>(out var url) ? url : null).OfType<string>()]
            : [];

    /// <summary>The operations, in the order of their paths and methods.</summary>
    public static IReadOnlyList<OpenApiOperationView> Operations(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var operations = new List<OpenApiOperationView>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, item) in (JsonObject)document["paths"]!)
        {
            if (Resolve(document, item) is not JsonObject methods)
            {
                continue;
            }

            foreach (var method in Methods)
            {
                if (methods[method] is not JsonObject operation)
                {
                    continue;
                }

                var id = operation["operationId"] is JsonValue o && o.TryGetValue<string>(out var given) && given.Length > 0 ? given : MadeId(method, path);
                while (!ids.Add(id))
                {
                    id += "-2";
                }

                var summary = operation["summary"] is JsonValue s && s.TryGetValue<string>(out var text) ? text : null;
                operations.Add(new OpenApiOperationView(id, method.ToUpperInvariant(), path, summary, RiskOf(method)));
            }
        }

        return operations;
    }

    /// <summary>One operation as an <c>http</c> tool; null with the reason when the operation or a server address is missing.</summary>
    public static (OpenApiTool? Tool, string? Problem) Tool(JsonObject document, string operationId, string? server)
    {
        ArgumentNullException.ThrowIfNull(document);
        var operations = Operations(document);
        if (operations.FirstOrDefault(o => o.Id == operationId) is not { } found)
        {
            return (null, $"The description has no operation '{operationId}': {string.Join(", ", operations.Select(o => o.Id))}.");
        }

        var servers = Servers(document);
        var address = server ?? (servers.Count > 0 ? servers[0] : null);
        if (address is null || !Uri.TryCreate(address, UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https"))
        {
            return (null, "The description names no absolute http or https server: give the server's address.");
        }

        var item = (JsonObject)Resolve(document, document["paths"]![found.Path])!;
        var operation = (JsonObject)item[found.Method.ToLowerInvariant()]!;
        var properties = new JsonObject();
        var required = new JsonArray();
        var query = new JsonObject();
        var headers = new JsonObject();
        var path = found.Path;
        var taken = new HashSet<string>(StringComparer.Ordinal);

        // Path-level parameters first, then the operation's, which override one of the same name and place.
        var parameters = new Dictionary<(string Name, string In), JsonObject>();
        foreach (var list in new[] { item["parameters"], operation["parameters"] })
        {
            if (list is not JsonArray array)
            {
                continue;
            }

            foreach (var entry in array)
            {
                if (Resolve(document, entry) is JsonObject parameter && Text(parameter, "name") is { } name && Text(parameter, "in") is { } place)
                {
                    parameters[(name, place)] = parameter;
                }
            }
        }

        foreach (var ((name, place), parameter) in parameters)
        {
            if (place is not ("path" or "query" or "header"))
            {
                continue;
            }

            var argument = ArgumentName(name, taken);
            var schema = Schema(document, parameter["schema"], 0, []) as JsonObject ?? new JsonObject();
            if (Text(parameter, "description") is { } about && schema["description"] is null)
            {
                schema["description"] = about;
            }

            properties[argument] = schema;
            if (place == "path" || (parameter["required"] is JsonValue r && r.TryGetValue<bool>(out var yes) && yes))
            {
                required.Add(argument);
            }

            switch (place)
            {
                case "path":
                    path = path.Replace("{" + name + "}", "{" + argument + "}", StringComparison.Ordinal);
                    break;
                case "query":
                    query[name] = "{" + argument + "}";
                    break;
                default:
                    headers[name] = "{" + argument + "}";
                    break;
            }
        }

        JsonNode? body = null;
        if (Resolve(document, operation["requestBody"]) is JsonObject requestBody && requestBody["content"] is JsonObject content
            && content.FirstOrDefault(c => c.Key.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) || c.Key.EndsWith("+json", StringComparison.OrdinalIgnoreCase)).Value is JsonObject media)
        {
            var bodyRequired = requestBody["required"] is JsonValue br && br.TryGetValue<bool>(out var must) && must;
            var schema = Schema(document, media["schema"], 0, []) as JsonObject ?? new JsonObject();
            if (schema["properties"] is JsonObject fields && fields.Count > 0)
            {
                var template = new JsonObject();
                var mandatory = schema["required"] is JsonArray list ? list.Select(n => n?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal) : [];
                foreach (var (field, fieldSchema) in fields)
                {
                    var argument = ArgumentName(field, taken);
                    properties[argument] = fieldSchema?.DeepClone() ?? new JsonObject();
                    template[field] = "{" + argument + "}";
                    if (bodyRequired && mandatory.Contains(field))
                    {
                        required.Add(argument);
                    }
                }

                body = template;
            }
            else
            {
                var argument = ArgumentName("body", taken);
                properties[argument] = schema;
                body = JsonValue.Create("{" + argument + "}");
                if (bodyRequired)
                {
                    required.Add(argument);
                }
            }
        }

        var settings = new JsonObject
        {
            ["method"] = found.Method,
            ["url"] = root.ToString().TrimEnd('/') + path,
        };
        if (query.Count > 0)
        {
            settings["query"] = query;
        }

        if (headers.Count > 0)
        {
            settings["headers"] = headers;
        }

        if (body is not null)
        {
            settings["body"] = body;
        }

        var parameterSchema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
        {
            parameterSchema["required"] = required;
        }

        var description = string.Join("\n\n", new[] { found.Summary, Text(operation, "description") }.Where(t => !string.IsNullOrWhiteSpace(t)));
        return (new OpenApiTool(found, JsonSerializer.SerializeToElement(settings), JsonSerializer.SerializeToElement(parameterSchema),
            description.Length > 0 ? description : $"{found.Method} {found.Path}"), null);
    }

    /// <summary>The server an operation's tool was registered with, read back from the tool's address: what stands before the operation's path, as
    /// <see cref="Tool"/> writes it. Null when the address is not that operation's.</summary>
    public static string? ServerOf(JsonObject document, string operationId, string registeredUrl)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(registeredUrl);
        const string Probe = "http://server.invalid";
        if (Tool(document, operationId, Probe).Tool is not { } tool || !tool.Settings.TryGetProperty("url", out var url) || url.GetString() is not { } made
            || !made.StartsWith(Probe, StringComparison.Ordinal))
        {
            return null;
        }

        var path = made[Probe.Length..];
        return registeredUrl.Length > path.Length && registeredUrl.EndsWith(path, StringComparison.Ordinal) ? registeredUrl[..^path.Length] : null;
    }

    /// <summary>The risk an operation's method suggests.</summary>
    public static string RiskOf(string method) => method.ToLowerInvariant() switch
    {
        "get" => "ReadOnly",
        "delete" => "Destructive",
        _ => "StateChanging",
    };

    private static string MadeId(string method, string path) => $"{method}-{NotSlug().Replace(path.ToLowerInvariant(), "-").Trim('-')}".TrimEnd('-');

    // A name a placeholder can hold: letters, digits and underscores, not starting with a digit, and not one already taken.
    private static string ArgumentName(string name, HashSet<string> taken)
    {
        var argument = NotArgument().Replace(name, "_");
        if (argument.Length == 0 || char.IsAsciiDigit(argument[0]))
        {
            argument = "_" + argument;
        }

        var candidate = argument;
        for (var i = 2; !taken.Add(candidate); i++)
        {
            candidate = string.Create(CultureInfo.InvariantCulture, $"{argument}_{i}");
        }

        return candidate;
    }

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    // Follows a $ref within the document, once.
    private static JsonNode? Resolve(JsonObject document, JsonNode? node)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (node is JsonObject o && Text(o, "$ref") is { } reference)
        {
            if (!seen.Add(reference))
            {
                return null;
            }

            node = Pointer(document, reference);
        }

        return node;
    }

    private static JsonNode? Pointer(JsonObject document, string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        JsonNode? node = document;
        foreach (var raw in reference[2..].Split('/'))
        {
            var segment = Uri.UnescapeDataString(raw).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            node = node switch
            {
                JsonObject o => o[segment],
                JsonArray a when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < a.Count => a[i],
                _ => null,
            };
        }

        return node;
    }

    // A schema with every $ref replaced by what it names; a reference already being followed is a cycle, and becomes an unconstrained value
    // that says so, as does a schema deeper than the limit.
    private static JsonNode Schema(JsonObject document, JsonNode? node, int depth, HashSet<string> following)
    {
        if (node is null)
        {
            return new JsonObject();
        }

        if (depth > MaxDepth)
        {
            return new JsonObject { ["description"] = "(nested too deeply to describe)" };
        }

        if (node is JsonObject o && Text(o, "$ref") is { } reference)
        {
            if (following.Contains(reference))
            {
                return new JsonObject { ["description"] = $"(recursive: {reference[(reference.LastIndexOf('/') + 1)..]})" };
            }

            following.Add(reference);
            var resolved = Schema(document, Pointer(document, reference), depth + 1, following);
            following.Remove(reference);
            return resolved;
        }

        switch (node)
        {
            case JsonObject schema:
                var copy = new JsonObject();
                foreach (var (key, value) in schema)
                {
                    copy[key] = key switch
                    {
                        "properties" when value is JsonObject fields => new JsonObject(fields.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)Schema(document, f.Value, depth + 1, following)))),
                        "items" or "additionalProperties" or "not" when value is JsonObject => Schema(document, value, depth + 1, following),
                        "allOf" or "anyOf" or "oneOf" when value is JsonArray options => new JsonArray([.. options.Select(x => (JsonNode?)Schema(document, x, depth + 1, following))]),
                        "example" or "examples" or "xml" or "externalDocs" or "discriminator" => null,
                        _ => value?.DeepClone(),
                    };
                }

                foreach (var dropped in copy.Where(p => p.Value is null && p.Key is "example" or "examples" or "xml" or "externalDocs" or "discriminator").Select(p => p.Key).ToList())
                {
                    copy.Remove(dropped);
                }

                return copy;
            default:
                return node.DeepClone();
        }
    }

    /// <summary>The SHA-256 of a description's bytes, as its blob is stored.</summary>
    public static string HashOf(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>The bytes a description is stored as.</summary>
    public static byte[] BytesOf(string text) => Encoding.UTF8.GetBytes(text);
}
