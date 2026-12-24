using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// A job queue that keeps everything in memory and takes its time from a <see cref="TimeProvider"/>, so a
/// test moves the clock to make a lease expire or a delay pass. It honours the semantics of the port:
/// at-least-once delivery, leases that expire, priorities, delays, deduplication and fair sharing.
/// </summary>
public sealed class InMemoryJobQueue(TimeProvider? timeProvider = null) : IJobQueue, IDeadLetterQueue
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, string?> _lastServedKey = new(StringComparer.Ordinal);
    private readonly List<(string Queue, ChannelWriter<QueueSignal> Writer)> _listeners = [];
    private readonly HashSet<ITimer> _timers = [];
    private long _sequence;
    private long _tokens;

    /// <inheritdoc />
    public QueueCapabilities Capabilities =>
        QueueCapabilities.Priorities | QueueCapabilities.DelayedDelivery | QueueCapabilities.PushSignals | QueueCapabilities.Deduplication | QueueCapabilities.FairShare
        | QueueCapabilities.UncountedRelease;

    /// <summary>The jobs that were dead-lettered, with the reason given.</summary>
    public IReadOnlyList<(JobEnvelope Job, string Reason)> DeadLetters
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Where(entry => entry.DeadLetterReason is not null).Select(entry => (entry.Job, entry.DeadLetterReason!))];
            }
        }
    }

    /// <inheritdoc />
    public Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset due;
        lock (_gate)
        {
            if (options?.DeduplicationKey is { } key
                && _entries.Exists(entry => entry.Job.Queue == job.Queue && entry.DeduplicationKey == key && entry.DeadLetterReason is null))
            {
                return Task.CompletedTask;
            }

            due = _timeProvider.GetUtcNow() + (options?.Delay ?? TimeSpan.Zero);
            _entries.Add(new Entry(job, ++_sequence)
            {
                EnqueuedAt = _timeProvider.GetUtcNow(),
                Priority = options?.Priority ?? 0,
                DeduplicationKey = options?.DeduplicationKey,
                VisibleAt = due,
            });
        }

        Signal(job.Queue);
        SignalWhenDue(job.Queue, due);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaximumCount);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.VisibilityTimeout, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();

        var leased = new List<LeasedJob>();
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            while (leased.Count < request.MaximumCount && Next(request, now) is { } entry)
            {
                entry.Attempt++;
                entry.Token = new LeaseToken(string.Create(CultureInfo.InvariantCulture, $"{entry.Sequence}.{entry.Attempt}.{++_tokens}"));
                entry.LeasedUntil = now + request.VisibilityTimeout;
                _lastServedKey[request.Queue] = entry.Job.FairShareKey;
                leased.Add(new LeasedJob(entry.Job, entry.Token.Value, entry.Attempt, entry.LeasedUntil.Value));
            }
        }

        return Task.FromResult<IReadOnlyList<LeasedJob>>(leased);
    }

    /// <inheritdoc />
    public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(extension, TimeSpan.Zero);
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            Held(token, now).LeasedUntil = now + extension;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _entries.Remove(Held(token, _timeProvider.GetUtcNow()));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken)
    {
        string queue;
        DateTimeOffset due;
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var entry = Held(token, now);
            entry.Token = null;
            entry.LeasedUntil = null;
            entry.VisibleAt = due = now + (delay ?? TimeSpan.Zero);
            queue = entry.Job.Queue;
        }

        Signal(queue);
        SignalWhenDue(queue, due);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ReleaseAsync(LeaseToken token, CancellationToken cancellationToken)
    {
        string queue;
        lock (_gate)
        {
            var entry = Held(token, _timeProvider.GetUtcNow());
            entry.Token = null;
            entry.LeasedUntil = null;
            entry.Attempt--;
            queue = entry.Job.Queue;
        }

        Signal(queue);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        lock (_gate)
        {
            var entry = Held(token, _timeProvider.GetUtcNow());
            entry.Token = null;
            entry.LeasedUntil = null;
            entry.DeadLetterReason = reason;
            entry.DeadAt = _timeProvider.GetUtcNow();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(string? queue, string? after, int limit, CancellationToken cancellationToken)
    {
        var before = long.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : long.MaxValue;
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<DeadLetter>>([.. _entries
                .Where(entry => entry.DeadLetterReason is not null && (queue is null || entry.Job.Queue == queue) && entry.Sequence < before)
                .OrderByDescending(entry => entry.Sequence)
                .Take(Math.Clamp(limit, 1, 200))
                .Select(entry => new DeadLetter(entry.Sequence.ToString(CultureInfo.InvariantCulture), entry.Job, entry.Attempt, entry.DeadLetterReason!, entry.EnqueuedAt, entry.DeadAt ?? entry.EnqueuedAt))]);
        }
    }

    /// <inheritdoc />
    public Task<JobEnvelope?> RedriveAsync(string id, CancellationToken cancellationToken)
    {
        JobEnvelope job;
        lock (_gate)
        {
            if (DeadEntry(id) is not { } entry)
            {
                return Task.FromResult<JobEnvelope?>(null);
            }

            _entries.Remove(entry);
            job = entry.Job;
            _entries.Add(new Entry(job, ++_sequence) { Priority = entry.Priority, VisibleAt = _timeProvider.GetUtcNow(), EnqueuedAt = _timeProvider.GetUtcNow() });
        }

        Signal(job.Queue);
        return Task.FromResult<JobEnvelope?>(job);
    }

    /// <inheritdoc />
    public Task<bool> DiscardAsync(string id, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(DeadEntry(id) is { } entry && _entries.Remove(entry));
        }
    }

    /// <inheritdoc />
    public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var entries = _entries.Where(entry => entry.Job.Queue == queue).ToArray();
            var live = entries.Where(entry => entry.DeadLetterReason is null).ToArray();
            var leased = live.Where(entry => entry.IsLeased(now)).ToArray();
            var ready = live.Where(entry => !entry.IsLeased(now) && entry.VisibleAt <= now).ToArray();

            return Task.FromResult(new QueueStats(
                queue,
                ready.Length,
                leased.Length,
                live.Length - leased.Length - ready.Length,
                entries.Length - live.Length,
                ready.Length == 0 ? null : now - ready.Min(entry => entry.VisibleAt)));
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);

        var channel = Channel.CreateBounded<QueueSignal>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        var listener = (queue, channel.Writer);
        lock (_gate)
        {
            _listeners.Add(listener);
        }

        try
        {
            // Work that arrived before the worker started listening must not be missed.
            channel.Writer.TryWrite(new QueueSignal(queue));
            await foreach (var signal in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return signal;
            }
        }
        finally
        {
            lock (_gate)
            {
                _listeners.Remove(listener);
            }
        }
    }

    /// <summary>
    /// The next job to lease: the highest priority first; within a priority, the fair-share key after the
    /// one served last, so that one busy workspace does not starve the others; within a key, the oldest.
    /// </summary>
    private Entry? Next(LeaseRequest request, DateTimeOffset now)
    {
        var ready = _entries
            .Where(entry => entry.Job.Queue == request.Queue
                && entry.DeadLetterReason is null
                && entry.VisibleAt <= now
                && !entry.IsLeased(now)
                && (request.FairShareKey is null || entry.Job.FairShareKey == request.FairShareKey))
            .ToArray();
        if (ready.Length == 0)
        {
            return null;
        }

        var top = ready.Max(entry => entry.Priority);
        var candidates = ready.Where(entry => entry.Priority == top).ToArray();
        var keys = candidates.Select(entry => entry.Job.FairShareKey ?? string.Empty).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var last = _lastServedKey.GetValueOrDefault(request.Queue) ?? string.Empty;
        var key = Array.Find(keys, candidate => string.CompareOrdinal(candidate, last) > 0) ?? keys[0];

        return candidates.Where(entry => (entry.Job.FairShareKey ?? string.Empty) == key).MinBy(entry => entry.Sequence);
    }

    private Entry? DeadEntry(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            ? _entries.Find(entry => entry.Sequence == sequence && entry.DeadLetterReason is not null)
            : null;

    private Entry Held(LeaseToken token, DateTimeOffset now) =>
        _entries.Find(entry => entry.Token == token && entry.IsLeased(now))
            ?? throw new PermanentPortException("The lease is no longer held: it expired, or the job was completed or given back.");

    // A delayed job wakes the workers when it falls due, as a polling queue would find it then. The system's timers count
    // whole milliseconds and may fire before the instant asked for: a wake before the job is due would find nothing to
    // lease and would be the last, so a timer that fires early is set again for what is left (D-R1-68).
    private void SignalWhenDue(string queue, DateTimeOffset due)
    {
        var wait = due - _timeProvider.GetUtcNow();
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        lock (_gate)
        {
            // Made disarmed and armed once it is known, so that its callback never runs before the variable is set.
            ITimer? timer = null;
            timer = _timeProvider.CreateTimer(
                _ =>
                {
                    lock (_gate)
                    {
                        _timers.Remove(timer!);
                    }

                    timer!.Dispose();
                    if (due > _timeProvider.GetUtcNow())
                    {
                        SignalWhenDue(queue, due);
                    }
                    else
                    {
                        Signal(queue);
                    }
                },
                null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
            _timers.Add(timer);
            timer.Change(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
        }
    }

    private void Signal(string queue)
    {
        ChannelWriter<QueueSignal>[] writers;
        lock (_gate)
        {
            writers = [.. _listeners.Where(listener => listener.Queue == queue).Select(listener => listener.Writer)];
        }

        foreach (var writer in writers)
        {
            writer.TryWrite(new QueueSignal(queue));
        }
    }

    private sealed class Entry(JobEnvelope job, long sequence)
    {
        public JobEnvelope Job { get; } = job;

        public long Sequence { get; } = sequence;

        public int Priority { get; init; }

        public string? DeduplicationKey { get; init; }

        public DateTimeOffset VisibleAt { get; set; }

        public int Attempt { get; set; }

        public LeaseToken? Token { get; set; }

        public DateTimeOffset? LeasedUntil { get; set; }

        public string? DeadLetterReason { get; set; }

        public DateTimeOffset EnqueuedAt { get; init; }

        public DateTimeOffset? DeadAt { get; set; }

        public bool IsLeased(DateTimeOffset now) => Token is not null && LeasedUntil > now;
    }
}
