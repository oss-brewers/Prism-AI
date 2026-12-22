using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Fixtures.LayoutGolden;

/// <summary>A count of right, wrong and missed items, and the F1 that follows from it.</summary>
public sealed record Tally(int Right = 0, int Wrong = 0, int Missed = 0)
{
    public double F1 => (2 * Right) + Wrong + Missed == 0 ? 1 : 2.0 * Right / ((2 * Right) + Wrong + Missed);

    public static Tally operator +(Tally a, Tally b) => new(a.Right + b.Right, a.Wrong + b.Wrong, a.Missed + b.Missed);
}

/// <summary>The scores of one page against its truth.</summary>
public sealed record PageScore(string Id, bool Scanned, Tally Regions, long TruthCharacters, long CharacterErrors, Tally Cells)
{
    /// <summary>One minus the character edits over the characters of the truth.</summary>
    public double CharacterAccuracy => TruthCharacters == 0 ? 1 : 1 - (CharacterErrors / (double)TruthCharacters);
}

/// <summary>
/// The measures of section 3 of the report of WP-0.9, for the regions, lines and tables a layout analyser returns: region F1
/// (same class and an intersection over union of 0.5 or more, each truth region matched once), character accuracy (each
/// output line given to the truth line it overlaps most, text in no truth line counted as inserted), and table cell F1 (a
/// cell is right with the same row, column, spans and text). Reading order is the parser's and is not scored here.
/// </summary>
public static class LayoutScore
{
    private static readonly IReadOnlyDictionary<LayoutRegionKind, string> _classes = new Dictionary<LayoutRegionKind, string>
    {
        [LayoutRegionKind.Title] = "title",
        [LayoutRegionKind.Text] = "text",
        [LayoutRegionKind.ListItem] = "list",
        [LayoutRegionKind.Table] = "table",
        [LayoutRegionKind.Figure] = "figure",
        [LayoutRegionKind.Formula] = "formula",
        [LayoutRegionKind.Caption] = "caption",
        [LayoutRegionKind.Header] = "header",
        [LayoutRegionKind.Footer] = "footer",
        [LayoutRegionKind.Code] = "code",
    };

    public static PageScore Score(PageTruth truth, PageLayout layout)
    {
        ArgumentNullException.ThrowIfNull(truth);
        ArgumentNullException.ThrowIfNull(layout);
        var regions = new Tally();
        foreach (var @class in truth.Regions.Select(region => region.Class).Concat(layout.Regions.Select(region => _classes[region.Kind])).Distinct(StringComparer.Ordinal))
        {
            regions += Match(
                [.. truth.Regions.Where(region => region.Class == @class).Select(region => region.Box)],
                [.. layout.Regions.Where(region => _classes[region.Kind] == @class).Select(region => Of(region.Box))]);
        }

        var (characters, errors) = Characters(truth, layout);
        return new PageScore(truth.Id, truth.Scanned, regions, characters, errors, Cells(truth, layout));
    }

    public static string Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var compact = string.Join(' ', text.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var builder = new StringBuilder(compact.Length);
        for (var i = 0; i < compact.Length; i++)
        {
            // No space beside characters of scripts written without spaces.
            if (compact[i] == ' ' && ((i > 0 && compact[i - 1] >= 0x2E80) || (i + 1 < compact.Length && compact[i + 1] >= 0x2E80)))
            {
                continue;
            }

            builder.Append(compact[i]);
        }

        return builder.ToString();
    }

    public static int EditDistance(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length == 0 || b.Length == 0)
        {
            return Math.Max(a.Length, b.Length);
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static Box Of(BoundingBox box) => new(box.Left, box.Top, box.Right, box.Bottom);

    // One-to-one matching, best overlap first, at an intersection over union of 0.5 or more.
    private static Tally Match(List<Box> truth, List<Box> found)
    {
        var pairs = new List<(double IoU, int Truth, int Found)>();
        for (var t = 0; t < truth.Count; t++)
        {
            for (var f = 0; f < found.Count; f++)
            {
                var iou = truth[t].IoU(found[f]);
                if (iou >= 0.5)
                {
                    pairs.Add((iou, t, f));
                }
            }
        }

        var usedTruth = new HashSet<int>();
        var usedFound = new HashSet<int>();
        foreach (var (_, t, f) in pairs.OrderByDescending(pair => pair.IoU))
        {
            if (!usedTruth.Contains(t) && !usedFound.Contains(f))
            {
                usedTruth.Add(t);
                usedFound.Add(f);
            }
        }

        return new Tally(usedTruth.Count, found.Count - usedFound.Count, truth.Count - usedTruth.Count);
    }

    private static (long Characters, long Errors) Characters(PageTruth truth, PageLayout layout)
    {
        var truthLines = truth.Regions.SelectMany(region => region.Lines).ToList();
        var mapped = truthLines.Select(_ => new List<LayoutLine>()).ToList();
        long errors = 0;
        foreach (var line in layout.Lines)
        {
            var box = Of(line.Box);
            var best = -1;
            double bestShare = 0;
            for (var i = 0; i < truthLines.Count; i++)
            {
                var intersection = box.IntersectionArea(truthLines[i].Box);
                if (intersection <= 0)
                {
                    continue;
                }

                // The share of the smaller of the two that lies in the other: a line cut in two still finds its home.
                var share = intersection / Math.Min(box.Area, truthLines[i].Box.Area);
                if (share > bestShare)
                {
                    bestShare = share;
                    best = i;
                }
            }

            if (best < 0 || bestShare < 0.4)
            {
                errors += Normalise(line.Text).Length;
                continue;
            }

            mapped[best].Add(line);
        }

        long characters = 0;
        for (var i = 0; i < truthLines.Count; i++)
        {
            var expected = Normalise(truthLines[i].Text);
            var actual = Normalise(string.Join(" ", mapped[i].OrderBy(line => line.Box.Left).Select(line => line.Text)));
            characters += expected.Length;
            errors += EditDistance(expected, actual);
        }

        return (characters, errors);
    }

    private static Tally Cells(PageTruth truth, PageLayout layout)
    {
        var tally = new Tally();
        var found = layout.Regions.Where(region => region.Kind == LayoutRegionKind.Table).ToList();
        foreach (var table in truth.Regions.Where(region => region.Table is not null))
        {
            var expected = table.Table!.Cells;
            var match = found.Select(region => (Region: region, IoU: Of(region.Box).IoU(table.Box))).Where(item => item.IoU >= 0.5).OrderByDescending(item => item.IoU).FirstOrDefault().Region;
            if (match is null || match.Cells.Count == 0)
            {
                // Not found, or found without a structure: every cell is missed.
                tally += new Tally(0, 0, expected.Count);
                continue;
            }

            found.Remove(match);
            var right = expected.Count(cell => match.Cells.Any(candidate =>
                candidate.Row == cell.Row && candidate.Column == cell.Column && candidate.RowSpan == cell.RowSpan && candidate.ColumnSpan == cell.ColumnSpan && Squeeze(candidate.Text) == Squeeze(cell.Text)));
            tally += new Tally(right, match.Cells.Count - right, expected.Count - right);
        }

        // A table that is in no truth: all its cells are wrong.
        foreach (var extra in found)
        {
            tally += new Tally(0, extra.Cells.Count, 0);
        }

        return tally;
    }

    private static string Squeeze(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(character => !char.IsWhiteSpace(character)));
}
