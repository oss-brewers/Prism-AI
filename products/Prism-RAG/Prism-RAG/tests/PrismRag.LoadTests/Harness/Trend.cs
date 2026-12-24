namespace PrismRag.LoadTests.Harness;

/// <summary>The trend of a series after its warm-up.</summary>
/// <param name="Samples">The samples after the warm-up.</param>
/// <param name="Median">Their median.</param>
/// <param name="SlopePerHour">The least-squares slope, in the series' unit an hour.</param>
/// <param name="RelativeGrowth">The growth the slope makes over the window, against the median.</param>
public sealed record TrendVerdict(int Samples, double Median, double SlopePerHour, double RelativeGrowth)
{
    /// <summary>Whether the series rises by more than the share of its median given over the window.</summary>
    public bool Rising(double allowedGrowth) => RelativeGrowth > allowedGrowth;
}

/// <summary>
/// The soak's trend check (WP-9.9: no upward memory trend): a least-squares line through the samples after the warm-up,
/// whose rise over the window, against the median, is held to a share. Noise around a flat line rises by nothing; a leak
/// rises by its rate times the window, however noisy.
/// </summary>
public static class Trend
{
    /// <summary>The share of the run that is warm-up: caches and pools fill, the heap finds its size.</summary>
    public const double WarmUp = 0.2;

    /// <summary>The trend of a series of samples, its warm-up left out.</summary>
    /// <exception cref="InvalidOperationException">Fewer than four samples are left.</exception>
    public static TrendVerdict Evaluate(IReadOnlyList<(TimeSpan At, double Value)> samples, double warmUp = WarmUp)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var kept = samples.Skip((int)Math.Floor(samples.Count * warmUp)).ToList();
        if (kept.Count < 4)
        {
            throw new InvalidOperationException($"A trend needs four samples after the warm-up; there are {kept.Count}.");
        }

        var slope = Slope([.. kept.Select(sample => (sample.At.TotalHours, sample.Value))]);
        var sorted = kept.Select(sample => sample.Value).Order().ToList();
        var median = sorted[sorted.Count / 2];
        var window = (kept[^1].At - kept[0].At).TotalHours;
        return new TrendVerdict(kept.Count, median, slope, median == 0 ? 0 : slope * window / median);
    }

    /// <summary>The least-squares slope of the points.</summary>
    public static double Slope(IReadOnlyList<(double X, double Y)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        var covariance = points.Sum(point => (point.X - meanX) * (point.Y - meanY));
        var variance = points.Sum(point => (point.X - meanX) * (point.X - meanX));
        return variance == 0 ? 0 : covariance / variance;
    }
}
