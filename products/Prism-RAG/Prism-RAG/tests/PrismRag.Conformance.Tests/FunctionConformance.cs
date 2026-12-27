using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Functions;
using PrismRag.Conformance;
using PrismRag.Plugins.Functions;

namespace PrismRag.Conformance.Tests;

/// <summary><c>TCK-FUNCTION</c> on each of the twelve built-in functions (C4.5), with the cases that matter for each.</summary>
[Trait("Category", "Unit")]
public sealed class BuiltInFunctionConformance
{
    public static TheoryData<string> Functions { get; } = new(All().Select(function => function.Descriptor.Reference).ToArray());

    [Theory]
    [MemberData(nameof(Functions))]
    public async Task The_function__conforms(string reference)
    {
        var function = All().Single(candidate => candidate.Descriptor.Reference == reference);

        var faults = await FunctionKit.RunAsync(function, Samples(reference), cancellationToken: TestContext.Current.CancellationToken);

        faults.Should().BeEmpty();
    }

    [Fact]
    public void The_pack__has_the_twelve_functions_of_L06()
    {
        All().Select(function => function.Descriptor.Reference).Should().BeEquivalentTo(
            "dates.normalise@1", "entities.resolve@1", "text.normalise@1", "text.split@1", "headings.detect@1", "table.infer-types@1",
            "cluster.threshold@1", "tags.infer@1", "json.validate@1", "text.redact@1", "lookup.reference@1", "ids.hash@1");
    }

    [Fact]
    public async Task The_functions__give_what_their_code_gives()
    {
        var context = FunctionKit.Context;
        async Task<JsonNode?> Call(string reference, string input) =>
            await All().Single(function => function.Descriptor.Reference == reference).InvokeAsync(JsonNode.Parse(input), context, TestContext.Current.CancellationToken);

        (await Call("dates.normalise@1", """{"value":"March 2026"}"""))!["value"]!.ToJsonString().Should().Be("""{"from":"2026-03-01","to":"2026-03-31","granularity":"month"}""");
        (await Call("text.normalise@1", """{"text":"  Ｈｅｌｌｏ\t world "}"""))!["text"]!.GetValue<string>().Should().Be("Hello world");
        (await Call("text.split@1", """{"text":"a.b!c","delimiters":".!"}"""))!["parts"]!.AsArray().Count.Should().BeGreaterThan(1);
        (await Call("headings.detect@1", """{"paragraphs":["# Title","Some text.","## Part"]}"""))!["levels"]!.ToJsonString().Should().Be("[1,0,2]");
        (await Call("table.infer-types@1", """{"rows":[["1","2026-01-02","x"],["2","2026-02-03","y"]]}"""))!["columns"]!.AsArray().Select(column => column!["type"]!.GetValue<string>()).Should().Equal("WholeNumber", "Date", "Text");
        (await Call("cluster.threshold@1", """{"vectors":[[1,0],[0.99,0.01],[0,1]],"threshold":0.9,"ratio":1}"""))!["groups"]!.AsArray().Count.Should().Be(2);
        (await Call("tags.infer@1", """{"text":"x","examples":[{"tags":["finance"],"similarity":0.9},{"tags":["finance","legal"],"similarity":0.8}]}"""))!["tags"]![0]!["tag"]!.GetValue<string>().Should().Be("finance");
        (await Call("tags.infer@1", """{"text":"x"}"""))!["tags"]!.AsArray().Should().BeEmpty("with no examples it returns nothing");
        (await Call("json.validate@1", """{"value":{"a":"x"},"schema":{"type":"object","properties":{"a":{"type":"number"}}}}"""))!["findings"]![0]!["pointer"]!.GetValue<string>().Should().Be("/a");
        (await Call("ids.hash@1", """{"parts":["a","b"]}"""))!["value"]!.GetValue<string>().Should().HaveLength(26);
        (await Call("entities.resolve@1", """{"value":"ACME  Ltd","type":"Organisation"}"""))!["value"]!.GetValue<string>().Should().StartWith("entity/");
    }

    private static IReadOnlyList<IKnowledgeFunction> All()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return [new DatesNormalise(), new EntitiesResolve(), new TextNormalise(), new TextSplit(), new HeadingsDetect(), new TableInferTypes(),
            new ClusterThreshold(), new TagsInfer(), new JsonValidate(), new TextRedact(services), new LookupReference(), new IdsHash()];
    }

    private static IEnumerable<JsonNode?> Samples(string reference) => reference switch
    {
        "dates.normalise@1" => [JsonNode.Parse("""{"value":"1 March 2026"}"""), JsonNode.Parse("""{"value":"not a date"}""")],
        "cluster.threshold@1" => [JsonNode.Parse("""{"vectors":[[1,0],[0,1,0]],"threshold":0.5,"ratio":0.5}"""), JsonNode.Parse("""{"vectors":[],"threshold":0.5,"ratio":1}""")],
        "text.split@1" => [JsonNode.Parse("""{"text":"a``b","delimiters":"``"}""")],
        _ => [],
    };
}
