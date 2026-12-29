using System.Globalization;
using SkiaSharp;

// The page set is drawn from seeded random numbers so that every run draws the same pages; nothing here is a secret.
#pragma warning disable CA5394

namespace PrismRag.Fixtures.LayoutGolden;

/// <summary>An axis-aligned box in page points, with the origin at the top left.</summary>
public readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public double Width => Math.Max(0, X1 - X0);

    public double Height => Math.Max(0, Y1 - Y0);

    public double Area => Width * Height;

    public static Box FromSize(double x, double y, double width, double height) => new(x, y, x + width, y + height);

    public Box Union(Box other) => new(Math.Min(X0, other.X0), Math.Min(Y0, other.Y0), Math.Max(X1, other.X1), Math.Max(Y1, other.Y1));

    public Box Inflate(double by) => new(X0 - by, Y0 - by, X1 + by, Y1 + by);

    public double IntersectionArea(Box other)
    {
        var width = Math.Min(X1, other.X1) - Math.Max(X0, other.X0);
        var height = Math.Min(Y1, other.Y1) - Math.Max(Y0, other.Y0);
        return width <= 0 || height <= 0 ? 0 : width * height;
    }

    public double IoU(Box other)
    {
        var intersection = IntersectionArea(other);
        var union = Area + other.Area - intersection;
        return union <= 0 ? 0 : intersection / union;
    }

    public static Box UnionOf(IEnumerable<Box> boxes)
    {
        Box? result = null;
        foreach (var box in boxes)
        {
            result = result is null ? box : result.Value.Union(box);
        }

        return result ?? default;
    }

    /// <summary>The bounding box of this box after a turn by the degrees about a centre.</summary>
    public Box Rotate(double degrees, double centreX, double centreY)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        Span<(double X, double Y)> corners = [(X0, Y0), (X1, Y0), (X1, Y1), (X0, Y1)];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in corners)
        {
            var dx = x - centreX;
            var dy = y - centreY;
            var rx = centreX + (dx * cos) - (dy * sin);
            var ry = centreY + (dx * sin) + (dy * cos);
            minX = Math.Min(minX, rx);
            minY = Math.Min(minY, ry);
            maxX = Math.Max(maxX, rx);
            maxY = Math.Max(maxY, ry);
        }

        return new Box(minX, minY, maxX, maxY);
    }
}

/// <summary>A line of text on a generated page.</summary>
public sealed record LineTruth(Box Box, string Text);

/// <summary>A cell of a generated table.</summary>
public sealed record CellTruth(int Row, int Column, int RowSpan, int ColumnSpan, Box Box, string Text);

/// <summary>A generated table.</summary>
public sealed record TableTruth(int Rows, int Columns, int HeaderRows, bool Bordered, IReadOnlyList<CellTruth> Cells);

/// <summary>A region of a generated page: its class, its box, its place in reading order (−1 for headers and footers), its lines.</summary>
public sealed record RegionTruth(string Class, Box Box, int Order)
{
    public IReadOnlyList<LineTruth> Lines { get; init; } = [];

    public TableTruth? Table { get; init; }
}

/// <summary>What is known about a generated page.</summary>
public sealed record PageTruth(string Id, string Category, string Language, bool Scanned, double Width, double Height, IReadOnlyList<RegionTruth> Regions);

/// <summary>A generated page: its truth and its image at the resolution of the set.</summary>
public sealed record GoldenPage(PageTruth Truth, ReadOnlyMemory<byte> Image, string MediaType, int PixelWidth, int PixelHeight, int Dpi)
{
    /// <summary>How a digital page was drawn, so that it can be drawn again onto a PDF page; null for a scan.</summary>
    public PageRecipe? Recipe { get; init; }
}

/// <summary>How a digital page is drawn: its kind, its place in its kind, its number in the set and its language, or the points of a slide.</summary>
public sealed record PageRecipe(string Category, int Index, int Number, string Language)
{
    /// <summary>The title and points of a slide, for a slide.</summary>
    public IReadOnlyList<string>? Slide { get; init; }
}

