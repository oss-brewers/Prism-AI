namespace PrismRag.Plugins.Chunking;

/// <summary>
/// Cuts a piece larger than the embedding model takes (design document 05, section 8.1, step 6): at sentence
/// boundaries first, packing whole sentences up to the limit, and a sentence that is itself too large at the last
/// space within the limit, or at the limit itself where there is none. The parts, joined, are the piece.
/// </summary>
public static class OversizeSplitter
{
    /// <summary>The code of the warning on a chunk that was cut this way.</summary>
    public const string Warning = "chunk.oversize-split";

    private static readonly char[] _sentenceEnds = ['.', '!', '?', ';', '。', '！', '？', '；'];

    /// <summary>The parts of the text, each within the limit, or the text alone when it is within it.</summary>
    public static IReadOnlyList<string> Split(string text, int limit, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(countTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (countTokens(text) <= limit)
        {
            return [text];
        }

        var parts = new List<string>();
        var current = string.Empty;
        foreach (var sentence in Sentences(text))
        {
            if (countTokens(current + sentence) <= limit)
            {
                current += sentence;
                continue;
            }

            if (current.Length > 0)
            {
                parts.Add(current);
            }

            current = string.Empty;
            var rest = sentence;
            while (countTokens(rest) > limit)
            {
                var cut = Cut(rest, limit, countTokens);
                parts.Add(rest[..cut]);
                rest = rest[cut..];
            }

            current = rest;
        }

        if (current.Length > 0)
        {
            parts.Add(current);
        }

        return parts;
    }

    // The sentences of the text, each with the punctuation and the spaces after it; joined, they are the text.
    internal static IEnumerable<string> Sentences(string text)
    {
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var cjk = text[index] > 0x2FFF;
            if (Array.IndexOf(_sentenceEnds, text[index]) < 0 || (!cjk && index + 1 < text.Length && !char.IsWhiteSpace(text[index + 1])))
            {
                continue;
            }

            var end = index + 1;
            while (end < text.Length && char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            yield return text[start..end];
            start = end;
            index = end - 1;
        }

        if (start < text.Length)
        {
            yield return text[start..];
        }
    }

    // The length of the longest start of the text within the limit, shortened to end after a space when one lies in
    // its second half; at least one character, and never between the halves of a surrogate pair.
    private static int Cut(string text, int limit, Func<string, int> countTokens)
    {
        int low = 1, high = text.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (countTokens(text[..middle]) <= limit)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        var space = text.LastIndexOf(' ', low - 1, StringComparison.Ordinal);
        var cut = space >= low / 2 ? space + 1 : low;
        return cut < text.Length && char.IsLowSurrogate(text[cut]) && cut > 1 ? cut - 1 : cut;
    }
}
