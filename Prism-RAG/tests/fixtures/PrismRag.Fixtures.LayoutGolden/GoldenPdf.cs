using SkiaSharp;

namespace PrismRag.Fixtures.LayoutGolden;

/// <summary>
/// Generated pages as PDF files, for the PDF parser: a digital page drawn again onto a PDF page, its text embedded as the
/// spike's pages had it, and a scan as its image alone; and slides, three landscape pages of a title and a list, which the
/// page set does not have. The truth of each page stays that of the page set, in points.
/// </summary>
public static class GoldenPdf
{
    /// <summary>The pages as one PDF, in the order given.</summary>
    public static byte[] Write(string fontsDirectory, IReadOnlyList<GoldenPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Creation = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), Modified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), Producer = "PrismRag.Fixtures.LayoutGolden" }))
        {
            foreach (var page in pages)
            {
                var canvas = document.BeginPage((float)page.Truth.Width, (float)page.Truth.Height);
                if (page.Truth.Scanned || page.Recipe is null)
                {
                    using var image = SKImage.FromEncodedData(page.Image.Span);
                    canvas.DrawImage(image, new SKRect(0, 0, (float)page.Truth.Width, (float)page.Truth.Height), new SKSamplingOptions(SKFilterMode.Linear));
                }
                else
                {
                    GoldenPageSet.Redraw(fontsDirectory, page.Recipe, canvas);
                }

                document.EndPage();
            }

            document.Close();
        }

        return stream.ToArray();
    }

    /// <summary>Three slides: landscape pages with a title and a list of four points, in English.</summary>
    public static IReadOnlyList<GoldenPage> Slides(string fontsDirectory)
    {
        string[][] decks =
        [
            ["Quarterly results", "Revenue rose by twelve per cent", "Costs fell in every region", "Two new markets opened", "Staff numbers stayed level"],
            ["Next steps", "Open the northern office", "Hire three engineers", "Renew the supplier contracts", "Report again in March"],
            ["Risks", "Prices of raw materials", "Delays at the port", "A shortage of skilled staff", "Changes in the exchange rate"],
        ];
        const double Width = 842, Height = 595;
        var pages = new List<GoldenPage>();
        using var regular = SKTypeface.FromFile(Path.Combine(fontsDirectory, "NotoSans-Regular.ttf"));
        using var bold = SKTypeface.FromFile(Path.Combine(fontsDirectory, "NotoSans-Bold.ttf"));
        using var ink = new SKPaint { Color = new SKColor(20, 20, 20), IsAntialias = true };
        foreach (var deck in decks)
        {
            using var bitmap = new SKBitmap(new SKImageInfo((int)Math.Round(Width * GoldenPageSet.Dpi / 72), (int)Math.Round(Height * GoldenPageSet.Dpi / 72), SKColorType.Bgra8888, SKAlphaType.Opaque));
            var regions = new List<RegionTruth>();
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Scale(GoldenPageSet.Dpi / 72f);
                regions = DrawSlide(canvas, deck, regular, bold, ink);
            }

            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var truth = new PageTruth($"slide-{pages.Count + 1}", "slide", "en", false, Width, Height, regions);
            pages.Add(new GoldenPage(truth, encoded.ToArray(), "image/png", bitmap.Width, bitmap.Height, GoldenPageSet.Dpi) { Recipe = new PageRecipe("slide", pages.Count, 0, "en") { Slide = deck } });
        }

        return pages;
    }

    /// <summary>Draws a slide onto a canvas in points and answers its truth.</summary>
    internal static List<RegionTruth> DrawSlide(SKCanvas canvas, IReadOnlyList<string> deck, SKTypeface regular, SKTypeface boldFace, SKPaint ink)
    {
        canvas.Clear(SKColors.White);
        // Unhinted linear metrics, as the page set measures, so that the slides are the same on every platform.
        using var title = new SKFont(boldFace, 30) { Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true };
        using var body = new SKFont(regular, 18) { Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true };
        var titleWidth = title.MeasureText(deck[0]);
        const double TitleY = 90;
        canvas.DrawText(deck[0], 70, (float)TitleY, SKTextAlign.Left, title, ink);
        var titleBox = new Box(70, TitleY - (30 * 0.78), 70 + titleWidth, TitleY + (30 * 0.24));
        var lines = new List<LineTruth>();
        var y = 170.0;
        foreach (var point in deck.Skip(1))
        {
            var text = "• " + point;
            canvas.DrawText(text, 90, (float)y, SKTextAlign.Left, body, ink);
            lines.Add(new LineTruth(new Box(90, y - (18 * 0.78), 90 + body.MeasureText(text), y + (18 * 0.24)), text));
            y += 44;
        }

        return
        [
            new RegionTruth("title", titleBox, 0) { Lines = [new LineTruth(titleBox, deck[0])] },
            new RegionTruth("list", Box.UnionOf(lines.Select(line => line.Box)), 1) { Lines = lines },
        ];
    }
}
