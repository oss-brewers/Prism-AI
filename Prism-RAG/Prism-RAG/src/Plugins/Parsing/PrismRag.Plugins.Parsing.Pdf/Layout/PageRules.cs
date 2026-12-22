using System.Text;
using PrismRag.Abstractions.Documents;
using UglyToad.PdfPig.Content;

namespace PrismRag.Plugins.Parsing.Pdf.Layout;

/// <summary>Step 1: whether a page is digital or scanned.</summary>
internal static class PageClassifier
{
    private static readonly HashSet<LayoutRegionKind> _textual =
    [
        LayoutRegionKind.Title, LayoutRegionKind.Text, LayoutRegionKind.ListItem, LayoutRegionKind.Caption,
        LayoutRegionKind.Header, LayoutRegionKind.Footer, LayoutRegionKind.Table, LayoutRegionKind.Code,
    ];

    /// <summary>
    /// True when the page must be read from its image: it has no embedded words, or the text regions the layout model found
    /// that hold an embedded word cover less than the digital share of the area of all its text regions.
    /// </summary>
    public static bool IsScanned(IReadOnlyList<PageRegion> regions, IReadOnlyList<TextLine> words, double digitalCoverage)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0)
        {
            return true;
        }

        var text = regions.Where(region => _textual.Contains(region.Kind)).ToList();
        var area = text.Sum(region => region.Box.Area);
        if (area <= 0)
        {
            return false;
        }

        var covered = text.Where(region => words.Any(word => region.Box.Contains(word.Box.CentreX, word.Box.CentreY))).Sum(region => region.Box.Area);
        return covered / area < digitalCoverage;
    }
}

/// <summary>Step 1 for digital pages: the embedded words with their boxes, their font size and their weight.</summary>
internal static class EmbeddedTextExtractor
{
    /// <summary>
    /// The words of a page, top-left origin, in points. A word's box is built from its baseline and the point size of its
    /// letters (0.78 of the size above, 0.24 below), because some fonts give glyph boxes without height (finding 2 of
    /// WP-0.9); radicals are read as their ideographs (finding 3).
    /// </summary>
    public static IReadOnlyList<TextLine> Words(Page page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var words = new List<TextLine>();
        foreach (var word in page.GetWords())
        {
            if (string.IsNullOrWhiteSpace(word.Text) || word.Letters.Count == 0)
            {
                continue;
            }

            double left = double.MaxValue, right = double.MinValue, baseline = 0, size = 0;
            var bold = word.FontName?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true;
            foreach (var letter in word.Letters)
            {
                left = Math.Min(left, Math.Min(letter.StartBaseLine.X, letter.EndBaseLine.X));
                right = Math.Max(right, Math.Max(letter.StartBaseLine.X, letter.EndBaseLine.X));
                baseline += letter.StartBaseLine.Y;
                size = Math.Max(size, letter.PointSize);
            }

            baseline /= word.Letters.Count;
            var top = page.Height - baseline - (0.78 * size);
            var bottom = page.Height - baseline + (0.24 * size);
            words.Add(new TextLine(new Box(left, top, Math.Max(right, left + 0.1), bottom), Radicals.ToIdeographs(word.Text), size, bold));
        }

        return words;
    }
}

/// <summary>Steps 4 and 5: words into lines, lines into regions, and what no region holds into paragraphs of its own.</summary>
internal static class RegionAssigner
{
    /// <summary>
    /// Gives each embedded word to the smallest region that holds its centre, or else to the nearest region it is level with
    /// and within the snap distance of (finding 6), never a figure or table that way; then makes lines of each region's
    /// words, a table's words staying words, and returns the words no region took.
    /// </summary>
    public static IReadOnlyList<TextLine> AssignWords(IReadOnlyList<PageRegion> regions, IReadOnlyList<TextLine> words, double snap)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(words);
        var perRegion = regions.ToDictionary(region => region, _ => new List<TextLine>());
        var unplaced = new List<TextLine>();
        foreach (var word in words)
        {
            var home = regions.Where(region => region.Box.Contains(word.Box.CentreX, word.Box.CentreY)).OrderBy(region => region.Box.Area).FirstOrDefault()
                ?? regions
                    .Where(region => region.Kind is not (LayoutRegionKind.Figure or LayoutRegionKind.Table) && word.Box.CentreY > region.Box.Y0 && word.Box.CentreY < region.Box.Y1)
                    .Select(region => (Region: region, Gap: Math.Max(region.Box.X0 - word.Box.X1, word.Box.X0 - region.Box.X1)))
                    .Where(item => item.Gap <= snap * word.Box.Height)
                    .OrderBy(item => item.Gap)
                    .FirstOrDefault().Region;
            if (home is null)
            {
                unplaced.Add(word);
            }
            else
            {
                perRegion[home].Add(word);
            }
        }

        foreach (var (region, members) in perRegion)
        {
            region.Lines = region.Kind == LayoutRegionKind.Table ? members : [.. GroupIntoLines(members, splitAtGaps: false)];
        }

