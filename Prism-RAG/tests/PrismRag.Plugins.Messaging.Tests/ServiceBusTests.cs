extern alias servicebus;

using System.Collections.Concurrent;
using System.Threading.Channels;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.SharedKernel.Ids;
using servicebus::PrismRag.Plugins.Queue.AzureServiceBus;
using Testcontainers.ServiceBus;

namespace PrismRag.Plugins.Messaging.Tests;

/// <summary>
/// The Azure Service Bus emulator in a container, with the SQL Server container it keeps its state in, one pair for the
/// whole assembly: each pair holds two gigabytes, and every user of it has topics of its own. Both images are under
/// Microsoft's licence agreements, which the repository owner accepted for test runs on 2026-12-05.
/// </summary>
public sealed class ServiceBusServer
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1";

    private static readonly Lazy<Task<ServiceBusServer>> _shared = new(StartAsync);

    private readonly ServiceBusContainer _container = new ServiceBusBuilder(Image).WithAcceptLicenseAgreement(true).Build();

    /// <summary>The emulator, started on first use; the test process removes it when it ends.</summary>
    public static Task<ServiceBusServer> SharedAsync() => _shared.Value;

    /// <summary>The settings of the plugin on the emulator, with topics of their own.</summary>
    public ServiceBusQueueOptions Options() => new()
    {
        ConnectionString = _container.GetConnectionString(),
        AdministrationConnectionString = _container.GetHttpConnectionString(),
        Prefix = $"t{IdFactory.System.NewGuid():N}"[..20],
        PollInterval = TimeSpan.FromMilliseconds(500),
        EventRetryDelay = TimeSpan.FromMilliseconds(200),
        EventVisibilityTimeout = TimeSpan.FromSeconds(30),

        // The emulator takes at most ten deliveries; Azure takes up to 2,000.
        EventMaximumDeliveries = 10,
    };

    private static async Task<ServiceBusServer> StartAsync()
    {
        var server = new ServiceBusServer();
        await server._container.StartAsync().ConfigureAwait(false);
        return server;
    }
}

public sealed class ServiceBusJobQueueFixture : JobQueueFixture
{
    private ServiceBusBroker? _broker;
    private QueueDatabase? _database;
    private FakeTimeProvider? _clock;
    private IJobQueue? _queue;

