using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

public sealed class StudioMigratorScriptTests
{
    [Fact]
    public void The_scripts_are_numbered_from_one_without_a_gap()
    {
        var scripts = StudioMigrator.Scripts();
        scripts.Should().NotBeEmpty();
        scripts.Select(s => s.Number).Should().Equal(Enumerable.Range(1, scripts.Count));
        scripts[0].Name.Should().Be("infrastructure");
    }
}

/// <summary>T0.6: Studio's migrations apply once, record their checksums, and refuse a script that changed after it was applied.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class StudioMigratorTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task The_migrations_apply_once_and_refuse_a_changed_script()
    {
        var owner = await postgres.CreateDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;
        (await StudioMigrator.MigrateAsync(owner, ct)).Should().Equal(StudioMigrator.Scripts().Select(s => $"{s.Number:D4}_{s.Name}"));
        (await StudioMigrator.MigrateAsync(owner, ct)).Should().BeEmpty();

        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(ct);
            await using var tamper = new NpgsqlCommand("UPDATE prism_studio.schema_info SET checksum = 'x' WHERE version = 1", connection);
            await tamper.ExecuteNonQueryAsync(ct);
        }

        await FluentActions.Awaiting(() => StudioMigrator.MigrateAsync(owner, ct)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*never changed*");
    }
}