        return GroupIntoLines(unplaced, splitAtGaps: true);
    }

    /// <summary>
    /// Gives each line read from the image to the region that holds the given share of it or more, the smaller on a tie,
    /// and returns the lines no region took. Each region's lines come top to bottom, left to right.
    /// </summary>
    public static IReadOnlyList<TextLine> AssignLines(IReadOnlyList<PageRegion> regions, IReadOnlyList<TextLine> lines, double share)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(lines);
        var loose = new List<TextLine>();
        foreach (var line in lines)
        {
            var home = regions
                .Select(region => (Region: region, Share: line.Box.CoveredBy(region.Box)))
                .Where(item => item.Share >= share)
                .OrderByDescending(item => item.Share)
                .ThenBy(item => item.Region.Box.Area)
                .FirstOrDefault().Region;
            if (home is null)
            {
                loose.Add(line);
            }
            else
            {
                home.Lines.Add(line);
            }
        }

        foreach (var region in regions)
        {
            region.Lines = [.. region.Lines.OrderBy(line => line.Box.CentreY).ThenBy(line => line.Box.X0)];
        }

        return loose;
    }

    /// <summary>
    /// Text inside a figure stays with the figure and is not body text (finding 12), unless it covers the given share of the
    /// figure: then the figure is a mistake of the layout model, and it is dropped and its lines returned as loose.
    /// </summary>
    public static IReadOnlyList<TextLine> SettleFigures(List<PageRegion> regions, double textShare)
    {
        ArgumentNullException.ThrowIfNull(regions);
        var loose = new List<TextLine>();
        foreach (var figure in regions.Where(region => region.Kind == LayoutRegionKind.Figure).ToList())
        {
            var covered = figure.Lines.Sum(line => line.Box.IntersectionArea(figure.Box));
            if (figure.Box.Area > 0 && covered / figure.Box.Area >= textShare)
            {
                regions.Remove(figure);
                loose.AddRange(figure.Lines);
            }
            else
            {
                figure.Inner = figure.Lines;
                figure.Lines = [];
            }
        }

        return loose;
    }

    /// <summary>Lines no region holds become text regions by nearness: a line joins the region above it that it overlaps horizontally and follows within 1.5 line heights.</summary>
    public static IReadOnlyList<PageRegion> ParagraphsOf(IEnumerable<TextLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var groups = new List<PageRegion>();
        foreach (var line in lines.OrderBy(line => line.Box.Y0))
        {
            var home = groups.LastOrDefault(group =>
                group.Box.HorizontalOverlap(line.Box) > 0
                && line.Box.Y0 - group.Lines[^1].Box.Y1 <= 1.5 * line.Box.Height
                && line.Box.Y0 - group.Lines[^1].Box.Y1 > -0.5 * line.Box.Height);
            if (home is null)
            {
                groups.Add(new PageRegion { Kind = LayoutRegionKind.Text, Box = line.Box, Lines = [line] });
            }
            else
            {
                home.Lines.Add(line);
                home.Box = home.Box.Union(line.Box);
            }
        }

        return groups;
    }

    /// <summary>
    /// Words on one baseline form a line: a word joins the line it overlaps by half the height of the lower of the two, the
    /// tallest words placed first. With <paramref name="splitAtGaps"/>, a gap wider than 2.5 line heights splits a line, as
    /// between columns.
    /// </summary>
    public static IReadOnlyList<TextLine> GroupIntoLines(IEnumerable<TextLine> words, bool splitAtGaps)
    {
        ArgumentNullException.ThrowIfNull(words);
        var lines = new List<(double Y0, double Y1, List<TextLine> Words)>();
        foreach (var word in words.OrderByDescending(word => word.Box.Height))
        {
            var index = lines.FindIndex(candidate => Math.Min(candidate.Y1, word.Box.Y1) - Math.Max(candidate.Y0, word.Box.Y0) >= 0.5 * Math.Min(candidate.Y1 - candidate.Y0, word.Box.Height));
            if (index < 0)
            {
                lines.Add((word.Box.Y0, word.Box.Y1, [word]));
            }
            else
            {
                lines[index].Words.Add(word);
            }
        }

        var result = new List<TextLine>();
        foreach (var line in lines.OrderBy(line => line.Y0))
        {
            var sorted = line.Words.OrderBy(word => word.Box.X0).ToList();
            var run = new List<TextLine> { sorted[0] };
            for (var i = 1; i < sorted.Count; i++)
            {
                if (splitAtGaps && sorted[i].Box.X0 - run[^1].Box.X1 > 2.5 * sorted[i].Box.Height)
                {
                    result.Add(Join(run));
                    run = [];
                }

                run.Add(sorted[i]);
            }

            result.Add(Join(run));
        }

        return result;
    }

    /// <summary>Joins words into one line: a space between them, none between characters of scripts written without spaces.</summary>
    public static TextLine Join(IReadOnlyList<TextLine> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var text = new StringBuilder(words[0].Text);
        for (var i = 1; i < words.Count; i++)
        {
            if (!(IsWide(text[^1]) && IsWide(words[i].Text[0])))
            {
                text.Append(' ');
            }

            text.Append(words[i].Text);
        }

        return new TextLine(Box.UnionOf(words.Select(word => word.Box)), text.ToString(), words.Max(word => word.FontSize), words.All(word => word.Bold));
    }

    /// <summary>True for a character of a script written without spaces between words.</summary>
    public static bool IsWide(char character) => character >= 0x2E80;
}