/// <summary>
/// The generated page set of WP-0.9 (section 2.2 of its report), drawn by this code so that every region, its order, the
/// text of every line and the cells of every table are known exactly: forty digital pages in four kinds (one column, two
/// columns, tables bordered and borderless, figures) and three languages, and twenty scans made from the first five of
/// each kind, turned a little, blurred, given grain and grey paper, and compressed. The spike drew PDFs and rendered them;
/// this draws straight onto bitmaps at the set's resolution, which is the same drawing, without a PDF renderer.
/// </summary>
public static class GoldenPageSet
{
    /// <summary>The resolution of the set, as the design renders pages.</summary>
    public const int Dpi = 200;

    private const double PageWidth = 595;
    private const double PageHeight = 842;
    private const double Margin = 56;

    /// <summary>The fonts the pages are set in, in a folder: Noto Sans, Noto Serif and Noto Sans SC, as fonts.json lists them.</summary>
    public static readonly IReadOnlyList<string> FontFiles = ["NotoSans-Regular.ttf", "NotoSans-Bold.ttf", "NotoSerif-Regular.ttf", "NotoSerif-Bold.ttf", "NotoSansSC-Regular.otf", "NotoSansSC-Bold.otf"];

    /// <summary>Every page of the set, digital first.</summary>
    public static IReadOnlyList<GoldenPage> Generate(string fontsDirectory)
    {
        using var fonts = new FontSet(fontsDirectory);
        var pages = new List<GoldenPage>();
        string[] categories = ["single-column", "two-column", "table", "figure"];
        var number = 0;
        foreach (var category in categories)
        {
            for (var i = 0; i < 10; i++)
            {
                number++;

                // The language shifts by one per kind, so that every kind has every language.
                var language = Corpus.Languages[(i + Array.IndexOf(categories, category)) % 3];
                var concrete = category == "table" ? (i % 2 == 0 ? "table-bordered" : "table-borderless") : category;
                using var composer = new PageComposer(fonts, language, new Random(1000 + number), number);
                using var bitmap = Canvas(out var canvas);
                using (canvas)
                {
                    canvas.Scale(Dpi / 72f);
                    composer.Compose(canvas, concrete, i);
                }

                using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                var truth = new PageTruth($"d{number:00}-{concrete}-{language}", concrete, language, false, PageWidth, PageHeight, composer.Regions);
                pages.Add(new GoldenPage(truth, encoded.ToArray(), "image/png", bitmap.Width, bitmap.Height, Dpi) { Recipe = new PageRecipe(concrete, i, number, language) });
            }
        }

        // Five of every ten become scans as well: the first five of each kind, which cover all three languages, and for
        // tables both the bordered and the borderless kind.
        var scans = new List<GoldenPage>();
        var scanNumber = 0;
        foreach (var page in pages.Where((_, index) => index % 10 < 5).ToList())
        {
            scanNumber++;
            scans.Add(Scan(page, scanNumber));
        }

        pages.AddRange(scans);
        return pages;
    }

    /// <summary>Draws a digital page again, as it was drawn, onto a canvas in points, such as a page of a PDF.</summary>
    public static void Redraw(string fontsDirectory, PageRecipe recipe, SKCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(canvas);
        if (recipe.Slide is { } slide)
        {
            using var regular = SKTypeface.FromFile(Path.Combine(fontsDirectory, "NotoSans-Regular.ttf"));
            using var bold = SKTypeface.FromFile(Path.Combine(fontsDirectory, "NotoSans-Bold.ttf"));
            using var ink = new SKPaint { Color = new SKColor(20, 20, 20), IsAntialias = true };
            GoldenPdf.DrawSlide(canvas, slide, regular, bold, ink);
            return;
        }

        using var fonts = new FontSet(fontsDirectory);
        using var composer = new PageComposer(fonts, recipe.Language, new Random(1000 + recipe.Number), recipe.Number);
        composer.Compose(canvas, recipe.Category, recipe.Index);
    }

    private static SKBitmap Canvas(out SKCanvas canvas)
    {
        var bitmap = new SKBitmap(new SKImageInfo((int)Math.Round(PageWidth * Dpi / 72), (int)Math.Round(PageHeight * Dpi / 72), SKColorType.Bgra8888, SKAlphaType.Opaque));
        canvas = new SKCanvas(bitmap);
        return bitmap;
    }

