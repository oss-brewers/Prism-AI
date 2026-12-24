using System.Text;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Testing.Models;
using Entry = PrismRag.Testing.Plugins.InMemorySearchIndexProvider.Entry;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// How the in-memory search store ranks. The steps are the same for every request:
/// each query leg produces its own list; several lists are fused; rank features are added; the result is
/// sorted by score and then by id, and paged.
/// </summary>
internal static class InMemorySearchRanking
{
    private const double K1 = 1.2;
    private const double B = 0.75;
    private static readonly TimeSpan _regexTimeout = TimeSpan.FromSeconds(2);

    /// <summary>The analysis the store applies to text and to raw query text: lower-case runs of letters and digits, and one token for each ideograph.</summary>
    public static IEnumerable<string> Analyse(string text) => HashEmbeddingGenerator.Tokens(text);

    public static IReadOnlyList<SearchHit> Rank(InMemorySearchIndexProvider provider, SearchRequest request, Entry[] scope, Entry[] candidates)
    {
        var window = request.Offset + request.Limit;

        if (request.Regex is { } regex)
        {
            provider.Require(SearchCapabilities.Regex);
            var pattern = new Regex(regex.Pattern, (regex.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant, _regexTimeout);
            candidates = [.. candidates.Where(entry => pattern.IsMatch(RecordFields.Text(entry.Record, regex.Field)))];
        }

        var legs = new List<Leg>();
        if (request.Lexical is { } lexical)
        {
            provider.Require(SearchCapabilities.Lexical);
            legs.Add(new Leg(RankedList.Lexical, request.Fusion.LexicalWeight, Best(Lexical(lexical, scope, candidates), lexical.K)));
        }

        if (request.Dense is { } dense)
        {
            provider.Require(SearchCapabilities.Dense);
            if (dense.Field != IndexFields.Vector)
            {
                provider.Require(SearchCapabilities.MultiVector);
            }

            legs.Add(new Leg(RankedList.Dense, request.Fusion.DenseWeight, Best(Dense(dense, candidates), dense.K)));
        }

        if (request.Sparse is { } sparse)
        {
            provider.Require(SearchCapabilities.Sparse);
            legs.Add(new Leg(RankedList.Sparse, request.Fusion.DenseWeight, Best(Sparse(sparse, candidates), sparse.K)));
        }

        List<Scored> ranked;
        if (legs.Count == 0)
        {
            // A regular expression alone: every match, in reading order.
            ranked = [.. candidates.OrderBy(ReadingOrder, StringComparer.Ordinal).Take(window).Select(entry => new Scored(entry, 1.0))];
        }
        else if (legs.Count == 1)
        {
            ranked = [.. legs[0].List];
        }
        else
        {
            provider.Require(SearchCapabilities.ServerSideFusion);
            ranked = Fuse(legs, request.Fusion);
        }

        if (request.RankFeatures is { } features)
        {
            provider.Require(SearchCapabilities.RankFeatures);
            ranked = [.. ranked.Select(scored => scored with { Score = scored.Score + Boost(scored.Entry.Record, features) })];
        }

        if (legs.Count > 0)
        {
            ranked = [.. ranked.OrderByDescending(scored => scored.Score).ThenBy(scored => scored.Entry.Record.Id, StringComparer.Ordinal)];
        }

        if (request.Highlight is not null)
        {
            provider.Require(SearchCapabilities.Highlight);
        }

        var lexicalScores = legs.Find(leg => leg.Source == RankedList.Lexical)?.List.ToDictionary(scored => scored.Entry, scored => scored.Score);
        var denseScores = legs.Find(leg => leg.Source == RankedList.Dense)?.List.ToDictionary(scored => scored.Entry, scored => scored.Score);
        var terms = request.Highlight is null ? [] : QueryTerms(request.Lexical);

        return [.. ranked.Select(scored => new SearchHit(scored.Entry.Record, scored.Score)
        {
            LexicalScore = lexicalScores is not null && lexicalScores.TryGetValue(scored.Entry, out var lexicalScore) ? lexicalScore : null,
            DenseScore = denseScores is not null && denseScores.TryGetValue(scored.Entry, out var denseScore) ? denseScore : null,
            Highlights = request.Highlight is { } highlight ? Highlight(scored.Entry.Record, highlight, terms) : new Dictionary<string, IReadOnlyList<string>>(),
        })];
    }

    public static IReadOnlyList<FacetBucket> Facets(IEnumerable<IndexRecord> records, string field, int maximumBuckets)
    {
        var counts = new Dictionary<FilterValue, long>();
        foreach (var record in records)
        {
            foreach (var value in RecordFields.Values(RecordFields.Get(record, field)).Select(ToFilterValue).OfType<FilterValue>().Distinct())
            {
                counts[value] = counts.GetValueOrDefault(value) + 1;
            }
        }

        return [.. counts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key.ToString(), StringComparer.Ordinal)
            .Take(maximumBuckets)
            .Select(pair => new FacetBucket(pair.Key, pair.Value))];
    }

