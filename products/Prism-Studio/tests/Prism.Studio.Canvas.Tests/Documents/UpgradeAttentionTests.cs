using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>What an upgrade cannot carry over by itself is said, as points for the checklist (T5.2).</summary>
public sealed class UpgradeAttentionTests
{
    private const string Pipeline = """
        {"schemaVersion":"1.0","kind":"pipeline","nodes":[{"id":"begin","type":"begin"},{"id":"p","type":"parser"},{"id":"c","type":"chunker.token"},{"id":"i","type":"indexer"}],
         "edges":[{"from":"begin","to":"p"},{"from":"p","to":"c"},{"from":"c","to":"i"}]}
        """;

    [Fact]
    public void An_unbound_dataset_is_a_point_for_the_checklist()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse(Pipeline), new UpgradeContext { Binding = "main" });

        var point = result.Attention.Single();
        point.Key.Should().Be("upgrade.dataset_unbound");
        point.NodeId.Should().Be("begin");
        point.Pointer.Should().Be("/nodes/0/config");
        result.Document!["nodes"]![0]!["config"]!.AsObject().Should().BeEmpty();
    }

    [Fact]
    public void A_missing_binding_is_a_point_for_the_checklist()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse(Pipeline), new UpgradeContext { Dataset = "handbook" });

        var point = result.Attention.Single();
        point.Key.Should().Be("upgrade.binding_missing");
        point.Pointer.Should().Be("/settings");
        result.Document!["settings"]!.AsObject().ContainsKey("binding").Should().BeFalse();
        result.Document["nodes"]![0]!["config"]!["dataset"]!.GetValue<string>().Should().Be("handbook");
    }

    [Fact]
    public void With_both_known_nothing_needs_attention()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse(Pipeline), new UpgradeContext { Dataset = "handbook", Binding = "main" });

        result.Attention.Should().BeEmpty();
        result.Document!["settings"]!["binding"]!.GetValue<string>().Should().Be("main");
    }

    [Fact]
    public void A_binding_the_document_has_is_kept()
    {
        var json = JsonNode.Parse(Pipeline)!;
        json["settings"] = new JsonObject { ["binding"] = "own" };

        var result = CanvasUpgrade.ToCurrent(json, new UpgradeContext { Binding = "main", Dataset = "d" });

        result.Document!["settings"]!["binding"]!.GetValue<string>().Should().Be("own");
        result.Steps.Should().NotContain(s => s.Contains("/6 ", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_created_design_is_a_point_naming_it()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse("""
            {"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin"},{"id":"crew","type":"multi-agent","config":{"mode":"group","agents":["Writer"]}}],"edges":[]}
            """));

        result.Attention.Select(a => (a.Key, a.Arguments["design"])).Should().Equal(("upgrade.agent_created", "writer"), ("upgrade.team_created", "crew-team"));
        result.Attention[^1].Arguments["pattern"].Should().Be("sequential", "a mode 1.0 did not have is read as its default, sequential");
        result.Attention[0].Arguments["agent"].Should().Be("Writer");
    }

    [Fact]
    public void A_flow_needs_no_binding_or_dataset()
    {
        var result = CanvasUpgrade.ToCurrent(JsonNode.Parse("""{"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin"}],"edges":[]}"""));

        result.Attention.Should().BeEmpty();
    }
}
