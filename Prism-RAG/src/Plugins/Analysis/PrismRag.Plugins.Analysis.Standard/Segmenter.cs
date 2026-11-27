using System.Globalization;
using System.Text;

namespace PrismRag.Plugins.Analysis.Standard;

/// <summary>A word the segmenter found: its text after compatibility normalisation, and where it is in the source.</summary>
/// <param name="Text">The text, without connecting apostrophes.</param>
/// <param name="Start">Where it starts in the source.</param>
/// <param name="Length">How many characters of the source it covers.</param>
/// <param name="IsIdentifier">True for a run that holds a digit, such as <c>AB-123</c>, <c>v2.1</c> or <c>2026</c>, which is kept whole and never stemmed.</param>
/// <param name="Parts">For an identifier, its pieces between connectors and between letters and digits.</param>
internal sealed record SegmentedWord(string Text, int Start, int Length, bool IsIdentifier, IReadOnlyList<SegmentedWord> Parts);

/// <summary>
/// Unicode word segmentation. The text is normalised to NFKC one grapheme at a time, so that every character of the
/// normalised text knows which characters of the source it came from. A word is a run of letters, digits and marks;
/// a hyphen, full stop, underscore, slash, comma or apostrophe between two such characters joins them. A joined run
/// that holds a digit is an identifier; otherwise it is split at every joiner but the apostrophe, which is dropped.
/// An ideograph, a hiragana or a katakana character is a word of its own.
/// </summary>
internal static class Segmenter
{
    private static readonly HashSet<string> _frenchElisions = new(StringComparer.Ordinal) { "l", "d", "j", "m", "n", "s", "t", "c", "qu", "jusqu", "lorsqu", "puisqu" };

    public static IEnumerable<SegmentedWord> Words(string source, string? language)
    {
        var (text, starts, ends) = Normalise(WellFormed(source));
        var index = 0;
        while (index < text.Length)
        {
            var rune = Rune.GetRuneAt(text, index);
            if (IsIdeograph(rune))
            {
                yield return Word(text, starts, ends, index, index + rune.Utf16SequenceLength, isIdentifier: false, []);
                index += rune.Utf16SequenceLength;
                continue;
            }

            if (!IsWordCharacter(rune))
            {
                index += rune.Utf16SequenceLength;
                continue;
            }

            // One run of word characters and the joiners between them, as pieces with the joiner that follows each.
            var pieces = new List<(int Start, int End, char Joiner)>();
            var start = index;
            while (true)
            {
                while (index < text.Length && Rune.GetRuneAt(text, index) is var next && IsWordCharacter(next) && !IsIdeograph(next))
                {
                    index += next.Utf16SequenceLength;
                }

                if (index + 1 < text.Length && IsJoiner(text[index]) && Rune.GetRuneAt(text, index + 1) is var after && IsWordCharacter(after) && !IsIdeograph(after))
                {
                    pieces.Add((start, index, text[index]));
                    index++;
                    start = index;
                    continue;
                }

                pieces.Add((start, index, '\0'));
                break;
            }

            foreach (var word in Words(text, starts, ends, pieces, language))
            {
                yield return word;
            }
        }
    }

    private static IEnumerable<SegmentedWord> Words(string text, int[] starts, int[] ends, List<(int Start, int End, char Joiner)> pieces, string? language)
    {
        var first = pieces[0].Start;
        var last = pieces[^1].End;
        if (HasDigit(text, first, last))
        {
            yield return Word(text, starts, ends, first, last, isIdentifier: true, Parts(text, starts, ends, pieces));
            yield break;
        }

        // Pieces joined by apostrophes are one word; any other joiner ends a word.
        var group = new List<(int Start, int End)>();
        for (var index = 0; index < pieces.Count; index++)
        {
            group.Add((pieces[index].Start, pieces[index].End));
            if (pieces[index].Joiner is '\'' or '’')
            {
                continue;
            }

            yield return Apostrophed(text, starts, ends, group, language);
            group.Clear();
        }
    }

