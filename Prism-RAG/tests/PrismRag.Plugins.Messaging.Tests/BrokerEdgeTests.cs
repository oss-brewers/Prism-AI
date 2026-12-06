extern alias rabbitmq;
extern alias servicebus;

using System.Collections.Concurrent;
using System.Security.Cryptography;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Queue.Nats;
using PrismRag.SharedKernel.Ids;
using rabbitmq::PrismRag.Plugins.Queue.RabbitMq;
using servicebus::PrismRag.Plugins.Queue.AzureServiceBus;

namespace PrismRag.Plugins.Messaging.Tests;

/// <summary>A logger that is on at every level and keeps what it was told.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Messages.Enqueue(formatter(state, exception));
}

/// <summary>
/// Each broker plugin with its broker out of reach (WP-9.6): a job is still written and leased from its row, its signal is
/// given up and logged, and a waiting worker is woken by its poll while the listener logs that it polls.
/// </summary>
[Trait("Category", "Integration")]
public sealed class BrokerOutageTests
{
    private static readonly TimeSpan _poll = TimeSpan.FromMilliseconds(300);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NATS_out_of_reach__the_job_is_written_and_leased__and_the_worker_polls()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        await using var broker = new NatsBroker(new NatsQueueOptions { Url = new Uri("nats://127.0.0.1:9"), Prefix = Prefix(), PollInterval = _poll });
        var logger = new RecordingLogger<NatsJobQueue>();

        await ExerciseAsync(new NatsJobQueue(rows, broker, logger), logger.Messages);
    }

    [Fact]
    public async Task RabbitMQ_out_of_reach__the_job_is_written_and_leased__and_the_worker_polls()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        await using var broker = new RabbitMqBroker(new RabbitMqQueueOptions { Url = new Uri("amqp://127.0.0.1:9/"), Prefix = Prefix(), PollInterval = _poll });
        var logger = new RecordingLogger<RabbitMqJobQueue>();

        await ExerciseAsync(new RabbitMqJobQueue(rows, broker, logger), logger.Messages);
    }

    [Fact]
    public async Task Service_Bus_out_of_reach__the_job_is_written_and_leased__and_the_worker_polls()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        var connection = $"Endpoint=sb://127.0.0.1:9;SharedAccessKeyName=probe;SharedAccessKey={Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))};UseDevelopmentEmulator=true";
        await using var broker = new ServiceBusBroker(new ServiceBusQueueOptions { ConnectionString = connection, Prefix = Prefix(), PollInterval = _poll });
        var logger = new RecordingLogger<ServiceBusJobQueue>();

        await ExerciseAsync(new ServiceBusJobQueue(rows, broker, logger), logger.Messages);
    }

    [Fact]
    public void NATS_credentials__a_credentials_file__or_a_user_with_a_password_file__or_none()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "nats-" + "test-only\n");
            var url = new Uri("nats://nats:4222");

            var credentials = new NatsBroker(new NatsQueueOptions { Url = url, CredentialsFile = "/run/secrets/nats.creds" }).Describe();
            var user = new NatsBroker(new NatsQueueOptions { Url = url, Username = "prismrag", PasswordFile = file }).Describe();
            var anonymous = new NatsBroker(new NatsQueueOptions { Url = url }).Describe();

            credentials.AuthOpts.CredsFile.Should().Be("/run/secrets/nats.creds");
            (user.AuthOpts.Username, user.AuthOpts.Password).Should().Be(("prismrag", "nats-test-only"));
            (anonymous.AuthOpts.Username, anonymous.AuthOpts.CredsFile).Should().Be((null, null));
            anonymous.Url.Should().Be("nats://nats:4222");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Service_Bus_settings__a_connection_string_file__or_the_namespace_under_the_hosts_identity()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, $"Endpoint=sb://bus.example;SharedAccessKeyName=probe;SharedAccessKey={Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}\n", Cancellation);

            await using var fromFile = new ServiceBusBroker(new ServiceBusQueueOptions { ConnectionStringFile = file });
            await using var fromIdentity = new ServiceBusBroker(new ServiceBusQueueOptions { FullyQualifiedNamespace = "bus.servicebus.windows.net", ManagedIdentityClientId = "client" });

            fromFile.Client.FullyQualifiedNamespace.Should().Be("bus.example");
            fromIdentity.Client.FullyQualifiedNamespace.Should().Be("bus.servicebus.windows.net");
            fromIdentity.EventsTopic.Should().Be("prismrag-events");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string Prefix() => $"t{IdFactory.System.NewGuid():N}"[..20];

    private static async Task ExerciseAsync(IJobQueue queue, ConcurrentQueue<string> messages)
    {
        await queue.EnqueueAsync(new JobEnvelope { JobId = "written", Queue = "outage", JobType = "test.job" }, null, Cancellation);
        var leased = await queue.LeaseAsync(new LeaseRequest("outage", 1, TimeSpan.FromMinutes(1)), Cancellation);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        var signals = 0;
        await foreach (var _ in queue.WaitForWorkAsync("outage", stop.Token))
        {
            if (++signals == 3)
            {
                break;
            }
        }

        leased.Should().ContainSingle().Which.Job.JobId.Should().Be("written", "the row is written whatever the broker does");
        signals.Should().Be(3, "the worker polls while the broker is away");
        queue.Capabilities.HasFlag(QueueCapabilities.PushSignals).Should().BeTrue();
        messages.Should().Contain(message => message.Contains("did not take its signal", StringComparison.Ordinal));
    }
}

/// <summary>Service Bus specifics (WP-9.6): a message that is not an event is dead-lettered, and the next event is handled.</summary>
[Trait("Category", "Integration")]
public sealed class ServiceBusEdgeTests : IAsyncLifetime
{
    private ServiceBusServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await ServiceBusServer.SharedAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_message_that_is_not_an_event__is_dead_lettered__and_the_next_one_is_handled_with_its_trace()
    {
        await using var broker = new ServiceBusBroker(_server.Options());
        var logger = new RecordingLogger<ServiceBusEventBus>();
        var bus = new ServiceBusEventBus(broker, logger);
        var received = new ConcurrentBag<IntegrationEvent>();
        await using var subscription = bus.Subscribe("odd-messages", (handled, _) => { received.Add(handled); return Task.CompletedTask; });
        await bus.PublishAsync(new IntegrationEvent { Id = "warm-up", Type = "t", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}" }, TestContext.Current.CancellationToken);

        await broker.SendAsync(broker.EventsTopic, new ServiceBusMessage("not json"u8.ToArray()) { MessageId = "odd" }, TestContext.Current.CancellationToken);
        await bus.PublishAsync(new IntegrationEvent { Id = "after", Type = "t", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}", TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" }, TestContext.Current.CancellationToken);
        await using var deadLetters = broker.Client.CreateReceiver(broker.EventsTopic, "odd-messages", new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var dead = await deadLetters.ReceiveMessageAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        for (var wait = 0; wait < 100 && !received.Any(handled => handled.Id == "after"); wait++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        }

        dead!.MessageId.Should().Be("odd");
        received.Should().Contain(handled => handled.Id == "after" && handled.TraceParent != null && handled.Workspace == null);
        logger.Messages.Should().Contain(message => message.Contains("not an event", StringComparison.Ordinal));
    }
}
