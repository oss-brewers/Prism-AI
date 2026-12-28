using System.Text.Json;
using Prism.Studio.Canvas.Compilation;

namespace Prism.Studio.Canvas.Tests.Compilation;

/// <summary>An extract node's field list as a JSON Schema and back (T10.3; L04, section 6): each type both ways, a nested group, a choice's values, and
/// the schemas a field list cannot say.</summary>
public sealed class FieldSchemaTests
{
    private const string Fields = """
        [{"name":"t","type":"text","required":true,"description":"A text"},{"name":"n","type":"number"},{"name":"d","type":"date"},{"name":"b","type":"boolean"},
         {"name":"c","type":"choice","values":["x","y"]},{"name":"l","type":"list","items":{"type":"number"}},
         {"name":"g","type":"group","description":"Nested","fields":[{"name":"inner","type":"text","required":true},{"name":"deeper","type":"group","fields":[{"name":"z","type":"boolean"}]}]}]
        """;

    private const string Schema = """
        {"type":"object","properties":{"t":{"type":"string","description":"A text"},"n":{"type":"number"},"d":{"type":"string","format":"date"},"b":{"type":"boolean"},"c":{"type":"string","enum":["x","y"]},"l":{"type":"array","items":{"type":"number"}},"g":{"type":"object","properties":{"inner":{"type":"string"},"deeper":{"type":"object","properties":{"z":{"type":"boolean"}}}},"required":["inner"],"description":"Nested"}},"required":["t"]}
        """;

    [Fact]
    public void Each_field_type_becomes_its_schema()
    {
        FieldSchema.ToJsonSchema(JsonElement.Parse(Fields)).GetRawText().Should().Be(Schema.Trim());
        FieldSchema.Types.Should().BeEquivalentTo(["text", "number", "date", "boolean", "choice", "list", "group"]);
    }

    [Fact]
    public void Each_schema_a_field_list_gives_becomes_that_field_list_again()
    {
        var fields = FieldSchema.FromJsonSchema(JsonElement.Parse(Schema))!.Value;

        fields.GetRawText().Should().Be("""
            [{"name":"t","type":"text","description":"A text","required":true},{"name":"n","type":"number"},{"name":"d","type":"date"},{"name":"b","type":"boolean"},{"name":"c","type":"choice","values":["x","y"]},{"name":"l","type":"list","items":{"type":"number"}},{"name":"g","type":"group","fields":[{"name":"inner","type":"text","required":true},{"name":"deeper","type":"group","fields":[{"name":"z","type":"boolean"}]}],"description":"Nested"}]
            """.Trim());
        FieldSchema.ToJsonSchema(fields).GetRawText().Should().Be(Schema.Trim());
    }

    [Theory]
    [InlineData("""[{"name":"a","type":"colour"}]""", """{"type":"object","properties":{"a":{"type":"string"}}}""")]
    [InlineData("""[{"name":"a","type":"list"},{"name":"a","type":"number"},{"type":"number"},{"name":"","type":"text"},{"name":"b","type":"choice"}]""",
        """{"type":"object","properties":{"a":{"type":"array","items":{"type":"string"}},"b":{"type":"string","enum":[]}}}""")]
    [InlineData("""[{"name":"c","type":"choice","values":["x",3]},{"name":"g","type":"group"},{"name":"l","type":"list","items":"text"}]""",
        """{"type":"object","properties":{"c":{"type":"string","enum":["x"]},"g":{"type":"object"},"l":{"type":"array","items":{"type":"string"}}}}""")]
    [InlineData("""{"not":"a list"}""", """{"type":"object"}""")]
    [InlineData("""[]""", """{"type":"object"}""")]
    public void What_a_field_list_does_not_say_is_read_plainly(string fields, string schema) =>
        FieldSchema.ToJsonSchema(JsonElement.Parse(fields)).GetRawText().Should().Be(schema);

    [Theory]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","minLength":1}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":["string","integer"]}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","format":"email"}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string"},"b":{"type":"string"}},"required":["b","a"]}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","enum":["x",1]}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"array"}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"object","additionalProperties":false}}}""")]
    [InlineData("""{"type":"object","properties":{"a":{"type":"integer"}}}""")]
    [InlineData("""{"type":"object","properties":{"a":"string"}}""")]
    [InlineData("""{"type":"object","properties":[]}""")]
    [InlineData("""{"type":"object","title":"T"}""")]
    [InlineData("""{"type":"array"}""")]
    [InlineData("""[1]""")]
    public void A_schema_that_says_more_than_a_field_list_has_none(string schema) => FieldSchema.FromJsonSchema(JsonElement.Parse(schema)).Should().BeNull();

    [Fact]
    public void An_object_with_no_property_is_an_empty_field_list() =>
        FieldSchema.FromJsonSchema(JsonElement.Parse("""{"type":"object"}"""))!.Value.GetRawText().Should().Be("[]");
}
