using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>The store's readiness check and the edges of the queue, leases and dispatcher.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class HealthAndEdgeTests(PostgreSqlFixture postgres)
{
    private static Task<HealthCheckResult> CheckAsync(StudioDataSource source) =>
        new StudioStoreHealthCheck(source).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_store_is_healthy_at_the_version_this_build_needs()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        (await CheckAsync(db.Source)).Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task An_unmigrated_database_is_unhealthy_and_says_to_run_the_migrator()
    {
        var owner = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(owner);
        var result = await CheckAsync(new StudioDataSource(source));
        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Description.Should().Contain("Run the migrator");
    }

    [Fact]
    public async Task An_unreachable_database_is_unhealthy_without_its_connection_string()
    {
        await using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=secret-value;Timeout=2");
        var result = await CheckAsync(new StudioDataSource(source));
        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Description.Should().NotContain("secret-value");
    }

    [Fact]
    public async Task A_worker_renews_the_lease_it_holds()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
        var queue = new PostgreSqlJobQueue(db.Source, time);
        var ct = TestContext.Current.CancellationToken;
        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            await queue.EnqueueAsync(new JobRequest("mail", "invite", System.Text.Json.JsonElement.Parse("{}")) { FairKey = "k", TraceParent = "00-x" }, ct);
        }

        var job = (await queue.LeaseAsync("mail", "w1", 1, TimeSpan.FromSeconds(30), ct)).Single();
        job.TraceParent.Should().Be("00-x");
        time.Advance(TimeSpan.FromSeconds(20));
        (await queue.RenewAsync(job.Id, "w1", TimeSpan.FromSeconds(30), ct)).Should().BeTrue();
        time.Advance(TimeSpan.FromSeconds(20));
        (await queue.LeaseAsync("mail", "w2", 1, TimeSpan.FromSeconds(30), ct)).Should().BeEmpty("the renewed lease has not run out");
    }

    [Fact]
    public async Task A_dispatcher_without_the_lease_delivers_nothing()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var leases = new PostgreSqlLeaseStore(db.Source, TimeProvider.System);
        (await leases.TryAcquireAsync(OutboxDispatcher.LeaseName, "another-instance", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken)).Should().BeTrue();
        var dispatcher = new OutboxDispatcher(db.Source, leases, [], TimeProvider.System, NullLogger<OutboxDispatcher>.Instance);
        (await dispatcher.DispatchOnceAsync(TestContext.Current.CancellationToken)).Should().Be(0);
    }

    [Fact]
    public async Task The_dispatcher_runs_until_it_is_stopped()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var dispatcher = new OutboxDispatcher(db.Source, new PostgreSqlLeaseStore(db.Source, TimeProvider.System), [], TimeProvider.System, NullLogger<OutboxDispatcher>.Instance)
        { Period = TimeSpan.FromMilliseconds(50) };
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await dispatcher.StopAsync(TestContext.Current.CancellationToken);
    }
}

/// <summary>Registrations and arguments that need no database.</summary>
public sealed class StoreRegistrationTests
{
    [Fact]
    public void A_delivering_role_adds_the_outbox_dispatcher()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddPrismStudioOutboxDispatch();
        services.Should().ContainSingle(d => d.ImplementationType == typeof(OutboxDispatcher));
    }

    [Fact]
    public async Task A_transaction_for_a_workspace_needs_one()
    {
        await using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=y");
        await FluentActions.Awaiting(() => new StudioDataSource(source).BeginForAsync(default, TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<ArgumentException>();
    }
}
