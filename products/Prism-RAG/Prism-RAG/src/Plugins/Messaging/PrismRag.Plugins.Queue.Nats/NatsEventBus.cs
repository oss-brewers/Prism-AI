using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Messaging;

namespace PrismRag.Plugins.Queue.Nats;

/// <summary>
/// The event bus on NATS JetStream. An event is published once to the events stream, which keeps it until every
/// subscription has it. A subscription is a durable consumer of its own name, which every host that subscribes under
/// that name pulls from, so they share its events; a handler that fails gets the event again after a delay that
/// doubles, up to a number of deliveries. A host pulls a few events at a time and, while a handler runs, tells the
/// server at a third of the visibility timeout that it is still at work, so that an event held by a host that stopped
/// answering (a crash, a network partition) goes to another host within that timeout, and a slow handler keeps its
/// event. A subscription survives restarts, and the server removes one that no host has read from for a day.
/// </summary>
internal sealed partial class NatsEventBus(NatsBroker broker, ILogger<NatsEventBus> logger) : IEventBus
{
    private readonly ConcurrentDictionary<Subscription, Task> _subscriptions = new();

    private NatsBroker Broker => broker;

    private ILogger Logger => logger;

    /// <summary>
    /// How many events a host pulls at a time for a subscription. Few, because an event pulled and not yet handled is
    /// held by the host without being reported as in progress, so it waits on the host's earlier events.
    /// </summary>
    internal const int Prefetch = 8;

    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // A subscription made in this host before the event was published receives it.
        await Task.WhenAll(_subscriptions.Values).WaitAsync(cancellationToken).ConfigureAwait(false);
        var jetStream = await broker.JetStreamAsync(cancellationToken).ConfigureAwait(false);
        var ack = await jetStream.PublishAsync(
            broker.EventsSubject,
            BrokerEvents.Encode(integrationEvent),
            opts: new NatsJSPubOpts { MsgId = integrationEvent.Id },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        ack.EnsureSuccess();
    }

    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription);
        ArgumentNullException.ThrowIfNull(handler);
        var made = new Subscription(this, BrokerNames.Safe(subscription), handler);
        _subscriptions[made] = made.Ready;
        return made;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The handler of the subscription {Subscription} failed on the event {EventId} (delivery {Delivery}); it is delivered again later.")]
    private static partial void LogHandlerFailed(ILogger logger, string subscription, string eventId, ulong delivery, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The subscription {Subscription} lost its consumer; it reads again shortly.")]
    private static partial void LogConsumeFailed(ILogger logger, string subscription, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The subscription {Subscription} received a message that is not an event; it is set aside.")]
    private static partial void LogUnreadable(ILogger logger, string subscription, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "The subscription {Subscription} could not tell the server that an event is still being handled.")]
    private static partial void LogProgressFailed(ILogger logger, string subscription, Exception exception);

    private sealed class Subscription : IAsyncDisposable
    {
        private readonly NatsEventBus _bus;
        private readonly string _name;
        private readonly Func<IntegrationEvent, CancellationToken, Task> _handler;
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _loop;

        public Subscription(NatsEventBus bus, string name, Func<IntegrationEvent, CancellationToken, Task> handler)
        {
            _bus = bus;
            _name = name;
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

        /// <summary>Done when the consumer exists, or when making it failed, so that a publish never waits for good.</summary>
        public Task Ready => _ready.Task;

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
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var jetStream = await _bus.Broker.JetStreamAsync(cancellationToken).ConfigureAwait(false);
                    var consumer = await jetStream.CreateOrUpdateConsumerAsync(
                        _bus.Broker.EventsStream,
                        new ConsumerConfig(_name)
                        {
                            FilterSubject = _bus.Broker.EventsSubject,
                            DeliverPolicy = ConsumerConfigDeliverPolicy.New,
                            AckPolicy = ConsumerConfigAckPolicy.Explicit,
                            AckWait = options.EventVisibilityTimeout,
                            MaxDeliver = options.EventMaximumDeliveries,
                            InactiveThreshold = options.SubscriptionInactivity,
                        },
                        cancellationToken).ConfigureAwait(false);
                    _ready.TrySetResult();
                    await foreach (var message in consumer.ConsumeAsync<byte[]>(opts: new NatsJSConsumeOpts { MaxMsgs = Prefetch }, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        await HandleAsync(message, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Whatever failed, the subscription reads again: a loop that ended here would leave its share of the
                    // events to the other hosts, and to nobody on a host of its own.
                    _ready.TrySetResult();
                    LogConsumeFailed(_bus.Logger, _name, exception);
                    await Task.Delay(options.EventRetryDelay, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Stopped while connecting (D-R1-59): the connect takes no token, so it can fail after the stop. The
                    // failure belongs to the subscription that is ending, and its disposal must not throw it.
                    return;
                }
            }
        }

        private async Task HandleAsync(INatsJSMsg<byte[]> message, CancellationToken cancellationToken)
        {
            IntegrationEvent integrationEvent;
            try
            {
                integrationEvent = BrokerEvents.Decode(message.Data);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
            {
                LogUnreadable(_bus.Logger, _name, exception);
                await message.AckTerminateAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                return;
            }

            Exception? failure = null;
            using (var working = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var progress = InProgressAsync(message, working.Token);
                try
                {
                    await _handler(integrationEvent, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    failure = exception;
                }
                finally
                {
                    // The reports of progress end before the outcome is told.
                    await working.CancelAsync().ConfigureAwait(false);
                    await progress.ConfigureAwait(false);
                }
            }

            if (failure is not null)
            {
                var delivery = message.Metadata?.NumDelivered ?? 1;
                LogHandlerFailed(_bus.Logger, _name, integrationEvent.Id, delivery, failure);
                var options = _bus.Broker.Options;
                var delay = BrokerNames.Backoff((int)Math.Min(delivery, int.MaxValue), options.EventRetryDelay, options.EventMaximumRetryDelay);
                await message.NakAsync(new AckOpts { NakDelay = delay }, cancellationToken).ConfigureAwait(false);
                return;
            }

            await message.AckAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        // While the handler runs, tells the server at a third of the visibility timeout that the event is still being
        // handled, so that only a host that stopped answering loses it to another.
        private async Task InProgressAsync(INatsJSMsg<byte[]> message, CancellationToken cancellationToken)
        {
            var interval = _bus.Broker.Options.EventVisibilityTimeout / 3;
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                    await message.AckProgressAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is NatsException or NatsJSException or TimeoutException)
                {
                    // The next one may reach the server; if none does, the event goes to another host, as it should.
                    LogProgressFailed(_bus.Logger, _name, exception);
                }
            }
        }

    }
}
