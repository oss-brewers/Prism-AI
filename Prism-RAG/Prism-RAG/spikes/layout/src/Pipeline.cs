using System.Diagnostics;
using LayoutSpike.Models;
using SkiaSharp;
using UglyToad.PdfPig;

namespace LayoutSpike;

/// <summary>The thresholds of design document 05, section 6.2, in one place.</summary>
public sealed record PipelineOptions
{
    public int Dpi { get; init; } = 200;

    public double RegionConfidence { get; init; } = 0.4;

    public double SuppressionIoU { get; init; } = 0.5;

    /// <summary>A page is digital when embedded text covers at least this share of the text regions found.</summary>
    public double DigitalCoverage { get; init; } = 0.7;

    /// <summary>A line belongs to the region that contains at least this share of its area.</summary>
    public double LineInRegion { get; init; } = 0.5;

    public bool MultiColumn { get; init; } = true;

    /// <summary>A word this many line heights beside a region, and level with it, still belongs to it.</summary>
    public double WordSnap { get; init; } = 1.5;

    /// <summary>A figure whose text lines cover at least this share of its area is not a figure.</summary>
    public double FigureTextShare { get; init; } = 0.25;

    /// <summary>Recognised lines below this confidence are dropped.</summary>
    public double LineConfidence { get; init; } = 0.5;
}

public sealed record OutLine(Box Box, string Text);

public sealed record OutCell(int Row, int Column, int RowSpan, int ColumnSpan, Box Box, bool Header, string Text);

public sealed record OutTable(int Rows, int Columns, List<OutCell> Cells);

public sealed class OutRegion
{
    public required string Class { get; set; }

    public required Box Box { get; set; }

    public double Score { get; init; }

    public List<OutLine> Lines { get; set; } = [];

    public OutTable? Table { get; set; }

    /// <summary>Text found inside a figure: axis labels, legends. It stays with the figure and is not body text.</summary>
    public List<OutLine> Inner { get; set; } = [];
}

public sealed class PageResult
{
    public required double Width { get; init; }

    public required double Height { get; init; }

    public required bool Scanned { get; init; }

    /// <summary>The body regions in reading order, then headers and footers.</summary>
    public required List<OutRegion> Regions { get; init; }

    public Dictionary<string, double> Milliseconds { get; } = new(StringComparer.Ordinal);

    public int PixelWidth { get; init; }

    public int PixelHeight { get; init; }
}

/// <summary>
/// The layout-aware pipeline for one page: steps 1 to 7, 9 (without attaching captions) and 14 of the design.
/// Steps 8 and 10 to 13 work on paragraphs or across pages and are not part of what this prototype measures.
/// </summary>
public sealed class Pipeline(Pack pack, PipelineOptions options)
{
    private static readonly HashSet<string> _furniture = new(StringComparer.Ordinal) { "header", "footer" };
    private static readonly HashSet<string> _textual = new(StringComparer.Ordinal) { "title", "text", "list", "caption", "header", "footer", "table", "reference" };

