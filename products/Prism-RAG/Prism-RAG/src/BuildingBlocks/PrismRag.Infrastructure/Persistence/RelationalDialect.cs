using PrismRag.SharedKernel.Ids;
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
    /// <param name="table">The table.</param>
    /// <param name="column">The tenant's column: <c>workspace_id</c>, or <c>tenant_id</c> on a table made with its baseline name (C4.2).</param>
    IReadOnlyList<string> EnableWorkspaceRowLevelSecurity(string table, string column = "workspace_id");

    /// <summary>The statement that creates the monthly partitions of a table partitioned by month, starting with the current month.</summary>
    string CreateMonthlyPartitions(string table, int months);
}

/// <summary>The dialect of PostgreSQL.</summary>
public sealed class PostgresDialect : IRelationalDialect
{
    /// <summary>The setting that holds the current tenant for the row-level security policies (C6.1; was <c>prismrag.workspace_id</c>).</summary>
    public const string WorkspaceSetting = "prism.tenant_id";

    /// <summary>The setting that says the session runs in a system scope, which the policies let through (C6.1; was <c>prismrag.scope</c>).</summary>
    public const string ScopeSetting = "prism.system_scope";

    /// <summary>The policy every tenant-owned table has from C6.1.</summary>
    public const string TenantPolicy = "tenant_isolation";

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
    public IReadOnlyList<string> EnableWorkspaceRowLevelSecurity(string table, string column = "workspace_id")
    {
        SqlIdentifier.Require(table, nameof(table));
        SqlIdentifier.Require(column, nameof(column));
        // The policy of the migrations before C6.1, kept as it was written so that a new database replays them: the
        // column is still a uuid there, and the C6.1 migration replaces the policy with the tenant's (MoveToTenant).
        var predicate = $"({column} = NULLIF(current_setting('prismrag.workspace_id', true), '')::uuid OR current_setting('prismrag.scope', true) = '{SystemScopeValue}')";
        return
        [
            $"ALTER TABLE \"{table}\" ENABLE ROW LEVEL SECURITY",
            $"DROP POLICY IF EXISTS {WorkspacePolicy} ON \"{table}\"",
            $"CREATE POLICY {WorkspacePolicy} ON \"{table}\" USING ({predicate}) WITH CHECK ({predicate})",
        ];
    }

    /// <summary>
    /// The statements that give a tenant-owned table row-level security as the baseline writes it (L02, section 2; C7.1):
    /// enabled and forced, with the policy <c>tenant_isolation</c> that admits the current tenant's rows, or every row in a
    /// system scope.
    /// </summary>
    /// <param name="table">The table: a plain lower-case identifier with a <c>tenant_id</c> column.</param>
    public static IReadOnlyList<string> EnableTenantIsolation(string table)
    {
        SqlIdentifier.Require(table, nameof(table));
        var predicate = $"(tenant_id = NULLIF(current_setting('{WorkspaceSetting}', true), '') OR current_setting('{ScopeSetting}', true) = '{SystemScopeValue}')";
        return
        [
            $"ALTER TABLE \"{table}\" ENABLE ROW LEVEL SECURITY",
            $"ALTER TABLE \"{table}\" FORCE ROW LEVEL SECURITY",
            $"DROP POLICY IF EXISTS {TenantPolicy} ON \"{table}\"",
            $"CREATE POLICY {TenantPolicy} ON \"{table}\" USING {predicate} WITH CHECK {predicate}",
        ];
    }

