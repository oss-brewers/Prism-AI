using Microsoft.Extensions.Configuration;
using PrismRag.Plugins.Search.Postgres;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>The step that ensures the search collections the datasets need, when the PostgreSQL search store is selected.</summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class SearchCollectionsSeedTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    private static IConfiguration Settings(string? provider) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SearchCollectionsSeed.ProviderSetting] = provider,
            [$"{SearchCollectionsSeed.OptionsSection}:Partitions"] = "2",
        })
        .Build();

    private static Task AddDatasetAsync(string database, int dimensions, bool deleted = false) => Databases.ExecuteAsync(database, $"""
        INSERT INTO datasets (id, tenant_id, owner_subject, name, name_key, language, sharing, embedding_model, embedding_dimensions, priority, settings, stats, created_at, updated_at, deleted_at, is_tag_source)
        VALUES (gen_random_uuid(), gen_random_uuid()::text, gen_random_uuid(), 'D{dimensions}', 'D{dimensions}', 'en', 'private', 'model', {dimensions}, 0, jsonb_build_object(), jsonb_build_object(), now(), now(), {(deleted ? "now()" : "NULL")}, false)
        """);

    [Fact]
    public async Task With_the_postgres_store__a_collection_is_ensured_for_each_dimension_in_use__and_again_changes_nothing()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await AddDatasetAsync(database, 8);
        await AddDatasetAsync(database, 8);
        await AddDatasetAsync(database, 16);
        await AddDatasetAsync(database, 32, deleted: true);
        var seed = new SearchCollectionsSeed(Settings(SearchPostgresPlugin.ProviderKey));

        var report = await Databases.Runner(database, seed).RunAsync(new MigrationRunOptions(), Cancellation);
        await Databases.Runner(database, seed).RunAsync(new MigrationRunOptions(), Cancellation);

        report.Seeds.Should().Contain(seed.Name);
        (await Databases.ScalarAsync(database, $"SELECT string_agg(name, ',' ORDER BY name) FROM {SearchPostgresSchema.CollectionsTable}")).Should().Be("chunks_d16,chunks_d8");
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM pg_inherits WHERE inhparent = 'chunks_d8'::regclass")).Should().Be("2", "the partitions come from the store's options");
    }

    [Fact]
    public async Task With_another_store__nothing_is_created()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        await Databases.Runner(database).RunAsync(new MigrationRunOptions(), Cancellation);
        await AddDatasetAsync(database, 8);

        await Databases.Runner(database, new SearchCollectionsSeed(Settings("memory"))).RunAsync(new MigrationRunOptions(), Cancellation);

        (await Databases.ScalarAsync(database, $"SELECT count(*) FROM {SearchPostgresSchema.CollectionsTable}")).Should().Be("0");
        (await Databases.TableExistsAsync(database, "chunks_d8")).Should().BeFalse();
    }
}
