using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.Postgres;

/// <summary>Where the migrations live.</summary>
public static class MigrationsAssembly
{
    /// <summary>The name of this assembly, for <c>MigrationsAssembly(...)</c>.</summary>
    public const string Name = "PrismRag.Infrastructure.Migrations.Postgres";
}

/// <summary>
/// What migrations do that EF Core cannot say on its own. Every migration that creates a workspace-owned
/// table calls <see cref="EnableWorkspaceRls"/> for it (design document 02, section 10); an integration test
/// fails when a table with a <c>workspace_id</c> column has no policy.
/// </summary>
public static class MigrationBuilderExtensions
{
    /// <summary>Enables row-level security on a workspace-owned table, with the policy that admits the current workspace's rows only.</summary>
    /// <param name="migrationBuilder">The migration.</param>
    /// <param name="table">The table: a plain lower-case identifier.</param>
    public static MigrationBuilder EnableWorkspaceRls(this MigrationBuilder migrationBuilder, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        foreach (var statement in PostgresDialect.Instance.EnableWorkspaceRowLevelSecurity(table))
        {
            Statement(migrationBuilder, statement);
        }

        return migrationBuilder;
    }

    /// <summary>
    /// Enables row-level security on a tenant-owned table whose tenant column has the baseline's name, <c>tenant_id</c>
    /// (L02, section 1): the tables new since C4.2. The column holds the workspace's id until C6.1 makes the tenant a string.
    /// </summary>
    /// <param name="migrationBuilder">The migration.</param>
    /// <param name="table">The table: a plain lower-case identifier.</param>
    public static MigrationBuilder EnableTenantRls(this MigrationBuilder migrationBuilder, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        foreach (var statement in PostgresDialect.Instance.EnableWorkspaceRowLevelSecurity(table, "tenant_id"))
        {
            Statement(migrationBuilder, statement);
        }

        return migrationBuilder;
    }

    /// <summary>Creates the monthly partitions of a table partitioned by month, from the month the migration runs in.</summary>
    /// <param name="migrationBuilder">The migration.</param>
    /// <param name="table">The partitioned table: a plain lower-case identifier.</param>
    /// <param name="months">How many months, from 1 to 120.</param>
    public static MigrationBuilder CreateMonthlyPartitions(this MigrationBuilder migrationBuilder, string table, int months)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        Statement(migrationBuilder, PostgresDialect.Instance.CreateMonthlyPartitions(table, months));
        return migrationBuilder;
    }

    /// <summary>
    /// Creates the application role when it does not exist, and lets it read and write the rows of every table
    /// the migrating role creates from now on, without owning any (design document 02, section 7).
    /// </summary>
    public static MigrationBuilder CreateApplicationRole(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string Role = DatabaseRoles.Application;
        Statement(migrationBuilder, $"""
            DO $role$
            BEGIN
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '{Role}') THEN
                    CREATE ROLE {Role} NOLOGIN;
                END IF;
            EXCEPTION
                -- Roles belong to the server, not the database, and no lock serialises the migrations of two databases
                -- (an advisory lock is the database's own). A database migrated while another's migration has created
                -- the role and not committed waits for that transaction and catches the duplicate here; the statements
                -- below find the role (D-R1-50, MigrationBuilderExtensionsTests).
                WHEN duplicate_object OR unique_violation THEN NULL;
            END
            $role$
            """);
        Statement(migrationBuilder, $"GRANT USAGE ON SCHEMA public TO {Role}");
        Statement(migrationBuilder, $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO {Role}");
        Statement(migrationBuilder, $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO {Role}");
        return migrationBuilder;
    }

    /// <summary>Takes back the default privileges <see cref="CreateApplicationRole"/> gave. The role itself is left: other databases may use it.</summary>
    public static MigrationBuilder DropApplicationRoleDefaults(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string Role = DatabaseRoles.Application;
        Statement(migrationBuilder, $"ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE USAGE, SELECT ON SEQUENCES FROM {Role}");
        Statement(migrationBuilder, $"ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE SELECT, INSERT, UPDATE, DELETE ON TABLES FROM {Role}");
        Statement(migrationBuilder, $"REVOKE USAGE ON SCHEMA public FROM {Role}");
        return migrationBuilder;
    }

    /// <summary>Lets the application role read a table and no more, for tables only the migrator writes.</summary>
    public static MigrationBuilder MakeReadOnlyForApplication(this MigrationBuilder migrationBuilder, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        SqlIdentifier.Require(table, nameof(table));
        Statement(migrationBuilder, $"REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON TABLE \"{table}\" FROM {DatabaseRoles.Application}");
        Statement(migrationBuilder, $"GRANT SELECT ON TABLE \"{table}\" TO {DatabaseRoles.Application}");
        return migrationBuilder;
    }
    /// <summary>
    /// Adds a statement with its terminator. EF Core writes the text of a SQL operation as it is given: when a
    /// migration runs, each operation is a command of its own and needs none, but in a script, plain or
    /// idempotent, the statements follow one another and each must end with one.
    /// </summary>
    private static void Statement(MigrationBuilder migrationBuilder, string sql) => migrationBuilder.Sql(sql.TrimEnd() + ";");
}
