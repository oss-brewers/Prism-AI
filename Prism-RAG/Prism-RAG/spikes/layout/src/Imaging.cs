using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace LayoutSpike;

/// <summary>Image preparation in managed code: resize, crop and conversion to tensors.</summary>
public static class Imaging
{
    public static readonly float[] ImageNetMean = [0.485f, 0.456f, 0.406f];
    public static readonly float[] ImageNetStd = [0.229f, 0.224f, 0.225f];
    public static readonly float[] Half = [0.5f, 0.5f, 0.5f];

    /// <summary>Makes sure the pixels are four bytes each in the order blue, green, red, alpha.</summary>
    public static SKBitmap Normalise(SKBitmap bitmap)
    {
        if (bitmap.ColorType == SKColorType.Bgra8888)
        {
            return bitmap;
        }

        var converted = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(converted);
        canvas.DrawBitmap(bitmap, 0, 0);
        bitmap.Dispose();
        return converted;
    }

    public static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var shrinking = width < source.Width || height < source.Height;
        var sampling = shrinking ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKFilterMode.Linear);
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(target);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(0, 0, width, height), sampling);
        return target;
    }

    /// <summary>Copies a part of a bitmap. The box is in pixels and is clamped to the bitmap.</summary>
    public static SKBitmap Crop(SKBitmap source, Box box)
    {
        var x0 = (int)Math.Clamp(Math.Floor(box.X0), 0, source.Width - 1);
        var y0 = (int)Math.Clamp(Math.Floor(box.Y0), 0, source.Height - 1);
        var x1 = (int)Math.Clamp(Math.Ceiling(box.X1), x0 + 1, source.Width);
        var y1 = (int)Math.Clamp(Math.Ceiling(box.Y1), y0 + 1, source.Height);
        var target = new SKBitmap(new SKImageInfo(x1 - x0, y1 - y0, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(target);
        canvas.DrawBitmap(source, new SKRect(x0, y0, x1, y1), new SKRect(0, 0, x1 - x0, y1 - y0));
        return target;
    }

    /// <summary>
    /// Writes a bitmap into a float tensor of shape [batch, 3, height, width] at a batch index:
    /// (value / 255 - mean) / std per channel. The tensor may be larger than the bitmap; the rest keeps its value.
    /// </summary>
    public static unsafe void Fill(DenseTensor<float> tensor, int batchIndex, SKBitmap bitmap, float[] mean, float[] std, bool bgr)
    {
        var height = tensor.Dimensions[2];
        var width = tensor.Dimensions[3];
        var plane = height * width;
        var buffer = tensor.Buffer.Span;
        var pixels = (byte*)bitmap.GetPixels();
        var stride = bitmap.RowBytes;
        var rows = Math.Min(height, bitmap.Height);
        var columns = Math.Min(width, bitmap.Width);
        var offset = batchIndex * 3 * plane;
        for (var channel = 0; channel < 3; channel++)
        {
            // The bitmap holds blue, green, red. A model that wants red first reads them backwards.
            var source = bgr ? channel : 2 - channel;
            var scale = 1f / (255f * std[channel]);
            var shift = mean[channel] / std[channel];
            for (var y = 0; y < rows; y++)
            {
                var row = pixels + (y * stride) + source;
                var target = buffer.Slice(offset + (channel * plane) + (y * width), columns);
                for (var x = 0; x < columns; x++)
                {
                    target[x] = (row[x * 4] * scale) - shift;
                }
            }
        }
    }

    /// <summary>
    /// A copy with the paper made white. The paper is the commonest brightness of the page; whatever is
    /// within three standard deviations of it, measured on the dark side of that peak, becomes white, and
    /// the darkest hundredth becomes black. A scan on grey, yellowed or grainy paper then looks like a page
    /// rendered from a digital file, which is what some layout models were trained on and nothing else.
    /// </summary>
    public static unsafe SKBitmap Flatten(SKBitmap source)
    {
        var histogram = new int[256];
        var pixels = (byte*)source.GetPixels();
        for (var y = 0; y < source.Height; y += 2)
        {
            var row = pixels + (y * source.RowBytes);
            for (var x = 0; x < source.Width; x += 2)
            {
                histogram[row[(x * 4) + 1]]++;
            }
        }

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
        for (var sum = 0; black < 255 && sum + histogram[black] < total * 0.01; black++)
        {
            sum += histogram[black];
        }

        white = Math.Max(white, black + 32);
        var table = new byte[256];
        for (var value = 0; value < 256; value++)
        {
            table[value] = (byte)Math.Clamp((value - black) * 255 / (white - black), 0, 255);
        }

        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var output = (byte*)target.GetPixels();
        for (var y = 0; y < source.Height; y++)
        {
            var from = pixels + (y * source.RowBytes);
            var to = output + (y * target.RowBytes);
            for (var x = 0; x < source.Width * 4; x += 4)
            {
                to[x] = table[from[x]];
                to[x + 1] = table[from[x + 1]];
                to[x + 2] = table[from[x + 2]];
                to[x + 3] = 255;
            }
        }

        return target;
    }

    /// <summary>A byte tensor of shape [1, 3, height, width], red first, for models that normalise inside.</summary>
    public static unsafe DenseTensor<byte> ToBytes(SKBitmap bitmap)
    {
        var tensor = new DenseTensor<byte>([1, 3, bitmap.Height, bitmap.Width]);
        var buffer = tensor.Buffer.Span;
        var plane = bitmap.Height * bitmap.Width;
        var pixels = (byte*)bitmap.GetPixels();
        var stride = bitmap.RowBytes;
        for (var channel = 0; channel < 3; channel++)
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                var row = pixels + (y * stride) + (2 - channel);
                var target = buffer.Slice((channel * plane) + (y * bitmap.Width), bitmap.Width);
                for (var x = 0; x < bitmap.Width; x++)
                {
                    target[x] = row[x * 4];
                }
            }
        }

        return tensor;
    }
}
