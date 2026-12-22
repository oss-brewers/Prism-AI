using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Retrieval.Analysis;

namespace PrismRag.Retrieval.Ranking;

/// <summary>The numbers of ranking (design document 06, sections 6.1 and 8), each with the default the design gives.</summary>
internal sealed class RankingOptions
{
    /// <summary>The weight of keyword similarity in a record's relevance; the rest is semantic similarity's.</summary>
    public double KeywordWeight { get; set; } = 0.7;

    /// <summary>The multiplier of a token of <c>text</c> in a record's token counts.</summary>
    public double TextMultiplier { get; set; } = 1;

    /// <summary>The multiplier of a token of <c>title</c>.</summary>
    public double TitleMultiplier { get; set; } = 2;

    /// <summary>The multiplier of a token of <c>keywords</c>.</summary>
    public double KeywordsMultiplier { get; set; } = 5;

    /// <summary>The multiplier of a token of <c>questions</c>.</summary>
    public double QuestionsMultiplier { get; set; } = 6;

    /// <summary>The weighted count at which a token's match counts in full; a smaller count counts its share.</summary>
    public double MatchSaturation { get; set; } = 6;

    /// <summary>The factor of the tag score in the rank features.</summary>
    public double TagFactor { get; set; } = 10;

    /// <summary>The rank constant of reciprocal-rank fusion.</summary>
    public int RankConstant { get; set; } = FusionSpec.DefaultRankConstant;

    /// <summary>How long a rerank call may take before ranking falls back to the hybrid scores.</summary>
    public TimeSpan RerankTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The most tokens a batch of documents sent to a rerank model holds.</summary>
    public int RerankBatchTokens { get; set; } = 8_000;

    /// <summary>The most records whose token counts are kept.</summary>
    public int TokenCacheCapacity { get; set; } = 50_000;

    /// <summary>The first problem of the settings, or null when they are valid.</summary>
    public string? Problem() =>
        KeywordWeight is < 0 or > 1 ? "The keyword weight is from 0 to 1."
        : new[] { TextMultiplier, TitleMultiplier, KeywordsMultiplier, QuestionsMultiplier, MatchSaturation }.Any(value => value <= 0) ? "The field multipliers and the match saturation are more than zero."
        : TagFactor < 0 ? "The tag factor is not negative."
        : RankConstant < 1 ? "The rank constant is at least 1."
        : RerankTimeout <= TimeSpan.Zero || RerankBatchTokens < 1 || TokenCacheCapacity < 1 ? "The rerank timeout, the rerank batch and the token cache are more than zero."
        : null;
}

/// <summary>
/// Weighted-sum fusion (design document 06, section 6.1): each leg's scores are scaled to 0–1 by the leg's own lowest
/// and highest score (a leg of equal scores counts as all 1), multiplied by the leg's weight, and added.
/// </summary>
internal sealed class WeightedSumFusion : IFusionStrategy
{
    public string Id => FusionSpec.WeightedSumStrategy;

    public IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec) =>
        Fusion.Combine(lists, spec, (list, rank, weight) =>
        {
            var lowest = list.Hits.Min(hit => hit.Score);
            var spread = list.Hits.Max(hit => hit.Score) - lowest;
            return weight * (spread == 0 ? 1.0 : (list.Hits[rank].Score - lowest) / spread);
        });
}

/// <summary>Reciprocal-rank fusion (design document 06, section 6.1): <c>Σ w / (k + rank)</c>, ranks counted from 1, <c>k</c> 60 by default.</summary>
internal sealed class ReciprocalRankFusion : IFusionStrategy
{
    public string Id => FusionSpec.ReciprocalRankStrategy;

    public IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec) =>
        Fusion.Combine(lists, spec, (_, rank, weight) => weight / (spec.RankConstant + rank + 1));
}

