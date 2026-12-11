using CsCheck;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>Records and lists for the ranking tests.</summary>
internal static class Records
{
    public static readonly WorkspaceId Workspace = WorkspaceId.New();

    public static readonly DatasetId Dataset = DatasetId.New();

    public static IndexRecord Record(string id, string text = "", string? title = null, string? keywords = null, string? questions = null, double priority = 0, int ordinal = 0, float[]? vector = null, DocumentId? document = null, Dictionary<string, object?>? tags = null)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Text] = text, [IndexFields.Priority] = priority, [IndexFields.Ordinal] = ordinal };
        if (title is not null)
        {
            fields[IndexFields.Title] = title;
        }

        if (keywords is not null)
        {
            fields[IndexFields.Keywords] = new[] { keywords };
        }

        if (questions is not null)
        {
            fields[IndexFields.Questions] = new[] { questions };
        }

        if (tags is not null)
        {
            fields[IndexFields.TagFeatures] = tags;
        }

        return new IndexRecord { Id = id, Workspace = Workspace, Dataset = Dataset, Document = document ?? DocumentId.New(), Generation = 1, Fields = fields, Vector = vector ?? Array.Empty<float>() };
    }

    public static SearchHit Hit(string id, double score) => new(Record(id), score);

    public static RankedList List(string source, params (string Id, double Score)[] hits) => new(source, [.. hits.Select(hit => Hit(hit.Id, hit.Score))]);

    public static QueryTerm Term(string text, double weight) => new(text, weight, 0, false, false);
}

[Trait("Category", "Unit")]
public sealed class WeightedSumFusionTests
{
    [Fact]
    public void The_scores_of_each_leg_are_scaled_by_its_own_range__weighted__and_added()
    {
        var lexical = Records.List(RankedList.Lexical, ("a", 10), ("b", 5), ("c", 0));
        var dense = Records.List(RankedList.Dense, ("b", 0.9), ("c", 0.5), ("d", 0.1));

        var fused = new WeightedSumFusion().Fuse([lexical, dense], FusionSpec.WeightedSum(0.7, 0.3));

        var byId = fused.ToDictionary(hit => hit.Record.Id, hit => hit.Score);
        byId["a"].Should().BeApproximately(0.7 * 1.0, 1e-9);
        byId["b"].Should().BeApproximately((0.7 * 0.5) + (0.3 * 1.0), 1e-9);
        byId["c"].Should().BeApproximately((0.7 * 0.0) + (0.3 * 0.5), 1e-9);
        byId["d"].Should().BeApproximately(0.3 * 0.0, 1e-9);
        fused.Select(hit => hit.Record.Id).Should().Equal("a", "b", "c", "d");
        fused.Single(hit => hit.Record.Id == "b").SourceScores.Should().Equal(new Dictionary<string, double> { [RankedList.Lexical] = 5, [RankedList.Dense] = 0.9 });
    }

    [Fact]
    public void One_leg_passes_through__equal_scores_count_as_1__and_weights_of_1_and_0_keep_one_leg()
    {
        var lexical = Records.List(RankedList.Lexical, ("a", 3), ("b", 3));
        var dense = Records.List(RankedList.Dense, ("b", 0.9), ("c", 0.1));
        var fusion = new WeightedSumFusion();

        fusion.Fuse([lexical], FusionSpec.WeightedSum(1, 0)).Select(hit => hit.Score).Should().Equal(1.0, 1.0);
        fusion.Fuse([lexical, dense], FusionSpec.WeightedSum(1, 0)).Where(hit => hit.Score > 0).Select(hit => hit.Record.Id).Should().BeEquivalentTo(["a", "b"]);
        fusion.Fuse([lexical, dense], FusionSpec.WeightedSum(0, 1)).Where(hit => hit.Score > 0).Select(hit => hit.Record.Id).Should().Equal("b");
        fusion.Fuse([], FusionSpec.WeightedSum(1, 1)).Should().BeEmpty();
        fusion.Fuse([new RankedList(RankedList.Sparse, [Records.Hit("s", 2)])], FusionSpec.WeightedSum(0.5, 0.5)).Single().Score.Should().Be(1, "a leg other than the two named counts at weight 1");
    }
}

