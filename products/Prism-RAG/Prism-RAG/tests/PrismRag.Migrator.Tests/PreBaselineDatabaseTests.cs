using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// One baseline (C7.1): a database is created by one migration per module, and a database made before the baseline, whose
/// history holds migrations this release no longer has, is refused with a message that says to recreate it. Nothing in it
/// is read or changed.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class PreBaselineDatabaseTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task A_database_made_before_the_baseline__is_refused__and_left_as_it_was()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var history = MigrationsHistory.TableFor(InfrastructureModule.Name);
        await Databases.ExecuteAsync(database, $"""
            CREATE TABLE "{history}" (migration_id varchar(150) PRIMARY KEY, product_version varchar(32) NOT NULL);
            INSERT INTO "{history}" VALUES ('20261126170812_Initial', '10.0.0');
            """);

        var run = () => Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        (await run.Should().ThrowAsync<SchemaVersionMismatchException>()).WithMessage("*before the migration baseline*Recreate it*");
        (await Databases.TableExistsAsync(database, "datasets")).Should().BeFalse("nothing was migrated");
    }

    [Fact]
    public async Task A_new_database__is_created_by_the_baseline_of_every_module__at_schema_1_0()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        var report = await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        report.RecordedVersion.Should().Be(new SchemaVersion(1, 0));
        (await Databases.ScalarAsync(database, $"SELECT migration_id FROM \"{MigrationsHistory.TableFor(InfrastructureModule.Name)}\""))
            .Should().Be(MigrationsAssembly.Baseline);
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM pg_policies WHERE policyname = 'tenant_isolation'")).Should().NotBe("0");
    }
}