internal static class Fusion
{
    // Adds each leg's part to the records it found; best first, ties by record id.
    public static IReadOnlyList<FusedHit> Combine(IReadOnlyList<RankedList> lists, FusionSpec spec, Func<RankedList, int, double, double> part)
    {
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(spec);
        var totals = new Dictionary<string, Total>(StringComparer.Ordinal);
        foreach (var list in lists)
        {
            var weight = list.Source switch
            {
                RankedList.Lexical => spec.LexicalWeight,
                RankedList.Dense => spec.DenseWeight,
                _ => 1.0,
            };
            for (var rank = 0; rank < list.Hits.Count; rank++)
            {
                var hit = list.Hits[rank];
                if (!totals.TryGetValue(hit.Record.Id, out var total))
                {
                    total = new Total(hit.Record);
                    totals[hit.Record.Id] = total;
                }

                total.Sources[list.Source] = hit.Score;
                total.Score += part(list, rank, weight);
            }
        }

        return [.. totals.Values
            .Select(total => new FusedHit(total.Record, total.Score, total.Sources))
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Record.Id, StringComparer.Ordinal)];
    }

    private sealed class Total(IndexRecord record)
    {
        public IndexRecord Record { get; } = record;

        public double Score { get; set; }

        public Dictionary<string, double> Sources { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>
/// A record's tokens with their weighted counts (design document 06, section 8): each token of <c>text</c> counts 1,
/// of <c>title</c> 2, of <c>keywords</c> 5, of <c>questions</c> 6.
/// </summary>
internal sealed record TokenCounts(IReadOnlyDictionary<string, double> Counts)
{
    public static TokenCounts Empty { get; } = new(new Dictionary<string, double>(StringComparer.Ordinal));
}

/// <summary>The token counts of records, kept by record id and generation, so that a record is analysed once.</summary>
internal sealed class CandidateTokenCache(RankingOptions options)
{
    private readonly ConcurrentDictionary<(string Id, int Generation), TokenCounts> _counts = new();

    public int Count => _counts.Count;

    public TokenCounts For(IndexRecord record, ITextAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(analyzer);
        if (_counts.TryGetValue((record.Id, record.Generation), out var known))
        {
            return known;
        }

        if (_counts.Count >= options.TokenCacheCapacity)
        {
            _counts.Clear();
        }

        var counts = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(string field, double multiplier)
        {
            foreach (var text in Texts(record.Fields.GetValueOrDefault(field)))
            {
                foreach (var token in analyzer.Analyze(text, AnalysisMode.Index))
                {
                    counts[token.Text] = counts.GetValueOrDefault(token.Text) + multiplier;
                }
            }
        }

        Add(IndexFields.Text, options.TextMultiplier);
        Add(IndexFields.Title, options.TitleMultiplier);
        Add(IndexFields.Keywords, options.KeywordsMultiplier);
        Add(IndexFields.Questions, options.QuestionsMultiplier);
        var made = new TokenCounts(counts);
        _counts[(record.Id, record.Generation)] = made;
        return made;
    }

    // The texts of a field, which a store gives back as a string, a list or JSON.
    internal static IEnumerable<string> Texts(object? value) => value switch
    {
        null => [],
        string text => [text],
        JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString()!],
        JsonElement { ValueKind: JsonValueKind.Array } element => element.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!),
        IEnumerable<string> texts => texts,
        System.Collections.IEnumerable items => items.Cast<object?>().Select(item => Convert.ToString(item, CultureInfo.InvariantCulture)).OfType<string>(),
        _ => [],
    };
}

/// <summary>
/// Keyword similarity (design document 06, section 8): the share of the query's weight that the record matches, where a
/// term matches in proportion to its weighted count in the record up to the saturation count, so that a match in
/// <c>keywords</c> or <c>questions</c> counts more than one in the body: <c>Σ w(t)·min(1, c(t)/6) / Σ w(t)</c>.
/// </summary>
internal static class KeywordSimilarity
{
    public static double Compute(IReadOnlyList<QueryTerm> terms, TokenCounts record, double saturation)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(record);
        var total = terms.Sum(term => term.Weight);
        if (total <= 0)
        {
            return 0;
        }

        var matched = terms.Sum(term => term.Weight * Math.Min(1, record.Counts.GetValueOrDefault(term.Text) / saturation));
        return matched / total;
    }
}

/// <summary>Semantic similarity (design document 06, section 8): the cosine of the query's and the record's vectors, or a rerank model's scores normalised over the candidates.</summary>
internal static class SemanticSimilarity
{
    /// <summary>The cosine of two vectors; 0 when either is empty, zero or of another width.</summary>
    public static double Cosine(ReadOnlySpan<float> query, ReadOnlySpan<float> record)
    {
        if (query.IsEmpty || query.Length != record.Length)
        {
            return 0;
        }

        double dot = 0, left = 0, right = 0;
        for (var index = 0; index < query.Length; index++)
        {
            dot += query[index] * record[index];
            left += query[index] * query[index];
            right += record[index] * record[index];
        }

        return left == 0 || right == 0 ? 0 : dot / (Math.Sqrt(left) * Math.Sqrt(right));
    }

