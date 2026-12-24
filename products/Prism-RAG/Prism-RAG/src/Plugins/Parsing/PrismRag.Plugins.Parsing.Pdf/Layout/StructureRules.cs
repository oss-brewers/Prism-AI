using System.Globalization;
using System.Net;
using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Parsing.Pdf.Layout;

/// <summary>
/// Step 7: the reading order of a page's regions. With multi-column ordering on, the order is the one that keeps two rules
/// for every pair (finding 4 of WP-0.9): a region comes before one below it when the two share width; and a region comes
/// before one to its right, when the two stand in columns, unless a region between them in height lies across both, as a
/// full-width region does to the columns above and below it. Among the regions the rules allow next, the topmost goes. With
/// it off, regions go top to bottom, left to right.
/// </summary>
internal static class ReadingOrderResolver
{
    /// <summary>The regions in reading order.</summary>
    public static IReadOnlyList<PageRegion> Order(IReadOnlyList<PageRegion> regions, bool multiColumn)
    {
        ArgumentNullException.ThrowIfNull(regions);
        if (!multiColumn || regions.Count <= 1)
        {
            return [.. regions.OrderBy(region => region.Box.Y0).ThenBy(region => region.Box.X0)];
        }

        var count = regions.Count;
        var before = new bool[count][];
        for (var i = 0; i < count; i++)
        {
            before[i] = new bool[count];
            for (var j = 0; j < count; j++)
            {
                if (i == j)
                {
                    continue;
                }

                var a = regions[i].Box;
                var b = regions[j].Box;
                if (ShareWidth(a, b))
                {
                    before[i][j] = a.CentreY < b.CentreY;
                }
                else if (a.CentreX < b.CentreX && StandInColumns(regions, i, j))
                {
                    var low = Math.Min(a.CentreY, b.CentreY);
                    var high = Math.Max(a.CentreY, b.CentreY);
                    before[i][j] = !Enumerable.Range(0, count).Any(k => k != i && k != j && regions[k].Box.CentreY > low && regions[k].Box.CentreY < high && ShareWidth(regions[k].Box, a) && ShareWidth(regions[k].Box, b));
                }
            }
        }

        var ordered = new List<PageRegion>(count);
        var done = new bool[count];
        for (var placed = 0; placed < count; placed++)
        {
            var next = -1;
            var fallback = -1;
            for (var j = 0; j < count; j++)
            {
                if (done[j])
                {
                    continue;
                }

                if (fallback < 0 || regions[j].Box.Y0 < regions[fallback].Box.Y0)
                {
                    fallback = j;
                }

                var free = Enumerable.Range(0, count).All(i => done[i] || !before[i][j]);
                if (free && (next < 0 || regions[j].Box.Y0 < regions[next].Box.Y0))
                {
                    next = j;
                }
            }

            // Overlapping boxes can make the rules contradict each other; then the topmost goes next.
            next = next < 0 ? fallback : next;
            done[next] = true;
            ordered.Add(regions[next]);
        }

        return ordered;
    }

    private static bool ShareWidth(Box a, Box b) => a.HorizontalOverlap(b) > 0.1 * Math.Min(a.Width, b.Width);

