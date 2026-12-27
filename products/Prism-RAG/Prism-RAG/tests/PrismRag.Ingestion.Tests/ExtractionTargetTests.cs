using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Documents;
using PrismRag.Ingestion.Stages;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Ingestion.Tests;

/// <summary>Where an extraction's items go in a document's chunks (L06, section 2; C4.7, <c>ExtractionTargetTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class ExtractionTargetTests
{
    private static readonly DocumentId _document = DocumentId.New();

    private static List<Chunk> Chunks() =>
    [
        new() { Id = "c1", Kind = ChunkKind.Text, Ordinal = 0, Text = "The supplier is   Acme Ltd, and the term is two years.", Pages = [1] },
        new() { Id = "c2", Kind = ChunkKind.Text, Ordinal = 1, Text = "Payment is due within thirty days.", Pages = [2] },
    ];

    private static ExtractionOutcome Outcome(string target, string? kind, params (string Json, string[] Sources)[] items) =>
        new("test", new string('a', 64), target, "document", [.. items.Select(item => new ExtractionItem(JsonNode.Parse(item.Json)!, item.Sources))], []) { Kind = kind };

    [Fact]
    public void Metadata__is_merged_into_every_chunk()
    {
        var (chunks, _, _) = ExtractionTargets.Apply([Outcome("metadata", null, ("""{"supplier":"Acme Ltd","years":2}""", ["c1", "c2"]))], Chunks(), _document);

        chunks.Should().HaveCount(2);
        chunks.Should().OnlyContain(chunk => ((Dictionary<string, object?>)chunk.Fields["metadata"]!).ContainsKey("supplier"));
        ((JsonElement)((Dictionary<string, object?>)chunks[1].Fields["metadata"]!)["years"]!).GetInt32().Should().Be(2);
    }

    [Fact]
    public void Records__are_added_with_their_kind__text__fields_and_pages()
    {
        var (chunks, _, _) = ExtractionTargets.Apply([Outcome("record", "obligation", ("""{"text":"Pay within thirty days","party":"buyer"}""", ["c2"]))], Chunks(), _document);

        var record = chunks.Single(chunk => chunk.Kind == ChunkKind.Record);
        record.Text.Should().Be("Pay within thirty days");
        record.Fields["recordKind"].Should().Be("x_obligation");
        record.Pages.Should().Equal(2);
        record.Ordinal.Should().Be(2);
    }

    [Fact]
    public void A_claim_whose_quote_is_not_in_its_chunk__is_dropped__and_one_whose_quote_is__is_kept()
    {
        var (chunks, warnings, _) = ExtractionTargets.Apply([Outcome("claims", null,
            ("""{"statement":"Acme is the supplier","quote":"The supplier is Acme Ltd","chunk":"c1"}""", ["c1"]),
            ("""{"statement":"Payment is in sixty days","quote":"sixty days","chunk":"c2"}""", ["c2"]))], Chunks(), _document);

        chunks.Where(chunk => chunk.Kind == ChunkKind.Claim).Should().ContainSingle().Which.Fields["source"].Should().Be("c1", "the quote matches with whitespace collapsed");
        warnings.Should().ContainSingle(warning => warning.Code == ExtractionTargets.ClaimDroppedWarning);
    }

    [Fact]
    public void Graph__memory_and_artifact_items__are_kept_for_their_consumers()
    {
        var (chunks, _, kept) = ExtractionTargets.Apply([Outcome("graph", null, ("""{"entities":[],"relations":[]}""", ["c1"])), Outcome("artifact:timeline", null, ("""{"events":[]}""", ["c1"]))], Chunks(), _document);

        chunks.Should().HaveCount(2);
        kept.Select(outcome => outcome.Target).Should().Equal("graph", "artifact:timeline");
    }
}
