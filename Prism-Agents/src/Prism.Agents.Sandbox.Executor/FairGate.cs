namespace Prism.Agents.Sandbox.Executor;

/// <summary>The executor's bound on sandboxes in use at once (design 10, section 9), with a queue that is fair between callers: when a sandbox
/// is released, the next waiter is taken from the next caller in turn, so that one caller's many requests do not keep another's waiting. A
/// request that finds the queue full, or waits longer than the queue's time limit, is told "busy" before anything is created.</summary>
internal sealed class FairGate(int capacity, int maxQueue, TimeSpan timeout, TimeProvider time)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Queue<TaskCompletionSource<bool>>> _queues = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _turns = new();
    private int _inUse;
    private int _waiting;

    /// <summary>Sandboxes in use.</summary>
    public int InUse
    {
        get
        {
            lock (_lock)
            {
                return _inUse;
            }
        }
    }

    /// <summary>Requests waiting.</summary>
    public int Waiting
    {
        get
        {
            lock (_lock)
            {
                return _waiting;
            }
        }
    }

    /// <summary>Takes a place for a caller, waiting in its turn; null when the queue is full or the wait ran out.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="ct">Cancels the wait.</param>
    /// <returns>The place, which the caller disposes of; or null for "busy".</returns>
    public async ValueTask<IDisposable?> EnterAsync(string caller, CancellationToken ct)
    {
        TaskCompletionSource<bool> waiter;
        lock (_lock)
        {
            if (_inUse < capacity && _waiting == 0)
            {
                _inUse++;
                return new Place(this);
            }

            if (_waiting >= maxQueue)
            {
                return null;
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_queues.TryGetValue(caller, out var queue))
            {
                _queues[caller] = queue = new Queue<TaskCompletionSource<bool>>();
                _turns.AddLast(caller);
            }

            queue.Enqueue(waiter);
            _waiting++;
        }

        try
        {
            await waiter.Task.WaitAsync(timeout, time, ct);
            return new Place(this);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            lock (_lock)
            {
                if (!waiter.Task.IsCompleted)
                {
                    Remove(caller, waiter);
                    if (exception is OperationCanceledException)
                    {
                        throw;
                    }

                    return null;
                }
            }

            // Granted while the wait ended: the place is the caller's, and it is given back if the caller is gone.
            if (exception is OperationCanceledException)
            {
                Release();
                throw;
            }

            return new Place(this);
        }
    }

    private void Remove(string caller, TaskCompletionSource<bool> waiter)
    {
        var queue = _queues[caller];
        var kept = queue.Where(w => !ReferenceEquals(w, waiter)).ToList();
        queue.Clear();
        foreach (var w in kept)
        {
            queue.Enqueue(w);
        }

        _waiting--;
        waiter.TrySetCanceled();
        if (queue.Count == 0)
        {
            _queues.Remove(caller);
            _turns.Remove(caller);
        }
    }

    // A released place goes to the first waiter of the caller whose turn it is, and that caller goes to the back of the turns.
    private void Release()
    {
        lock (_lock)
        {
            while (_turns.First is { } turn)
            {
                var caller = turn.Value;
                var queue = _queues[caller];
                var next = queue.Dequeue();
                _waiting--;
                _turns.RemoveFirst();
                if (queue.Count == 0)
                {
                    _queues.Remove(caller);
                }
                else
                {
                    _turns.AddLast(caller);
                }

                if (next.TrySetResult(true))
                {
                    return;
                }
            }

            _inUse--;
        }
    }

    private sealed class Place(FairGate gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
