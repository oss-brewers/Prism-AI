using System.Globalization;
using System.Text.RegularExpressions;

namespace PrismRag.Plugins.Parsing.Pdf.Layout;

/// <summary>Step 10: paragraphs and tables that continue from one page to the next.</summary>
internal static partial class CrossPageMerger
{
    private const string Terminal = ".!?。！？:;\"'»”)";

    /// <summary>
    /// The items of the document with continuations merged: a paragraph that ends without terminal punctuation, last of its
    /// page, joins the first paragraph of the next page when that starts in lower case or the first ends in a hyphen; a table
    /// last of its page joins a table first of the next page with the same number of columns and no header rows of its own.
    /// </summary>
    public static IReadOnlyList<LayoutItem> Merge(IReadOnlyList<PageItems> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        List<LayoutItem> result = [];
        for (var p = 0; p < pages.Count; p++)
        {
            var items = pages[p].Items;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var at = result.FindLastIndex(IsBody);
                var previous = at >= 0 ? result[at] : null;
                if (i == FirstBody(items) && previous is not null && previous.PageIndex == pages[p].PageIndex - 1 && IsLastBody(pages, p - 1, previous))
                {
                    if (previous.Kind == ItemKind.Paragraph && item.Kind == ItemKind.Paragraph && Continues(previous.Text, item.Text))
                    {
                        result[at] = previous with
                        {
                            Text = previous.Text.EndsWith('-', StringComparison.Ordinal) ? previous.Text[..^1] + item.Text : previous.Text + " " + item.Text,
                            Continuations = [.. previous.Continuations, (item.PageIndex, item.Box)],
                        };
                        continue;
                    }

                    if (previous.Kind == ItemKind.Table && item.Kind == ItemKind.Table && Columns(previous) == Columns(item) && !item.Cells.Any(cell => cell.IsHeader))
                    {
                        var offset = previous.Cells.Count == 0 ? 0 : previous.Cells.Max(cell => cell.Row + cell.RowSpan);
                        result[at] = previous with
                        {
                            Cells = [.. previous.Cells, .. item.Cells.Select(cell => cell with { Row = cell.Row + offset })],
                            Continuations = [.. previous.Continuations, (item.PageIndex, item.Box)],
                        };
                        continue;
                    }
                }

                result.Add(item);
            }
        }

