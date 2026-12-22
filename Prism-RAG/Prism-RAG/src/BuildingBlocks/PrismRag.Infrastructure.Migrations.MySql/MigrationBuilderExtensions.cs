using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.MySql;

/// <summary>Where the MySQL migrations live.</summary>
public static class MigrationsAssembly
{
    /// <summary>The name of this assembly, for <c>MigrationsAssembly(...)</c>.</summary>
    public const string Name = "PrismRag.Infrastructure.Migrations.MySql";
}

/// <summary>
/// What MySQL migrations do that EF Core cannot say on its own. Every migration that creates a workspace-owned table
/// calls <see cref="EnableWorkspaceGuard"/> for it, MySQL's stand-in for row-level security; an integration test fails
/// when a table with a <c>workspace_id</c> column has no guard.
/// </summary>
public static class MigrationBuilderExtensions
{
    /// <summary>
    /// The tables with a <c>workspace_id</c> column that carry no guard, as on PostgreSQL they carry no policy: the outbox,
    /// whose <c>workspace_id</c> routes work; the memberships, invitations, keys, embed tokens and group roles, which decide
    /// who may enter a workspace before any workspace scope exists; and the audit log, which platform administrators read
    /// across workspaces.
    /// </summary>
    public static IReadOnlyList<string> UnguardedTables { get; } =
        ["outbox_messages", "workspace_members", "invitations", "api_keys", "embed_tokens", "group_workspace_roles", "audit_events"];

    /// <summary>Creates the triggers that refuse to write a row of a workspace other than the session's (<see cref="MySqlDialect.EnableWorkspaceRowLevelSecurity"/>).</summary>
    /// <param name="migrationBuilder">The migration.</param>
    /// <param name="table">The table: a plain lower-case identifier.</param>
    public static MigrationBuilder EnableWorkspaceGuard(this MigrationBuilder migrationBuilder, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        foreach (var statement in MySqlDialect.Instance.EnableWorkspaceRowLevelSecurity(table))
        {
            migrationBuilder.Sql(statement);
        }

        return migrationBuilder;
    }

    /// <summary>Drops the triggers <see cref="EnableWorkspaceGuard"/> created.</summary>
    public static MigrationBuilder DropWorkspaceGuard(this MigrationBuilder migrationBuilder, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        foreach (var kind in (string[])["insert", "update", "delete"])
        {
            migrationBuilder.Sql($"DROP TRIGGER IF EXISTS `{MySqlDialect.TriggerName(table, kind)}`");
        }

        return migrationBuilder;
    }

