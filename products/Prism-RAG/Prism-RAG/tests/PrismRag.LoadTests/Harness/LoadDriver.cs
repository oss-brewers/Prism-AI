using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;

namespace PrismRag.LoadTests.Harness;

/// <summary>How an operation of a load run ended.</summary>
public enum OutcomeKind
{
    /// <summary>A success.</summary>
    Ok,

    /// <summary>A 429: backpressure, not an error.</summary>
    Throttled,

    /// <summary>Another 4xx.</summary>
    ClientError,

    /// <summary>A 5xx.</summary>
    ServerError,

    /// <summary>No response: the connection failed or the operation threw.</summary>
    Exception,
}

/// <summary>Something an operation of a load run returns, with how it ended.</summary>
public interface IMeasured
{
    /// <summary>How it ended.</summary>
    Outcome Outcome { get; }
}

/// <summary>How an operation ended, and whether a refusal said when to come back.</summary>
/// <param name="Kind">How it ended.</param>
/// <param name="Status">The response's status, when there was one.</param>
/// <param name="RetryAfter">Whether a 429 carried <c>Retry-After</c>.</param>
public sealed record Outcome(OutcomeKind Kind, HttpStatusCode? Status = null, bool RetryAfter = false) : IMeasured
{
    /// <summary>A success.</summary>
    public static Outcome Ok { get; } = new(OutcomeKind.Ok, HttpStatusCode.OK);

    Outcome IMeasured.Outcome => this;

    /// <summary>The outcome of a status.</summary>
    public static Outcome FromStatus(HttpStatusCode status, bool retryAfter = false) => (int)status switch
    {
        < 400 => new Outcome(OutcomeKind.Ok, status),
        429 => new Outcome(OutcomeKind.Throttled, status, retryAfter),
        < 500 => new Outcome(OutcomeKind.ClientError, status),
        _ => new Outcome(OutcomeKind.ServerError, status),
    };

    /// <summary>The outcome of a response.</summary>
    public static Outcome FromResponse(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return FromStatus(response.StatusCode, response.Headers.RetryAfter is not null);
    }
}

/// <summary>The counts and latencies of one kind of operation. Only successes are timed.</summary>
public sealed class OperationStats
{
    private long _attempts;
    private long _succeeded;
    private long _throttled;
    private long _throttledWithRetryAfter;
    private long _clientErrors;
    private long _serverErrors;
    private long _exceptions;
    private readonly ConcurrentDictionary<string, int> _errors = new(StringComparer.Ordinal);

    /// <summary>The successes' latencies.</summary>
    public LatencyHistogram Latency { get; } = new();

    /// <summary>Every operation.</summary>
    public long Attempts => Interlocked.Read(ref _attempts);

    /// <summary>The successes.</summary>
    public long Succeeded => Interlocked.Read(ref _succeeded);

    /// <summary>The 429s.</summary>
    public long Throttled => Interlocked.Read(ref _throttled);

    /// <summary>The 429s with <c>Retry-After</c>.</summary>
    public long ThrottledWithRetryAfter => Interlocked.Read(ref _throttledWithRetryAfter);

    /// <summary>The other 4xx.</summary>
    public long ClientErrors => Interlocked.Read(ref _clientErrors);

    /// <summary>The 5xx.</summary>
    public long ServerErrors => Interlocked.Read(ref _serverErrors);

    /// <summary>The operations without a response.</summary>
    public long Exceptions => Interlocked.Read(ref _exceptions);

    /// <summary>Errors against attempts; a 429 is backpressure and not an error.</summary>
    public double ErrorRate => Attempts == 0 ? 0 : (double)(ClientErrors + ServerErrors + Exceptions) / Attempts;

    /// <summary>The first few distinct errors, for a failure to show.</summary>
    public IReadOnlyDictionary<string, int> Errors => _errors;

