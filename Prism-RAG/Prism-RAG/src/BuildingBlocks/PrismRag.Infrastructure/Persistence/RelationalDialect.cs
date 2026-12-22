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

    /// <summary>
    /// The statements a host runs on every connection it opens: take the application role, then set the session's
    /// workspace and scope for the row-level security policies. No role is taken when <paramref name="role"/> is empty.
    /// </summary>
    string SessionScope(string? role, string workspaceParameter, string scopeParameter);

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

    /// <summary>The setting that says the session runs in a system scope, which the policies let through.</summary>
    public const string ScopeSetting = "prismrag.scope";

    /// <summary>The value of <see cref="ScopeSetting"/> in a system scope.</summary>
    public const string SystemScopeValue = "system";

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
    public string SessionScope(string? role, string workspaceParameter, string scopeParameter)
    {
        var settings = $"SELECT set_config('{WorkspaceSetting}', {Parameter(workspaceParameter)}, false), set_config('{ScopeSetting}', {Parameter(scopeParameter)}, false)";
        return string.IsNullOrEmpty(role) ? settings : $"SET ROLE {SqlIdentifier.Require(role, nameof(role))}; {settings}";
    }

    /// <inheritdoc />
    public IReadOnlyList<string> EnableWorkspaceRowLevelSecurity(string table)
    {
        SqlIdentifier.Require(table, nameof(table));
        // current_setting(..., true) is null when nothing was set, and empty once a pooled connection has had it set
        // and reset; either way the comparison admits no row: a connection that forgot to say its workspace sees
        // nothing rather than everything. A system scope, opened in code and audited, admits every row.
        const string Predicate = $"(workspace_id = NULLIF(current_setting('{WorkspaceSetting}', true), '')::uuid OR current_setting('{ScopeSetting}', true) = '{SystemScopeValue}')";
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

/// <summary>
/// The relational database a deployment keeps its data in (design document 02, section 10). PostgreSQL is the default
/// and the only one the hosts run against; MySQL is tier 2 (WP-10.3): its schema, migrator and tenancy enforcement exist,
/// and the hosts refuse it until the services that write SQL by hand speak it.
/// </summary>
public enum RelationalProvider
{
    /// <summary>PostgreSQL 17, with row-level security, the default.</summary>
    Postgres = 0,

    /// <summary>MySQL 8.4, tier 2: workspace scope enforced by the query filters, the save-time guard and triggers.</summary>
    MySql = 1,
}

/// <summary>The dialect of each provider.</summary>
public static class RelationalDialects
{
    /// <summary>The dialect of a provider.</summary>
    public static IRelationalDialect For(RelationalProvider provider) => provider switch
    {
        RelationalProvider.Postgres => PostgresDialect.Instance,
        RelationalProvider.MySql => MySqlDialect.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "There is no dialect for this provider."),
    };

    /// <summary>
    /// Reads a provider's name as the setting <c>PrismRag:Database:Provider</c> gives it: <c>Postgres</c> (also
    /// <c>PostgreSQL</c>) or <c>MySql</c>, in any case; empty is the default, PostgreSQL.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not a provider's.</exception>
    public static RelationalProvider Parse(string? name) => name?.Trim().ToUpperInvariant() switch
    {
        null or "" or "POSTGRES" or "POSTGRESQL" => RelationalProvider.Postgres,
        "MYSQL" => RelationalProvider.MySql,
        _ => throw new ArgumentException($"'{name}' is not a relational provider. The providers are Postgres and MySql.", nameof(name)),
    };
}

/// <summary>
/// The dialect of MySQL 8.4 (tier 2). MySQL has no row-level security, no notifications and no transaction-scoped
/// advisory locks, so: the session's workspace and scope are user variables, which the triggers of every
/// workspace-owned table compare a written row with (<see cref="EnableWorkspaceRowLevelSecurity"/>); a notification is
/// nothing, and listeners poll; a transaction lock is the row of its key in <see cref="LockTable"/>, held until the
/// transaction ends. Reads are kept to the workspace by the query filters (<c>WorkspaceFilter</c>), not by the database.
/// </summary>
public sealed class MySqlDialect : IRelationalDialect
{
    /// <summary>The user variable that holds the current workspace for the triggers.</summary>
    public const string WorkspaceVariable = "@prismrag_workspace_id";

    /// <summary>The user variable that says the session runs in a system scope, which the triggers let through.</summary>
    public const string ScopeVariable = "@prismrag_scope";

    /// <summary>The table whose rows stand for transaction locks, one per key.</summary>
    public const string LockTable = "transaction_locks";

    /// <summary>The error the triggers raise when a row of another workspace is written: an unhandled user exception.</summary>
    public const string RefusedState = "45000";