    /// <summary>
    /// Creates a unique index MySQL cannot say directly (<see cref="MySqlModelCustomizer"/>). With a filter, each key part
    /// is the column when the filter holds and null otherwise, and a unique index admits any number of nulls: two rows the
    /// filter admits cannot share the columns' values, and rows it leaves out never collide. A column whose nulls are not
    /// distinct, as PostgreSQL's <c>NULLS NOT DISTINCT</c>, is indexed with its null as the empty string, so two nulls collide.
    /// </summary>
    /// <param name="migrationBuilder">The migration.</param>
    /// <param name="table">The table.</param>
    /// <param name="name">The index's name, as PostgreSQL's.</param>
    /// <param name="columns">The indexed columns, in order.</param>
    /// <param name="filter">The filter, as a condition both databases read alike; null for none.</param>
    /// <param name="nullsNotDistinct">The nullable columns whose nulls are equal to one another; none when null.</param>
    public static MigrationBuilder CreateFilteredUniqueIndex(this MigrationBuilder migrationBuilder, string table, string name, string[] columns, string? filter, string[]? nullsNotDistinct = null)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentNullException.ThrowIfNull(columns);
        SqlIdentifier.Require(table, nameof(table));
        SqlIdentifier.Require(name, nameof(name));
        var parts = columns.Select(column =>
        {
            // A plain column is a key part as it is; an expression is one in parentheses, which a plain column may not be.
            var part = $"`{SqlIdentifier.Require(column, nameof(columns))}`";
            if (nullsNotDistinct?.Contains(column, StringComparer.Ordinal) == true)
            {
                part = $"COALESCE({part}, '')";
            }
            else if (string.IsNullOrWhiteSpace(filter))
            {
                return part;
            }

            return string.IsNullOrWhiteSpace(filter) ? $"({part})" : $"(CASE WHEN {filter} THEN {part} END)";
        });
        migrationBuilder.Sql($"CREATE UNIQUE INDEX `{name}` ON `{table}` ({string.Join(", ", parts)})");
        return migrationBuilder;
    }

    /// <summary>
    /// Creates the audit log (FR-ID-040), which the model leaves to the migrations as on PostgreSQL: append-only, with
    /// two triggers that refuse every change and every deletion. MySQL keeps it whole, without PostgreSQL's monthly partitions;
    /// the model reads a row version, PostgreSQL's system column, which here is a column that stays 1.
    /// </summary>
    public static MigrationBuilder CreateAuditEvents(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            CREATE TABLE `audit_events` (
                `sequence` bigint NOT NULL AUTO_INCREMENT,
                `at` datetime(6) NOT NULL,
                `workspace_id` char(36) CHARACTER SET ascii COLLATE ascii_general_ci NULL,
                `actor` char(36) CHARACTER SET ascii COLLATE ascii_general_ci NULL,
                `action` varchar(100) NOT NULL,
                `outcome` varchar(10) NOT NULL,
                `target_kind` varchar(50) NULL,
                `target_id` varchar(200) NULL,
                `source_ip` varchar(64) NULL,
                `details` json NOT NULL DEFAULT (JSON_OBJECT()),
                `prev_hash` varchar(64) NOT NULL,
                `hash` varchar(64) NOT NULL,
                `row_version` int unsigned NOT NULL DEFAULT 1,
                CONSTRAINT `pk_audit_events` PRIMARY KEY (`sequence`, `at`),
                KEY `ix_audit_events_action_at` (`action`, `at`),
                KEY `ix_audit_events_workspace_id_at` (`workspace_id`, `at`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin
            """);
        foreach (var (kind, timing) in (ReadOnlySpan<(string, string)>)[("update", "BEFORE UPDATE"), ("delete", "BEFORE DELETE")])
        {
            migrationBuilder.Sql($"""
                CREATE TRIGGER `audit_events_append_only_{kind}` {timing} ON `audit_events` FOR EACH ROW
                SIGNAL SQLSTATE '{MySqlDialect.RefusedState}' SET MESSAGE_TEXT = 'The audit log is append-only: {kind} is refused.'
                """);
        }

        return migrationBuilder;
    }

    /// <summary>Creates the table whose rows stand for transaction locks (<see cref="MySqlDialect.AdvisoryTransactionLock"/>).</summary>
    public static MigrationBuilder CreateTransactionLocks(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql($"CREATE TABLE IF NOT EXISTS `{MySqlDialect.LockTable}` (lock_key bigint NOT NULL PRIMARY KEY) ENGINE=InnoDB");
        return migrationBuilder;
    }

    /// <summary>
    /// Creates the application role when it does not exist and lets it read and write the rows of this database's
    /// tables, and nothing more: without the privileges to create, change or drop a table or a trigger, a login that holds
    /// only this role cannot remove the workspace guard (design document 02, section 7). A deployment grants it to the
    /// hosts' login as its default role: <c>GRANT prismrag_app TO 'user'@'%'; SET DEFAULT ROLE prismrag_app TO 'user'@'%'</c>.
    /// </summary>
    public static MigrationBuilder CreateApplicationRole(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string Role = DatabaseRoles.Application;
        migrationBuilder.Sql($"CREATE ROLE IF NOT EXISTS `{Role}`");
        // GRANT takes no expression for the database, so the statement is built and run with the current database's name.
        migrationBuilder.Sql($"SET @prismrag_grant = CONCAT('GRANT SELECT, INSERT, UPDATE, DELETE ON `', REPLACE(DATABASE(), '`', '``'), '`.* TO `{Role}`')");
        migrationBuilder.Sql("PREPARE prismrag_grant FROM @prismrag_grant");
        migrationBuilder.Sql("EXECUTE prismrag_grant");
        migrationBuilder.Sql("DEALLOCATE PREPARE prismrag_grant");
        return migrationBuilder;
    }
}
