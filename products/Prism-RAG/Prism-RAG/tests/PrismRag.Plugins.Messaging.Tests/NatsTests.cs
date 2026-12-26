using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;
using PrismRag.Plugins.Queue.Nats;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Messaging.Tests;

/// <summary>A NATS server with JetStream in a container, the image the Standard profile's <c>nats</c> service runs.</summary>
public sealed class NatsServer : IAsyncLifetime
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "nats:2.12";

    private readonly IContainer _container = new ContainerBuilder(Image)
        .WithCommand("--jetstream", "--http_port", "8222")
        .WithPortBinding(4222, assignRandomHostPort: true)
        .WithPortBinding(8222, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8222).ForPath("/healthz")))
        .Build();

    /// <summary>The settings of the plugin on the server, with streams of their own.</summary>
    public NatsQueueOptions Options() => new()
    {
        Url = new Uri($"nats://{_container.Hostname}:{_container.GetMappedPublicPort(4222)}"),
        Prefix = $"t{IdFactory.System.NewGuid():N}",
        PollInterval = TimeSpan.FromMilliseconds(500),
        EventRetryDelay = TimeSpan.FromMilliseconds(200),
    };

    /// <summary>Stops the server, keeping the container, as an outage would.</summary>
    public Task PauseAsync(CancellationToken cancellationToken) => _container.PauseAsync(cancellationToken);

    /// <summary>Starts the server again.</summary>
    public Task UnpauseAsync(CancellationToken cancellationToken) => _container.UnpauseAsync(cancellationToken);

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

public sealed class NatsJobQueueFixture : JobQueueFixture
{
    private readonly NatsServer _server = new();
    private NatsBroker? _broker;
    private QueueDatabase? _database;
    private FakeTimeProvider? _clock;

    private IJobQueue? _queue;

    public override IJobQueue Queue => _queue ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        var (rows, database, clock) = await Rows.CreateAsync();
        (_database, _clock) = (database, clock);
        _broker = new NatsBroker(_server.Options());
        _queue = new NatsJobQueue(rows, _broker, NullLogger<NatsJobQueue>.Instance);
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
public sealed class NatsJobQueueConformance(NatsJobQueueFixture fixture)
    : JobQueueConformanceTests<NatsJobQueueFixture>(fixture), IClassFixture<NatsJobQueueFixture>;

public sealed class NatsEventBusFixture : EventBusFixture
{
    private readonly NatsServer _server = new();
    private NatsBroker? _broker;

    private IEventBus? _bus;

    public override IEventBus Bus => _bus ?? throw new InvalidOperationException("The fixture has not started.");

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _broker = new NatsBroker(_server.Options());
        _bus = new NatsEventBus(_broker, NullLogger<NatsEventBus>.Instance);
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
public sealed class NatsEventBusConformance(NatsEventBusFixture fixture)
    : EventBusConformanceTests<NatsEventBusFixture>(fixture), IClassFixture<NatsEventBusFixture>;

[Trait("Category", "Integration")]
public sealed class NatsQueueTests(NatsServer server) : IClassFixture<NatsServer>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_signal_carries_the_jobs_id_queue_and_fair_share_key__and_never_its_payload()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        var options = server.Options();
        await using var broker = new NatsBroker(options);
        var queue = new NatsJobQueue(rows, broker, NullLogger<NatsJobQueue>.Instance);
        await queue.EnqueueAsync(Job("job-1", "ingestion"), null, Cancellation);
        await queue.EnqueueAsync(Job("job-2", "ingestion"), new EnqueueOptions { Delay = TimeSpan.FromMinutes(1) }, Cancellation);

        var jetStream = await broker.JetStreamAsync(Cancellation);
        var stream = await jetStream.GetStreamAsync(broker.JobsStream, cancellationToken: Cancellation);
        var message = await stream.GetAsync(new StreamMsgGetRequest { LastBySubj = broker.JobSubject("ingestion") }, Cancellation);
        using var signal = JsonDocument.Parse(message.Message.Data);

