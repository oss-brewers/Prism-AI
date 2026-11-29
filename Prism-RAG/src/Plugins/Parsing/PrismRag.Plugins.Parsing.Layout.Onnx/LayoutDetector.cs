using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>A region a layout model found, in pixels of the page image, with a region kind of the design.</summary>
/// <param name="Kind">The region kind: <c>title</c>, <c>text</c>, <c>list</c>, …</param>
/// <param name="Score">The model's confidence, from 0 to 1.</param>
/// <param name="Box">Where it is.</param>
public sealed record DetectedRegion(string Kind, double Score, PixelBox Box);

/// <summary>
/// Step 3 of design document 05, section 6.2: the regions of a page from the layout model of the pack, through the threshold,
/// suppression, containment and list rules of <see cref="RegionPostProcessing"/>.
/// </summary>
public sealed class LayoutDetector : IDisposable
{
    private readonly LayoutModelSpec _spec;
    private readonly InferenceSessionPool<InferenceSession> _sessions;
    private readonly OnnxLayoutOptions _options;

    /// <summary>Creates the detector over the sessions of the pack's layout model.</summary>
    public LayoutDetector(LayoutModelSpec spec, InferenceSessionPool<InferenceSession> sessions, OnnxLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(options);
        _spec = spec;
        _sessions = sessions;
        _options = options;
    }

    /// <summary>The regions of a page image, at the image's resolution in dots per inch, in pixels.</summary>
    public async Task<IReadOnlyList<DetectedRegion>> DetectAsync(SKBitmap page, int dpi, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        using var flattened = _spec.FlattenPaper ? ImageOps.FlattenPaper(page) : null;
        using var lease = await _sessions.LeaseAsync(cancellationToken).ConfigureAwait(false);
        var raw = _spec.Kind == "gfl" ? DetectGfl(lease.Session, flattened ?? page) : DetectDetr(lease.Session, flattened ?? page);

        // Points for the list gap: the rule is written for pages, whatever their resolution.
        var pointsPerPixel = dpi > 0 ? 72.0 / dpi : 1.0;
        return RegionPostProcessing.Apply(raw, _spec.ClassMap, _options, pointsPerPixel);
    }

    /// <inheritdoc />
    public void Dispose() => _sessions.Dispose();

    // A detection transformer with its decoding in the graph: the page as bytes, squeezed to the input size, gives labels,
    // boxes and scores for every query.
    private IReadOnlyList<(string Label, double Score, PixelBox Box)> DetectDetr(InferenceSession session, SKBitmap page)
    {
        using var resized = ImageOps.Resize(page, _spec.InputWidth, _spec.InputHeight);
        var sizes = new DenseTensor<long>([1, 2]);
        sizes[0, 0] = _spec.InputWidth;
        sizes[0, 1] = _spec.InputHeight;
        using var results = session.Run(
        [
            NamedOnnxValue.CreateFromTensor("images", ImageOps.ToBytes(resized)),
            NamedOnnxValue.CreateFromTensor("orig_target_sizes", sizes),
        ]);
        var labels = ((DenseTensor<long>)results.First(result => result.Name == "labels").AsTensor<long>()).Buffer.Span;
        var boxes = InferenceSessions.Floats(results.First(result => result.Name == "boxes"));
        var scores = InferenceSessions.Floats(results.First(result => result.Name == "scores"));
        return RegionPostProcessing.DecodeDetr(labels, boxes, scores, _spec.Labels, page.Width / (double)_spec.InputWidth, page.Height / (double)_spec.InputHeight);
    }

