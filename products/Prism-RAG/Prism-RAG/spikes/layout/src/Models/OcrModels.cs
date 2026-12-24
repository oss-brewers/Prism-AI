using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace LayoutSpike.Models;

/// <summary>A line of text the detector found: a rectangle that may be turned, in pixels of the page image.</summary>
public sealed record DetectedLine(double CentreX, double CentreY, double HalfLength, double HalfThickness, double Angle, double Score)
{
    /// <summary>The upright box around the turned rectangle.</summary>
    public Box Bounds
    {
        get
        {
            var (sin, cos) = Math.SinCos(Angle);
            var dx = (Math.Abs(cos) * HalfLength) + (Math.Abs(sin) * HalfThickness);
            var dy = (Math.Abs(sin) * HalfLength) + (Math.Abs(cos) * HalfThickness);
            return new Box(CentreX - dx, CentreY - dy, CentreX + dx, CentreY + dy);
        }
    }

    /// <summary>Cuts the line out of the page, turned upright.</summary>
    public SKBitmap Cut(SKBitmap page)
    {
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
/// Text detection by differentiable binarisation: the model gives, for every pixel, the probability that it
/// lies in the shrunken core of a text line. Connected cores become lines; each is grown back by the "unclip"
/// distance. This is the managed counterpart of the reference post-processing, with the turned rectangle
/// taken from the principal axis of the core instead of a minimum-area fit.
/// </summary>
public sealed class DbTextDetector(string path, int threads, int limitSide, double threshold, double boxThreshold, double unclipRatio) : IDisposable
{
    private readonly InferenceSession _session = Sessions.Open(path, threads);

    public List<DetectedLine> Detect(SKBitmap page)
    {
        var ratio = Math.Max(page.Width, page.Height) > limitSide ? limitSide / (double)Math.Max(page.Width, page.Height) : 1.0;
        var width = Math.Max(32, (int)Math.Round(page.Width * ratio / 32) * 32);
        var height = Math.Max(32, (int)Math.Round(page.Height * ratio / 32) * 32);
        using var resized = Imaging.Resize(page, width, height);
        var input = new DenseTensor<float>([1, 3, height, width]);
        Imaging.Fill(input, 0, resized, Imaging.ImageNetMean, Imaging.ImageNetStd, bgr: true);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputMetadata.Keys.First(), input)]);
        var map = Sessions.Floats(results[0]);
        var scaleX = page.Width / (double)width;
        var scaleY = page.Height / (double)height;

        var visited = new bool[map.Length];
        var stack = new Stack<int>();
        var members = new List<int>();
        var lines = new List<DetectedLine>();
        var cut = (float)threshold;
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
                    var ny = y + dy;
                    if (ny < 0 || ny >= height)
                    {
                        continue;
                    }

                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if (nx < 0 || nx >= width)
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
            if (count < 6 || score < boxThreshold)
            {
                continue;
            }

            var meanX = sumX / count;
            var meanY = sumY / count;
            var varX = (sumXx / count) - (meanX * meanX);
            var varY = (sumYy / count) - (meanY * meanY);
            var covariance = (sumXy / count) - (meanX * meanY);
            var angle = 0.5 * Math.Atan2(2 * covariance, varX - varY);
            // A short core has no dependable direction, and upright text is not handled here.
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

            var grow = length * thickness * unclipRatio / (2 * (length + thickness));
            var centreU = (minU + maxU) / 2;
            var centreV = (minV + maxV) / 2;
            var centreX = meanX + (centreU * cos) - (centreV * sin) + 0.5;
            var centreY = meanY + (centreU * sin) + (centreV * cos) + 0.5;
            // The two scales differ by at most one part in thirty-two, so one of them serves for the lengths.
            lines.Add(new DetectedLine(centreX * scaleX, centreY * scaleY, ((length / 2) + grow) * scaleX, ((thickness / 2) + grow) * scaleY, angle, score));
        }

        return lines;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>Text recognition: a line image of fixed height goes in, a character distribution per time step comes out.</summary>
public sealed class CtcTextRecognizer : IDisposable
{
    private const int Height = 48;
    private const int MaximumWidth = 3200;
    private readonly InferenceSession _session;
    private readonly string[] _characters;
    private readonly int _batchSize;

