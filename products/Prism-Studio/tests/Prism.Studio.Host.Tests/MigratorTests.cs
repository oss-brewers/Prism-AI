using Npgsql;
using Prism.Studio.Migrator;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>`migrate --all` brings an empty database to the components' schemas, in order, and a second run applies nothing (T0.4).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class MigratorTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Migrate_all_creates_every_components_schema_and_is_safe_to_run_again()
    {
        var owner = await postgres.CreateDatabaseAsync();
        var migrator = new SuiteMigrator(TimeProvider.System) { AllowInsecureTransport = true };
        var first = await migrator.MigrateAllAsync(owner, TestContext.Current.CancellationToken);
        first.Select(r => r.Component).Should().Equal(SuiteMigrator.Order);
        first.Should().OnlyContain(r => r.Applied.Count > 0);

        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT nspname FROM pg_namespace WHERE nspname LIKE 'prism_%' ORDER BY nspname", connection);
        var schemas = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                schemas.Add(reader.GetString(0));
            }
        }

        schemas.Should().Contain(["prism_gateway", "prism_workflow", "prism_agents", "prism_studio"]);

        var second = await migrator.MigrateAllAsync(owner, TestContext.Current.CancellationToken);
        second.Should().OnlyContain(r => r.Applied.Count == 0);
    }
}
