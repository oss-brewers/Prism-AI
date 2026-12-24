using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Migrator.Tests.MySql;

/// <summary>
/// MySQL's stand-in for row-level security covers every workspace-owned table, as PostgreSQL's policy does
/// (<c>RlsCoverageTests</c>), and the unique indexes PostgreSQL filters or whose nulls it does not tell apart hold the
/// same rows on MySQL.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MySqlDatabaseCollection.Name)]
public sealed class MySqlGuardCoverageTests(MySqlFixture server)
{
    private static readonly string _unguarded = string.Join(", ", MigrationBuilderExtensions.UnguardedTables.Select(table => $"'{table}'"));

    private static readonly string _uncovered = $"""
        SELECT c.table_name
        FROM information_schema.columns c
        JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE'
        WHERE c.table_schema = DATABASE()
          AND c.column_name = 'workspace_id'
          AND c.table_name NOT IN ({_unguarded})
          AND (SELECT count(*) FROM information_schema.triggers g
               WHERE g.event_object_schema = c.table_schema AND g.event_object_table = c.table_name AND g.trigger_name LIKE 'workspace\_guard\_%') < 3
        ORDER BY c.table_name
        """;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Schema__after_every_migration__has_no_workspace_table_without_the_guard()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);

        var uncovered = await MySqlFixture.ColumnAsync(database, _uncovered, Cancellation);
        var guarded = await MySqlFixture.ScalarAsync(database, "SELECT count(DISTINCT event_object_table) FROM information_schema.triggers WHERE trigger_schema = DATABASE()", Cancellation);

        uncovered.Should().BeEmpty();
        int.Parse(guarded!, System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(60);
    }

    [Fact]
    public async Task Check__a_workspace_table_without_the_guard__is_found_until_it_has_one()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);
        await MySqlFixture.ExecuteAsync(database, "CREATE TABLE forgotten (id int PRIMARY KEY, workspace_id char(36) NOT NULL); CREATE TABLE unrelated (id int PRIMARY KEY)", Cancellation);

        var before = await MySqlFixture.ColumnAsync(database, _uncovered, Cancellation);
        foreach (var statement in MySqlDialect.Instance.EnableWorkspaceRowLevelSecurity("forgotten"))
        {
            await MySqlFixture.ExecuteAsync(database, statement, Cancellation);
        }

        before.Should().Equal("forgotten");
        (await MySqlFixture.ColumnAsync(database, _uncovered, Cancellation)).Should().BeEmpty();
    }

    [Fact]
    public async Task Indexes__every_unique_index_postgres_filters_or_keeps_nulls_equal_in__exists_on_mysql()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);

        var unique = await MySqlFixture.ColumnAsync(database, "SELECT DISTINCT index_name FROM information_schema.statistics WHERE table_schema = DATABASE() AND non_unique = 0 AND expression IS NOT NULL ORDER BY 1", Cancellation);

        unique.Should().Equal(
            "ix_artifacts_dataset_id_kind_document_id_slug",
            "ix_compile_backlog_dataset_id_kind_document_id",
            "ix_datasets_owner_name",
            "ix_files_workspace_id_folder_id_name_key",
            "ix_folders_workspace_id_parent_id_name_key",
            "ix_ingestion_runs_active_document",
            "ix_sync_runs_one_running_per_link",
            "ix_workspaces_personal_owner");
    }

    [Fact]
    public async Task Indexes__nulls_not_distinct__two_root_folders_of_one_name_collide_and_two_children_of_two_parents_do_not()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var workspace = IdFactory.System.NewGuid();
        await using var connection = await MySqlFixture.OpenAsync(database, Cancellation);
        (await MySqlFixture.SqlStateOfAsync(connection, "SET @prismrag_scope = 'system'", Cancellation)).Should().BeNull();

        var first = await MySqlFixture.SqlStateOfAsync(connection, Folder(IdFactory.System.NewGuid(), workspace, parent: null, "Reports"), Cancellation);
        var sameRoot = await MySqlFixture.SqlStateOfAsync(connection, Folder(IdFactory.System.NewGuid(), workspace, parent: null, "Reports"), Cancellation);
        var parentA = IdFactory.System.NewGuid();
        var parentB = IdFactory.System.NewGuid();
        await MySqlFixture.SqlStateOfAsync(connection, Folder(parentA, workspace, parent: null, "A"), Cancellation);
        await MySqlFixture.SqlStateOfAsync(connection, Folder(parentB, workspace, parent: null, "B"), Cancellation);
        var underA = await MySqlFixture.SqlStateOfAsync(connection, Folder(IdFactory.System.NewGuid(), workspace, parentA, "Reports"), Cancellation);
        var underB = await MySqlFixture.SqlStateOfAsync(connection, Folder(IdFactory.System.NewGuid(), workspace, parentB, "Reports"), Cancellation);
        var otherWorkspace = await MySqlFixture.SqlStateOfAsync(connection, Folder(IdFactory.System.NewGuid(), IdFactory.System.NewGuid(), parent: null, "Reports"), Cancellation);

        first.Should().BeNull();
        sameRoot.Should().Be("23000", "a second root folder of one name in one workspace is a duplicate, as PostgreSQL's NULLS NOT DISTINCT says");
        underA.Should().BeNull();
        underB.Should().BeNull();
        otherWorkspace.Should().BeNull();
    }

    [Fact]
    public async Task Indexes__filtered__a_second_running_sync_of_a_link_collides_and_finished_ones_do_not()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        await using var connection = await MySqlFixture.OpenAsync(database, Cancellation);
        await MySqlFixture.SqlStateOfAsync(connection, "SET @prismrag_scope = 'system', FOREIGN_KEY_CHECKS = 0", Cancellation);
        var link = IdFactory.System.NewGuid();
        var workspace = IdFactory.System.NewGuid();

        var finished1 = await MySqlFixture.SqlStateOfAsync(connection, SyncRun(workspace, link, "succeeded"), Cancellation);
        var finished2 = await MySqlFixture.SqlStateOfAsync(connection, SyncRun(workspace, link, "succeeded"), Cancellation);
        var running = await MySqlFixture.SqlStateOfAsync(connection, SyncRun(workspace, link, "running"), Cancellation);
        var secondRunning = await MySqlFixture.SqlStateOfAsync(connection, SyncRun(workspace, link, "running"), Cancellation);

        finished1.Should().BeNull();
        finished2.Should().BeNull();
        running.Should().BeNull();
        secondRunning.Should().Be("23000");
    }

    private static string Folder(Guid id, Guid workspace, Guid? parent, string name) =>
        $"""
        INSERT INTO folders (id, workspace_id, parent_id, name, name_key, path, created_by, created_at, updated_at, row_version)
        VALUES ('{id}', '{workspace}', {(parent is { } p ? $"'{p}'" : "NULL")}, '{name}', '{name.ToUpperInvariant()}', '/{name}', '{IdFactory.System.NewGuid()}', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), 1)
        """;

    private static string SyncRun(Guid workspace, Guid link, string status) =>
        $"""
        INSERT INTO sync_runs (id, workspace_id, link_id, kind, status, counters, started_at, row_version)
        VALUES ('{IdFactory.System.NewGuid()}', '{workspace}', '{link}', 'incremental', '{status}', '{"{}"}', UTC_TIMESTAMP(6), 1)
        """;
}
