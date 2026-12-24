using Microsoft.Extensions.Logging;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>What the pool can say about its health.</summary>
/// <param name="Size">The most processes at a time.</param>
/// <param name="Running">The processes running now, leased or idle.</param>
/// <param name="Idle">The processes waiting for an operation.</param>
/// <param name="LastStartFailure">Why the last start failed, when it did and no start has succeeded since.</param>
public sealed record ParserHostPoolHealth(int Size, int Running, int Idle, string? LastStartFailure);

/// <summary>
/// A bounded pool of parser host processes (design document 05, section 5.3). A lease gives a healthy process, starting
/// one when none is idle; returning it keeps it for the next operation unless it failed, has ended, or has run the
/// operations it may run, in which case it is stopped and the next lease starts a fresh one.
/// </summary>
public sealed partial class ParserHostPool : IAsyncDisposable, IDisposable
{
    private readonly IParserHostChildFactory _factory;
    private readonly ParserHostOptions _options;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _slots;
    private readonly Stack<IParserHostChild> _idle = new();
    private readonly Lock _lock = new();
    private int _running;
    private string? _lastStartFailure;
    private bool _disposed;

    /// <summary>Creates the pool. No process starts before the first lease.</summary>
    public ParserHostPool(IParserHostChildFactory factory, ParserHostOptions options, ILogger<ParserHostPool> logger)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.PoolSize, 1, nameof(options));
        _factory = factory;
        _options = options;
        _logger = logger;
        _slots = new SemaphoreSlim(options.PoolSize, options.PoolSize);
    }

    /// <summary>The state of the pool.</summary>
    public ParserHostPoolHealth Health
    {
        get
        {
            lock (_lock)
            {
                return new ParserHostPoolHealth(_options.PoolSize, _running, _idle.Count, _lastStartFailure);
            }
        }
    }

    /// <summary>Waits for a free slot and gives a healthy process. Dispose the lease to give it back.</summary>
    /// <exception cref="ParserHostFaultException">No process could be started.</exception>
    public async Task<ParserHostLease> LeaseAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (TakeIdle() is { } idle)
            {
                if (idle.IsHealthy)
                {
                    return new ParserHostLease(this, idle);
                }

                await StopAsync(idle).ConfigureAwait(false);
            }

            IParserHostChild started;
            try
            {
                started = await _factory.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ParserHostFaultException exception)
            {
                lock (_lock)
                {
                    _lastStartFailure = exception.Message;
                }

                throw;
            }

            lock (_lock)
            {
                _running++;
                _lastStartFailure = null;
            }

            return new ParserHostLease(this, started);
        }
        catch
        {
            lock (_lock)
            {
                if (!_disposed)
                {
                    _slots.Release();
                }
            }

            throw;
        }
    }

    /// <summary>Stops every idle process; a leased one is stopped when it is returned.</summary>
    public async ValueTask DisposeAsync()
    {
        List<IParserHostChild> idle;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            idle = [.. _idle];
            _idle.Clear();
        }

        await Task.WhenAll(idle.Select(child => StopAsync(child).AsTask())).ConfigureAwait(false);
        _slots.Dispose();
    }

    /// <summary>
    /// Stops every idle process, for a container that is disposed synchronously. Stopping a process asks it to exit and
    /// waits for it a moment, so this blocks for as long.
    /// </summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    internal async ValueTask ReturnAsync(IParserHostChild child, bool faulted, CancellationToken cancellationToken)
    {
        try
        {
            var keep = !faulted && child.IsHealthy && child.RequestsServed < _options.RecycleAfterDocuments;
            lock (_lock)
            {
                if (keep && !_disposed)
                {
                    _idle.Push(child);
                    return;
                }
            }

            if (!faulted && child.IsHealthy)
            {
                LogRecycled(_logger, child.ProcessId, child.RequestsServed);
            }

            await StopAsync(child).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                // After the pool is disposed, nothing waits for a slot.
                if (!_disposed)
                {
                    _slots.Release();
                }
            }
        }
    }

    private IParserHostChild? TakeIdle()
    {
        lock (_lock)
        {
            return _idle.Count > 0 ? _idle.Pop() : null;
        }
    }

    private async ValueTask StopAsync(IParserHostChild child)
    {
        lock (_lock)
        {
            _running--;
        }

        await child.DisposeAsync().ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Parser host {ProcessId} is replaced after {Requests} operations.")]
    private static partial void LogRecycled(ILogger logger, int processId, int requests);
}

/// <summary>A process of the pool, leased for one operation.</summary>
public sealed class ParserHostLease : IAsyncDisposable
{
    private readonly ParserHostPool _pool;
    private bool _faulted;
    private bool _returned;

    internal ParserHostLease(ParserHostPool pool, IParserHostChild child)
    {
        _pool = pool;
        Child = child;
    }

    /// <summary>The process.</summary>
    public IParserHostChild Child { get; }

    /// <summary>Says that the process failed, so that it is stopped instead of kept.</summary>
    public void MarkFaulted() => _faulted = true;

    /// <summary>Gives the process back to the pool.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_returned)
        {
            return;
        }

        _returned = true;
        await _pool.ReturnAsync(Child, _faulted, CancellationToken.None).ConfigureAwait(false);
    }
}

/// <summary>
/// Remembers the inputs that made a parser host fail (FR-PARSE-040): the first failure on an input is taken as the
/// process's and may pass, the second within <see cref="ParserHostOptions.PoisonMemory"/> as the input's.
/// </summary>
/// <param name="time">The clock.</param>
/// <param name="options">How long a failure is remembered.</param>
public sealed class PoisonInputTracker(TimeProvider time, ParserHostOptions options)
{
    /// <summary>The most inputs remembered; the oldest are forgotten first.</summary>
    public const int Capacity = 10_000;

    private readonly Dictionary<string, (int Count, DateTimeOffset Last)> _faults = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>Records a failure on an input and returns how many it has had, this one included.</summary>
    public int RecordFault(string input)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);
        var now = time.GetUtcNow();
        lock (_lock)
        {
            var count = _faults.TryGetValue(input, out var known) && now - known.Last <= options.PoisonMemory ? known.Count + 1 : 1;
            _faults[input] = (count, now);
            if (_faults.Count > Capacity)
            {
                foreach (var stale in _faults.OrderBy(entry => entry.Value.Last).Take(_faults.Count - Capacity).Select(entry => entry.Key).ToList())
                {
                    _faults.Remove(stale);
                }
            }

            return count;
        }
    }

    /// <summary>The failures remembered for an input.</summary>
    public int FaultsOf(string input)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);
        lock (_lock)
        {
            return _faults.TryGetValue(input, out var known) && time.GetUtcNow() - known.Last <= options.PoisonMemory ? known.Count : 0;
        }
    }
}
