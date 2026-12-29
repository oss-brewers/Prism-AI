using System.Text.Json;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Publishing.Publication;

namespace Prism.Studio.Publishing.Tests;

/// <summary>T6.6 (L09, section 3.11): a node of a flow's draft cut out to run alone. What it refers to outside itself becomes conversation variables
/// whose defaults are the values given; its templates are otherwise kept; begin and containers do not run alone.</summary>
public sealed class NodeHarnessTests
{
    private static readonly NodeCatalogue Nodes = NodeCatalogue.From([BuiltInNodes.Instance]);

    private const string Flow = """
        {
          "schemaVersion": "2.0", "kind": "flow", "settings": { "limits": { "maxSteps": 40 } },
          "variables": { "conversation": [ { "key": "tier", "type": "string", "default": "bronze" }, { "key": "in_lookup", "type": "string" } ],
                         "environment": [ { "key": "region", "value": "eu" } ] },
          "nodes": [
            { "id": "begin", "type": "begin", "name": "Start", "config": { "mode": "conversational", "fields": [ { "key": "order", "type": "text", "required": true } ] } },
            { "id": "lookup", "type": "text", "config": { "operation": "merge", "text": "{{begin.order}}" } },
            { "id": "look-up", "type": "text", "config": { "operation": "merge", "text": "x" } },
            { "id": "reply", "type": "message",
              "config": { "text": "Order {{ lookup.text | upcase }} for {{conv.tier}} in {{env.region}}: {{look-up.text}}{% if lookup.text %}!{% endif %} ({{sys.query}})",
                          "onError": { "action": "branch" } } },
            { "id": "rounds", "type": "loop", "config": { "maxCount": 2 },
              "body": { "nodes": [ { "id": "count", "type": "text", "config": { "operation": "merge", "text": "{{loop.index}} of {{lookup.text}}" } } ], "edges": [] } }
          ],
          "edges": [ { "from": "begin", "to": "lookup" }, { "from": "lookup", "to": "look-up" }, { "from": "look-up", "to": "reply" },
                     { "from": "reply", "to": "rounds", "port": "error" } ]
        }
        """;

    private static CanvasDocument Read(string json)
    {
        var reading = CanvasReader.Read(json);
        reading.IsReadable.Should().BeTrue(reading.IsReadable ? "" : reading.Problem.Message);
        return reading.Document!;
    }

    private static JsonElement Json(string json) => JsonElement.Parse(json);

    private static Result<NodeHarnessDocument> Build(string node, string input, string flow = Flow) => NodeHarness.Build(Read(flow), node, Json(input), Nodes);

    [Fact]
    public void A_nodes_references_outside_it_become_conversation_variables_holding_the_values_given_and_its_templates_are_kept()
    {
        var built = Build("reply", """{ "lookup": { "text": "A-1009" }, "sys": { "query": "Where is it?" }, "conv": { "tier": "gold" }, "unread": 1 }""");

        built.IsSuccess.Should().BeTrue(built.Error?.Message);
        var (document, query) = (built.Value.Document, built.Value.Query);
        query.Should().Be("Where is it?");
        document.Nodes.Select(n => (n.Id, n.Type)).Should().Equal(("begin", "begin"), ("reply", "message"));
        document.Edges.Should().ContainSingle().Which.Should().Match<CanvasEdge>(e => e.From == "begin" && e.To == "reply" && e.Port == null);
        document.Nodes[0].Config.GetRawText().Should().Be("""{"mode":"conversational"}""", "begin keeps its mode and not its form, whose values nothing gives");
        document.Settings.GetProperty("limits").GetProperty("maxSteps").GetInt32().Should().Be(40);
        document.Variables.Environment.Should().ContainSingle(e => e.Key == "region");

        var reply = document.Nodes[1].Config;
        reply.GetProperty("text").GetString().Should().Be(
            "Order {{ conv.in_lookup_2.text | upcase }} for {{conv.tier}} in {{env.region}}: {{conv.in_look_up.text}}{% if conv.in_lookup_2.text %}!{% endif %} ({{sys.query}})");
        reply.GetProperty("onError").GetProperty("action").GetString().Should().Be("fail", "the error branch leads out of the node");

        var variables = document.Variables.Conversation.ToDictionary(v => v.Key);
        variables.Keys.Should().BeEquivalentTo("tier", "in_lookup", "in_lookup_2", "in_look_up");
        variables["tier"].Default!.Value.GetString().Should().Be("gold", "a value under conv is the declared variable's default");
        (variables["in_lookup_2"].Type, variables["in_lookup_2"].Default!.Value.GetProperty("text").GetString()).Should().Be(("object", "A-1009"));
        (variables["in_look_up"].Type, variables["in_look_up"].Default!.Value.ValueKind).Should().Be(("any", JsonValueKind.Null), "a root given nothing is null");
    }

    [Fact]
    public void The_message_is_begins_query_when_sys_gives_none_as_a_trace_records_it_and_a_node_in_a_body_reads_its_loop_from_the_input()
    {
        var built = Build("count", """{ "begin": { "query": "From the trace." }, "loop": { "index": 2 }, "lookup": { "text": "A-7" } }""");

        built.IsSuccess.Should().BeTrue(built.Error?.Message);
        built.Value.Query.Should().Be("From the trace.");
        built.Value.Document.Nodes.Select(n => n.Id).Should().Equal("begin", "count");
        built.Value.Document.Nodes[1].Config.GetProperty("text").GetString().Should().Be("{{conv.in_loop.index}} of {{conv.in_lookup_2.text}}");
        built.Value.Document.Variables.Conversation.Single(v => v.Key == "in_loop").Default!.Value.GetProperty("index").GetInt32().Should().Be(2);

        Build("lookup", "{}").Value.Query.Should().BeEmpty();
        NodeHarness.Build(Read(Flow), "lookup", default, Nodes).IsSuccess.Should().BeTrue("no input is an empty one");
    }

    [Theory]
    [InlineData("nowhere", "{}", "studio.not_found", "node")]
    [InlineData("begin", "{}", NodeHarness.NotRunnable, "node")]
    [InlineData("rounds", "{}", NodeHarness.NotRunnable, "node")]
    [InlineData("reply", "[1]", "studio.validation", "input")]
    [InlineData("reply", """{ "sys": "Hi" }""", "studio.validation", "input.sys")]
    [InlineData("reply", """{ "conv": 3 }""", "studio.validation", "input.conv")]
    public void Begin_a_container_an_unknown_node_and_a_malformed_input_are_refused(string node, string input, string code, string field)
    {
        var built = Build(node, input);

        built.IsFailure.Should().BeTrue();
        (built.Error!.Code, built.Error.Fields.Single().Field).Should().Be((code, field));
    }

    [Fact]
    public void Only_a_flows_node_runs_alone()
    {
        const string agent = """
            { "schemaVersion": "2.0", "kind": "agent", "nodes": [ { "id": "agent", "type": "agent", "config": { "instructions": "Help.", "model": "default" } } ], "edges": [] }
            """;

        var built = Build("agent", "{}", agent);

        (built.Error!.Code, built.Error.Kind).Should().Be((NodeHarness.NotRunnable, ErrorKind.Unprocessable));
    }
}