    private static GoldenPage Scan(GoldenPage page, int number)
    {
        var random = new Random(5000 + number);

        // Between a quarter and seven tenths of a degree, either way.
        var angle = (0.25 + (random.NextDouble() * 0.45)) * (number % 2 == 0 ? 1 : -1);
        using var rendered = SKBitmap.Decode(page.Image.Span);
        using var scan = new SKBitmap(new SKImageInfo(rendered.Width, rendered.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(scan))
        {
            // Paper is not white and ink is not black.
            canvas.Clear(new SKColor(244, 243, 238));
            canvas.RotateDegrees((float)angle, rendered.Width / 2f, rendered.Height / 2f);
            using var paint = new SKPaint
            {
                ImageFilter = SKImageFilter.CreateBlur(0.8f, 0.8f),
                ColorFilter = SKColorFilter.CreateColorMatrix(
                [
                    0.84f, 0, 0, 0, 0.115f,
                    0, 0.84f, 0, 0, 0.112f,
                    0, 0, 0.84f, 0, 0.094f,
                    0, 0, 0, 1, 0,
                ]),
            };
            using var image = SKImage.FromBitmap(rendered);
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        }

        AddNoise(scan, random, 9);
        using var jpeg = scan.Encode(SKEncodedImageFormat.Jpeg, 72);
        var truth = page.Truth;
        Box Turn(Box box) => box.Rotate(angle, truth.Width / 2, truth.Height / 2);
        var turned = truth with
        {
            Id = $"s{number:00}-{truth.Category}-{truth.Language}",
            Scanned = true,
            Regions = [.. truth.Regions.Select(region => region with
            {
                Box = Turn(region.Box),
                Lines = [.. region.Lines.Select(line => line with { Box = Turn(line.Box) })],
                Table = region.Table is null ? null : region.Table with { Cells = [.. region.Table.Cells.Select(cell => cell with { Box = Turn(cell.Box) })] },
            })],
        };
        return new GoldenPage(turned, jpeg.ToArray(), "image/jpeg", scan.Width, scan.Height, Dpi);
    }

    private static void AddNoise(SKBitmap bitmap, Random random, int amplitude)
    {
        var pixels = bitmap.GetPixelSpan();
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (var x = 0; x < row.Length; x += 4)
            {
                // The sum of two uniform values: roughly bell-shaped, the same on all three channels.
                var noise = random.Next(-amplitude, amplitude + 1) + random.Next(-amplitude, amplitude + 1);
                for (var channel = 0; channel < 3; channel++)
                {
                    row[x + channel] = (byte)Math.Clamp(row[x + channel] + noise, 0, 255);
                }
            }
        }
    }

    private sealed class FontSet(string directory) : IDisposable
    {
        private readonly Dictionary<string, SKTypeface> _faces = new(StringComparer.Ordinal);

        public SKTypeface Face(string language, bool bold, bool serif)
        {
            var file = language == "zh"
                ? (bold ? "NotoSansSC-Bold.otf" : "NotoSansSC-Regular.otf")
                : serif ? (bold ? "NotoSerif-Bold.ttf" : "NotoSerif-Regular.ttf") : (bold ? "NotoSans-Bold.ttf" : "NotoSans-Regular.ttf");
            if (!_faces.TryGetValue(file, out var face))
            {
                face = SKTypeface.FromFile(Path.Combine(directory, file)) ?? throw new FileNotFoundException($"The font {file} could not be loaded from {directory}.");
                _faces[file] = face;
            }

            return face;
        }

        public void Dispose()
        {
            foreach (var face in _faces.Values)
            {
                face.Dispose();
            }
        }
    }

    private sealed class PageComposer(FontSet fonts, string language, Random random, int pageNumber) : IDisposable
    {
        private readonly bool _serif = random.Next(2) == 0;
        private readonly double _bodySize = language == "zh" ? 10.5 : 10 + random.Next(0, 2);
        private readonly SKPaint _ink = new() { Color = new SKColor(20, 20, 20), IsAntialias = true };
        private int _order;
        private int _figures;
        private int _tables;
#pragma warning disable CA2213 // The canvas is the caller's, which disposes it.
        private SKCanvas _canvas = null!;
#pragma warning restore CA2213

