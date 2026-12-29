using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.Postgres;

/// <summary>Where the migrations live.</summary>
public static class MigrationsAssembly
{
    /// <summary>The name of this assembly, for <c>MigrationsAssembly(...)</c>.</summary>
    public const string Name = "PrismRag.Infrastructure.Migrations.Postgres";

    /// <summary>
    /// The first migration of the infrastructure context since the baseline of C7.1 replaced the migration set. A database
    /// whose history holds an older one was made before it, and is recreated rather than migrated.
    /// </summary>
    public const string Baseline = "20261228090505_Baseline";
}

/// <summary>
/// What migrations do that EF Core cannot say on its own. Every migration that creates a workspace-owned
/// table calls <see cref="EnableWorkspaceRls"/> for it (design document 02, section 10); an integration test
/// fails when a table with a <c>workspace_id</c> column has no policy.
/// </summary>
public static class MigrationBuilderExtensions
{
    /// <summary>Gives tenant-owned tables row-level security as the baseline writes it: forced, policy <c>tenant_isolation</c> (L02, section 2).</summary>
    /// <param name="migrationBuilder">The migration.</param>
    /// <param name="tables">The tables: plain lower-case identifiers, each with a <c>tenant_id</c> column.</param>
    public static MigrationBuilder EnableTenantIsolation(this MigrationBuilder migrationBuilder, params string[] tables)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentNullException.ThrowIfNull(tables);
        foreach (var statement in tables.SelectMany(PostgresDialect.EnableTenantIsolation))
        {
            Statement(migrationBuilder, statement);
        }

        return migrationBuilder;
    }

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

    /// <summary>
    /// Moves a table back from the tenant to the workspace's uuid: the reverse of <see cref="MoveToTenant"/>, for the Down of
    /// C6.1. The column becomes uuid again (which fails for a tenant that is not a Guid's text, as it must), takes back its
    /// old name, and the old policy returns where row-level security is on.
    /// </summary>
    /// <param name="migrationBuilder">The builder.</param>
    /// <param name="table">The table.</param>
    /// <param name="renamed">Whether its column was <c>workspace_id</c> before C6.1, rather than <c>tenant_id</c>.</param>
    public static MigrationBuilder MoveBackFromTenant(this MigrationBuilder migrationBuilder, string table, bool renamed)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var column = renamed ? "workspace_id" : "tenant_id";
        var policy = PostgresDialect.Instance.EnableWorkspaceRowLevelSecurity(table, column)[2];
        var rename = renamed ? $"EXECUTE 'ALTER TABLE \"{table}\" RENAME COLUMN tenant_id TO workspace_id';" : string.Empty;
        Statement(migrationBuilder, $$"""
            DO $back$
            DECLARE
                secured boolean;
            BEGIN
                SELECT relrowsecurity INTO secured FROM pg_class WHERE oid = to_regclass('"{{table}}"');
                IF secured IS NULL THEN
                    RETURN;
                END IF;
                EXECUTE 'DROP POLICY IF EXISTS {{PostgresDialect.TenantPolicy}} ON "{{table}}"';
                EXECUTE 'ALTER TABLE "{{table}}" NO FORCE ROW LEVEL SECURITY';
                EXECUTE 'ALTER TABLE "{{table}}" ALTER COLUMN tenant_id TYPE uuid USING tenant_id::uuid';
                {{rename}}
                IF secured THEN
                    EXECUTE $policy${{policy}}$policy$;
                END IF;
            END
            $back$
            """);
        return migrationBuilder;
    }

    /// <summary>
    /// Moves every table still keyed by a workspace to the tenant (C6.1; <see cref="PostgresDialect.MoveEveryTableToTenant"/>).
    /// Every context's migration of C6.1 calls it, in place of the column operations the model change would generate.
    /// </summary>
    public static MigrationBuilder MoveToTenant(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        Statement(migrationBuilder, PostgresDialect.MoveEveryTableToTenant());
        return migrationBuilder;
    }

    /// <summary>
    /// Moves a column that held a user's id to the subject (C6.2): it becomes text in place, its data kept as the uuid's
    /// text, and takes its new name where it has one. Every index on it is rebuilt by PostgreSQL with the new type. Each
    /// context's migration of C6.2 calls it in place of the drop and add that EF Core scaffolds for a renamed property.
    /// </summary>
    /// <param name="migrationBuilder">The builder.</param>
    /// <param name="table">The table: a plain lower-case identifier.</param>
    /// <param name="column">The column, as it is named now.</param>
    /// <param name="renameTo">Its new name, or null to keep the name.</param>
    public static MigrationBuilder MoveUserToSubject(this MigrationBuilder migrationBuilder, string table, string column, string? renameTo = null)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        SqlIdentifier.Require(table, nameof(table));
        SqlIdentifier.Require(column, nameof(column));
        Statement(migrationBuilder, $"ALTER TABLE \"{table}\" ALTER COLUMN {column} TYPE text USING {column}::text");
        if (renameTo is not null)
        {
            SqlIdentifier.Require(renameTo, nameof(renameTo));
            Statement(migrationBuilder, $"ALTER TABLE \"{table}\" RENAME COLUMN {column} TO {renameTo}");
        }

        return migrationBuilder;
    }

    /// <summary>
    /// The reverse of <see cref="MoveUserToSubject"/>, for the Down of C6.2: the column takes back its old name and becomes
    /// uuid again, which fails for a subject that is not a uuid's text, as it must.
    /// </summary>
    /// <param name="migrationBuilder">The builder.</param>
    /// <param name="table">The table.</param>
    /// <param name="column">The column, as it was named before C6.2.</param>
    /// <param name="renamedTo">The name C6.2 gave it, or null when it kept its name.</param>
    public static MigrationBuilder MoveSubjectBackToUser(this MigrationBuilder migrationBuilder, string table, string column, string? renamedTo = null)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        SqlIdentifier.Require(table, nameof(table));
        SqlIdentifier.Require(column, nameof(column));
        if (renamedTo is not null)
        {
            SqlIdentifier.Require(renamedTo, nameof(renamedTo));
            Statement(migrationBuilder, $"ALTER TABLE \"{table}\" RENAME COLUMN {renamedTo} TO {column}");
        }

        Statement(migrationBuilder, $"ALTER TABLE \"{table}\" ALTER COLUMN {column} TYPE uuid USING {column}::uuid");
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
