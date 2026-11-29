using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>A line of text the detector found: a rectangle that may be turned, in pixels of the page image.</summary>
/// <param name="CentreX">The horizontal centre.</param>
/// <param name="CentreY">The vertical centre.</param>
/// <param name="HalfLength">Half the length along the line.</param>
/// <param name="HalfThickness">Half the thickness across it.</param>
/// <param name="Angle">The turn of the line, in radians, clockwise from level.</param>
/// <param name="Score">The mean probability of its core.</param>
public sealed record DetectedLine(double CentreX, double CentreY, double HalfLength, double HalfThickness, double Angle, double Score)
{
    /// <summary>The upright box around the turned rectangle.</summary>
    public PixelBox Bounds
    {
        get
        {
            var (sin, cos) = Math.SinCos(Angle);
            var dx = (Math.Abs(cos) * HalfLength) + (Math.Abs(sin) * HalfThickness);
            var dy = (Math.Abs(sin) * HalfLength) + (Math.Abs(cos) * HalfThickness);
            return new PixelBox(CentreX - dx, CentreY - dy, CentreX + dx, CentreY + dy);
        }
    }

    /// <summary>The line cut out of the page and turned level, on white.</summary>
    public SKBitmap Cut(SKBitmap page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var width = Math.Max(4, (int)Math.Ceiling(HalfLength * 2));
        var height = Math.Max(4, (int)Math.Ceiling(HalfThickness * 2));
        var crop = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(crop);
        canvas.Clear(SKColors.White);
        canvas.Translate(width / 2f, height / 2f);
        canvas.RotateRadians((float)-Angle);
        canvas.Translate((float)-CentreX, (float)-CentreY);
        using var image = SKImage.FromBitmap(page);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        return crop;
    }
}

/// <summary>
/// Step 4 for scanned regions, text detection by differentiable binarisation: the model gives each pixel the probability
/// that it lies in the shrunken core of a line, and <see cref="DbPostProcessor"/> turns the cores into lines.
/// </summary>
public sealed class TextDetector : IDisposable
{
    private readonly TextDetectionSpec _spec;
    private readonly InferenceSessionPool<InferenceSession> _sessions;

    /// <summary>Creates the detector over the sessions of the pack's text detection model.</summary>
    public TextDetector(TextDetectionSpec spec, InferenceSessionPool<InferenceSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(sessions);
        _spec = spec;
        _sessions = sessions;
    }

    /// <summary>The lines of a page image, in pixels of it.</summary>
    public async Task<IReadOnlyList<DetectedLine>> DetectAsync(SKBitmap page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var (width, height) = DbPostProcessor.InputSize(page.Width, page.Height, _spec.LimitSide);
        using var resized = ImageOps.Resize(page, width, height);
        var input = new DenseTensor<float>([1, 3, height, width]);
        ImageOps.Fill(input, 0, resized, PixelNormalisation.ImageNetBlueFirst);
        using var lease = await _sessions.LeaseAsync(cancellationToken).ConfigureAwait(false);
        using var results = lease.Session.Run([NamedOnnxValue.CreateFromTensor(lease.Session.InputMetadata.Keys.First(), input)]);
        return DbPostProcessor.Lines(InferenceSessions.Floats(results[0]), width, height, _spec, page.Width / (double)width, page.Height / (double)height);
    }

    /// <inheritdoc />
    public void Dispose() => _sessions.Dispose();
}

/// <summary>
/// The post-processing of a binarisation map, in managed code: pixels above the threshold join their neighbours into cores;
/// a core too small, too thin or too unsure is dropped; the rest becomes a rectangle along the principal axis of the core,
/// turned when the core is long and within 15° of level, grown back by the unclip distance and scaled to the page.
/// </summary>
public static class DbPostProcessor
{
    /// <summary>The fewest pixels of a core.</summary>
    public const int MinimumPixels = 6;