        public List<RegionTruth> Regions { get; } = [];

        public void Compose(SKCanvas canvas, string category, int index)
        {
            _canvas = canvas;
            canvas.Clear(SKColors.White);
            var top = Margin + 26;
            var bottom = PageHeight - Margin - 22;
            var full = (X: Margin, Width: PageWidth - (2 * Margin));

            switch (category)
            {
                case "single-column":
                    {
                        var y = top;
                        if (index % 3 == 0)
                        {
                            Title(full.X, full.Width, ref y);
                        }

                        FillColumn(full.X, full.Width, ref y, bottom, withList: index % 2 == 0);
                        break;
                    }

                case "two-column":
                    {
                        var y = top;
                        if (index % 2 == 0)
                        {
                            Title(full.X, full.Width, ref y);
                        }

                        if (index % 4 == 0)
                        {
                            // A paragraph across the whole width before the columns begin.
                            Paragraph(full.X, full.Width, ref y, bottom, Text(3));
                        }

                        TwoColumns((x, width, isLeft) =>
                        {
                            var columnY = y;
                            FillColumn(x, width, ref columnY, bottom, withList: isLeft && index % 3 == 1);
                        });
                        break;
                    }

                case "table-bordered":
                case "table-borderless":
                    {
                        var y = top;
                        Heading(full.X, full.Width, ref y);
                        Paragraph(full.X, full.Width, ref y, bottom, Text(3 + random.Next(3)));
                        Table(full.X, full.Width, ref y, category == "table-bordered", spanning: index % 4 >= 2, columns: 3 + random.Next(4), rows: 4 + random.Next(5));
                        Paragraph(full.X, full.Width, ref y, bottom, Text(3 + random.Next(3)));
                        if (index % 3 == 0)
                        {
                            Heading(full.X, full.Width, ref y);
                            Table(full.X, full.Width, ref y, category == "table-bordered", spanning: false, columns: 3 + random.Next(3), rows: 3 + random.Next(4));
                        }

                        FillColumn(full.X, full.Width, ref y, bottom, withList: false);
                        break;
                    }

                default:
                    {
                        var y = top;
                        if (index % 2 == 0)
                        {
                            Heading(full.X, full.Width, ref y);
                            Paragraph(full.X, full.Width, ref y, bottom, Text(3 + random.Next(2)));
                            Figure(full.X + 40, full.Width - 80, ref y, 150 + random.Next(60));
                            FillColumn(full.X, full.Width, ref y, bottom, withList: false);
                        }
                        else
                        {
                            if (index % 4 == 1)
                            {
                                // A figure across the whole width above the columns.
                                Figure(full.X + 30, full.Width - 60, ref y, 140);
                            }

                            TwoColumns((x, width, isLeft) =>
                            {
                                var columnY = y;
                                Heading(x, width, ref columnY);
                                Paragraph(x, width, ref columnY, bottom, Text(2 + random.Next(2)));
                                if (isLeft == (index % 4 == 3) || index % 4 == 3)
                                {
                                    Figure(x, width, ref columnY, 110 + random.Next(40));
                                }

                                FillColumn(x, width, ref columnY, bottom, withList: false);
                            });
                        }

                        break;
                    }
            }

            HeaderAndFooter();
        }

        private static void TwoColumns(Action<double, double, bool> fill)
        {
            const double Gutter = 22;
            var width = (PageWidth - (2 * Margin) - Gutter) / 2;
            fill(Margin, width, true);
            fill(Margin + width + Gutter, width, false);
        }

        private void FillColumn(double x, double width, ref double y, double bottom, bool withList)
        {
            var blocks = 0;
            var listDone = !withList;
            while (y < bottom - (_bodySize * 4))
            {
                if (blocks % 3 == 0 && y < bottom - (_bodySize * 9))
                {
                    Heading(x, width, ref y);
                }

                if (!listDone && blocks == 1)
                {
                    List(x, width, ref y, bottom);
                    listDone = true;
                }
                else if (!Paragraph(x, width, ref y, bottom, Text(2 + random.Next(4))))
                {
                    break;
                }

                blocks++;
            }
        }

