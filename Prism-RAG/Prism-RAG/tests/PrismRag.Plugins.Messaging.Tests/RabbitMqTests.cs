extern alias rabbitmq;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.SharedKernel.Ids;
using rabbitmq::PrismRag.Plugins.Queue.RabbitMq;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace PrismRag.Plugins.Messaging.Tests;

/// <summary>A RabbitMQ broker in a container.</summary>
public sealed class RabbitMqServer : IAsyncLifetime
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "rabbitmq:4.2-alpine";

    private readonly RabbitMqContainer _container = new RabbitMqBuilder(Image).WithUsername("prismrag").WithPassword("rabbitmq-" + "test-only").Build();

    /// <summary>The settings of the plugin on the broker, with exchanges and queues of their own.</summary>
    public RabbitMqQueueOptions Options() => new()
    {
        Url = new Uri(_container.GetConnectionString()),
        Prefix = $"t{IdFactory.System.NewGuid():N}",
        PollInterval = TimeSpan.FromMilliseconds(500),
        EventRetryDelay = TimeSpan.FromMilliseconds(200),
    };

    /// <summary>Stops the broker, keeping the container, as an outage would.</summary>
    public Task PauseAsync(CancellationToken cancellationToken) => _container.PauseAsync(cancellationToken);

    /// <summary>Starts the broker again.</summary>
    public Task UnpauseAsync(CancellationToken cancellationToken) => _container.UnpauseAsync(cancellationToken);

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

public sealed class RabbitMqJobQueueFixture : JobQueueFixture
{
    private readonly RabbitMqServer _server = new();
    private RabbitMqBroker? _broker;
    private QueueDatabase? _database;
    private FakeTimeProvider? _clock;
    private IJobQueue? _queue;

    public override IJobQueue Queue => _queue ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        var (rows, database, clock) = await Rows.CreateAsync();
        (_database, _clock) = (database, clock);
        _broker = new RabbitMqBroker(_server.Options());
        _queue = new RabbitMqJobQueue(rows, _broker, NullLogger<RabbitMqJobQueue>.Instance);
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

        await _server.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class RabbitMqJobQueueConformance(RabbitMqJobQueueFixture fixture)
    : JobQueueConformanceTests<RabbitMqJobQueueFixture>(fixture), IClassFixture<RabbitMqJobQueueFixture>;

public sealed class RabbitMqEventBusFixture : EventBusFixture
{
    private readonly RabbitMqServer _server = new();
    private RabbitMqBroker? _broker;
    private IEventBus? _bus;

    public override IEventBus Bus => _bus ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _broker = new RabbitMqBroker(_server.Options());
        _bus = new RabbitMqEventBus(_broker, NullLogger<RabbitMqEventBus>.Instance);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_broker is not null)
        {
            await _broker.DisposeAsync();
        }

        await _server.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class RabbitMqEventBusConformance(RabbitMqEventBusFixture fixture)
    : EventBusConformanceTests<RabbitMqEventBusFixture>(fixture), IClassFixture<RabbitMqEventBusFixture>;

[Trait("Category", "Integration")]
public sealed class RabbitMqQueueTests(RabbitMqServer server) : IClassFixture<RabbitMqServer>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task During_a_broker_outage__jobs_are_still_written_and_found_by_polling()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        await using var broker = new RabbitMqBroker(server.Options());
        var queue = new RabbitMqJobQueue(rows, broker, NullLogger<RabbitMqJobQueue>.Instance);
        await queue.EnqueueAsync(Job("before"), null, Cancellation);
        (await queue.LeaseAsync(new LeaseRequest("outage", 1, TimeSpan.FromMinutes(1)), Cancellation)).Should().ContainSingle();