[Trait("Category", "Unit")]
public sealed class ReciprocalRankFusionTests
{
    [Fact]
    public void A_record_scores_the_sum_of_1_over_k_plus_its_rank__in_each_leg__weighted()
    {
        var lexical = Records.List(RankedList.Lexical, ("a", 9), ("b", 8));
        var dense = Records.List(RankedList.Dense, ("b", 0.9), ("c", 0.8));

        var fused = new ReciprocalRankFusion().Fuse([lexical, dense], FusionSpec.ReciprocalRank(60));
        var weighted = new ReciprocalRankFusion().Fuse([lexical, dense], FusionSpec.Custom(FusionSpec.ReciprocalRankStrategy, lexical: 2, dense: 1, k: 60));

        var byId = fused.ToDictionary(hit => hit.Record.Id, hit => hit.Score);
        byId["b"].Should().BeApproximately((1.0 / 62) + (1.0 / 61), 1e-12);
        byId["a"].Should().BeApproximately(1.0 / 61, 1e-12, "a record in one list only scores that list's part");
        byId["c"].Should().BeApproximately(1.0 / 62, 1e-12);
        fused[0].Record.Id.Should().Be("b");
        weighted.Single(hit => hit.Record.Id == "a").Score.Should().BeApproximately(2.0 / 61, 1e-12);
    }
}

/// <summary>The fusions agree with the reference computations of <c>TCK-SEARCH</c> on shared fixtures.</summary>
[Trait("Category", "Unit")]
public sealed class FusionAgreesWithTheKitTests
{
    public static TheoryData<string> Specs => ["weighted-sum 0.7/0.3", "weighted-sum 0.2/0.8", "rrf 60", "rrf 10"];

    [Theory]
    [MemberData(nameof(Specs))]
    public void The_module_and_the_kit__fuse_the_same_lists_the_same_way(string name)
    {
        var spec = name switch
        {
            "weighted-sum 0.7/0.3" => FusionSpec.WeightedSum(0.7, 0.3),
            "weighted-sum 0.2/0.8" => FusionSpec.WeightedSum(0.2, 0.8),
            "rrf 60" => FusionSpec.ReciprocalRank(60),
            _ => FusionSpec.ReciprocalRank(10),
        };
        // A fixed, scattered fixture: ids drawn from forty, overlapping between the legs, with scores of every size.
        var seed = name.Length;
        var lexical = Enumerable.Range(0, 30).Select(index => Records.Hit($"r{((index * 7919) + seed) % 40:D2}", (((index * 37) + seed) % 100) / 5.0)).DistinctBy(hit => hit.Record.Id).OrderByDescending(hit => hit.Score).ToList();
        var dense = Enumerable.Range(0, 30).Select(index => Records.Hit($"r{((index * 104_729) + (3 * seed)) % 40:D2}", (((index * 53) + seed) % 97) / 97.0)).DistinctBy(hit => hit.Record.Id).OrderByDescending(hit => hit.Score).ToList();
        IFusionStrategy fusion = spec.Strategy == FusionSpec.ReciprocalRankStrategy ? new ReciprocalRankFusion() : new WeightedSumFusion();

        var ours = fusion.Fuse([new RankedList(RankedList.Lexical, lexical), new RankedList(RankedList.Dense, dense)], spec);
        var kit = SearchKit.Fuse(lexical, dense, spec);

        ours.Select(hit => hit.Record.Id).Should().Equal(kit.Select(hit => hit.Record.Id));
        ours.Select(hit => hit.Score).Should().Equal(kit.Select(hit => hit.Score), (left, right) => Math.Abs(left - right) < 1e-12);
    }
}

