using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Messaging;

namespace PrismRag.Plugins.Queue.Nats;

/// <summary>
/// The job queue with NATS JetStream as its transport: the rows are the PostgreSQL queue's, and each job's id travels
/// on the queue's subject to the workers that listen on it, each through an ordered consumer of its own that starts
/// at the newest signal.
/// </summary>
internal sealed partial class NatsJobQueue(
    [FromKeyedServices("postgres")] IJobQueue rows,
    NatsBroker broker,
    ILogger<NatsJobQueue> logger) : SignalledJobQueue(rows, broker.Options.PollInterval)
{
    protected override async Task SignalAsync(JobSignal signal, CancellationToken cancellationToken)
    {
        var jetStream = await broker.JetStreamAsync(cancellationToken).ConfigureAwait(false);
        var ack = await jetStream.PublishAsync(broker.JobSubject(signal.Queue), signal.Encode(), cancellationToken: cancellationToken).ConfigureAwait(false);
        ack.EnsureSuccess();
    }

    protected override async Task ListenAsync(string queue, Action heard, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var jetStream = await broker.JetStreamAsync(cancellationToken).ConfigureAwait(false);

                // The consumer delivers every signal from before it is heard listening, however late the server makes it.
                var from = TimeProvider.System.GetUtcNow().AddSeconds(-1);
                var consumer = await jetStream.CreateOrderedConsumerAsync(
                    broker.JobsStream,
                    new NatsJSOrderedConsumerOpts { FilterSubjects = [broker.JobSubject(queue)], DeliverPolicy = ConsumerConfigDeliverPolicy.ByStartTime, OptStartTime = from },
                    cancellationToken).ConfigureAwait(false);
                heard();
                await foreach (var _ in consumer.ConsumeAsync<byte[]>(cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    heard();
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsBrokerFailure(exception))
            {
                LogListenFailed(logger, queue, exception);
                await Task.Delay(broker.Options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    protected override void SignalFailed(JobSignal signal, Exception exception) => LogSignalFailed(logger, signal.JobId, signal.Queue, exception);

    protected override bool IsBrokerFailure(Exception exception) => exception is NatsException or NatsJSException or TimeoutException or InvalidOperationException;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The job {JobId} of the queue {Queue} is written, but NATS did not take its signal; a worker finds it when it next looks.")]
    private static partial void LogSignalFailed(ILogger logger, string jobId, string queue, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Listening for the signals of the queue {Queue} failed; the worker polls until it listens again.")]
    private static partial void LogListenFailed(ILogger logger, string queue, Exception exception);
}
