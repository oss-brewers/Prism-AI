using System.Collections.Frozen;

namespace PrismRag.Plugins.Analysis.Standard;

/// <summary>
/// How rare a term is in general language (<c>idf_general</c>), from a bundled table of common words: the stop words
/// of each language and the most frequent English words, ranked. A term's frequency is taken to fall with its rank
/// (Zipf), so its inverse document frequency rises with the logarithm of the rank; a term the table does not hold is
/// rarer than any it does and gets <see cref="DefaultIdf"/>.
/// </summary>
public static class TermStatistics
{
    private static readonly FrozenDictionary<string, int> _ranks = Ranks();

    /// <summary>The number of ranked terms.</summary>
    public static int Count => _ranks.Count;

    /// <summary>The inverse document frequency of a term the table does not hold.</summary>
    public static double DefaultIdf { get; } = Idf(2 * _ranks.Count);

    /// <summary>The general inverse document frequency of a folded term.</summary>
    public static double IdfGeneral(string term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return _ranks.TryGetValue(StandardTextAnalyzer.Fold(term), out var rank) ? Idf(rank) : DefaultIdf;
    }

    private static double Idf(int rank) => 1 + Math.Log(1 + rank);

    private static FrozenDictionary<string, int> Ranks()
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        var words = StopWords.Resource("frequencies.en.txt")
            .Split('\n')
            .Where(line => !line.StartsWith('#', StringComparison.Ordinal))
            .SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Concat(StopWords.Languages.SelectMany(language => StopWords.For(language).Order(StringComparer.Ordinal)));
        foreach (var word in words.Select(StandardTextAnalyzer.Fold))
        {
            ranks.TryAdd(word, ranks.Count + 1);
        }

        return ranks.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
