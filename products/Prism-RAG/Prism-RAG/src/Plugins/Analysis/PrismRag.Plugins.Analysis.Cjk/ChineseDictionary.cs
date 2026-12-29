using System.Collections.Frozen;
using System.IO.Compression;
using System.Text;

namespace PrismRag.Plugins.Analysis.Cjk;

/// <summary>
/// The words of Chinese and how often each occurs, from jieba's dictionary (MIT), and the simplified form of each
/// traditional character, from OpenCC's table (Apache-2.0). Both are read from the assembly once, when Chinese text is
/// first analysed.
/// </summary>
internal sealed class ChineseDictionary
{
    /// <summary>The longest word the dictionary is searched for, in characters.</summary>
    public const int MaximumWordLength = 16;

    private static readonly Lazy<ChineseDictionary> _shared = new(Load);

    private readonly FrozenDictionary<string, int> _frequencies;

    private ChineseDictionary(FrozenDictionary<string, int> frequencies, FrozenDictionary<int, int> simplified, long total)
    {
        _frequencies = frequencies;
        Simplified = simplified;
        LogTotal = Math.Log(total);
    }

    /// <summary>The dictionary of the assembly.</summary>
    public static ChineseDictionary Shared => _shared.Value;

    /// <summary>The simplified form of each traditional character that has one, by code point.</summary>
    public FrozenDictionary<int, int> Simplified { get; }

    /// <summary>The logarithm of the sum of every word's frequency.</summary>
    public double LogTotal { get; }

    /// <summary>True when the text is a word of the dictionary.</summary>
    public bool IsWord(string text) => _frequencies.TryGetValue(text, out var frequency) && frequency > 0;

    /// <summary>The frequency of a word; zero for the prefix of a longer word only; none for neither.</summary>
    public bool TryGet(string text, out int frequency) => _frequencies.TryGetValue(text, out frequency);

    /// <summary>The words of a dictionary and the simplified forms of characters, from their text.</summary>
    internal static ChineseDictionary Parse(TextReader words, TextReader traditional)
    {
        var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);
        long total = 0;
        while (words.ReadLine() is { } line)
        {
            var space = line.LastIndexOf(' ', StringComparison.Ordinal);
            if (space <= 0 || !int.TryParse(line.AsSpan(space + 1), out var frequency))
            {
                continue;
            }

            var word = line[..space];
            frequencies[word] = frequency;
            total += frequency;

            // Every prefix is known, with no frequency of its own unless it is a word too, so that a search can stop early.
            for (var length = 1; length < word.Length; length++)
            {
                frequencies.TryAdd(word[..length], 0);
            }
        }

        var simplified = new Dictionary<int, int>();
        while (traditional.ReadLine() is { } line)
        {
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab > 0 && Rune.TryGetRuneAt(line, 0, out var from) && Rune.TryGetRuneAt(line, tab + 1, out var to))
            {
                simplified[from.Value] = to.Value;
            }
        }

        return new ChineseDictionary(frequencies.ToFrozenDictionary(StringComparer.Ordinal), simplified.ToFrozenDictionary(), Math.Max(1, total));
    }

    private static ChineseDictionary Load()
    {
        var assembly = typeof(ChineseDictionary).Assembly;
        using var compressed = assembly.GetManifestResourceStream("PrismRag.Plugins.Analysis.Cjk.Resources.dictionary.zh.txt.gz")
            ?? throw new InvalidOperationException("The Chinese dictionary is missing from the assembly.");
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var words = new StreamReader(gzip, Encoding.UTF8);
        using var table = assembly.GetManifestResourceStream("PrismRag.Plugins.Analysis.Cjk.Resources.traditional.zh.txt")
            ?? throw new InvalidOperationException("The table of traditional characters is missing from the assembly.");
        using var traditional = new StreamReader(table, Encoding.UTF8);
        return Parse(words, traditional);
    }
}
