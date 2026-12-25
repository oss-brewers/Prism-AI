using System.Collections.Concurrent;
using Prism.Studio.Infrastructure.Limits;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>Fixed windows in PostgreSQL behind a token bucket in each instance (L08, section 6). The table counts what the instances have taken
/// in a window; an instance takes tokens from it in batches the size of about a second's share of the limit, and admits from its bucket without a
/// query while it has tokens. A limit therefore holds across instances, and the table is asked about once a second for a busy key, not once a
/// request.</summary>
public sealed class PostgreSqlRateLimiter(StudioDataSource source, TimeProvider time) : IRateLimiter
{
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    /// <summary>How many times the table has been asked: for tests of the bucket.</summary>
    public long Queries => Interlocked.Read(ref _queries);

    private long _queries;
    private DateTimeOffset _lastPurge;

    /// <summary>How often old windows are purged.</summary>
    public static readonly TimeSpan PurgeEvery = TimeSpan.FromMinutes(10);

    /// <summary>How long a window is kept after it starts.</summary>
    public static readonly TimeSpan KeepWindows = TimeSpan.FromDays(1);

    /// <inheritdoc />
    public async ValueTask<RateDecision> TryAcquireAsync(RateLimit limit, string key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(limit);
        ArgumentException.ThrowIfNullOrEmpty(key);
        var counter = $"{limit.Name}:{key}";
        var now = time.GetUtcNow();
        var window = WindowOf(now, limit.Window);
        var reset = window + limit.Window;
        var bucket = _buckets.GetOrAdd(counter, _ => new Bucket());
        await bucket.Gate.WaitAsync(ct);
        try
        {
            if (bucket.Window != window)
            {
                (bucket.Window, bucket.Tokens, bucket.Exhausted) = (window, 0, false);
            }

            if (bucket.Tokens > 0)
            {
                bucket.Tokens--;
                return RateDecision.Admit(reset);
            }

            if (bucket.Exhausted)
            {
                return RateDecision.Refuse(reset, now);
            }

            var batch = Math.Max(1, (int)Math.Ceiling(limit.Count / Math.Max(1, limit.Window.TotalSeconds)));
            var granted = await TakeAsync(counter, window, batch, limit.Count, ct);
            if (granted == 0)
            {
                bucket.Exhausted = true;
                return RateDecision.Refuse(reset, now);
            }

            bucket.Tokens = granted - 1;
            return RateDecision.Admit(reset);
        }
        finally
        {
            bucket.Gate.Release();
        }
    }

    /// <summary>Takes up to <paramref name="batch"/> tokens of a window from the table; the number granted, which never takes the window's count of
    /// grants beyond the limit.</summary>
    private async ValueTask<int> TakeAsync(string counter, DateTimeOffset window, int batch, int limit, CancellationToken ct)
    {
        Interlocked.Increment(ref _queries);
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var take = tx.Command("""
            INSERT INTO prism_studio.rate_counters (key, window_start, count) VALUES (@key, @window, @batch)
            ON CONFLICT (key, window_start) DO UPDATE SET count = rate_counters.count + @batch
            RETURNING count
            """);
        take.Parameters.AddWithValue("key", counter);
        take.Parameters.AddWithValue("window", window);
        take.Parameters.AddWithValue("batch", batch);
        var after = (int)(await take.ExecuteScalarAsync(ct))!;
        await tx.CommitAsync(ct);

        // Windows that ended long ago are removed now and then, by whichever instance takes tokens.
        var now = time.GetUtcNow();
        if (now - _lastPurge > PurgeEvery)
        {
            _lastPurge = now;
            await PurgeAsync(now - KeepWindows, ct);
        }

        var before = after - batch;
        return Math.Clamp(limit - before, 0, batch);
    }

    /// <summary>Deletes windows that ended before <paramref name="before"/>; the number deleted.</summary>
    public async ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var purge = tx.Command("DELETE FROM prism_studio.rate_counters WHERE window_start < @before");
        purge.Parameters.AddWithValue("before", before);
        var removed = await purge.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return removed;
    }

    /// <summary>The start of the window an instant is in: windows are aligned on the epoch, as <c>date_bin</c> aligns them.</summary>
    public static DateTimeOffset WindowOf(DateTimeOffset instant, TimeSpan window) =>
        new(instant.UtcTicks - (instant.UtcTicks % window.Ticks), TimeSpan.Zero);

    private sealed class Bucket
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset Window { get; set; }

        public int Tokens { get; set; }

        public bool Exhausted { get; set; }
    }
}
