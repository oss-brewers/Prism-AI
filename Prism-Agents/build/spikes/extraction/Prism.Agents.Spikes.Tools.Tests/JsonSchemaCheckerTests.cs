using System.Text.Json;
using Prism.Agents.Spikes.Tools;

// Lifted from Prism-RAG tests/PrismRag.Abstractions.Tests/Agents/JsonSchemaCheckerTests.cs; only the namespaces changed.
namespace Prism.Agents.Spikes.Tools.Tests;

public sealed class JsonSchemaCheckerTests
{
    private static IReadOnlyList<string> Check(string schema, string value)
    {
        using var schemaDocument = JsonDocument.Parse(schema);
        using var valueDocument = JsonDocument.Parse(value);
        return JsonSchemaChecker.Check(schemaDocument.RootElement, valueDocument.RootElement);
    }

    [Theory]
    [InlineData("object", "{}")]
    [InlineData("array", "[]")]
    [InlineData("string", "\"a\"")]
    [InlineData("boolean", "true")]
    [InlineData("boolean", "false")]
    [InlineData("null", "null")]
    [InlineData("number", "1.5")]
    [InlineData("integer", "2")]
    [InlineData("unknown-type", "1")]
    public void A_value_of_the_type__is_valid(string type, string value) =>
        Check($$"""{"type":"{{type}}"}""", value).Should().BeEmpty();

    [Theory]
    [InlineData("object", "[]")]
    [InlineData("array", "{}")]
    [InlineData("string", "1")]
    [InlineData("boolean", "\"true\"")]
    [InlineData("null", "0")]
    [InlineData("number", "\"1\"")]
    [InlineData("integer", "2.5")]
    [InlineData("integer", "\"2\"")]
    public void A_value_of_another_type__is_refused_by_name(string type, string value) =>
        Check($$"""{"type":"{{type}}"}""", value).Should().ContainSingle().Which.Should().Be($"The configuration must be {type}.");

    [Fact]
    public void A_list_of_types__takes_any_of_them__and_a_type_that_is_neither_a_name_nor_a_list__is_ignored()
    {
        Check("""{"type":["string","null"]}""", "null").Should().BeEmpty();
        Check("""{"type":["string","null"]}""", "1").Should().ContainSingle().Which.Should().Be("The configuration must be string or null.");
        Check("""{"type":1}""", "1").Should().BeEmpty("a type that is not a name or a list is ignored");
    }

    [Fact]
    public void A_schema_of_true__takes_everything__and_one_of_false__takes_nothing()
    {
        Check("true", """{"a":1}""").Should().BeEmpty();
        Check("false", "1").Should().ContainSingle().Which.Should().Be("The configuration is not allowed.");
    }

    [Fact]
    public void Const_and_enum__compare_whole_values()
    {
        Check("""{"const":{"a":1}}""", """{"a":1}""").Should().BeEmpty();
        Check("""{"const":3}""", "4").Should().ContainSingle().Which.Should().Be("The configuration must be 3.");
        Check("""{"enum":["a","b"]}""", "\"b\"").Should().BeEmpty();
        Check("""{"enum":["a","b"]}""", "\"c\"").Should().ContainSingle().Which.Should().Be("The configuration must be one of \"a\", \"b\".");
        Check("""{"enum":"a"}""", "\"c\"").Should().BeEmpty("an enum that is not a list is ignored");
    }

    [Fact]
    public void Properties__are_checked_by_their_schemas__required_ones_named__and_others_by_additionalProperties()
    {
        const string schema = """
            {"type":"object","required":["name",7],"properties":{"name":{"type":"string","minLength":2},"a/b~c":{"type":"integer"}},
             "additionalProperties":{"type":"boolean"}}
            """;

        Check(schema, """{"name":"ok","a/b~c":3,"extra":true}""").Should().BeEmpty();
        Check(schema, """{"a/b~c":"x","extra":1}""").Should().BeEquivalentTo(
            "'/name' is required.",
            "'/a~1b~0c' must be integer.",
            "'/extra' must be boolean.");
        Check("""{"properties":{"a":{"type":"string"}},"additionalProperties":false}""", """{"a":"x","b":1}""").Should().Equal("'/b' is not allowed.");
        Check("""{"properties":[],"additionalProperties":true,"required":"a"}""", """{"b":1}""").Should().BeEmpty("properties and required that are not of their kind are ignored");
    }

    [Fact]
    public void Items_and_their_count__are_checked()
    {
        const string schema = """{"type":"array","minItems":2,"maxItems":3,"items":{"type":"integer","minimum":0}}""";

        Check(schema, "[1,2]").Should().BeEmpty();
        Check(schema, "[-1]").Should().BeEquivalentTo("The configuration must have at least 2 items.", "'/0' must be at least 0.");
        Check(schema, "[1,2,3,4]").Should().ContainSingle().Which.Should().Be("The configuration must have at most 3 items.");
        Check("""{"type":"array"}""", "[{}, 1]").Should().BeEmpty();
    }

    [Fact]
    public void A_strings_length__counts_its_characters_as_a_reader_does()
    {
        const string schema = """{"type":"string","minLength":2,"maxLength":3}""";

        Check(schema, "\"ab\"").Should().BeEmpty();
        Check(schema, "\"a\"").Should().ContainSingle().Which.Should().Be("The configuration must have at least 2 characters.");
        Check(schema, "\"abcd\"").Should().ContainSingle().Which.Should().Be("The configuration must have at most 3 characters.");
        Check(schema, "\"éé\"").Should().BeEmpty("two letters with combining accents are two characters");
        Check("""{"minLength":"2"}""", "\"a\"").Should().BeEmpty("a bound that is not a number is ignored");
    }

    [Theory]
    [InlineData("minimum", 1, "0", "at least 1")]
    [InlineData("maximum", 1, "2", "at most 1")]
    [InlineData("exclusiveMinimum", 1, "1", "more than 1")]
    [InlineData("exclusiveMaximum", 1, "1", "less than 1")]
    public void A_number_beyond_a_bound__is_refused(string keyword, int bound, string value, string relation)
    {
        Check($$"""{"{{keyword}}":{{bound}}}""", value).Should().ContainSingle().Which.Should().Be($"The configuration must be {relation}.");
        Check($$"""{"{{keyword}}":{{bound}}}""", "\"text\"").Should().BeEmpty("a bound applies to numbers only");
    }

    [Fact]
    public void A_number_within_every_bound__is_valid() =>
        Check("""{"minimum":0,"maximum":10,"exclusiveMinimum":-1,"exclusiveMaximum":11}""", "5").Should().BeEmpty();
}
