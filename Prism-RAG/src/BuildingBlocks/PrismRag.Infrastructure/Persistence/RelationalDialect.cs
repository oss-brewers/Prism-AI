using System.Globalization;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// The SQL that differs from one database to another, in one place (design document 02, section 10). Code
/// that writes SQL by hand asks the dialect for these fragments, so that a second provider changes the
/// dialect and not every caller. Values are always passed as parameters; the fragments take the names of
/// those parameters, and table names only after <see cref="SqlIdentifier.Require"/> has checked them.
/// </summary>
public interface IRelationalDialect
{
    /// <summary>The clause that locks the rows a query selects and skips rows another transaction has locked.</summary>
    string ForUpdateSkipLocked { get; }

    /// <summary>A statement that wakes the listeners of a channel with a payload.</summary>
    string Notify(string channelParameter, string payloadParameter);

    /// <summary>A statement that takes a lock on a 64-bit key until the transaction ends.</summary>
    string AdvisoryTransactionLock(string keyParameter);

    /// <summary>A statement that sets the workspace the row-level security policies admit, until the transaction ends.</summary>
    string SetWorkspace(string workspaceParameter);

    /// <summary>The statements that enable row-level security on a workspace-owned table with the policy of design document 02, section 7.</summary>
    IReadOnlyList<string> EnableWorkspaceRowLevelSecurity(string table);

    /// <summary>The statement that creates the monthly partitions of a table partitioned by month, starting with the current month.</summary>
    string CreateMonthlyPartitions(string table, int months);
}

/// <summary>The dialect of PostgreSQL.</summary>
public sealed class PostgresDialect : IRelationalDialect
{
    /// <summary>The setting that holds the current workspace for the row-level security policies.</summary>
    public const string WorkspaceSetting = "prismrag.workspace_id";

    /// <summary>The name of the policy every workspace-owned table carries.</summary>
    public const string WorkspacePolicy = "workspace_isolation";

    /// <summary>The one instance; the dialect has no state.</summary>
    public static PostgresDialect Instance { get; } = new();

    /// <inheritdoc />
    public string ForUpdateSkipLocked => "FOR UPDATE SKIP LOCKED";

    /// <inheritdoc />
    public string Notify(string channelParameter, string payloadParameter) =>
        $"SELECT pg_notify({Parameter(channelParameter)}, {Parameter(payloadParameter)})";

    /// <inheritdoc />
    public string AdvisoryTransactionLock(string keyParameter) => $"SELECT pg_advisory_xact_lock({Parameter(keyParameter)})";

    /// <inheritdoc />
    public string SetWorkspace(string workspaceParameter) =>
        $"SELECT set_config('{WorkspaceSetting}', {Parameter(workspaceParameter)}, true)";

    /// <inheritdoc />
    public IReadOnlyList<string> EnableWorkspaceRowLevelSecurity(string table)
    {
        SqlIdentifier.Require(table, nameof(table));
        // current_setting(..., true) is null when nothing was set, and a comparison with null admits no row:
        // a connection that forgot to say its workspace sees nothing rather than everything.
        const string Predicate = $"workspace_id = current_setting('{WorkspaceSetting}', true)::uuid";
        return
        [
            $"ALTER TABLE \"{table}\" ENABLE ROW LEVEL SECURITY",
            $"DROP POLICY IF EXISTS {WorkspacePolicy} ON \"{table}\"",
            $"CREATE POLICY {WorkspacePolicy} ON \"{table}\" USING ({Predicate}) WITH CHECK ({Predicate})",
        ];
    }

    /// <inheritdoc />
    public string CreateMonthlyPartitions(string table, int months)
    {
        SqlIdentifier.Require(table, nameof(table));
        ArgumentOutOfRangeException.ThrowIfLessThan(months, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(months, 120);

        // The months are counted from the day the statement runs, so a migration written today still creates
        // the partitions that are current when it is applied. Partitions that exist already are left alone.
        return string.Create(CultureInfo.InvariantCulture, $"""
            DO $partitions$
            DECLARE
                first_month date := date_trunc('month', now())::date;
                month_start date;
            BEGIN
                FOR i IN 0..{months - 1} LOOP
                    month_start := (first_month + make_interval(months => i))::date;
                    EXECUTE format(
                        'CREATE TABLE IF NOT EXISTS %I PARTITION OF %I FOR VALUES FROM (%L) TO (%L)',
                        '{table}_' || to_char(month_start, 'YYYY_MM'),
                        '{table}',
                        month_start,
                        (month_start + interval '1 month')::date);
                END LOOP;
            END
            $partitions$
            """);
    }

    private static string Parameter(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var plain = name.TrimStart('@');
        SqlIdentifier.Require(plain, nameof(name));
        return "@" + plain;
    }
}