    // Left before right holds for columns only: two regions stand in columns when something in the column of the first is
    // level with something in the column of the second. Without this, a short heading at the left margin would come before a
    // centred title above it.
    private static bool StandInColumns(IReadOnlyList<PageRegion> all, int left, int right)
    {
        var a = all[left].Box;
        var b = all[right].Box;
        foreach (var first in all)
        {
            if (!ReferenceEquals(first, all[left]) && !(ShareWidth(first.Box, a) && !ShareWidth(first.Box, b)))
            {
                continue;
            }

            foreach (var second in all)
            {
                if (!ReferenceEquals(second, all[right]) && !(ShareWidth(second.Box, b) && !ShareWidth(second.Box, a)))
                {
                    continue;
                }

                if (first.Box.CentreX < second.Box.CentreX && !ShareWidth(first.Box, second.Box) && first.Box.VerticalOverlap(second.Box) > 2)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Step 8: the lines of a text region into paragraphs.</summary>
internal static class ParagraphMerger
{
    /// <summary>
    /// Consecutive lines merge while the gap between them is at most the paragraph gap times the line height, the next line
    /// is not indented by more than the indent times its font size against the region's left edge, and the font size stays
    /// within the allowed change; a line broken after a hyphen is joined to the next without the hyphen.
    /// </summary>
    public static IReadOnlyList<TextLine> Paragraphs(IReadOnlyList<TextLine> lines, PdfLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(options);
        if (lines.Count == 0)
        {
            return [];
        }

        var left = lines.Min(line => line.Box.X0);
        var paragraphs = new List<List<TextLine>>();
        List<TextLine>? current = null;
        foreach (var line in lines)
        {
            var previous = current?[^1];
            var height = Math.Max(line.Box.Height, 1);
            var size = line.FontSize > 0 ? line.FontSize : height;
            var starts = previous is null
                || line.Box.Y0 - previous.Box.Y1 > options.ParagraphGap * height
                || line.Box.X0 - left > options.Indent * size && line.Box.X0 - previous.Box.X0 > options.Indent * size
                || (previous.FontSize > 0 && line.FontSize > 0 && Math.Abs(line.FontSize - previous.FontSize) > options.FontSizeChange * previous.FontSize);
            if (starts)
            {
                current = [line];
                paragraphs.Add(current);
            }
            else
            {
                current!.Add(line);
            }
        }

        return [.. paragraphs.Select(Join)];
    }

    private static TextLine Join(List<TextLine> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            var piece = line.Text.Trim();
            if (text.Length > 0)
            {
                if (text[^1] == '-' && text.Length > 1 && char.IsLetter(text[^2]) && piece.Length > 0 && char.IsLower(piece[0]))
                {
                    text.Length--;
                }
                else if (!(RegionAssigner.IsWide(text[^1]) && piece.Length > 0 && RegionAssigner.IsWide(piece[0])))
                {
                    text.Append(' ');
                }
            }

            text.Append(piece);
        }

        return new TextLine(Box.UnionOf(lines.Select(line => line.Box)), text.ToString(), lines.Max(line => line.FontSize), lines.All(line => line.Bold));
    }
}

/// <summary>Step 6: a table's words into its cells, as an HTML table and a cell list.</summary>
internal static class TableAssembler
{
    /// <summary>
    /// The cells of a table with the words placed in them (a word goes to the cell that holds its centre, else to the
    /// nearest), every cell kept, empty ones too; and the table as HTML with its spans and header rows. Without cells the
    /// table is null, and the region is read as rows of text instead.
    /// </summary>
    public static (IReadOnlyList<TableCell> Cells, string Html)? Assemble(PageRegion table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var boxed = table.Cells.Where(cell => cell.Box is not null).ToList();
        if (boxed.Count == 0)
        {
            return null;
        }

        var texts = boxed.Select(_ => new List<TextLine>()).ToList();
        foreach (var word in table.Lines)
        {
            var target = -1;
            for (var index = 0; index < boxed.Count; index++)
            {
                var box = Box.Of(boxed[index].Box!.Value);
                if (box.Contains(word.Box.CentreX, word.Box.CentreY) && (target < 0 || box.Area < Box.Of(boxed[target].Box!.Value).Area))
                {
                    target = index;
                }
            }

            if (target < 0)
            {
                target = Enumerable.Range(0, boxed.Count).OrderBy(index => Distance(Box.Of(boxed[index].Box!.Value), word.Box)).First();
            }

            texts[target].Add(word);
        }

        var cells = boxed.Select((cell, index) => cell with
        {
            // A cell recognised with its text, from an image, keeps it when no embedded word falls in it.
            Text = texts[index].Count == 0 ? cell.Text : string.Join(' ', RegionAssigner.GroupIntoLines(texts[index], splitAtGaps: false).Select(line => line.Text)),
        }).OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).ToList();
        return (cells, Html(cells));
    }

    /// <summary>The cells as an HTML table: header rows in <c>thead</c>, spans as attributes, text encoded.</summary>
    public static string Html(IReadOnlyList<TableCell> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var html = new StringBuilder("<table>");
        var rows = cells.GroupBy(cell => cell.Row).OrderBy(group => group.Key).ToList();
        var header = rows.TakeWhile(row => row.All(cell => cell.IsHeader)).ToList();
        void Rows(IEnumerable<IGrouping<int, TableCell>> group, string cellTag)
        {
            foreach (var row in group)
            {
                html.Append("<tr>");
                foreach (var cell in row.OrderBy(cell => cell.Column))
                {
                    html.Append('<').Append(cellTag);
                    if (cell.RowSpan > 1)
                    {
                        html.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
                    }

                    if (cell.ColumnSpan > 1)
                    {
                        html.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
                    }

                    html.Append('>').Append(WebUtility.HtmlEncode(cell.Text)).Append("</").Append(cellTag).Append('>');
                }

                html.Append("</tr>");
            }
        }

        if (header.Count > 0)
        {
            html.Append("<thead>");
            Rows(header, "th");
            html.Append("</thead>");
        }

        html.Append("<tbody>");
        Rows(rows.Skip(header.Count), "td");
        html.Append("</tbody></table>");
        return html.ToString();
    }

    private static double Distance(Box a, Box b) => Math.Pow(a.CentreX - b.CentreX, 2) + Math.Pow(a.CentreY - b.CentreY, 2);
}

/// <summary>Step 9: captions to their figures and tables.</summary>
internal static class CaptionLinker
{
    /// <summary>
    /// Links each caption to the nearest figure or table it lies within the caption distance of, measured in caption heights
    /// from the nearer edge; a caption below a figure and above a table is preferred, as captions are set. A figure or table
    /// takes one caption. Answers, for each caption, the index of the item it was linked to.
    /// </summary>
    public static IReadOnlyDictionary<int, int> Link(IReadOnlyList<LayoutItem> items, double distance)
    {
        ArgumentNullException.ThrowIfNull(items);
        var links = new Dictionary<int, int>();
        var taken = new HashSet<int>();
        for (var c = 0; c < items.Count; c++)
        {
            var caption = items[c];
            if (caption.Kind != ItemKind.Caption)
            {
                continue;
            }

            var reach = distance * Math.Max(caption.Box.Height, 1);
            var best = -1;
            var bestScore = double.MaxValue;
            for (var t = 0; t < items.Count; t++)
            {
                var target = items[t];
                if (target.Kind is not (ItemKind.Figure or ItemKind.Table) || target.PageIndex != caption.PageIndex || taken.Contains(t) || target.Box.HorizontalOverlap(caption.Box) <= 0)
                {
                    continue;
                }

                var below = caption.Box.Y0 - target.Box.Y1;
                var above = target.Box.Y0 - caption.Box.Y1;
                var gap = Math.Max(below, above);
                if (gap > reach || gap < -caption.Box.Height)
                {
                    continue;
                }

                // The usual side counts as nearer by a caption height.
                var preferred = target.Kind == ItemKind.Figure ? below >= above : above >= below;
                var score = gap - (preferred ? caption.Box.Height : 0);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = t;
                }
            }

            if (best >= 0)
            {
                links[c] = best;
                taken.Add(best);
            }
        }

        return links;
    }
}