        private string Text(int sentences)
        {
            var all = Corpus.Sentences(language);
            var chosen = Enumerable.Range(0, sentences).Select(_ => all[random.Next(all.Length)]);
            return string.Join(language == "zh" ? string.Empty : " ", chosen);
        }

        private void Title(double x, double width, ref double y)
        {
            var titles = Corpus.Titles(language);
            using var font = Font(bold: true, _bodySize + 8, serif: false);
            Block("title", x, width, ref y, double.MaxValue, [titles[random.Next(titles.Length)]], font, leading: 1.25, after: 14, centred: random.Next(2) == 0);
        }

        private void Heading(double x, double width, ref double y)
        {
            var headings = Corpus.Headings(language);
            var text = headings[random.Next(headings.Length)];
            if (random.Next(2) == 0)
            {
                text = $"{1 + random.Next(6)}. {text}";
            }

            y += 4;
            using var font = Font(bold: true, _bodySize + 2.5, serif: false);
            Block("title", x, width, ref y, double.MaxValue, [text], font, leading: 1.3, after: 6, centred: false);
        }

        private bool Paragraph(double x, double width, ref double y, double bottom, string text)
        {
            using var font = Font(bold: false, _bodySize, _serif);
            return Block("text", x, width, ref y, bottom, [text], font, leading: 1.42, after: 9, centred: false);
        }

        private void List(double x, double width, ref double y, double bottom)
        {
            var items = Corpus.ListItems(language).OrderBy(_ => random.Next()).Take(3 + random.Next(2)).Select((item, index) => random.Next(2) == 0 ? $"• {item}" : $"{index + 1}. {item}").ToList();

            // One style of marker for the whole list.
            var bullets = items[0].StartsWith('•', StringComparison.Ordinal);
            items = [.. items.Select((item, index) => bullets ? "• " + item[(item.IndexOf(' ', StringComparison.Ordinal) + 1)..] : $"{index + 1}. " + item[(item.IndexOf(' ', StringComparison.Ordinal) + 1)..])];
            using var font = Font(bold: false, _bodySize, _serif);
            Block("list", x + 12, width - 12, ref y, bottom, items, font, leading: 1.42, after: 9, centred: false, hangingIndent: 11);
        }

        // Draws paragraphs of text as one region and records it. Returns false when nothing fitted.
        private bool Block(string @class, double x, double width, ref double y, double bottom, IReadOnlyList<string> paragraphs, SKFont font, double leading, double after, bool centred, double hangingIndent = 0)
        {
            var size = font.Size;
            var lineHeight = size * leading;
            var lines = new List<LineTruth>();
            var cursor = y;
            var full = false;
            foreach (var paragraph in paragraphs)
            {
                var first = true;
                foreach (var line in Break(paragraph, font, width, hangingIndent))
                {
                    if (cursor + lineHeight > bottom)
                    {
                        full = true;
                        break;
                    }

                    var lineWidth = font.MeasureText(line);
                    var indent = first ? 0 : hangingIndent;
                    var lineX = centred ? x + ((width - lineWidth) / 2) : x + indent;
                    var baseline = cursor + (size * 0.95);
                    _canvas.DrawText(line, (float)lineX, (float)baseline, SKTextAlign.Left, font, _ink);
                    lines.Add(new LineTruth(new Box(lineX, baseline - (size * 0.78), lineX + lineWidth, baseline + (size * 0.24)), line));
                    cursor += lineHeight;
                    first = false;
                }

                if (full)
                {
                    break;
                }
            }

            // A paragraph cut to a single line at the foot of a column would look like a heading.
            if (lines.Count == 0 || (@class == "text" && lines.Count < 2 && cursor + lineHeight > bottom))
            {
                // Nothing is recorded, but the one line may have been drawn: paint over it.
                if (lines.Count > 0)
                {
                    using var white = new SKPaint { Color = SKColors.White };
                    var box = lines[0].Box.Inflate(3);
                    _canvas.DrawRect(new SKRect((float)box.X0, (float)box.Y0, (float)box.X1, (float)box.Y1), white);
                }

                return false;
            }

            Regions.Add(new RegionTruth(@class, Box.UnionOf(lines.Select(line => line.Box)), _order++) { Lines = lines });
            y = cursor + after;
            return true;
        }

