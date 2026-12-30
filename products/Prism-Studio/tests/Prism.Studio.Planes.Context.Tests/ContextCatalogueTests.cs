using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>The context catalogue (T10.2; design 03, sections 3 and 7): against a catalogue recorded in the shapes of Prism-RAG's published description,
/// through the context plane and its recorded host, every parser, chunker, enricher, compiler, function and strategy becomes a choice of its node
/// type with its settings; a catalogue with one more chunker gives one more choice with no change to Studio.</summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class ContextCatalogueTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Parts = ["parsers", "chunkers", "enrichers", "compilers", "functions", "strategies"];

    /// <summary>The node type, the field that chooses, the catalogue's part, the property of an item that names it, and whether each choice brings
    /// its settings, and under which property of the item.</summary>
    public static TheoryData<string, string, string, string, string?> Types => new()
    {
        { "parse", "parser", "parsers", "displayName", "optionsSchema" },
        { "chunk", "chunker", "chunkers", "displayName", "optionsSchema" },
        { "enrich", "enricher", "enrichers", "displayName", "optionsSchema" },
        { "compile", "compiler", "compilers", "displayName", "optionsSchema" },
        { "function", "function", "functions", "summary", null },
        { "strategy", "strategy", "strategies", "id", "sectionSchema" },
    };

    private static string Recorded(string part) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalogue", part + ".json"));

    private static async Task<ContextRig> RigAsync(PostgreSqlFixture postgres, Action<ContextPlaneOptions>? configure = null)
    {
        var rig = await ContextRig.CreateAsync(postgres, configure);
        foreach (var part in Parts)
        {
            rig.Rag.RecordedCatalogue[part] = Recorded(part);
        }

        return rig;
    }

    private static ContextNodeCatalogueProvider Provider(IContextPlane plane) => new(new NodeCatalogueProvider([BuiltInNodes.Instance]), plane);

    private static JsonElement Properties(NodeDescriptor descriptor) => descriptor.ConfigSchema.GetProperty("properties");

    [Theory]
    [MemberData(nameof(Types))]
    public async Task Every_component_of_the_catalogue_becomes_a_choice_with_its_settings(string type, string field, string part, string name, string? settings)
    {
        await using var rig = await RigAsync(postgres);
        var catalogue = await Provider(rig.Plane).CatalogueForAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        var recorded = JsonNode.Parse(Recorded(part))!.AsArray();

        var descriptor = catalogue.Find(type, CanvasKind.Context)!;
        descriptor.Provider.Should().Be("prism-rag");
        descriptor.UiHints.Should().ContainKey("lane", "the client lays the node out in its lane");
        var chooser = Properties(descriptor).GetProperty(field);
        chooser.GetProperty("x-options-from").GetString().Should().Be("context:" + part);
        chooser.TryGetProperty("enum", out _).Should().BeFalse("the choices are what the binding offers, not a list of Studio's");
        var choices = chooser.GetProperty("oneOf").EnumerateArray().ToList();
        choices.Select(c => c.GetProperty("const").GetString()).Should().Equal(recorded.Select(i => settings is null && i!["version"] is { } v
            ? $"{(string?)i["id"]}@{v.ToJsonString().Trim('"')}"
            : (string?)i!["id"]), "a function is chosen at its version (T10.3)");
        choices.Select(c => c.GetProperty("title").GetString()).Should().Equal(recorded.Select(i => (string?)i![name]));
        SchemaAnnotations.Check(descriptor.ConfigSchema).Should().BeEmpty("a plugin's own annotations that Studio does not know are left out");

        foreach (var item in recorded)
        {
            var id = (string)item!["id"]!;
            if (settings is null)
            {
                Properties(descriptor).TryGetProperty(id, out _).Should().BeFalse("a function is chosen and attached; its schema is its input");
                continue;
            }

            var section = Properties(descriptor).GetProperty(id);
            section.GetProperty("type").GetString().Should().Be("object");
            var own = item[settings]!["properties"]!.AsObject().Select(p => p.Key);
            section.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().Equal(own, "choosing {0} shows its settings", id);
            var shown = SchemaAnnotations.At(descriptor.ConfigSchema, "/" + id)!.VisibleWhen!.Value.GetProperty("all")[0];
            (shown.GetProperty("left").GetString(), shown.GetProperty("operator").GetString(), shown.GetProperty("right").GetString()).Should().Be((field, "equals", id));
        }
    }

    [Fact]
    public async Task What_cannot_be_used_now_is_offered_with_why_and_versions_are_kept()
    {
        await using var rig = await RigAsync(postgres);
        var offered = await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Local, Ct);
        offered.Parsers.Single(p => p.Id == "parsing.vision").Unavailable.Should().Be("No default vision model is set.");
        offered.Parsers.Single(p => p.Id == "parsing.pdf").Unavailable.Should().BeNull();
        offered.Strategies.Single(s => s.Id == "agentic").Unavailable.Should().Be("Prism-Agents is not registered on this host.");
        offered.Functions.Select(f => (f.Id, f.Version)).Should().Equal(("dates.normalise", "1"), ("entities.resolve", "2"), ("json.validate", "1"));

        var catalogue = await Provider(rig.Plane).CatalogueForAsync(ContextRig.Ana, ContextRig.Local, Ct);
        var strategy = catalogue.Find("strategy", CanvasKind.Context)!;
        var agentic = Properties(strategy).GetProperty("strategy").GetProperty("oneOf").EnumerateArray().Single(c => c.GetProperty("const").GetString() == "agentic");
        agentic.GetProperty("description").GetString().Should().Be("Not available: Prism-Agents is not registered on this host.");
        Properties(strategy).GetProperty("strategy").GetProperty("default").GetString().Should().Be("hybrid", "the binding has the default Studio draws");
        strategy.UiHints.GetValueOrDefault("strategy").Should().Be("true", "a type made from a binding's catalogue is still marked as the retrieval strategy");
        Properties(catalogue.Find("parse", CanvasKind.Context)!).GetProperty("parsing.vision").GetProperty("properties").GetProperty("prompt").TryGetProperty("x-internal", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_catalogue_with_one_more_chunker_gives_one_more_choice_with_no_code_change()
    {
        await using var rig = await RigAsync(postgres, o => o.CatalogueCacheFor = TimeSpan.Zero);
        var provider = Provider(rig.Plane);
        var before = await provider.CatalogueForAsync(ContextRig.Ana, ContextRig.Remote, Ct);

        var chunkers = JsonNode.Parse(Recorded("chunkers"))!.AsArray();
        chunkers.Add(new JsonObject
        {
            ["id"] = "semantic",
            ["displayName"] = "By meaning",
            ["acceptedBlockTypes"] = new JsonArray(),
            ["optionsSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["threshold"] = new JsonObject { ["type"] = "number" } } },
        });
        rig.Rag.RecordedCatalogue["chunkers"] = chunkers.ToJsonString();
        var after = await provider.CatalogueForAsync(ContextRig.Ana, ContextRig.Remote, Ct);

        int Choices(NodeCatalogue c) => Properties(c.Find("chunk", CanvasKind.Context)!).GetProperty("chunker").GetProperty("oneOf").GetArrayLength();
        Choices(after).Should().Be(Choices(before) + 1);
        Properties(after.Find("chunk", CanvasKind.Context)!).GetProperty("semantic").GetProperty("properties").TryGetProperty("threshold", out _).Should().BeTrue();
        after.ETag.Should().NotBe(before.ETag, "the palette's entity tag changes with what the binding offers");
        (await provider.CatalogueForAsync(ContextRig.Ana, ContextRig.Remote, Ct)).Should().BeSameAs(after, "an unchanged catalogue is assembled once");
    }

    [Fact]
    public async Task Without_a_binding_or_a_context_plane_the_catalogue_is_studios_own()
    {
        var inner = new NodeCatalogueProvider([BuiltInNodes.Instance]);
        var plane = new FakeContextPlane();

        (await new ContextNodeCatalogueProvider(inner, plane).CatalogueForAsync(ContextRig.Ana, null, Ct)).Should().BeSameAs(inner.Catalogue);
        (await new ContextNodeCatalogueProvider(inner, NullContextPlane.Instance).CatalogueForAsync(ContextRig.Ana, "main", Ct)).Should().BeSameAs(inner.Catalogue);
        new ContextNodeCatalogueProvider(inner, plane).Catalogue.Should().BeSameAs(inner.Catalogue);
        plane.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unknown_binding_is_the_planes_error()
    {
        await using var rig = await RigAsync(postgres);

        var asking = async () => await Provider(rig.Plane).CatalogueForAsync(ContextRig.Ana, "ghost", Ct);

        (await asking.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.NotFound);
    }
}
