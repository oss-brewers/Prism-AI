using System.Diagnostics.CodeAnalysis;

namespace PrismRag.Plugins.Chunking;

/// <summary>
/// Splits text at an ordered list of delimiters (FR-CHUNK-003). The list is written as one string: each character is
/// a delimiter, and a string between back-quotes, such as <c>`##`</c>, is one delimiter of several characters. Where
/// two delimiters match at the same place, the one listed first wins. A delimiter stays with the piece before it, as
/// do any delimiters that follow it at once, so that no piece is made of delimiters alone. The pieces, joined, are the
/// text.
/// </summary>
public sealed class DelimiterSplitter
{
    private readonly IReadOnlyList<string> _delimiters;

    private DelimiterSplitter(IReadOnlyList<string> delimiters) => _delimiters = delimiters;

    /// <summary>The delimiters, in order.</summary>
    public IReadOnlyList<string> Delimiters => _delimiters;

    /// <summary>Reads a delimiter list.</summary>
    /// <exception cref="FormatException">A back-quote is not closed, or encloses nothing.</exception>
    public static DelimiterSplitter Parse(string delimiters)
    {
        ArgumentNullException.ThrowIfNull(delimiters);
        return TryParse(delimiters, out var splitter, out var error) ? splitter : throw new FormatException(error);
    }

    /// <summary>Reads a delimiter list, or says what is wrong with it.</summary>
    public static bool TryParse(string delimiters, [NotNullWhen(true)] out DelimiterSplitter? splitter, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(delimiters);
        splitter = null;
        var list = new List<string>();
        for (var index = 0; index < delimiters.Length; index++)
        {
            if (delimiters[index] != '`')
            {
                list.Add(delimiters[index].ToString());
                continue;
            }

            var close = delimiters.IndexOf('`', index + 1, StringComparison.Ordinal);
            if (close < 0)
            {
                error = "A back-quote in the delimiters is not closed; write a delimiter of several characters as `##`.";
                return false;
            }

            if (close == index + 1)
            {
                error = "Two back-quotes in the delimiters enclose nothing.";
                return false;
            }

            list.Add(delimiters[(index + 1)..close]);
            index = close;
        }

        splitter = new DelimiterSplitter([.. list.Distinct(StringComparer.Ordinal)]);
        error = null;
        return true;
    }

    /// <summary>The pieces of the text, in order. Joined, they are the text.</summary>
    public IReadOnlyList<string> Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var pieces = new List<string>();
        var start = 0;
        var index = 0;
        while (index < text.Length)
        {
            var length = MatchAt(text, index);
            if (length == 0)
            {
                index++;
                continue;
            }

            index += length;
            while (index < text.Length && MatchAt(text, index) is var next and > 0)
            {
                index += next;
            }

            pieces.Add(text[start..index]);
            start = index;
        }

        if (start < text.Length)
        {
            pieces.Add(text[start..]);
        }

        return pieces;
    }

    private int MatchAt(string text, int index)
    {
        foreach (var delimiter in _delimiters)
        {
            if (string.CompareOrdinal(text, index, delimiter, 0, delimiter.Length) == 0)
            {
                return delimiter.Length;
            }
        }

        return 0;
    }
}
