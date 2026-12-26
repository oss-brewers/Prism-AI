using System.Collections.Frozen;
using System.Text;

namespace PrismRag.Retrieval.Analysis;

/// <summary>A span of the normalised text.</summary>
/// <param name="Start">Where it starts.</param>
/// <param name="Length">How many characters it covers.</param>
internal readonly record struct TextSpan(int Start, int Length)
{
    public bool Contains(int position) => position >= Start && position < Start + Length;
}

/// <summary>A query as step 1 leaves it.</summary>
/// <param name="Text">The folded text: compatibility-normalised, lower case, one space between words, without the leading question words.</param>
/// <param name="Cased">The same text with its case kept, character for character, so a token's offsets find its original case.</param>
/// <param name="Quoted">The quoted segments of the text, without their quotes.</param>
internal sealed record NormalizedQuery(string Text, string Cased, IReadOnlyList<TextSpan> Quoted);

/// <summary>
/// Step 1 of query analysis (design document 06, section 5): Unicode NFKC (which also turns full-width forms into
/// half-width ones), lower case, whitespace collapsed, quoted segments found, and the leading interrogatives and filler
/// phrases of the language stripped, outside the quotes, longest first and repeatedly.
/// </summary>
internal static class QueryNormalizer
{
    private static readonly FrozenDictionary<string, string[]> _interrogatives = new[] { "en", "de", "fr", "es" }
        .ToFrozenDictionary(language => language, Interrogatives, StringComparer.Ordinal);

    private static readonly FrozenSet<char> _opening = ['"', '“', '„', '«', '「'];

    private static readonly FrozenSet<char> _closing = ['"', '”', '“', '»', '」'];

    /// <summary>The languages with a table of question words.</summary>
    public static IReadOnlyCollection<string> Languages => _interrogatives.Keys;

    public static NormalizedQuery Normalize(string query, string? language)
    {
        ArgumentNullException.ThrowIfNull(query);
        var compatible = WellFormed(query).Normalize(NormalizationForm.FormKC);
        var collapsed = Collapse(compatible);
        var (cased, quoted) = Quotes(collapsed);
        var folded = Fold(cased);
        var strip = StripLength(folded, quoted, Tables(language));
        cased = cased[strip..];
        folded = folded[strip..];
        quoted = [.. quoted.Select(span => span with { Start = span.Start - strip })];

        // A question mark or stop at the end says nothing either.
        var end = folded.Length;
        while (end > 0 && folded[end - 1] is '?' or '!' or '.' or '？' or '。' && !quoted.Any(span => span.Contains(end - 1)))
        {
            end--;
        }

        // The text loses the spaces at its end, which may be the end of a quote ("a b "): the spans keep within it.
        var text = folded[..end].TrimEnd();
        quoted = [.. quoted.Select(span => span with { Length = Math.Min(span.Length, text.Length - span.Start) }).Where(span => span.Length > 0)];
        return new NormalizedQuery(text, cased[..text.Length], quoted);
    }

    /// <summary>The primary subtag of a language tag, in lower case: <c>pt</c> of <c>pt-BR</c>; null for none.</summary>
    public static string? Primary(string? language) => string.IsNullOrWhiteSpace(language) ? null : Lower(language.Split('-', 2)[0].Trim());

    /// <summary>Lower case, the form query text is compared in.</summary>
#pragma warning disable CA1308 // Queries are folded to lower case, as the analysers fold the index; nothing here is compared in upper case.
    public static string Lower(string text) => text.ToLowerInvariant();
#pragma warning restore CA1308

    // The primary language's table, every table when the language is not known.
    private static List<string[]> Tables(string? language) =>
        Primary(language) is { } primary && _interrogatives.TryGetValue(primary, out var table) ? [table] : [.. _interrogatives.Values];

    // The text with each lone surrogate, which is not Unicode text and cannot be normalised, replaced by U+FFFD.
    private static string WellFormed(string text)
    {
        if (!text.Any(char.IsSurrogate))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                builder.Append(text, index, 2);
                index++;
            }
            else
            {
                builder.Append(char.IsSurrogate(text[index]) ? '\uFFFD' : text[index]);
            }
        }

        return builder.ToString();
    }

    // One space between words, none at either end.
    private static string Collapse(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    // The text without its quote marks, and the spans the quotes enclosed; a quote that is not closed is kept as text.
    private static (string Text, List<TextSpan> Quoted) Quotes(string text)
    {
        var builder = new StringBuilder(text.Length);
        var spans = new List<TextSpan>();
        var index = 0;
        while (index < text.Length)
        {
            if (_opening.Contains(text[index]))
            {
                var close = -1;
                for (var next = index + 1; next < text.Length; next++)
                {
                    if (_closing.Contains(text[next]))
                    {
                        close = next;
                        break;
                    }
                }

                if (close > index + 1)
                {
                    spans.Add(new TextSpan(builder.Length, close - index - 1));
                    builder.Append(text, index + 1, close - index - 1);
                    index = close + 1;
                    continue;
                }
            }

            builder.Append(text[index]);
            index++;
        }

        return (builder.ToString(), spans);
    }

    // Lower case character by character, so that the folded and the cased text keep the same offsets.
    private static string Fold(string text) => string.Create(text.Length, text, (target, source) =>
    {
        for (var index = 0; index < source.Length; index++)
        {
            target[index] = char.ToLowerInvariant(source[index]);
        }
    });

    // How many leading characters are question words or filler: the longest phrase that ends at a word boundary,
    // outside any quote, then again on what is left.
    private static int StripLength(string folded, List<TextSpan> quoted, List<string[]> tables)
    {
        var phrases = tables.SelectMany(table => table).OrderByDescending(phrase => phrase.Length).ToList();
        var start = 0;
        while (true)
        {
            var match = phrases.FirstOrDefault(phrase =>
                start + phrase.Length <= folded.Length
                && string.CompareOrdinal(folded, start, phrase, 0, phrase.Length) == 0
                && (start + phrase.Length == folded.Length || !char.IsLetterOrDigit(folded[start + phrase.Length]))
                && !quoted.Any(span => span.Start < start + phrase.Length && span.Start + span.Length > start));
            if (match is null)
            {
                return start;
            }

            var next = start + match.Length;
            while (next < folded.Length && (folded[next] == ' ' || folded[next] is ',' or ':' or ';'))
            {
                next++;
            }

            // A query that is nothing but question words keeps them: there is nothing else to search for.
            if (next >= folded.Length)
            {
                return start;
            }

            start = next;
        }
    }

    private static string[] Interrogatives(string language)
    {
        using var stream = typeof(QueryNormalizer).Assembly.GetManifestResourceStream($"PrismRag.Retrieval.Analysis.Resources.interrogatives.{language}.txt")
            ?? throw new InvalidOperationException($"The question words of '{language}' are not bundled.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return [.. reader.ReadToEnd().Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#', StringComparison.Ordinal)).Select(line => Lower(line.Normalize(NormalizationForm.FormKC)))];
    }
}