    private static SegmentedWord Apostrophed(string text, int[] starts, int[] ends, List<(int Start, int End)> group, string? language)
    {
        // French elision: l'homme is the word homme.
        if (group.Count > 1 && language is not null && language.StartsWith("fr", StringComparison.OrdinalIgnoreCase)
            && _frenchElisions.Contains(StandardTextAnalyzer.Fold(text[group[0].Start..group[0].End])))
        {
            group.RemoveAt(0);
        }

        var joined = string.Concat(group.Select(piece => text[piece.Start..piece.End]));
        return new SegmentedWord(joined, starts[group[0].Start], ends[group[^1].End - 1] - starts[group[0].Start], IsIdentifier: false, []);
    }

    private static List<SegmentedWord> Parts(string text, int[] starts, int[] ends, List<(int Start, int End, char Joiner)> pieces)
    {
        var parts = new List<SegmentedWord>();
        foreach (var (start, end, _) in pieces)
        {
            // Within a piece, a change between letters and digits is a boundary too: v2 is v and 2.
            var partStart = start;
            for (var index = start; index < end; index = NextIndex(text, index))
            {
                var next = NextIndex(text, index);
                if (next < end && IsDigit(text, index) != IsDigit(text, next))
                {
                    parts.Add(Word(text, starts, ends, partStart, next, isIdentifier: false, []));
                    partStart = next;
                }
            }

            parts.Add(Word(text, starts, ends, partStart, end, isIdentifier: false, []));
        }

        return parts.Count > 1 ? parts : [];
    }

    private static SegmentedWord Word(string text, int[] starts, int[] ends, int start, int end, bool isIdentifier, IReadOnlyList<SegmentedWord> parts) =>
        new(text[start..end], starts[start], ends[end - 1] - starts[start], isIdentifier, parts);

    /// <summary>The source with each lone surrogate, which no normalisation accepts, as U+FFFD, at the same offset.</summary>
    private static string WellFormed(string source)
    {
        var characters = source.ToCharArray();
        for (var index = 0; index < characters.Length; index++)
        {
            if (char.IsHighSurrogate(characters[index]) && index + 1 < characters.Length && char.IsLowSurrogate(characters[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(characters[index]))
            {
                characters[index] = '\uFFFD';
            }
        }

        return new string(characters);
    }

    /// <summary>The source in NFKC, with, for each character, the start and end in the source of the grapheme it came from.</summary>
    private static (string Text, int[] Starts, int[] Ends) Normalise(string source)
    {
        var text = new StringBuilder(source.Length);
        var starts = new List<int>(source.Length);
        var ends = new List<int>(source.Length);
        var elements = StringInfo.GetTextElementEnumerator(source);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var normalised = element.IsNormalized(NormalizationForm.FormKC) ? element : element.Normalize(NormalizationForm.FormKC);
            text.Append(normalised);
            for (var index = 0; index < normalised.Length; index++)
            {
                starts.Add(elements.ElementIndex);
                ends.Add(elements.ElementIndex + element.Length);
            }
        }

        return (text.ToString(), [.. starts], [.. ends]);
    }

    private static int NextIndex(string text, int index) => index + (char.IsHighSurrogate(text[index]) ? 2 : 1);

    private static bool HasDigit(string text, int start, int end)
    {
        for (var index = start; index < end; index = NextIndex(text, index))
        {
            if (IsDigit(text, index))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDigit(string text, int index) => Rune.IsDigit(Rune.GetRuneAt(text, index));

    private static bool IsJoiner(char character) => character is '-' or '.' or '_' or '/' or ',' or '\'' or '’';

    private static bool IsWordCharacter(Rune rune) =>
        Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    /// <summary>A Han ideograph, or a hiragana or katakana character: a word of its own.</summary>
    internal static bool IsIdeograph(Rune rune) => rune.Value is
        (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF)
        or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x2FA1F);
}
