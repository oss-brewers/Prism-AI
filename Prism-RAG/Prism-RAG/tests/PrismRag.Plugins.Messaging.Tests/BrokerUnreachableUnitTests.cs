extern alias rabbitmq;
extern alias servicebus;

using System.Security.Cryptography;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Queue.Nats;
using rabbitmq::PrismRag.Plugins.Queue.RabbitMq;
using servicebus::PrismRag.Plugins.Queue.AzureServiceBus;

namespace PrismRag.Plugins.Messaging.Tests;

/// <summary>
/// The RabbitMQ, NATS and Service Bus plugins with their broker out of reach and their jobs' rows in memory (WP-9.6): a worker's
/// listener logs that it polls and goes on polling, a subscription logs that it lost its channel and reads again, the
/// health checks are unhealthy, and a dead letter put back on its queue still has its signal tried.
/// </summary>
[Trait("Category", "Unit")]
public sealed class BrokerUnreachableUnitTests
{
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(100);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static RabbitMqQueueOptions RabbitOptions(string? passwordFile = null) =>
        new() { Url = new Uri("amqp://127.0.0.1:9/"), Prefix = "unreachable", PollInterval = _poll, EventRetryDelay = _poll, PasswordFile = passwordFile };

    private static NatsQueueOptions NatsOptions() =>
        new() { Url = new Uri("nats://127.0.0.1:9"), Prefix = "unreachable", PollInterval = _poll, EventRetryDelay = _poll, ConnectTimeout = TimeSpan.FromSeconds(1) };

    private static ServiceBusQueueOptions ServiceBusOptions() => new()
    {
        ConnectionString = $"Endpoint=sb://127.0.0.1:9;SharedAccessKeyName=probe;SharedAccessKey={Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))};UseDevelopmentEmulator=true",
        Prefix = "unreachable",
        PollInterval = _poll,
    };

    // Reads the queue's signals until the logger has said what is awaited: the worker keeps polling meanwhile.
    private static async Task<int> PollUntilAsync(IJobQueue queue, Func<bool> told)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        var signals = 0;
        await foreach (var _ in queue.WaitForWorkAsync("outage", stop.Token))
        {
            signals++;
            if (told() && signals >= 3)
            {
                break;
            }
        }

