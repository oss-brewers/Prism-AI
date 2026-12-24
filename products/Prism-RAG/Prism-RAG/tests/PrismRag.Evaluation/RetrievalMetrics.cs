namespace PrismRag.Evaluation;

/// <summary>A passage retrieval returned, by the file name of its document.</summary>
/// <param name="Document">The file name of its document.</param>
/// <param name="Text">Its text.</param>
public sealed record RetrievedPassage(string Document, string Text);

/// <summary>The retrieval scores of one case.</summary>
/// <param name="Recall">Recall@k: the share of what was expected found among the first k.</param>
/// <param name="ReciprocalRank">The reciprocal of the rank of the first relevant result; 0 when none is.</param>
/// <param name="Ndcg">nDCG@k with binary relevance.</param>
public sealed record RetrievalScore(double Recall, double ReciprocalRank, double Ndcg);

/// <summary>
/// Recall@k, MRR and nDCG@k (design 10 §7.2). A case names passages or, when only its documents are known, documents. A
/// result is relevant when it matches an expected item not matched by an earlier result: a passage it overlaps by at
/// least half the passage's words (<see cref="PassageOverlap"/>), or a document it comes from.
/// </summary>
public static class RetrievalMetrics
{
    /// <summary>The share of an expected passage's words a result must hold to match it.</summary>
    public const double PassageOverlap = 0.5;

    /// <summary>The scores of a case's ranked results, or null for a case that expects nothing, which no score describes.</summary>
    public static RetrievalScore? Score(RetrievalCase expected, IReadOnlyList<RetrievedPassage> ranked, int k)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(ranked);
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);
        var byPassage = expected.Passages.Count > 0;
        var wanted = byPassage ? expected.Passages.Count : expected.Documents.Distinct(StringComparer.Ordinal).Count();
        if (wanted == 0)
        {
            return null;
        }

        var relevance = Relevance(expected, ranked.Take(k).ToList(), byPassage);
        var found = relevance.Count(relevant => relevant);
        var first = relevance.IndexOf(true);
        var dcg = relevance.Select((relevant, index) => relevant ? 1 / Math.Log2(index + 2) : 0).Sum();
        var ideal = Enumerable.Range(0, Math.Min(wanted, k)).Sum(index => 1 / Math.Log2(index + 2));
        return new RetrievalScore((double)found / wanted, first < 0 ? 0 : 1.0 / (first + 1), dcg / ideal);
    }

    /// <summary>Whether a result's text holds at least half the words of an expected passage.</summary>
    public static bool Matches(string retrieved, string passage)
    {
        var words = Words.Of(passage);
        if (words.Count == 0)
        {
            return false;
        }

        var held = Words.Of(retrieved).ToHashSet(StringComparer.Ordinal);
        return (double)words.Count(held.Contains) / words.Count >= PassageOverlap;
    }

    // Each expected item is matched once, by the first result that matches it; later results that match only it are not
    // relevant, so that a passage retrieved twice does not count twice.
    private static List<bool> Relevance(RetrievalCase expected, List<RetrievedPassage> results, bool byPassage)
    {
        var open = byPassage ? expected.Passages.ToList() : expected.Documents.Distinct(StringComparer.Ordinal).ToList();
        var relevance = new List<bool>(results.Count);
        foreach (var result in results)
        {
            var match = open.FindIndex(item => byPassage ? Matches(result.Text, item) : string.Equals(result.Document, item, StringComparison.Ordinal));
            relevance.Add(match >= 0);
            if (match >= 0)
            {
                open.RemoveAt(match);
            }
        }

        return relevance;
    }
}

/// <summary>The words of a text, in capitals so that case does not matter: runs of letters and digits.</summary>
internal static class Words
{
    public static IReadOnlyList<string> Of(string text) =>
        [.. System.Text.RegularExpressions.Regex.Matches(text.ToUpperInvariant(), @"[\p{L}\p{N}]+").Select(match => match.Value)];
}
