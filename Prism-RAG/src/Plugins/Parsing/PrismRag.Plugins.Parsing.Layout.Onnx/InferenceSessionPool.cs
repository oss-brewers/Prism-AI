using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>
/// A bounded pool of the sessions of one model (design document 05, section 6.3): at most <c>size</c> sessions run at
/// once; a session is opened on first use, kept while it is used, and every idle session is released once the model has
/// not been used for the idle time, to return its memory. The next use opens one again.
/// </summary>
/// <typeparam name="TSession">The session, normally an ONNX Runtime <see cref="InferenceSession"/>.</typeparam>
public sealed class InferenceSessionPool<TSession> : IDisposable
    where TSession : class, IDisposable
{
    private readonly Func<TSession> _open;
    private readonly TimeSpan _idle;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _slots;
    private readonly Stack<TSession> _free = new();
    private readonly Lock _lock = new();
    private readonly ITimer? _timer;
    private long _lastUse;
    private int _leased;
    private int _opened;
    private bool _disposed;

    /// <summary>Creates the pool. Nothing is opened before the first lease.</summary>
    /// <param name="open">Opens a session.</param>
    /// <param name="size">The most sessions at once.</param>
    /// <param name="idleUnload">How long the model may go unused before its sessions are released; zero or less keeps them.</param>
    /// <param name="time">The clock.</param>
    public InferenceSessionPool(Func<TSession> open, int size, TimeSpan idleUnload, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        _open = open;
        _idle = idleUnload;
        _time = time;
        _slots = new SemaphoreSlim(size, size);
        _lastUse = time.GetTimestamp();
        if (idleUnload > TimeSpan.Zero)
        {
            var period = idleUnload / 4;
            _timer = time.CreateTimer(_ => UnloadIfIdle(), null, period, period);
        }
    }

    /// <summary>The sessions open now, in use or idle.</summary>
    public int Loaded
    {
        get
        {
            lock (_lock)
            {
                return _opened;
            }
        }
    }

    /// <summary>Waits for a free slot and gives a session, opening one when none is idle. Dispose the lease to give it back.</summary>
    public async ValueTask<SessionLease<TSession>> LeaseAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        TSession? session = null;
        try
        {
            lock (_lock)
            {
                _leased++;
                _lastUse = _time.GetTimestamp();
                if (_free.Count > 0)
                {
                    session = _free.Pop();
                }
            }

            if (session is null)
            {
                session = _open();
                lock (_lock)
                {
                    _opened++;
                }
            }

            return new SessionLease<TSession>(session, Return);
        }
        catch
        {
            lock (_lock)
            {
                _leased--;
                if (!_disposed)
                {
                    _slots.Release();
                }
            }

            throw;
        }
    }

    /// <summary>Releases every idle session when the model has not been used for the idle time and none is leased.</summary>
    public void UnloadIfIdle()
    {
        List<TSession> released;
        lock (_lock)
        {
            if (_disposed || _leased > 0 || _free.Count == 0 || _time.GetElapsedTime(_lastUse) < _idle)
            {
                return;
            }

            released = [.. _free];
            _free.Clear();
            _opened -= released.Count;
        }

        foreach (var session in released)
        {
            session.Dispose();
        }
    }

    /// <summary>Releases the idle sessions; a leased one is released when it is given back.</summary>
    public void Dispose()
    {
        List<TSession> released;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            released = [.. _free];
            _free.Clear();
            _opened -= released.Count;
        }

        _timer?.Dispose();
        _slots.Dispose();
        foreach (var session in released)
        {
            session.Dispose();
        }
    }

    private void Return(TSession session)
    {
        bool keep;
        lock (_lock)
        {
            _leased--;
            _lastUse = _time.GetTimestamp();
            keep = !_disposed;
            if (keep)
            {
                _free.Push(session);
            }
            else
            {
                _opened--;
            }
        }

        if (!keep)
        {
            // After the pool is disposed, nothing waits for a slot.
            session.Dispose();
            return;
        }

        _slots.Release();
    }
}

/// <summary>A session of an <see cref="InferenceSessionPool{TSession}"/>, leased for one run. Dispose it to give the session back.</summary>
/// <typeparam name="TSession">The session.</typeparam>
public sealed class SessionLease<TSession> : IDisposable
    where TSession : class, IDisposable
{
    private readonly Action<TSession> _return;
    private bool _returned;

    internal SessionLease(TSession session, Action<TSession> giveBack)
    {
        Session = session;
        _return = giveBack;
    }

    /// <summary>The session.</summary>
    public TSession Session { get; }

    /// <summary>Gives the session back.</summary>
    public void Dispose()
    {
        if (_returned)
        {
            return;
        }

        _returned = true;
        _return(Session);
    }
}

/// <summary>Opens ONNX Runtime sessions the way every model of a pack is run (section 7.3 of the report of WP-0.9).</summary>
public static class InferenceSessions
{
    /// <summary>
    /// A session on the processor with the threads given, one operation at a time, every graph optimisation, the memory arena
    /// as configured, and the runtime's log held to errors, because some exports make it warn about every unused initialiser
    /// (finding 9).
    /// </summary>
    public static InferenceSession Open(string path, int threads, bool useMemoryArena)
    {
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Max(1, threads),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            EnableCpuMemArena = useMemoryArena,
        };
        return new InferenceSession(path, options);
    }

    /// <summary>The values of a float output.</summary>
    public static ReadOnlySpan<float> Floats(DisposableNamedOnnxValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return ((DenseTensor<float>)value.AsTensor<float>()).Buffer.Span;
    }
}
