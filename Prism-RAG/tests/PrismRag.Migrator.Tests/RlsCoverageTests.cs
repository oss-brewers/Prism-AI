using Npgsql;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// Every table with a <c>workspace_id</c> column has row-level security on and the workspace policy, after
/// every module's migrations (design document 02, section 10). Partitions are left out: they are reached
/// through their partitioned table, whose policy applies. So is the outbox, whose <c>workspace_id</c> only routes
/// messages (<see cref="PlatformTables.OutboxTable"/>).
/// </summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class RlsCoverageTests(PostgresFixture server)
{
    private const string Uncovered = $"""
        SELECT c.relname
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped
        WHERE n.nspname = 'public'
          AND c.relkind IN ('r', 'p')
          AND NOT c.relispartition
          AND c.relname <> '{PlatformTables.OutboxTable}'
          AND (NOT c.relrowsecurity
               OR NOT EXISTS (SELECT FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = '{PostgresDialect.WorkspacePolicy}'))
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
        await Databases.ExecuteAsync(database, "CREATE TABLE forgotten (id int PRIMARY KEY, workspace_id uuid NOT NULL); CREATE TABLE unrelated (id int PRIMARY KEY)");

        var before = await UncoveredAsync(database);
        await Databases.ExecuteAsync(database, "ALTER TABLE forgotten ENABLE ROW LEVEL SECURITY");
        var enabledWithoutPolicy = await UncoveredAsync(database);
        foreach (var statement in PostgresDialect.Instance.EnableWorkspaceRowLevelSecurity("forgotten"))
        {
            await Databases.ExecuteAsync(database, statement);
        }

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
        await using var command = new NpgsqlCommand(Uncovered, connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var tables = new List<string>();
        while (await reader.ReadAsync(Cancellation))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
