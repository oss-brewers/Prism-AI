using LayoutSpike.Golden;
using SkiaSharp;

namespace LayoutSpike;

/// <summary>Draws boxes over a rendered page, for looking at what the generator or a model produced.</summary>
public static class Overlay
{
    public static readonly Dictionary<string, SKColor> Colours = new(StringComparer.Ordinal)
    {
        ["title"] = new SKColor(200, 30, 30),
        ["text"] = new SKColor(30, 90, 200),
        ["list"] = new SKColor(20, 150, 150),
        ["table"] = new SKColor(20, 140, 40),
        ["figure"] = new SKColor(160, 60, 180),
        ["caption"] = new SKColor(220, 130, 0),
        ["header"] = new SKColor(110, 110, 110),
        ["footer"] = new SKColor(110, 110, 110),
        ["formula"] = new SKColor(120, 90, 30),
        ["reference"] = new SKColor(90, 60, 60),
    };

    /// <summary>Renders the truth of the pages of a set whose id starts with a prefix.</summary>
    public static int Run(Options options)
    {
        var set = options.Require("set");
        var output = options.Require("out");
        var prefix = options.Get("page", string.Empty);
        var dpi = options.Get("dpi", 72);
        Directory.CreateDirectory(output);
        foreach (var page in TruthJson.Load(set).Where(page => page.Id.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var bitmap = PdfRenderer.Render(Path.Combine(set, page.File), 0, dpi);
            var boxes = page.Regions.Select(region => (region.Box, region.Class, Label: region.Order >= 0 ? $"{region.Order} {region.Class}" : region.Class)).ToList();
            var cells = page.Regions.Where(region => region.Table is not null).SelectMany(region => region.Table!.Cells).Select(cell => cell.Box).ToList();
            Save(bitmap, dpi / 72.0, boxes, cells, Path.Combine(output, page.Id + ".png"));
            Console.WriteLine(Path.Combine(output, page.Id + ".png"));
        }

        return 0;
    }

    public static void Save(SKBitmap page, double scale, IEnumerable<(Box Box, string Class, string Label)> regions, IEnumerable<Box> thin, string path)
    {
        using var copy = page.Copy();
        using var canvas = new SKCanvas(copy);
        using var font = new SKFont(SKTypeface.Default, (float)Math.Max(9, 9 * scale));
        foreach (var box in thin)
        {
            using var paint = new SKPaint { Color = new SKColor(255, 0, 255, 150), IsStroke = true, StrokeWidth = 1 };
            canvas.DrawRect(ToRect(box.Scale(scale)), paint);
        }

        foreach (var (box, @class, label) in regions)
        {
            var colour = Colours.GetValueOrDefault(@class, SKColors.Black);
            using var paint = new SKPaint { Color = colour, IsStroke = true, StrokeWidth = (float)Math.Max(1.5, 1.5 * scale) };
            using var text = new SKPaint { Color = colour, IsAntialias = true };
            var scaled = box.Scale(scale);
            canvas.DrawRect(ToRect(scaled), paint);
            canvas.DrawText(label, (float)scaled.X0 + 2, (float)scaled.Y0 - 2, SKTextAlign.Left, font, text);
        }

        using var data = copy.Encode(SKEncodedImageFormat.Png, 90);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static SKRect ToRect(Box box) => new((float)box.X0, (float)box.Y0, (float)box.X1, (float)box.Y1);
}
