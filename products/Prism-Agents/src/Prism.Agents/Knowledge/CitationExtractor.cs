using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Prism.Agents.Knowledge;

/// <summary>What the check of an answer's markers found (design 07, section 6.6; CTX-8).</summary>
/// <param name="Text">The answer with every marker that names no passage removed.</param>
/// <param name="Citations">The markers that name a passage, with their places in <paramref name="Text"/> and the part each supports.</param>
/// <param name="Invalid">The numbers of the markers that named no passage, in the order they were written.</param>
public sealed record CitationResult(string Text, IReadOnlyList<Citation> Citations, IReadOnlyList<int> Invalid);

/// <summary>Checks the markers the model was asked to write, <c>[n]</c>, against the passages it was given in the run (design 07, section 6.6;
/// CTX-8). A marker that names a registered passage is a citation, with the part of the answer it supports: from the start of its sentence to the
/// marker. A marker that names no passage is invalid: it is reported, never made a citation, and removed from the answer. Markers are read, not
/// inferred: an answer with no marker has no citation. The same function serves a streamed answer, applied to the text the deltas make up.</summary>
public static partial class CitationExtractor
{
    /// <summary>Checks an answer's markers.</summary>
    /// <param name="answer">The answer's text.</param>
    /// <param name="sources">The passages registered in the run.</param>
    /// <returns>The answer without its invalid markers, the citations, and the invalid numbers.</returns>
    public static CitationResult Extract(string? answer, IReadOnlyList<SourceReference> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (string.IsNullOrEmpty(answer))
        {
            return new CitationResult(answer ?? string.Empty, [], []);
        }

        var byNumber = sources.GroupBy(s => s.Number).ToDictionary(g => g.Key, g => g.First());
        var text = new StringBuilder(answer.Length);
        var citations = new List<Citation>();
        var invalid = new List<int>();
        var sentenceStart = 0;
        var read = 0;
        foreach (Match marker in Marker().Matches(answer))
        {
            Append(answer, read, marker.Index, text, ref sentenceStart);
            read = marker.Index + marker.Length;
            var number = int.Parse(marker.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!byNumber.TryGetValue(number, out var source))
            {
                invalid.Add(number);
                continue;
            }

            var start = text.Length;
            var span = SpanStart(text, sentenceStart);
            text.Append(marker.Value);
            citations.Add(new Citation(number, start, marker.Length, span, Math.Max(0, TrimEnd(text, start) - span), source));
        }

        Append(answer, read, answer.Length, text, ref sentenceStart);
        return new CitationResult(text.ToString(), citations, invalid);
    }

    // Copies the text between markers, noting where the last sentence began.
    private static void Append(string answer, int from, int to, StringBuilder text, ref int sentenceStart)
    {
        for (var i = from; i < to; i++)
        {
            var c = answer[i];
            text.Append(c);
            if (c is '\n' || (c is '.' or '!' or '?' && (i + 1 >= answer.Length || char.IsWhiteSpace(answer[i + 1]))))
            {
                sentenceStart = text.Length;
            }
        }
    }

    // The start of the part a marker supports: its sentence's first character that is not white space; a marker straight after a sentence's end
    // supports the sentence that ended there.
    private static int SpanStart(StringBuilder text, int sentenceStart)
    {
        var start = sentenceStart;
        if (start == text.Length || text.ToString(start, text.Length - start).Trim().Length == 0)
        {
            var end = start;
            while (end > 0 && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            start = end > 0 ? PreviousSentence(text, end - 1) : 0;
        }

        while (start < text.Length && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        return start;
    }

    private static int PreviousSentence(StringBuilder text, int before)
    {
        for (var i = before - 1; i >= 0; i--)
        {
            if (text[i] is '\n' || (text[i] is '.' or '!' or '?' && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1])))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static int TrimEnd(StringBuilder text, int end)
    {
        while (end > 0 && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return end;
    }

    [GeneratedRegex(@"\[(\d{1,4})\]", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
}
