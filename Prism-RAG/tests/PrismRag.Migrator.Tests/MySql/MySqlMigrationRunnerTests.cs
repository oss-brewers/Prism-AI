using Microsoft.EntityFrameworkCore;
using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator.Tests.MySql;

/// <summary>The migrator on MySQL, the relational tier 2 (WP-10.3): the same steps as on PostgreSQL, with MySQL's statements.</summary>
[Trait("Category", "Integration")]
[Collection(MySqlDatabaseCollection.Name)]
public sealed class MySqlMigrationRunnerTests(MySqlFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Run__empty_database__applies_every_module_seeds_the_templates_and_records_the_version()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);

        var report = await MySqlFixture.Runner(database, new AgentTemplatesSeed(database, RelationalProvider.MySql)).RunAsync(new MigrationRunOptions(), Cancellation);

        report.Modules.Select(module => module.Module).Should().Equal(MySqlModuleContexts.All.Select(module => module.Module));
        report.Modules.Should().OnlyContain(module => module.Applied && module.Pending.Count == MigrationsOf(module.Module, database));
        report.Seeds.Should().Equal("agent-templates");
        report.RecordedVersion.Should().Be(RelationalSchema.Current);
        (await MySqlFixture.ScalarAsync(database, "SELECT version FROM schema_info WHERE component = 'relational'", Cancellation)).Should().Be(RelationalSchema.Current.ToString());
        (await MySqlFixture.ScalarAsync(database, "SELECT row_version FROM schema_info WHERE component = 'relational'", Cancellation)).Should().Be("1");
        int.Parse((await MySqlFixture.ScalarAsync(database, "SELECT count(*) FROM agent_templates", Cancellation))!, System.Globalization.CultureInfo.InvariantCulture).Should().BePositive();
        (await MySqlFixture.ScalarAsync(database, $"SELECT count(*) FROM {MigrationsHistory.TableFor("channels")}", Cancellation)).Should().Be("1");
    }

    [Fact]
    public async Task Run__second_time__applies_nothing_and_raises_the_row_version_of_the_record()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);
        await MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        var report = await MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        report.Modules.Should().OnlyContain(module => !module.Applied && module.Pending.Count == 0);
        report.RecordedVersion.Should().Be(RelationalSchema.Current);
        (await MySqlFixture.ScalarAsync(database, "SELECT row_version FROM schema_info WHERE component = 'relational'", Cancellation)).Should().Be("2");
    }

    [Fact]
    public async Task Run__dry_run__lists_every_module_and_changes_nothing()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);

        var report = await MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(DryRun: true), Cancellation);

        report.Modules.Should().HaveCount(14).And.OnlyContain(module => module.Pending.Count == MigrationsOf(module.Module, database) && !module.Applied);
        report.RecordedVersion.Should().BeNull();
        (await MySqlFixture.ScalarAsync(database, "SELECT count(*) FROM information_schema.tables WHERE table_schema = DATABASE()", Cancellation)).Should().Be("0");
    }

    [Fact]
    public async Task Run__database_of_a_newer_major_version__is_refused_and_left_alone()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);
        await MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        var newer = new SchemaVersion(RelationalSchema.Current.Major + 1, 0).ToString();
        await MySqlFixture.ExecuteAsync(database, $"UPDATE schema_info SET version = '{newer}'", Cancellation);

        var act = () => MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        await act.Should().ThrowAsync<SchemaVersionMismatchException>();
        (await MySqlFixture.ScalarAsync(database, "SELECT version FROM schema_info", Cancellation)).Should().Be(newer);
    }

    [Fact]
    public async Task SchemaReader__reads_nothing_before_the_first_run_and_the_version_after_it()
    {
        var database = await server.CreateDatabaseAsync(Cancellation);
        var reader = SchemaReaders.For(RelationalProvider.MySql, database);

        var before = await reader.ReadAsync(RelationalSchema.Component, Cancellation);
        await MySqlFixture.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        var after = await reader.ReadAsync(RelationalSchema.Component, Cancellation);

        before.Should().BeNull();
        after.Should().Be(RelationalSchema.Current);
        reader.Should().BeOfType<MySqlSchemaInfoReader>();
    }

    [Fact]
    public async Task Schema__every_module__has_every_table_of_its_model_and_nothing_pending()
    {
        var database = await server.MigratedDatabaseAsync(Cancellation);
        var tables = await MySqlFixture.ColumnAsync(database, "SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE()", Cancellation);

        foreach (var (module, create) in MySqlModuleContexts.All)
        {
            await using var context = create(database);
            (await context.Database.GetPendingMigrationsAsync(Cancellation)).Should().BeEmpty(module);
            var mapped = context.Model.GetEntityTypes().Select(type => type.GetTableName()).OfType<string>().Distinct();
            tables.Should().Contain(mapped, module);
        }
    }
    // The migrations of a module on MySQL: the Initial of WP-10.3, and those added since, such as Identity's HostKeyRing.
    private static int MigrationsOf(string module, string database)
    {
        using var context = MySqlModuleContexts.All.Single(entry => entry.Module == module).Create(database);
        return context.Database.GetMigrations().Count();
    }
}
