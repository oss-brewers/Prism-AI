using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Tests.Nodes;

/// <summary>Every descriptor's configuration schema (T5.3): a valid schema, its defaults satisfy it, and every annotation is one the list
/// knows; and the annotations as the picker, the panel and the validator read them.</summary>
public sealed class DescriptorSchemaTests
{
    public static TheoryData<string, CanvasKind> Descriptors => [.. BuiltInNodes.Instance.Describe().Select(d => (d.TypeId, d.Kinds[0]))];

    private static NodeDescriptor Of(string typeId, CanvasKind kind) => BuiltInNodes.Instance.Describe().Single(d => d.TypeId == typeId && d.Kinds.Contains(kind));

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void Every_descriptors_schema_is_an_object_schema_whose_annotations_are_known(string typeId, CanvasKind kind)
    {
        var schema = Of(typeId, kind).ConfigSchema;

        schema.GetProperty("type").GetString().Should().Be("object");
        SchemaAnnotations.Check(schema).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void Every_descriptors_defaults_satisfy_its_schema(string typeId, CanvasKind kind)
    {
        var schema = Of(typeId, kind).ConfigSchema;
        var defaults = new Dictionary<string, JsonElement>();
        foreach (var property in schema.TryGetProperty("properties", out var p) ? p.EnumerateObject() : default)
        {
            if (property.Value.TryGetProperty("default", out var value))
            {
                defaults[property.Name] = value;
                PlanSchema.Validate(property.Value, value).Should().BeEmpty($"the default of {property.Name} satisfies it");
            }
        }

        var config = JsonSerializer.SerializeToElement(defaults);
        PlanSchema.Validate(schema, config).Where(e => !e.Message.Contains("required", StringComparison.Ordinal)).Should().BeEmpty();
    }

    [Fact]
    public void The_annotations_of_a_field_are_read_with_its_pointer()
    {
        var schema = JsonElement.Parse("""
            {"type":"object","properties":{
              "prompt":{"type":"string","x-accepts":"template","x-order":2,"x-group":"Main"},
              "cases":{"type":"array","items":{"type":"object","properties":{"rule":{"type":"object","x-accepts":"rule"}}}},
              "design":{"type":"string","x-accepts":"design:agent,team","x-visible-when":{"field":"mode","equals":"design"}},
              "model":{"x-accepts":"model:chat","x-advanced":true},
              "source":{"type":"string","x-editor":"code"},
              "plugin":{"type":"string","x-options-from":"context:parsers"},
              "a/b":{"type":"string","x-accepts":"credential"},
              "plain":{"type":"string"}}}
            """);

        var fields = SchemaAnnotations.Read(schema);

        fields.Select(f => f.Pointer).Should().Equal("/prompt", "/cases/*/rule", "/design", "/model", "/source", "/plugin", "/a~1b");
        fields[0].Accepts!.Kind.Should().Be("template");
        fields[0].Order.Should().Be(2);
        fields[0].Group.Should().Be("Main");
        fields[2].Accepts!.Arguments.Should().Equal("agent", "team");
        fields[2].VisibleWhen!.Value.GetProperty("equals").GetString().Should().Be("design");
        fields[3].Advanced.Should().BeTrue();
        fields[3].Accepts!.Kind.Should().Be("model");
        fields[4].Editor.Should().Be("code");
        fields[5].OptionsFrom.Should().Be("context:parsers");
        SchemaAnnotations.At(schema, "/cases/*/rule")!.Accepts!.Kind.Should().Be("rule");
        SchemaAnnotations.At(schema, "/plain").Should().BeNull();
    }

    [Theory]
    [InlineData("reference", true)]
    [InlineData("template", true)]
    [InlineData("rule", true)]
    [InlineData("credential", true)]
    [InlineData("dataset", true)]
    [InlineData("design:flow", true)]
    [InlineData("design:agent,team,flow,context", true)]
    [InlineData("catalogue:mcp-server", true)]
    [InlineData("model:embedding", true)]
    [InlineData("design:robot", false)]
    [InlineData("design:", false)]
    [InlineData("catalogue:tool,skill", false)]
    [InlineData("catalogue", false)]
    [InlineData("model:music", false)]
    [InlineData("template:x", false)]
    [InlineData("colour", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void An_accepts_value_is_one_the_list_knows(string? text, bool known)
    {
        (AcceptsSpec.Parse(text) is not null).Should().Be(known);
    }

    [Theory]
    [InlineData("""{"x-colour":"red"}""", "not an annotation")]
    [InlineData("""{"x-accepts":"colour"}""", "x-accepts")]
    [InlineData("""{"x-accepts":3}""", "x-accepts")]
    [InlineData("""{"x-order":"first"}""", "whole number")]
    [InlineData("""{"x-order":1.5}""", "whole number")]
    [InlineData("""{"x-advanced":"yes"}""", "true or false")]
    [InlineData("""{"x-visible-when":"mode"}""", "an object")]
    [InlineData("""{"x-editor":""}""", "a name")]
    [InlineData("""{"x-group":4}""", "a name")]
    [InlineData("""{"x-options-from":null}""", "a name")]
    public void A_malformed_annotation_is_a_fault_at_its_field(string field, string fault)
    {
        var schema = JsonElement.Parse("""{"type":"object","properties":{"f":""" + field + "}}");

        var faults = SchemaAnnotations.Check(schema);

        faults.Should().ContainSingle().Which.Should().Match<SchemaFault>(f => f.Pointer == "/f" && f.Message.Contains(fault));
    }
}
