using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>The compiled artifacts a test gives retrieval: one section of chunks, and the graph's neighbours.</summary>
internal sealed class SectionNavigation : INavigationService
{
    public IReadOnlyList<string> Section { get; set; } = [];

    public IReadOnlyList<string> Neighbours { get; set; } = [];

    public Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> datasets, string query, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<NavigatedDocument>>([]);

    public Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> datasets, DocumentId document, string? query, CancellationToken cancellationToken) => Task.FromResult<DocumentStructure?>(null);

    public Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(Section.Contains(chunkId) ? Section : []);

    public Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> datasets, string query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GraphNeighbourhood>>(Neighbours.Count == 0 ? [] : [new GraphNeighbourhood(datasets[0], "Acme", Neighbours)]);
}

[Trait("Category", "Unit")]
public sealed class ExpansionStepsTests
{
    private static IndexRecord Record(string id, string text, int ordinal) =>
        new() { Id = id, Workspace = Records.Workspace, Dataset = Records.Dataset, Fields = new Dictionary<string, object?> { [IndexFields.Kind] = "text", [IndexFields.Text] = text, [IndexFields.Ordinal] = ordinal } };

    [Fact]
    public void A_section__is_widened_around_its_chunk_nearest_first__within_the_budget()
    {
        // Five chunks of ten tokens each.
        IReadOnlyList<IndexRecord> section = [.. Enumerable.Range(0, 5).Select(index => Record($"c{index}", new string((char)('a' + index), 40), 4 - index))];

        var three = StructureExpansionStep.Widen(section, "c2", 30);
        var alone = StructureExpansionStep.Widen(section, "c2", 5);
        var all = StructureExpansionStep.Widen(section, "c0", 1000);

        StructureExpansionStep.Tokens(three!).Should().BeLessThanOrEqualTo(30 + 2, "the budget is never exceeded but for the joints");
        three.Should().Be($"{new string('d', 40)}\n\n{new string('c', 40)}\n\n{new string('b', 40)}", "the chunks are in reading order, by ordinal");
        alone.Should().Be(new string('c', 40), "the chunk itself is kept whatever the budget");
        all!.Split("\n\n").Should().HaveCount(5);
        StructureExpansionStep.Widen(section, "zz", 1000).Should().BeNull();
    }

    [Fact]
    public void The_graph__adds_at_most_a_quarter_of_top_n()
    {
        GraphExpansionStep.Cap(8).Should().Be(2);
        GraphExpansionStep.Cap(10).Should().Be(3);
        GraphExpansionStep.Cap(1).Should().Be(1);
    }

    [Fact]
    public async Task Structure_expansion__widens_a_result_to_its_section__and_with_the_option_off_changes_nothing()
    {
        var navigation = new SectionNavigation { Section = ["s1", "s2", "s3"] };
        using var harness = new RetrievalHarness(configure: services => services.AddSingleton<INavigationService>(navigation));
        await harness.SeedAsync(new Seed("s1", "The contract covers parts.", Ordinal: 0), new Seed("s2", "Warranty lasts two years.", Ordinal: 1), new Seed("s3", "Labour is not covered.", Ordinal: 2));

        var widened = await harness.ResponseAsync("warranty years", request => request with { Settings = request.Settings with { SimilarityThreshold = 0, TopN = 1, ExpandStructure = true }, IncludeTrace = true });
        var plain = await harness.ResponseAsync("warranty years", request => request with { Settings = request.Settings with { SimilarityThreshold = 0, TopN = 1 } });

        var chunk = widened.Chunks.Should().ContainSingle().Subject;
        chunk.Text.Should().Be("The contract covers parts.\n\nWarranty lasts two years.\n\nLabour is not covered.");
        chunk.Via.Should().Be("structure");
        widened.Trace!.Steps.Single(step => step.Id == RetrievalSteps.StructureExpansion).Notes.Single().Should().Be("1 result widened to its section.");
        plain.Chunks.Single().Text.Should().Be("Warranty lasts two years.");
        plain.Chunks.Single().Via.Should().BeNull();
    }

    [Fact]
    public async Task Graph_expansion__adds_the_neighbours_chunks_marked_via_graph__within_its_cap__and_with_the_option_off_adds_nothing()
    {
        var navigation = new SectionNavigation { Neighbours = ["n1", "n2", "hit"] };
        using var harness = new RetrievalHarness(configure: services => services.AddSingleton<INavigationService>(navigation));
        await harness.SeedAsync(new Seed("hit", "Acme supplies parts."), new Seed("n1", "Globex buys parts."), new Seed("n2", "Initech competes."));

        var expanded = await harness.ResponseAsync("Acme supplies", request => request with { Settings = request.Settings with { SimilarityThreshold = 0.3, TopN = 4, ExpandGraph = true } });
        var plain = await harness.ResponseAsync("Acme supplies", request => request with { Settings = request.Settings with { SimilarityThreshold = 0.3, TopN = 4 } });

        expanded.Chunks.Select(chunk => (chunk.Id, chunk.Via)).Should().Equal(("hit", null), ("n1", "graph"));
        plain.Chunks.Select(chunk => chunk.Id).Should().Equal("hit");
    }
}
