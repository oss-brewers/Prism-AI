using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>
/// The pages to read, written as a list such as <c>1-5,8,10-</c>: pages are counted from 1, a range without an end
/// runs to the last page, and overlapping or adjacent ranges are merged.
/// </summary>
public sealed class PdfPageRange
{
    private readonly IReadOnlyList<(int First, int? Last)> _ranges;

    private PdfPageRange(IReadOnlyList<(int First, int? Last)> ranges) => _ranges = ranges;

    /// <summary>Every page.</summary>
    public static PdfPageRange All { get; } = new([(1, null)]);

    /// <summary>The ranges after merging, in order, each with its first page and its last page or null for the end.</summary>
    public IReadOnlyList<(int First, int? Last)> Ranges => _ranges;

    /// <summary>Reads a range list.</summary>
    /// <exception cref="FormatException">The list is empty, or a part is not a page number or a range of them.</exception>
    public static PdfPageRange Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParse(text, out var range, out var error) ? range : throw new FormatException(error);
    }

    /// <summary>Reads a range list, or says what is wrong with it.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out PdfPageRange? range, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(text);
        range = null;
        var parts = new List<(int First, int? Last)>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            var dash = part.IndexOf('-', StringComparison.Ordinal);
            var first = dash < 0 ? part : part[..dash].Trim();
            var last = dash < 0 ? part : part[(dash + 1)..].Trim();
            if (!Page(first, out var from) || (last.Length > 0 && !Page(last, out _)))
            {
                error = $"'{part}' is not a page number or a range such as 3-5 or 10-.";
                return false;
            }

            int? to = last.Length == 0 ? null : int.Parse(last, CultureInfo.InvariantCulture);
            if (to < from)
            {
                error = $"The range '{part}' ends before it starts.";
                return false;
            }

            parts.Add((from, to));
        }

        range = new PdfPageRange(Merge(parts));
        error = null;
        return true;
    }

    /// <summary>True when the page, counted from 1, is in the range.</summary>
    public bool Contains(int page) => _ranges.Any(range => page >= range.First && (range.Last is null || page <= range.Last));

    /// <summary>The pages of a document of the given length that are in the range, counted from 1.</summary>
    public IEnumerable<int> Pages(int pageCount) => Enumerable.Range(1, Math.Max(pageCount, 0)).Where(Contains);

    /// <inheritdoc />
    public override string ToString() => string.Join(',', _ranges.Select(range => range.Last == range.First
        ? range.First.ToString(CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"{range.First}-{range.Last}")));

    private static bool Page(string text, out int page) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out page) && page >= 1;

    private static List<(int First, int? Last)> Merge(List<(int First, int? Last)> parts)
    {
        var merged = new List<(int First, int? Last)>();
        foreach (var part in parts.OrderBy(part => part.First))
        {
            if (merged.Count > 0 && merged[^1] is var previous && (previous.Last is null || part.First <= previous.Last + 1))
            {
                merged[^1] = (previous.First, previous.Last is null || part.Last is null ? null : Math.Max(previous.Last.Value, part.Last.Value));
            }
            else
            {
                merged.Add(part);
            }
        }

        return merged;
    }
}