        stream.Info.State.Messages.Should().Be(1, "a job enqueued with a delay is not signalled: the poll finds it when it is due");
        signal.RootElement.GetProperty("jobId").GetString().Should().Be("job-1");
        signal.RootElement.GetProperty("queue").GetString().Should().Be("ingestion");
        signal.RootElement.GetProperty("fairKey").GetString().Should().Be("ws-a");
        signal.RootElement.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(["jobId", "queue", "fairKey"]);
    }

    [Fact]
    public async Task During_a_broker_outage__jobs_are_still_written_and_found_by_polling__and_signals_resume_after_it()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        var options = server.Options();
        await using var broker = new NatsBroker(options);
        var queue = new NatsJobQueue(rows, broker, NullLogger<NatsJobQueue>.Instance);
        await queue.EnqueueAsync(Job("before", "outage"), null, Cancellation);
        (await queue.LeaseAsync(new LeaseRequest("outage", 1, TimeSpan.FromMinutes(1)), Cancellation)).Should().ContainSingle();

        await server.PauseAsync(Cancellation);
        try
        {
            using var enqueue = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            enqueue.CancelAfter(TimeSpan.FromSeconds(20));
            await queue.EnqueueAsync(Job("during", "outage"), null, enqueue.Token);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            stop.CancelAfter(TimeSpan.FromSeconds(10));
            var signals = 0;
            await foreach (var _ in queue.WaitForWorkAsync("outage", stop.Token))
            {
                if (++signals == 3)
                {
                    break;
                }
            }

            signals.Should().Be(3, "the worker polls while the broker is away");
            (await queue.LeaseAsync(new LeaseRequest("outage", 1, TimeSpan.FromMinutes(1)), Cancellation)).Should().ContainSingle().Which.Job.JobId.Should().Be("during");
        }
        finally
        {
            await server.UnpauseAsync(Cancellation);
        }

