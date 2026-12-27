using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Analysis.Cjk;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres.Tests;

/// <summary>
/// The text of a language PostgreSQL cannot analyse, Chinese here, indexed as the tokens of the platform's analyser of
/// it (WP-5.14): a query term the analyser made matches, the tokens never come back, and a change to the text drops them.
/// </summary>
[Trait("Category", "Integration")]
public sealed class PreAnalysisTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static IndexRecord Chinese(IndexScope scope, string id, string text, string language = "zh") => new()
    {
        Id = id,
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Generation = 1,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Kind] = "chunk", [IndexFields.Text] = text, [IndexFields.Language] = language, [IndexFields.Available] = true },
        Vector = new float[] { 1, 0, 0, 0 },
    };

    private static SearchRequest Term(IndexScope scope, string term) => new(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm(term)] } };

    [Fact]
    public async Task A_Chinese_term__matches_the_tokens_of_Chinese_text__which_are_never_returned__and_a_new_text_drops_them()
    {
        var options = new PostgresSearchOptions { ConnectionString = await SearchServer.CreateDatabaseAsync(Cancellation), Partitions = 2 };
        var store = new PostgresSearchIndexProvider(new SearchDatabase(options), TimeProvider.System, SearchCapabilities.None, [new CjkTextAnalyzer()]);
        await using var _ = store.Database;
        await store.EnsureCollectionAsync(Store.Spec(), Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();
        await index.UpsertAsync([Chinese(scope, "a", "我们使用太阳能发电"), Chinese(scope, "b", "風力發電與電網"), Chinese(scope, "c", "plain english text", "en")], Cancellation);

        var solar = await index.SearchAsync(Term(scope, "太阳能"), Cancellation);
        var wind = await index.SearchAsync(Term(scope, "风力"), Cancellation);
        var english = await index.SearchAsync(Term(scope, "english"), Cancellation);
        var read = await index.GetAsync(scope, "a", FieldSelection.Default, Cancellation);
        await index.PatchAsync(scope, Filter.Eq(IndexFields.Id, "a"), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Text] = "全新的文本" }), Cancellation);
        var stale = await index.SearchAsync(Term(scope, "太阳能"), Cancellation);
        var kept = await Store.ScalarAsync(options.ConnectionString, $"SELECT count(*) FROM chunks_d4 WHERE fields ? '{SearchPostgresSchema.TokensKey}'");

        solar.Hits.Select(hit => hit.Record.Id).Should().Equal("a");
        wind.Hits.Select(hit => hit.Record.Id).Should().Equal(["b"], "traditional text is analysed in its simplified form");
        english.Hits.Select(hit => hit.Record.Id).Should().Equal(["c"], "a language PostgreSQL analyses keeps its own configuration");
        read!.Fields.Should().NotContainKey(SearchPostgresSchema.TokensKey);
        read.Fields[IndexFields.Text].Should().Be("我们使用太阳能发电");
        stale.Hits.Should().BeEmpty();
        kept.Should().Be("1", "the record whose text changed lost its tokens, and the other Chinese record kept them");
    }

    [Fact]
    public async Task A_collection_made_before_the_second_script__reads_the_tokens_once_the_script_has_run()
    {
        var database = await SearchServer.CreateDatabaseAsync(Cancellation, scripts: 1);
        var options = new PostgresSearchOptions { ConnectionString = database, Partitions = 2 };
        var store = new PostgresSearchIndexProvider(new SearchDatabase(options), TimeProvider.System, SearchCapabilities.None, [new CjkTextAnalyzer()]);
        await using var _ = store.Database;
        await store.EnsureCollectionAsync(Store.Spec(), Cancellation);

        // The store writes a tenant's string, which the first script's table cannot hold (C6.1): the record goes in as
        // the store wrote it then, keyed by the workspace's uuid, and the third script moves it to the tenant.
        var workspace = IdFactory.System.NewGuid();
        var scope = new IndexScope(TenantId.FromGuid(workspace), DatasetId.New());
        var schema = await store.SchemaAsync(CollectionName.Chunks(4), Cancellation);
        var fields = FieldCodec.Encode(store.Tokens.With(Chinese(scope, "a", "我们使用太阳能发电").Fields, schema));
        const string matching = "SELECT count(*) FROM chunks_d4 WHERE tsv_text @@ plainto_tsquery('simple', '太阳能')";
        string? before;
        string? after;
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Cancellation);
            await using (var insert = new NpgsqlCommand("INSERT INTO chunks_d4 (workspace_id, id, dataset_id, generation, fields) VALUES (@workspace, 'a', @dataset, 1, @fields::jsonb)", connection))
            {
                insert.Parameters.AddWithValue("workspace", workspace);
                insert.Parameters.AddWithValue("dataset", scope.Datasets[0].Value);
                insert.Parameters.AddWithValue("fields", fields);
                await insert.ExecuteNonQueryAsync(Cancellation);
            }

            before = await Store.ScalarAsync(database, matching);
            await SearchServer.ExecuteAsync(connection, SearchPostgresSchema.Schema.Scripts[1].Sql, Cancellation);
            after = await Store.ScalarAsync(database, matching);
            await SearchServer.ExecuteAsync(connection, SearchPostgresSchema.Schema.Scripts[2].Sql, Cancellation);
        }

        var found = await store.GetIndex(CollectionName.Chunks(4)).SearchAsync(Term(scope, "太阳能"), Cancellation);
        await store.EnsureCollectionAsync(new CollectionSpec(CollectionName.Chunks(4), [.. Store.Spec().Fields, FieldSpec.Text(IndexFields.Title)]), Cancellation);
        await store.GetIndex(CollectionName.Chunks(4)).UpsertAsync([Chinese(scope, "t", "无关") with { Fields = new Dictionary<string, object?> { [IndexFields.Title] = "太阳能手册", [IndexFields.Language] = "zh" } }], Cancellation);
        var title = await store.GetIndex(CollectionName.Chunks(4)).SearchAsync(Term(scope, "太阳能") with { Lexical = new LexicalQuery { Terms = [new WeightedTerm("太阳能")], Fields = [new FieldBoost(IndexFields.Title)] } }, Cancellation);

        before.Should().Be("0", "the first script's column reads the text as one word");
        after.Should().Be("1", "the second script makes the column of a collection there again, from the tokens");
        found.Hits.Select(hit => hit.Record.Id).Should().Equal("a");
        title.Hits.Select(hit => hit.Record.Id).Should().Equal(["t"], "a text field added later reads the tokens too");
    }
}
