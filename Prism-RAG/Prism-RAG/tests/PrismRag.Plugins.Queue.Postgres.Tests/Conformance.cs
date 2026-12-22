using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Queue.Postgres.Tests;

/// <summary>The queue on a database of its own, with a fake clock the kit moves.</summary>
public sealed class PostgresJobQueueFixture : JobQueueFixture
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
    private QueueDatabase? _database;
    private IJobQueue? _queue;

    public override IJobQueue Queue => _queue!;

    public override async ValueTask InitializeAsync()
    {
        _database = await QueueServer.CreateAsync(CancellationToken.None, options => options.PollInterval = TimeSpan.FromMilliseconds(500));
        _queue = new PostgresJobQueue(_database, _time);
    }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _time.Advance(duration);
        return Task.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class PostgresJobQueueConformance(PostgresJobQueueFixture fixture)
    : JobQueueConformanceTests<PostgresJobQueueFixture>(fixture), IClassFixture<PostgresJobQueueFixture>;

/// <summary>The lease provider on a database of its own, with a fake clock the kit moves.</summary>
public sealed class PostgresLeaseProviderFixture : LeaseProviderFixture
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
    private QueueDatabase? _database;
    private ILeaseProvider? _leases;

    public override ILeaseProvider Leases => _leases!;

    public override async ValueTask InitializeAsync()
    {
        _database = await QueueServer.CreateAsync(CancellationToken.None);
        _leases = new PostgresLeaseProvider(_database, _time);
    }

    public override Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _time.Advance(duration);
        return Task.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class PostgresLeaseProviderConformance(PostgresLeaseProviderFixture fixture)
    : LeaseProviderConformanceTests<PostgresLeaseProviderFixture>(fixture), IClassFixture<PostgresLeaseProviderFixture>;

/// <summary>The bus on a database of its own, on real time, with short waits so that redelivery comes quickly.</summary>
public sealed class PostgresEventBusFixture : EventBusFixture
{
    private QueueDatabase? _database;
    private IEventBus? _bus;

    public override IEventBus Bus => _bus!;

    public override async ValueTask InitializeAsync()
    {
        _database = await QueueServer.CreateAsync(CancellationToken.None, options =>
        {
            options.PollInterval = TimeSpan.FromMilliseconds(500);
            options.EventRetryDelay = TimeSpan.FromMilliseconds(200);
        });
        _bus = new PostgresEventBus(_database, TimeProvider.System, NullLogger<PostgresEventBus>.Instance);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class PostgresEventBusConformance(PostgresEventBusFixture fixture)
    : EventBusConformanceTests<PostgresEventBusFixture>(fixture), IClassFixture<PostgresEventBusFixture>;
