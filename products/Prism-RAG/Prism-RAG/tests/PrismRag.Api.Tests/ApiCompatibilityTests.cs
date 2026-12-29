using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Api.Tests;

/// <summary>
/// The compatibility of the published description and of the MCP tool list (C6.6; L10, section 8): a build may add, but a
/// removed operation, a renamed or removed response property, a changed type and a new required request field each break
/// a consumer that pinned the last released description. The release baseline is <c>openapi/released/v1.json</c> and
/// <c>openapi/released/mcp-tools.json</c>, written when a release is cut; until the first release there is none, and the
/// comparison with it is skipped while the seeded cases still prove the check.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ApiCompatibilityTests
{
    private const string Baseline = """
        {
          "paths": {
            "/rag/v1/datasets/{datasetId}": {
              "get": {
                "parameters": [ { "name": "datasetId", "in": "path", "required": true, "schema": { "type": "string" } } ],
                "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/DatasetDto" } } } } }
              },
              "patch": {
                "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/UpdateDatasetRequest" } } } },
                "responses": { "200": { } }
              }
            }
          },
          "components": {
            "schemas": {
              "DatasetDto": { "type": "object", "properties": { "id": { "type": "string" }, "name": { "type": "string" }, "documents": { "type": "integer" } } },
              "UpdateDatasetRequest": { "type": "object", "required": [], "properties": { "name": { "type": "string" } } }
            }
          }
        }
        """;

    [Fact]
    public void The_same_description__or_one_with_additions__is_compatible()
    {
        var added = Mutate(document =>
        {
            document["paths"]!["/rag/v1/datasets"] = JsonNode.Parse("""{ "get": { "responses": { "200": { } } } }""");
            document["components"]!["schemas"]!["DatasetDto"]!["properties"]!["tags"] = JsonNode.Parse("""{ "type": "array" }""");
            document["components"]!["schemas"]!["UpdateDatasetRequest"]!["properties"]!["description"] = JsonNode.Parse("""{ "type": "string" }""");
        });

        ApiCompatibility.Breaks(Parse(Baseline), Parse(Baseline)).Should().BeEmpty();
        ApiCompatibility.Breaks(Parse(Baseline), added).Should().BeEmpty();
    }

    [Fact]
    public void A_removed_operation__breaks() =>
        ApiCompatibility.Breaks(Parse(Baseline), Mutate(document => document["paths"]!["/rag/v1/datasets/{datasetId}"]!.AsObject().Remove("patch")))
            .Should().ContainSingle().Which.Should().Contain("PATCH /rag/v1/datasets/{datasetId}");

    [Fact]
    public void A_renamed_response_property__breaks()
    {
        var renamed = Mutate(document =>
        {
            var properties = document["components"]!["schemas"]!["DatasetDto"]!["properties"]!.AsObject();
            properties.Remove("documents");
            properties["documentCount"] = JsonNode.Parse("""{ "type": "integer" }""");
        });

        ApiCompatibility.Breaks(Parse(Baseline), renamed).Should().ContainSingle().Which.Should().Contain("DatasetDto.documents");
    }

    [Fact]
    public void A_changed_type__breaks() =>
        ApiCompatibility.Breaks(Parse(Baseline), Mutate(document => document["components"]!["schemas"]!["DatasetDto"]!["properties"]!["documents"]!["type"] = "string"))
            .Should().ContainSingle().Which.Should().Contain("DatasetDto.documents").And.Contain("integer").And.Contain("string");

    [Fact]
    public void A_new_required_request_field__breaks()
    {
        var required = Mutate(document =>
        {
            var request = document["components"]!["schemas"]!["UpdateDatasetRequest"]!;
            request["properties"]!["reason"] = JsonNode.Parse("""{ "type": "string" }""");
            request["required"] = new JsonArray("reason");
        });

        ApiCompatibility.Breaks(Parse(Baseline), required).Should().ContainSingle().Which.Should().Contain("UpdateDatasetRequest.reason");
    }

    [Fact]
    public void A_removed_tool__or_a_new_required_argument__breaks_the_mcp_tool_list()
    {
        var baseline = Parse("""[ { "name": "retrieve", "inputSchema": { "required": ["question"], "properties": { "question": { "type": "string" } } } }, { "name": "list_datasets", "inputSchema": { } } ]""");
        var removed = Parse("""[ { "name": "retrieve", "inputSchema": { "required": ["question"], "properties": { "question": { "type": "string" } } } } ]""");
        var required = Parse("""[ { "name": "retrieve", "inputSchema": { "required": ["question", "datasetIds"], "properties": { "question": { "type": "string" }, "datasetIds": { "type": "array" } } } }, { "name": "list_datasets", "inputSchema": { } } ]""");

        ApiCompatibility.ToolBreaks(baseline, baseline).Should().BeEmpty();
        ApiCompatibility.ToolBreaks(baseline, removed).Should().ContainSingle().Which.Should().Contain("list_datasets");
        ApiCompatibility.ToolBreaks(baseline, required).Should().ContainSingle().Which.Should().Contain("datasetIds");
    }

    [Fact]
    public void The_committed_description_and_tool_list__keep_what_the_last_release_published()
    {
        var root = SolutionRoot();
        var released = Path.Combine(root, "openapi", "released", "v1.json");
        var tools = Path.Combine(root, "openapi", "released", "mcp-tools.json");
        if (!File.Exists(released))
        {
            Assert.Skip("No release has been cut: openapi/released/v1.json is written by the first release (C7).");
        }

        ApiCompatibility.Breaks(Parse(File.ReadAllText(released)), Parse(File.ReadAllText(Path.Combine(root, "openapi", "v1.json")))).Should().BeEmpty();
        if (File.Exists(tools))
        {
            ApiCompatibility.ToolBreaks(Parse(File.ReadAllText(tools)), Parse(File.ReadAllText(Path.Combine(root, "tests", "PrismRag.Api.Tests", "Mcp", "tools.snapshot.json")))).Should().BeEmpty();
        }
    }

    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    private static JsonElement Mutate(Action<JsonNode> change)
    {
        var document = JsonNode.Parse(Baseline)!;
        change(document);
        return JsonElement.Parse(document.ToJsonString());
    }

    private static string SolutionRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("No PrismRag.slnx above " + AppContext.BaseDirectory);
    }
}