        await server.PauseAsync(Cancellation);
        try
        {
            var started = TimeProvider.System.GetTimestamp();
            await queue.EnqueueAsync(Job("during"), null, Cancellation);

            TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(15), "a broker that does not answer holds up the signal, never the job");
            (await PollUntilLeasedAsync(queue)).Job.JobId.Should().Be("during", "the row was written whatever the broker did");
        }
        finally
        {
            await server.UnpauseAsync(Cancellation);
        }
    }

    [Fact]
    public async Task A_worker_hears_a_job_at_once__long_before_its_poll_interval()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        var options = server.Options();
        options.PollInterval = TimeSpan.FromMinutes(5);
        await using var broker = new RabbitMqBroker(options);
        var queue = new RabbitMqJobQueue(rows, broker, NullLogger<RabbitMqJobQueue>.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        var signals = Channel.CreateUnbounded<bool>();

        var listening = Task.Run(async () =>
        {
            await foreach (var _ in queue.WaitForWorkAsync("prompt", stop.Token))
            {
                signals.Writer.TryWrite(true);
            }
        }, stop.Token);

        // The first signal is the worker's look at what came before it listened; the second says it listens.
        await signals.Reader.ReadAsync(Cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Cancellation);
        await signals.Reader.ReadAsync(Cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Cancellation);
        var started = TimeProvider.System.GetTimestamp();
        await queue.EnqueueAsync(new JobEnvelope { JobId = "prompt-1", Queue = "prompt", JobType = "test.job" }, null, Cancellation);
        await signals.Reader.ReadAsync(Cancellation).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Cancellation);

        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(10), "the signal, not the five-minute poll, woke the worker");
        await stop.CancelAsync();
        try
        {
            await listening;
        }
        catch (OperationCanceledException)
        {
            // The listener stopped with the test.
        }
    }

    [Fact]
    public async Task An_event_that_keeps_failing__is_given_up_after_the_last_delivery__and_does_not_hold_up_the_next()
    {
        var options = server.Options();
        options.EventMaximumDeliveries = 3;
        await using var broker = new RabbitMqBroker(options);
        var bus = new RabbitMqEventBus(broker, NullLogger<RabbitMqEventBus>.Instance);
        var attempts = new ConcurrentDictionary<string, int>();
        await using var subscription = bus.Subscribe("failing", (received, _) =>
        {
            attempts.AddOrUpdate(received.Id, 1, (_, count) => count + 1);
            return received.Id == "poison" ? throw new InvalidOperationException("It always fails.") : Task.CompletedTask;
        });

        await bus.PublishAsync(Event("poison"), Cancellation);
        await bus.PublishAsync(Event("fine"), Cancellation);
        for (var wait = 0; wait < 100 && attempts.GetValueOrDefault("poison") < 3; wait++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), Cancellation);
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
        attempts.GetValueOrDefault("fine").Should().Be(1);
        attempts.GetValueOrDefault("poison").Should().Be(3, "it was delivered three times and then given up");
    }

    [Fact]
    public async Task A_message_that_is_not_an_event__is_set_aside_and_the_next_one_is_handled()
    {
        await using var broker = new RabbitMqBroker(server.Options());
        var bus = new RabbitMqEventBus(broker, NullLogger<RabbitMqEventBus>.Instance);
        var received = new ConcurrentBag<string>();
        await using var subscription = bus.Subscribe("odd-messages", (handled, _) => { received.Add(handled.Id); return Task.CompletedTask; });
        await bus.PublishAsync(Event("warm-up"), Cancellation);
        await Eventually(() => received.Contains("warm-up"));

        await broker.PublishAsync(broker.EventsExchange, string.Empty, "not json"u8.ToArray(), new BasicProperties(), Cancellation);
        await bus.PublishAsync(Event("after") with { TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" }, Cancellation);

        await Eventually(() => received.Contains("after"));
    }

    [Fact]
    public async Task The_health_check__reports_an_open_connection__and_a_broker_that_cannot_be_reached()
    {
        await using var broker = new RabbitMqBroker(server.Options());
        var unreachableOptions = server.Options();
        unreachableOptions.Url = new Uri("amqp://127.0.0.1:9/");
        await using var unreachable = new RabbitMqBroker(unreachableOptions);

        var healthy = await new RabbitMqHealthCheck(broker).CheckHealthAsync(new(), Cancellation);
        var failed = await new RabbitMqHealthCheck(unreachable).CheckHealthAsync(new(), Cancellation);

        healthy.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
        failed.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy);
    }

    private static JobEnvelope Job(string id) => new() { JobId = id, Queue = "outage", JobType = "test.job", FairShareKey = "ws-a" };

    private static IntegrationEvent Event(string id) => new() { Id = id, Type = "test.event", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}" };

    private static async Task<LeasedJob> PollUntilLeasedAsync(IJobQueue queue)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await queue.LeaseAsync(new LeaseRequest("outage", 1, TimeSpan.FromMinutes(1)), Cancellation) is [var leased, ..])
            {
                return leased;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), Cancellation);
        }

        throw new TimeoutException("No job was leased.");
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), Cancellation);
        }

        condition().Should().BeTrue();
    }
}