        await Eventually(async () =>
        {
            await queue.EnqueueAsync(Job($"after-{IdFactory.System.NewGuid():N}", "outage"), null, Cancellation);
            var jetStream = await broker.JetStreamAsync(Cancellation);
            return (await jetStream.GetStreamAsync(broker.JobsStream, cancellationToken: Cancellation)).Info.State.Messages > 1;
        });
    }

    [Fact]
    public async Task A_worker_hears_a_job_at_once__long_before_its_poll_interval()
    {
        var (rows, database, _) = await Rows.CreateAsync();
        await using var _database = database;
        var options = server.Options();
        options.PollInterval = TimeSpan.FromMinutes(5);
        await using var broker = new NatsBroker(options);
        var queue = new NatsJobQueue(rows, broker, NullLogger<NatsJobQueue>.Instance);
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
        await queue.EnqueueAsync(Job("prompt-1", "prompt"), null, Cancellation);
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
    public async Task An_event_that_is_not_an_event__is_set_aside_and_the_next_one_is_handled()
    {
        var options = server.Options();
        await using var broker = new NatsBroker(options);
        var bus = new NatsEventBus(broker, NullLogger<NatsEventBus>.Instance);
        var received = new ConcurrentBag<string>();
        await using var subscription = bus.Subscribe("odd-messages", (received_, _) => { received.Add(received_.Id); return Task.CompletedTask; });
        await bus.PublishAsync(new IntegrationEvent { Id = "warm-up", Type = "t", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}" }, Cancellation);
        await Eventually(() => Task.FromResult(received.Contains("warm-up")));

        var jetStream = await broker.JetStreamAsync(Cancellation);
        (await jetStream.PublishAsync(broker.EventsSubject, "not json"u8.ToArray(), cancellationToken: Cancellation)).EnsureSuccess();
        await bus.PublishAsync(new IntegrationEvent { Id = "after", Type = "t", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}", Workspace = WorkspaceId.New(), TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01" }, Cancellation);

        await Eventually(() => Task.FromResult(received.Contains("after")));
    }

    [Fact]
    public async Task The_health_check__reports_a_server_that_answers__and_one_that_cannot_be_reached()
    {
        await using var broker = new NatsBroker(server.Options());
        var unreachableOptions = server.Options();
        unreachableOptions.Url = new Uri("nats://127.0.0.1:9");
        await using var unreachable = new NatsBroker(unreachableOptions);

        var healthy = await new NatsHealthCheck(broker).CheckHealthAsync(new(), Cancellation);
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        quick.CancelAfter(TimeSpan.FromSeconds(5));
        var failed = await new NatsHealthCheck(unreachable).CheckHealthAsync(new(), quick.Token);

        healthy.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
        failed.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task An_event_held_by_a_host_cut_off_the_network__is_handled_by_another_host_of_its_subscription_within_the_visibility_timeout()
    {
        // Found by the chaos suite of WP-9.9: with a worker cut off the network, the documents whose upload events it had
        // pulled stayed queued for five minutes, the visibility timeout, before another host had the events.
        var options = server.Options();
        await using var partition = new PartitionProxy(options.Url);
        await using var reachable = new NatsBroker(options);
        await using var partitioned = new NatsBroker(Through(options, partition.Address));
        var bus = new NatsEventBus(reachable, NullLogger<NatsEventBus>.Instance);
        var cutOff = new NatsEventBus(partitioned, NullLogger<NatsEventBus>.Instance);
        var heldByTheCutOffHost = new ConcurrentBag<string>();
        var handled = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        string[] events = ["e0", "e1", "e2", "e3", "e4", "e5", "e6", "e7", "e8", "e9", "e10", "e11"];

        // The host that is cut off is the only one listening while the events arrive: the network goes when it has the first.
        await using var first = cutOff.Subscribe("shared", (received, _) =>
        {
            heldByTheCutOffHost.Add(received.Id);
            if (received.Id.StartsWith('e', StringComparison.Ordinal))
            {
                partition.Cut();
            }

            return Task.CompletedTask;
        });
        await cutOff.PublishAsync(Event("warm-up"), Cancellation);
        await Eventually(() => Task.FromResult(heldByTheCutOffHost.Contains("warm-up")));
        foreach (var id in events)
        {
            await bus.PublishAsync(Event(id), Cancellation);
        }

        await Eventually(() => Task.FromResult(heldByTheCutOffHost.Any(id => id.StartsWith('e', StringComparison.Ordinal))));
        var started = TimeProvider.System.GetTimestamp();
        await using var second = bus.Subscribe("shared", (received, _) =>
        {
            handled[received.Id] = true;
            return Task.CompletedTask;
        });

        await Eventually(() => Task.FromResult(events.All(handled.ContainsKey)), TimeSpan.FromSeconds(90));
        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(options.EventVisibilityTimeout + TimeSpan.FromSeconds(30), "an event waits on a host that stopped answering for the visibility timeout at most");
        heldByTheCutOffHost.Should().Contain(id => id.StartsWith('e'), "the cut-off host had pulled events when the network went");

        // The cut-off host's connection ends with the proxy, so that it closes without waiting on the server.
        await partition.DisposeAsync();
    }

    [Fact]
    public async Task A_handler_that_takes_longer_than_the_visibility_timeout__keeps_its_event()
    {
        var options = server.Options();
        options.EventVisibilityTimeout = TimeSpan.FromSeconds(3);
        await using var firstBroker = new NatsBroker(options);
        await using var secondBroker = new NatsBroker(options);
        var firstBus = new NatsEventBus(firstBroker, NullLogger<NatsEventBus>.Instance);
        var secondBus = new NatsEventBus(secondBroker, NullLogger<NatsEventBus>.Instance);
        var deliveries = new ConcurrentQueue<string>();
        async Task HandleAsync(IntegrationEvent received, CancellationToken cancellationToken)
        {
            deliveries.Enqueue(received.Id);
            if (received.Id == "slow")
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            }
        }

        await using var first = firstBus.Subscribe("slow-shared", HandleAsync);
        await using var second = secondBus.Subscribe("slow-shared", HandleAsync);
        await secondBus.PublishAsync(Event("warm-up"), Cancellation);
        await firstBus.PublishAsync(Event("slow"), Cancellation);
        await Eventually(() => Task.FromResult(deliveries.Contains("slow")));
        await Task.Delay(TimeSpan.FromSeconds(14), Cancellation);

        deliveries.Count(id => id == "slow").Should().Be(1, "a host still at work on an event says so, and keeps it");
    }

    private static NatsQueueOptions Through(NatsQueueOptions options, Uri address) => new()
    {
        Url = address,
        Prefix = options.Prefix,
        PollInterval = options.PollInterval,
        EventRetryDelay = options.EventRetryDelay,
        EventVisibilityTimeout = options.EventVisibilityTimeout,
    };

    private static IntegrationEvent Event(string id) => new() { Id = id, Type = "t", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}" };

    private static JobEnvelope Job(string id, string queue) => new() { JobId = id, Queue = queue, JobType = "test.job", FairShareKey = "ws-a" };

    private static async Task Eventually(Func<Task<bool>> condition, TimeSpan within)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (!await condition())
        {
            if (TimeProvider.System.GetElapsedTime(started) > within)
            {
                throw new TimeoutException($"The condition did not hold within {within}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), Cancellation);
        }
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), Cancellation);
        }

        throw new TimeoutException("The condition did not hold in time.");
    }
}

