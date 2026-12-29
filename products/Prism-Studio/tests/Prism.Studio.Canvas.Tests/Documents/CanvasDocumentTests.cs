using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>A document read and written back (T5.1): equal in canonical form, unknown properties included. Adapted from the moved
/// <c>CanvasSerializerTests</c>, for schema 2.0.</summary>
public sealed class CanvasDocumentTests
{
    internal const string Full = """
        {
          "schemaVersion": "2.0",
          "kind": "flow",
          "settings": { "limits": { "maxSteps": 200 } },
          "variables": {
            "conversation": [ { "key": "tier", "type": "string", "default": "standard" } ],
            "environment": [ { "key": "orderKey", "secret": true, "credential": "orders-api" }, { "key": "region", "value": "eu" } ]
          },
          "nodes": [
            { "id": "begin", "type": "begin", "config": { "mode": "conversational", "greeting": "Hi!" } },
            { "id": "loop", "type": "loop", "name": "Repeat", "config": { "max": 3 },
              "body": { "nodes": [ { "id": "inner", "type": "message" } ], "edges": [] } },
            { "id": "reply", "type": "message", "config": { "content": "{{answer.content}}", "ratio": 1.0, "onError": { "retries": 2, "action": "fail" } } }
          ],
          "edges": [ { "from": "begin", "to": "loop" }, { "from": "loop", "port": "done", "to": "reply" } ],
          "layout": { "begin": { "x": 0, "y": 0 } }
        }
        """;

    internal static CanvasDocument Read(string json)
    {
        var reading = CanvasReader.Read(json);
        reading.Problem.Should().BeNull();
        return reading.Document!;
    }

    private static string CanonicalText(string json) => Canonical.Text(JsonNode.Parse(json), CanonicalForm.CanvasDocument);

    [Fact]
    public void A_document_survives_the_round_trip()
    {
        var document = Read(Full);

        var again = Read(CanvasWriter.Text(document));

        CanvasWriter.Text(again).Should().Be(CanvasWriter.Text(document));
        again.Kind.Should().Be(CanvasKind.Flow);
        again.Settings.GetProperty("limits").GetProperty("maxSteps").GetInt32().Should().Be(200);
        again.Variables.Conversation.Single().Default!.Value.GetString().Should().Be("standard");
        again.Variables.Environment[0].Secret.Should().BeTrue();
        again.Variables.Environment[0].Credential.Should().Be("orders-api");
        again.Variables.Environment[1].Value.Should().Be("eu");
        again.Nodes[1].Body!.Nodes.Single().Id.Should().Be("inner");
        again.Nodes[1].Name.Should().Be("Repeat");
        again.Nodes[2].Config.GetProperty("onError").GetProperty("retries").GetInt32().Should().Be(2);
        again.Edges[1].Port.Should().Be("done");
        again.Edges[0].SourcePort.Should().Be(CanvasEdge.DefaultPort);
        CanvasWriter.Text(document).Should().Contain("\"ratio\":1.0", "a number is written back as it was read");
        CanvasWriter.Text(document).Should().Contain("\"layout\":{\"begin\"", "the layout is stored, though not hashed");
    }

    [Fact]
    public void Read_and_written_back_it_is_equal_in_canonical_form()
    {
        CanonicalText(CanvasWriter.Text(Read(Full))).Should().Be(CanonicalText(Full));
    }

