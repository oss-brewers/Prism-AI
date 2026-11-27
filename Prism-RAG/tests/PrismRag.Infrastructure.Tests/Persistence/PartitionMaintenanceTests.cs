using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Persistence;

[Trait("Category", "Integration")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class PartitionMaintenanceTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string Month(DateOnly month) => month.ToString("yyyy_MM", System.Globalization.CultureInfo.InvariantCulture);

    private static DateOnly ThisMonth
    {
        get
        {
            var now = TimeProvider.System.GetUtcNow().UtcDateTime;
            return new DateOnly(now.Year, now.Month, 1);
        }
    }

    private async Task<string> TableAsync(params DateOnly[] months)
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await ExecuteAsync(connection, "CREATE TABLE maintained (id bigint NOT NULL, at timestamp with time zone NOT NULL) PARTITION BY RANGE (at)");
        await ExecuteAsync(connection, "CREATE TABLE maintained_default PARTITION OF maintained DEFAULT");
        foreach (var month in months)
        {
            await ExecuteAsync(connection, $"CREATE TABLE maintained_{Month(month)} PARTITION OF maintained FOR VALUES FROM ('{month:yyyy-MM-dd}') TO ('{month.AddMonths(1):yyyy-MM-dd}')");
        }

        return database;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    private static async Task<List<string>> PartitionsAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT child.relname FROM pg_inherits i JOIN pg_class child ON child.oid = i.inhrelid JOIN pg_class parent ON parent.oid = i.inhparent WHERE parent.relname = 'maintained' ORDER BY 1", connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var names = new List<string>();
        while (await reader.ReadAsync(Cancellation))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static PartitionMaintenance Maintenance(string database, int monthsAhead, int? retention)
    {
        var services = new ServiceCollection().AddPartitionedTable("maintained", monthsAhead, retention).BuildServiceProvider();
        return new PartitionMaintenance(services.GetServices<PartitionedTable>(), new PersistenceOptions { ConnectionString = database }, TimeProvider.System);
    }

    [Fact]
    public async Task Future_partitions__are_made_ahead()
    {
        var database = await TableAsync();

        await Maintenance(database, monthsAhead: 3, retention: null).RunAsync(Cancellation);

        (await PartitionsAsync(database)).Should().Contain(
            [$"maintained_{Month(ThisMonth)}", $"maintained_{Month(ThisMonth.AddMonths(1))}", $"maintained_{Month(ThisMonth.AddMonths(2))}"]);
    }

    [Fact]
    public async Task Partitions_beyond_the_retention__are_dropped__and_the_kept_ones_stay()
    {
        var database = await TableAsync(ThisMonth.AddMonths(-14), ThisMonth.AddMonths(-13), ThisMonth.AddMonths(-12), ThisMonth.AddMonths(-1));

        var results = await Maintenance(database, monthsAhead: 1, retention: 13).RunAsync(Cancellation);

        var partitions = await PartitionsAsync(database);
        results.Single().Dropped.Should().BeEquivalentTo($"maintained_{Month(ThisMonth.AddMonths(-14))}", $"maintained_{Month(ThisMonth.AddMonths(-13))}");
        partitions.Should().Contain([$"maintained_{Month(ThisMonth.AddMonths(-12))}", $"maintained_{Month(ThisMonth.AddMonths(-1))}", "maintained_default"]);
    }

    [Fact]
    public async Task The_current_partition__is_never_dropped__nor_the_default__nor_a_table_kept_whole()
    {
        var database = await TableAsync(ThisMonth.AddMonths(-1));

        await Maintenance(database, monthsAhead: 1, retention: 1).RunAsync(Cancellation);
        var partitions = await PartitionsAsync(database);

        partitions.Should().Contain([$"maintained_{Month(ThisMonth)}", "maintained_default"]);
        partitions.Should().NotContain($"maintained_{Month(ThisMonth.AddMonths(-1))}");

        var whole = await TableAsync(ThisMonth.AddMonths(-40));
        await Maintenance(whole, monthsAhead: 1, retention: null).RunAsync(Cancellation);
        (await PartitionsAsync(whole)).Should().Contain($"maintained_{Month(ThisMonth.AddMonths(-40))}");
    }

    [Fact]
    public void A_partition_name__says_its_month__and_other_names_say_none()
    {
        PartitionMaintenance.MonthOf("usage_events", "usage_events_2026_11").Should().Be(new DateOnly(2026, 11, 1));
        PartitionMaintenance.MonthOf("usage_events", "usage_events_default").Should().BeNull();
        PartitionMaintenance.MonthOf("usage_events", "audit_events_2026_11").Should().BeNull();
        var noMonths = () => new ServiceCollection().AddPartitionedTable("t", 0, null);
        var keepNothing = () => new ServiceCollection().AddPartitionedTable("t", 1, 0);
        noMonths.Should().Throw<ArgumentOutOfRangeException>();
        keepNothing.Should().Throw<ArgumentOutOfRangeException>();
    }
}
