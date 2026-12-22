using PrismRag.SharedKernel;

namespace PrismRag.Testing.Infrastructure;

/// <summary>Thrown when something a test waited for did not happen in time.</summary>
public sealed class EventuallyException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EventuallyException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public EventuallyException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public EventuallyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Waits for something that happens a little later: a background worker that picks a job up, an event that
/// is delivered. It polls instead of sleeping for a fixed time, so a test is as fast as the code under test
/// and fails with a clear message when the thing never happens.
/// </summary>
public static class Eventually
{
    /// <summary>
    /// The time to wait unless told otherwise: a minute. A wait ends as soon as its condition holds, so the bound only says
    /// how long a busy machine may take; at ten seconds, runs and child runs that pass alone failed under load (D-R1-21).
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(1);

    /// <summary>Waits until the condition holds.</summary>
    /// <param name="condition">What must become true.</param>
    /// <param name="because">What was waited for, to finish the sentence "Timed out waiting for …".</param>
    /// <param name="timeout">How long to wait.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="EventuallyException">The condition did not hold in time.</exception>
    public static async Task BecomesTrueAsync(Func<Task<bool>> condition, string because, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);

        var limit = timeout ?? DefaultTimeout;
        var started = TimeProvider.System.GetTimestamp();
        var pause = TimeSpan.FromMilliseconds(5);

        while (!await condition().ConfigureAwait(false))
        {
            if (TimeProvider.System.GetElapsedTime(started) >= limit)
            {
                throw new EventuallyException($"Timed out after {limit.TotalSeconds:0.#} s waiting for {because}.");
            }

            await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
            pause = TimeSpan.FromMilliseconds(Math.Min(pause.TotalMilliseconds * 2, 200));
        }
    }

    /// <summary>Waits until the condition holds.</summary>
    public static Task BecomesTrueAsync(Func<bool> condition, string because, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return BecomesTrueAsync(() => Task.FromResult(condition()), because, timeout, cancellationToken);
    }
}

/// <summary>A clock a test sets and moves. For code that takes <see cref="IClock"/>.</summary>
public sealed class FakeClock(DateTimeOffset? start = null) : IClock
{
    private readonly Lock _gate = new();
    private DateTimeOffset _now = start ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <inheritdoc />
    public DateTimeOffset UtcNow
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    /// <summary>Moves the clock forward.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The time is negative: a clock does not run backwards.</exception>
    public void Advance(TimeSpan by)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(by, TimeSpan.Zero);
        lock (_gate)
        {
            _now += by;
        }
    }

    /// <summary>Sets the clock to an instant, normalised to UTC.</summary>
    public void Set(DateTimeOffset instant)
    {
        lock (_gate)
        {
            _now = instant.ToUniversalTime();
        }
    }
}
