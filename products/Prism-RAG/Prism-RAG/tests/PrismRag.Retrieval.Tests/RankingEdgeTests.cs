using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

[Trait("Category", "Unit")]
public sealed class RankingGuardTests
{
    private static readonly RankingOptions _options = new();

    [Fact]
    public void Every_entry_point_of_ranking__refuses_a_missing_argument()
    {
        var spec = FusionSpec.WeightedSum(0.7, 0.3);
        var analyzer = Analysis.Analyzers.For("en");
        var request = new RankingRequest(new AnalyzedQuery("q", "q", "en", [], [], [], [], null), ReadOnlyMemory<float>.Empty, 0.7);
        var ranker = new HybridRanker(new CandidateTokenCache(_options), _options);
        var empty = new Dictionary<string, double>();

        FluentActions.Invoking(() => new WeightedSumFusion().Fuse(null!, spec)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new ReciprocalRankFusion().Fuse([], null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new CandidateTokenCache(_options).For(null!, analyzer)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new CandidateTokenCache(_options).For(Records.Record("r"), null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => KeywordSimilarity.Compute(null!, TokenCounts.Empty, 6)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => KeywordSimilarity.Compute([], null!, 6)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => SemanticSimilarity.Normalised(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => RankFeatureScorer.TagScore(null!, empty)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => RankFeatureScorer.TagScore(empty, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => RankFeatureScorer.TagsOf(null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ranker.Rank(null!, request, analyzer)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ranker.Rank([], null!, analyzer)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ranker.Rank([], request, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => ThresholdFilter.Apply(null!, 0)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task The_rerank_invoker__refuses_a_missing_argument()
    {
        var invoker = new RerankInvoker(_options, TimeProvider.System);
        var reranker = new RecordingReranker();
        var ct = TestContext.Current.CancellationToken;

        await FluentActions.Awaiting(() => invoker.RerankAsync(null!, "q", [], text => 1, null, ct)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => invoker.RerankAsync(reranker, "q", null!, text => 1, null, ct)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => invoker.RerankAsync(reranker, "q", [], null!, null, ct)).Should().ThrowAsync<ArgumentNullException>();
    }
}

[Trait("Category", "Unit")]
public sealed class RankingEdgeTests
{
    private static readonly RankingOptions _options = new();

    private static AnalyzedQuery Query(params QueryTerm[] terms) => new("q", "q", "en", terms, [], [], [], null);

    private static HybridRanker Ranker() => new(new CandidateTokenCache(_options), _options);

    private static IReadOnlyList<string> Ids(IReadOnlyList<RankedRecord> ranked) => [.. ranked.Select(record => record.Record.Id)];

    [Fact]
    public void An_empty_leg_adds_nothing_to_the_fusion()
    {
        var spec = FusionSpec.WeightedSum(0.5, 0.5);

        var fused = new WeightedSumFusion().Fuse([Records.List(RankedList.Lexical), Records.List(RankedList.Dense, ("a", 2), ("b", 1))], spec);

        fused.Select(hit => (hit.Record.Id, hit.Score)).Should().Equal(("a", 0.5), ("b", 0.0));
    }

    [Fact]
    public void The_token_cache__is_emptied_when_it_reaches_its_capacity()
    {
        var cache = new CandidateTokenCache(new RankingOptions { TokenCacheCapacity = 2 });
        var analyzer = Analysis.Analyzers.For("en");

        cache.For(Records.Record("a", "one"), analyzer);
        cache.For(Records.Record("b", "two"), analyzer);
        cache.Count.Should().Be(2);
        cache.For(Records.Record("c", "three"), analyzer);
        cache.Count.Should().Be(1);
    }

    [Fact]
    public void The_cosine_ignores_length__and_the_tag_score_is_normalised_over_every_tag()
    {
        SemanticSimilarity.Cosine(new float[] { 3, 4 }, new float[] { 6, 8 }).Should().BeApproximately(1, 1e-6);
        SemanticSimilarity.Cosine(new float[] { 1, 0 }, new float[] { 2, 2 }).Should().BeApproximately(1 / Math.Sqrt(2), 1e-6);

        var both = new Dictionary<string, double> { ["a"] = 1, ["b"] = 1 };
        RankFeatureScorer.TagScore(both, both).Should().BeApproximately(1, 1e-12);
        var weighted = new Dictionary<string, double> { ["a"] = 3, ["b"] = 4 };
        RankFeatureScorer.TagScore(weighted, weighted).Should().BeApproximately(1, 1e-12);
        RankFeatureScorer.TagScore(new Dictionary<string, double>(), weighted).Should().Be(0);
        RankFeatureScorer.TagScore(weighted, new Dictionary<string, double>()).Should().Be(0);
    }

    [Fact]
    public void The_query_tags_of_the_request__raise_the_records_that_carry_them()
    {
        var tagged = Records.Record("tagged", "x", tags: new() { ["finance"] = 1.0 });
        var request = new RankingRequest(Query(Records.Term("unmatched", 1)), ReadOnlyMemory<float>.Empty, 0.7, QueryTags: new Dictionary<string, double> { ["finance"] = 1 });

        Ranker().Rank([new RankingCandidate(tagged)], request, Analysis.Analyzers.For("en"))[0].Features.Should().BeApproximately(10, 1e-12);
    }

    [Fact]
    public void A_candidate_without_a_rerank_score__has_no_semantic_similarity()
    {
        var request = new RankingRequest(Query(Records.Term("unmatched", 1)), ReadOnlyMemory<float>.Empty, 0, RerankScores: [0.0, 1.0]);

        var ranked = Ranker().Rank([new RankingCandidate(Records.Record("a")), new RankingCandidate(Records.Record("b")), new RankingCandidate(Records.Record("c"))], request, Analysis.Analyzers.For("en"));

        Ids(ranked)[0].Should().Be("b");
        ranked.Single(record => record.Record.Id == "c").SemanticSimilarity.Should().Be(0);
    }

    [Fact]
    public void Equal_relevance_is_broken_by_priority__then_document__then_ordinal__then_id()
    {
        var first = DocumentId.FromGuid(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var second = DocumentId.FromGuid(Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var none = new RankingRequest(Query(Records.Term("unmatched", 1)), ReadOnlyMemory<float>.Empty, 0.7);
        var analyzer = Analysis.Analyzers.For("en");

        // A priority of 10 against a full tag score: both have features of 10, so priority alone decides.
        var priority = Records.Record("priority", priority: 10, document: second);
        var tagged = Records.Record("tagged", document: first, tags: new() { ["t"] = 1.0 });
        var tags = none with { QueryTags = new Dictionary<string, double> { ["t"] = 1 } };
        Ids(Ranker().Rank([new RankingCandidate(tagged), new RankingCandidate(priority)], tags, analyzer)).Should().Equal("priority", "tagged");

        var later = Records.Record("a-later", document: second);
        var earlier = Records.Record("z-earlier", document: first);
        var missing = Records.Record("m-none") with { Document = null };
        Ids(Ranker().Rank([new RankingCandidate(later), new RankingCandidate(earlier), new RankingCandidate(missing)], none, analyzer)).Should().Equal("m-none", "z-earlier", "a-later");

        var b = Records.Record("b", document: first, ordinal: 3);
        var a = Records.Record("a", document: first, ordinal: 3);
        Ids(Ranker().Rank([new RankingCandidate(b), new RankingCandidate(a)], none, analyzer)).Should().Equal("a", "b");
    }

    [Fact]
    public void A_record_at_the_threshold__is_kept()
    {
        RankedRecord[] records = [new(Records.Record("at"), 0.2, 0, 0, 0), new(Records.Record("below"), 0.19, 0, 0, 0)];

        ThresholdFilter.Apply(records, 0.2).Select(record => record.Record.Id).Should().Equal("at");
    }
}

internal sealed class RecordingReranker(Func<IReadOnlyList<string>, IReadOnlyList<RerankScore>>? answer = null, Exception? failure = null) : IReranker
{
    public List<IReadOnlyList<string>> Batches { get; } = [];

    public List<RerankOptions?> Options { get; } = [];

    public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
    {
        Batches.Add(documents);
        Options.Add(options);
        return failure is not null ? Task.FromException<IReadOnlyList<RerankScore>>(failure) : Task.FromResult(answer?.Invoke(documents) ?? [.. documents.Select((_, index) => new RerankScore(index, 1))]);
    }
}

[Trait("Category", "Unit")]
public sealed class RerankInvokerEdgeTests
{
    private static readonly RerankInvoker _invoker = new(new RankingOptions { RerankBatchTokens = 5 }, TimeProvider.System);

    private static RankingCandidate Candidate(string text) => new(Records.Record(Guid.CreateVersion7().ToString("N"), text));

    [Fact]
    public async Task No_candidates__make_no_call__and_a_text_over_the_batch__goes_alone()
    {
        var reranker = new RecordingReranker();
        var ct = TestContext.Current.CancellationToken;

        (await _invoker.RerankAsync(reranker, "q", [], text => text.Length, null, ct)).Scores.Should().BeEmpty();
        reranker.Batches.Should().BeEmpty();

        await _invoker.RerankAsync(reranker, "q", [Candidate("much too long"), Candidate("x")], text => text.Length, null, ct);
        reranker.Batches.Select(batch => batch.Count).Should().Equal(1, 1);
    }

    [Fact]
    public async Task The_document_limit_goes_to_the_model__and_a_record_without_text__is_sent_as_empty()
    {
        var reranker = new RecordingReranker();
        var bare = new RankingCandidate(Records.Record("bare") with { Fields = new Dictionary<string, object?>() });

        await _invoker.RerankAsync(reranker, "q", [bare], text => 1, 512, TestContext.Current.CancellationToken);

        reranker.Batches.Single().Should().Equal(string.Empty);
        reranker.Options.Single()!.MaximumDocumentTokens.Should().Be(512);
    }

    [Fact]
    public async Task Scores_for_indexes_outside_the_batch__are_ignored()
    {
        var reranker = new RecordingReranker(documents => [new RerankScore(-1, 9), new RerankScore(documents.Count, 9), new RerankScore(0, 0.5)]);

        var outcome = await _invoker.RerankAsync(reranker, "q", [Candidate("a")], text => 1, null, TestContext.Current.CancellationToken);

        outcome.Scores.Should().Equal(0.5);
    }

    [Fact]
    public async Task A_cancellation_that_is_not_the_timeout__is_not_taken_for_one()
    {
        var reranker = new RecordingReranker(failure: new OperationCanceledException());

        await FluentActions.Awaiting(() => _invoker.RerankAsync(reranker, "q", [Candidate("a")], text => 1, null, TestContext.Current.CancellationToken)).Should().ThrowAsync<OperationCanceledException>();
    }
}

[Trait("Category", "Unit")]
public sealed class OptionBoundaryTests
{
    [Theory]
    [InlineData(nameof(RankingOptions.KeywordWeight), 0.0, true)]
    [InlineData(nameof(RankingOptions.KeywordWeight), 1.0, true)]
    [InlineData(nameof(RankingOptions.KeywordWeight), -0.01, false)]
    [InlineData(nameof(RankingOptions.KeywordWeight), 1.01, false)]
    [InlineData(nameof(RankingOptions.TextMultiplier), 0.0, false)]
    [InlineData(nameof(RankingOptions.MatchSaturation), 0.0, false)]
    [InlineData(nameof(RankingOptions.MatchSaturation), 0.5, true)]
    [InlineData(nameof(RankingOptions.TagFactor), 0.0, true)]
    [InlineData(nameof(RankingOptions.TagFactor), -1.0, false)]
    [InlineData(nameof(RankingOptions.RankConstant), 1.0, true)]
    [InlineData(nameof(RankingOptions.RankConstant), 0.0, false)]
    [InlineData(nameof(RankingOptions.RerankTimeout), 0.0, false)]
    [InlineData(nameof(RankingOptions.RerankTimeout), 0.001, true)]
    [InlineData(nameof(RankingOptions.RerankBatchTokens), 1.0, true)]
    [InlineData(nameof(RankingOptions.RerankBatchTokens), 0.0, false)]
    [InlineData(nameof(RankingOptions.TokenCacheCapacity), 1.0, true)]
    [InlineData(nameof(RankingOptions.TokenCacheCapacity), 0.0, false)]
    public void A_ranking_setting_at_its_bound(string setting, double value, bool valid)
    {
        var options = new RankingOptions();
        switch (setting)
        {
            case nameof(RankingOptions.KeywordWeight): options.KeywordWeight = value; break;
            case nameof(RankingOptions.TextMultiplier): options.TextMultiplier = value; break;
            case nameof(RankingOptions.MatchSaturation): options.MatchSaturation = value; break;
            case nameof(RankingOptions.TagFactor): options.TagFactor = value; break;
            case nameof(RankingOptions.RankConstant): options.RankConstant = (int)value; break;
            case nameof(RankingOptions.RerankTimeout): options.RerankTimeout = TimeSpan.FromSeconds(value); break;
            case nameof(RankingOptions.RerankBatchTokens): options.RerankBatchTokens = (int)value; break;
            default: options.TokenCacheCapacity = (int)value; break;
        }

        if (valid)
        {
            options.Problem().Should().BeNull();
        }
        else
        {
            options.Problem().Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Each_ranking_problem__names_what_is_wrong()
    {
        new RankingOptions { KeywordWeight = 2 }.Problem().Should().Contain("keyword weight");
        new RankingOptions { QuestionsMultiplier = 0 }.Problem().Should().Contain("multipliers");
        new RankingOptions { TagFactor = -1 }.Problem().Should().Contain("tag factor");
        new RankingOptions { RankConstant = 0 }.Problem().Should().Contain("rank constant");
        new RankingOptions { TokenCacheCapacity = 0 }.Problem().Should().Contain("token cache");
    }

    [Theory]
    [InlineData("general 0", true)]
    [InlineData("corpus 0", true)]
    [InlineData("negative share", false)]
    [InlineData("one term", true)]
    [InlineData("no synonyms", true)]
    [InlineData("no slop", true)]
    [InlineData("negative synonyms", false)]
    [InlineData("negative slop", false)]
    [InlineData("match 0", true)]
    [InlineData("match 1", true)]
    public void A_query_analysis_setting_at_its_bound(string change, bool valid)
    {
        var options = new QueryAnalysisOptions();
        switch (change)
        {
            case "general 0": (options.GeneralIdfShare, options.CorpusIdfShare) = (0, 1); break;
            case "corpus 0": (options.GeneralIdfShare, options.CorpusIdfShare) = (1, 0); break;
            case "negative share": (options.GeneralIdfShare, options.CorpusIdfShare) = (-0.5, 1.5); break;
            case "one term": options.MaximumTerms = 1; break;
            case "no synonyms": options.MaximumSynonymsPerTerm = 0; break;
            case "no slop": options.PhraseSlop = 0; break;
            case "negative synonyms": options.MaximumSynonymsPerTerm = -1; break;
            case "negative slop": options.PhraseSlop = -1; break;
            case "match 0": options.MinimumShouldMatch = 0; break;
            default: options.MinimumShouldMatch = 1; break;
        }

        if (valid)
        {
            options.Problem().Should().BeNull();
        }
        else
        {
            options.Problem().Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Each_analysis_problem__names_what_is_wrong__and_the_analysis_problem_comes_first()
    {
        new QueryAnalysisOptions { GeneralIdfShare = 0.5 }.Problem().Should().Contain("shares");
        new QueryAnalysisOptions { MaximumTerms = 0 }.Problem().Should().Contain("at least one term");
        new QueryAnalysisOptions { MinimumShouldMatch = 2 }.Problem().Should().Contain("matching terms");
        new QueryAnalysisOptions { TitleBoost = 0 }.Problem().Should().Contain("boosts");

        var both = new RetrievalOptions();
        both.Analysis.MaximumTerms = 0;
        both.Ranking.TagFactor = -1;
        both.Problem().Should().Contain("at least one term");
        both.Analysis.MaximumTerms = 32;
        both.Problem().Should().Contain("tag factor");
    }
}

[Trait("Category", "Unit")]
public sealed class RetrievalModuleTests
{
    private static ServiceCollection Services(Dictionary<string, string?>? settings = null)
    {
        var services = new ServiceCollection();
        services.AddRetrievalModule(new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build());
        return services;
    }

    [Fact]
    public void The_module_registers_query_analysis__fusion__ranking__and_its_setting()
    {
        var services = Services(new() { ["Prism:Rag:Retrieval:Ranking:KeywordWeight"] = "0.4", ["Prism:Rag:Retrieval:Analysis:MaximumTerms"] = "8" });

        Type[] registered = [typeof(ITermWeighter), typeof(ICorpusStatistics), typeof(BundledSynonymProvider), typeof(WorkspaceSynonymProvider), typeof(ISynonymProvider), typeof(IQueryAnalyzer), typeof(CandidateTokenCache), typeof(HybridRanker), typeof(RerankInvoker)];
        services.Select(descriptor => descriptor.ServiceType).Should().Contain(registered);
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(ISettingKey) && ReferenceEquals(descriptor.ImplementationInstance, RetrievalSettingKeys.Synonyms));

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<QueryAnalysisOptions>().MaximumTerms.Should().Be(8);
        provider.GetRequiredService<RankingOptions>().KeywordWeight.Should().Be(0.4);
        provider.GetServices<IFusionStrategy>().Select(strategy => strategy.GetType()).Should().BeEquivalentTo([typeof(WeightedSumFusion), typeof(ReciprocalRankFusion)]);
        provider.GetRequiredService<ICorpusStatistics>().Should().BeOfType<NoCorpusStatistics>();
    }

    [Fact]
    public void Settings_out_of_range__are_refused_when_read__and_the_arguments_are_required()
    {
        using var provider = Services(new() { ["Prism:Rag:Retrieval:Ranking:KeywordWeight"] = "2" }).BuildServiceProvider();

        FluentActions.Invoking(() => provider.GetRequiredService<IOptions<RetrievalOptions>>().Value).Should().Throw<OptionsValidationException>().WithMessage("*Prism:Rag:Retrieval*");
        FluentActions.Invoking(() => RetrievalModule.AddRetrievalModule(null!, new ConfigurationBuilder().Build())).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new ServiceCollection().AddRetrievalModule(null!)).Should().Throw<ArgumentNullException>();
    }
}
