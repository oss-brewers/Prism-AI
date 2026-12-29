using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Catalogue.Tools;

namespace Prism.Studio.Catalogue.Tests;

/// <summary>T8.2: an OpenAPI description read as tools without a service: what is not an OpenAPI 3 document in JSON is refused with its reason;
/// operations are named once each, a path item may be a <c>$ref</c>; a tool's arguments take the names a placeholder can hold, a cookie is not an
/// argument, a body that is not an object is one argument; a schema keeps its <c>allOf</c>, <c>anyOf</c> and <c>oneOf</c>, loses its examples, and
/// a reference outside the document, a cycle and a schema nested too deeply each become an unconstrained value.</summary>
[Trait("Category", "Unit")]
public sealed class OpenApiReadingTests
{
    private static JsonObject Document(string paths, string? components = null, string servers = """[{"url": "https://api.example.com/v1/"}]""") =>
        OpenApiImport.Parse($$"""{"openapi": "3.1.0", "info": {"title": 7}, "servers": {{servers}}, "paths": {{paths}}, "components": {{components ?? "{}"}}}""").Document!;

    public static TheoryData<string, string> Refused => new()
    {
        { "", "JSON" },
        { "openapi: 3.0.0", "JSON" },
        { "{\"openapi\": \"3.0.0\", ", "not valid JSON" },
        { """{"openapi": 3}""", "OpenAPI 3" },
        { """{"openapi": "2.0", "paths": {}}""", "OpenAPI 3" },
        { """{"openapi": "3.0.0"}""", "no paths" },
        { """{"openapi": "3.0.0", "paths": []}""", "no paths" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void What_is_not_an_openapi_3_document_in_json_is_refused_with_its_reason(string text, string reason)
    {
        var (document, problem) = OpenApiImport.Parse(text);
        document.Should().BeNull();
        problem.Should().Contain(reason);
    }

    [Fact]
    public void Operations_are_named_once_each_and_a_path_item_may_be_a_reference()
    {
        var document = Document("""
            {
              "/orders": {"get": {"operationId": "list", "summary": "The orders."}, "post": {"operationId": "list"}, "delete": {"operationId": ""}},
              "/orders/{id}": {"$ref": "#/components/pathItems/order"},
              "/broken": {"$ref": "#/components/pathItems/missing"},
              "/loop": {"$ref": "#/components/pathItems/loop"}
            }
            """, """{"pathItems": {"order": {"patch": {}}, "loop": {"$ref": "#/components/pathItems/loop"}}}""");

        OpenApiImport.Title(document).Should().BeNull("a title that is not text is no title");
        OpenApiImport.Operations(document).Select(o => (o.Id, o.Method, o.Risk)).Should().Equal(
            ("list", "GET", "ReadOnly"), ("list-2", "POST", "StateChanging"), ("delete-orders", "DELETE", "Destructive"), ("patch-orders-id", "PATCH", "StateChanging"));
    }

    [Fact]
    public void A_tools_arguments_take_names_a_placeholder_can_hold_and_a_cookie_is_not_one()
    {
        var document = Document("""
            {"/shops/{shop-id}/items": {
              "parameters": [{"name": "shop-id", "in": "path", "schema": {"type": "string"}}, {"$ref": "#/components/parameters/page"}, {"name": "no-place"}],
              "get": {
                "operationId": "items",
                "description": "Every item.",
                "parameters": [
                  {"name": "1st", "in": "query", "description": "The first item.", "schema": {"type": "integer", "example": 3}},
                  {"name": "1st", "in": "header", "required": true},
                  {"name": "session", "in": "cookie", "schema": {"type": "string"}},
                  {"$ref": "#/components/parameters/page"}
                ]
              }
            }}
            """, """{"parameters": {"page": {"name": "page", "in": "query", "schema": {"type": "integer", "description": "Its own."}, "description": "Ignored."}}}""");

        var (tool, problem) = OpenApiImport.Tool(document, "items", null);

        problem.Should().BeNull();
        var settings = tool!.Settings;
        settings.GetProperty("url").GetString().Should().Be("https://api.example.com/v1/shops/{shop_id}/items");
        settings.GetProperty("query").GetProperty("1st").GetString().Should().Be("{_1st}");
        settings.GetProperty("query").GetProperty("page").GetString().Should().Be("{page}");
        settings.GetProperty("headers").GetProperty("1st").GetString().Should().Be("{_1st_2}");
        var schema = tool.ParameterSchema;
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("shop_id", "page", "_1st", "_1st_2");
        schema.GetProperty("properties").GetProperty("_1st").GetProperty("description").GetString().Should().Be("The first item.");
        schema.GetProperty("properties").GetProperty("_1st").TryGetProperty("example", out _).Should().BeFalse("examples are not sent to a model");
        schema.GetProperty("properties").GetProperty("page").GetProperty("description").GetString().Should().Be("Its own.");
        schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().BeEquivalentTo("shop_id", "_1st_2");
        tool.Description.Should().Be("Every item.");
    }

    [Fact]
    public void A_body_that_is_not_an_object_is_one_argument_and_its_schema_keeps_its_combinations()
    {
        var document = Document("""
            {"/batches": {"put": {
              "operationId": "batch",
              "parameters": [{"name": "body", "in": "query", "schema": {"type": "string"}}],
              "requestBody": {"$ref": "#/components/requestBodies/batch"}
            }}}
            """, """
            {
              "requestBodies": {"batch": {"required": true, "content": {"text/plain": {}, "application/vnd.batch+json": {"schema": {"$ref": "#/components/schemas/batch"}}}}},
              "schemas": {
                "batch": {"type": "array", "items": {"$ref": "#/components/schemas/line"}, "examples": [[]], "xml": {"name": "b"}},
                "line": {"oneOf": [{"type": "string"}, {"$ref": "#/components/schemas/node"}], "anyOf": [true], "allOf": [{"not": {"type": "null"}}], "externalDocs": {}},
                "node": {"type": "object", "properties": {"child": {"$ref": "#/components/schemas/node"}, "far": {"$ref": "other.json#/x"}, "pick": {"$ref": "#/components/list/1"}}},
                "deep": {}
              },
              "list": [{"type": "string"}, {"type": "boolean"}]
            }
            """);

        var (tool, problem) = OpenApiImport.Tool(document, "batch", "http://localhost:8080");

        problem.Should().BeNull();
        tool!.Settings.GetProperty("url").GetString().Should().Be("http://localhost:8080/batches");
        tool.Settings.GetProperty("body").GetString().Should().Be("{body_2}", "the query parameter took the name body");
        tool.Description.Should().Be("PUT /batches");
        var body = tool.ParameterSchema.GetProperty("properties").GetProperty("body_2");
        body.GetProperty("type").GetString().Should().Be("array");
        body.TryGetProperty("examples", out _).Should().BeFalse();
        body.TryGetProperty("xml", out _).Should().BeFalse();
        var line = body.GetProperty("items");
        line.GetProperty("oneOf")[0].GetProperty("type").GetString().Should().Be("string");
        line.GetProperty("anyOf")[0].ValueKind.Should().Be(JsonValueKind.True);
        line.GetProperty("allOf")[0].GetProperty("not").GetProperty("type").GetString().Should().Be("null");
        line.TryGetProperty("externalDocs", out _).Should().BeFalse();
        var node = line.GetProperty("oneOf")[1].GetProperty("properties");
        node.GetProperty("child").GetProperty("description").GetString().Should().Be("(recursive: node)");
        node.GetProperty("far").EnumerateObject().Should().BeEmpty("a reference outside the description is an unconstrained value");
        node.GetProperty("pick").GetProperty("type").GetString().Should().Be("boolean");
        tool.ParameterSchema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().Equal("body_2");
    }

    [Fact]
    public void A_schema_nested_too_deeply_ends_in_a_value_that_says_so()
    {
        var nested = "{\"type\": \"string\"}";
        for (var i = 0; i < OpenApiImport.MaxDepth + 4; i++)
        {
            nested = $$"""{"type": "array", "items": {{nested}}}""";
        }

        var paths = """{"/deep": {"post": {"operationId": "deep", "requestBody": {"content": {"application/json": {"schema": {"type": "object", "properties": {"tree": TREE}}}}}}}}""";
        var document = Document(paths.Replace("TREE", nested, StringComparison.Ordinal));

        var (tool, _) = OpenApiImport.Tool(document, "deep", null);

        var level = tool!.ParameterSchema.GetProperty("properties").GetProperty("tree");
        while (level.TryGetProperty("items", out var inner))
        {
            level = inner;
        }

        level.GetProperty("description").GetString().Should().Be("(nested too deeply to describe)");
        tool.ParameterSchema.TryGetProperty("required", out _).Should().BeFalse("a body not required leaves its fields optional");
    }

    [Fact]
    public void A_tool_needs_its_operation_and_an_absolute_http_server()
    {
        var document = Document("""{"/a": {"get": {"operationId": "a"}}}""", servers: """[{"url": "ftp://files.example.com"}, {"description": "no address"}]""");

        OpenApiImport.Servers(document).Should().Equal("ftp://files.example.com");
        OpenApiImport.Tool(document, "b", null).Problem.Should().Be("The description has no operation 'b': a.");
        OpenApiImport.Tool(document, "a", null).Problem.Should().Contain("absolute http or https server");
        OpenApiImport.Tool(document, "a", "/relative").Problem.Should().Contain("absolute http or https server");
        OpenApiImport.Tool(document, "a", "https://api.example.com").Tool!.Description.Should().Be("GET /a");
        OpenApiImport.Servers(Document("{}", servers: "{}")).Should().BeEmpty();
    }
}
