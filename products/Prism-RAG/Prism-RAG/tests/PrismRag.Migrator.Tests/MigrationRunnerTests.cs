using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

[CollectionDefinition(Name)]
public sealed class MigratorDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Migrator database";
}

/// <summary>Helpers for running the migrator and looking at what it did.</summary>
internal static class Databases
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static MigrationRunner Runner(string connectionString, params ISeed[] seeds) =>
        new(connectionString, MigrationTargets.All(connectionString), seeds, TimeProvider.System, NullLogger<MigrationRunner>.Instance);

    public static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync(Cancellation);
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    public static async Task<bool> TableExistsAsync(string connectionString, string table) =>
        await ScalarAsync(connectionString, $"SELECT to_regclass('\"{table}\"') IS NOT NULL") == "True";

    /// <summary>Runs a statement and returns the SQL state it failed with, or null when it succeeded.</summary>
    public static async Task<string?> SqlStateOfAsync(NpgsqlConnection connection, string sql)
    {
        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(Cancellation);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }
}

[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class MigrationRunnerTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task Run__empty_database__applies_every_migration_and_records_the_version()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var report = await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        report.Modules.Should().ContainSingle(module => module.Module == "infrastructure" && module.Applied && module.Pending.Count > 0);
        report.RecordedVersion.Should().Be(RelationalSchema.Current);
        (await Databases.ScalarAsync(database, "SELECT version FROM schema_info WHERE component = 'relational'")).Should().Be(RelationalSchema.Current.ToString());
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM __migrations_infrastructure")).Should().Be(report.Modules[0].Pending.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        (await Databases.ScalarAsync(database, "SELECT string_agg(extname, ',' ORDER BY extname) FROM pg_extension WHERE extname IN ('vector', 'citext', 'ltree', 'pgcrypto')"))
            .Should().Be("citext,ltree,pgcrypto,vector");
    }

    [Fact]
    public async Task Run__second_time__applies_nothing()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        var applied = await Databases.ScalarAsync(database, "SELECT count(*) FROM __migrations_infrastructure");

        var report = await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        report.Modules.Should().OnlyContain(module => !module.Applied && module.Pending.Count == 0);
        report.RecordedVersion.Should().Be(RelationalSchema.Current);
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM __migrations_infrastructure")).Should().Be(applied);
    }

    [Fact]
    public async Task Run__dry_run__lists_the_pending_migrations_and_changes_nothing()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var report = await Databases.Runner(database, new CountingSeed()).RunAsync(new MigrationRunOptions(DryRun: true), Cancellation);

        report.Modules.Select(module => module.Module).Should().Equal(InfrastructureModule.Name, ModuleContexts.IdentityModule, ModuleContexts.PlatformModule, ModuleContexts.ModelsModule, ModuleContexts.KnowledgeModule, ModuleContexts.AiRuntimeModule, ModuleContexts.IngestionModule, ModuleContexts.ConversationsModule, ModuleContexts.AgentsModule, ModuleContexts.CompilationModule, ModuleContexts.MemoryModule, ModuleContexts.RetrievalModule, ModuleContexts.ConnectorsModule, ModuleContexts.ChannelsModule, QueuePostgresSchema.Component, PrismRag.Plugins.Secrets.DataProtection.SecretsSchema.Component, PrismRag.Plugins.Search.Postgres.SearchPostgresSchema.Component, PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores.PrismWorkflowSchema.Component);
        report.Modules.Should().OnlyContain(module => module.Pending.Count > 0 && !module.Applied);
        report.Seeds.Should().BeEmpty();
        report.RecordedVersion.Should().BeNull();
        (await Databases.TableExistsAsync(database, "schema_info")).Should().BeFalse();
        (await Databases.TableExistsAsync(database, "__migrations_infrastructure")).Should().BeFalse();
        (await Databases.TableExistsAsync(database, CountingSeed.Table)).Should().BeFalse();
        (await Databases.TableExistsAsync(database, MigrationsHistory.TableFor(QueuePostgresSchema.Component))).Should().BeFalse();
    }

    [Fact]
    public async Task Run__plugin_schema__creates_its_tables_once_and_records_each_script()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var first = await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        var second = await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        first.Modules.Should().ContainSingle(module => module.Module == QueuePostgresSchema.Component && module.Applied)
            .Which.Pending.Should().Equal(QueuePostgresSchema.Schema.Scripts.Select(script => script.Id));
        second.Modules.Should().ContainSingle(module => module.Module == QueuePostgresSchema.Component).Which.Applied.Should().BeFalse();
        foreach (var table in new[] { "jobs", "job_dead_letters", "leases", "bus_subscriptions", "bus_events", "bus_deliveries" })
        {
            (await Databases.TableExistsAsync(database, table)).Should().BeTrue(table);
        }

        (await Databases.ScalarAsync(database, $"SELECT count(*) FROM {MigrationsHistory.TableFor(QueuePostgresSchema.Component)}"))
            .Should().Be(QueuePostgresSchema.Schema.Scripts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Run__plugin_schema__the_application_role_uses_its_tables_but_not_its_history()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await RunAsync(connection, $"SET ROLE {DatabaseRoles.Application}");
        var write = await Databases.SqlStateOfAsync(connection, "INSERT INTO leases VALUES ('r', gen_random_uuid(), nextval('lease_fencing_tokens'), now())");
        var history = await Databases.SqlStateOfAsync(connection, $"SELECT count(*) FROM {MigrationsHistory.TableFor(QueuePostgresSchema.Component)}");
        var alter = await Databases.SqlStateOfAsync(connection, "ALTER TABLE jobs ADD COLUMN extra int");

        write.Should().BeNull();
        history.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        alter.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task Run__target_a_plugin_schema__is_refused_before_anything_changes()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var act = () => Databases.Runner(database).RunAsync(new MigrationRunOptions(TargetModule: QueuePostgresSchema.Component, TargetMigration: "0"), Cancellation);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*schema of a plugin*");
        (await Databases.TableExistsAsync(database, "__migrations_infrastructure")).Should().BeFalse();
    }

    [Fact]
    public async Task Run__seeds__are_applied_in_order_on_every_run_and_change_nothing_the_second_time()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        ISeed[] seeds = [new CountingSeed(), new SecondSeed()];

        var first = await Databases.Runner(database, seeds).RunAsync(new MigrationRunOptions(), Cancellation);
        var second = await Databases.Runner(database, seeds).RunAsync(new MigrationRunOptions(), Cancellation);

        first.Seeds.Should().Equal(CountingSeed.SeedName, SecondSeed.SeedName);
        second.Seeds.Should().Equal(CountingSeed.SeedName, SecondSeed.SeedName);
        (await Databases.ScalarAsync(database, $"SELECT count(*) FROM {CountingSeed.Table}")).Should().Be("1");
    }

    [Fact]
    public async Task Run__application_role__reads_but_cannot_change_the_schema_or_the_versions()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await RunAsync(connection, $"SET ROLE {DatabaseRoles.Application}");

        var read = await Databases.SqlStateOfAsync(connection, "SELECT version FROM schema_info");
        var alter = await Databases.SqlStateOfAsync(connection, "ALTER TABLE schema_info ADD COLUMN extra int");
        var create = await Databases.SqlStateOfAsync(connection, "CREATE TABLE intruder (id int)");
        var write = await Databases.SqlStateOfAsync(connection, "INSERT INTO schema_info VALUES ('x', '9.9', now())");
        var history = await Databases.SqlStateOfAsync(connection, "SELECT count(*) FROM __migrations_infrastructure");

        read.Should().BeNull();
        alter.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        create.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        write.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        history.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task Run__application_role__can_write_rows_of_a_table_a_later_migration_creates()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await Databases.ExecuteAsync(database, "CREATE TABLE later_table (id int PRIMARY KEY)");

        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await RunAsync(connection, $"SET ROLE {DatabaseRoles.Application}");
        await RunAsync(connection, "INSERT INTO later_table VALUES (1)");
        await RunAsync(connection, "UPDATE later_table SET id = 2");
        await RunAsync(connection, "DELETE FROM later_table");
    }

    [Fact]
    public async Task Run__unknown_target_module__is_refused_before_anything_changes()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var act = () => Databases.Runner(database).RunAsync(new MigrationRunOptions(TargetModule: "nonexistent", TargetMigration: "0"), Cancellation);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*no module 'nonexistent'*infrastructure*");
        (await Databases.TableExistsAsync(database, "__migrations_infrastructure")).Should().BeFalse();
    }

    [Fact]
    public async Task Run__concurrently_on_two_databases__both_create_the_role_without_failing()
    {
        var first = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var second = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var reports = await Task.WhenAll(
            Databases.Runner(first).RunAsync(new MigrationRunOptions(), Cancellation),
            Databases.Runner(second).RunAsync(new MigrationRunOptions(), Cancellation));

        reports.Should().OnlyContain(report => report.RecordedVersion == RelationalSchema.Current);
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    private sealed class CountingSeed : ISeed
    {
        public const string SeedName = "counting";
        public const string Table = "seed_counter";

        public string Name => SeedName;

        public int Order => 1;

        public async Task ApplyAsync(System.Data.Common.DbConnection connection, CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand($"CREATE TABLE IF NOT EXISTS {Table} (id int PRIMARY KEY); INSERT INTO {Table} VALUES (1) ON CONFLICT DO NOTHING", (NpgsqlConnection)connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private sealed class SecondSeed : ISeed
    {
        public const string SeedName = "second";

        public string Name => SeedName;

        public int Order => 2;

        public Task ApplyAsync(System.Data.Common.DbConnection connection, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class MigrationScriptTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task Script__idempotent__generates_and_runs_twice_on_an_empty_database()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await using var context = MigrationTargets.All(database)[0].CreateContext!();

        var script = context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        await Databases.ExecuteAsync(database, script);
        await Databases.ExecuteAsync(database, script);

        script.Should().Contain("CREATE TABLE schema_info").And.Contain(DatabaseRoles.Application);
        (await Databases.TableExistsAsync(database, "schema_info")).Should().BeTrue();
    }

    [Fact]
    public async Task Script__plain__runs_on_an_empty_database()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await using var context = MigrationTargets.All(database)[0].CreateContext!();

        var script = context.GetService<IMigrator>().GenerateScript();
        await Databases.ExecuteAsync(database, script);

        (await Databases.TableExistsAsync(database, "schema_info")).Should().BeTrue();
        (await Databases.ScalarAsync(database, $"SELECT has_table_privilege('{DatabaseRoles.Application}', 'schema_info', 'INSERT')")).Should().Be("False");
    }
    [Fact]
    public async Task Target__down_to_zero__undoes_the_last_migration_and_records_no_version()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        var report = await Databases.Runner(database).RunAsync(new MigrationRunOptions(TargetModule: InfrastructureModule.Name, TargetMigration: "0"), Cancellation);

        report.RecordedVersion.Should().BeNull();
        report.Modules.Should().ContainSingle(module => module.Applied).Which.Module.Should().Be(InfrastructureModule.Name);
        (await Databases.TableExistsAsync(database, "schema_info")).Should().BeFalse();
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM __migrations_infrastructure")).Should().Be("0");
    }

    [Fact]
    public async Task Model__every_context__matches_its_migrations()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        foreach (var target in MigrationTargets.All(database).Where(target => target.CreateContext is not null))
        {
            await using var context = target.CreateContext!();
            context.Database.HasPendingModelChanges().Should().BeFalse($"the model of '{target.Module}' must match its last migration; add a migration with dotnet ef");
        }
    }

    [Fact]
    public void Targets__migrations__come_from_the_migrations_assembly()
    {
        foreach (var target in MigrationTargets.All("Host=localhost;Database=never_opened").Where(target => target.CreateContext != null))
        {
            using var each = target.CreateContext!();
            each.GetService<IMigrationsAssembly>().Assembly.GetName().Name.Should().Be(MigrationsAssembly.Name, target.Module);
        }

        using var context = MigrationTargets.All("Host=localhost;Database=never_opened")[0].CreateContext!();

        context.GetService<IMigrationsAssembly>().Assembly.GetName().Name.Should().Be(MigrationsAssembly.Name);
        context.Database.GetMigrations().Should().NotBeEmpty();
    }
}

[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class MigrationBuilderExtensionsTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task EnableWorkspaceRls__table__admits_only_the_current_workspace_rows()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await Databases.ExecuteAsync(database, "CREATE TABLE notes (id int PRIMARY KEY, workspace_id uuid NOT NULL)");
        await ApplyAsync(database, builder => builder.EnableWorkspaceRls("notes"));
        await Databases.ExecuteAsync(database, "INSERT INTO notes VALUES (1, '11111111-1111-1111-1111-111111111111'), (2, '22222222-2222-2222-2222-222222222222')");

        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var transaction = await connection.BeginTransactionAsync(Cancellation);
        await RunAsync(connection, $"SET LOCAL ROLE {DatabaseRoles.Application}");
        var unset = await CountAsync(connection);
        await using (var set = new NpgsqlCommand(PostgresDialect.Instance.SetWorkspace("workspace"), connection))
        {
            set.Parameters.AddWithValue("workspace", "11111111-1111-1111-1111-111111111111");
            await set.ExecuteNonQueryAsync(Cancellation);
        }

        var scoped = await CountAsync(connection);
        var foreignInsert = await Databases.SqlStateOfAsync(connection, "INSERT INTO notes VALUES (3, '22222222-2222-2222-2222-222222222222')");

        unset.Should().Be(0, "a connection that has not said its workspace sees nothing");
        scoped.Should().Be(1);
        foreignInsert.Should().Be(PostgresErrorCodes.InsufficientPrivilege, "a row of another workspace may not be written");
    }

    [Fact]
    public async Task CreateMonthlyPartitions__partitioned_table__creates_one_partition_per_month_once()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.ExecuteAsync(database, "CREATE TABLE events (at timestamptz NOT NULL, body text) PARTITION BY RANGE (at)");

        await ApplyAsync(database, builder => builder.CreateMonthlyPartitions("events", 3));
        await ApplyAsync(database, builder => builder.CreateMonthlyPartitions("events", 3));
        await Databases.ExecuteAsync(database, "INSERT INTO events VALUES (now(), 'this month'), (now() + interval '2 months', 'later')");

        (await Databases.ScalarAsync(database, "SELECT count(*) FROM pg_inherits WHERE inhparent = 'events'::regclass")).Should().Be("3");
    }

    [Fact]
    public async Task ApplicationRole__defaults__are_taken_back_by_the_down_helper()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        await ApplyAsync(database, builder => builder.DropApplicationRoleDefaults());

        (await Databases.ScalarAsync(database, $"SELECT count(*) FROM pg_default_acl WHERE array_to_string(defaclacl, ',') LIKE '%{DatabaseRoles.Application}%'")).Should().Be("0");
    }

    /// <summary>
    /// D-R1-50: roles belong to the server and advisory locks to a database, so the migration of a database can meet the
    /// application role created by another database's migration that has not committed yet. Its block then waits for the
    /// other transaction and catches the duplicate, and the statements after it must find the role. The role here has a
    /// name of its own, as the server's application role exists already; the interleaving is forced, not left to chance.
    /// </summary>
    [Fact]
    public async Task ApplicationRole__created_at_the_same_moment_by_another_database_s_migration__is_found_by_the_statements_after_it()
    {
        var role = $"race_{Guid.CreateVersion7():N}";
        var first = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var second = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        builder.CreateApplicationRole();
        var statements = builder.Operations.OfType<SqlOperation>().Select(operation => operation.Sql.Replace(DatabaseRoles.Application, role, StringComparison.Ordinal)).ToList();

        await using var creator = new NpgsqlConnection(first);
        await creator.OpenAsync(Cancellation);
        await using var creating = await creator.BeginTransactionAsync(Cancellation);
        await RunAsync(creator, $"CREATE ROLE {role} NOLOGIN");
        await using var migrating = new NpgsqlConnection(second);
        await migrating.OpenAsync(Cancellation);
        await using var migration = await migrating.BeginTransactionAsync(Cancellation);
        var applied = Task.Run(
            async () =>
            {
                foreach (var sql in statements)
                {
                    await RunAsync(migrating, sql);
                }
            },
            Cancellation);
        var waited = false;
        for (var attempt = 0; attempt < 300 && !waited && !applied.IsCompleted; attempt++)
        {
            waited = await Databases.ScalarAsync(first, $"SELECT wait_event_type FROM pg_stat_activity WHERE pid = {migrating.ProcessID}") == "Lock";
            await Task.Delay(50, Cancellation);
        }

        await creating.CommitAsync(Cancellation);
        var failure = await Record.ExceptionAsync(() => applied);
        await migration.CommitAsync(Cancellation);
        var usage = await Databases.ScalarAsync(second, $"SELECT has_schema_privilege('{role}', 'public', 'USAGE')");
        await Databases.ExecuteAsync(second, $"DROP OWNED BY {role}");
        await Databases.ExecuteAsync(first, $"DROP ROLE {role}");

        waited.Should().BeTrue("the block waited for the transaction that created the role");
        failure.Should().BeNull();
        usage.Should().Be("True");
    }

    [Fact]
    public void Helpers__table_that_is_not_an_identifier__is_refused()
    {
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        var rls = () => builder.EnableWorkspaceRls("Notes");
        var readOnly = () => builder.MakeReadOnlyForApplication("x; DROP");

        rls.Should().Throw<ArgumentException>();
        readOnly.Should().Throw<ArgumentException>();
    }

    private static async Task ApplyAsync(string database, Action<MigrationBuilder> build)
    {
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        build(builder);
        foreach (var operation in builder.Operations.OfType<SqlOperation>())
        {
            await Databases.ExecuteAsync(database, operation.Sql);
        }
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("SELECT count(*) FROM notes", connection);
        return (long)(await command.ExecuteScalarAsync(Cancellation))!;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }
}
