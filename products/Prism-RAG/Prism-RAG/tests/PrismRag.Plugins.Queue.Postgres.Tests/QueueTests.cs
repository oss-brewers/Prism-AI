using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Plugins.Queue.Postgres.Tests;

[Trait("Category", "Integration")]
public sealed class FairShareLeaseTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
    private QueueDatabase _database = null!;
    private PostgresJobQueue _queue = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await QueueServer.CreateAsync(Cancellation);
        _queue = new PostgresJobQueue(_database, _time);
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public async Task Lease__a_busy_and_a_quiet_workspace__the_quiet_ones_jobs_come_within_the_first_ten(int batch)
    {
        await EnqueueAsync("a", 100);
        await EnqueueAsync("b", 5);

        var first = await LeaseAsync(10, batch, complete: false);

        first.Count(key => key == "b").Should().Be(5);
    }

    [Fact]
    public async Task Lease__workers_that_finish_at_once__still_take_the_keys_in_turn()
    {
        await EnqueueAsync("a", 100);
        await EnqueueAsync("b", 5);

        var first = await LeaseAsync(10, batch: 1, complete: true);

        first.Should().Equal("a", "b", "a", "b", "a", "b", "a", "b", "a", "b");
    }

    [Fact]
    public async Task Lease__within_a_key__higher_priority_first_then_oldest()
    {
        await _queue.EnqueueAsync(Job("a", "low-1"), new EnqueueOptions { Priority = 0 }, Cancellation);
        await _queue.EnqueueAsync(Job("a", "high"), new EnqueueOptions { Priority = 9 }, Cancellation);
        await _queue.EnqueueAsync(Job("a", "low-2"), new EnqueueOptions { Priority = 0 }, Cancellation);

        var leased = await _queue.LeaseAsync(new LeaseRequest("fair", 3, TimeSpan.FromMinutes(1)), Cancellation);

        leased.Select(job => job.Job.JobId).Should().Equal("high", "low-1", "low-2");
    }

    [Fact]
    public async Task Lease__ten_keys_one_of_them_with_a_backlog__every_key_is_served_within_the_first_ten()
    {
        await EnqueueAsync("k0", 100);
        for (var key = 1; key < 10; key++)
        {
            await EnqueueAsync($"k{key}", 3);
        }

        var finished = await LeaseAsync(10, batch: 1, complete: true);
        var held = await LeaseAsync(10, batch: 1, complete: false);

        finished.Distinct().Should().HaveCount(10, "workers that finish at once still serve every key in turn");
        held.Distinct().Should().HaveCount(10, "workers that hold their jobs serve every key before any second job");
    }

    private async Task EnqueueAsync(string key, int count)
    {
        for (var index = 0; index < count; index++)
        {
            await _queue.EnqueueAsync(Job(key, $"{key}-{index}"), null, Cancellation);
        }
    }

    private async Task<List<string>> LeaseAsync(int total, int batch, bool complete)
    {
        var keys = new List<string>();
        while (keys.Count < total)
        {
            foreach (var job in await _queue.LeaseAsync(new LeaseRequest("fair", Math.Min(batch, total - keys.Count), TimeSpan.FromMinutes(1)), Cancellation))
            {
                keys.Add(job.Job.FairShareKey!);
                if (complete)
                {
                    await _queue.CompleteAsync(job.Token, Cancellation);
                }
            }
        }

        return keys;
    }

    private static JobEnvelope Job(string key, string id) => new() { JobId = id, Queue = "fair", JobType = "test.job", FairShareKey = key };
}

