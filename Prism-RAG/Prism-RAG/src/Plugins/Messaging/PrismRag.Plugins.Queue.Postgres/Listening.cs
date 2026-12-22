using Npgsql;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// The one connection of this process that listens on a channel, shared by every waiter of the channel (D-R1-56). A
/// connection for each waiter held one database connection for each subscription and worker loop of each host, which
/// exhausted a server's connections as subscriptions were added. The connection is opened by the first waiter and kept
/// until the plugin's database is disposed; when it breaks it is opened again after the poll interval, and the waiters
/// look for work after their interval meanwhile, as they do without a notification.
/// </summary>
internal sealed class ChannelListener : IAsyncDisposable, IDisposable
{
    private readonly QueueDatabase _database;
    private readonly string _channel;
    private readonly Lock _gate = new();
    private readonly List<Listening> _waiters = [];
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _loop;

    public ChannelListener(QueueDatabase database, string channel)
    {
        _database = database;
        _channel = channel;
    }

    /// <summary>The waiters registered now; for tests.</summary>
    internal int Waiters
    {
        get
        {
            lock (_gate)
            {
                return _waiters.Count;
            }
        }
    }

    /// <summary>
    /// Registers a waiter, and returns once the channel is listened to, so that a notification sent after this returns is
    /// not missed. Throws what opening the connection threw, when it failed.
    /// </summary>
    public async Task<Listening> StartAsync(CancellationToken cancellationToken)
    {
        var waiter = new Listening(this);
        Task listening;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stop.IsCancellationRequested, this);
            _waiters.Add(waiter);
            _loop ??= Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
            listening = _listening.Task;
        }

        try
        {
            await listening.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Remove(waiter);
            throw;
        }

        return waiter;
    }

    /// <summary>Takes a waiter off the channel.</summary>
    public void Remove(Listening waiter)
    {
        lock (_gate)
        {
            _waiters.Remove(waiter);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            loop = _loop;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        if (loop is not null)
        {
            await loop.ConfigureAwait(false);
        }

        _stop.Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The loop ends on its own once cancelled; its connection is disposed as it ends.
        _stop.Cancel();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TaskCompletionSource listening;
            lock (_gate)
            {
                if (_listening.Task.IsCompleted)
                {
                    _listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                listening = _listening;
            }

            try
            {
                var connection = _database.CreateListener();
                await using (connection.ConfigureAwait(false))
                {
                    connection.Notification += (_, notification) => Deliver(notification.Payload);
                    await connection.OpenAsync(stop).ConfigureAwait(false);
                    var listen = new NpgsqlCommand($"LISTEN {_channel}", connection);
                    await using (listen.ConfigureAwait(false))
                    {
                        await listen.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
                    }

                    listening.TrySetResult();
                    while (!stop.IsCancellationRequested)
                    {
                        await connection.WaitAsync(stop).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (!stop.IsCancellationRequested)
            {
                // The waiters that wait for the channel to be listened to are told why it is not; the others look for work after
                // their interval until it is listened to again.
                listening.TrySetException(exception);
                _ = listening.Task.Exception;
                try
                {
                    await Task.Delay(_database.Options.PollInterval, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        lock (_gate)
        {
            _listening.TrySetException(new ObjectDisposedException(nameof(ChannelListener)));
            _ = _listening.Task.Exception;
        }
    }

    private void Deliver(string payload)
    {
        Listening[] waiters;
        lock (_gate)
        {
            waiters = [.. _waiters];
        }

        foreach (var waiter in waiters)
        {
            waiter.Deliver(payload);
        }
    }
}

/// <summary>A waiter on a channel: tells when a notification with a given payload arrives (<see cref="ChannelListener"/>).</summary>
internal sealed class Listening : IAsyncDisposable
{
    private readonly ChannelListener _channel;
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Listening(ChannelListener channel) => _channel = channel;

    /// <summary>A waiter on the channel, which is listened to when this returns.</summary>
    public static Task<Listening> StartAsync(QueueDatabase database, string channel, CancellationToken cancellationToken) =>
        database.Listener(channel).StartAsync(cancellationToken);

    /// <summary>Waits until a notification with the payload arrives or the time runs out. True for a notification.</summary>
    public async Task<bool> WaitAsync(string payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            Task arrived;
            lock (_gate)
            {
                if (_pending.Remove(payload))
                {
                    return true;
                }

                arrived = _arrived.Task;
            }

            var left = deadline - Environment.TickCount64;
            if (left <= 0)
            {
                return false;
            }

            try
            {
                await arrived.WaitAsync(TimeSpan.FromMilliseconds(left), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The time ran out; the loop answers whether the payload came at the last moment.
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _channel.Remove(this);
        return ValueTask.CompletedTask;
    }

    internal void Deliver(string payload)
    {
        TaskCompletionSource arrived;
        lock (_gate)
        {
            _pending.Add(payload);
            arrived = _arrived;
            _arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        arrived.TrySetResult();
    }
}
