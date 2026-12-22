using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace LayoutSpike.Models;

/// <summary>A region a layout model found, in pixels of the image it was given.</summary>
public sealed record Detection(string Class, double Score, Box Box);

public interface ILayoutModel : IDisposable
{
    /// <summary>Every candidate above the floor score, before the pipeline's own threshold and suppression.</summary>
    List<Detection> Detect(SKBitmap page, double floor);
}

public static class Sessions
{
    /// <summary>Whether the runtime keeps freed memory in an arena of its own for the next run.</summary>
    public static bool UseArena { get; set; } = true;

    public static InferenceSession Open(string path, int threads)
    {
        using var options = new SessionOptions
        {
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            // Some exports carry unused initialisers, and the runtime warns about each one.
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            EnableCpuMemArena = UseArena,
        };
        return new InferenceSession(path, options);
    }

    public static ReadOnlySpan<float> Floats(DisposableNamedOnnxValue value) => ((DenseTensor<float>)value.AsTensor<float>()).Buffer.Span;
}

/// <summary>
/// A detection transformer with its post-processing inside the graph: it takes the page as bytes, resized to
/// a square without keeping the aspect ratio, and returns labels, boxes and scores for 300 queries.
/// </summary>
public sealed class DetrLayoutModel(string path, int threads, int size, IReadOnlyDictionary<int, string> classes) : ILayoutModel
{
    private readonly InferenceSession _session = Sessions.Open(path, threads);

    public List<Detection> Detect(SKBitmap page, double floor)
    {
        using var resized = Imaging.Resize(page, size, size);
        var sizes = new DenseTensor<long>([1, 2]);
        sizes[0, 0] = size;
        sizes[0, 1] = size;
        using var results = _session.Run(
        [
            NamedOnnxValue.CreateFromTensor("images", Imaging.ToBytes(resized)),
            NamedOnnxValue.CreateFromTensor("orig_target_sizes", sizes),
        ]);
        var labels = ((DenseTensor<long>)results.First(result => result.Name == "labels").AsTensor<long>()).Buffer.Span;
        var boxes = Sessions.Floats(results.First(result => result.Name == "boxes"));
        var scores = Sessions.Floats(results.First(result => result.Name == "scores"));
        var scaleX = page.Width / (double)size;
        var scaleY = page.Height / (double)size;
        var detections = new List<Detection>();
        for (var i = 0; i < scores.Length; i++)
        {
            if (scores[i] < floor || !classes.TryGetValue((int)labels[i], out var @class))
            {
                continue;
            }

            detections.Add(new Detection(@class, scores[i], new Box(boxes[i * 4] * scaleX, boxes[(i * 4) + 1] * scaleY, boxes[(i * 4) + 2] * scaleX, boxes[(i * 4) + 3] * scaleY)));
        }

        return detections;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>
/// A small anchor-free detector with four output scales. Each scale gives class scores and, for each side of
/// the box, a distribution over eight distances; the expected distance times the stride is the offset from
/// the cell centre.
/// </summary>
public sealed class GflLayoutModel(string path, int threads, int height, int width, IReadOnlyList<string> classes) : ILayoutModel
{
    private const int Bins = 8;
    private static readonly int[] _strides = [8, 16, 32, 64];
    private readonly InferenceSession _session = Sessions.Open(path, threads);

    public List<Detection> Detect(SKBitmap page, double floor)
    {
        using var resized = Imaging.Resize(page, width, height);
        var input = new DenseTensor<float>([1, 3, height, width]);
        Imaging.Fill(input, 0, resized, Imaging.ImageNetMean, Imaging.ImageNetStd, bgr: false);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputMetadata.Keys.First(), input)]);

        // Four score outputs and four distance outputs; they are told apart by their last dimension.
        var scoreOutputs = results.Where(result => result.AsTensor<float>().Dimensions[2] == classes.Count).OrderByDescending(result => result.AsTensor<float>().Dimensions[1]).ToList();
        var boxOutputs = results.Where(result => result.AsTensor<float>().Dimensions[2] == 4 * Bins).OrderByDescending(result => result.AsTensor<float>().Dimensions[1]).ToList();
        var scaleX = page.Width / (double)width;
        var scaleY = page.Height / (double)height;
        var detections = new List<Detection>();
        Span<float> distances = stackalloc float[4];
        for (var level = 0; level < _strides.Length; level++)
        {
            var stride = _strides[level];
            var columns = (int)Math.Ceiling(width / (double)stride);
            var scores = Sessions.Floats(scoreOutputs[level]);
            var raw = Sessions.Floats(boxOutputs[level]);
            var cells = scores.Length / classes.Count;
            for (var cell = 0; cell < cells; cell++)
            {
                var best = 0;
                var bestScore = 0f;
                for (var c = 0; c < classes.Count; c++)
                {
                    var score = scores[(cell * classes.Count) + c];
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = c;
                    }
                }

                if (bestScore < floor)
                {
                    continue;
                }

                for (var side = 0; side < 4; side++)
                {
                    var bins = raw.Slice((cell * 4 * Bins) + (side * Bins), Bins);
                    var max = float.MinValue;
                    foreach (var value in bins)
                    {
                        max = Math.Max(max, value);
                    }

                    double sum = 0, expected = 0;
                    for (var bin = 0; bin < Bins; bin++)
                    {
                        var weight = Math.Exp(bins[bin] - max);
                        sum += weight;
                        expected += weight * bin;
                    }

                    distances[side] = (float)(expected / sum * stride);
                }

                var centreX = ((cell % columns) + 0.5) * stride;
                var centreY = ((cell / columns) + 0.5) * stride;
                detections.Add(new Detection(
                    classes[best],
                    bestScore,
                    new Box((centreX - distances[0]) * scaleX, (centreY - distances[1]) * scaleY, (centreX + distances[2]) * scaleX, (centreY + distances[3]) * scaleY)));
            }
        }

        return detections;
    }

    public void Dispose() => _session.Dispose();
}
