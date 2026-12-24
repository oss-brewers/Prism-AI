using System.Globalization;
using System.Security.Cryptography;
using SkiaSharp;

namespace LayoutSpike.Golden;

/// <summary>
/// Generates the page set. Every page is drawn by this code, so the regions, their order, the text of every
/// line and the cells of every table are known exactly. Forty pages are digital PDFs; twenty more are
/// "scans": a digital page rendered to pixels, turned a little, blurred, given noise, compressed, and
/// wrapped in a PDF that holds nothing but the picture.
/// </summary>
public static class Generator
{
    private const double PageWidth = 595;
    private const double PageHeight = 842;
    private const double Margin = 56;

    public static int Run(Options options)
    {
        var output = options.Require("out");
        var fonts = new FontSet(options.Require("fonts"));
        Directory.CreateDirectory(output);
        foreach (var old in Directory.EnumerateFiles(output, "*.pdf"))
        {
            File.Delete(old);
        }

        var pages = new List<PageTruth>();
        string[] categories = ["single-column", "two-column", "table", "figure"];
        var number = 0;
        foreach (var category in categories)
        {
            for (var i = 0; i < 10; i++)
            {
                number++;
                // The language shifts by one per category, so that every category has every language.
                var language = Corpus.Languages[(i + Array.IndexOf(categories, category)) % 3];
                var concrete = category == "table" ? (i % 2 == 0 ? "table-bordered" : "table-borderless") : category;
                var id = $"d{number:00}-{concrete}-{language}";
                var composer = new PageComposer(fonts, language, new Random(1000 + number), number);
                using (var stream = File.Create(Path.Combine(output, id + ".pdf")))
                using (var document = SKDocument.CreatePdf(stream))
                {
                    var canvas = document.BeginPage((float)PageWidth, (float)PageHeight);
                    composer.Compose(canvas, concrete, i);
                    document.EndPage();
                    document.Close();
                }

                pages.Add(new PageTruth
                {
                    Id = id,
                    File = id + ".pdf",
                    Category = concrete,
                    Language = language,
                    Scanned = false,
                    Width = PageWidth,
                    Height = PageHeight,
                    Regions = composer.Regions,
                });
            }
        }

        // Five of every ten become scans as well: the first five of each category, which cover all three
        // languages, and for tables both the bordered and the borderless kind.
        var scans = new List<PageTruth>();
        var scanNumber = 0;
        foreach (var page in pages.Where((_, index) => index % 10 < 5).ToList())
        {
            scanNumber++;
            scans.Add(Scan(page, output, scanNumber));
        }

        pages.AddRange(scans);
        TruthJson.Save(output, pages);

        using var sha = SHA256.Create();
        var digest = new List<string>();
        foreach (var page in pages)
        {
            digest.Add($"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(output, page.File))))}  {page.File}");
        }

        File.WriteAllLines(Path.Combine(output, "SHA256SUMS"), digest);
        Console.WriteLine($"{pages.Count} pages written to {output}: {pages.Count(page => !page.Scanned)} digital, {pages.Count(page => page.Scanned)} scanned.");
        foreach (var group in pages.GroupBy(page => (page.Category, page.Scanned)).OrderBy(group => group.Key.Scanned).ThenBy(group => group.Key.Category, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {(group.Key.Scanned ? "scanned" : "digital")} {group.Key.Category}: {group.Count()} ({string.Join(", ", group.GroupBy(page => page.Language).Select(byLanguage => $"{byLanguage.Key} {byLanguage.Count()}"))})");
        }

        return 0;
    }

    private static PageTruth Scan(PageTruth page, string output, int number)
    {
        const int Dpi = 200;
        var random = new Random(5000 + number);
        // Between a quarter and seven tenths of a degree, either way.
        var angle = (0.25 + (random.NextDouble() * 0.45)) * (number % 2 == 0 ? 1 : -1);
        using var rendered = PdfRenderer.Render(Path.Combine(output, page.File), 0, Dpi);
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
        var id = $"s{number:00}-{page.Category}-{page.Language}";
        using (var jpeg = scan.Encode(SKEncodedImageFormat.Jpeg, 72))
        using (var stream = File.Create(Path.Combine(output, id + ".pdf")))
        using (var document = SKDocument.CreatePdf(stream))
        {
            var canvas = document.BeginPage((float)page.Width, (float)page.Height);
            using var image = SKImage.FromEncodedData(jpeg);
            canvas.DrawImage(image, new SKRect(0, 0, (float)page.Width, (float)page.Height), new SKSamplingOptions(SKFilterMode.Linear));
            document.EndPage();
            document.Close();
        }

        Box Turn(Box box) => box.Rotate(angle, page.Width / 2, page.Height / 2);
        return page with
        {
            Id = id,
            File = id + ".pdf",
            Scanned = true,
            Regions = page.Regions.Select(region => region with
            {
                Box = Turn(region.Box),
                Lines = region.Lines.Select(line => line with { Box = Turn(line.Box) }).ToList(),
                Table = region.Table is null ? null : region.Table with { Cells = region.Table.Cells.Select(cell => cell with { Box = Turn(cell.Box) }).ToList() },
            }).ToList(),
        };
    }

    private static unsafe void AddNoise(SKBitmap bitmap, Random random, int amplitude)
    {
        var pixels = (byte*)bitmap.GetPixels();
        var count = bitmap.Width * bitmap.Height;
        for (var i = 0; i < count; i++)
        {
            // The sum of two uniform values: roughly bell-shaped, the same on all three channels.
            var noise = random.Next(-amplitude, amplitude + 1) + random.Next(-amplitude, amplitude + 1);
            for (var channel = 0; channel < 3; channel++)
            {
                pixels[(i * 4) + channel] = (byte)Math.Clamp(pixels[(i * 4) + channel] + noise, 0, 255);
            }
        }
    }

    private sealed class FontSet(string directory)
    {
        private readonly Dictionary<string, SKTypeface> _faces = [];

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
    }

    private sealed class PageComposer(FontSet fonts, string language, Random random, int pageNumber)
    {
        private readonly bool _serif = random.Next(2) == 0;
        private readonly double _bodySize = language == "zh" ? 10.5 : 10 + random.Next(0, 2);
        private readonly SKPaint _ink = new() { Color = new SKColor(20, 20, 20), IsAntialias = true };
        private int _order;
        private int _figures;
        private int _tables;
        private SKCanvas _canvas = null!;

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

                    TwoColumns(y, bottom, (x, width, isLeft) =>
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

                case "figure":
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

                        TwoColumns(y, bottom, (x, width, isLeft) =>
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

                default:
                    throw new ArgumentOutOfRangeException(nameof(category));
            }

            HeaderAndFooter();
        }

        private void TwoColumns(double top, double bottom, Action<double, double, bool> fill)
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
            var bullets = items[0].StartsWith('•');
            items = items.Select((item, index) => bullets ? "• " + item[(item.IndexOf(' ', StringComparison.Ordinal) + 1)..] : $"{index + 1}. " + item[(item.IndexOf(' ', StringComparison.Ordinal) + 1)..]).ToList();
            using var font = Font(bold: false, _bodySize, _serif);
            Block("list", x + 12, width - 12, ref y, bottom, items, font, leading: 1.42, after: 9, centred: false, hangingIndent: 11);
        }

        /// <summary>Draws paragraphs of text as one region and records it. Returns false when nothing fitted.</summary>
        private bool Block(string @class, double x, double width, ref double y, double bottom, IReadOnlyList<string> paragraphs, SKFont font, double leading, double after, bool centred, double hangingIndent = 0)
        {
            var size = font.Size;
            var lineHeight = size * leading;
            var lines = new List<LineTruth>();
            var cursor = y;
            foreach (var paragraph in paragraphs)
            {
                var first = true;
                foreach (var line in Break(paragraph, font, width, hangingIndent))
                {
                    if (cursor + lineHeight > bottom)
                    {
                        goto done;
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
            }

        done:
            // A paragraph that is cut to a single line at the foot of a column would look like a heading.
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

            Regions.Add(new RegionTruth { Class = @class, Box = Box.UnionOf(lines.Select(line => line.Box)), Order = _order++, Lines = lines });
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
                    Cell(0, 1 + (group * 2), 1, 2, Corpus.GroupName(language, group % 2) + (group >= 2 ? $" {group / 2 + 1}" : string.Empty), header: true);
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

            Regions.Add(new RegionTruth
            {
                Class = "table",
                Box = new Box(tableX, y, tableX + tableWidth, bottomY),
                Order = _order++,
                Lines = lines,
                Table = new TableTruth { Rows = totalRows, Columns = columns, HeaderRows = headerRows, Bordered = bordered, Cells = cells },
            });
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
                        using var path = new SKPath();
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

                        _canvas.DrawPath(path, line);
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
                    using var hill = new SKPath();
                    hill.MoveTo(rect.Left, rect.Bottom);
                    hill.QuadTo(rect.Left + (rect.Width * 0.3f), rect.Top + (rect.Height * 0.25f), rect.Left + (rect.Width * 0.62f), rect.Bottom);
                    hill.Close();
                    _canvas.DrawPath(hill, fill);
                    fill.Color = new SKColor(50, 85, 60);
                    using var second = new SKPath();
                    second.MoveTo(rect.Left + (rect.Width * 0.35f), rect.Bottom);
                    second.QuadTo(rect.Left + (rect.Width * 0.7f), rect.Top + (rect.Height * 0.45f), rect.Right, rect.Bottom);
                    second.Close();
                    _canvas.DrawPath(second, fill);
                    break;
                }
            }

            Regions.Add(new RegionTruth { Class = "figure", Box = box, Order = _order++ });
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
            Regions.Add(new RegionTruth
            {
                Class = "header",
                Box = new Box(Margin, headY - (font.Size * 0.78), Margin + headWidth, headY + (font.Size * 0.24)),
                Order = -1,
                Lines = [new LineTruth(new Box(Margin, headY - (font.Size * 0.78), Margin + headWidth, headY + (font.Size * 0.24)), head)],
            });

            var foot = Corpus.PageLabel(language, pageNumber);
            var footWidth = font.MeasureText(foot);
            var footX = (PageWidth - footWidth) / 2;
            var footY = PageHeight - Margin + 14;
            _canvas.DrawText(foot, (float)footX, (float)footY, SKTextAlign.Left, font, _ink);
            Regions.Add(new RegionTruth
            {
                Class = "footer",
                Box = new Box(footX, footY - (font.Size * 0.78), footX + footWidth, footY + (font.Size * 0.24)),
                Order = -1,
                Lines = [new LineTruth(new Box(footX, footY - (font.Size * 0.78), footX + footWidth, footY + (font.Size * 0.24)), foot)],
            });
        }

        private SKFont Font(bool bold, double size, bool serif) => new(fonts.Face(language, bold, serif), (float)size) { Subpixel = true };
    }
}