        private IEnumerable<string> Break(string text, SKFont font, double width, double hangingIndent)
        {
            var first = true;
            if (language == "zh")
            {
                var line = new System.Text.StringBuilder();
                foreach (var rune in text.EnumerateRunes())
                {
                    var candidate = line.ToString() + rune;
                    var available = width - (first ? 0 : hangingIndent);

                    // Closing punctuation never starts a line.
                    if (font.MeasureText(candidate) > available && line.Length > 0 && !"，。；：、）".Contains(rune.ToString(), StringComparison.Ordinal))
                    {
                        yield return line.ToString();
                        first = false;
                        line.Clear();
                    }

                    line.Append(rune);
                }

                if (line.Length > 0)
                {
                    yield return line.ToString();
                }

                yield break;
            }

            var current = string.Empty;
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                var available = width - (first ? 0 : hangingIndent);
                if (font.MeasureText(candidate) > available && current.Length > 0)
                {
                    yield return current;
                    first = false;
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            if (current.Length > 0)
            {
                yield return current;
            }
        }

        private void Table(double x, double width, ref double y, bool bordered, bool spanning, int columns, int rows)
        {
            _tables++;
            using var captionFont = Font(bold: false, _bodySize - 1, _serif);
            var caption = $"{Corpus.TableLabel(language, _tables)} {Corpus.Sentences(language)[random.Next(Corpus.Sentences(language).Length)]}";
            y += 4;
            Block("caption", x, width, ref y, double.MaxValue, [caption], captionFont, leading: 1.35, after: 6, centred: false);

            // A spanning header needs an even number of value columns to pair up.
            if (spanning && (columns - 1) % 2 != 0)
            {
                columns++;
            }

            var headerRows = spanning ? 2 : 1;
            var totalRows = rows + headerRows;
            var size = _bodySize - 0.5;
            using var font = Font(bold: false, size, serif: false);
            using var bold = Font(bold: true, size, serif: false);
            var tableWidth = Math.Min(width, 110 + ((columns - 1) * 78));
            var tableX = x + ((width - tableWidth) / 2);
            var firstWidth = tableWidth * 0.26;
            var otherWidth = (tableWidth - firstWidth) / (columns - 1);
            var rowHeight = size * 2.1;
            double ColumnX(int column) => column == 0 ? tableX : tableX + firstWidth + ((column - 1) * otherWidth);
            double ColumnWidth(int column) => column == 0 ? firstWidth : otherWidth;

            var names = Corpus.ColumnNames(language);
            var top = y;
            var rowNames = Corpus.RowNames(language).OrderBy(_ => random.Next()).Take(rows).ToList();
            var cells = new List<CellTruth>();
            var lines = new List<LineTruth>();

            void Cell(int row, int column, int rowSpan, int columnSpan, string text, bool header)
            {
                var box = new Box(ColumnX(column), top + (row * rowHeight), ColumnX(column + columnSpan - 1) + ColumnWidth(column + columnSpan - 1), top + ((row + rowSpan) * rowHeight));
                cells.Add(new CellTruth(row, column, rowSpan, columnSpan, box, text));
                if (text.Length == 0)
                {
                    return;
                }

                var cellFont = header ? bold : font;
                var textWidth = cellFont.MeasureText(text);

                // Names to the left, numbers to the right, spanning headers in the middle.
                var textX = column == 0 ? box.X0 + 5 : columnSpan > 1 ? box.X0 + ((box.Width - textWidth) / 2) : box.X1 - 6 - textWidth;
                var baseline = box.Y0 + ((box.Height + (size * 0.7)) / 2);
                _canvas.DrawText(text, (float)textX, (float)baseline, SKTextAlign.Left, cellFont, _ink);
                lines.Add(new LineTruth(new Box(textX, baseline - (size * 0.78), textX + textWidth, baseline + (size * 0.24)), text));
            }

            if (spanning)
            {
                Cell(0, 0, 2, 1, names[0], header: true);
                for (var group = 0; group < (columns - 1) / 2; group++)
                {
                    Cell(0, 1 + (group * 2), 1, 2, Corpus.GroupName(language, group % 2) + (group >= 2 ? $" {(group / 2) + 1}" : string.Empty), header: true);
                }

                for (var column = 1; column < columns; column++)
                {
                    Cell(1, column, 1, 1, names[1 + ((column - 1) % 2)], header: true);
                }
            }
            else
            {
                for (var column = 0; column < columns; column++)
                {
                    Cell(0, column, 1, 1, names[column % names.Length], header: true);
                }
            }

            for (var row = 0; row < rows; row++)
            {
                Cell(headerRows + row, 0, 1, 1, rowNames[row], header: false);
                for (var column = 1; column < columns; column++)
                {
                    var text = (column % 3) switch
                    {
                        0 => (random.NextDouble() * 100).ToString("0.0", CultureInfo.InvariantCulture),
                        1 => random.Next(12, 9800).ToString("N0", CultureInfo.InvariantCulture),
                        _ => $"{random.Next(-20, 45)} %",
                    };

                    // One cell in twelve is left empty, as real tables have gaps.
                    Cell(headerRows + row, column, 1, 1, random.Next(12) == 0 ? string.Empty : text, header: false);
                }
            }

            var bottomY = y + (totalRows * rowHeight);
            using var rule = new SKPaint { Color = new SKColor(40, 40, 40), StrokeWidth = 0.7f, IsStroke = true, IsAntialias = true };
            if (bordered)
            {
                foreach (var cell in cells)
                {
                    _canvas.DrawRect(new SKRect((float)cell.Box.X0, (float)cell.Box.Y0, (float)cell.Box.X1, (float)cell.Box.Y1), rule);
                }
            }
            else
            {
                // Three rules only: above the header, below it, and at the foot.
                foreach (var ruleY in new[] { y, y + (headerRows * rowHeight), bottomY })
                {
                    _canvas.DrawLine((float)tableX, (float)ruleY, (float)(tableX + tableWidth), (float)ruleY, rule);
                }
            }

            Regions.Add(new RegionTruth("table", new Box(tableX, y, tableX + tableWidth, bottomY), _order++) { Lines = lines, Table = new TableTruth(totalRows, columns, headerRows, bordered, cells) });
            y = bottomY + 14;
        }

        private void Figure(double x, double width, ref double y, double height)
        {
            _figures++;
            y += 4;
            var box = Box.FromSize(x, y, width, height);
            var rect = new SKRect((float)box.X0, (float)box.Y0, (float)box.X1, (float)box.Y1);
            using var fill = new SKPaint { IsAntialias = true };
            using var stroke = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 1.2f, Color = new SKColor(60, 60, 60) };
            SKColor[] palette = [new(52, 101, 164), new(204, 102, 0), new(78, 154, 6), new(117, 80, 123), new(164, 0, 0)];
            switch (_figures % 3)
            {
                case 0:
                    {
                        // Bars on two axes.
                        _canvas.DrawLine(rect.Left + 8, rect.Top + 4, rect.Left + 8, rect.Bottom - 8, stroke);
                        _canvas.DrawLine(rect.Left + 8, rect.Bottom - 8, rect.Right - 4, rect.Bottom - 8, stroke);
                        var bars = 6 + random.Next(5);
                        var slot = (rect.Width - 24) / bars;
                        for (var i = 0; i < bars; i++)
                        {
                            fill.Color = palette[i % 2];
                            var barHeight = (float)((0.2 + (random.NextDouble() * 0.75)) * (rect.Height - 20));
                            _canvas.DrawRect(new SKRect(rect.Left + 14 + (i * slot), rect.Bottom - 8 - barHeight, rect.Left + 14 + (i * slot) + (slot * 0.7f), rect.Bottom - 8), fill);
                        }

                        break;
                    }

                case 1:
                    {
                        // Two lines over a shaded panel.
                        fill.Color = new SKColor(236, 240, 246);
                        _canvas.DrawRect(rect, fill);
                        _canvas.DrawRect(rect, stroke);
                        for (var series = 0; series < 2; series++)
                        {
                            using var line = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 2, Color = palette[series + 2] };
                            var path = new SKPathBuilder();
                            const int Points = 12;
                            for (var i = 0; i < Points; i++)
                            {
                                var px = rect.Left + 10 + (i * (rect.Width - 20) / (Points - 1));
                                var py = rect.Top + 10 + (float)(random.NextDouble() * (rect.Height - 20));
                                if (i == 0)
                                {
                                    path.MoveTo(px, py);
                                }
                                else
                                {
                                    path.LineTo(px, py);
                                }
                            }

                            using var built = path.Detach();
                            _canvas.DrawPath(built, line);
                        }

                        break;
                    }

                default:
                    {
                        // A picture: a sky, a hill and a sun.
                        using var shader = SKShader.CreateLinearGradient(new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Left, rect.Bottom), [new SKColor(120, 160, 210), new SKColor(225, 232, 240)], SKShaderTileMode.Clamp);
                        fill.Shader = shader;
                        _canvas.DrawRect(rect, fill);
                        fill.Shader = null;
                        fill.Color = new SKColor(250, 220, 120);
                        _canvas.DrawCircle(rect.Left + (rect.Width * 0.78f), rect.Top + (rect.Height * 0.3f), rect.Height * 0.12f, fill);
                        fill.Color = new SKColor(70, 110, 70);
                        var hill = new SKPathBuilder();
                        hill.MoveTo(rect.Left, rect.Bottom);
                        hill.QuadTo(rect.Left + (rect.Width * 0.3f), rect.Top + (rect.Height * 0.25f), rect.Left + (rect.Width * 0.62f), rect.Bottom);
                        hill.Close();
                        using (var built = hill.Detach())
                        {
                            _canvas.DrawPath(built, fill);
                        }

                        fill.Color = new SKColor(50, 85, 60);
                        var second = new SKPathBuilder();
                        second.MoveTo(rect.Left + (rect.Width * 0.35f), rect.Bottom);
                        second.QuadTo(rect.Left + (rect.Width * 0.7f), rect.Top + (rect.Height * 0.45f), rect.Right, rect.Bottom);
                        second.Close();
                        using (var built = second.Detach())
                        {
                            _canvas.DrawPath(built, fill);
                        }

                        break;
                    }
            }