    // A small anchor-free detector: class scores and, per side, a distribution over distances, at four strides.
    private List<(string Label, double Score, PixelBox Box)> DetectGfl(InferenceSession session, SKBitmap page)
    {
        using var resized = ImageOps.Resize(page, _spec.InputWidth, _spec.InputHeight);
        var input = new DenseTensor<float>([1, 3, _spec.InputHeight, _spec.InputWidth]);
        ImageOps.Fill(input, 0, resized, PixelNormalisation.ImageNet);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input)]);
        var classes = _spec.Labels.Count;
        var scoreOutputs = results.Where(result => result.AsTensor<float>().Dimensions[2] == classes).OrderByDescending(result => result.AsTensor<float>().Dimensions[1]).ToList();
        var boxOutputs = results.Where(result => result.AsTensor<float>().Dimensions[2] == 4 * RegionPostProcessing.GflBins).OrderByDescending(result => result.AsTensor<float>().Dimensions[1]).ToList();
        var found = new List<(string Label, double Score, PixelBox Box)>();
        for (var level = 0; level < scoreOutputs.Count; level++)
        {
            found.AddRange(RegionPostProcessing.DecodeGflLevel(
                InferenceSessions.Floats(scoreOutputs[level]),
                InferenceSessions.Floats(boxOutputs[level]),
                RegionPostProcessing.GflStrides[level],
                _spec.InputWidth,
                _spec.Labels,
                RegionPostProcessing.DecodingFloor,
                page.Width / (double)_spec.InputWidth,
                page.Height / (double)_spec.InputHeight));
        }

        return found;
    }
}

/// <summary>The decoding of layout models and the rules that turn their candidates into regions.</summary>
public static class RegionPostProcessing
{
    /// <summary>The score below which a candidate is not even decoded; the configured threshold applies after.</summary>
    public const double DecodingFloor = 0.2;

    /// <summary>The bins of a side's distance distribution in a GFL head.</summary>
    public const int GflBins = 8;

    /// <summary>The strides of the four levels of a GFL head.</summary>
    public static IReadOnlyList<int> GflStrides { get; } = [8, 16, 32, 64];