    [Fact]
    public void Unknown_properties_at_every_level_are_kept_and_written_back()
    {
        const string json = """
            {
              "schemaVersion": "2.0", "kind": "flow", "future": { "a": [1, 2] },
              "variables": { "conversation": [ { "key": "k", "colour": "red" } ], "environment": [ { "key": "e", "value": "v", "note": 1 } ], "more": [] },
              "nodes": [
                { "id": "begin", "type": "begin", "badge": "new",
                  "body": { "nodes": [ { "id": "x", "type": "message", "pinned": true } ], "edges": [ { "from": "x", "to": "x", "weight": 2 } ], "zoom": 2 } }
              ],
              "edges": [ { "from": "begin", "to": "begin", "style": "dashed" } ]
            }
            """;

        var document = Read(json);
        var written = CanvasWriter.Text(document);

        CanonicalText(written).Should().Be(CanonicalText(json));
        document.Extra!.Should().ContainKey("future");
        document.Variables.Extra!.Should().ContainKey("more");
        document.Variables.Conversation[0].Extra!.Should().ContainKey("colour");
        document.Variables.Environment[0].Extra!.Should().ContainKey("note");
        document.Nodes[0].Extra!.Should().ContainKey("badge");
        document.Nodes[0].Body!.Extra!.Should().ContainKey("zoom");
        document.Nodes[0].Body!.Nodes[0].Extra!.Should().ContainKey("pinned");
        document.Nodes[0].Body!.Edges[0].Extra!.Should().ContainKey("weight");
        document.Edges[0].Extra!.Should().ContainKey("style");
    }

    [Theory]
    [InlineData("agent", CanvasKind.Agent)]
    [InlineData("team", CanvasKind.Team)]
    [InlineData("flow", CanvasKind.Flow)]
    [InlineData("context", CanvasKind.Context)]
    public void Each_of_the_four_kinds_is_read_and_written(string name, CanvasKind kind)
    {
        var json = $$"""{"schemaVersion":"2.0","kind":"{{name}}","nodes":[],"edges":[]}""";

        var document = Read(json);

        document.Kind.Should().Be(kind);
        CanvasWriter.ToJson(document)["kind"]!.GetValue<string>().Should().Be(name);
        CanvasSchema.Name(kind).Should().Be(name);
    }

    [Fact]
    public void What_a_reader_fills_in_does_not_change_the_canonical_form()
    {
        const string bare = """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin"}],"edges":[{"from":"a","to":"a"}],"variables":{"conversation":[{"key":"k"}],"environment":[{"key":"e"}]}}""";
        const string full = """{"schemaVersion":"2.0","kind":"flow","settings":{},"nodes":[{"id":"a","type":"begin","config":{}}],"edges":[{"from":"a","to":"a","port":"default"}],"variables":{"conversation":[{"key":"k","type":"string"}],"environment":[{"key":"e","secret":false}]}}""";

        var written = CanvasWriter.ToJson(Read(bare));

        written["settings"]!.ToJsonString().Should().Be("{}");
        written["nodes"]![0]!["config"]!.ToJsonString().Should().Be("{}");
        CanonicalText(written.ToJsonString()).Should().Be(CanonicalText(bare)).And.Be(CanonicalText(full));
    }

    [Fact]
    public void The_graph_is_the_documents_nodes_and_edges()
    {
        var document = Read(Full);

        document.Graph.Nodes.Should().BeSameAs(document.Nodes);
        document.Graph.Edges.Should().BeSameAs(document.Edges);
        CanvasEdge.IsContainerPort("loop:next").Should().BeTrue();
        CanvasEdge.IsContainerPort("done").Should().BeFalse();
        CanvasEdge.IsContainerPort(null).Should().BeFalse();
    }

    [Fact]
    public void A_document_built_in_code_is_written_with_its_defaults()
    {
        var document = new CanvasDocument { Kind = CanvasKind.Agent, Nodes = [new CanvasNode("agent", "agent")] };

        var json = CanvasWriter.ToJson(document);

        json["schemaVersion"]!.GetValue<string>().Should().Be(CanvasDocument.CurrentSchemaVersion);
        json["edges"]!.AsArray().Should().BeEmpty();
        json.ContainsKey("layout").Should().BeFalse("a null layout is not written");
        Read(json.ToJsonString()).Nodes.Single().Config.ValueKind.Should().Be(JsonValueKind.Object);
    }
}