        return signals;
    }

    private static async Task UntilAsync(Func<bool> told)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        while (!told())
        {
            await Task.Delay(_poll, stop.Token);
        }
    }

    [Fact]
    public async Task RabbitMQ_out_of_reach__the_listener_logs_that_it_polls__and_the_worker_is_woken_by_its_poll()
    {
        await using var broker = new RabbitMqBroker(RabbitOptions());
        var logger = new RecordingLogger<RabbitMqJobQueue>();
        var queue = new RabbitMqJobQueue(new Rows(), broker, logger);

        var signals = await PollUntilAsync(queue, () => logger.Messages.Any(message => message.Contains("the worker polls until it listens again", StringComparison.Ordinal)));

        signals.Should().BeGreaterThanOrEqualTo(3);
        queue.Capabilities.HasFlag(QueueCapabilities.PushSignals).Should().BeTrue();
    }

    [Fact]
    public async Task RabbitMQ_out_of_reach__a_job_and_a_redriven_dead_letter_are_written__and_their_signals_given_up()
    {
        await using var broker = new RabbitMqBroker(RabbitOptions());
        var logger = new RecordingLogger<RabbitMqJobQueue>();
        var rows = new Rows();
        var queue = new RabbitMqJobQueue(rows, broker, logger);

        await queue.EnqueueAsync(new JobEnvelope { JobId = "written", Queue = "outage", JobType = "test.job" }, null, Cancellation);
        var redriven = await queue.RedriveAsync("dead-1", Cancellation);
        var missing = await queue.RedriveAsync("nothing", Cancellation);
        var discarded = await queue.DiscardAsync("dead-1", Cancellation);
        var letters = await queue.ListDeadLettersAsync(null, null, 10, Cancellation);

        rows.Enqueued.Should().ContainSingle().Which.JobId.Should().Be("written");
        redriven!.JobId.Should().Be("dead-1");
        missing.Should().BeNull();
        discarded.Should().BeTrue();
        letters.Should().BeEmpty();
        logger.Messages.Where(message => message.Contains("did not take its signal", StringComparison.Ordinal)).Should().HaveCount(2);
    }

    [Fact]
    public async Task RabbitMQ_out_of_reach__a_subscription_logs_that_it_lost_its_channel__and_stops_when_disposed()
    {
        await using var broker = new RabbitMqBroker(RabbitOptions());
        var logger = new RecordingLogger<RabbitMqEventBus>();
        var bus = new RabbitMqEventBus(broker, logger);

        var subscription = bus.Subscribe("unreachable", (_, _) => Task.CompletedTask);
        await UntilAsync(() => logger.Messages.Any(message => message.Contains("lost its channel", StringComparison.Ordinal)));
        await subscription.DisposeAsync();

        logger.Messages.Should().Contain(message => message.Contains("unreachable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RabbitMQ_out_of_reach_or_cancelled__the_health_check_is_unhealthy__after_reading_its_password_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "rabbit-test-only\n", Cancellation);
            await using var broker = new RabbitMqBroker(RabbitOptions(file));
            await using var other = new RabbitMqBroker(RabbitOptions());
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            var unreachable = await new RabbitMqHealthCheck(broker).CheckHealthAsync(new HealthCheckContext(), Cancellation);
            var stopped = await new RabbitMqHealthCheck(other).CheckHealthAsync(new HealthCheckContext(), cancelled.Token);

            unreachable.Status.Should().Be(HealthStatus.Unhealthy);
            unreachable.Description.Should().StartWith("RabbitMQ cannot be reached");
            stopped.Status.Should().Be(HealthStatus.Unhealthy);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task NATS_out_of_reach__the_listener_logs_that_it_polls__and_the_worker_is_woken_by_its_poll()
    {
        await using var broker = new NatsBroker(NatsOptions());
        var logger = new RecordingLogger<NatsJobQueue>();
        var queue = new NatsJobQueue(new Rows(), broker, logger);

        var signals = await PollUntilAsync(queue, () => logger.Messages.Any(message => message.Contains("the worker polls until it listens again", StringComparison.Ordinal)));

        signals.Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task NATS_out_of_reach__a_subscription_logs_that_it_lost_its_consumer__and_the_health_check_is_unhealthy()
    {
        await using var broker = new NatsBroker(NatsOptions());
        var logger = new RecordingLogger<NatsEventBus>();
        var bus = new NatsEventBus(broker, logger);

        var subscription = bus.Subscribe("unreachable", (_, _) => Task.CompletedTask);
        await UntilAsync(() => logger.Messages.Any(message => message.Contains("lost its consumer", StringComparison.Ordinal)));
        await subscription.DisposeAsync();
        var health = await new NatsHealthCheck(broker).CheckHealthAsync(new HealthCheckContext(), Cancellation);

        health.Status.Should().Be(HealthStatus.Unhealthy);
        health.Description.Should().StartWith("NATS cannot be reached");
    }

    [Fact]
    public async Task NATS_out_of_reach__a_subscription_disposed_while_it_connects_again__ends_without_throwing()
    {
        // D-R1-59. With no wait between tries, the subscription is back in the connect, which takes no token, as soon as it
        // has logged its first failure: the connect fails after the stop, and that failure is the ending subscription's own.
        var options = NatsOptions();
        options.EventRetryDelay = TimeSpan.Zero;
        await using var broker = new NatsBroker(options);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var logger = new RecordingLogger<NatsEventBus>();
            var subscription = new NatsEventBus(broker, logger).Subscribe("unreachable", (_, _) => Task.CompletedTask);
            await UntilAsync(() => logger.Messages.Any(message => message.Contains("lost its consumer", StringComparison.Ordinal)));

            var dispose = async () => await subscription.DisposeAsync();

            await dispose.Should().NotThrowAsync();
        }
    }

    [Fact]
    public async Task RabbitMQ_out_of_reach__a_subscription_disposed_while_it_connects_again__ends_without_throwing()
    {
        var options = RabbitOptions();
        options.EventRetryDelay = TimeSpan.Zero;
        await using var broker = new RabbitMqBroker(options);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var logger = new RecordingLogger<RabbitMqEventBus>();
            var subscription = new RabbitMqEventBus(broker, logger).Subscribe("unreachable", (_, _) => Task.CompletedTask);
            await UntilAsync(() => logger.Messages.Any(message => message.Contains("lost its channel", StringComparison.Ordinal)));

            var dispose = async () => await subscription.DisposeAsync();

            await dispose.Should().NotThrowAsync();
        }
    }

    [Fact]
    public async Task A_broker_already_disposed__is_no_outage_for_RabbitMQ__but_NATS_gives_up_the_signal__and_both_write_the_row()
    {
        var rabbitRows = new Rows();
        var natsRows = new Rows();
        var rabbitLogger = new RecordingLogger<RabbitMqJobQueue>();
        var natsLogger = new RecordingLogger<NatsJobQueue>();
        var rabbit = new RabbitMqBroker(RabbitOptions());
        var nats = new NatsBroker(NatsOptions());
        await rabbit.DisposeAsync();
        await nats.DisposeAsync();
        var job = new JobEnvelope { JobId = "after-dispose", Queue = "outage", JobType = "test.job" };

        var rabbitEnqueue = () => new RabbitMqJobQueue(rabbitRows, rabbit, rabbitLogger).EnqueueAsync(job, null, Cancellation);
        await new NatsJobQueue(natsRows, nats, natsLogger).EnqueueAsync(job, null, Cancellation);

        await rabbitEnqueue.Should().ThrowAsync<ObjectDisposedException>("a disposed broker is a fault of the host, not an outage of RabbitMQ");
        rabbitRows.Enqueued.Should().ContainSingle();
        natsRows.Enqueued.Should().ContainSingle();
        natsLogger.Messages.Should().ContainSingle(message => message.Contains("did not take its signal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Service_Bus_out_of_reach__the_listener_logs_that_it_polls_once_the_administration_client_gives_up__and_polls_on()
    {
        // D-R1-69. The administration client ends its tries with an aggregate of the failures, which ended the listener for
        // good and without a word, so that the worker only polled from then on.
        await using var broker = new ServiceBusBroker(ServiceBusOptions());
        var logger = new RecordingLogger<ServiceBusJobQueue>();
        var queue = new ServiceBusJobQueue(new Rows(), broker, logger);

        var signals = await PollUntilAsync(queue, () => logger.Messages.Any(message => message.Contains("the worker polls until it listens again", StringComparison.Ordinal)));

        signals.Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public async Task Service_Bus_out_of_reach__the_health_check_is_unhealthy_once_the_administration_client_gives_up()
    {
        await using var broker = new ServiceBusBroker(ServiceBusOptions());

        var health = await new ServiceBusHealthCheck(broker).CheckHealthAsync(new HealthCheckContext(), Cancellation);

        health.Status.Should().Be(HealthStatus.Unhealthy);
        health.Description.Should().StartWith("Service Bus cannot be reached");
    }

    [Fact]
    public void NATS_a_user_without_a_password_file__connects_without_a_password()
    {
        var options = new NatsBroker(new NatsQueueOptions { Url = new Uri("nats://nats:4222"), Username = "prismrag" }).Describe();

        options.AuthOpts.Username.Should().Be("prismrag");
        options.AuthOpts.Password.Should().BeNull();
    }

    // The jobs' rows in memory, with one dead letter.
    private sealed class Rows : IJobQueue, IDeadLetterQueue
    {
        private readonly List<string> _dead = ["dead-1"];

        public List<JobEnvelope> Enqueued { get; } = [];

        public QueueCapabilities Capabilities => QueueCapabilities.None;

        public Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken)
        {
            Enqueued.Add(job);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<LeasedJob>>([]);

        public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken) => Task.FromResult(new QueueStats(queue, 0, 0, 0, _dead.Count));

        public IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(string? queue, string? after, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DeadLetter>>([]);

        public Task<JobEnvelope?> RedriveAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(_dead.Contains(id) ? new JobEnvelope { JobId = id, Queue = "outage", JobType = "test.job" } : null);

        public Task<bool> DiscardAsync(string id, CancellationToken cancellationToken) => Task.FromResult(_dead.Remove(id));
    }
}