    internal void Record(Outcome outcome, TimeSpan elapsed, string? error)
    {
        Interlocked.Increment(ref _attempts);
        switch (outcome.Kind)
        {
            case OutcomeKind.Ok:
                Interlocked.Increment(ref _succeeded);
                Latency.Record(elapsed);
                break;
            case OutcomeKind.Throttled:
                Interlocked.Increment(ref _throttled);
                if (outcome.RetryAfter)
                {
                    Interlocked.Increment(ref _throttledWithRetryAfter);
                }

                break;
            case OutcomeKind.ClientError:
                Interlocked.Increment(ref _clientErrors);
                break;
            case OutcomeKind.ServerError:
                Interlocked.Increment(ref _serverErrors);
                break;
            default:
                Interlocked.Increment(ref _exceptions);
                break;
        }

        if (outcome.Kind is not (OutcomeKind.Ok or OutcomeKind.Throttled) && _errors.Count < 20)
        {
            _errors.AddOrUpdate(error ?? outcome.Status?.ToString() ?? outcome.Kind.ToString(), 1, (_, count) => count + 1);
        }
    }
}

/// <summary>
/// Times and counts the operations of a run by name, and reports them as the meter <c>PrismRag.LoadTests</c>, which a
/// listener or an exporter reads while the run goes on.
/// </summary>
/// <param name="timeProvider">The clock.</param>
public sealed class LoadRecorder(TimeProvider timeProvider)
{
    private static readonly Meter _meter = new("PrismRag.LoadTests");
    private static readonly Histogram<double> _duration = _meter.CreateHistogram<double>("prism.rag.load.operation.duration", "ms", "The time of a load run's successful operations.");
    private static readonly Counter<long> _operations = _meter.CreateCounter<long>("prism.rag.load.operations", "{operation}", "A load run's operations by outcome.");
    private readonly ConcurrentDictionary<string, OperationStats> _stats = new(StringComparer.Ordinal);

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; } = timeProvider;

    /// <summary>The operations recorded so far.</summary>
    public IReadOnlyDictionary<string, OperationStats> All => _stats;

    /// <summary>The stats of an operation; empty ones when it was never recorded.</summary>
    public OperationStats Stats(string operation) => _stats.GetOrAdd(operation, _ => new OperationStats());

    /// <summary>Runs an operation, times it and records how it ended; what it returned, or null when it threw.</summary>
    public async Task<T?> MeasureAsync<T>(string operation, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
        where T : class, IMeasured
    {
        ArgumentNullException.ThrowIfNull(action);
        var started = Time.GetTimestamp();
        T? result = null;
        Outcome outcome;
        string? error = null;
        try
        {
            result = await action(cancellationToken).ConfigureAwait(false);
            outcome = result.Outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            outcome = new Outcome(OutcomeKind.Exception);
            error = $"{exception.GetType().Name}: {exception.Message}";
        }

        Record(operation, outcome, Time.GetElapsedTime(started), error);
        return result;
    }

    /// <summary>Records an operation timed elsewhere.</summary>
    public void Record(string operation, Outcome outcome, TimeSpan elapsed, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        Stats(operation).Record(outcome, elapsed, error);
        var tags = new TagList { { "operation", operation }, { "outcome", outcome.Kind.ToString() } };
        _operations.Add(1, tags);
        if (outcome.Kind == OutcomeKind.Ok)
        {
            _duration.Record(elapsed.TotalMilliseconds, tags);
        }
    }
}

/// <summary>How long a closed-loop phase runs: a number of iterations a user, or a time.</summary>
/// <param name="Iterations">The iterations of each user, when bounded by count.</param>
/// <param name="Duration">The time, when bounded by time.</param>
public sealed record LoadPhase(long? Iterations, TimeSpan? Duration)
{
    /// <summary>Each user runs the step this many times.</summary>
    public static LoadPhase ForIterations(long iterations) => new(iterations, null);

    /// <summary>Each user runs the step until the time is up.</summary>
    public static LoadPhase ForDuration(TimeSpan duration) => new(null, duration);
}

/// <summary>What an open-loop phase offered, started and shed.</summary>
/// <param name="Offered">The arrivals of the schedule.</param>
/// <param name="Started">The arrivals that found a free slot.</param>
/// <param name="Shed">The arrivals that found none.</param>
public sealed record OpenLoopResult(long Offered, long Started, long Shed);