            Regions.Add(new RegionTruth("figure", box, _order++));
            y += height + 7;
            using var captionFont = Font(bold: false, _bodySize - 1, _serif);
            var caption = $"{Corpus.FigureLabel(language, _figures)} {Corpus.Sentences(language)[random.Next(Corpus.Sentences(language).Length)]}";
            Block("caption", x, width, ref y, double.MaxValue, [caption], captionFont, leading: 1.35, after: 12, centred: false);
        }

        private void HeaderAndFooter()
        {
            using var font = Font(bold: false, _bodySize - 2, serif: false);
            var heads = Corpus.RunningHeads(language);
            var head = heads[random.Next(heads.Length)];
            var headY = Margin - 12;
            _canvas.DrawText(head, (float)Margin, (float)headY, SKTextAlign.Left, font, _ink);
            var headWidth = font.MeasureText(head);
            var headBox = new Box(Margin, headY - (font.Size * 0.78), Margin + headWidth, headY + (font.Size * 0.24));
            Regions.Add(new RegionTruth("header", headBox, -1) { Lines = [new LineTruth(headBox, head)] });

            var foot = Corpus.PageLabel(language, pageNumber);
            var footWidth = font.MeasureText(foot);
            var footX = (PageWidth - footWidth) / 2;
            var footY = PageHeight - Margin + 14;
            _canvas.DrawText(foot, (float)footX, (float)footY, SKTextAlign.Left, font, _ink);
            var footBox = new Box(footX, footY - (font.Size * 0.78), footX + footWidth, footY + (font.Size * 0.24));
            Regions.Add(new RegionTruth("footer", footBox, -1) { Lines = [new LineTruth(footBox, foot)] });
        }

        // Unhinted linear metrics: FreeType's hinting, which Skia uses on Linux, rounds the advances, and the truth must be the same on every platform.
        private SKFont Font(bool bold, double size, bool serif) => new(fonts.Face(language, bold, serif), (float)size) { Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true };

        public void Dispose() => _ink.Dispose();
    }
}
