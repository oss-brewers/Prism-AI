namespace PrismRag.Platform.Tests;

[Trait("Category", "Unit")]
public sealed class UnboundedSettingTests
{
    [Fact]
    public void A_number_without_a_minimum_or_maximum__takes_any_number__and_a_bounded_one_only_its_range()
    {
        var schema = System.Text.Json.JsonElement.Parse("""{"type":"object","properties":{"n":{"type":"number"},"floor":{"type":"integer","minimum":0},"ceiling":{"type":"integer","maximum":9}}}""");

        Infrastructure.SettingsSchemaCheck.Check(schema, Parse("""{"n":-1000000.5,"floor":12,"ceiling":-4}""")).Should().BeEmpty();
        Infrastructure.SettingsSchemaCheck.Check(schema, Parse("""{"floor":-1,"ceiling":10}""")).Select(failure => failure.Key).Should().BeEquivalentTo(["floor", "ceiling"]);
    }

    private static System.Text.Json.Nodes.JsonObject Parse(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
}
