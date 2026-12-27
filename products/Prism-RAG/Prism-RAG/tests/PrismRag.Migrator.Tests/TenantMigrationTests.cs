using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// A database whose tenants are workspace uuids moves to tenants as strings (C6.1, <c>TenantMigrationTests</c>): every row
/// stays, and is read under the tenant whose identifier is its uuid's text, and only under it.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class TenantMigrationTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task Rows_under_workspace_uuids__are_read_under_the_tenant_of_the_uuid_s_text__after_the_move()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);

        // Every module up to the migration before C6.1.
        foreach (var target in MigrationTargets.All(database).Where(target => target.CreateContext is not null))
        {
            await using var context = target.CreateContext!();
            var migrations = context.Database.GetMigrations().ToList();
            var move = migrations.FindIndex(migration => migration.EndsWith("_TenantAsString", StringComparison.Ordinal));
            move.Should().BePositive($"{target.Module} has its C6.1 migration");
            await context.GetService<IMigrator>().MigrateAsync(migrations[move - 1], Cancellation);
        }

        var workspace = Guid.Parse("0191f2a4-7c1e-7d10-9a2b-3c4d5e6f7a8b");
        var other = Guid.Parse("0191f2a4-7c1e-7d10-9a2b-000000000002");
        await Databases.ExecuteAsync(database, $"""
            INSERT INTO tenant_settings (workspace_id, key, value, updated_at) VALUES ('{workspace}', 'language', '"en-GB"', now());
            INSERT INTO tenant_settings (workspace_id, key, value, updated_at) VALUES ('{other}', 'language', '"de-DE"', now());
            """);

        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);

        (await Databases.ScalarAsync(database, "SELECT data_type FROM information_schema.columns WHERE table_name = 'tenant_settings' AND column_name = 'tenant_id'")).Should().Be("character varying");
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM information_schema.columns WHERE column_name = 'workspace_id' AND table_schema = 'public'")).Should().Be("0");
        (await ReadAsAsync(database, workspace.ToString())).Should().Equal("en-GB");
        (await ReadAsAsync(database, other.ToString())).Should().Equal("de-DE");
        (await ReadAsAsync(database, "acme")).Should().BeEmpty();
        (await ReadAsAsync(database, string.Empty)).Should().BeEmpty("a connection that names no tenant sees nothing");
    }

    // The values of tenant_settings that the application role sees under a tenant.
    private static async Task<List<string>> ReadAsAsync(string database, string tenant)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand($"SET ROLE {DatabaseRoles.Application}; SELECT set_config('{PostgresDialect.WorkspaceSetting}', @tenant, false); SELECT value #>> '{{}}' FROM tenant_settings ORDER BY 1", connection);
        command.Parameters.AddWithValue("tenant", tenant);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        await reader.NextResultAsync(Cancellation);
        var values = new List<string>();
        while (await reader.ReadAsync(Cancellation))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
