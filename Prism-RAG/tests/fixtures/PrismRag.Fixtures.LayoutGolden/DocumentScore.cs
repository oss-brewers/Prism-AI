using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Fixtures.LayoutGolden;

/// <summary>The scores of a parsed document against the truth of its pages.</summary>
/// <param name="SuccessorPairs">Pairs of body regions that follow each other in the truth.</param>
/// <param name="SuccessorPairsKept">Of those, the pairs whose text also follows in the document, the first not split.</param>
/// <param name="Cells">The table cells, right, wrong and missed.</param>
public sealed record DocumentScore(int SuccessorPairs, int SuccessorPairsKept, Tally Cells)
{
    /// <summary>Reading-order accuracy: the share of successor pairs kept.</summary>
    public double ReadingOrder => SuccessorPairs == 0 ? 1 : SuccessorPairsKept / (double)SuccessorPairs;

    /// <summary>Two scores together.</summary>
    public static DocumentScore operator +(DocumentScore a, DocumentScore b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return new(a.SuccessorPairs + b.SuccessorPairs, a.SuccessorPairsKept + b.SuccessorPairsKept, a.Cells + b.Cells);
    }

    /// <summary>
    /// Scores a document whose pages are those of the truth, in order. Reading order is the measure of section 3 of the
    /// report of WP-0.9: every block is located among the truth regions of its page by overlap, which gives the sequence of
    /// truth regions with text the document reads through; a pair of such regions that are neighbours in the true order is
    /// kept when the second comes directly after the first and the first is not visited again. A caption travels with its
    /// figure or table and is left out, as are figures, which hold no text. Table cells are matched by row, column, spans and
    /// text.
    /// </summary>
    public static DocumentScore Score(IReadOnlyList<PageTruth> pages, ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(document);
        var pairs = 0;
        var kept = 0;
        var cells = new Tally();
        for (var page = 0; page < pages.Count; page++)
        {
            var truth = pages[page];
            var blocks = document.Blocks.Where(block => block.Position?.PageIndex == page).ToList();
            var expected = truth.Regions.Where(region => region.Order >= 0 && region.Lines.Count > 0 && region.Class != "caption").Select(region => region.Order).Order().ToList();
            var sequence = new List<int>();
            foreach (var block in blocks)
            {
                var box = block.Position!.Box;
                var region = truth.Regions
                    .Select(candidate => (candidate.Order, Overlap: Overlap(candidate.Box, box)))
                    .Where(candidate => candidate.Overlap > 0 && expected.Contains(candidate.Order))
                    .OrderByDescending(candidate => candidate.Overlap)
                    .Select(candidate => (int?)candidate.Order)
                    .FirstOrDefault();
                if (region is { } order && (sequence.Count == 0 || sequence[^1] != order))
                {
                    sequence.Add(order);
                }
            }

            for (var i = 0; i + 1 < expected.Count; i++)
            {
                pairs++;
                var at = sequence.IndexOf(expected[i]);
                if (at >= 0 && at + 1 < sequence.Count && sequence[at + 1] == expected[i + 1] && sequence.LastIndexOf(expected[i]) == at)
                {
                    kept++;
                }
            }

            cells += CellsOf(truth, blocks.OfType<TableBlock>().ToList());
        }

        return new DocumentScore(pairs, kept, cells);
    }

    private static double Overlap(Box truth, BoundingBox found)
    {
        var width = Math.Min(truth.X1, found.Right) - Math.Max(truth.X0, found.Left);
        var height = Math.Min(truth.Y1, found.Bottom) - Math.Max(truth.Y0, found.Top);
        return width <= 0 || height <= 0 ? 0 : width * height;
    }

    private static Tally CellsOf(PageTruth truth, List<TableBlock> tables)
    {
        var tally = new Tally();
        foreach (var table in truth.Regions.Where(region => region.Table is not null))
        {
            var expected = table.Table!.Cells;
            var match = tables
                .Select(block => (Block: block, Overlap: Overlap(table.Box, block.Position!.Box) / Math.Max(1, table.Box.Area)))
                .Where(item => item.Overlap >= 0.5)
                .OrderByDescending(item => item.Overlap)
                .FirstOrDefault().Block;
            if (match is null)
            {
                tally += new Tally(0, 0, expected.Count);
                continue;
            }

            tables.Remove(match);
            var right = expected.Count(cell => match.Cells.Any(candidate => candidate.Row == cell.Row && candidate.Column == cell.Column && candidate.RowSpan == cell.RowSpan && candidate.ColumnSpan == cell.ColumnSpan && Squeeze(candidate.Text) == Squeeze(cell.Text)));
            tally += new Tally(right, match.Cells.Count - right, expected.Count - right);
        }

        foreach (var extra in tables)
        {
            tally += new Tally(0, extra.Cells.Count, 0);
        }

        return tally;
    }

    private static string Squeeze(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(character => !char.IsWhiteSpace(character)));
}