    /// <summary>The input size of a page: shrunk until its longer side is within the limit, each side a multiple of 32.</summary>
    public static (int Width, int Height) InputSize(int width, int height, int limitSide)
    {
        var ratio = Math.Max(width, height) > limitSide ? limitSide / (double)Math.Max(width, height) : 1.0;
        return (Math.Max(32, (int)Math.Round(width * ratio / 32) * 32), Math.Max(32, (int)Math.Round(height * ratio / 32) * 32));
    }

    /// <summary>The lines of a probability map of the size, in pixels of the page the scales lead to.</summary>
    public static IReadOnlyList<DetectedLine> Lines(ReadOnlySpan<float> map, int width, int height, TextDetectionSpec spec, double scaleX, double scaleY)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var visited = new bool[map.Length];
        var stack = new Stack<int>();
        var members = new List<int>();
        var lines = new List<DetectedLine>();
        var cut = (float)spec.Threshold;
        for (var start = 0; start < map.Length; start++)
        {
            if (visited[start] || map[start] <= cut)
            {
                continue;
            }

            members.Clear();
            stack.Push(start);
            visited[start] = true;
            double sum = 0, sumX = 0, sumY = 0, sumXx = 0, sumYy = 0, sumXy = 0;
            while (stack.Count > 0)
            {
                var index = stack.Pop();
                members.Add(index);
                var x = index % width;
                var y = index / width;
                sum += map[index];
                sumX += x;
                sumY += y;
                sumXx += (double)x * x;
                sumYy += (double)y * y;
                sumXy += (double)x * y;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        var ny = y + dy;
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height)
                        {
                            continue;
                        }

                        var neighbour = (ny * width) + nx;
                        if (!visited[neighbour] && map[neighbour] > cut)
                        {
                            visited[neighbour] = true;
                            stack.Push(neighbour);
                        }
                    }
                }
            }

            var count = members.Count;
            var score = sum / count;
            if (count < MinimumPixels || score < spec.BoxThreshold)
            {
                continue;
            }

            var meanX = sumX / count;
            var meanY = sumY / count;
            var varX = (sumXx / count) - (meanX * meanX);
            var varY = (sumYy / count) - (meanY * meanY);
            var covariance = (sumXy / count) - (meanX * meanY);
            var angle = 0.5 * Math.Atan2(2 * covariance, varX - varY);

            // A short core has no dependable direction, and upright text is not read.
            if (varX < 9 * varY || Math.Abs(angle) > Math.PI / 12)
            {
                angle = 0;
            }

            var (sin, cos) = Math.SinCos(angle);
            double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
            foreach (var index in members)
            {
                var dx = (index % width) - meanX;
                var dy = (index / width) - meanY;
                var u = (dx * cos) + (dy * sin);
                var v = (-dx * sin) + (dy * cos);
                minU = Math.Min(minU, u);
                maxU = Math.Max(maxU, u);
                minV = Math.Min(minV, v);
                maxV = Math.Max(maxV, v);
            }

            var length = maxU - minU + 1;
            var thickness = maxV - minV + 1;
            if (Math.Min(length, thickness) < 3)
            {
                continue;
            }

            var grow = Unclip(length, thickness, spec.UnclipRatio);
            var centreU = (minU + maxU) / 2;
            var centreV = (minV + maxV) / 2;
            var centreX = meanX + (centreU * cos) - (centreV * sin) + 0.5;
            var centreY = meanY + (centreU * sin) + (centreV * cos) + 0.5;
            lines.Add(new DetectedLine(centreX * scaleX, centreY * scaleY, ((length / 2) + grow) * scaleX, ((thickness / 2) + grow) * scaleY, angle, score));
        }

        return lines;
    }

    /// <summary>How far a core of the size is grown on every side: its area times the ratio over its perimeter.</summary>
    public static double Unclip(double length, double thickness, double ratio) => length * thickness * ratio / (2 * (length + thickness));
}