[Trait("Category", "Unit")]
public sealed class KeywordSimilarityTests
{
    private static readonly RankingOptions _options = new();

    private static TokenCounts Counts(IndexRecord record) => new CandidateTokenCache(_options).For(record, Analysis.Analyzers.For("en"));

    [Fact]
    public void A_full_match_scores_1__no_match_0__and_unmatched_weight_lowers_the_score_in_proportion()
    {
        QueryTerm[] terms = [Records.Term("leav", 0.6), Records.Term("polici", 0.4)];
        var counts = new TokenCounts(new Dictionary<string, double> { ["leav"] = 6, ["polici"] = 7 });

        KeywordSimilarity.Compute(terms, counts, 6).Should().Be(1);
        KeywordSimilarity.Compute(terms, TokenCounts.Empty, 6).Should().Be(0);
        KeywordSimilarity.Compute(terms, new TokenCounts(new Dictionary<string, double> { ["leav"] = 6 }), 6).Should().BeApproximately(0.6, 1e-12);
        KeywordSimilarity.Compute([], counts, 6).Should().Be(0);
    }

    [Fact]
    public void A_match_in_keywords__or_in_questions__counts_more_than_one_in_the_body()
    {
        QueryTerm[] terms = [Records.Term("budget", 1)];

        var body = KeywordSimilarity.Compute(terms, Counts(Records.Record("1", "the budget")), 6);
        var title = KeywordSimilarity.Compute(terms, Counts(Records.Record("2", "", title: "budget")), 6);
        var keywords = KeywordSimilarity.Compute(terms, Counts(Records.Record("3", "", keywords: "budget")), 6);
        var questions = KeywordSimilarity.Compute(terms, Counts(Records.Record("4", "", questions: "what is the budget")), 6);

        body.Should().BeApproximately(1.0 / 6, 1e-12);
        title.Should().BeApproximately(2.0 / 6, 1e-12);
        keywords.Should().BeApproximately(5.0 / 6, 1e-12);
        questions.Should().Be(1, "a question token counts six times");
    }

    [Fact]
    public void The_token_counts_of_a_record__are_kept_by_its_id_and_generation()
    {
        var cache = new CandidateTokenCache(new RankingOptions { TokenCacheCapacity = 2 });
        var analyzer = Analysis.Analyzers.For("en");
        var first = Records.Record("1", "alpha");

        var counts = cache.For(first, analyzer);
        cache.For(first, analyzer).Should().BeSameAs(counts);
        cache.For(first with { Generation = 2 }, analyzer).Should().NotBeSameAs(counts);
        cache.For(Records.Record("3", "gamma"), analyzer);
        cache.Count.Should().BeLessThanOrEqualTo(2, "the cache is emptied when it is full");
        CandidateTokenCache.Texts(System.Text.Json.JsonSerializer.SerializeToElement(new[] { "a", "b" })).Should().Equal("a", "b");
        CandidateTokenCache.Texts(42).Should().BeEmpty();
        CandidateTokenCache.Texts(new List<object> { 1, "x" }).Should().Equal("1", "x");
    }
}

