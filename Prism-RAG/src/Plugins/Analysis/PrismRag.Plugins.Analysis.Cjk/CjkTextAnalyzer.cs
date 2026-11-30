using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Analysis.Cjk;

/// <summary>
/// The CJK analyser (ADR-023, FR-IDX-006). Chinese is cut into the words of jieba's dictionary along the most probable
/// route through the graph of the words a text holds (jieba's method without its model of unknown words: a character
/// no word holds is a word of its own), after each traditional character is folded to its simplified form, so that the
/// two forms match. Japanese and Korean, and kana and hangul in Chinese text, become overlapping pairs of characters.
/// Letters and digits between them become words folded as the standard analyser folds them. Fine mode adds the
/// dictionary words inside a longer word, and the single characters of a pair, which raises recall. Every token's
/// offsets point into the text as it was given, and analysing a token's own text gives the token again.
/// </summary>
public sealed class CjkTextAnalyzer : ITextAnalyzer
{
    /// <summary>The id the analyser is known by.</summary>
    public const string AnalyzerId = "cjk";

    /// <summary>The longest token kept, in characters.</summary>
    public const int MaximumTokenLength = 255;

    private static readonly CjkTextAnalyzer _pairs = new(segmentsChinese: false);

    private readonly ChineseDictionary? _dictionary;

    /// <summary>The analyser of Chinese, which serves every CJK language it is asked for.</summary>
    public CjkTextAnalyzer()
        : this(segmentsChinese: true)
    {
    }

    private CjkTextAnalyzer(bool segmentsChinese) => SegmentsChinese = segmentsChinese;

    internal CjkTextAnalyzer(ChineseDictionary dictionary)
        : this(segmentsChinese: true) => _dictionary = dictionary;

    /// <inheritdoc />
    public AnalyzerDescriptor Descriptor { get; } = new(AnalyzerId, ["zh", "ja", "ko"]);

    /// <summary>True when Han text is cut into the words of the dictionary; false when it is cut into pairs, as Japanese and Korean are.</summary>
    public bool SegmentsChinese { get; }

    private ChineseDictionary Dictionary => _dictionary ?? ChineseDictionary.Shared;

    /// <inheritdoc />
    public ITextAnalyzer ForLanguage(string? language)
    {
        var primary = string.IsNullOrWhiteSpace(language) ? string.Empty : language.Split('-', 2)[0].Trim();
        return string.Equals(primary, "ja", StringComparison.OrdinalIgnoreCase) || string.Equals(primary, "ko", StringComparison.OrdinalIgnoreCase)
            ? _pairs
            : this;
    }

