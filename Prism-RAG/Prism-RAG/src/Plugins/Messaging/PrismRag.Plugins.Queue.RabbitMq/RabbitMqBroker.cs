using System.Text;
using RabbitMQ.Client;

namespace PrismRag.Plugins.Queue.RabbitMq;

/// <summary>
/// The one connection the job queue and the event bus share, the channel they publish on (with publisher
/// confirmations, so a publish returns once the broker has the message), and the two exchanges: a topic exchange for
/// the jobs' signals, routed by queue, and a fanout exchange for the events. A channel of its own is made for each
/// listener and each subscription. The client reconnects by itself after a failure.
/// </summary>
internal sealed class RabbitMqBroker(RabbitMqQueueOptions options) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _publishing = new(1, 1);
    private IConnection? _connection;
    private IChannel? _publisher;

    public RabbitMqQueueOptions Options => options;

    public string JobsExchange => options.Prefix + ".jobs";

    public string EventsExchange => options.Prefix + ".events";

    /// <summary>The routing key of a queue's signals. A queue's name may hold any character, so it is written in hexadecimal.</summary>
    public static string JobRoute(string queue) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(queue));

    /// <summary>The queue of a subscription.</summary>
    public string SubscriptionQueue(string safeName) => EventsExchange + "." + safeName;

    /// <summary>A new channel on the shared connection.</summary>
    public async Task<IChannel> ChannelAsync(CancellationToken cancellationToken)
    {
        var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.CreateChannelAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Publishes a message, and returns once the broker has confirmed it.</summary>
    public async Task PublishAsync(string exchange, string routingKey, ReadOnlyMemory<byte> body, BasicProperties properties, CancellationToken cancellationToken)
    {
        await ConnectionAsync(cancellationToken).ConfigureAwait(false);
        await _publishing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _publisher!.BasicPublishAsync(exchange, routingKey, mandatory: false, properties, body, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _publishing.Release();
        }
    }

    /// <summary>The connection, made on first use with the exchanges in place.</summary>
    public async Task<IConnection> ConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { } ready && _publisher is not null)
        {
            return ready;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection is { } made && _publisher is not null)
            {
                return made;
            }

            var factory = new ConnectionFactory { Uri = options.Url, ClientProvidedName = "prismrag", AutomaticRecoveryEnabled = true, TopologyRecoveryEnabled = true };
            if (options.PasswordFile is { Length: > 0 } file)
            {
                factory.Password = (await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)).Trim();
            }

            var connection = _connection ??= await factory.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
            var publisher = await connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), cancellationToken).ConfigureAwait(false);
            await publisher.ExchangeDeclareAsync(JobsExchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            await publisher.ExchangeDeclareAsync(EventsExchange, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: cancellationToken).ConfigureAwait(false);
            _publisher = publisher;
            return connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_publisher is { } publisher)
        {
            await publisher.DisposeAsync().ConfigureAwait(false);
        }

        if (_connection is { } connection)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
        _publishing.Dispose();
    }
}