/// <summary>
/// Runs a step for many users at once: closed loop (each user runs its next step when the last ends) for latency at a
/// given concurrency, or open loop (arrivals on a schedule whatever the responses) for a rate such as a burst.
/// </summary>
public static class LoadDriver
{
    /// <summary>Runs the step for each user until the phase ends.</summary>
    public static async Task RunClosedLoopAsync(int users, LoadPhase phase, Func<int, long, CancellationToken, Task> step, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(timeProvider);
        var started = timeProvider.GetTimestamp();
        bool Running(long iteration) => phase.Iterations is { } iterations ? iteration < iterations : timeProvider.GetElapsedTime(started) < phase.Duration;
        await Task.WhenAll(Enumerable.Range(0, users).Select(user => Task.Run(
            async () =>
            {
                for (long iteration = 0; Running(iteration) && !cancellationToken.IsCancellationRequested; iteration++)
                {
                    await step(user, iteration, cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken))).ConfigureAwait(false);
    }

    /// <summary>
    /// Offers arrivals at the rate given for the time given, each run in a slot of its own while one is free and shed
    /// otherwise; then waits for the started ones.
    /// </summary>
    /// <param name="perSecond">The arrival rate.</param>
    /// <param name="duration">How long arrivals are offered.</param>
    /// <param name="maxInFlight">The slots.</param>
    /// <param name="step">The work of an arrival, given its number.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <param name="whenOffered">Called once every arrival was offered, before the started ones are awaited.</param>
    public static async Task<OpenLoopResult> RunOpenLoopAsync(double perSecond, TimeSpan duration, int maxInFlight, Func<long, CancellationToken, Task> step, TimeProvider timeProvider, CancellationToken cancellationToken, Action? whenOffered = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(timeProvider);
        using var slots = new SemaphoreSlim(maxInFlight, maxInFlight);
        var running = new List<Task>();
        long offered = 0, started = 0, shed = 0;
        var begun = timeProvider.GetTimestamp();
        var total = (long)Math.Floor(perSecond * duration.TotalSeconds);
        while (offered < total && !cancellationToken.IsCancellationRequested)
        {
            // Every arrival whose time has come is offered now: the schedule holds however coarse the timer is.
            var due = Math.Min(total, (long)Math.Floor(timeProvider.GetElapsedTime(begun).TotalSeconds * perSecond) + 1);
            for (; offered < due; offered++)
            {
                if (slots.Wait(0, CancellationToken.None))
                {
                    started++;
                    var number = offered;
                    running.Add(Task.Run(
                        async () =>
                        {
                            try
                            {
                                await step(number, cancellationToken).ConfigureAwait(false);
                            }
                            finally
                            {
                                slots.Release();
                            }
                        },
                        CancellationToken.None));
                }
                else
                {
                    shed++;
                }
            }

            var next = TimeSpan.FromSeconds(offered / perSecond) - timeProvider.GetElapsedTime(begun);
            if (next > TimeSpan.Zero)
            {
                await Task.Delay(next, timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

        whenOffered?.Invoke();
        await Task.WhenAll(running).ConfigureAwait(false);
        return new OpenLoopResult(offered, started, shed);
    }
}

/// <summary>An event of a server-sent event stream.</summary>
/// <param name="Id">Its id; 0 when it had none.</param>
/// <param name="Type">Its type.</param>
/// <param name="Data">Its data.</param>
public sealed record ServerSentEvent(long Id, string Type, string Data);

/// <summary>Reads a server-sent event stream as the platform writes it, comments and heartbeats left out.</summary>
public static class SseReader
{
    /// <summary>The events of the stream, each as soon as its blank line arrives.</summary>
    public static async IAsyncEnumerable<ServerSentEvent> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        long id = 0;
        string? type = null;
        var data = new StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                if (type is not null || data.Length > 0)
                {
                    yield return new ServerSentEvent(id, type ?? "message", data.ToString());
                }

                id = 0;
                type = null;
                data.Clear();
            }
            else if (line.StartsWith("id:", StringComparison.Ordinal))
            {
                id = long.Parse(line[3..].Trim(), CultureInfo.InvariantCulture);
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                type = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data.Append(line[5..].TrimStart());
            }
        }
    }
}