    /// <summary>The one instance; the dialect has no state.</summary>
    public static MySqlDialect Instance { get; } = new();

    /// <inheritdoc />
    public string ForUpdateSkipLocked => "FOR UPDATE SKIP LOCKED";

    /// <inheritdoc />
    /// <remarks>MySQL has no notifications: the statement does nothing, and listeners find the work by polling.</remarks>
    public string Notify(string channelParameter, string payloadParameter)
    {
        Parameter(channelParameter);
        Parameter(payloadParameter);
        return "DO 0";
    }

    /// <inheritdoc />
    /// <remarks>Locks the key's row of <see cref="LockTable"/>, creating it the first time; InnoDB holds the lock until the transaction ends.</remarks>
    public string AdvisoryTransactionLock(string keyParameter) =>
        $"INSERT INTO `{LockTable}` (lock_key) VALUES ({Parameter(keyParameter)}) ON DUPLICATE KEY UPDATE lock_key = lock_key";

    /// <inheritdoc />
    /// <remarks>A user variable lasts for the session, not the transaction: a caller that narrows a transaction sets it back.</remarks>
    public string SetWorkspace(string workspaceParameter) => $"SET {WorkspaceVariable} = {Parameter(workspaceParameter)}";

    /// <inheritdoc />
    public string SessionScope(string? role, string workspaceParameter, string scopeParameter)
    {
        var settings = $"SET {WorkspaceVariable} = {Parameter(workspaceParameter)}, {ScopeVariable} = {Parameter(scopeParameter)}";
        return string.IsNullOrEmpty(role) ? settings : $"SET ROLE `{SqlIdentifier.Require(role, nameof(role))}`; {settings}";
    }

    /// <inheritdoc />
    /// <remarks>
    /// MySQL has no row-level security: three triggers refuse to insert, change or delete a row unless it belongs to the
    /// session's workspace or the session runs in a system scope. A session that set neither writes nothing: the
    /// comparison with an unset variable is unknown, which the triggers treat as a refusal.
    /// </remarks>
    public IReadOnlyList<string> EnableWorkspaceRowLevelSecurity(string table)
    {
        SqlIdentifier.Require(table, nameof(table));
        return
        [
            $"DROP TRIGGER IF EXISTS `{TriggerName(table, "insert")}`",
            Trigger(table, "insert", "BEFORE INSERT", Admits("NEW")),
            $"DROP TRIGGER IF EXISTS `{TriggerName(table, "update")}`",
            Trigger(table, "update", "BEFORE UPDATE", $"{Admits("OLD")} AND {Admits("NEW")}"),
            $"DROP TRIGGER IF EXISTS `{TriggerName(table, "delete")}`",
            Trigger(table, "delete", "BEFORE DELETE", Admits("OLD")),
        ];
    }

    /// <inheritdoc />
    /// <remarks>MySQL partitions are not used: a table stays whole, and retention deletes its old rows. The statement does nothing.</remarks>
    public string CreateMonthlyPartitions(string table, int months)
    {
        SqlIdentifier.Require(table, nameof(table));
        ArgumentOutOfRangeException.ThrowIfLessThan(months, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(months, 120);
        return "DO 0";
    }

    /// <summary>
    /// The name of a table's guard trigger for one kind of write: <c>workspace_guard_&lt;kind&gt;_&lt;table&gt;</c>, shortened
    /// with a hash of the table's name when it would pass MySQL's 64 characters.
    /// </summary>
    public static string TriggerName(string table, string kind)
    {
        SqlIdentifier.Require(table, nameof(table));
        SqlIdentifier.Require(kind, nameof(kind));
        var name = $"workspace_guard_{kind}_{table}";
        if (name.Length <= 64)
        {
            return name;
        }

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(table)))[..8];
        return name[..55] + "_" + hash;
    }

    // COALESCE turns the unknown of an unset variable into a refusal, so that a session that forgot its scope writes nothing.
    private static string Admits(string row) =>
        $"(COALESCE({row}.workspace_id = NULLIF({WorkspaceVariable}, ''), FALSE) OR COALESCE({ScopeVariable} = 'system', FALSE))";

    private static string Trigger(string table, string kind, string timing, string condition) =>
        $"""
        CREATE TRIGGER `{TriggerName(table, kind)}` {timing} ON `{table}` FOR EACH ROW
        BEGIN
            IF NOT ({condition}) THEN
                SIGNAL SQLSTATE '{RefusedState}' SET MESSAGE_TEXT = 'A row of another workspace cannot be written: the session is not in its workspace.';
            END IF;
        END
        """;

    private static string Parameter(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var plain = name.TrimStart('@');
        SqlIdentifier.Require(plain, nameof(name));
        return "@" + plain;
    }
}