        return result;
    }

    /// <summary>True when a paragraph ending in the first text runs on into the second.</summary>
    public static bool Continues(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        var end = first.TrimEnd();
        var start = second.TrimStart();
        if (end.Length == 0 || start.Length == 0 || Terminal.Contains(end[^1], StringComparison.Ordinal))
        {
            return false;
        }

        return end[^1] == '-' || char.IsLower(start[0]);
    }

    private static int Columns(LayoutItem table) => table.Cells.Count == 0 ? 0 : table.Cells.Max(cell => cell.Column + cell.ColumnSpan);

    private static bool IsBody(LayoutItem item) => item.Kind is not (ItemKind.Header or ItemKind.Footer);

    private static int FirstBody(IReadOnlyList<LayoutItem> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (IsBody(items[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsLastBody(IReadOnlyList<PageItems> pages, int page, LayoutItem item) =>
        page >= 0 && pages[page].Items.LastOrDefault(IsBody) is { } last && (ReferenceEquals(last, item) || (last.Kind == item.Kind && last.Box == item.Box));
}

/// <summary>Step 11: running headers and footers.</summary>
internal static partial class HeaderFooterRemover
{
    /// <summary>
    /// The items without running headers and footers: those the layout model classed as such, and any text that recurs at
    /// the same place (its top rounded to 10 points, in the top or bottom tenth of the page) on the recurrence share of the
    /// pages or more, digits ignored so that page numbers match. With removal off, nothing is removed.
    /// </summary>
    public static IReadOnlyList<PageItems> Remove(IReadOnlyList<PageItems> pages, double share, bool remove)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (!remove)
        {
            return pages;
        }

        string Key(LayoutItem item, PageItems page)
        {
            var place = item.Box.Y0 < page.Height * 0.1 ? "top" : item.Box.Y1 > page.Height * 0.9 ? "bottom" : null;
            return place is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{place}|{Math.Round(item.Box.Y0 / 10)}|{Digits().Replace(item.Text.Trim(), "#")}");
        }

        var counts = pages.SelectMany(page => page.Items.Select(item => Key(item, page)).Where(key => key.Length > 0).Distinct()).GroupBy(key => key).ToDictionary(group => group.Key, group => group.Count());
        var needed = Math.Max(2, (int)Math.Ceiling(share * pages.Count));
        return [.. pages.Select(page => page with
        {
            Items = [.. page.Items.Where(item => item.Kind is not (ItemKind.Header or ItemKind.Footer) && !(counts.TryGetValue(Key(item, page), out var count) && count >= needed))],
        })];
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}

/// <summary>Step 12: a table of contents at the start of the document.</summary>
internal static partial class ContentsPageRemover
{
    /// <summary>
    /// The pages without leading contents pages: from the first page on, a page goes while the contents share of its text
    /// lines or more look like contents entries (text, a leader of dots or spaces, a page number at the end); the first page
    /// that does not ends the run. With removal off, nothing goes.
    /// </summary>
    public static IReadOnlyList<PageItems> Remove(IReadOnlyList<PageItems> pages, double share, bool remove)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (!remove)
        {
            return pages;
        }

        var skip = 0;
        while (skip < pages.Count && IsContents(pages[skip], share))
        {
            skip++;
        }

        return [.. pages.Skip(skip)];
    }

    /// <summary>True when the page reads as a table of contents.</summary>
    public static bool IsContents(PageItems page, double share)
    {
        ArgumentNullException.ThrowIfNull(page);
        List<string> lines = page.Lines.Count > 0
            ? [.. page.Lines.Select(line => line.Trim()).Where(line => line.Length > 0)]
            : [.. page.Items.Where(item => item.Kind is not (ItemKind.Header or ItemKind.Footer)).Select(item => item.Text.Trim())];
        return lines.Count >= 3 && lines.Count(line => Entry().IsMatch(line)) >= share * lines.Count;
    }

    [GeneratedRegex(@"^\S.*?(\.{2,}|…+|\s{2,}|\s\.\s|\s)\s*\d{1,4}$")]
    private static partial Regex Entry();
}

/// <summary>Step 13: the levels of headings.</summary>
internal static partial class HeadingLevelAssigner
{
    /// <summary>
    /// The items with every heading given a level: the level of the outline entry with the same text when the PDF has an
    /// outline; else the depth of its numbering (<c>1</c>, <c>1.2</c>, <c>1.2.3</c>); else its font size's rank among the
    /// headings' sizes, the largest 1. Levels are 1 to 6.
    /// </summary>
    public static IReadOnlyList<LayoutItem> Assign(IReadOnlyList<LayoutItem> items, IReadOnlyList<(int Level, string Title)> outline)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(outline);
        var byTitle = outline.GroupBy(entry => Normalise(entry.Title), StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Level, StringComparer.Ordinal);
        var sizes = items.Where(item => item.Kind == ItemKind.Heading && item.FontSize > 0).Select(item => Math.Round(item.FontSize, 1)).Distinct().OrderDescending().ToList();
        return [.. items.Select(item => item.Kind != ItemKind.Heading ? item : item with { Level = Math.Clamp(LevelOf(item, byTitle, sizes), 1, 6) })];
    }

    private static int LevelOf(LayoutItem item, Dictionary<string, int> outline, List<double> sizes)
    {
        if (outline.TryGetValue(Normalise(item.Text), out var level))
        {
            return level;
        }

        var numbering = Numbering().Match(item.Text.Trim());
        if (numbering.Success)
        {
            return numbering.Groups[1].Value.Split('.', StringSplitOptions.RemoveEmptyEntries).Length;
        }

        return item.FontSize > 0 ? sizes.IndexOf(Math.Round(item.FontSize, 1)) + 1 : 1;
    }

    private static string Normalise(string text) => Spaces().Replace(text.Trim(), " ").ToUpperInvariant();

    [GeneratedRegex(@"^(\d+(?:\.\d+)*)\.?\s+\S")]
    private static partial Regex Numbering();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
