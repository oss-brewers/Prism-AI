using System.Text.Json.Nodes;

namespace Prism.Studio.Server.Tests;

/// <summary>T12.7: <c>openapi/v1.json</c> frozen as version 1. <c>openapi/v1.0.0.json</c> is the description version 1.0.0 shipped; the committed
/// description may add to it and never break it (<see cref="OpenApiCompatibility"/>). A change that must break it is a version 2, under its own
/// path. Run by <c>./build.ps1 openapi-check</c> with <see cref="ApiDescriptionTests"/>.</summary>
public sealed class ApiBaselineTests
{
    private static string Baseline => Path.Combine(Path.GetDirectoryName(ApiDescriptionTests.Committed())!, "v1.0.0.json");

    private static JsonNode Load(string path) => JsonNode.Parse(File.ReadAllText(path))!;

    [Fact]
    public void The_committed_description_breaks_nothing_of_version_1_0_0()
    {
        File.Exists(Baseline).Should().BeTrue("openapi/v1.0.0.json is the frozen description of version 1");
        OpenApiCompatibility.BreakingChanges(Load(Baseline), Load(ApiDescriptionTests.Committed())).Should().BeEmpty(
            "version 1 of the API only grows; a change that breaks it belongs to a version 2");
    }

    [Fact]
    public void The_baseline_itself_has_no_breaking_change() =>
        OpenApiCompatibility.BreakingChanges(Load(Baseline), Load(Baseline)).Should().BeEmpty();

    private static JsonNode Document(string paths = """{ "/a/{id}": { "get": { "parameters": [ { "name": "id", "in": "path", "required": true } ], "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Item" } } } }, "404": {} } } } }""",
                                     string schemas = """{ "Item": { "type": "object", "required": ["id"], "properties": { "id": { "type": "string" }, "kind": { "type": "string", "enum": ["a", "b"] } } } }""") =>
        JsonNode.Parse($$"""{ "openapi": "3.1.2", "paths": {{paths}}, "components": { "schemas": {{schemas}} } }""")!;

    [Fact]
    public void Adding_a_route_a_property_or_an_optional_parameter_is_not_breaking()
    {
        var current = Document(
            paths: """{ "/a/{id}": { "get": { "parameters": [ { "name": "id", "in": "path", "required": true }, { "name": "q", "in": "query" } ], "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Item" } } } } } }, "post": { "responses": { "201": {} } } }, "/b": { "get": { "responses": { "200": {} } } } }""",
            schemas: """{ "Item": { "type": "object", "required": ["id"], "properties": { "id": { "type": "string" }, "kind": { "type": "string", "enum": ["a", "b", "c"] }, "more": { "type": "integer" } } }, "Other": { "type": "object" } }""");
        OpenApiCompatibility.BreakingChanges(Document(), current).Should().BeEmpty();
    }

    [Theory]
    [InlineData("removed path", """{ }""", null)]
    [InlineData("removed operation", """{ "/a/{id}": { "put": { "responses": { "200": {} } } } }""", null)]
    [InlineData("removed success response", """{ "/a/{id}": { "get": { "parameters": [ { "name": "id", "in": "path", "required": true } ], "responses": { "204": {} } } } }""", null)]
    [InlineData("new required parameter", """{ "/a/{id}": { "get": { "parameters": [ { "name": "id", "in": "path", "required": true }, { "name": "q", "in": "query", "required": true } ], "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Item" } } } } } } } }""", null)]
    [InlineData("removed property", null, """{ "Item": { "type": "object", "required": ["id"], "properties": { "id": { "type": "string" } } } }""")]
    [InlineData("changed type", null, """{ "Item": { "type": "object", "required": ["id"], "properties": { "id": { "type": "integer" }, "kind": { "type": "string", "enum": ["a", "b"] } } } }""")]
    [InlineData("newly required property", null, """{ "Item": { "type": "object", "required": ["id", "kind"], "properties": { "id": { "type": "string" }, "kind": { "type": "string", "enum": ["a", "b"] } } } }""")]
    [InlineData("removed enum value", null, """{ "Item": { "type": "object", "required": ["id"], "properties": { "id": { "type": "string" }, "kind": { "type": "string", "enum": ["a"] } } } }""")]
    [InlineData("removed schema", null, """{ }""")]
    public void A_breaking_change_is_found(string kind, string? paths, string? schemas)
    {
        var current = paths is null && schemas is null ? Document() : schemas is null ? Document(paths: paths!) : Document(schemas: schemas);
        OpenApiCompatibility.BreakingChanges(Document(), current).Should().ContainSingle().Which.Should().StartWith(kind);
    }
}
