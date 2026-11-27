using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Platform.Maintenance;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class PartitionMaintenanceJobTests(PostgresFixture server)
{
    private static readonly HostRoleOptions _scheduler = HostRoleOptions.FromConfiguration(new ConfigurationBuilder().Build(), HostKind.Worker);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static PartitionMaintenanceJob Job(string database, HostRoleOptions? roles)
    {
        var tables = new ServiceCollection().AddPartitionedTable("kept", monthsAhead: 2, retentionMonths: null).BuildServiceProvider().GetServices<PartitionedTable>();
        return new PartitionMaintenanceJob(new PartitionMaintenance(tables, new PersistenceOptions { ConnectionString = database }, TimeProvider.System), TimeProvider.System, NullLogger<PartitionMaintenanceJob>.Instance, roles);
    }

    [Fact]
    public async Task On_the_scheduler_role__the_job_keeps_the_partitions_when_it_starts()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Cancellation);
            await using var create = new NpgsqlCommand("CREATE TABLE kept (at timestamp with time zone NOT NULL) PARTITION BY RANGE (at)", connection);
            await create.ExecuteNonQueryAsync(Cancellation);
        }

        using var job = Job(database, _scheduler);
        await job.StartAsync(Cancellation);
        await Eventually.BecomesTrueAsync(async () => await PartitionCountAsync(database) == 2, "the job makes this month's and next month's partitions", cancellationToken: Cancellation);
        await job.StopAsync(Cancellation);
    }

    [Fact]
    public async Task A_failed_run__is_logged_and_the_job_goes_on__and_a_host_without_the_role_does_nothing()
    {
        using var failing = Job("Host=127.0.0.1;Port=1;Timeout=1;Username=nobody", _scheduler);
        using var idle = Job("Host=127.0.0.1;Port=1", roles: null);

        await failing.StartAsync(Cancellation);
        await idle.StartAsync(Cancellation);
        await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);

        failing.ExecuteTask!.IsCompleted.Should().BeFalse("a failed run waits for the next");
        idle.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        await failing.StopAsync(Cancellation);
    }

    private static async Task<int> PartitionCountAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM pg_inherits i JOIN pg_class parent ON parent.oid = i.inhparent WHERE parent.relname = 'kept'", connection);
        return Convert.ToInt32(await count.ExecuteScalarAsync(Cancellation), System.Globalization.CultureInfo.InvariantCulture);
    }
}
