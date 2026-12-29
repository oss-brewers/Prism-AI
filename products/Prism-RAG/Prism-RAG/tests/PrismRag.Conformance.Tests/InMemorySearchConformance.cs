using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Testing.Plugins;

namespace PrismRag.Conformance.Tests;

public abstract class InMemorySearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    public override ISearchIndexProvider Provider { get; } = new InMemorySearchIndexProvider(masked);
}

public sealed class InMemorySearchIndexFixture() : InMemorySearchFixture(SearchCapabilities.None);

public sealed class WithoutFusionFixture() : InMemorySearchFixture(SearchCapabilities.ServerSideFusion);

public sealed class WithoutRankFeaturesFixture() : InMemorySearchFixture(SearchCapabilities.RankFeatures);

public sealed class WithoutRegexFixture() : InMemorySearchFixture(SearchCapabilities.Regex);

public sealed class WithoutHighlightFixture() : InMemorySearchFixture(SearchCapabilities.Highlight);

// A store with the dense leg only, as the vector-store bridge is (WP-10.3): the kit's cases about scope, availability and
// rank features search the dense leg instead.
public sealed class WithoutLexicalFixture() : InMemorySearchFixture(SearchCapabilities.Lexical | SearchCapabilities.ServerSideFusion | SearchCapabilities.Highlight);

// A store whose collections are fixed at creation (C7.2): the schema migration rebuilds them instead of adding fields.
public sealed class WithoutAddFieldsFixture() : InMemorySearchFixture(SearchCapabilities.AddFields);