/// <summary>What breaks a consumer of a description, or of a tool list, that it pinned.</summary>
internal static class ApiCompatibility
{
    private static readonly string[] _methods = ["get", "put", "post", "delete", "patch"];

    /// <summary>The changes from the baseline to the current description that break a consumer of the baseline.</summary>
    public static IReadOnlyList<string> Breaks(JsonElement baseline, JsonElement current)
    {
        var breaks = new List<string>();
        var currentPaths = current.TryGetProperty("paths", out var paths) ? paths : default;
        foreach (var path in baseline.GetProperty("paths").EnumerateObject())
        {
            foreach (var method in _methods.Where(method => path.Value.TryGetProperty(method, out _)))
            {
                if (currentPaths.ValueKind != JsonValueKind.Object || !currentPaths.TryGetProperty(path.Name, out var operations) || !operations.TryGetProperty(method, out _))
                {
                    breaks.Add($"{method.ToUpperInvariant()} {path.Name} was removed.");
                }
            }
        }

        var baseSchemas = Schemas(baseline);
        var currentSchemas = Schemas(current);
        var requests = RequestSchemas(current);
        foreach (var (name, schema) in baseSchemas)
        {
            if (!currentSchemas.TryGetValue(name, out var now))
            {
                breaks.Add($"The schema {name} was removed.");
                continue;
            }

            var before = Properties(schema);
            var after = Properties(now);
            foreach (var (property, definition) in before)
            {
                if (!after.TryGetValue(property, out var changed))
                {
                    breaks.Add($"{name}.{property} was removed or renamed.");
                }
                else if (TypeOf(definition) is { } was && TypeOf(changed) is { } @is && was != @is)
                {
                    breaks.Add($"{name}.{property} changed from {was} to {@is}.");
                }
            }

            if (requests.Contains(name))
            {
                var wasRequired = Required(schema);
                breaks.AddRange(Required(now).Where(field => !wasRequired.Contains(field)).Select(field => $"{name}.{field} is a new required field."));
            }
        }

        return breaks;
    }

    /// <summary>The changes from the baseline tool list to the current one that break a client of the baseline.</summary>
    public static IReadOnlyList<string> ToolBreaks(JsonElement baseline, JsonElement current)
    {
        var breaks = new List<string>();
        var tools = current.EnumerateArray().ToDictionary(tool => tool.GetProperty("name").GetString()!, StringComparer.Ordinal);
        foreach (var tool in baseline.EnumerateArray())
        {
            var name = tool.GetProperty("name").GetString()!;
            if (!tools.TryGetValue(name, out var now))
            {
                breaks.Add($"The tool {name} was removed.");
                continue;
            }

            var was = Required(Input(tool));
            breaks.AddRange(Required(Input(now)).Where(argument => !was.Contains(argument)).Select(argument => $"The tool {name} requires the new argument {argument}."));
        }

        return breaks;
    }

    private static JsonElement Input(JsonElement tool) => tool.TryGetProperty("inputSchema", out var schema) ? schema : default;

    private static Dictionary<string, JsonElement> Schemas(JsonElement document) =>
        document.TryGetProperty("components", out var components) && components.TryGetProperty("schemas", out var schemas)
            ? schemas.EnumerateObject().ToDictionary(schema => schema.Name, schema => schema.Value, StringComparer.Ordinal)
            : [];

    private static Dictionary<string, JsonElement> Properties(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal)
            : [];

    private static HashSet<string> Required(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array
            ? [.. required.EnumerateArray().Select(field => field.GetString()!)]
            : [];

    // The schemas that request bodies name: a new required field breaks only a caller that sends one.
    private static HashSet<string> RequestSchemas(JsonElement document)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!document.TryGetProperty("paths", out var paths))
        {
            return names;
        }

        foreach (var operation in paths.EnumerateObject().SelectMany(path => _methods.Select(method => path.Value.TryGetProperty(method, out var found) ? found : default)).Where(operation => operation.ValueKind == JsonValueKind.Object))
        {
            if (operation.TryGetProperty("requestBody", out var body) && body.TryGetProperty("content", out var content))
            {
                foreach (var media in content.EnumerateObject())
                {
                    if (media.Value.TryGetProperty("schema", out var schema) && schema.TryGetProperty("$ref", out var reference))
                    {
                        names.Add(reference.GetString()!.Split('/')[^1]);
                    }
                }
            }
        }

        return names;
    }

    // A property's type as a reader sees it: its type, or the schema it refers to.
    private static string? TypeOf(JsonElement definition) =>
        definition.ValueKind != JsonValueKind.Object ? null
        : definition.TryGetProperty("type", out var type) ? type.ValueKind == JsonValueKind.Array ? string.Join("|", type.EnumerateArray().Select(item => item.GetString()).Where(item => item != "null")) : type.GetString()
        : definition.TryGetProperty("$ref", out var reference) ? reference.GetString()
        : null;
}
