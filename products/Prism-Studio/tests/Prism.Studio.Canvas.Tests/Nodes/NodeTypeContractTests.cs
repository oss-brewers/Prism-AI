using System.Collections.Frozen;
using System.Text.Json;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Nodes;

/// <summary>The conformance cases an extension's node type must pass (T5.3), run over every descriptor of the solution; and each case shown to
/// fail on a type that breaks it.</summary>
public sealed class NodeTypeContractTests
{
    public static TheoryData<string, CanvasKind> Descriptors => [.. BuiltInNodes.Instance.Describe().Select(d => (d.TypeId, d.Kinds[0]))];

    private static readonly NodeDescriptor Good = new()
    {
        TypeId = "sample.node",
        DisplayName = "Sample",
        Category = "data",
        ConfigSchema = JsonElement.Parse("""{"type":"object","properties":{"cases":{"type":"array","items":{"type":"object"}},"n":{"type":"integer","default":2}},"required":["n"]}"""),
        Inputs = [new NodePort("in", "any")],
        Outputs = [new NodePort("default", "any")],
        ConfiguredOutputs = "/cases",
        OutputValues = [new NodeValue("text", NodeValueTypes.String)],
        RequestPorts = [NodeRequestKinds.Approval],
    };

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void Every_descriptor_of_the_solution_conforms(string typeId, CanvasKind kind)
    {
        var descriptor = BuiltInNodes.Instance.Describe().Single(d => d.TypeId == typeId && d.Kinds.Contains(kind));

        NodeDescriptorRules.Check(descriptor).Should().BeEmpty();
    }

    [Fact]
    public void The_solutions_descriptors_conform_together()
    {
        NodeDescriptorRules.Check(BuiltInNodes.Instance.Describe()).Should().BeEmpty();
    }

    [Fact]
    public void A_conforming_type_has_no_fault()
    {
        NodeDescriptorRules.Check(Good).Should().BeEmpty();
    }

    public static TheoryData<string, string> Broken => new()
    {
        { "id", "type id" },
        { "name", "display name" },
        { "category", "category" },
        { "kinds", "each kind" },
        { "version", "type version" },
        { "schema", "object schema" },
        { "annotation", "not an annotation" },
        { "type", "JSON Schema's" },
        { "default", "default does not satisfy" },
        { "required", "required member" },
        { "subschema", "a schema is an object" },
        { "port", "unique names" },
        { "colon", "without a colon" },
        { "request", "input, approval or wait" },
        { "configured", "configured outputs point" },
        { "value-name", "named as references" },
        { "value-type", "types of L03" },
        { "value-twice", "values have unique names" },
        { "scope", "body scope" },
        { "body-values", "body values need" },
        { "role", "belongs to the kinds" },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void Each_case_fails_on_a_type_that_breaks_it(string broken, string fault)
    {
        var descriptor = broken switch
        {
            "id" => Good with { TypeId = "Sample" },
            "name" => Good with { DisplayName = " " },
            "category" => Good with { Category = "misc" },
            "kinds" => Good with { Kinds = [] },
            "version" => Good with { TypeVersion = "" },
            "schema" => Good with { ConfigSchema = JsonElement.Parse("""{"type":"string"}""") },
            "annotation" => Good with { ConfigSchema = JsonElement.Parse("""{"type":"object","properties":{"a":{"x-colour":"red"}}}""") },
            "type" => Good with { ConfigSchema = JsonElement.Parse("""{"type":"object","properties":{"a":{"type":"text"}}}""") },
            "default" => Good with { ConfigSchema = JsonElement.Parse("""{"type":"object","properties":{"a":{"type":"integer","default":"two"}}}""") },
            "required" => Good with { ConfigSchema = JsonElement.Parse("""{"type":"object","properties":{},"required":["a"]}""") },
            "subschema" => Good with { ConfigSchema = JsonElement.Parse("""{"type":"object","properties":{"a":true}}""") },
            "port" => Good with { Outputs = [new NodePort("x", "any"), new NodePort("x", "any")] },
            "colon" => Good with { Outputs = [new NodePort("loop:next", "any")] },
            "request" => Good with { RequestPorts = ["phone"] },
            "configured" => Good with { ConfiguredOutputs = "/n" },
            "value-name" => Good with { OutputValues = [new NodeValue("two words")] },
            "value-type" => Good with { OutputValues = [new NodeValue("x", "date")] },
            "value-twice" => Good with { OutputValues = [new NodeValue("x"), new NodeValue("x")] },
            "scope" => Good with { BodyScope = "loop" },
            "body-values" => Good with { BodyValues = [new NodeValue("i")] },
            "role" => Good with { Role = NodeRole.Hub },
            _ => throw new ArgumentOutOfRangeException(nameof(broken)),
        };

        NodeDescriptorRules.Check(descriptor).Should().Contain(f => f.Contains(fault, StringComparison.Ordinal));
    }

    [Fact]
    public void An_attachment_names_a_port_of_the_hub()
    {
        var hub = Good with { TypeId = "hub", Kinds = [CanvasKind.Agent], Role = NodeRole.Hub, ConfiguredOutputs = null, Inputs = [new NodePort("tools", "attachment")] };
        var good = hub with { TypeId = "tool", Role = NodeRole.Attachment, Inputs = [], UiHints = new Dictionary<string, string> { ["port"] = "tools" }.ToFrozenDictionary() };
        var stray = good with { TypeId = "stray", UiHints = new Dictionary<string, string> { ["port"] = "pockets" }.ToFrozenDictionary() };

        NodeDescriptorRules.Check([hub, good]).Should().BeEmpty();
        NodeDescriptorRules.Check([hub, good, stray]).Should().ContainSingle().Which.Should().StartWith("stray:");
    }
}