    /// <summary>
    /// The regions of a page from a model's candidates: labels mapped to region kinds (an unmapped label is dropped), the
    /// confidence threshold, suppression and containment, and list items joined into lists.
    /// </summary>
    public static IReadOnlyList<DetectedRegion> Apply(IEnumerable<(string Label, double Score, PixelBox Box)> candidates, IReadOnlyDictionary<string, string> classMap, OnnxLayoutOptions options, double pointsPerPixel)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(classMap);
        ArgumentNullException.ThrowIfNull(options);
        var mapped = candidates
            .Where(candidate => candidate.Score >= options.RegionConfidence && classMap.ContainsKey(candidate.Label))
            .Select(candidate => new DetectedRegion(classMap[candidate.Label], candidate.Score, candidate.Box))
            .ToList();
        return MergeListItems(Suppress(mapped, options), options.ListItemGap / pointsPerPixel);
    }

    /// <summary>
    /// Of two regions that overlap by the suppression overlap or more, or of which one lies the contained share inside the
    /// other, the one with the better score stays; a kind other than <c>text</c> has its score raised by the specificity
    /// bonus, so that a table or a title wins over the text box that a model often draws around it as well.
    /// </summary>
    public static IReadOnlyList<DetectedRegion> Suppress(IEnumerable<DetectedRegion> candidates, OnnxLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(options);
        var kept = new List<DetectedRegion>();
        foreach (var candidate in candidates.OrderByDescending(region => region.Score + (region.Kind == "text" ? 0 : options.SpecificityBonus)))
        {
            if (kept.All(other => other.Box.IntersectionOverUnion(candidate.Box) < options.SuppressionOverlap && candidate.Box.CoveredBy(other.Box) < options.ContainedShare))
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    /// <summary>
    /// A model that marks every item of a list on its own gives one list per run of items: items that follow within the gap,
    /// in pixels, and share half the width of the narrower become one region.
    /// </summary>
    public static IReadOnlyList<DetectedRegion> MergeListItems(IReadOnlyList<DetectedRegion> regions, double gap)
    {
        ArgumentNullException.ThrowIfNull(regions);
        var result = regions.Where(region => region.Kind != "list").ToList();
        DetectedRegion? current = null;
        foreach (var item in regions.Where(region => region.Kind == "list").OrderBy(region => region.Box.Y0))
        {
            var overlap = current is null ? 0 : Math.Min(current.Box.X1, item.Box.X1) - Math.Max(current.Box.X0, item.Box.X0);
            if (current is not null && item.Box.Y0 - current.Box.Y1 <= gap && overlap >= 0.5 * Math.Min(current.Box.Width, item.Box.Width))
            {
                result.Remove(current);
                current = current with { Box = current.Box.Union(item.Box), Score = Math.Max(current.Score, item.Score) };
            }
            else
            {
                current = item;
            }

            result.Add(current);
        }

        return result;
    }

    /// <summary>The candidates of a detection transformer that decodes inside its graph, scaled from its input to the page.</summary>
    public static IReadOnlyList<(string Label, double Score, PixelBox Box)> DecodeDetr(ReadOnlySpan<long> labels, ReadOnlySpan<float> boxes, ReadOnlySpan<float> scores, IReadOnlyList<string> names, double scaleX, double scaleY)
    {
        ArgumentNullException.ThrowIfNull(names);
        var found = new List<(string, double, PixelBox)>();
        for (var query = 0; query < scores.Length; query++)
        {
            var label = (int)labels[query];
            if (scores[query] < DecodingFloor || label < 0 || label >= names.Count)
            {
                continue;
            }

            found.Add((names[label], scores[query], new PixelBox(boxes[query * 4] * scaleX, boxes[(query * 4) + 1] * scaleY, boxes[(query * 4) + 2] * scaleX, boxes[(query * 4) + 3] * scaleY)));
        }

        return found;
    }

    /// <summary>
    /// The candidates of one level of a GFL head: for each cell, the best class above the floor, and its box from the expected
    /// distance of each side (a softmax over the bins, times the stride) from the cell's centre.
    /// </summary>
    public static IReadOnlyList<(string Label, double Score, PixelBox Box)> DecodeGflLevel(ReadOnlySpan<float> scores, ReadOnlySpan<float> distances, int stride, int inputWidth, IReadOnlyList<string> names, double floor, double scaleX, double scaleY)
    {
        ArgumentNullException.ThrowIfNull(names);
        var classes = names.Count;
        var columns = (int)Math.Ceiling(inputWidth / (double)stride);
        var cells = scores.Length / classes;
        var found = new List<(string, double, PixelBox)>();
        Span<double> side = stackalloc double[4];
        for (var cell = 0; cell < cells; cell++)
        {
            var best = 0;
            var bestScore = 0f;
            for (var c = 0; c < classes; c++)
            {
                var score = scores[(cell * classes) + c];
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

            for (var edge = 0; edge < 4; edge++)
            {
                side[edge] = ExpectedBin(distances.Slice((cell * 4 * GflBins) + (edge * GflBins), GflBins)) * stride;
            }

            var centreX = ((cell % columns) + 0.5) * stride;
            var centreY = ((cell / columns) + 0.5) * stride;
            found.Add((names[best], bestScore, new PixelBox((centreX - side[0]) * scaleX, (centreY - side[1]) * scaleY, (centreX + side[2]) * scaleX, (centreY + side[3]) * scaleY)));
        }

        return found;
    }

    /// <summary>The expected bin of a distribution given as logits: the softmax-weighted mean of the bin indices.</summary>
    public static double ExpectedBin(ReadOnlySpan<float> logits)
    {
        var max = float.MinValue;
        foreach (var value in logits)
        {
            max = Math.Max(max, value);
        }

        double sum = 0, expected = 0;
        for (var bin = 0; bin < logits.Length; bin++)
        {
            var weight = Math.Exp(logits[bin] - max);
            sum += weight;
            expected += weight * bin;
        }

        return expected / sum;
    }
}
