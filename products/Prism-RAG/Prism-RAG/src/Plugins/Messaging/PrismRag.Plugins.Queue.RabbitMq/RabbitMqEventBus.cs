using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace PrismRag.Plugins.Queue.RabbitMq;

/// <summary>
/// The event bus on RabbitMQ. An event is published once to the fanout exchange, which puts it in the durable queue
/// of every subscription; the hosts that subscribe under one name consume from that queue, so they share its events. A
/// handler that fails has the event put in the subscription's delay queue with the wait before its next delivery, from
/// which the broker returns it when the wait is over, so a failing event does not hold up the others; after a number of
/// deliveries it is given up. The broker removes a subscription's queues when no host has used them for a day.
/// </summary>
internal sealed partial class RabbitMqEventBus(RabbitMqBroker broker, ILogger<RabbitMqEventBus> logger) : IEventBus
{
    private const string DeliveryHeader = "x-prismrag-delivery";

    private readonly ConcurrentDictionary<Subscription, Task> _subscriptions = new();

    private RabbitMqBroker Broker => broker;

    private ILogger Logger => logger;

    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // A subscription made in this host before the event was published receives it.
        await Task.WhenAll(_subscriptions.Values).WaitAsync(cancellationToken).ConfigureAwait(false);
        await broker.PublishAsync(
            broker.EventsExchange,
            string.Empty,
            BrokerEvents.Encode(integrationEvent),
            new BasicProperties { Persistent = true, ContentType = "application/json", MessageId = integrationEvent.Id },
            cancellationToken).ConfigureAwait(false);
    }

    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription);
        ArgumentNullException.ThrowIfNull(handler);
        var made = new Subscription(this, broker.SubscriptionQueue(BrokerNames.Safe(subscription)), handler);
        _subscriptions[made] = made.Ready;
        return made;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The handler of the subscription {Subscription} failed on the event {EventId} (delivery {Delivery}); it is delivered again later.")]
    private static partial void LogHandlerFailed(ILogger logger, string subscription, string eventId, int delivery, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The subscription {Subscription} lost its channel; it reads again shortly.")]
    private static partial void LogConsumeFailed(ILogger logger, string subscription, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The subscription {Subscription} received a message that is not an event; it is set aside.")]
    private static partial void LogUnreadable(ILogger logger, string subscription, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "The subscription {Subscription} gave up the event {EventId} after {Delivery} deliveries.")]
    private static partial void LogGivenUp(ILogger logger, string subscription, string eventId, int delivery);

    private sealed class Subscription : IAsyncDisposable
    {
        private readonly RabbitMqEventBus _bus;
        private readonly string _queue;
        private readonly Func<IntegrationEvent, CancellationToken, Task> _handler;
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _loop;

        public Subscription(RabbitMqEventBus bus, string queue, Func<IntegrationEvent, CancellationToken, Task> handler)
        {
            _bus = bus;
            _queue = queue;
            _handler = handler;
            _loop = Task.Run(async () =>
            {
                try
                {
                    await RunAsync(_stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    // Whatever ended the loop, a publish does not wait for this subscription any longer.
                    _ready.TrySetResult();
                }
            });
        }

        /// <summary>Done when the subscription's queue exists, or when making it failed, so that a publish never waits for good.</summary>
        public Task Ready => _ready.Task;

        private string DelayQueue => _queue + ".delay";

        public async ValueTask DisposeAsync()
        {
            _bus._subscriptions.TryRemove(this, out _);
            _ready.TrySetResult();
            await _stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The loop ended with the subscription.
            }

            _stop.Dispose();
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            var options = _bus.Broker.Options;
            var expires = (long)options.SubscriptionInactivity.TotalMilliseconds;
            while (!cancellationToken.IsCancellationRequested)
            {
                IChannel? channel = null;
                try
                {
                    channel = await _bus.Broker.ChannelAsync(cancellationToken).ConfigureAwait(false);
                    await channel.QueueDeclareAsync(_queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?> { ["x-expires"] = expires }, cancellationToken: cancellationToken).ConfigureAwait(false);
                    await channel.QueueDeclareAsync(
                        DelayQueue,
                        durable: true,
                        exclusive: false,
                        autoDelete: false,
                        new Dictionary<string, object?> { ["x-expires"] = expires, ["x-dead-letter-exchange"] = string.Empty, ["x-dead-letter-routing-key"] = _queue },
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    await channel.QueueBindAsync(_queue, _bus.Broker.EventsExchange, string.Empty, cancellationToken: cancellationToken).ConfigureAwait(false);
                    await channel.BasicQosAsync(0, (ushort)options.Prefetch, global: false, cancellationToken).ConfigureAwait(false);
                    _ready.TrySetResult();
                    var consumer = new AsyncEventingBasicConsumer(channel);
                    var held = channel;
                    consumer.ReceivedAsync += (_, delivered) => HandleAsync(held, delivered, cancellationToken);
                    await channel.BasicConsumeAsync(_queue, autoAck: false, consumer, cancellationToken).ConfigureAwait(false);
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is RabbitMQClientException or OperationInterruptedException or BrokerUnreachableException or AlreadyClosedException or IOException or TimeoutException)
                {
                    _ready.TrySetResult();
                    LogConsumeFailed(_bus.Logger, _queue, exception);
                    await Task.Delay(options.EventRetryDelay, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (cancellationToken.IsCancellationRequested && exception is RabbitMQClientException or OperationInterruptedException or BrokerUnreachableException or AlreadyClosedException or IOException or TimeoutException)
                {
                    // Stopped while connecting (D-R1-59): a connect refused at once can fail after the stop without seeing the
                    // token. The failure belongs to the subscription that is ending, and its disposal must not throw it.
                    return;
                }
                finally
                {
                    if (channel is not null)
                    {
                        await channel.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivered, CancellationToken cancellationToken)
        {
            IntegrationEvent integrationEvent;
            try
            {
                integrationEvent = BrokerEvents.Decode(delivered.Body.Span);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
            {
                LogUnreadable(_bus.Logger, _queue, exception);
                await channel.BasicRejectAsync(delivered.DeliveryTag, requeue: false, cancellationToken).ConfigureAwait(false);
                return;
            }

            try
            {
                await _handler(integrationEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                var delivery = Delivery(delivered.BasicProperties);
                LogHandlerFailed(_bus.Logger, _queue, integrationEvent.Id, delivery, exception);
                var options = _bus.Broker.Options;
                if (delivery >= options.EventMaximumDeliveries)
                {
                    LogGivenUp(_bus.Logger, _queue, integrationEvent.Id, delivery);
                }
                else
                {
                    var delay = BrokerNames.Backoff(delivery, options.EventRetryDelay, options.EventMaximumRetryDelay);
                    await _bus.Broker.PublishAsync(
                        string.Empty,
                        DelayQueue,
                        delivered.Body.ToArray(),
                        new BasicProperties
                        {
                            Persistent = true,
                            ContentType = "application/json",
                            MessageId = integrationEvent.Id,
                            Expiration = ((long)delay.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
                            Headers = new Dictionary<string, object?> { [DeliveryHeader] = delivery + 1 },
                        },
                        cancellationToken).ConfigureAwait(false);
                }
            }

            // The event is handled, given up, or waiting in the delay queue: this delivery of it is done.
            await channel.BasicAckAsync(delivered.DeliveryTag, multiple: false, cancellationToken).ConfigureAwait(false);
        }

        private static int Delivery(IReadOnlyBasicProperties properties) =>
            properties.Headers?.TryGetValue(DeliveryHeader, out var value) == true && value is int number ? number : 1;
    }
}
