using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Messaging;

namespace PrismRag.Plugins.Queue.AzureServiceBus;

/// <summary>
/// The job queue with Azure Service Bus as its transport: the rows are the PostgreSQL queue's, and each job's id is sent
/// to the jobs' topic with its queue as a property; a listening worker has a subscription of its own filtered to its
/// queue, which it removes when it stops.
/// </summary>
internal sealed partial class ServiceBusJobQueue(
    [FromKeyedServices("postgres")] IJobQueue rows,
    ServiceBusBroker broker,
    ILogger<ServiceBusJobQueue> logger) : SignalledJobQueue(rows, broker.Options.PollInterval)
{
    protected override Task SignalAsync(JobSignal signal, CancellationToken cancellationToken)
    {
        var message = new ServiceBusMessage(signal.Encode()) { ContentType = "application/json", TimeToLive = TimeSpan.FromMinutes(1) };
        message.ApplicationProperties["queue"] = signal.Queue;
        return broker.SendAsync(broker.JobsTopic, message, cancellationToken);
    }

    protected override async Task ListenAsync(string queue, Action heard, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string? subscription = null;
            try
            {
                subscription = await broker.ListenerAsync(queue, cancellationToken).ConfigureAwait(false);
                heard();
                var receiver = broker.Client.CreateReceiver(broker.JobsTopic, subscription, new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete });
                await using (receiver.ConfigureAwait(false))
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var received = await receiver.ReceiveMessagesAsync(16, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                        if (received.Count > 0)
                        {
                            heard();
                        }
                    }
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsBrokerFailure(exception))
            {
                LogListenFailed(logger, queue, exception);
                await Task.Delay(broker.Options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (subscription is not null)
                {
                    try
                    {
                        await broker.RemoveListenerAsync(subscription, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (IsBrokerFailure(exception))
                    {
                        // Out of reach as well: the service removes the subscription once it has been idle for five minutes.
                    }
                }
            }
        }
    }

    protected override void SignalFailed(JobSignal signal, Exception exception) => LogSignalFailed(logger, signal.JobId, signal.Queue, exception);

    protected override bool IsBrokerFailure(Exception exception) => ServiceBusBroker.IsFailure(exception);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The job {JobId} of the queue {Queue} is written, but Service Bus did not take its signal; a worker finds it when it next looks.")]
    private static partial void LogSignalFailed(ILogger logger, string jobId, string queue, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Listening for the signals of the queue {Queue} failed; the worker polls until it listens again.")]
    private static partial void LogListenFailed(ILogger logger, string queue, Exception exception);
}