public sealed class WithoutOptionalCapabilitiesFixture() : InMemorySearchFixture(
    SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Regex | SearchCapabilities.Highlight
    | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The whole kit against the in-memory store with every capability.</summary>
public sealed class InMemorySearchIndexConformance(InMemorySearchIndexFixture fixture)
    : SearchIndexConformanceTests<InMemorySearchIndexFixture>(fixture), IClassFixture<InMemorySearchIndexFixture>;

// The whole kit again, each time with one capability masked. The cases that need it are then answered by
// the reference computation of the kit, or skipped where the platform has no fallback to prove.

public sealed class InMemorySearchIndexWithoutFusionConformance(WithoutFusionFixture fixture)
    : SearchIndexConformanceTests<WithoutFusionFixture>(fixture), IClassFixture<WithoutFusionFixture>;

public sealed class InMemorySearchIndexWithoutRankFeaturesConformance(WithoutRankFeaturesFixture fixture)
    : SearchIndexConformanceTests<WithoutRankFeaturesFixture>(fixture), IClassFixture<WithoutRankFeaturesFixture>;

public sealed class InMemorySearchIndexWithoutRegexConformance(WithoutRegexFixture fixture)
    : SearchIndexConformanceTests<WithoutRegexFixture>(fixture), IClassFixture<WithoutRegexFixture>;

public sealed class InMemorySearchIndexWithoutHighlightConformance(WithoutHighlightFixture fixture)
    : SearchIndexConformanceTests<WithoutHighlightFixture>(fixture), IClassFixture<WithoutHighlightFixture>;

public sealed class InMemorySearchIndexWithoutLexicalConformance(WithoutLexicalFixture fixture)
    : SearchIndexConformanceTests<WithoutLexicalFixture>(fixture), IClassFixture<WithoutLexicalFixture>;

public sealed class InMemorySearchIndexWithoutAddFieldsConformance(WithoutAddFieldsFixture fixture)
    : SearchIndexConformanceTests<WithoutAddFieldsFixture>(fixture), IClassFixture<WithoutAddFieldsFixture>;

public sealed class InMemorySearchIndexWithoutOptionalCapabilitiesConformance(WithoutOptionalCapabilitiesFixture fixture)
    : SearchIndexConformanceTests<WithoutOptionalCapabilitiesFixture>(fixture), IClassFixture<WithoutOptionalCapabilitiesFixture>;

/// <summary>
/// The fallback proof: a store that lacks a capability, answered through the reference computations of the
/// kit, ranks every scenario exactly as a store that has the capability ranks it itself.
/// </summary>
public sealed class SearchIndexFallbackTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<SearchCapabilities> MaskableCapabilities =>
    [
        SearchCapabilities.ServerSideFusion,
        SearchCapabilities.RankFeatures,
        SearchCapabilities.Regex,
        SearchCapabilities.Highlight,
        SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures,
        SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Regex | SearchCapabilities.Highlight,
    ];

    [Theory]
    [MemberData(nameof(MaskableCapabilities))]
    public async Task Masked__every_scenario__ranks_as_the_store_with_the_capability_does(SearchCapabilities masked)
    {
        var (full, lacking, corpus) = await SeedBothAsync(masked);

        foreach (var scenario in SearchKit.Scenarios(corpus))
        {
            var expected = await full.GetIndex(SearchKit.Collection).SearchAsync(scenario.Request, Cancellation);
            var actual = await SearchKit.SearchAsync(lacking, scenario.Request, Cancellation);

            actual.Hits.Select(hit => hit.Record.Id).Should().Equal(expected.Hits.Select(hit => hit.Record.Id), $"of the scenario '{scenario.Name}' without {masked}");
            actual.Hits.Select(hit => hit.Score).Should().Equal(
                expected.Hits.Select(hit => hit.Score),
                (actualScore, expectedScore) => Math.Abs(actualScore - expectedScore) < 1e-9,
                $"of the scenario '{scenario.Name}' without {masked}");
            expected.Hits.Should().NotBeEmpty($"the scenario '{scenario.Name}' must find something to rank");
        }
    }

    [Theory]
    [InlineData(SearchCapabilities.ServerSideFusion, "weighted-sum fusion")]
    [InlineData(SearchCapabilities.RankFeatures, "priority feature")]
    [InlineData(SearchCapabilities.Regex, "regular expression")]
    [InlineData(SearchCapabilities.Highlight, "highlight")]
    public async Task Masked__the_store_itself_refuses_what_it_does_not_declare(SearchCapabilities masked, string scenarioName)
    {
        var (_, lacking, corpus) = await SeedBothAsync(masked);
        var scenario = SearchKit.Scenarios(corpus).Single(candidate => candidate.Name == scenarioName);

        var act = () => lacking.GetIndex(SearchKit.Collection).SearchAsync(scenario.Request, Cancellation);

        var exception = (await act.Should().ThrowAsync<CapabilityNotSupportedException>()).Which;
        exception.Capability.Should().Be(masked.ToString());
        lacking.Capabilities.HasFlag(masked).Should().BeFalse();
    }

    [Fact]
    public async Task Masked__highlights_from_the_reference_mark_the_same_terms()
    {
        var (full, lacking, corpus) = await SeedBothAsync(SearchCapabilities.Highlight);
        var request = SearchKit.Scenarios(corpus).Single(scenario => scenario.Name == "highlight").Request;

        var expected = await full.GetIndex(SearchKit.Collection).SearchAsync(request, Cancellation);
        var actual = await SearchKit.SearchAsync(lacking, request, Cancellation);

        actual.Hits.Select(hit => hit.Highlights[IndexFields.Text][0]).Should().Equal(expected.Hits.Select(hit => hit.Highlights[IndexFields.Text][0]));
    }

    private static async Task<(InMemorySearchIndexProvider Full, InMemorySearchIndexProvider Lacking, SearchKitCorpus Corpus)> SeedBothAsync(SearchCapabilities masked)
    {
        var full = new InMemorySearchIndexProvider();
        var lacking = new InMemorySearchIndexProvider(masked);
        var corpus = await SearchKit.SeedAsync(full, Cancellation);

        await lacking.EnsureCollectionAsync(SearchKit.Spec, Cancellation);

        // The same records in both stores, read back from the first so that the ids agree.
        var records = new List<IndexRecord>();
        foreach (var scope in new[] { corpus.Everything, new IndexScope(corpus.OtherWorkspace, corpus.OtherDataset) })
        {
            await foreach (var record in full.GetIndex(SearchKit.Collection).ScanAsync(new ScanRequest(scope) { IncludeUnavailable = true, Fields = FieldSelection.All }, Cancellation))
            {
                records.Add(record);
            }
        }

        await lacking.GetIndex(SearchKit.Collection).UpsertAsync(records, Cancellation);
        return (full, lacking, corpus);
    }
}