    public CtcTextRecognizer(string path, int threads, string? dictionaryPath, int batchSize)
    {
        _session = Sessions.Open(path, threads);
        _batchSize = batchSize;
        string[] dictionary;
        if (dictionaryPath is not null && dictionaryPath.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            dictionary = ReadDictionaryFromConfiguration(dictionaryPath);
        }
        else if (dictionaryPath is not null)
        {
            dictionary = File.ReadAllLines(dictionaryPath);
        }
        else
        {
            // Some conversions carry the dictionary inside the model file.
            var embedded = _session.ModelMetadata.CustomMetadataMap["character"];
            dictionary = embedded.Split('\n');
            if (dictionary[^1].Length == 0)
            {
                dictionary = dictionary[..^1];
            }
        }

        var classes = _session.OutputMetadata.Values.First().Dimensions[2];
        if (dictionary.Length + 2 != classes)
        {
            throw new InvalidDataException($"The dictionary of {Path.GetFileName(path)} has {dictionary.Length} entries, but the model has {classes} classes; blank and space make two more.");
        }

        // Index 0 is the blank of the alignment; the space comes after the dictionary.
        _characters = ["", .. dictionary, " "];
    }

    /// <summary>
    /// The publisher's own exports keep the dictionary in the configuration file beside the model, as a
    /// list under "character_dict". Only that list is read; nothing else of the file's format is needed.
    /// </summary>
    private static string[] ReadDictionaryFromConfiguration(string path)
    {
        var entries = new List<string>();
        var inside = false;
        foreach (var line in File.ReadLines(path))
        {
            if (!inside)
            {
                inside = line.TrimEnd() == "  character_dict:";
                continue;
            }

            if (!line.StartsWith("  - ", StringComparison.Ordinal))
            {
                break;
            }

            var value = line[4..];
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            {
                value = value[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }
            else if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = System.Text.Json.JsonSerializer.Deserialize<string>(value)!;
            }

            entries.Add(value);
        }

        return [.. entries];
    }

    public (string Text, double Confidence)[] Recognise(IReadOnlyList<SKBitmap> crops)
    {
        var results = new (string, double)[crops.Count];
        var order = Enumerable.Range(0, crops.Count).OrderBy(index => crops[index].Width / (double)crops[index].Height).ToArray();
        for (var start = 0; start < order.Length; start += _batchSize)
        {
            var batch = order.AsSpan(start, Math.Min(_batchSize, order.Length - start));
            var widths = new int[batch.Length];
            var batchWidth = 32;
            for (var i = 0; i < batch.Length; i++)
            {
                var crop = crops[batch[i]];
                widths[i] = Math.Clamp((int)Math.Ceiling(Height * crop.Width / (double)crop.Height), 8, MaximumWidth);
                batchWidth = Math.Max(batchWidth, widths[i]);
            }

            var input = new DenseTensor<float>([batch.Length, 3, Height, batchWidth]);
            for (var i = 0; i < batch.Length; i++)
            {
                using var resized = Imaging.Resize(crops[batch[i]], widths[i], Height);
                Imaging.Fill(input, i, resized, Imaging.Half, Imaging.Half, bgr: true);
            }

            using var outputs = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputMetadata.Keys.First(), input)]);
            var tensor = (DenseTensor<float>)outputs[0].AsTensor<float>();
            var steps = tensor.Dimensions[1];
            var classes = tensor.Dimensions[2];
            var values = tensor.Buffer.Span;
            for (var i = 0; i < batch.Length; i++)
            {
                var text = new System.Text.StringBuilder();
                var previous = 0;
                double confidence = 0;
                var kept = 0;
                for (var step = 0; step < steps; step++)
                {
                    var row = values.Slice(((i * steps) + step) * classes, classes);
                    var best = 0;
                    var bestValue = row[0];
                    for (var c = 1; c < classes; c++)
                    {
                        if (row[c] > bestValue)
                        {
                            bestValue = row[c];
                            best = c;
                        }
                    }

                    if (best != 0 && best != previous)
                    {
                        text.Append(_characters[best]);
                        confidence += bestValue;
                        kept++;
                    }

                    previous = best;
                }

                results[batch[i]] = (text.ToString(), kept == 0 ? 0 : confidence / kept);
            }
        }

        return results;
    }

    public void Dispose() => _session.Dispose();
}
