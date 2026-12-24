using System.Text;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace PrismRag.Plugins.Queue.Nats;

/// <summary>
/// The connection the job queue and the event bus share, and the two streams they use: one in memory for the jobs'
/// signals, which matter only while they are fresh, and one on disk for the events, which wait for their
/// subscriptions. Both are made, or brought to the settings, when the connection is first used.
/// </summary>
internal sealed class NatsBroker(NatsQueueOptions options) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NatsConnection? _connection;
    private INatsJSContext? _jetStream;

    public NatsQueueOptions Options => options;

    public string JobsStream => options.Prefix.ToUpperInvariant() + "_JOBS";

    public string EventsStream => options.Prefix.ToUpperInvariant() + "_EVENTS";

    public string EventsSubject => options.Prefix + ".events";

    /// <summary>The subject of a queue's signals. A queue's name may hold any character, so it is written in hexadecimal.</summary>
    public string JobSubject(string queue) => options.Prefix + ".jobs." + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(queue));

    /// <summary>The connection, made on first use.</summary>
    public async Task<NatsConnection> ConnectionAsync(CancellationToken cancellationToken)
    {
        await JetStreamAsync(cancellationToken).ConfigureAwait(false);
        return _connection!;
    }

    /// <summary>JetStream, with the plugin's streams in place.</summary>
    public async Task<INatsJSContext> JetStreamAsync(CancellationToken cancellationToken)
    {
        if (_jetStream is { } ready)
        {
            return ready;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_jetStream is { } made)
            {
                return made;
            }

            var connection = _connection ??= new NatsConnection(Describe());
            await connection.ConnectAsync().ConfigureAwait(false);
            var jetStream = new NatsJSContext(connection);
            await jetStream.CreateOrUpdateStreamAsync(
                new StreamConfig(JobsStream, [options.Prefix + ".jobs.>"])
                {
                    Storage = StreamConfigStorage.Memory,
                    Retention = StreamConfigRetention.Limits,
                    MaxAge = TimeSpan.FromMinutes(5),
                    NumReplicas = options.Replicas,
                },
                cancellationToken).ConfigureAwait(false);
            await jetStream.CreateOrUpdateStreamAsync(
                new StreamConfig(EventsStream, [EventsSubject])
                {
                    Storage = StreamConfigStorage.File,
                    Retention = StreamConfigRetention.Interest,
                    MaxAge = options.EventRetention,
                    DuplicateWindow = TimeSpan.FromMinutes(2),
                    NumReplicas = options.Replicas,
                },
                cancellationToken).ConfigureAwait(false);
            return _jetStream = jetStream;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is { } connection)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    internal NatsOpts Describe()
    {
        var auth = NatsAuthOpts.Default;
        if (options.CredentialsFile is { Length: > 0 } credentials)
        {
            auth = auth with { CredsFile = credentials };
        }
        else if (options.Username is { Length: > 0 } user)
        {
            auth = auth with { Username = user, Password = options.PasswordFile is { Length: > 0 } file ? File.ReadAllText(file).Trim() : null };
        }

        return NatsOpts.Default with { Url = options.Url.OriginalString, Name = "prismrag", AuthOpts = auth, ConnectTimeout = options.ConnectTimeout };
    }
}