    public override IJobQueue Queue => _queue ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        var server = await ServiceBusServer.SharedAsync();
        var (rows, database, clock) = await Rows.CreateAsync();
        (_database, _clock) = (database, clock);
        _broker = new ServiceBusBroker(server.Options());
        _queue = new ServiceBusJobQueue(rows, _broker, NullLogger<ServiceBusJobQueue>.Instance);
    }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _clock!.Advance(duration);
        return Task.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        if (_broker is not null)
        {
            await _broker.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class ServiceBusJobQueueConformance(ServiceBusJobQueueFixture fixture)
    : JobQueueConformanceTests<ServiceBusJobQueueFixture>(fixture), IClassFixture<ServiceBusJobQueueFixture>;

public sealed class ServiceBusEventBusFixture : EventBusFixture
{
    private ServiceBusBroker? _broker;
    private IEventBus? _bus;

    public override IEventBus Bus => _bus ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        _broker = new ServiceBusBroker((await ServiceBusServer.SharedAsync()).Options());
        _bus = new ServiceBusEventBus(_broker, NullLogger<ServiceBusEventBus>.Instance);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_broker is not null)
        {
            await _broker.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class ServiceBusEventBusConformance(ServiceBusEventBusFixture fixture)
    : EventBusConformanceTests<ServiceBusEventBusFixture>(fixture), IClassFixture<ServiceBusEventBusFixture>;

[Trait("Category", "Integration")]
public sealed class ServiceBusQueueTests : IAsyncLifetime
{
    private ServiceBusServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await ServiceBusServer.SharedAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_event_that_keeps_failing__is_dead_lettered_after_its_last_delivery__and_does_not_hold_up_the_next()
    {
        var options = _server.Options();
        options.EventMaximumDeliveries = 3;
        await using var broker = new ServiceBusBroker(options);
        var bus = new ServiceBusEventBus(broker, NullLogger<ServiceBusEventBus>.Instance);
        var attempts = new ConcurrentDictionary<string, int>();
        await using var subscription = bus.Subscribe("failing", (received, _) =>
        {
            attempts.AddOrUpdate(received.Id, 1, (_, count) => count + 1);
            return received.Id == "poison" ? throw new InvalidOperationException("It always fails.") : Task.CompletedTask;
        });

        await bus.PublishAsync(Event("poison"), Cancellation);
        await bus.PublishAsync(Event("fine"), Cancellation);
        await using var deadLetters = broker.Client.CreateReceiver(broker.EventsTopic, "failing", new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var dead = await deadLetters.ReceiveMessageAsync(TimeSpan.FromSeconds(60), Cancellation);

        dead.Should().NotBeNull();
        dead!.MessageId.Should().Be("poison");
        attempts.GetValueOrDefault("poison").Should().Be(3);
        attempts.GetValueOrDefault("fine").Should().Be(1);
    }

    [Fact]
    public async Task A_listener_hears_only_its_queue__and_its_subscription_is_removed_when_it_stops()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        var options = _server.Options();
        options.PollInterval = TimeSpan.FromMinutes(5);
        await using var broker = new ServiceBusBroker(options);
        var queue = new ServiceBusJobQueue(rows, broker, NullLogger<ServiceBusJobQueue>.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        var signals = Channel.CreateUnbounded<bool>();

        var listening = Task.Run(async () =>
        {
            await foreach (var _ in queue.WaitForWorkAsync("mine", stop.Token))
            {
                signals.Writer.TryWrite(true);
            }
        }, stop.Token);

        // The first signal is the worker's look at what came before it listened; the second says it listens.
        await signals.Reader.ReadAsync(Cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await signals.Reader.ReadAsync(Cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await queue.EnqueueAsync(new JobEnvelope { JobId = "other-1", Queue = "other", JobType = "test.job" }, null, Cancellation);
        await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
        var beforeMine = signals.Reader.TryRead(out var _);
        await queue.EnqueueAsync(new JobEnvelope { JobId = "mine-1", Queue = "mine", JobType = "test.job" }, null, Cancellation);
        await signals.Reader.ReadAsync(Cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await stop.CancelAsync();
        try
        {
            await listening;
        }
        catch (OperationCanceledException)
        {
            // The listener stopped with the test.
        }

        beforeMine.Should().BeFalse("another queue's job is not this listener's");
    }

    [Fact]
    public async Task The_health_check__reports_a_namespace_it_can_reach__and_settings_without_one_are_refused()
    {
        await using var broker = new ServiceBusBroker(_server.Options());

        var health = await new ServiceBusHealthCheck(broker).CheckHealthAsync(new(), Cancellation);
        var act = () => new ServiceBusBroker(new ServiceBusQueueOptions());

        health.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
        act.Should().Throw<InvalidOperationException>().WithMessage("*FullyQualifiedNamespace*");
    }

    [Theory]
    [InlineData("knowledge-indexer")]
    [InlineData("a-subscription-name-much-longer-than-the-fifty-characters-the-service-allows")]
    [InlineData("webhooks.delivery/workspace")]
    public void A_subscription_name__fits_the_service(string name)
    {
        var safe = ServiceBusBroker.SubscriptionName(name);

        safe.Length.Should().BeLessThanOrEqualTo(50);
        safe.Should().MatchRegex("^[A-Za-z0-9_-]+$");
        (safe == name).Should().Be(name == "knowledge-indexer");
    }

    private static IntegrationEvent Event(string id) => new() { Id = id, Type = "test.event", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}" };
}
