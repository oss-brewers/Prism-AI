using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// The page the node reference is (WP-6.17): what it says of a node type from its descriptor. The committed page itself is
/// compared in the tests of the API host, which has every node type.
/// </summary>
[Trait("Category", "Unit")]
public sealed class NodeReferenceTests
{
    [Fact]
    public void A_type_is_described_with_its_ports__values__settings_and_body()
    {
        var page = NodeReference.Render(
        [
            new NodeDescriptor
            {
                TypeId = "test.loop",
                DisplayName = "Test loop",
                Category = NodeCategory.Shared,
                Description = "Repeats.",
                ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"maxCount":{"type":"integer","title":"Most rounds","default":10},"mode":{"type":["string","null"],"enum":["a","b"]},"model":{"type":"string","x-prismrag-resource":"model","description":"A | B"},"raw":{}},"required":["maxCount"]}"""),
                Inputs = [new NodePort("in", "text", AllowsMultiple: false)],
                Outputs = [new NodePort("default", "message")],
                ConfiguredOutputs = "cases",
                ConfiguredValues = "outputs",
                OutputValues = [new NodeValue("count", NodeValueTypes.Number, "The rounds.")],
                BodyScope = "loop",
                BodyValues = [new NodeValue("index", NodeValueTypes.Number, "The round.")],
                RequestPorts = ["approval"],
                RequiresSandbox = true,
                Repeatable = false,
            },
            new NodeDescriptor { TypeId = "test.plain", DisplayName = "Plain", Category = NodeCategory.Agent },
            new NodeDescriptor { TypeId = DebugSeedNodeFactory.TypeId, DisplayName = "Seed", Category = NodeCategory.Agent, UiHints = new Dictionary<string, string> { [DebugSeedNodeFactory.HiddenHint] = "true" } },
        ]);

        page.Should().Contain("### Test loop (`test.loop`)").And.Contain("Repeats.")
            .And.Contain("It is a container: its body is a graph of its own; may wait for a person: approval; runs code in the operator's sandbox; asks for confirmation before repeating its effect after a recovery.")
            .And.Contain("**Ports:** `default` (message), one per item of `cases`, by its name · **Input:** `in` (text, one edge)")
            .And.Contain("| `count` | number | The rounds. |").And.Contain("And one value per item of `outputs`, by its name and type.")
            .And.Contain("Its body reads (`{{loop.…}}`)").And.Contain("| `index` | number | The round. |")
            .And.Contain("| `maxCount` | integer | yes | Most rounds; default `10` |")
            .And.Contain("| `mode` | string or null | no | one of `a`, `b` |")
            .And.Contain("| `model` | string | no | A \\| B; names a model |")
            .And.Contain("| `raw` | any | no |  |")
            .And.Contain("### Plain (`test.plain`)").And.Contain("**Settings:** none.")
            .And.NotContain("Seed");
    }

    [Fact]
    public void The_page__has_the_agent_types__then_the_pipeline_types__then_those_of_both__each_by_name()
    {
        NodeDescriptor Type(string id, string name, NodeCategory category) => new() { TypeId = id, DisplayName = name, Category = category };

        var page = NodeReference.Render(
        [
            Type("z", "Zeta", NodeCategory.Shared),
            Type("b2", "Beta", NodeCategory.Agent) with { Description = "  Second by its id. ", ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"n":{"type":"integer","title":" Count ","description":"How many","default":3},"line":{"type":"string","description":"One\nline"}}}""") },
            Type("b1", "Beta", NodeCategory.Agent) with { RequiresSandbox = true, Outputs = [new NodePort("default", "message"), new NodePort("other", "text")] },
            Type("a", "Alpha", NodeCategory.Agent) with { Repeatable = false, Inputs = [new NodePort("left", "text", AllowsMultiple: true), new NodePort("right", "text", AllowsMultiple: false)], Outputs = [], ConfiguredValues = "outputs" },
            Type("hidden", "Hidden", NodeCategory.Agent) with { UiHints = new Dictionary<string, string> { [DebugSeedNodeFactory.HiddenHint] = "true" } },
            Type("shown", "Shown", NodeCategory.Shared) with { UiHints = new Dictionary<string, string> { [DebugSeedNodeFactory.HiddenHint] = "false", ["container"] = "true" }, OutputValues = [new NodeValue("v", NodeValueTypes.Any, "A|B")] },
        ]);

        page.Should().Be("""
            # Node reference

            **Level:** Intermediate → Advanced · **Status:** Available now — generated from the node types' descriptors; a test fails when this page and the catalogue differ

            ## In short

            Every node type a canvas can use, as the catalogue (`GET /api/v1/catalog/nodes`) describes it: what it does, the ports an edge leaves from, the values later nodes reference as `{{nodeId.name}}`, and its settings. A container's body reads its own variables as `{{loop.name}}` or `{{item.name}}`.

            ## Agent canvases

            ### Alpha (`a`)

            It asks for confirmation before repeating its effect after a recovery.

            **Ports:** none · **Input:** `left` (text, several edges), `right` (text, one edge)

            **Writes:** And one value per item of `outputs`, by its name and type.

            **Settings:** none.

            ### Beta (`b1`)

            It runs code in the operator's sandbox.

            **Ports:** `default` (message), `other` (text)

            **Settings:** none.

            ### Beta (`b2`)

            Second by its id.

            **Ports:** none

            **Settings:**

            | Setting | Type | Required | What it is |
            |---|---|---|---|
            | `n` | integer | no | Count; How many; default `3` |
            | `line` | string | no | One line |

            ## Both kinds of canvas

            ### Shown (`shown`)

            It is a container: its body is a graph of its own.

            **Ports:** none

            **Writes:**

            | Value | Type | Holds |
            |---|---|---|
            | `v` | any | A\|B |

            **Settings:** none.

            ### Zeta (`z`)

            **Ports:** none

            **Settings:** none.

            """.ReplaceLineEndings("\n") + "\n");
    }
}