[Trait("Category", "Integration")]
public sealed class LeaseReaperTests : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
    private QueueDatabase _database = null!;
    private PostgresJobQueue _queue = null!;
    private LeaseReaper _reaper = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await QueueServer.CreateAsync(Cancellation, options =>
        {
            options.MaximumLeases = 2;
            options.EventRetention = TimeSpan.FromMinutes(10);
        });
        _queue = new PostgresJobQueue(_database, _time);
        _reaper = new LeaseReaper(_database, _time, NullLogger<LeaseReaper>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        _reaper.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Run__an_expired_lease__returns_the_job_and_the_next_lease_counts_the_attempt()
    {
        await _queue.EnqueueAsync(Job("one"), null, Cancellation);
        await LeaseAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var round = await _reaper.RunOnceAsync(Cancellation);
        var stats = await _queue.GetStatsAsync("reaped", Cancellation);
        var again = await LeaseAsync();

        round.Returned.Should().Be(1);
        stats.Ready.Should().Be(1);
        stats.Leased.Should().Be(0);
        again.Should().ContainSingle().Which.Attempt.Should().Be(2);
    }

    [Fact]
    public async Task Run__a_lease_that_ran_out_on_the_last_allowed_lease__sets_the_job_aside()
    {
        await _queue.EnqueueAsync(Job("doomed"), null, Cancellation);
        for (var lease = 1; lease <= 2; lease++)
        {
            (await LeaseAsync()).Should().ContainSingle();
            _time.Advance(TimeSpan.FromMinutes(2));
        }

        var leasedOnceMore = await LeaseAsync();
        var round = await _reaper.RunOnceAsync(Cancellation);
        var stats = await _queue.GetStatsAsync("reaped", Cancellation);

        leasedOnceMore.Should().BeEmpty("the job had its last lease");
        round.Exhausted.Should().Be(1);
        stats.DeadLettered.Should().Be(1);
        (stats.Ready + stats.Leased + stats.Delayed).Should().Be(0);
        (await QueueServer.CountAsync(_database, "SELECT count(*) FROM job_dead_letters WHERE reason LIKE '%last allowed lease%'")).Should().Be(1);
    }

    [Fact]
    public async Task Run__a_held_lease__is_left_alone()
    {
        await _queue.EnqueueAsync(Job("busy"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();

        var round = await _reaper.RunOnceAsync(Cancellation);

        round.Should().Be(new ReaperRound(0, 0, 0));
        await _queue.CompleteAsync(leased.Token, Cancellation);
    }

    [Fact]
    public async Task Run__events_every_subscription_received__are_removed_after_the_retention()
    {
        var bus = new PostgresEventBus(_database, _time, NullLogger<PostgresEventBus>.Instance);

        // A subscription stays registered after its handler stops, so its deliveries wait for it.
        await bus.Subscribe("waiting", (_, _) => Task.CompletedTask).DisposeAsync();
        await bus.PublishAsync(Event("kept"), Cancellation);
        await bus.PublishAsync(Event("delivered"), Cancellation);
        await _database.ExecuteAsync("DELETE FROM bus_deliveries WHERE event_sequence = (SELECT sequence FROM bus_events WHERE id = 'delivered')", Cancellation);
        _time.Advance(TimeSpan.FromMinutes(11));

        var round = await _reaper.RunOnceAsync(Cancellation);

        round.EventsRemoved.Should().Be(1, "an event with a delivery still waiting is kept");
        (await QueueServer.CountAsync(_database, "SELECT count(*) FROM bus_events WHERE id = 'kept'")).Should().Be(1);
    }

    [Fact]
    public async Task Execute__runs_rounds_until_stopped()
    {
        await _queue.EnqueueAsync(Job("one"), null, Cancellation);
        await LeaseAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        await _reaper.StartAsync(Cancellation);
        await Testing.Infrastructure.Eventually.BecomesTrueAsync(
            async () => (await _queue.GetStatsAsync("reaped", Cancellation)).Ready == 1,
            "the reaper's first round to return the job",
            cancellationToken: Cancellation);
        await _reaper.StopAsync(Cancellation);

        _reaper.ExecuteTask!.Status.Should().Be(TaskStatus.RanToCompletion);
    }

    private Task<IReadOnlyList<LeasedJob>> LeaseAsync() => _queue.LeaseAsync(new LeaseRequest("reaped", 1, TimeSpan.FromMinutes(1)), Cancellation);

    private static JobEnvelope Job(string id) => new() { JobId = id, Queue = "reaped", JobType = "test.job" };

    private static IntegrationEvent Event(string id) => new() { Id = id, Type = "test.event", OccurredAt = DateTimeOffset.UnixEpoch, Payload = "{}" };
}

[Trait("Category", "Unit")]
public sealed class QueuePostgresPluginTests
{
    [Fact]
    public void Manifest__names_the_three_ports_and_the_options()
    {
        var manifest = new QueuePostgresPlugin().Manifest;

        manifest.Id.Should().Be("queue.postgres");
        manifest.Implements.Should().BeEquivalentTo([PortId.JobQueue, PortId.EventBus, PortId.Leases]);
        manifest.OptionsType.Should().Be<QueuePostgresOptions>();
        manifest.License.Should().Be("Apache-2.0");
    }

    [Fact]
    public void Host__selecting_postgres_for_the_three_ports__serves_them_from_the_plugin()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddPrismRagPlugins(Settings(("Prism:Rag:Plugins:Catalogue:queue.postgres:ConnectionString", "Host=localhost;Database=never_opened")), new Environment(), Catalog());
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<PortResolver<IJobQueue>>().Resolve().Should().BeOfType<PostgresJobQueue>();
        provider.GetRequiredService<PortResolver<IEventBus>>().Resolve().Should().BeOfType<PostgresEventBus>();
        provider.GetRequiredService<PortResolver<ILeaseProvider>>().Resolve().Should().BeOfType<PostgresLeaseProvider>();
        provider.GetServices<IHostedService>().Should().Contain(service => service is LeaseReaper);
    }

    [Fact]
    public void Host__without_a_connection_string__refuses_to_start_naming_the_setting()
    {
        var services = new ServiceCollection();

        var act = () => services.AddPrismRagPlugins(Settings(), new Environment(), Catalog());

        act.Should().Throw<PluginLoadException>().WithMessage("*ConnectionString*");
    }

    private static PluginCatalog Catalog() => PluginCatalog.FromAssemblies(typeof(QueuePostgresPlugin).Assembly);

    private static IConfiguration Settings(params (string Key, string? Value)[] more)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = QueuePostgresPlugin.PluginId,
            ["Prism:Rag:Plugins:JobQueue:Provider"] = QueuePostgresPlugin.ProviderKey,
            ["Prism:Rag:Plugins:EventBus:Provider"] = QueuePostgresPlugin.ProviderKey,
            ["Prism:Rag:Plugins:Leases:Provider"] = QueuePostgresPlugin.ProviderKey,
        };
        foreach (var (key, value) in more)
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Queue.Postgres.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

[Trait("Category", "Integration")]
public sealed class QueueDatabaseHealthCheckTests
{
    [Fact]
    public async Task Check__database_answers__is_healthy_and_otherwise_unhealthy()
    {
        await using var database = await QueueServer.CreateAsync(TestContext.Current.CancellationToken);
        await using var missing = new QueueDatabase(new QueuePostgresOptions { ConnectionString = "Host=127.0.0.1;Port=1;Database=none;Timeout=1" });
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration(QueueDatabaseHealthCheck.Name, _ => null!, HealthStatus.Unhealthy, null) };

        var healthy = await new QueueDatabaseHealthCheck(database).CheckHealthAsync(context, TestContext.Current.CancellationToken);
        var unhealthy = await new QueueDatabaseHealthCheck(missing).CheckHealthAsync(context, TestContext.Current.CancellationToken);

        healthy.Status.Should().Be(HealthStatus.Healthy);
        unhealthy.Status.Should().Be(HealthStatus.Unhealthy);
    }
}