    /// <summary>
    /// One statement that moves every table of the schema still keyed by a workspace to the tenant (C6.1): each table with
    /// a <c>workspace_id</c> column, or a <c>tenant_id</c> of type uuid (the tables of C4), has its old policy dropped, the
    /// column made text of at most 64 characters and named <c>tenant_id</c>, and, where row-level security was on, the
    /// policy <c>tenant_isolation</c> created and forced. It is idempotent, so every context's migration of C6.1 and every
    /// plugin schema's script runs it: on a new database each moves what its own older migrations just created.
    /// Partitions follow their parent; a table partitioned by its tenant column is left to its owner's script.
    /// </summary>
    public static string MoveEveryTableToTenant()
    {
        // Inside format('...'), a quote is doubled.
        var predicate = $"(tenant_id = NULLIF(current_setting(''{WorkspaceSetting}'', true), '''') OR current_setting(''{ScopeSetting}'', true) = ''{SystemScopeValue}'')";
        return string.Create(CultureInfo.InvariantCulture, $$"""
            DO $tenant$
            DECLARE
                moved record;
            BEGIN
                FOR moved IN
                    SELECT c.relname AS table_name, a.attname AS column_name, c.relrowsecurity AS secured
                    FROM pg_class c
                    JOIN pg_namespace n ON n.oid = c.relnamespace
                    JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
                    WHERE n.nspname = current_schema() AND c.relkind IN ('r', 'p') AND NOT c.relispartition
                      AND (a.attname = 'workspace_id' OR (a.attname = 'tenant_id' AND a.atttypid = 'uuid'::regtype))
                      -- A table partitioned by its tenant (the search plugin's collections) cannot have that column's type
                      -- altered: its owner's script rebuilds it.
                      AND NOT EXISTS (SELECT FROM pg_partitioned_table AS p WHERE p.partrelid = c.oid AND a.attnum = ANY (p.partattrs::int2[]))
                LOOP
                    EXECUTE format('DROP POLICY IF EXISTS {{WorkspacePolicy}} ON %I', moved.table_name);
                    EXECUTE format('DROP POLICY IF EXISTS {{TenantPolicy}} ON %I', moved.table_name);
                    EXECUTE format('ALTER TABLE %I ALTER COLUMN %I TYPE character varying({{TenantId.MaximumLength}}) USING %I::text', moved.table_name, moved.column_name, moved.column_name);
                    IF moved.column_name <> 'tenant_id' THEN
                        EXECUTE format('ALTER TABLE %I RENAME COLUMN %I TO tenant_id', moved.table_name, moved.column_name);
                    END IF;
                    IF moved.secured THEN
                        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', moved.table_name);
                        EXECUTE format('CREATE POLICY {{TenantPolicy}} ON %I USING {{predicate}} WITH CHECK {{predicate}}', moved.table_name);
                    END IF;
                END LOOP;
            END
            $tenant$
            """);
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
/// The relational database a deployment keeps its data in. PostgreSQL is the only one (RAG-PLT-3, work package C0.8 of
/// the context layer's plan): the MySQL tier of the platform was removed with its migrations.
/// </summary>
public enum RelationalProvider
{
    /// <summary>PostgreSQL 16 or later, with row-level security and pgvector.</summary>
    Postgres = 0,
}

/// <summary>The dialect of each provider.</summary>
public static class RelationalDialects
{
    /// <summary>The dialect of a provider.</summary>
    public static IRelationalDialect For(RelationalProvider provider) => provider switch
    {
        RelationalProvider.Postgres => PostgresDialect.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "There is no dialect for this provider."),
    };

    /// <summary>
    /// Reads a provider's name as the database provider setting gives it: <c>Postgres</c> (also <c>PostgreSQL</c>), in
    /// any case; empty is the default. <c>MySql</c> is refused with the reason: it is no longer supported.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not a provider's.</exception>
    public static RelationalProvider Parse(string? name) => name?.Trim().ToUpperInvariant() switch
    {
        null or "" or "POSTGRES" or "POSTGRESQL" => RelationalProvider.Postgres,
        "MYSQL" => throw new ArgumentException("MySQL is no longer supported: Prism-RAG keeps its data in PostgreSQL only.", nameof(name)),
        _ => throw new ArgumentException($"'{name}' is not a relational provider. The provider is Postgres.", nameof(name)),
    };
}
