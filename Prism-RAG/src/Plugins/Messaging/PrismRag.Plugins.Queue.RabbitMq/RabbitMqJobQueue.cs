using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace PrismRag.Plugins.Queue.RabbitMq;

/// <summary>
/// The job queue with RabbitMQ as its transport: the rows are the PostgreSQL queue's, and each job's id is published
/// to the jobs exchange under its queue's routing key; a listening worker binds a queue of its own, which the broker
/// removes when the worker goes.
/// </summary>
internal sealed partial class RabbitMqJobQueue(
    [FromKeyedServices("postgres")] IJobQueue rows,
    RabbitMqBroker broker,
    ILogger<RabbitMqJobQueue> logger) : SignalledJobQueue(rows, broker.Options.PollInterval)
{
    protected override Task SignalAsync(JobSignal signal, CancellationToken cancellationToken) =>
        broker.PublishAsync(broker.JobsExchange, RabbitMqBroker.JobRoute(signal.Queue), signal.Encode(), new BasicProperties { ContentType = "application/json" }, cancellationToken);

    protected override async Task ListenAsync(string queue, Action heard, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            IChannel? channel = null;
            try
            {
                channel = await broker.ChannelAsync(cancellationToken).ConfigureAwait(false);
                var own = await channel.QueueDeclareAsync(string.Empty, durable: false, exclusive: true, autoDelete: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                await channel.QueueBindAsync(own.QueueName, broker.JobsExchange, RabbitMqBroker.JobRoute(queue), cancellationToken: cancellationToken).ConfigureAwait(false);
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += (_, _) =>
                {
                    heard();
                    return Task.CompletedTask;
                };
                await channel.BasicConsumeAsync(own.QueueName, autoAck: true, consumer, cancellationToken).ConfigureAwait(false);
                heard();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsBrokerFailure(exception))
            {
                LogListenFailed(logger, queue, exception);
                await Task.Delay(broker.Options.PollInterval, cancellationToken).ConfigureAwait(false);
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

    protected override void SignalFailed(JobSignal signal, Exception exception) => LogSignalFailed(logger, signal.JobId, signal.Queue, exception);

    protected override bool IsBrokerFailure(Exception exception) =>
        exception is RabbitMQClientException or OperationInterruptedException or BrokerUnreachableException or AlreadyClosedException or PublishException or IOException or TimeoutException;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The job {JobId} of the queue {Queue} is written, but RabbitMQ did not take its signal; a worker finds it when it next looks.")]
    private static partial void LogSignalFailed(ILogger logger, string jobId, string queue, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Listening for the signals of the queue {Queue} failed; the worker polls until it listens again.")]
    private static partial void LogListenFailed(ILogger logger, string queue, Exception exception);
}