    /// <summary>Scores scaled to 0–1 over the set; a set of equal scores counts as all 1.</summary>
    public static IReadOnlyList<double> Normalised(IReadOnlyList<double> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        if (scores.Count == 0)
        {
            return [];
        }

        var lowest = scores.Min();
        var spread = scores.Max() - lowest;
        return [.. scores.Select(score => spread == 0 ? 1.0 : (score - lowest) / spread)];
    }
}

/// <summary>
/// The rank features (design document 06, section 8): <c>10 × tagScore + priority</c>, the tag score the normalised dot
/// product of the query's inferred tag weights and the record's tag features, 0 when either is empty.
/// </summary>
internal static class RankFeatureScorer
{
    public static double TagScore(IReadOnlyDictionary<string, double> query, IReadOnlyDictionary<string, double> record)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(record);
        var dot = query.Sum(tag => tag.Value * record.GetValueOrDefault(tag.Key));
        var norms = Math.Sqrt(query.Values.Sum(value => value * value)) * Math.Sqrt(record.Values.Sum(value => value * value));
        return norms == 0 ? 0 : dot / norms;
    }

    public static double Score(IReadOnlyDictionary<string, double> queryTags, IReadOnlyDictionary<string, double> recordTags, double priority, double tagFactor) =>
        (tagFactor * TagScore(queryTags, recordTags)) + priority;

    /// <summary>The tag features of a record, which a store gives back as an object of numbers or as JSON.</summary>
    public static IReadOnlyDictionary<string, double> TagsOf(IndexRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Fields.GetValueOrDefault(IndexFields.TagFeatures) switch
        {
            IReadOnlyDictionary<string, double> tags => tags,
            IReadOnlyDictionary<string, object?> tags => tags.ToDictionary(tag => tag.Key, tag => Number(tag.Value), StringComparer.Ordinal),
            JsonElement { ValueKind: JsonValueKind.Object } element => element.EnumerateObject().ToDictionary(property => property.Name, property => Number(property.Value), StringComparer.Ordinal),
            _ => new Dictionary<string, double>(StringComparer.Ordinal),
        };
    }

    public static double Number(object? value) => value switch
    {
        null => 0,
        JsonElement { ValueKind: JsonValueKind.Number } element => element.GetDouble(),
        JsonElement => 0,
        string text => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0,
        IConvertible convertible => convertible.ToDouble(CultureInfo.InvariantCulture),
        _ => 0,
    };
}

/// <summary>A candidate as recall found it: the record, its stored vector if any, and its rerank score if one was asked for.</summary>
internal sealed record RankingCandidate(IndexRecord Record, ReadOnlyMemory<float> Vector = default);

/// <summary>A ranked record with the parts of its relevance.</summary>
internal sealed record RankedRecord(IndexRecord Record, double Relevance, double KeywordSimilarity, double SemanticSimilarity, double Features)
{
    /// <summary>The texts of the child chunks a parent result stands for, which its highlight marks (design document 06, section 10).</summary>
    public IReadOnlyList<string> MatchedSpans { get; init; } = [];

    /// <summary>How the result came beyond the search: <c>graph</c> or <c>structure</c>; null otherwise.</summary>
    public string? Via { get; init; }

    /// <summary>The dataset priority of the record, which breaks ties.</summary>
    public double Priority => RankFeatureScorer.Number(Record.Fields.GetValueOrDefault(IndexFields.Priority));

    /// <summary>The record's place in its document, which breaks ties after the document.</summary>
    public double Ordinal => RankFeatureScorer.Number(Record.Fields.GetValueOrDefault(IndexFields.Ordinal));
}

/// <summary>What ranking is asked for.</summary>
/// <param name="Query">The analysed query.</param>
/// <param name="QueryVector">Its embedding.</param>
/// <param name="KeywordWeight">The weight of keyword similarity.</param>
/// <param name="QueryTags">The tag weights inferred for the query; empty without a tag set.</param>
/// <param name="RerankScores">A rerank model's scores of the candidates, in their order, which replace the cosine; null without one.</param>
internal sealed record RankingRequest(AnalyzedQuery Query, ReadOnlyMemory<float> QueryVector, double KeywordWeight, IReadOnlyDictionary<string, double>? QueryTags = null, IReadOnlyList<double>? RerankScores = null);

