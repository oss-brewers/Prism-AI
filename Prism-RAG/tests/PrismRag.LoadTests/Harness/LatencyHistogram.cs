namespace PrismRag.LoadTests.Harness;

/// <summary>
/// Latencies in buckets of one per cent from 10 µs to past a day: a fixed amount of memory however long a run is, and
/// percentiles within one per cent of the true value. Safe to record into from many threads.
/// </summary>
public sealed class LatencyHistogram
{
    private const double SmallestMilliseconds = 0.01;
    private const double Growth = 1.01;
    private static readonly double _logGrowth = Math.Log(Growth);

    // Bucket i holds the values in (Smallest × Growth^(i-1), Smallest × Growth^i]; bucket 0 everything up to Smallest.
    private static readonly int _buckets = (int)Math.Ceiling(Math.Log(TimeSpan.FromDays(2).TotalMilliseconds / SmallestMilliseconds) / _logGrowth) + 2;

    private readonly long[] _counts = new long[_buckets];
    private long _count;
    private long _sumTicks;
    private long _maxTicks;

    /// <summary>How many values were recorded.</summary>
    public long Count => Interlocked.Read(ref _count);

    /// <summary>The mean, in milliseconds.</summary>
    public double Mean => Count == 0 ? double.NaN : TimeSpan.FromTicks(Interlocked.Read(ref _sumTicks)).TotalMilliseconds / Count;

    /// <summary>The largest value, in milliseconds.</summary>
    public double Maximum => TimeSpan.FromTicks(Interlocked.Read(ref _maxTicks)).TotalMilliseconds;

    /// <summary>Records one latency.</summary>
    public void Record(TimeSpan elapsed)
    {
        var milliseconds = Math.Max(0, elapsed.TotalMilliseconds);
        var bucket = milliseconds <= SmallestMilliseconds ? 0 : Math.Min(_buckets - 1, (int)Math.Ceiling(Math.Log(milliseconds / SmallestMilliseconds) / _logGrowth));
        Interlocked.Increment(ref _counts[bucket]);
        Interlocked.Increment(ref _count);
        Interlocked.Add(ref _sumTicks, Math.Max(0, elapsed.Ticks));
        long seen;
        while (elapsed.Ticks > (seen = Interlocked.Read(ref _maxTicks)) && Interlocked.CompareExchange(ref _maxTicks, elapsed.Ticks, seen) != seen)
        {
        }
    }

    /// <summary>Adds another histogram's values to this one.</summary>
    public void Add(LatencyHistogram other)
    {
        ArgumentNullException.ThrowIfNull(other);
        for (var bucket = 0; bucket < _buckets; bucket++)
        {
            Interlocked.Add(ref _counts[bucket], Interlocked.Read(ref other._counts[bucket]));
        }

        Interlocked.Add(ref _count, other.Count);
        Interlocked.Add(ref _sumTicks, Interlocked.Read(ref other._sumTicks));
        var otherMax = Interlocked.Read(ref other._maxTicks);
        long seen;
        while (otherMax > (seen = Interlocked.Read(ref _maxTicks)) && Interlocked.CompareExchange(ref _maxTicks, otherMax, seen) != seen)
        {
        }
    }

    /// <summary>The value below which the share of values given falls, in milliseconds: the upper edge of its bucket.</summary>
    /// <param name="percent">The percentile, above 0 and at most 100.</param>
    /// <exception cref="InvalidOperationException">Nothing was recorded.</exception>
    public double Percentile(double percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100);
        var count = Count;
        if (count == 0)
        {
            throw new InvalidOperationException("No latency was recorded.");
        }

        var rank = (long)Math.Ceiling(percent / 100 * count);
        long seen = 0;
        for (var bucket = 0; bucket < _buckets; bucket++)
        {
            seen += Interlocked.Read(ref _counts[bucket]);
            if (seen >= rank)
            {
                return Math.Min(SmallestMilliseconds * Math.Pow(Growth, bucket), Math.Max(Maximum, SmallestMilliseconds));
            }
        }

        return Maximum;
    }
}