    private static FilterValue? ToFilterValue(object? value) => value switch
    {
        string text => text,
        bool flag => flag,
        DateTimeOffset instant => instant,
        byte or sbyte or short or ushort or int or uint or long => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
        float or double or decimal => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    };

    private static List<Scored> Best(IEnumerable<Scored> scored, int count) =>
        [.. scored.OrderByDescending(item => item.Score).ThenBy(item => item.Entry.Record.Id, StringComparer.Ordinal).Take(count)];

    private static string ReadingOrder(Entry entry) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{entry.Record.Document}|{RecordFields.Number(RecordFields.Get(entry.Record, IndexFields.Ordinal)) ?? 0:0000000000}|{entry.Record.Id}");

    // ---- Lexical: BM25 over the analysed tokens of each searched field ----------------------------------

    private static IEnumerable<Scored> Lexical(LexicalQuery query, Entry[] scope, Entry[] candidates)
    {
        var terms = query.Terms.Select(term => new WeightedTerm(Fold(term.Text), term.Weight)).ToList();
        if (terms.Count == 0 && query.Phrases.Count == 0 && query.RawText is { } raw)
        {
            terms = [.. Analyse(raw).Distinct(StringComparer.Ordinal).Select(token => new WeightedTerm(token))];
        }

        var fields = query.Fields.Count > 0 ? query.Fields : [new FieldBoost(IndexFields.Text)];
        var statistics = fields.ToDictionary(field => field.Field, field => new FieldStatistics(field.Field, scope), StringComparer.Ordinal);
        var required = terms.Count == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(query.MinimumShouldMatch * terms.Count));