/// <summary>
/// The hybrid ranker (design document 06, section 8): <c>relevance = kw × keywordSim + (1 − kw) × semanticSim +
/// features</c>, with every part kept; best first, ties by dataset priority, then document id and ordinal.
/// </summary>
internal sealed class HybridRanker(CandidateTokenCache tokens, RankingOptions options)
{
    public IReadOnlyList<RankedRecord> Rank(IReadOnlyList<RankingCandidate> candidates, RankingRequest request, ITextAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(analyzer);
        var semantic = request.RerankScores is { } reranked
            ? SemanticSimilarity.Normalised(reranked)
            : [.. candidates.Select(candidate => SemanticSimilarity.Cosine(request.QueryVector.Span, (candidate.Vector.IsEmpty ? candidate.Record.Vector : candidate.Vector).Span))];
        var queryTags = request.QueryTags ?? new Dictionary<string, double>(StringComparer.Ordinal);
        var ranked = candidates.Select((candidate, index) =>
        {
            var keyword = KeywordSimilarity.Compute(request.Query.Terms, tokens.For(candidate.Record, analyzer), options.MatchSaturation);
            var priority = RankFeatureScorer.Number(candidate.Record.Fields.GetValueOrDefault(IndexFields.Priority));
            var features = RankFeatureScorer.Score(queryTags, RankFeatureScorer.TagsOf(candidate.Record), priority, options.TagFactor);
            var meaning = index < semantic.Count ? semantic[index] : 0;
            var relevance = (request.KeywordWeight * keyword) + ((1 - request.KeywordWeight) * meaning) + features;
            return new RankedRecord(candidate.Record, relevance, keyword, meaning, features);
        });
        return [.. ranked
            .OrderByDescending(record => record.Relevance)
            .ThenByDescending(record => record.Priority)
            .ThenBy(record => record.Record.Document?.Value ?? Guid.Empty)
            .ThenBy(record => record.Ordinal)
            .ThenBy(record => record.Record.Id, StringComparer.Ordinal)];
    }
}

/// <summary>What a rerank call gave: the scores in the candidates' order, or none and why.</summary>
internal sealed record RerankOutcome(IReadOnlyList<double>? Scores, string? Note);

/// <summary>
/// Calls a rerank model (design document 06, section 8): the candidates' index text in batches within the model's token
/// limit, in order; a call that takes longer than its timeout, or fails, leaves ranking to the hybrid scores, with a note
/// for the trace.
/// </summary>
internal sealed class RerankInvoker(RankingOptions options, TimeProvider clock)
{
    public async Task<RerankOutcome> RerankAsync(IReranker reranker, string query, IReadOnlyList<RankingCandidate> candidates, Func<string, int> countTokens, int? documentTokenLimit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reranker);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(countTokens);
        var texts = candidates.Select(candidate => CandidateTokenCache.Texts(candidate.Record.Fields.GetValueOrDefault(IndexFields.Text)).FirstOrDefault() ?? string.Empty).ToList();
        var scores = new double[texts.Count];
        using var timeout = new CancellationTokenSource(options.RerankTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            foreach (var batch in Batches(texts, countTokens, documentTokenLimit))
            {
                var answered = await reranker.RerankAsync(query, [.. batch.Select(index => texts[index])], new RerankOptions { MaximumDocumentTokens = documentTokenLimit }, linked.Token).ConfigureAwait(false);
                foreach (var score in answered.Where(score => score.Index >= 0 && score.Index < batch.Count))
                {
                    scores[batch[score.Index]] = score.Score;
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new RerankOutcome(null, $"The rerank model took longer than {options.RerankTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s; the hybrid scores were used.");
        }
        catch (Exception exception) when (exception is HttpRequestException or PrismRag.Abstractions.Errors.PortException)
        {
            return new RerankOutcome(null, $"The rerank model failed ({exception.Message}); the hybrid scores were used.");
        }

        return new RerankOutcome(scores, null);
    }

    // The candidates' indexes in batches whose texts, each cut to the document limit, stay within the batch's tokens.
    private List<List<int>> Batches(List<string> texts, Func<string, int> countTokens, int? documentTokenLimit)
    {
        var batches = new List<List<int>>();
        var current = new List<int>();
        var used = 0;
        for (var index = 0; index < texts.Count; index++)
        {
            var tokens = Math.Min(countTokens(texts[index]), documentTokenLimit ?? int.MaxValue);
            if (current.Count > 0 && used + tokens > options.RerankBatchTokens)
            {
                batches.Add(current);
                current = [];
                used = 0;
            }

            current.Add(index);
            used += tokens;
        }

        if (current.Count > 0)
        {
            batches.Add(current);
        }

        return batches;
    }
}

/// <summary>Drops the records below the similarity threshold.</summary>
internal static class ThresholdFilter
{
    public static IReadOnlyList<RankedRecord> Apply(IReadOnlyList<RankedRecord> records, double threshold)
    {
        ArgumentNullException.ThrowIfNull(records);
        return [.. records.Where(record => record.Relevance >= threshold)];
    }
}
