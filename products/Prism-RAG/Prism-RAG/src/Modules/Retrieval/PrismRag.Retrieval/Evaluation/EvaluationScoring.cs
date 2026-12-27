using PrismRag.Retrieval.Contracts;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Evaluation;

/// <summary>
/// The metrics of an evaluation (design document 06, section 18): a result is relevant when it comes from an expected
/// document or holds at least half of the words of an expected passage. Recall at k is the share of the expected
/// documents and passages the first k results hold; the reciprocal rank that of the first relevant result; nDCG at k the
/// discounted gain of the relevant results against the ideal order. They depend on nothing but the results, so a run of
/// unchanged data and settings measures the same.
/// </summary>
internal static class EvaluationScoring
{
    /// <summary>The share of a passage's words a result must hold to match it.</summary>
    public const double PassageOverlap = 0.5;

    /// <summary>What one case scored on the results given, the best first.</summary>
    public static EvaluationCaseResult Score(int index, EvaluationCase evaluationCase, IReadOnlyList<RankedChunk> results, int k)
    {
        ArgumentNullException.ThrowIfNull(evaluationCase);
        ArgumentNullException.ThrowIfNull(results);
        var top = results.Take(k).ToList();
        var documents = (evaluationCase.Documents ?? []).Distinct().ToList();
        var passages = (evaluationCase.Passages ?? []).Where(passage => Words(passage).Count > 0).ToList();
        var relevant = top.Select(chunk => documents.Contains(chunk.Document) || passages.Any(passage => Overlap(passage, chunk.Text) >= PassageOverlap)).ToList();
        var expected = documents.Count + passages.Count;
        var found = documents.Count(document => top.Any(chunk => chunk.Document == document))
            + passages.Count(passage => top.Any(chunk => Overlap(passage, chunk.Text) >= PassageOverlap));
        var first = relevant.IndexOf(true);
        int? rank = first < 0 ? null : first + 1;
        var gain = relevant.Select((hit, at) => hit ? 1 / Math.Log2(at + 2) : 0).Sum();
        var ideal = Enumerable.Range(0, Math.Min(expected, k)).Sum(at => 1 / Math.Log2(at + 2));
        return new EvaluationCaseResult(
            index,
            evaluationCase.Question,
            rank,
            expected == 0 ? 0 : Round((double)found / expected),
            rank is { } at1 ? Round(1.0 / at1) : 0,
            ideal == 0 ? 0 : Round(Math.Min(1, gain / ideal)),
            [.. top.Select(chunk => chunk.Id)]);
    }

    /// <summary>The mean of the cases' metrics.</summary>
    public static EvaluationMetrics Mean(IReadOnlyList<EvaluationCaseResult> cases, int k)
    {
        ArgumentNullException.ThrowIfNull(cases);
        return cases.Count == 0
            ? new EvaluationMetrics(k, 0, 0, 0)
            : new EvaluationMetrics(k, Round(cases.Average(result => result.Recall)), Round(cases.Average(result => result.ReciprocalRank)), Round(cases.Average(result => result.Ndcg)));
    }

    /// <summary>Each case's rank in two runs, and how many places it rose in the other.</summary>
    public static IReadOnlyList<CaseRankDelta> Deltas(IReadOnlyList<EvaluationCaseResult> first, IReadOnlyList<EvaluationCaseResult> other)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(other);
        var others = other.ToDictionary(result => result.Case);
        return [.. first.Select(result =>
        {
            var then = others.GetValueOrDefault(result.Case)?.Rank;
            return new CaseRankDelta(result.Case, result.Question, result.Rank, then, result.Rank is { } before && then is { } after ? before - after : null);
        })];
    }

    /// <summary>The share of a passage's distinct words that a text holds.</summary>
    public static double Overlap(string passage, string text)
    {
        var expected = Words(passage);
        if (expected.Count == 0)
        {
            return 0;
        }

        var held = Words(text);
        return (double)expected.Count(held.Contains) / expected.Count;
    }

    /// <summary>The distinct words of a text, in upper case: runs of letters and digits.</summary>
    public static HashSet<string> Words(string? text)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
        {
            return words;
        }

        var start = -1;
        for (var at = 0; at <= text.Length; at++)
        {
            var inWord = at < text.Length && char.IsLetterOrDigit(text[at]);
            if (inWord && start < 0)
            {
                start = at;
            }
            else if (!inWord && start >= 0)
            {
                words.Add(text[start..at].ToUpperInvariant());
                start = -1;
            }
        }

        return words;
    }

    private static double Round(double value) => Math.Round(value, 6);
}
