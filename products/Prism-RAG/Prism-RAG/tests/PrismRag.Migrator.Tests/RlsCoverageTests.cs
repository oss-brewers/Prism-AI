using Npgsql;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// Every table with a <c>tenant_id</c> column (C6.1, <c>TenantColumnTests</c>) has it as text, row-level security on and forced,
/// and the policy <c>tenant_isolation</c>, after
/// every module's migrations (design document 02, section 10). Partitions are left out: they are reached
/// through their partitioned table, whose policy applies. So are the outbox and the job queue's tables, whose
/// <c>tenant_id</c> only routes work (<see cref="PlatformTables.OutboxTable"/>, <see cref="QueuePostgresSchema.RoutingTables"/>).
/// </summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class RlsCoverageTests(PostgresFixture server)
{
    // The tables whose tenant_id routes work to its workspace and does not isolate it: the outbox and the job queue.
    // The secrets too: each is encrypted for its workspace, so a row moved to another cannot be decrypted there. And the
    // memberships and invitations, which decide who enters a workspace before any workspace scope exists, and the audit
    // log, which platform administrators read across workspaces.
    private static readonly string[] _exempt = [PlatformTables.OutboxTable, .. QueuePostgresSchema.RoutingTables, .. PrismRag.Plugins.Secrets.DataProtection.SecretsSchema.CryptographicallyIsolatedTables, .. ModuleContexts.AccessRoutingTables, .. ModuleContexts.PlatformUnisolatedTables];

    private static readonly string _uncovered = $"""
        SELECT c.relname
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
        WHERE n.nspname = 'public'
          AND c.relkind IN ('r', 'p')
          AND NOT c.relispartition
          AND c.relname <> ALL (ARRAY['{string.Join("', '", _exempt)}'])
          AND (NOT c.relrowsecurity
               OR NOT c.relforcerowsecurity
               OR a.atttypid <> 'character varying'::regtype
               OR NOT EXISTS (SELECT FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = '{PostgresDialect.TenantPolicy}'))
        ORDER BY c.relname
        """;

    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task Schema__after_every_migration__has_no_workspace_table_without_the_policy()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        (await UncoveredAsync(database)).Should().BeEmpty();
    }

    [Fact]
    public async Task Check__a_workspace_table_without_the_policy__is_found_until_it_has_one()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await Databases.ExecuteAsync(database, "CREATE TABLE forgotten (id int PRIMARY KEY, tenant_id uuid NOT NULL); CREATE TABLE unrelated (id int PRIMARY KEY)");

        var before = await UncoveredAsync(database);
        await Databases.ExecuteAsync(database, "ALTER TABLE forgotten ENABLE ROW LEVEL SECURITY");
        var enabledWithoutPolicy = await UncoveredAsync(database);
        await Databases.ExecuteAsync(database, PostgresDialect.MoveEveryTableToTenant());

        before.Should().Equal("forgotten");
        enabledWithoutPolicy.Should().Equal("forgotten");
        (await UncoveredAsync(database)).Should().BeEmpty();
    }

    [Fact]
    public void Helper__is_the_one_migrations_use() =>
        MigrationsAssembly.Name.Should().Be(typeof(MigrationBuilderExtensions).Assembly.GetName().Name);

    private static async Task<List<string>> UncoveredAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(_uncovered, connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var tables = new List<string>();
        while (await reader.ReadAsync(Cancellation))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
