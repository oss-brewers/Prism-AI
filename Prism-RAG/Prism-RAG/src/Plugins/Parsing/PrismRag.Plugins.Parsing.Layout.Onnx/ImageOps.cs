using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>How a model wants its pixels: the mean and deviation per channel, and whether blue comes first.</summary>
/// <param name="Mean">The mean of each channel, in the model's channel order, on a 0 to 1 scale.</param>
/// <param name="Deviation">The standard deviation of each channel.</param>
/// <param name="BlueFirst">True when the model reads blue, green, red; false for red, green, blue.</param>
public sealed record PixelNormalisation(IReadOnlyList<float> Mean, IReadOnlyList<float> Deviation, bool BlueFirst)
{
    /// <summary>The ImageNet statistics, red first.</summary>
    public static PixelNormalisation ImageNet { get; } = new([0.485f, 0.456f, 0.406f], [0.229f, 0.224f, 0.225f], BlueFirst: false);

    /// <summary>The ImageNet statistics, blue first.</summary>
    public static PixelNormalisation ImageNetBlueFirst { get; } = ImageNet with { BlueFirst = true };

    /// <summary>Values from −1 to 1, blue first.</summary>
    public static PixelNormalisation Symmetric { get; } = new([0.5f, 0.5f, 0.5f], [0.5f, 0.5f, 0.5f], BlueFirst: true);
}

/// <summary>
/// Image preparation in managed code over SkiaSharp bitmaps (design document 05, section 6.3): decoding, resizing, cropping,
/// conversion to tensors, and the mapping of boxes between an image and the page.
/// </summary>
public static class ImageOps
{
    /// <summary>Decodes an encoded image into four bytes per pixel, blue, green, red, alpha.</summary>
    /// <exception cref="ArgumentException">The bytes are not an image SkiaSharp can read.</exception>
    public static SKBitmap Decode(ReadOnlySpan<byte> data)
    {
        using var decoded = SKBitmap.Decode(data) ?? throw new ArgumentException("The page image cannot be decoded.", nameof(data));
        return ToBgra(decoded);
    }

