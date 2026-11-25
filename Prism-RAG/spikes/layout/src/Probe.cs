using SkiaSharp;

namespace LayoutSpike;

/// <summary>
/// Applies one kind of damage at a time to a rendered page and shows what the layout model then finds.
/// It answers the question of which property of a scan a model cannot cope with.
/// </summary>
public static class Probe
{
    public static int Run(Options options)
    {
        var manifest = PackManifest.Load(options.Require("pack"));
        using var pack = new Pack(manifest, options.Require("models"), options.Get("threads", 8));
        using var page = Imaging.Normalise(PdfRenderer.Render(options.Require("pdf"), 0, 200));
        var variants = new (string Name, Func<SKBitmap, SKBitmap> Make)[]
        {
            ("as rendered", source => source.Copy()),
            ("turned 0.6 degrees", source => Draw(source, canvas => canvas.RotateDegrees(0.6f, source.Width / 2f, source.Height / 2f), null, SKColors.White)),
            ("blurred", source => Draw(source, null, new SKPaint { ImageFilter = SKImageFilter.CreateBlur(0.8f, 0.8f) }, SKColors.White)),
            ("grey paper", source => Draw(source, null, new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix([0.84f, 0, 0, 0, 0.115f, 0, 0.84f, 0, 0, 0.112f, 0, 0, 0.84f, 0, 0.094f, 0, 0, 0, 1, 0]) }, SKColors.White)),
            ("noise", source => Noise(source.Copy(), 9)),
            ("grey paper with noise", source => { using var grey = Grey(source); return Noise(grey.Copy(), 9); }),
            ("the same, flattened", source => { using var grey = Grey(source); using var noisy = Noise(grey.Copy(), 9); return Imaging.Flatten(noisy); }),
            ("the same, smoothed", source => { using var grey = Grey(source); using var noisy = Noise(grey.Copy(), 9); return Draw(noisy, null, new SKPaint { ImageFilter = SKImageFilter.CreateBlur(1.2f, 1.2f) }, SKColors.White); }),
        };
        foreach (var (name, make) in variants)
        {
            using var variant = make(page);
            if (options.Get("save") is { } folder)
            {
                Directory.CreateDirectory(folder);
                using var crop = Imaging.Crop(variant, new Box(100, 150, 900, 650));
                using var data = crop.Encode(SKEncodedImageFormat.Png, 90);
                using var stream = File.Create(Path.Combine(folder, name.Replace(' ', '-').Replace(",", string.Empty) + ".png"));
                data.SaveTo(stream);
            }
            var found = pack.Layout.Detect(variant, 0.4);
            var largest = found.OrderByDescending(detection => detection.Box.Area).FirstOrDefault();
            Console.WriteLine($"{name,-24} {found.Count,3} candidates: {string.Join(", ", found.GroupBy(detection => detection.Class).Select(group => $"{group.Key} {group.Count()}"))}; largest {largest?.Class} covers {(largest is null ? 0 : largest.Box.Area / (page.Width * (double)page.Height)):P0}");
        }

        return 0;
    }

    private static SKBitmap Grey(SKBitmap source) => Draw(source, null, new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix([0.84f, 0, 0, 0, 0.115f, 0, 0.84f, 0, 0, 0.112f, 0, 0, 0.84f, 0, 0.094f, 0, 0, 0, 1, 0]) }, SKColors.White);

    private static SKBitmap Draw(SKBitmap source, Action<SKCanvas>? transform, SKPaint? paint, SKColor background)
    {
        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(target);
        canvas.Clear(background);
        transform?.Invoke(canvas);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), paint);
        paint?.Dispose();
        return target;
    }

    private static unsafe SKBitmap Noise(SKBitmap bitmap, int amplitude)
    {
        var random = new Random(7);
        var pixels = (byte*)bitmap.GetPixels();
        var count = bitmap.Width * bitmap.Height;
        for (var i = 0; i < count; i++)
        {
            var noise = random.Next(-amplitude, amplitude + 1) + random.Next(-amplitude, amplitude + 1);
            for (var channel = 0; channel < 3; channel++)
            {
                pixels[(i * 4) + channel] = (byte)Math.Clamp(pixels[(i * 4) + channel] + noise, 0, 255);
            }
        }

        return bitmap;
    }
}
