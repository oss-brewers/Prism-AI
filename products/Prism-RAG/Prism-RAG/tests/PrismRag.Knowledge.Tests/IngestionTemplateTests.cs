using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// A parsing mode written as an ingestion template's stages reads back as the same mode (C4.4,
/// <c>ParsingModeMigrationTests</c>): equal canonical JSON, so the same configuration hash, so no document is ingested
/// again because its dataset moved onto templates.
/// </summary>
[Trait("Category", "Unit")]
public sealed class IngestionTemplateMappingTests
{
    public static TheoryData<string> Shapes { get; } = new(
        "defaults of every template", "a chunk size and overlap", "long delimiters", "parser settings with vision", "every enrichment",
        "table column roles", "qa with its own chunk size", "child delimiters", "embedded fields and filename weight");

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_mode_written_as_stages__reads_back_as_the_same_mode(string shape)
    {
        foreach (var mode in Modes(shape))
        {
            var stages = IngestionTemplateMapping.ToStages(mode);

            var read = IngestionTemplateMapping.FromStages(stages);

            IngestionTemplateMapping.Canonical(read).Should().Be(IngestionTemplateMapping.Canonical(mode), $"{shape}: {mode.Template}");
        }
    }

    [Fact]
    public void A_built_in_template_s_stages__read_back_as_its_mode_s_defaults()
    {
        foreach (var template in ParsingModeDefaults.Templates)
        {
            var stages = IngestionTemplateMapping.ToStages(ParsingModeDefaults.For(template));

            // The built-in templates leave out the size, the overlap and the delimiters for a chunker that takes none.
            var chunk = (JsonObject)stages["chunk"]!;
            if (template is "qa" or "table" or "one" or "presentation" or "picture")
            {
                chunk.ContainsKey("chunkSize").Should().BeFalse(template);
            }

            IngestionTemplateMapping.FromStages(stages).Should().BeEquivalentTo(ParsingModeDefaults.For(template), options => options.ComparingByMembers<ParsingMode>(), template);
        }
    }

    [Fact]
    public void An_enrichment_that_turns_nothing_on__is_written_as_none()
    {
        var mode = ParsingModeDefaults.For("general") with { Enrichment = new EnrichmentSettings() };

        IngestionTemplateMapping.ToStages(mode).ContainsKey("enrich").Should().BeFalse();
        IngestionTemplateMapping.Canonical(IngestionTemplateMapping.FromStages(IngestionTemplateMapping.ToStages(mode))).Should().Be(IngestionTemplateMapping.Canonical(mode));
    }

    private static IEnumerable<ParsingMode> Modes(string shape)
    {
        var general = ParsingModeDefaults.For("general");
        return shape switch
        {
            "defaults of every template" => ParsingModeDefaults.Templates.Select(ParsingModeDefaults.For),
            "a chunk size and overlap" => [general with { Chunker = general.Chunker with { ChunkSize = 256, OverlapPercent = 15 } }],
            "long delimiters" => [general with { Chunker = general.Chunker with { Delimiters = ["##", "\n", "---"] } }],
            "parser settings with vision" => [ParsingModeDefaults.For("paper") with { Parser = new ParserSettings("1-3,7", true, new VisionSettings(true, "vision@main@scripted", "Describe it.", Tables: true), "speech@main@scripted", "pdf.layout") }],
            "every enrichment" => [general with
            {
                Enrichment = new EnrichmentSettings(5, 3, true, [new MetadataFieldDefinition("year", "number", "The year", null), new MetadataFieldDefinition("kind", "list", null, ["memo", "report"])], ["file_name"],
                    new Dictionary<string, string> { ["keywords"] = "Keywords, please.", ["documentSummary"] = "Sum it up." }, "chat@main@scripted", true, new AutoTagSettings(DatasetId.New(), 4)),
            }],
            "table column roles" => [ParsingModeDefaults.For("table") with { Chunker = ParsingModeDefaults.For("table").Chunker with { ColumnRoles = new Dictionary<string, string> { ["price"] = "metadata", ["name"] = "both" } } }],
            "qa with its own chunk size" => [ParsingModeDefaults.For("qa") with { Chunker = ParsingModeDefaults.For("qa").Chunker with { ChunkSize = 1024 } }],
            "child delimiters" => [ParsingModeDefaults.For("manual") with { Chunker = ParsingModeDefaults.For("manual").Chunker with { ChildDelimiters = "\n" } }],
            _ => [general with { Indexer = new IndexerSettings(0.3, ["text", "questions"]) }],
        };
    }
}

/// <summary>Whether an ingestion template's <c>match</c> accepts a document (C4.4, <c>TemplateMatchTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class TemplateMatchTests
{
    private static readonly Dictionary<string, JsonElement> _none = [];

    [Theory]
    [InlineData("application/pdf", "application/pdf", true)]
    [InlineData("application/*", "application/pdf; charset=binary", true)]
    [InlineData("text/*", "application/pdf", false)]
    [InlineData("TEXT/PLAIN", "text/plain", true)]
    public void Media_types__match_with_a_wildcard_after_the_slash(string pattern, string mediaType, bool matches) =>
        TemplateMatch.MediaTypeMatches(pattern, mediaType).Should().Be(matches);

    [Theory]
    [InlineData("contracts/**", "contracts/2026/acme.pdf", true)]
    [InlineData("contracts/*.pdf", "contracts/2026/acme.pdf", false)]
    [InlineData("**/*.pdf", "acme.pdf", true)]
    [InlineData("**/*.pdf", "a/b/acme.pdf", true)]
    [InlineData("invoice-??.pdf", "invoice-07.pdf", true)]
    [InlineData("invoice-??.pdf", "invoice-007.pdf", false)]
    public void Paths__match_a_glob_where_two_stars_cross_folders(string glob, string path, bool matches) =>
        TemplateMatch.Glob(glob).IsMatch(path).Should().Be(matches);

    [Fact]
    public void Metadata_conditions__all_and_any()
    {
        var metadata = new Dictionary<string, JsonElement>
        {
            ["year"] = JsonElement.Parse("2026"),
            ["kind"] = JsonElement.Parse("\"contract\""),
        };
        JsonObject Match(string json) => (JsonObject)JsonNode.Parse(json)!;

        TemplateMatch.Accepts(Match("""{"metadata":{"all":[{"key":"year","operator":"≥","value":2025},{"key":"kind","operator":"=","value":"contract"}]}}"""), "application/pdf", "a.pdf", metadata).Should().BeTrue();
        TemplateMatch.Accepts(Match("""{"metadata":{"all":[{"key":"year","operator":"<","value":2025}]}}"""), "application/pdf", "a.pdf", metadata).Should().BeFalse();
        TemplateMatch.Accepts(Match("""{"metadata":{"any":[{"key":"kind","operator":"in","value":["memo","contract"]},{"key":"missing","operator":"="}]}}"""), "application/pdf", "a.pdf", metadata).Should().BeTrue();
        TemplateMatch.Accepts(Match("""{"metadata":{"all":[{"key":"owner","operator":"is empty"}]}}"""), "application/pdf", "a.pdf", metadata).Should().BeTrue();
        TemplateMatch.Accepts(Match("""{"mediaTypes":["application/pdf"],"path":"contracts/**"}"""), "application/pdf", "notes/a.pdf", _none).Should().BeFalse("every part of a match must accept");
        TemplateMatch.Accepts(null, "anything/at-all", "x", _none).Should().BeTrue("no match takes every document");
    }
}