    /// <inheritdoc />
    public IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode)
    {
        if (text.IsEmpty)
        {
            return [];
        }

        var source = text.ToString();
        var runes = new List<(Rune Rune, int Start, int Length)>();
        for (var index = 0; index < source.Length;)
        {
            if (!Rune.TryGetRuneAt(source, index, out var rune))
            {
                index++;
                continue;
            }

            runes.Add((rune, index, rune.Utf16SequenceLength));
            index += rune.Utf16SequenceLength;
        }

        var tokens = new List<AnalyzedToken>();
        for (var start = 0; start < runes.Count;)
        {
            var kind = KindOf(runes[start].Rune);
            var end = start + 1;
            while (end < runes.Count && KindOf(runes[end].Rune) == kind)
            {
                end++;
            }

            var run = runes.GetRange(start, end - start);
            switch (kind)
            {
                case Kind.Word:
                    var word = Fold(source.Substring(run[0].Start, run[^1].Start + run[^1].Length - run[0].Start));
                    if (word.Length is > 0 and <= MaximumTokenLength)
                    {
                        tokens.Add(new AnalyzedToken(word, run[0].Start, run[^1].Start + run[^1].Length - run[0].Start));
                    }

                    break;
                case Kind.Cjk:
                    AnalyzeCjk(run, mode, tokens);
                    break;
            }

            start = end;
        }

        return tokens;
    }

    /// <summary>Lower case without accents, in compatibility form, so that full-width letters and ligatures match their plain forms.</summary>
    internal static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormKD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var rune in decomposed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            {
                continue;
            }

            var lower = Rune.ToLowerInvariant(rune);
            folded.Append(lower.Value == 'ß' ? "ss" : lower.ToString());
        }

        return folded.ToString().Normalize(NormalizationForm.FormKC);
    }

    /// <summary>A Han ideograph, the iteration mark included.</summary>
    internal static bool IsHan(Rune rune) => rune.Value is
        0x3005 or 0x3007 or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3134F);

    /// <summary>A kana or hangul character, full width or half width.</summary>
    internal static bool IsKanaOrHangul(Rune rune) => rune.Value is
        (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F)
        or (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xAC00 and <= 0xD7AF);

    private static Kind KindOf(Rune rune) =>
        IsHan(rune) || IsKanaOrHangul(rune) ? Kind.Cjk
        : Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? Kind.Word
        : Kind.Other;

    private static AnalyzedToken Token(List<(Rune Rune, int Start, int Length)> run, int from, int to, string text) =>
        new(text, run[from].Start, run[to - 1].Start + run[to - 1].Length - run[from].Start);

    // Han text cut into dictionary words for Chinese; anything else of the run, and everything for Japanese and Korean, into pairs.
    private void AnalyzeCjk(List<(Rune Rune, int Start, int Length)> run, AnalysisMode mode, List<AnalyzedToken> tokens)
    {
        if (!SegmentsChinese)
        {
            Pairs(run, mode, tokens);
            return;
        }

        for (var start = 0; start < run.Count;)
        {
            var han = IsHan(run[start].Rune);
            var end = start + 1;
            while (end < run.Count && IsHan(run[end].Rune) == han)
            {
                end++;
            }

            var part = run.GetRange(start, end - start);
            if (han)
            {
                Words(part, mode, tokens);
            }
            else
            {
                Pairs(part, mode, tokens);
            }

            start = end;
        }
    }

    // Overlapping pairs; a run of one character is a token of one. Fine mode adds every character on its own.
    private static void Pairs(List<(Rune Rune, int Start, int Length)> run, AnalysisMode mode, List<AnalyzedToken> tokens)
    {
        var characters = run.Select(item => item.Rune.ToString().Normalize(NormalizationForm.FormKC)).ToList();
        if (run.Count == 1)
        {
            tokens.Add(Token(run, 0, 1, characters[0]));
            return;
        }

        for (var index = 0; index + 1 < run.Count; index++)
        {
            tokens.Add(Token(run, index, index + 2, characters[index] + characters[index + 1]));
        }

        if (mode == AnalysisMode.Fine)
        {
            for (var index = 0; index < run.Count; index++)
            {
                tokens.Add(Token(run, index, index + 1, characters[index]));
            }
        }
    }

    // The most probable route through the words the text holds, as jieba finds it, over the simplified characters.
    private void Words(List<(Rune Rune, int Start, int Length)> run, AnalysisMode mode, List<AnalyzedToken> tokens)
    {
        var dictionary = Dictionary;
        var characters = run.Select(item => dictionary.Simplified.TryGetValue(item.Rune.Value, out var simple) ? new Rune(simple).ToString() : item.Rune.ToString()).ToArray();
        var count = characters.Length;
        var score = new double[count + 1];
        var next = new int[count + 1];
        for (var start = count - 1; start >= 0; start--)
        {
            dictionary.TryGet(characters[start], out var single);
            score[start] = Math.Log(Math.Max(1, single)) - dictionary.LogTotal + score[start + 1];
            next[start] = start + 1;
            var word = new StringBuilder(characters[start]);
            for (var end = start + 1; end < count && end - start < ChineseDictionary.MaximumWordLength; end++)
            {
                word.Append(characters[end]);
                if (!dictionary.TryGet(word.ToString(), out var frequency))
                {
                    break;
                }

                if (frequency > 0 && Math.Log(frequency) - dictionary.LogTotal + score[end + 1] > score[start])
                {
                    score[start] = Math.Log(frequency) - dictionary.LogTotal + score[end + 1];
                    next[start] = end + 1;
                }
            }
        }

        for (var start = 0; start < count; start = next[start])
        {
            var end = next[start];
            var text = string.Concat(characters[start..end]);
            tokens.Add(Token(run, start, end, text));

            // Fine mode: the words of two and three characters inside a longer word, as jieba's search mode finds them.
            if (mode == AnalysisMode.Fine)
            {
                foreach (var width in new[] { 2, 3 })
                {
                    for (var from = start; end - start > width && from + width <= end; from++)
                    {
                        var inner = string.Concat(characters[from..(from + width)]);
                        if (dictionary.IsWord(inner))
                        {
                            tokens.Add(Token(run, from, from + width, inner));
                        }
                    }
                }
            }
        }
    }

    private enum Kind
    {
        Other,
        Word,
        Cjk,
    }
}
