using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>
/// Rewrites a model's <c>[ID:n]</c> markers as <c>[n]</c> while an answer streams, or leaves them out, holding back the end of a chunk that may be
/// the start of a marker until the next chunk shows what it is (moved from Prism-RAG's OpenAI-compatible routes, T9.5).
/// </summary>
/// <param name="keep">Whether the markers are kept as <c>[n]</c>; when false they are removed.</param>
public sealed partial class MarkerRewriter(bool keep = true)
{
    private readonly StringBuilder _pending = new();

    /// <summary>The text of a chunk that can be written now.</summary>
    public string Push(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _pending.Append(text);
        var all = _pending.ToString();
        var partial = PartialMarker().Match(all);
        var ready = partial.Success ? all[..partial.Index] : all;
        _pending.Clear();
        if (partial.Success)
        {
            _pending.Append(all[partial.Index..]);
        }

        return Rewrite(ready);
    }

    /// <summary>What is held back, at the end of the answer.</summary>
    public string Flush()
    {
        var rest = Rewrite(_pending.ToString());
        _pending.Clear();
        return rest;
    }

    private string Rewrite(string text) => Marker().Replace(text, keep ? "[$1]" : string.Empty);

    [GeneratedRegex(@"\[ID:(\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();

    [GeneratedRegex(@"\[(?:I(?:D(?::\d*)?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PartialMarker();
}

/// <summary>An answer's citations as the run's <c>citations</c> event gives them (L09, section 4): spans of the final text, each naming its
/// sources by number.</summary>
public static class InlineCitations
{
    /// <summary>The text with a <c>[n]</c> marker after each cited span, for each of its sources; the text as it was when there are none.</summary>
    public static string Insert(string text, JsonElement? citations)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (citations is not { ValueKind: JsonValueKind.Object } holder || !holder.TryGetProperty("citations", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return text;
        }

        var marks = new List<(int End, string Marker)>();
        foreach (var citation in list.EnumerateArray())
        {
            if (citation.ValueKind != JsonValueKind.Object || !citation.TryGetProperty("end", out var end) || !end.TryGetInt32(out var at)
                || !citation.TryGetProperty("sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var numbers = string.Concat(sources.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Number).Select(s => $"[{s.GetInt32().ToString(CultureInfo.InvariantCulture)}]"));
            if (numbers.Length > 0)
            {
                marks.Add((Math.Clamp(at, 0, text.Length), numbers));
            }
        }

        var result = new StringBuilder(text);
        foreach (var (end, marker) in marks.OrderByDescending(m => m.End))
        {
            result.Insert(end, marker);
        }

        return result.ToString();
    }
}
