using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Identity.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>T4.1: the module's EF Core model against Studio's migration 0014: every table and column the model maps exists, with the same
/// nullability. Prism-RAG compared the model with its own EF migrations; Studio's schema is written in SQL (L02), so the model is held to the
/// database the migrator makes.</summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class IdentityModelTests(PostgresFixture server)
{
    [Fact]
    public async Task The_model__maps_only_tables_and_columns_of_the_migration_with_their_nullability()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var identity = await IdentityHarness.CreateAsync(server);
        var columns = new Dictionary<(string Table, string Column), bool>();
        await using (var connection = new NpgsqlConnection(identity.Database))
        {
            await connection.OpenAsync(ct);
            await using var read = new NpgsqlCommand("SELECT table_name, column_name, is_nullable = 'YES' FROM information_schema.columns WHERE table_schema = 'prism_studio'", connection);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                columns[(reader.GetString(0), reader.GetString(1))] = reader.GetBoolean(2);
            }
        }

        var problems = await identity.WithContextAsync(context =>
        {
            var found = new List<string>();
            foreach (var entity in context.Model.GetEntityTypes().Where(type => type.GetTableName() is not null && !type.IsMappedToJson()))
            {
                var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
                foreach (var property in entity.GetProperties())
                {
                    var column = property.GetColumnName(table);
                    if (column is null || column == "xmin")
                    {
                        continue;
                    }

                    if (!columns.TryGetValue((entity.GetTableName()!, column), out var nullable))
                    {
                        found.Add($"{entity.GetTableName()}.{column} is not in the migration");
                    }
                    else if (nullable != property.IsColumnNullable(table))
                    {
                        found.Add($"{entity.GetTableName()}.{column} is {(nullable ? "nullable" : "not null")} in the migration and not in the model");
                    }
                }
            }

            return Task.FromResult(found);
        });

        problems.Should().BeEmpty("the model and migration 0014 describe one schema");
    }
}
