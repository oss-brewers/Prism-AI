using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>The types of references (T5.4; L03, section 2.4): by the outputs a type declares and its configuration adds, by known schemas, and
/// what a field accepts.</summary>
public sealed class ValueTypeTests
{
    private static string TypeOf(CanvasDocument document, string nodeId, string reference)
    {
        var tree = new DocumentTree(document, ReachTests.Catalogue);
        var parsed = ReferenceParser.Parse("{{" + reference + "}}").Whole!;
        return ValueTypes.Of(tree, tree.Find(nodeId)!, parsed).Type;
    }

    private static readonly CanvasDocument Document = ReachTests.Flow(
        """
        [{"id":"begin","type":"begin"},
         {"id":"code","type":"code","config":{"source":"x","outputs":[{"name":"total","type":"number"},{"name":"rows","type":"array"},{"name":"odd","type":"date"}]}},
         {"id":"m","type":"message","config":{"text":"x"}}]
        """,
        """[{"from":"begin","to":"code"},{"from":"code","to":"m"}]""",
        variables: """{"conversation":[{"key":"count","type":"number"}],"environment":[{"key":"region","value":"eu"}]}""");

    [Theory]
    [InlineData("begin.query", "string")]
    [InlineData("begin.files", "array")]
    [InlineData("code.result", "any")]
    [InlineData("code.total", "number")]
    [InlineData("code.rows", "array")]
    [InlineData("code.odd", "any")]
    [InlineData("code", "object")]
    [InlineData("code.total.deeper", "any")]
    [InlineData("sys.conversation_turns", "number")]
    [InlineData("sys.query.length", "any")]
    [InlineData("conv.count", "number")]
    [InlineData("conv.unknown", "any")]
    [InlineData("env.region", "string")]
    [InlineData("ghost.text", "any")]
    public void A_path_has_the_type_its_outputs_and_scopes_give(string reference, string type)
    {
        TypeOf(Document, "m", reference).Should().Be(type);
    }

    [Theory]
    [InlineData("string", "string", true)]
    [InlineData("string", "number", true)]
    [InlineData("string", "boolean", true)]
    [InlineData("string", "array", false)]
    [InlineData("number", "number", true)]
    [InlineData("integer", "number", true)]
    [InlineData("number", "string", false)]
    [InlineData("boolean", "boolean", true)]
    [InlineData("object", "array", false)]
    [InlineData("array", "array", true)]
    [InlineData("file", "file", true)]
    [InlineData("file", "string", false)]
    [InlineData("any", "array", true)]
    [InlineData(null, "array", true)]
    [InlineData("array", "any", true)]
    [InlineData("date", "string", false)]
    public void A_field_accepts_the_types_of_l03(string? field, string value, bool accepted)
    {
        ValueTypes.Accepts(field, value).Should().Be(accepted);
    }

    [Fact]
    public void A_nodes_values_are_its_types_and_those_its_configuration_adds()
    {
        var tree = new DocumentTree(Document, ReachTests.Catalogue);

        ValueTypes.OutputValues(tree, tree.Find("code")!.Node).Select(v => v.Name).Should().Equal("result", "total", "rows", "odd");
        ValueTypes.OutputValues(tree, new CanvasNode("x", "no-such-type")).Should().BeEmpty();
        ValueTypes.BodyValues(tree, tree.Find("m")!.Node).Should().BeEmpty();
        NodeValueTypes.All.Should().Contain("file");
    }
}
