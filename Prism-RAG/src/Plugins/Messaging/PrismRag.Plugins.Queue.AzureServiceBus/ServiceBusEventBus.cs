using System.Collections.Concurrent;
using System.Text.Json;
using Azure;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Messaging;

namespace PrismRag.Plugins.Queue.AzureServiceBus;

/// <summary>
/// The event bus on Azure Service Bus. An event is sent once to the events' topic, which copies it to every
/// subscription; the hosts that subscribe under one name receive from that subscription, so they share its events. A
/// handler that fails holds the event, its lock renewed, for a delay that doubles with each delivery, then abandons it
/// for the next; after the last delivery the service moves it to the subscription's dead-letter queue. The service
/// removes a subscription that no host has read from for a day.
/// </summary>
internal sealed partial class ServiceBusEventBus(ServiceBusBroker broker, ILogger<ServiceBusEventBus> logger) : IEventBus
{
    private readonly ConcurrentDictionary<Subscription, Task> _subscriptions = new();

    private ServiceBusBroker Broker => broker;

    private ILogger Logger => logger;

    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // A subscription made in this host before the event was published receives it.
        await Task.WhenAll(_subscriptions.Values).WaitAsync(cancellationToken).ConfigureAwait(false);
        await broker.SendAsync(
            broker.EventsTopic,
            new ServiceBusMessage(BrokerEvents.Encode(integrationEvent)) { MessageId = integrationEvent.Id, ContentType = "application/json", Subject = integrationEvent.Type },
            cancellationToken).ConfigureAwait(false);
    }

    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription);
        ArgumentNullException.ThrowIfNull(handler);
        var made = new Subscription(this, ServiceBusBroker.SubscriptionName(subscription), handler);
        _subscriptions[made] = made.Ready;
        return made;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The handler of the subscription {Subscription} failed on the event {EventId} (delivery {Delivery}); it is delivered again later.")]
    private static partial void LogHandlerFailed(ILogger logger, string subscription, string eventId, int delivery, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The subscription {Subscription} could not receive; it tries again shortly.")]
    private static partial void LogReceiveFailed(ILogger logger, string subscription, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The subscription {Subscription} received a message that is not an event; it is set aside.")]
    private static partial void LogUnreadable(ILogger logger, string subscription, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The subscription {Subscription} did not close in time; it is dropped with the connection.")]
    private static partial void LogCloseFailed(ILogger logger, string subscription, Exception exception);

    private sealed class Subscription : IAsyncDisposable
    {
        private readonly ServiceBusEventBus _bus;
        private readonly string _name;
        private readonly Func<IntegrationEvent, CancellationToken, Task> _handler;
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _loop;

        public Subscription(ServiceBusEventBus bus, string name, Func<IntegrationEvent, CancellationToken, Task> handler)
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

        /// <summary>Done when the subscription exists, or when making it failed, so that a publish never waits for good.</summary>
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
            catch (Exception exception) when (exception is TimeoutException or ServiceBusException)
            {
                // A broker slow to drain the receiving link does not fail the host's shutdown: the link is dropped with the connection.
                LogCloseFailed(_bus.Logger, _name, exception);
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
                    await _bus.Broker.SubscriptionAsync(_name, cancellationToken).ConfigureAwait(false);
                    _ready.TrySetResult();
                    var processor = _bus.Broker.Client.CreateProcessor(
                        _bus.Broker.EventsTopic,
                        _name,
                        new ServiceBusProcessorOptions
                        {
                            AutoCompleteMessages = false,
                            MaxConcurrentCalls = options.ConcurrentHandlers,
                            MaxAutoLockRenewalDuration = options.EventMaximumRetryDelay + options.EventVisibilityTimeout,
                        });
                    await using (processor.ConfigureAwait(false))
                    {
                        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
                        processor.ProcessMessageAsync += arguments => HandleAsync(arguments, cancellationToken);
                        processor.ProcessErrorAsync += arguments =>
                        {
                            if (arguments.Exception is ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityNotFound })
                            {
                                failed.TrySetResult(arguments.Exception);
                            }

                            return Task.CompletedTask;
                        };
                        await processor.StartProcessingAsync(cancellationToken).ConfigureAwait(false);
                        try
                        {
                            // The subscription removed while idle is made again.
                            throw await failed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            await processor.StopProcessingAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is ServiceBusException or RequestFailedException or Azure.Identity.AuthenticationFailedException or TimeoutException or ArgumentException or UnauthorizedAccessException)
                {
                    _ready.TrySetResult();
                    LogReceiveFailed(_bus.Logger, _name, exception);
                    await Task.Delay(options.EventRetryDelay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private async Task HandleAsync(ProcessMessageEventArgs arguments, CancellationToken cancellationToken)
        {
            IntegrationEvent integrationEvent;
            try
            {
                integrationEvent = BrokerEvents.Decode(arguments.Message.Body.ToMemory().Span);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
            {
                LogUnreadable(_bus.Logger, _name, exception);
                await arguments.DeadLetterMessageAsync(arguments.Message, "unreadable", exception.Message, cancellationToken).ConfigureAwait(false);
                return;
            }

            try
            {
                await _handler(integrationEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                var delivery = arguments.Message.DeliveryCount;
                LogHandlerFailed(_bus.Logger, _name, integrationEvent.Id, delivery, exception);
                var options = _bus.Broker.Options;
                if (delivery < options.EventMaximumDeliveries)
                {
                    await Task.Delay(BrokerNames.Backoff(delivery, options.EventRetryDelay, options.EventMaximumRetryDelay), cancellationToken).ConfigureAwait(false);
                }

                await arguments.AbandonMessageAsync(arguments.Message, cancellationToken: cancellationToken).ConfigureAwait(false);
                return;
            }

            await arguments.CompleteMessageAsync(arguments.Message, cancellationToken).ConfigureAwait(false);
        }
    }
}
