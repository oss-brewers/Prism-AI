using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Ingestion.Tests;

/// <summary>Which chunks the transformer enriches, and the settings a template gives it.</summary>
[Trait("Category", "Unit")]
public sealed class EnrichStageSettingsTests
{
    [Fact]
    public void The_transformer__enriches_a_chunk_by_its_index_text__and_never_one_kept_out_of_search()
    {
        var byIndexText = new Chunk { Id = "a", Kind = ChunkKind.Text, Ordinal = 0, Text = "  ", IndexText = "Indexed text." };
        var blankIndexText = new Chunk { Id = "b", Kind = ChunkKind.Text, Ordinal = 1, Text = "Text.", IndexText = " " };
        var readBack = new Chunk { Id = "c", Kind = ChunkKind.Text, Ordinal = 2, Text = "Parent." };
        readBack.Fields["searchable"] = JsonElement.Parse("false").Clone();
        var searchable = new Chunk { Id = "d", Kind = ChunkKind.Text, Ordinal = 3, Text = "Searched." };
        searchable.Fields["searchable"] = true;

        EnrichStage.IsEnriched(byIndexText).Should().BeTrue();
        EnrichStage.IsEnriched(blankIndexText).Should().BeFalse("the index text, when there is one, is what is enriched");
        EnrichStage.IsEnriched(readBack).Should().BeFalse();
        EnrichStage.IsEnriched(searchable).Should().BeTrue();
        EnrichStage.Enabled(JsonElement.Parse("[]")).Should().BeEmpty();
    }

    [Fact]
    public void The_transformer_of_a_template__takes_built_in_metadata_alone__and_fields_without_a_description_or_values()
    {
        var builtInOnly = new EnrichmentSettings(Questions: 2, BuiltInMetadata: ["file_name"]);
        var bareField = new EnrichmentSettings(MetadataFields: [new MetadataFieldDefinition("department", "text", null, null)]);

        var builtIn = Transformer(builtInOnly);
        var bare = Transformer(bareField);

        EnrichStage.Enabled(builtIn).Select(entry => entry.Id).Should().Equal("questions", "metadata");
        builtIn.GetProperty("questions").GetProperty("count").GetInt32().Should().Be(2);
        builtIn.GetProperty("metadata").GetProperty("fields").GetArrayLength().Should().Be(0);
        builtIn.GetProperty("metadata").GetProperty("builtIn")[0].GetString().Should().Be("file_name");
        builtIn.TryGetProperty("model", out _).Should().BeFalse();
        builtIn.TryGetProperty("required", out _).Should().BeFalse();
        var field = bare.GetProperty("metadata").GetProperty("fields")[0];
        field.GetProperty("description").GetString().Should().BeEmpty();
        field.GetProperty("values").GetArrayLength().Should().Be(0);
        bare.GetProperty("metadata").GetProperty("builtIn").GetArrayLength().Should().Be(0);
    }

    private static JsonElement Transformer(EnrichmentSettings enrichment) =>
        BuiltInStagePlan.Of(EffectiveConfiguration.From(Modes.General() with { Enrichment = enrichment }))!.Single(stage => stage.NodeType == IngestionStageTypes.Transformer).Config;
}
