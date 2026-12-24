using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// A table partitioned by month (design document 02, section 3): how many months of partitions are made ahead, and how
/// many months are kept before the oldest partitions are dropped, or none to keep them all.
/// </summary>
/// <param name="Table">The partitioned table.</param>
/// <param name="MonthsAhead">The months of partitions made ahead, the current one included.</param>
/// <param name="RetentionMonths">The months kept, the current one included; null keeps every month.</param>
public sealed record PartitionedTable(string Table, int MonthsAhead, int? RetentionMonths);

/// <summary>Registers the partitioned tables of the modules.</summary>
public static class PartitionedTableExtensions
{
    /// <summary>Registers a partitioned table for <see cref="PartitionMaintenance"/>.</summary>
    public static IServiceCollection AddPartitionedTable(this IServiceCollection services, string table, int monthsAhead, int? retentionMonths)
    {
        ArgumentNullException.ThrowIfNull(services);
        SqlIdentifier.Require(table, nameof(table));
        ArgumentOutOfRangeException.ThrowIfLessThan(monthsAhead, 1);
        if (retentionMonths is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionMonths), retentionMonths, "At least the current month is kept.");
        }

        services.AddSingleton(new PartitionedTable(table, monthsAhead, retentionMonths));
        return services;
    }
}

/// <summary>What a maintenance pass did to one table.</summary>
/// <param name="Table">The table.</param>
/// <param name="Dropped">The partitions it dropped, by name.</param>
public sealed record PartitionMaintenanceResult(string Table, IReadOnlyList<string> Dropped);

/// <summary>
/// Makes the coming months' partitions of every partitioned table and drops the partitions of months beyond a table's
/// retention. The current month's partition, and the default partition, are never dropped. It works with the login of
/// the connection string, not the application role, which owns no table: partitions are made and dropped by the owner.
/// </summary>
public sealed class PartitionMaintenance(IEnumerable<PartitionedTable> tables, PersistenceOptions options, TimeProvider timeProvider)
{
    /// <summary>Maintains every registered table.</summary>
    public async Task<IReadOnlyList<PartitionMaintenanceResult>> RunAsync(CancellationToken cancellationToken)
    {
        var results = new List<PartitionMaintenanceResult>();
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (var table in tables.DistinctBy(table => table.Table, StringComparer.Ordinal))
        {
            await ExecuteAsync(connection, PostgresDialect.Instance.CreateMonthlyPartitions(table.Table, table.MonthsAhead), cancellationToken).ConfigureAwait(false);
            results.Add(new PartitionMaintenanceResult(table.Table, table.RetentionMonths is { } kept ? await DropExpiredAsync(connection, table.Table, kept, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false) : []));
        }

        return results;
    }

    /// <summary>
    /// Drops the partitions of a table older than the months kept, the current month included, for a retention that a
    /// runtime setting decides rather than the registration (the audit log's, WP-9.3), as of the moment given; answers
    /// the partitions dropped.
    /// </summary>
    public async Task<IReadOnlyList<string>> DropExpiredAsync(string table, int keptMonths, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentOutOfRangeException.ThrowIfLessThan(keptMonths, 1);
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await DropExpiredAsync(connection, table, keptMonths, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The month a partition of the table holds, read from its name (<c>table_YYYY_MM</c>), or null for another partition.</summary>
    public static DateOnly? MonthOf(string table, string partition)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(partition);
        var prefix = table + "_";
        return partition.StartsWith(prefix, StringComparison.Ordinal)
            && DateOnly.TryParseExact(partition[prefix.Length..], "yyyy_MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? month
            : null;
    }

    private static async Task<IReadOnlyList<string>> DropExpiredAsync(NpgsqlConnection connection, string table, int kept, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var now = at.UtcDateTime;
        var oldestKept = new DateOnly(now.Year, now.Month, 1).AddMonths(-(kept - 1));
        var partitions = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT child.relname FROM pg_inherits i JOIN pg_class child ON child.oid = i.inhrelid JOIN pg_class parent ON parent.oid = i.inhparent WHERE parent.relname = @table",
            connection))
        {
            list.Parameters.AddWithValue("table", table);
            await using var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                partitions.Add(reader.GetString(0));
            }
        }

        var dropped = new List<string>();
        foreach (var partition in partitions.Order(StringComparer.Ordinal))
        {
            if (MonthOf(table, partition) is { } month && month < oldestKept)
            {
                await ExecuteAsync(connection, $"DROP TABLE IF EXISTS \"{SqlIdentifier.Require(partition, nameof(partition))}\"", cancellationToken).ConfigureAwait(false);
                dropped.Add(partition);
            }
        }

        return dropped;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
