using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>The document's hash (T5.1; L03, section 1): it ignores what never decides behaviour, and changes with what does.</summary>
public sealed class DocumentHashTests
{
    private static readonly CanvasDocument Document = CanvasDocumentTests.Read(CanvasDocumentTests.Full);
    private static readonly string Hash = CanvasWriter.Hash(Document);

    private static CanvasNode Node(string id) => Document.Nodes.Single(n => n.Id == id);

    private static CanvasDocument WithNode(CanvasNode node) => Document with { Nodes = [.. Document.Nodes.Select(n => n.Id == node.Id ? node : n)] };

    [Fact]
    public void It_is_sixty_four_lower_case_hexadecimal_digits()
    {
        Hash.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void It_ignores_the_layout()
    {
        CanvasWriter.Hash(Document with { Layout = JsonElement.Parse("""{"begin":{"x":99,"y":1}}""") }).Should().Be(Hash);
        CanvasWriter.Hash(Document with { Layout = null }).Should().Be(Hash);
    }

    [Fact]
    public void It_ignores_x_ui_extension_data_at_every_level()
    {
        var withUi = Document with
        {
            Extra = new Dictionary<string, JsonElement> { ["x-ui-zoom"] = JsonElement.Parse("1.5") },
            Nodes = [.. Document.Nodes.Select(n => n with { Extra = new Dictionary<string, JsonElement> { ["x-ui-colour"] = JsonElement.Parse("\"teal\"") } })],
        };

        CanvasWriter.Hash(withUi).Should().Be(Hash);
    }

    [Fact]
    public void Other_extension_data_is_part_of_it()
    {
        CanvasWriter.Hash(Document with { Extra = new Dictionary<string, JsonElement> { ["x-future"] = JsonElement.Parse("1") } }).Should().NotBe(Hash);
    }

    [Fact]
    public void It_ignores_the_order_of_nodes_edges_and_variables()
    {
        var shuffled = Document with
        {
            Nodes = [.. Document.Nodes.Reverse()],
            Edges = [.. Document.Edges.Reverse()],
            Variables = Document.Variables with { Environment = [.. Document.Variables.Environment.Reverse()] },
        };

        CanvasWriter.Hash(shuffled).Should().Be(Hash);
    }

    [Fact]
    public void It_ignores_the_order_inside_a_body()
    {
        var body = new CanvasGraph(
            [new CanvasNode("b", "message"), new CanvasNode("a", "message")],
            [new CanvasEdge("b", "a"), new CanvasEdge("a", "b")]);
        var reordered = body with { Nodes = [.. body.Nodes.Reverse()], Edges = [.. body.Edges.Reverse()] };

        CanvasWriter.Hash(WithNode(Node("loop") with { Body = reordered })).Should().Be(CanvasWriter.Hash(WithNode(Node("loop") with { Body = body })));
    }

    [Fact]
    public void It_ignores_the_order_of_properties()
    {
        var first = CanvasDocumentTests.Read("""{"schemaVersion":"2.0","kind":"context","nodes":[{"id":"a","type":"dataset","config":{"x":1,"y":{"b":2,"a":1}}}],"edges":[]}""");
        var second = CanvasDocumentTests.Read("""{"edges":[],"nodes":[{"config":{"y":{"a":1,"b":2},"x":1},"type":"dataset","id":"a"}],"kind":"context","schemaVersion":"2.0"}""");

        CanvasWriter.Hash(second).Should().Be(CanvasWriter.Hash(first));
    }

    [Fact]
    public void It_changes_with_a_nodes_name()
    {
        CanvasWriter.Hash(WithNode(Node("loop") with { Name = "Again" })).Should().NotBe(Hash);
        CanvasWriter.Hash(WithNode(Node("loop") with { Name = null })).Should().NotBe(Hash);
    }

    [Theory]
    [InlineData("""{"mode":"conversational","greeting":"Hello!"}""")]
    [InlineData("""{"mode":"conversational"}""")]
    [InlineData("""{"mode":"conversational","greeting":"Hi!","extra":false}""")]
    [InlineData("""{"mode":"task","greeting":"Hi!"}""")]
    public void It_changes_with_any_configuration_value(string config)
    {
        CanvasWriter.Hash(WithNode(Node("begin") with { Config = JsonElement.Parse(config) })).Should().NotBe(Hash);
    }

    [Fact]
    public void It_changes_with_an_edges_port_and_with_settings()
    {
        CanvasWriter.Hash(Document with { Edges = [Document.Edges[0] with { Port = "other" }, Document.Edges[1]] }).Should().NotBe(Hash);
        CanvasWriter.Hash(Document with { Settings = JsonElement.Parse("""{"limits":{"maxSteps":201}}""") }).Should().NotBe(Hash);
    }

    [Fact]
    public void A_number_hashes_by_its_value_not_its_spelling()
    {
        var one = CanvasDocumentTests.Read("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin","config":{"r":1.0,"n":1e3}}],"edges":[]}""");
        var other = CanvasDocumentTests.Read("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin","config":{"r":1,"n":1000}}],"edges":[]}""");

        CanvasWriter.Hash(other).Should().Be(CanvasWriter.Hash(one));
    }

    [Fact]
    public void The_hash_of_the_json_as_sent_is_the_hash_of_the_document_it_reads_as()
    {
        var json = JsonNode.Parse(CanvasDocumentTests.Full)!;

        CanvasWriter.Hash(json).Should().Be(Hash);
        CanvasWriter.CanonicalBytes(Document).Should().Equal(Canonical.Bytes(json, CanonicalForm.CanvasDocument));
    }
}