[Trait("Category", "Unit")]
public sealed class SemanticSimilarityTests
{
    [Fact]
    public void The_cosine__and_scores_normalised_over_the_set()
    {
        SemanticSimilarity.Cosine([1, 0], [1, 0]).Should().BeApproximately(1, 1e-12);
        SemanticSimilarity.Cosine([1, 0], [0, 1]).Should().BeApproximately(0, 1e-12);
        SemanticSimilarity.Cosine([1, 0], [1, 0, 0]).Should().Be(0, "vectors of another width do not compare");
        SemanticSimilarity.Cosine([0, 0], [1, 0]).Should().Be(0);
        SemanticSimilarity.Cosine([], []).Should().Be(0);
        SemanticSimilarity.Normalised([2, 4, 6]).Should().Equal(0, 0.5, 1);
        SemanticSimilarity.Normalised([3, 3]).Should().Equal(1, 1);
        SemanticSimilarity.Normalised([]).Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class RankFeatureScorerTests
{
    [Fact]
    public void Features_are_10_times_the_tag_score_plus_the_priority__and_empty_tags_leave_the_priority()
    {
        var query = new Dictionary<string, double> { ["finance"] = 1, ["hr"] = 1 };
        var record = new Dictionary<string, double> { ["finance"] = 2 };
        var tag = 2 / (Math.Sqrt(2) * 2);

        RankFeatureScorer.TagScore(query, record).Should().BeApproximately(tag, 1e-12);
        RankFeatureScorer.Score(query, record, priority: 3, tagFactor: 10).Should().BeApproximately((10 * tag) + 3, 1e-12);
        RankFeatureScorer.Score(new Dictionary<string, double>(), record, priority: 3, tagFactor: 10).Should().Be(3);
        RankFeatureScorer.TagScore(query, new Dictionary<string, double>()).Should().Be(0);
        RankFeatureScorer.TagScore(new Dictionary<string, double> { ["x"] = 0 }, new Dictionary<string, double> { ["x"] = 0 }).Should().Be(0);
        RankFeatureScorer.TagsOf(Records.Record("1", tags: new Dictionary<string, object?> { ["finance"] = 2, ["hr"] = "0.5" })).Should().Equal(new Dictionary<string, double> { ["finance"] = 2, ["hr"] = 0.5 });
        RankFeatureScorer.TagsOf(Records.Record("2")).Should().BeEmpty();
        RankFeatureScorer.Number(System.Text.Json.JsonSerializer.SerializeToElement(1.5)).Should().Be(1.5);
        RankFeatureScorer.Number(System.Text.Json.JsonSerializer.SerializeToElement("x")).Should().Be(0);
        RankFeatureScorer.Number(new object()).Should().Be(0);
    }
}

[Trait("Category", "Unit")]
public sealed class HybridRankerTests
{
    private static readonly RankingOptions _options = new();

    private static AnalyzedQuery Query(params QueryTerm[] terms) => new("q", "q", "en", terms, [], [], [], null);

    private static HybridRanker Ranker() => new(new CandidateTokenCache(_options), _options);

    [Fact]
    public void Relevance_is_0_7_keyword_plus_0_3_semantic_plus_features__with_every_part_returned()
    {
        var keywordOnly = Records.Record("kw", "", keywords: "budget", vector: [0, 1]);
        var semanticOnly = Records.Record("sem", "nothing alike", vector: [1, 0]);

        var ranked = Ranker().Rank([new RankingCandidate(keywordOnly), new RankingCandidate(semanticOnly)], new RankingRequest(Query(Records.Term("budget", 1)), new float[] { 1, 0 }, 0.7), Analysis.Analyzers.For("en"));

        var kw = ranked.Single(record => record.Record.Id == "kw");
        kw.KeywordSimilarity.Should().BeApproximately(5.0 / 6, 1e-12);
        kw.SemanticSimilarity.Should().BeApproximately(0, 1e-12);
        kw.Relevance.Should().BeApproximately(0.7 * 5.0 / 6, 1e-12);
        ranked.Single(record => record.Record.Id == "sem").Relevance.Should().BeApproximately(0.3, 1e-12);
        ranked[0].Record.Id.Should().Be("kw");
    }

    [Fact]
    public void A_keyword_weight_of_1_orders_by_keyword_similarity_alone__and_rerank_scores_replace_the_cosine()
    {
        var weak = Records.Record("weak", "budget", vector: [1, 0]);
        var strong = Records.Record("strong", "", keywords: "budget", vector: [0, 1]);
        var request = new RankingRequest(Query(Records.Term("budget", 1)), new float[] { 1, 0 }, 1.0);

        Ranker().Rank([new RankingCandidate(weak), new RankingCandidate(strong)], request, Analysis.Analyzers.For("en"))[0].Record.Id.Should().Be("strong");
        var reranked = Ranker().Rank([new RankingCandidate(weak), new RankingCandidate(strong)], request with { KeywordWeight = 0, RerankScores = [0.2, 0.9] }, Analysis.Analyzers.For("en"));
        reranked[0].Record.Id.Should().Be("strong");
        reranked.Select(record => record.SemanticSimilarity).Should().Equal(1, 0);
    }

    [Fact]
    public void Ties_are_broken_by_priority__then_document__then_ordinal()
    {
        var document = DocumentId.New();
        var low = Records.Record("low", "x", priority: 0, document: document, ordinal: 0);
        var high = Records.Record("high", "x", priority: 5, document: document, ordinal: 1);
        var later = Records.Record("later", "x", priority: 0, document: document, ordinal: 2);
        var request = new RankingRequest(Query(Records.Term("unmatched", 1)), ReadOnlyMemory<float>.Empty, 0.7);

        var ranked = Ranker().Rank([new RankingCandidate(later), new RankingCandidate(low), new RankingCandidate(high)], request, Analysis.Analyzers.For("en"));

        ranked.Select(record => record.Record.Id).Should().Equal("high", "low", "later");
        ranked[0].Features.Should().Be(5, "the priority is a rank feature");
    }

    [Fact]
    public void A_vector_given_with_the_candidate__is_used_before_the_records_own()
    {
        var record = Records.Record("r", "x", vector: [0, 1]);

        var ranked = Ranker().Rank([new RankingCandidate(record, new float[] { 1, 0 })], new RankingRequest(Query(Records.Term("x", 1)), new float[] { 1, 0 }, 0), Analysis.Analyzers.For("en"));

        ranked[0].SemanticSimilarity.Should().BeApproximately(1, 1e-12);
    }
}

[Trait("Category", "Unit")]
public sealed class RerankInvokerTests
{
    private static readonly TimeProvider _clock = TimeProvider.System;

    /// <summary>A rerank model that answers at once, fails, or, when it hangs, answers only when its call is cancelled.</summary>
    private sealed class ScriptedReranker(bool hangs = false, Exception? failure = null) : IReranker
    {
        public List<IReadOnlyList<string>> Batches { get; } = [];

        public async Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
        {
            Batches.Add(documents);
            if (hangs)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (failure is not null)
            {
                throw failure;
            }

            return [.. documents.Select((document, index) => new RerankScore(index, document.Length / 100.0))];
        }
    }

    private static RankingCandidate Candidate(string text) => new(Records.Record(Guid.CreateVersion7().ToString("N"), text));

    [Fact]
    public async Task The_candidates_go_in_batches_within_the_token_limit__in_order__with_their_scores_back_in_place()
    {
        var reranker = new ScriptedReranker();
        // 4 and 6 cut to 5 fill the 9 tokens exactly; without the cut they would not fit together.
        var invoker = new RerankInvoker(new RankingOptions { RerankBatchTokens = 9 }, _clock);
        RankingCandidate[] candidates = [Candidate("aaaa"), Candidate("bbbbbb"), Candidate("cc"), Candidate("d")];

        var outcome = await invoker.RerankAsync(reranker, "q", candidates, text => text.Length, documentTokenLimit: 5, TestContext.Current.CancellationToken);

        reranker.Batches.Select(batch => batch.Count).Should().Equal(2, 2);
        reranker.Batches.SelectMany(batch => batch).Should().Equal("aaaa", "bbbbbb", "cc", "d");
        outcome.Scores.Should().Equal(0.04, 0.06, 0.02, 0.01);
        outcome.Note.Should().BeNull();
    }

    [Fact]
    public async Task A_model_that_takes_too_long_or_fails__leaves_the_hybrid_scores__with_a_note__and_no_candidates_need_no_call()
    {
        // The time limit runs on a clock of the test's, so the model's call ends by it however busy the machine is.
        var clock = new FakeTimeProvider();
        var slow = new RerankInvoker(new RankingOptions { RerankTimeout = TimeSpan.FromMilliseconds(50) }, clock);

        var waiting = slow.RerankAsync(new ScriptedReranker(hangs: true), "q", [Candidate("x")], text => 1, null, TestContext.Current.CancellationToken);
        waiting.IsCompleted.Should().BeFalse("the model has not answered and its time is not up");
        clock.Advance(TimeSpan.FromMilliseconds(50));
        var timedOut = await waiting;
        var failed = await slow.RerankAsync(new ScriptedReranker(failure: new PrismRag.Abstractions.Errors.TransientPortException("down")), "q", [Candidate("x")], text => 1, null, TestContext.Current.CancellationToken);
        var empty = await slow.RerankAsync(new ScriptedReranker(), "q", [], text => 1, null, TestContext.Current.CancellationToken);

        timedOut.Scores.Should().BeNull();
        timedOut.Note.Should().Contain("took longer than");
        failed.Scores.Should().BeNull();
        failed.Note.Should().Contain("down");
        empty.Scores.Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class RankingOptionsTests
{
    [Fact]
    public void The_defaults_are_those_of_the_design__and_settings_out_of_range_are_refused()
    {
        var options = new RankingOptions();

        (options.KeywordWeight, options.TextMultiplier, options.TitleMultiplier, options.KeywordsMultiplier, options.QuestionsMultiplier, options.TagFactor, options.RankConstant).Should().Be((0.7, 1.0, 2.0, 5.0, 6.0, 10.0, 60));
        options.Problem().Should().BeNull();
        new RankingOptions { KeywordWeight = 1.5 }.Problem().Should().NotBeNull();
        new RankingOptions { TitleMultiplier = 0 }.Problem().Should().NotBeNull();
        new RankingOptions { TagFactor = -1 }.Problem().Should().NotBeNull();
        new RankingOptions { RankConstant = 0 }.Problem().Should().NotBeNull();
        new RankingOptions { RerankBatchTokens = 0 }.Problem().Should().NotBeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class RankingProperties
{
    private static readonly RankingOptions _options = new();

    [Fact]
    public void Relevance_rises_with_each_of_its_parts__and_a_higher_threshold_never_adds_results()
    {
        Gen.Select(Gen.Double[0, 1], Gen.Double[0, 1], Gen.Double[0, 1], Gen.Double[0, 0.5]).Sample((keyword, semantic, weight, delta) =>
        {
            double Relevance(double k, double s) => (weight * k) + ((1 - weight) * s);
            Relevance(Math.Min(1, keyword + delta), semantic).Should().BeGreaterThanOrEqualTo(Relevance(keyword, semantic) - 1e-12);
            Relevance(keyword, Math.Min(1, semantic + delta)).Should().BeGreaterThanOrEqualTo(Relevance(keyword, semantic) - 1e-12);
        }, iter: 500);

        Gen.Double[0, 2].Array[0, 30].Select(Gen.Double[0, 2], Gen.Double[0, 1]).Sample((scores, threshold, raise) =>
        {
            var records = scores.Select((score, index) => new RankedRecord(Records.Record($"r{index}"), score, 0, 0, 0)).ToList();
            ThresholdFilter.Apply(records, threshold + raise).Count.Should().BeLessThanOrEqualTo(ThresholdFilter.Apply(records, threshold).Count);
        }, iter: 500);
    }

    [Fact]
    public void Keyword_similarity_stays_from_0_to_1__whatever_the_counts()
    {
        Gen.Double[0, 1].Array[1, 10].Select(Gen.Double[0, 20].Array[1, 10]).Sample((weights, counts) =>
        {
            var terms = weights.Select((weight, index) => Records.Term($"t{index}", weight)).ToList();
            var record = new TokenCounts(counts.Select((count, index) => (Key: $"t{index}", Count: count)).ToDictionary(pair => pair.Key, pair => pair.Count));
            KeywordSimilarity.Compute(terms, record, _options.MatchSaturation).Should().BeInRange(0, 1);
        }, iter: 500);
    }
}