    /// <summary>A copy of a bitmap with four bytes per pixel, blue, green, red, alpha, on an opaque white ground.</summary>
    public static SKBitmap ToBgra(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var converted = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(converted);
        canvas.Clear(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return converted;
    }

    /// <summary>A copy scaled to the size, without keeping the aspect ratio.</summary>
    public static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        var shrinking = width < source.Width || height < source.Height;
        var sampling = shrinking ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKFilterMode.Linear);
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(0, 0, width, height), sampling);
        return target;
    }

    /// <summary>
    /// The size an image is scaled to so that it fits inside a box of the size, keeping its aspect ratio, with the scale
    /// that was applied. The rest of the box is padding.
    /// </summary>
    public static (int Width, int Height, double Scale) Fit(int width, int height, int boxWidth, int boxHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        var scale = Math.Min(boxWidth / (double)width, boxHeight / (double)height);
        return (Math.Clamp((int)Math.Round(width * scale), 1, boxWidth), Math.Clamp((int)Math.Round(height * scale), 1, boxHeight), scale);
    }

    /// <summary>Copies the part of a bitmap the box covers; the box is held inside the bitmap and is at least one pixel.</summary>
    public static SKBitmap Crop(SKBitmap source, PixelBox box)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (x0, y0, x1, y1) = PixelBounds(box, source.Width, source.Height);
        var target = new SKBitmap(new SKImageInfo(x1 - x0, y1 - y0, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(x0, y0, x1, y1), new SKRect(0, 0, x1 - x0, y1 - y0), new SKSamplingOptions(SKFilterMode.Nearest));
        return target;
    }

    /// <summary>The whole pixels a box covers inside an image: at least one, never outside.</summary>
    public static (int X0, int Y0, int X1, int Y1) PixelBounds(PixelBox box, int width, int height)
    {
        var x0 = (int)Math.Clamp(Math.Floor(box.X0), 0, width - 1);
        var y0 = (int)Math.Clamp(Math.Floor(box.Y0), 0, height - 1);
        var x1 = (int)Math.Clamp(Math.Ceiling(box.X1), x0 + 1, width);
        var y1 = (int)Math.Clamp(Math.Ceiling(box.Y1), y0 + 1, height);
        return (x0, y0, x1, y1);
    }

    /// <summary>
    /// Writes a bitmap into a float tensor of shape [batch, 3, height, width] at a batch index, as
    /// (value / 255 − mean) / deviation per channel. A tensor larger than the bitmap keeps its other values as they were,
    /// which pads it; a bitmap larger than the tensor is cut.
    /// </summary>
    public static void Fill(DenseTensor<float> tensor, int batchIndex, SKBitmap bitmap, PixelNormalisation normalisation)
    {
        ArgumentNullException.ThrowIfNull(tensor);
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentNullException.ThrowIfNull(normalisation);
        var height = tensor.Dimensions[2];
        var width = tensor.Dimensions[3];
        var plane = height * width;
        var buffer = tensor.Buffer.Span;
        var pixels = bitmap.GetPixelSpan();
        var stride = bitmap.RowBytes;
        var rows = Math.Min(height, bitmap.Height);
        var columns = Math.Min(width, bitmap.Width);
        var offset = batchIndex * 3 * plane;
        for (var channel = 0; channel < 3; channel++)
        {
            // The bitmap holds blue, green, red: a model that reads red first takes them backwards.
            var source = normalisation.BlueFirst ? channel : 2 - channel;
            var scale = 1f / (255f * normalisation.Deviation[channel]);
            var shift = normalisation.Mean[channel] / normalisation.Deviation[channel];
            for (var y = 0; y < rows; y++)
            {
                var row = pixels.Slice(y * stride);
                var target = buffer.Slice(offset + (channel * plane) + (y * width), columns);
                for (var x = 0; x < columns; x++)
                {
                    target[x] = (row[(x * 4) + source] * scale) - shift;
                }
            }
        }
    }

    /// <summary>A byte tensor of shape [1, 3, height, width], red first, for a model that normalises inside its graph.</summary>
    public static DenseTensor<byte> ToBytes(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var tensor = new DenseTensor<byte>([1, 3, bitmap.Height, bitmap.Width]);
        var buffer = tensor.Buffer.Span;
        var plane = bitmap.Height * bitmap.Width;
        var pixels = bitmap.GetPixelSpan();
        for (var channel = 0; channel < 3; channel++)
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                var row = pixels.Slice(y * bitmap.RowBytes);
                var target = buffer.Slice((channel * plane) + (y * bitmap.Width), bitmap.Width);
                for (var x = 0; x < bitmap.Width; x++)
                {
                    target[x] = row[(x * 4) + 2 - channel];
                }
            }
        }

        return tensor;
    }

    /// <summary>
    /// A copy with the paper made white (finding 5 of WP-0.9): the commonest brightness above the middle is the paper, and
    /// what lies within three standard deviations of it on the dark side becomes white, while the darkest hundredth
    /// becomes black. A scan on grey or grainy paper then looks like a rendered page.
    /// </summary>
    public static SKBitmap FlattenPaper(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var pixels = source.GetPixelSpan();
        var histogram = new long[256];
        for (var y = 0; y < source.Height; y += 2)
        {
            var row = pixels.Slice(y * source.RowBytes);
            for (var x = 0; x < source.Width; x += 2)
            {
                histogram[row[(x * 4) + 1]]++;
            }
        }

        var table = PaperTable(histogram);
        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var output = target.GetPixelSpan();
        for (var y = 0; y < source.Height; y++)
        {
            var from = pixels.Slice(y * source.RowBytes, source.Width * 4);
            var to = output.Slice(y * target.RowBytes, source.Width * 4);
            for (var x = 0; x < from.Length; x += 4)
            {
                to[x] = table[from[x]];
                to[x + 1] = table[from[x + 1]];
                to[x + 2] = table[from[x + 2]];
                to[x + 3] = 255;
            }
        }

        return target;
    }

    /// <summary>The brightness table that makes the paper of a page with this histogram of the green channel white.</summary>
    public static byte[] PaperTable(IReadOnlyList<long> histogram)
    {
        ArgumentNullException.ThrowIfNull(histogram);
        var total = histogram.Sum();

        // Smoothed over seven levels, so that a spike of clipped pixels at full white is not taken for the paper.
        var smooth = new long[256];
        for (var value = 0; value < 256; value++)
        {
            for (var offset = -3; offset <= 3; offset++)
            {
                if (value + offset is >= 0 and < 256)
                {
                    smooth[value] += histogram[value + offset];
                }
            }
        }

        var paper = 255;
        for (var value = 128; value < 256; value++)
        {
            if (smooth[value] > smooth[paper])
            {
                paper = value;
            }
        }

        // Half the width of the peak at half its height, on the dark side, is 1.18 standard deviations.
        var half = paper;
        while (half > 0 && smooth[half] > smooth[paper] / 2)
        {
            half--;
        }

        var white = (int)Math.Round(paper - (3 * (paper - half) / 1.18) - 2);
        var black = 0;
        for (long sum = 0; black < 255 && sum + histogram[black] < total * 0.01; black++)
        {
            sum += histogram[black];
        }

        white = Math.Max(white, black + 32);
        var table = new byte[256];
        for (var value = 0; value < 256; value++)
        {
            table[value] = (byte)Math.Clamp((value - black) * 255 / (white - black), 0, 255);
        }

        return table;
    }
}
