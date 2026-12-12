using System.Collections.Concurrent;
using Npgsql;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>The plugin's connections to the database, shared by the queue, the bus, the leases and the reaper.</summary>
internal sealed class QueueDatabase : IAsyncDisposable, IDisposable
{
    /// <summary>The channel enqueuing notifies, with the queue's name as the payload.</summary>
    public const string JobsChannel = "prismrag_jobs";

    /// <summary>The channel publishing notifies, with the subscription's name as the payload.</summary>
    public const string BusChannel = "prismrag_bus";

    private readonly NpgsqlDataSource _source;
    private readonly ConcurrentDictionary<string, ChannelListener> _listeners = new(StringComparer.Ordinal);

    public QueueDatabase(QueuePostgresOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ConnectionString);
        _source = NpgsqlDataSource.Create(options.ConnectionString);
        Options = options;
    }

    public QueuePostgresOptions Options { get; }

    /// <summary>A connection that is not pooled with the others, for listening, which holds it for long.</summary>
    public NpgsqlConnection CreateListener() => new(Options.ConnectionString);

    /// <summary>The listener of a channel, one for this process, shared by every waiter (D-R1-56).</summary>
    public ChannelListener Listener(string channel) => _listeners.GetOrAdd(channel, name => new ChannelListener(this, name));

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException exception) when (exception.IsTransient)
        {
            throw new TransientPortException("The queue database cannot be reached.", exception);
        }
    }

    public NpgsqlConnection Open()
    {
        try
        {
            return _source.OpenConnection();
        }
        catch (NpgsqlException exception) when (exception.IsTransient)
        {
            throw new TransientPortException("The queue database cannot be reached.", exception);
        }
    }

    /// <summary>Runs a statement on a connection of its own and returns the number of rows it changed.</summary>
    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = Command(connection, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static NpgsqlCommand Command(NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var listener in _listeners.Values)
        {
            await listener.DisposeAsync().ConfigureAwait(false);
        }

        await _source.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        foreach (var listener in _listeners.Values)
        {
            listener.Dispose();
        }

        _source.Dispose();
    }
}