        foreach (var entry in candidates)
        {
            var score = 0.0;
            var matchedTerms = 0;

            foreach (var term in terms)
            {
                var termScore = fields.Sum(field => field.Boost * statistics[field.Field].Bm25(term.Text, entry));
                if (termScore > 0)
                {
                    matchedTerms++;
                    score += term.Weight * termScore;
                }
            }

            var matchedPhrases = 0;
            foreach (var phrase in query.Phrases)
            {
                var folded = phrase.Terms.Select(Fold).ToArray();
                var phraseScore = fields.Sum(field =>
                    InOrderWithin(entry.Tokens(field.Field), folded, phrase.Slop) ? field.Boost * folded.Sum(statistics[field.Field].Idf) : 0);
                if (phraseScore > 0)
                {
                    matchedPhrases++;
                    score += phrase.Weight * phraseScore;
                }
            }

            if (matchedTerms >= required && (matchedTerms > 0 || matchedPhrases > 0))
            {
                yield return new Scored(entry, score);
            }
        }
    }

    // A query term is folded the way the text was analysed, so that 'Revenue' finds 'revenue'.
    private static string Fold(string term) => string.Concat(Analyse(term));

    /// <summary>True when the terms occur in order and the stretch they cover is at most <paramref name="slop"/> positions longer than the phrase.</summary>
    private static bool InOrderWithin(string[] tokens, string[] phrase, int slop)
    {
        if (phrase.Length == 0)
        {
            return false;
        }

        for (var start = 0; start < tokens.Length; start++)
        {
            if (tokens[start] != phrase[0])
            {
                continue;
            }

            int position = start, matched = 1;
            while (matched < phrase.Length)
            {
                var next = Array.IndexOf(tokens, phrase[matched], position + 1);
                if (next < 0)
                {
                    break;
                }

                position = next;
                matched++;
            }

            if (matched == phrase.Length && position - start + 1 - phrase.Length <= slop)
            {
                return true;
            }
        }

        return false;
    }

    private sealed class FieldStatistics
    {
        private readonly string _field;
        private readonly Entry[] _scope;
        private readonly double _averageLength;
        private readonly Dictionary<string, double> _idf = new(StringComparer.Ordinal);

        public FieldStatistics(string field, Entry[] scope)
        {
            _field = field;
            _scope = scope;
            _averageLength = scope.Length == 0 ? 0 : scope.Average(entry => (double)entry.Tokens(field).Length);
        }

        public double Idf(string term)
        {
            if (!_idf.TryGetValue(term, out var idf))
            {
                var documentFrequency = _scope.Count(entry => Array.IndexOf(entry.Tokens(_field), term) >= 0);
                _idf[term] = idf = Math.Log(1 + ((_scope.Length - documentFrequency + 0.5) / (documentFrequency + 0.5)));
            }

            return idf;
        }

        public double Bm25(string term, Entry entry)
        {
            var tokens = entry.Tokens(_field);
            var frequency = tokens.Count(token => token == term);
            if (frequency == 0)
            {
                return 0;
            }

            var lengthNorm = _averageLength == 0 ? 1 : 1 - B + (B * tokens.Length / _averageLength);
            return Idf(term) * frequency * (K1 + 1) / (frequency + (K1 * lengthNorm));
        }
    }

    // ---- Dense and sparse --------------------------------------------------------------------------------

    private static IEnumerable<Scored> Dense(DenseQuery query, Entry[] candidates)
    {
        var vector = query.Vector.Span.ToArray();
        foreach (var entry in candidates)
        {
            var stored = query.Field == IndexFields.Vector
                ? entry.Record.Vector
                : entry.Record.NamedVectors.TryGetValue(query.Field, out var named) ? named : default;
            if (stored.Length != vector.Length || stored.IsEmpty)
            {
                continue;
            }

            var similarity = Cosine(vector, stored.Span);
            if (query.MinimumSimilarity is not { } minimum || similarity >= minimum)
            {
                yield return new Scored(entry, similarity);
            }
        }
    }

    private static double Cosine(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double dot = 0, leftNorm = 0, rightNorm = 0;
        for (var index = 0; index < left.Length; index++)
        {
            dot += (double)left[index] * right[index];
            leftNorm += (double)left[index] * left[index];
            rightNorm += (double)right[index] * right[index];
        }

        return leftNorm == 0 || rightNorm == 0 ? 0 : dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }

    private static IEnumerable<Scored> Sparse(SparseQuery query, Entry[] candidates)
    {
        var weights = new Dictionary<int, float>();
        for (var index = 0; index < query.Vector.Count; index++)
        {
            weights[query.Vector.Indices.Span[index]] = query.Vector.Values.Span[index];
        }

        foreach (var entry in candidates)
        {
            if (entry.Record.Sparse is not { } stored)
            {
                continue;
            }

            var score = 0.0;
            for (var index = 0; index < stored.Count; index++)
            {
                if (weights.TryGetValue(stored.Indices.Span[index], out var weight))
                {
                    score += (double)weight * stored.Values.Span[index];
                }
            }

            if (score > 0)
            {
                yield return new Scored(entry, score);
            }
        }
    }

    // ---- Fusion and rank features ------------------------------------------------------------------------

    private static List<Scored> Fuse(List<Leg> legs, FusionSpec fusion)
    {
        var totals = new Dictionary<Entry, double>();

        foreach (var leg in legs)
        {
            if (fusion.Strategy == FusionSpec.ReciprocalRankStrategy)
            {
                for (var rank = 0; rank < leg.List.Count; rank++)
                {
                    totals[leg.List[rank].Entry] = totals.GetValueOrDefault(leg.List[rank].Entry) + (leg.Weight / (fusion.RankConstant + rank + 1));
                }

                continue;
            }

            if (fusion.Strategy != FusionSpec.WeightedSumStrategy)
            {
                throw new Abstractions.Errors.CapabilityNotSupportedException("memory", $"fusion strategy '{fusion.Strategy}'");
            }

            // Each list is scaled to 0–1 by its own lowest and highest score. A list whose scores are all the same counts as all 1.
            if (leg.List.Count == 0)
            {
                continue;
            }

            var lowest = leg.List.Min(scored => scored.Score);
            var spread = leg.List.Max(scored => scored.Score) - lowest;
            foreach (var scored in leg.List)
            {
                var normalised = spread == 0 ? 1.0 : (scored.Score - lowest) / spread;
                totals[scored.Entry] = totals.GetValueOrDefault(scored.Entry) + (leg.Weight * normalised);
            }
        }

        return [.. totals.Select(pair => new Scored(pair.Key, pair.Value))];
    }

    private static double Boost(IndexRecord record, RankFeatures features)
    {
        var boost = features.PriorityWeight * (RecordFields.Number(RecordFields.Get(record, IndexFields.Priority)) ?? 0);
        foreach (var (tag, weight) in features.TagWeights)
        {
            boost += weight * (RecordFields.Number(RecordFields.Get(record, $"{IndexFields.TagFeatures}.{tag}")) ?? 0);
        }

        return boost;
    }

    // ---- Highlighting --------------------------------------------------------------------------------------

    private static HashSet<string> QueryTerms(LexicalQuery? query)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        if (query is null)
        {
            return terms;
        }

        terms.UnionWith(query.Terms.Select(term => Fold(term.Text)));
        terms.UnionWith(query.Phrases.SelectMany(phrase => phrase.Terms).Select(Fold));
        if (query.RawText is { } raw)
        {
            terms.UnionWith(Analyse(raw));
        }

        return terms;
    }

    private static Dictionary<string, IReadOnlyList<string>> Highlight(IndexRecord record, HighlightSpec spec, HashSet<string> terms)
    {
        var highlights = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var field in spec.Fields)
        {
            var text = RecordFields.Text(record, field);
            var matches = Spans(text).Where(span => terms.Contains(Fold(text.Substring(span.Start, span.Length)))).ToArray();
            if (matches.Length == 0)
            {
                continue;
            }

            var fragments = new List<string>();
            var covered = 0;
            foreach (var first in matches)
            {
                if (first.Start < covered || fragments.Count == spec.MaximumFragments)
                {
                    continue;
                }

                // A text that fits is shown whole; a longer one is cut to a window that starts a little before the match.
                var start = text.Length <= spec.FragmentSize ? 0 : Math.Max(0, first.Start - (spec.FragmentSize / 4));
                var end = Math.Min(text.Length, start + spec.FragmentSize);
                var fragment = new StringBuilder();
                var position = start;
                foreach (var match in matches.Where(match => match.Start >= start && match.Start + match.Length <= end))
                {
                    fragment.Append(text, position, match.Start - position).Append(spec.PreTag).Append(text, match.Start, match.Length).Append(spec.PostTag);
                    position = match.Start + match.Length;
                }

                fragment.Append(text, position, end - position);
                fragments.Add(fragment.ToString());
                covered = end;
            }

            highlights[field] = fragments;
        }

        return highlights;
    }

    /// <summary>Where the tokens of a text lie, with the same boundaries the analysis uses.</summary>
    private static IEnumerable<(int Start, int Length)> Spans(string text)
    {
        var start = -1;
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var ideograph = HashEmbeddingGenerator.IsIdeograph(rune);
            if (!ideograph && Rune.IsLetterOrDigit(rune))
            {
                start = start < 0 ? index : start;
            }
            else
            {
                if (start >= 0)
                {
                    yield return (start, index - start);
                    start = -1;
                }

                if (ideograph)
                {
                    yield return (index, rune.Utf16SequenceLength);
                }
            }

            index += rune.Utf16SequenceLength;
        }

        if (start >= 0)
        {
            yield return (start, index - start);
        }
    }

    private sealed record Scored(Entry Entry, double Score);

    private sealed record Leg(string Source, double Weight, List<Scored> List);
}