[Trait("Category", "Unit")]
public sealed class BrokerSharedTests
{
    [Fact]
    public void An_event__survives_its_trip_through_a_broker()
    {
        var workspace = WorkspaceId.New();
        var sent = new IntegrationEvent { Id = "e1", Type = "knowledge.document_added", OccurredAt = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero), Payload = """{"a":1}""", Workspace = workspace, TraceParent = "00-abc-def-01" };

        var received = BrokerEvents.Decode(BrokerEvents.Encode(sent));

        received.Should().BeEquivalentTo(sent);
        BrokerEvents.Decode(BrokerEvents.Encode(sent with { Workspace = null, TraceParent = null })).Workspace.Should().BeNull();
        FluentActions.Invoking(() => BrokerEvents.Decode("""{"id":"x"}"""u8)).Should().Throw<JsonException>();
    }

    [Theory]
    [InlineData("knowledge-indexer", "knowledge-indexer")]
    [InlineData("webhooks.delivery", null)]
    [InlineData("a b/c*d>", null)]
    public void A_name__is_kept_when_the_broker_takes_it__and_made_safe_and_distinct_otherwise(string name, string? expected)
    {
        var safe = BrokerNames.Safe(name);

        if (expected is not null)
        {
            safe.Should().Be(expected);
        }
        else
        {
            safe.Should().MatchRegex("^[A-Za-z0-9_-]+$").And.NotBe(BrokerNames.Safe(name + "x"));
        }

        BrokerNames.Safe(new string('a', 300)).Length.Should().BeLessThanOrEqualTo(120);
    }

    [Fact]
    public void The_retry_delay__doubles_up_to_the_longest()
    {
        var delays = Enumerable.Range(1, 6).Select(failed => BrokerNames.Backoff(failed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10))).ToList();

        delays.Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }
}

/// <summary>
/// A TCP proxy in front of the NATS server that can be cut, as a network partition cuts a host off: once cut, it reads
/// and drops what either side sends, without closing a connection, so that neither side notices at once.
/// </summary>
internal sealed class PartitionProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Uri _upstream;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<TcpClient> _sockets = [];
    private readonly Task _accepting;
    private volatile bool _cut;
    private int _disposed;

    public PartitionProxy(Uri upstream)
    {
        _upstream = upstream;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    /// <summary>The address a client connects to instead of the server's.</summary>
    public Uri Address => new($"nats://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

    /// <summary>Cuts every connection through the proxy, now and later.</summary>
    public void Cut() => _cut = true;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _stop.CancelAsync();
        _listener.Stop();
        foreach (var socket in _sockets)
        {
            socket.Dispose();
        }

        try
        {
            await _accepting;
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The proxy stopped while it was accepting.
        }

        _listener.Dispose();
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            _sockets.Add(client);
            var server = new TcpClient();
            _sockets.Add(server);
            await server.ConnectAsync(_upstream.Host, _upstream.Port, _stop.Token);
            _ = PumpAsync(client.GetStream(), server.GetStream());
            _ = PumpAsync(server.GetStream(), client.GetStream());
        }
    }

    private async Task PumpAsync(NetworkStream from, NetworkStream to)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var read = await from.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    return;
                }

                if (!_cut)
                {
                    await to.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // The connection or the proxy ended.
        }
    }
}
