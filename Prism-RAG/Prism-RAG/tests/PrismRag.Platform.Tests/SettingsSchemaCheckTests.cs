using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Platform.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>The check of a sandbox provider's settings against its schema (FR-ADM-004).</summary>
[Trait("Category", "Unit")]
public sealed class SettingsSchemaCheckTests
{
    private static readonly JsonElement _schema = JsonDocument.Parse("""
        {"type":"object","properties":{
          "url":{"type":"string"},
          "token":{"type":"string","writeOnly":true},
          "secret":{"type":"integer","writeOnly":false},
          "count":{"type":"integer","minimum":1,"maximum":10},
          "ratio":{"type":"number","minimum":0.5,"maximum":2.5},
          "on":{"type":"boolean"},
          "list":{"type":"array"},
          "map":{"type":"object"},
          "mode":{"type":"string","enum":["a","b"]},
          "loose":{}
        },"required":["url"]}
        """).RootElement.Clone();

    [Fact]
    public void Values_of_the_right_type_and_range_pass__and_a_secret_is_not_checked()
    {
        var given = Parse("""{"url":"https://x","token":12,"count":5,"ratio":1.5,"on":true,"list":[1],"map":{},"mode":"b","loose":[{}]}""");

        SettingsSchemaCheck.Check(_schema, given).Should().BeEmpty();
    }

    [Fact]
    public void Each_wrong_type__range__option__unknown_name_and_missing_requirement__is_named()
    {
        var given = Parse("""{"count":2.5,"ratio":3,"on":"yes","list":{},"map":[],"mode":"c","colour":"red","secret":"x","url":null}""");

        var failures = SettingsSchemaCheck.Check(_schema, given).ToLookup(failure => failure.Key, failure => failure.Value);

        failures["url"].Should().ContainSingle().Which.Should().Contain("required");
        failures["count"].Should().ContainSingle().Which.Should().Contain("integer");
        failures["ratio"].Should().ContainSingle().Which.Should().Contain("at most 2.5");
        failures["on"].Should().ContainSingle().Which.Should().Contain("boolean");
        failures["list"].Should().ContainSingle().Which.Should().Contain("array");
        failures["map"].Should().ContainSingle().Which.Should().Contain("object");
        failures["mode"].Should().ContainSingle().Which.Should().Contain("one of");
        failures["colour"].Should().ContainSingle().Which.Should().Contain("no such setting");
        failures["secret"].Should().ContainSingle().Which.Should().Contain("integer");
        SettingsSchemaCheck.Check(_schema, Parse("""{"url":"u","count":0}""")).Should().ContainSingle(failure => failure.Key == "count" && failure.Value.Contains("at least 1"));
        SettingsSchemaCheck.Check(_schema, Parse("""{"url":"u","ratio":0.1}""")).Should().ContainSingle(failure => failure.Value.Contains("at least 0.5"));
        SettingsSchemaCheck.Check(_schema, Parse("""{"url":"u","count":11}""")).Should().ContainSingle(failure => failure.Value.Contains("at most 10"));
    }

    [Fact]
    public void A_schema_without_properties_or_requirements__knows_no_setting_and_has_no_secrets()
    {
        var bare = JsonDocument.Parse("""{"type":"object"}""").RootElement;

        SettingsSchemaCheck.Check(bare, Parse("""{"x":1}""")).Should().ContainSingle(failure => failure.Key == "x");
        SettingsSchemaCheck.Check(bare, []).Should().BeEmpty();
        SettingsSchemaCheck.Secrets(bare).Should().BeEmpty();
        SettingsSchemaCheck.Secrets(_schema).Should().BeEquivalentTo(["token"]);
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
}
