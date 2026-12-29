using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres.Tests;

/// <summary>
/// The third script (C6.1): a collection keyed by a workspace's uuid is made again keyed by the tenant's string, with its
/// partitions, its HNSW parameters, its policy on the table and every partition, and its rows, the uuid's text becoming
/// the tenant. Run again, it changes nothing.
/// </summary>
[Trait("Category", "Integration")]
public sealed class TenantMigrationTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_collection_keyed_by_a_workspace__is_moved_to_the_tenant__with_its_rows__and_again_changes_nothing()
    {
        var database = await SearchServer.CreateDatabaseAsync(Cancellation, scripts: 2);
        var options = new PostgresSearchOptions { ConnectionString = database, Partitions = 3, HnswM = 12, HnswEfConstruction = 48 };
        var store = new PostgresSearchIndexProvider(new SearchDatabase(options), TimeProvider.System, SearchCapabilities.None);
        await using var _ = store.Database;
        await store.EnsureCollectionAsync(Store.Spec(), Cancellation);
        var first = IdFactory.System.NewGuid();
        var second = IdFactory.System.NewGuid();
        var dataset = DatasetId.New();
        var document = DocumentId.New();

        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Cancellation);
            await InsertAsync(connection, first, "shared", dataset, document, "the first workspace");
            await InsertAsync(connection, second, "shared", dataset, null, "the second workspace");
            await SearchServer.ExecuteAsync(connection, SearchPostgresSchema.Schema.Scripts[2].Sql, Cancellation);
            await SearchServer.ExecuteAsync(connection, SearchPostgresSchema.Schema.Scripts[2].Sql, Cancellation);
        }

        var index = store.GetIndex(CollectionName.Chunks(4));
        var firstScope = new IndexScope(TenantId.FromGuid(first), dataset);
        var read = await index.GetAsync(firstScope, "shared", FieldSelection.All, Cancellation);
        var searched = await index.SearchAsync(new SearchRequest(firstScope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("first")] } }, Cancellation);
        var other = await index.GetAsync(new IndexScope(TenantId.FromGuid(second), dataset), "shared", FieldSelection.Default, Cancellation);
        await index.UpsertAsync([Store.Record(new IndexScope(new TenantId("acme.eu-1"), dataset), "shared", "a tenant that was never a workspace")], Cancellation);

        read!.Workspace.Should().Be(TenantId.FromGuid(first));
        read.Document.Should().Be(document);
        read.Fields[IndexFields.Text].Should().Be("the first workspace");
        read.Vector.ToArray().Should().Equal(1, 0, 0, 0);
        searched.Hits.Select(hit => hit.Record.Id).Should().Equal(["shared"], "the text columns are made again from the rows copied across");
        other!.Fields[IndexFields.Text].Should().Be("the second workspace");
        (await Store.ScalarAsync(database, "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'chunks_d4'::regclass AND attname = 'tenant_id'")).Should().Be("character varying(64)");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_attribute WHERE attrelid = 'chunks_d4'::regclass AND attname = 'workspace_id' AND NOT attisdropped")).Should().Be("0");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_inherits WHERE inhparent = 'chunks_d4'::regclass")).Should().Be("3");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_policies WHERE tablename LIKE 'chunks\\_d4%' AND policyname = 'tenant_isolation'")).Should().Be("4");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_policies WHERE tablename LIKE 'chunks\\_d4%' AND policyname = 'workspace_isolation'")).Should().Be("0");
        (await Store.ScalarAsync(database, "SELECT array_to_string(reloptions, ',') FROM pg_class WHERE relname = 'ix_' || substr(md5('chunks_d4:vector'), 1, 24)")).Should().Be("m=12,ef_construction=48");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM chunks_d4")).Should().Be("3");
        (await Store.ScalarAsync(database, "SELECT string_agg(name, ',') FROM search_collections")).Should().Be("chunks_d4");
    }

    [Fact]
    public async Task On_a_new_database__the_scripts_make_collections_keyed_by_the_tenant()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Cancellation));
        await provider.Store.EnsureCollectionAsync(Store.Spec(), Cancellation);

        var database = Store.Database(provider.Store);
        (await Store.ScalarAsync(database, "SELECT format_type(atttypid, atttypmod) || ' ' || coalesce((SELECT collname FROM pg_collation WHERE oid = attcollation), '') FROM pg_attribute WHERE attrelid = 'chunks_d4'::regclass AND attname = 'tenant_id'"))
            .Should().Be("character varying(64) C");
    }

    private static async Task InsertAsync(NpgsqlConnection connection, Guid workspace, string id, DatasetId dataset, DocumentId? document, string text)
    {
        await using var insert = new NpgsqlCommand(
            "INSERT INTO chunks_d4 (workspace_id, id, dataset_id, document_id, generation, fields, embedding) VALUES (@workspace, @id, @dataset, @document, 1, @fields::jsonb, '[1,0,0,0]')",
            connection);
        insert.Parameters.AddWithValue("workspace", workspace);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("dataset", dataset.Value);
        insert.Parameters.AddWithValue("document", document is { } value ? value.Value : DBNull.Value);
        insert.Parameters.AddWithValue("fields", FieldCodec.Encode(new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Kind] = "chunk", [IndexFields.Text] = text, [IndexFields.Available] = true }));
        await insert.ExecuteNonQueryAsync(Cancellation);
    }
}