    public PageResult Process(byte[] pdf, int pageIndex, string language, IReadOnlyList<Box>? tablesGiven = null)
    {
        var timings = new Dictionary<string, double>(StringComparer.Ordinal);
        var clock = Stopwatch.StartNew();
        void Lap(string stage)
        {
            timings[stage] = timings.GetValueOrDefault(stage) + clock.Elapsed.TotalMilliseconds;
            clock.Restart();
        }

        // 1. Open: embedded words with their positions.
        double pageWidth, pageHeight;
        var words = new List<OutLine>();
        using (var document = PdfDocument.Open(pdf))
        {
            var page = document.GetPage(pageIndex + 1);
            pageWidth = page.Width;
            pageHeight = page.Height;
            foreach (var word in page.GetWords())
            {
                if (string.IsNullOrWhiteSpace(word.Text))
                {
                    continue;
                }

                // The glyph boxes of some fonts (compact-font outlines addressed by character id) come back
                // with no height. The baseline and the point size are dependable, so the box is built from them.
                double left = double.MaxValue, right = double.MinValue, baseline = 0, size = 0;
                foreach (var letter in word.Letters)
                {
                    left = Math.Min(left, Math.Min(letter.StartBaseLine.X, letter.EndBaseLine.X));
                    right = Math.Max(right, Math.Max(letter.StartBaseLine.X, letter.EndBaseLine.X));
                    baseline += letter.StartBaseLine.Y;
                    size = Math.Max(size, letter.PointSize);
                }

                baseline /= word.Letters.Count;
                var top = pageHeight - baseline - (0.78 * size);
                var bottom = pageHeight - baseline + (0.24 * size);
                words.Add(new OutLine(new Box(left, top, Math.Max(right, left + 0.1), bottom), Radicals.ToIdeographs(word.Text)));
            }
        }

        Lap("embedded-text");

        // 2. Render.
        using var bitmap = Imaging.Normalise(PdfRenderer.Render(pdf, pageIndex, options.Dpi));
        var scale = bitmap.Width / pageWidth;
        Lap("render");

        // 3. Layout detection, threshold, suppression.
        using var flattened = pack.Manifest.Layout.FlattenPaper ? Imaging.Flatten(bitmap) : null;
        var regions = Suppress(pack.Layout.Detect(flattened ?? bitmap, 0.2)
            .Select(detection => (Mapped: pack.Manifest.Layout.ClassMap.GetValueOrDefault(detection.Class), detection))
            .Where(item => item.Mapped is not null && item.detection.Score >= options.RegionConfidence)
            .Select(item => new OutRegion { Class = item.Mapped!, Box = item.detection.Box.Scale(1 / scale).Clamp(pageWidth, pageHeight), Score = item.detection.Score })
            .ToList());
        if (tablesGiven is not null)
        {
            // The table regions are given: the structure model is measured on its own.
            regions.RemoveAll(region => region.Class == "table" || tablesGiven.Any(table => region.Box.CoveredBy(table) > 0.5));
            regions.AddRange(tablesGiven.Select(table => new OutRegion { Class = "table", Box = table, Score = 1 }));
        }

        regions = MergeLists(regions);
        Lap("layout");

        // 1 (continued). Digital or scanned.
        var textRegions = regions.Where(region => _textual.Contains(region.Class)).ToList();
        var textArea = textRegions.Sum(region => region.Box.Area);
        var coveredArea = textRegions.Where(region => words.Any(word => region.Box.Contains(word.Box.CentreX, word.Box.CentreY))).Sum(region => region.Box.Area);
        var scanned = words.Count == 0 || (textArea > 0 && coveredArea / textArea < options.DigitalCoverage);

        // 4 and 5. Text lines and their regions.
        List<OutLine> loose;
        if (scanned)
        {
            var detected = pack.Detector.Detect(bitmap);
            Lap("text-detection");
            var crops = detected.Select(line => line.Cut(bitmap)).ToList();
            var recognised = pack.Recogniser(language).Recognise(crops);
            foreach (var crop in crops)
            {
                crop.Dispose();
            }

            var lines = new List<OutLine>();
            for (var i = 0; i < detected.Count; i++)
            {
                var text = recognised[i].Text.Trim();
                if (text.Length > 0 && recognised[i].Confidence >= options.LineConfidence)
                {
                    lines.Add(new OutLine(detected[i].Bounds.Scale(1 / scale), text));
                }
            }

            Lap("text-recognition");
            loose = [];
            foreach (var line in lines)
            {
                var home = regions.Select(region => (region, Share: line.Box.CoveredBy(region.Box))).Where(item => item.Share >= options.LineInRegion).OrderByDescending(item => item.Share).ThenBy(item => item.region.Box.Area).FirstOrDefault().region;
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
        }
        else
        {
            var perRegion = regions.ToDictionary(region => region, _ => new List<OutLine>());
            var unplaced = new List<OutLine>();
            foreach (var word in words)
            {
                var home = regions.Where(region => region.Box.Contains(word.Box.CentreX, word.Box.CentreY)).OrderBy(region => region.Box.Area).FirstOrDefault();

                // A region's box sometimes ends a little short of its text. A word that is level with a
                // region and within a line height and a half of its side belongs to it all the same.
                home ??= regions
                    .Where(region => region.Class != "figure" && region.Class != "table" && word.Box.CentreY > region.Box.Y0 && word.Box.CentreY < region.Box.Y1)
                    .Select(region => (region, Gap: Math.Max(region.Box.X0 - word.Box.X1, word.Box.X0 - region.Box.X1)))
                    .Where(item => item.Gap <= options.WordSnap * word.Box.Height)
                    .OrderBy(item => item.Gap)
                    .FirstOrDefault().region;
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
                // The words of a table are kept apart: they go into cells, not lines.
                region.Lines = region.Class == "table" ? members : GroupIntoLines(members, splitAtGaps: false);
            }

            loose = GroupIntoLines(unplaced, splitAtGaps: true);
            Lap("lines");
        }

        // Text inside a figure belongs to the figure: axis labels, legends. It is kept with it and is not
        // part of the body text. But a "figure" that is full of text is a mistake of the layout model, and
        // its text must not be lost: the region is dropped and its lines find their way as loose lines do.
        foreach (var figure in regions.Where(region => region.Class == "figure").ToList())
        {
            var covered = figure.Lines.Sum(line => line.Box.IntersectionArea(figure.Box));
            if (figure.Box.Area > 0 && covered / figure.Box.Area >= options.FigureTextShare)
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

        // 5 (continued). Lines without a region form paragraphs by nearness.
        regions.AddRange(ParagraphsOf(loose));

        // 6. Tables.
        foreach (var region in regions.Where(region => region.Class == "table"))
        {
            var cut = region.Box.Inflate(pack.Table.Padding).Clamp(pageWidth, pageHeight);
            using var crop = Imaging.Crop(bitmap, cut.Scale(scale));
            var structure = pack.Table.Recognise(crop);
            if (structure is null)
            {
                // Without a structure the region degrades to row-wise text.
                region.Lines = GroupIntoLines(region.Lines, splitAtGaps: false);
                continue;
            }

            var cropScale = crop.Width / cut.Width;
            var cells = structure.Cells.Select(cell => (Cell: cell, Box: cell.Box.Scale(1 / cropScale).Offset(cut.X0, cut.Y0), Tokens: new List<OutLine>())).ToList();
            foreach (var token in region.Lines)
            {
                var target = pack.Table.CellBoxesAreGridAreas
                    ? cells.Where(cell => cell.Box.Contains(token.Box.CentreX, token.Box.CentreY)).OrderBy(cell => cell.Box.Area).FirstOrDefault()
                    : cells.Where(cell => cell.Box.IntersectionArea(token.Box) > 0).OrderByDescending(cell => cell.Box.IntersectionArea(token.Box)).FirstOrDefault();
                if (target.Tokens is null)
                {
                    // No cell holds the token: the nearest one takes it.
                    target = cells.OrderBy(cell => Math.Pow(cell.Box.CentreX - token.Box.CentreX, 2) + Math.Pow(cell.Box.CentreY - token.Box.CentreY, 2)).First();
                }

                target.Tokens.Add(token);
            }

            var outCells = cells
                .Select(cell => new OutCell(cell.Cell.Row, cell.Cell.Column, cell.Cell.RowSpan, cell.Cell.ColumnSpan, cell.Box, cell.Cell.Header, string.Join(" ", GroupIntoLines(cell.Tokens, splitAtGaps: false).Select(line => line.Text))))
                .OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).ToList();
            region.Table = new OutTable(structure.Rows, structure.Columns, outCells);
            region.Lines = cells.Where(cell => cell.Tokens.Count > 0).OrderBy(cell => cell.Cell.Row).ThenBy(cell => cell.Cell.Column)
                .Select(cell => new OutLine(Box.UnionOf(cell.Tokens.Select(token => token.Box)), string.Join(" ", GroupIntoLines(cell.Tokens, splitAtGaps: false).Select(line => line.Text)))).ToList();
        }

        Lap("tables");

        // 7. Reading order.
        var body = regions.Where(region => !_furniture.Contains(region.Class)).ToList();
        var ordered = options.MultiColumn ? ReadingOrder.Columns(body) : [.. body.OrderBy(region => region.Box.Y0).ThenBy(region => region.Box.X0)];
        ordered.AddRange(regions.Where(region => _furniture.Contains(region.Class)).OrderBy(region => region.Box.Y0));
        Lap("order");

        var result = new PageResult { Width = pageWidth, Height = pageHeight, Scanned = scanned, Regions = ordered, PixelWidth = bitmap.Width, PixelHeight = bitmap.Height };
        foreach (var (stage, value) in timings)
        {
            result.Milliseconds[stage] = value;
        }

        return result;
    }

    /// <summary>
    /// Step 3: of two regions that overlap by more than the limit, one stays. The better score wins, but a
    /// class that says more than "text" has a small advantage.
    /// </summary>
    private List<OutRegion> Suppress(List<OutRegion> candidates)
    {
        var kept = new List<OutRegion>();
        foreach (var candidate in candidates.OrderByDescending(region => region.Score + (region.Class == "text" ? 0 : 0.05)))
        {
            if (kept.All(other => other.Box.IoU(candidate.Box) < options.SuppressionIoU && candidate.Box.CoveredBy(other.Box) < 0.9))
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    /// <summary>A model that marks every item of a list on its own gives one list region per run of items.</summary>
    public static List<OutRegion> MergeLists(List<OutRegion> regions)
    {
        var items = regions.Where(region => region.Class == "list").OrderBy(region => region.Box.Y0).ToList();
        var result = regions.Where(region => region.Class != "list").ToList();
        OutRegion? current = null;
        foreach (var item in items)
        {
            var overlap = current is null ? 0 : Math.Min(current.Box.X1, item.Box.X1) - Math.Max(current.Box.X0, item.Box.X0);
            if (current is not null && item.Box.Y0 - current.Box.Y1 <= 14 && overlap >= 0.5 * Math.Min(current.Box.Width, item.Box.Width))
            {
                current.Box = current.Box.Union(item.Box);
            }
            else
            {
                current = new OutRegion { Class = "list", Box = item.Box, Score = item.Score };
                result.Add(current);
            }
        }

        return result;
    }

    /// <summary>Step 4 for digital text: words on the same baseline form a line.</summary>
    private static List<OutLine> GroupIntoLines(List<OutLine> words, bool splitAtGaps)
    {
        // Tall words first: a line is as high as its tallest word, and a dash or a full stop lies within it.
        var lines = new List<(double Y0, double Y1, List<OutLine> Words)>();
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

        lines = [.. lines.OrderBy(line => line.Y0)];

        var result = new List<OutLine>();
        foreach (var line in lines)
        {
            var sorted = line.Words.OrderBy(word => word.Box.X0).ToList();
            var run = new List<OutLine> { sorted[0] };
            for (var i = 1; i < sorted.Count; i++)
            {
                // Words with no region that are far apart lie in different columns.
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

    private static OutLine Join(List<OutLine> words)
    {
        var text = new System.Text.StringBuilder(words[0].Text);
        for (var i = 1; i < words.Count; i++)
        {
            // Scripts that are written without spaces are joined without them.
            if (!(IsWide(text[^1]) && IsWide(words[i].Text[0])))
            {
                text.Append(' ');
            }

            text.Append(words[i].Text);
        }

        return new OutLine(Box.UnionOf(words.Select(word => word.Box)), text.ToString());
    }

    private static bool IsWide(char character) => character >= 0x2E80;

    private static List<OutRegion> ParagraphsOf(List<OutLine> lines)
    {
        var groups = new List<OutRegion>();
        foreach (var line in lines.OrderBy(line => line.Box.Y0))
        {
            var home = groups.LastOrDefault(group =>
                Math.Min(group.Box.X1, line.Box.X1) - Math.Max(group.Box.X0, line.Box.X0) > 0
                && line.Box.Y0 - group.Lines[^1].Box.Y1 <= 1.5 * line.Box.Height
                && line.Box.Y0 - group.Lines[^1].Box.Y1 > -0.5 * line.Box.Height);
            if (home is null)
            {
                groups.Add(new OutRegion { Class = "text", Box = line.Box, Score = 0, Lines = [line] });
            }
            else
            {
                home.Lines.Add(line);
                home.Box = home.Box.Union(line.Box);
            }
        }

        return groups;
    }
}

/// <summary>
/// Step 7. The order is the one that respects two rules for every pair of regions:
/// a region comes before a region below it when the two share width; and a region comes before a region
/// to its right unless a region between the two in height lies across both, which is what a full-width
/// region does to the columns above and below it. Among the regions that may come next, the topmost does.
/// </summary>
public static class ReadingOrder
{
    public static List<OutRegion> Columns(List<OutRegion> regions)
    {
        var count = regions.Count;
        if (count <= 1)
        {
            return [.. regions];
        }

        static bool ShareWidth(Box a, Box b) => Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0) > 0.1 * Math.Min(a.Width, b.Width);

        var before = new bool[count, count];
        for (var i = 0; i < count; i++)
        {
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
                    before[i, j] = a.CentreY < b.CentreY;
                }
                else if (a.CentreX < b.CentreX && StandInColumns(regions, i, j))
                {
                    var low = Math.Min(a.CentreY, b.CentreY);
                    var high = Math.Max(a.CentreY, b.CentreY);
                    var parted = false;
                    for (var k = 0; k < count && !parted; k++)
                    {
                        var c = regions[k].Box;
                        parted = k != i && k != j && c.CentreY > low && c.CentreY < high && ShareWidth(c, a) && ShareWidth(c, b);
                    }

                    before[i, j] = !parted;
                }
            }
        }

        // Left before right holds for columns only. Two regions stand in columns when something in the
        // column of the first is level with something in the column of the second. Without this a short
        // heading at the left margin would come before a centred title above it.
        static bool StandInColumns(List<OutRegion> all, int left, int right)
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

                    if (first.Box.CentreX < second.Box.CentreX && !ShareWidth(first.Box, second.Box)
                        && Math.Min(first.Box.Y1, second.Box.Y1) - Math.Max(first.Box.Y0, second.Box.Y0) > 2)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        var ordered = new List<OutRegion>(count);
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

                var free = true;
                for (var i = 0; i < count && free; i++)
                {
                    free = done[i] || !before[i, j];
                }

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
}