using System.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres.Tests;

/// <summary>What the tests of the store share: records of a workspace of their own, and SQL as the owning login.</summary>
internal static class Store
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static CollectionSpec Spec(int dimensions = 4) => new(CollectionName.Chunks(dimensions),
        [FieldSpec.Keyword(IndexFields.Kind), FieldSpec.Integer(IndexFields.Ordinal), FieldSpec.Text(IndexFields.Text), FieldSpec.Boolean(IndexFields.Available), FieldSpec.DenseVector(IndexFields.Vector, dimensions)]);

    public static IndexScope Own() => new(WorkspaceId.New(), DatasetId.New());

    public static IndexRecord Record(IndexScope scope, string id, string text, DocumentId? document = null, int generation = 1, int? ordinal = null, float[]? vector = null)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Kind] = "chunk", [IndexFields.Text] = text, [IndexFields.Available] = true };
        if (ordinal is { } position)
        {
            fields[IndexFields.Ordinal] = position;
        }

        return new IndexRecord { Id = id, Workspace = scope.Workspace, Dataset = scope.Datasets[0], Document = document, Generation = generation, Fields = fields, Vector = vector ?? [1, 0, 0, 0] };
    }

    public static async Task<string?> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync(Cancellation);
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Runs SQL as the application role, and returns the SQL state it failed with or its first value.</summary>
    public static async Task<string?> AsApplicationAsync(string database, string sql, string? workspace = null)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var transaction = await connection.BeginTransactionAsync(Cancellation);
        await using (var setup = new NpgsqlCommand("SET LOCAL ROLE prismrag_app; SELECT set_config('prismrag.workspace_id', @workspace, true)", connection, transaction))
        {
            setup.Parameters.AddWithValue("workspace", workspace ?? string.Empty);
            await setup.ExecuteNonQueryAsync(Cancellation);
        }

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            var value = await command.ExecuteScalarAsync(Cancellation);
            return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (PostgresException exception)
        {
            return $"error {exception.SqlState}";
        }
    }

    public static async Task<List<string>> ScanIdsAsync(ISearchIndex index, ScanRequest request)
    {
        var ids = new List<string>();
        await foreach (var record in index.ScanAsync(request, Cancellation))
        {
            ids.Add(record.Id);
        }

        return ids;
    }

    public static string Database(PostgresSearchIndexProvider provider) => provider.Database.Options.ConnectionString;
}

[Trait("Category", "Integration")]
public sealed class CollectionLifecycleTests
{
    [Fact]
    public async Task Ensure__is_idempotent__and_a_second_dimension_is_a_second_table()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;

        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        await store.EnsureCollectionAsync(Store.Spec(8), Store.Cancellation);

        var database = Store.Database(store);
        (await Store.ScalarAsync(database, "SELECT string_agg(name, ',' ORDER BY name) FROM search_collections")).Should().Be("chunks_d4,chunks_d8");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_inherits WHERE inhparent = 'chunks_d4'::regclass")).Should().Be("4");
        (await Store.ScalarAsync(database, "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'chunks_d8'::regclass AND attname = 'embedding'")).Should().Be("vector(8)");
        (await store.GetStatsAsync(CollectionName.Chunks(8), Store.Cancellation)).RecordCount.Should().Be(0);
    }

    [Fact]
    public async Task A_field_added_later__keeps_the_records_and_is_searched_from_then_on()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();
        await index.UpsertAsync([Store.Record(scope, "old", "kept text")], Store.Cancellation);

        await store.EnsureCollectionAsync(new CollectionSpec(CollectionName.Chunks(4), [.. Store.Spec().Fields, FieldSpec.Text("notes"), FieldSpec.Keyword("added")]), Store.Cancellation);
        var withNotes = Store.Record(scope, "new", "other") with { Fields = new Dictionary<string, object?> { [IndexFields.Text] = "other", ["notes"] = "a remark about turbines" } };
        await index.UpsertAsync([withNotes], Store.Cancellation);
        var found = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("turbines")], Fields = [new FieldBoost("notes")] } }, Store.Cancellation);

        (await index.GetAsync(scope, "old", FieldSelection.Default, Store.Cancellation))!.Fields[IndexFields.Text].Should().Be("kept text");
        found.Hits.Select(hit => hit.Record.Id).Should().Equal("new");
        (await Store.ScalarAsync(Store.Database(store), "SELECT count(*) FROM pg_attribute WHERE attrelid = 'chunks_d4'::regclass AND attname = 'tsv_notes'")).Should().Be("1");
    }

    [Fact]
    public async Task Row_level_security__is_on_the_table_and_every_partition()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        await provider.Store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);

        var database = Store.Database(provider.Store);
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_class WHERE relname LIKE 'chunks\\_d4%' AND relkind IN ('r', 'p')")).Should().Be("5");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_class WHERE relname LIKE 'chunks\\_d4%' AND relkind IN ('r', 'p') AND relrowsecurity")).Should().Be("5");
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_policies WHERE tablename LIKE 'chunks\\_d4%' AND policyname = 'workspace_isolation'")).Should().Be("5");
    }

    [Fact]
    public async Task A_field_with_another_definition__a_foreign_table__and_a_missing_collection__are_refused()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);

        var retyped = () => store.EnsureCollectionAsync(new CollectionSpec(CollectionName.Chunks(4), [FieldSpec.Integer(IndexFields.Kind)]), Store.Cancellation);
        var foreign = () => store.EnsureCollectionAsync(new CollectionSpec(new CollectionName(SearchPostgresSchema.CollectionsTable), [FieldSpec.Keyword("x")]), Store.Cancellation);
        var badName = () => store.EnsureCollectionAsync(new CollectionSpec(new CollectionName(new string('a', 41)), [FieldSpec.Keyword("x")]), Store.Cancellation);
        var badVector = () => store.EnsureCollectionAsync(new CollectionSpec(CollectionName.Chunks(5), [FieldSpec.DenseVector("other", 5)]), Store.Cancellation);
        var missing = () => store.GetIndex(CollectionName.Chunks(99)).GetAsync(Store.Own(), "x", FieldSelection.Default, Store.Cancellation);
        var missingStats = () => store.GetStatsAsync(CollectionName.Chunks(99), Store.Cancellation);

        (await retyped.Should().ThrowAsync<PermanentPortException>()).WithMessage("*exists with another definition*");
        (await foreign.Should().ThrowAsync<PermanentPortException>()).WithMessage("*is not a search collection*");
        await badName.Should().ThrowAsync<PermanentPortException>();
        await badVector.Should().ThrowAsync<PermanentPortException>();
        (await missing.Should().ThrowAsync<PermanentPortException>()).WithMessage("*does not exist*");
        await missingStats.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Drop__removes_a_collection_and_only_a_collection()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        await index.UpsertAsync([Store.Record(Store.Own(), "a", "text")], Store.Cancellation);

        await store.DropCollectionAsync(CollectionName.Chunks(4), Store.Cancellation);
        await store.DropCollectionAsync(new CollectionName(SearchPostgresSchema.CollectionsTable), Store.Cancellation);
        var after = () => index.UpsertAsync([Store.Record(Store.Own(), "b", "text")], Store.Cancellation);

        var database = Store.Database(store);
        (await Store.ScalarAsync(database, "SELECT to_regclass('chunks_d4') IS NULL")).Should().Be("True");
        (await Store.ScalarAsync(database, "SELECT to_regclass('search_collections') IS NOT NULL")).Should().Be("True", "the function drops registered collections only");
        await after.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task The_migrators_entry_point__ensures_on_a_connection_of_its_own()
    {
        var database = await SearchServer.CreateDatabaseAsync(Store.Cancellation);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Store.Cancellation);

        await PostgresSearchCollections.EnsureAsync(connection, ChunkCollection.Spec(16), null, Store.Cancellation);
        var conflict = () => PostgresSearchCollections.EnsureAsync(connection, new CollectionSpec(CollectionName.Chunks(16), [FieldSpec.Float(IndexFields.Kind)]), null, Store.Cancellation);

        (await Store.ScalarAsync(database, "SELECT jsonb_array_length(fields) FROM search_collections WHERE name = 'chunks_d16'")).Should().Be(ChunkCollection.Spec(16).Fields.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        (await Store.ScalarAsync(database, "SELECT count(*) FROM pg_inherits WHERE inhparent = 'chunks_d16'::regclass")).Should().Be("8", "the default partitions");
        await conflict.Should().ThrowAsync<PermanentPortException>();
    }
}

[Trait("Category", "Integration")]
public sealed class ScopeEnforcementTests
{
    [Fact]
    public async Task A_query_for_one_workspace__never_reaches_another__even_with_a_filter_that_matches_it()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var mine = Store.Own();
        var theirs = Store.Own();
        await index.UpsertAsync([Store.Record(mine, "m1", "solar mine"), Store.Record(theirs, "t1", "solar theirs")], Store.Cancellation);
        var reaching = Filter.Or(Filter.Eq(IndexFields.WorkspaceId, theirs.Workspace.ToString()), Filter.In(IndexFields.Id, "t1"), Filter.Eq(IndexFields.DatasetId, theirs.Datasets[0].ToString()));
        var crossed = new IndexScope(mine.Workspace, theirs.Datasets[0]);

        var searched = await index.SearchAsync(new SearchRequest(mine) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("solar")] }, Dense = new DenseQuery(new float[] { 1, 0, 0, 0 }), Filter = reaching, IncludeUnavailable = true }, Store.Cancellation);
        var deleted = await index.DeleteAsync(mine, reaching, Store.Cancellation);
        var patched = await index.PatchAsync(mine, reaching, new RecordPatch(new Dictionary<string, object?> { ["x"] = 1 }), Store.Cancellation);
        var facets = await index.FacetAsync(new FacetRequest(crossed, IndexFields.Kind), Store.Cancellation);

        searched.Hits.Should().BeEmpty();
        deleted.Should().Be(0);
        patched.Should().Be(0);
        facets.Should().BeEmpty();
        (await index.GetAsync(crossed, "t1", FieldSelection.Default, Store.Cancellation)).Should().BeNull();
        (await Store.ScanIdsAsync(index, new ScanRequest(crossed))).Should().BeEmpty();
        (await index.GetAsync(theirs, "t1", FieldSelection.Default, Store.Cancellation)).Should().NotBeNull("their record is untouched");
        (await store.GetStatsAsync(CollectionName.Chunks(4), Store.Cancellation)).RecordCount.Should().Be(2, "statistics count every workspace");
    }

    [Fact]
    public async Task The_application_role__sees_no_row_without_a_workspace__and_changes_no_schema()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var mine = Store.Own();
        await store.GetIndex(CollectionName.Chunks(4)).UpsertAsync([Store.Record(mine, "m1", "one"), Store.Record(Store.Own(), "t1", "two")], Store.Cancellation);
        var database = Store.Database(store);
        var workspace = mine.Workspace.Value.ToString();

        (await Store.AsApplicationAsync(database, "SELECT count(*) FROM chunks_d4")).Should().Be("0");
        (await Store.AsApplicationAsync(database, "SELECT count(*) FROM (SELECT FROM chunks_d4_p0 UNION ALL SELECT FROM chunks_d4_p1 UNION ALL SELECT FROM chunks_d4_p2 UNION ALL SELECT FROM chunks_d4_p3) AS rows")).Should().Be("0");
        (await Store.AsApplicationAsync(database, "SELECT count(*) FROM chunks_d4", workspace)).Should().Be("1");
        (await Store.AsApplicationAsync(database, "INSERT INTO chunks_d4 (workspace_id, id, dataset_id, generation, fields) VALUES (gen_random_uuid(), 'x', gen_random_uuid(), 1, '{}')", workspace)).Should().Be("error 42501");
        (await Store.AsApplicationAsync(database, "CREATE TABLE intruder (id integer)")).Should().Be("error 42501");
        (await Store.AsApplicationAsync(database, "DELETE FROM search_collections")).Should().Be("error 42501");
        (await Store.AsApplicationAsync(database, "DROP TABLE chunks_d4")).Should().Be("error 42501");
    }
}

[Trait("Category", "Integration")]
public sealed class BulkUpsertTests
{
    [Fact]
    public async Task Ten_thousand_records__are_upserted_within_ten_seconds__and_again_change_nothing()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();
        var records = Enumerable.Range(0, 10_000).Select(number => Store.Record(scope, $"r{number:D5}", $"record {number}", vector: [1, number % 13, number % 7, 1])).ToList();

        var watch = Stopwatch.StartNew();
        await index.UpsertAsync(records, Store.Cancellation);
        watch.Stop();
        await index.UpsertAsync(records, Store.Cancellation);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        (await store.GetStatsAsync(CollectionName.Chunks(4), Store.Cancellation)).RecordCount.Should().Be(10_000);
    }

    [Fact]
    public async Task Concurrent_upserts_of_different_documents__do_not_deadlock__and_the_last_of_one_id_wins()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(writer =>
        {
            var document = DocumentId.New();
            return Task.Run(() => index.UpsertAsync([.. Enumerable.Range(0, 500).Select(number => Store.Record(scope, $"w{writer}-{number}", "text", document))], Store.Cancellation), Store.Cancellation);
        }));
        await index.UpsertAsync([Store.Record(scope, "same", "first"), Store.Record(scope, "same", "second")], Store.Cancellation);
        await index.UpsertAsync([], Store.Cancellation);

        (await store.GetStatsAsync(CollectionName.Chunks(4), Store.Cancellation)).RecordCount.Should().Be(4_001);
        (await index.GetAsync(scope, "same", FieldSelection.Default, Store.Cancellation))!.Fields[IndexFields.Text].Should().Be("second");
    }

    [Fact]
    public async Task A_record_without_a_scope_or_with_a_wrong_vector__is_refused_and_nothing_is_written()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();

        var wrongVector = () => index.UpsertAsync([Store.Record(scope, "a", "ok"), Store.Record(scope, "b", "bad", vector: [1, 2])], Store.Cancellation);
        var noWorkspace = () => index.UpsertAsync([Store.Record(scope, "c", "bad") with { Workspace = default }], Store.Cancellation);
        var patchScope = () => index.PatchAsync(scope, Filter.Exists(IndexFields.Kind), new RecordPatch(new Dictionary<string, object?> { [IndexFields.DatasetId] = "x" }), Store.Cancellation);

        await wrongVector.Should().ThrowAsync<PermanentPortException>();
        await noWorkspace.Should().ThrowAsync<PermanentPortException>();
        await patchScope.Should().ThrowAsync<PermanentPortException>();
        (await store.GetStatsAsync(CollectionName.Chunks(4), Store.Cancellation)).RecordCount.Should().Be(0);
    }
}

[Trait("Category", "Integration")]
public sealed class ScanAndFacetTests
{
    [Fact]
    public async Task A_scan_by_columns_and_by_a_field_some_records_lack__pages_through_every_record_once_in_order()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();
        var first = new DocumentId(new Guid("00000000-0000-0000-0000-000000000001"));
        var second = new DocumentId(new Guid("00000000-0000-0000-0000-000000000002"));
        await index.UpsertAsync(
            [
                Store.Record(scope, "a", "x", first, generation: 2, ordinal: 1),
                Store.Record(scope, "b", "x", first, generation: 1, ordinal: 2),
                Store.Record(scope, "c", "x", second, generation: 1),
                Store.Record(scope, "d", "x", second, generation: 1, ordinal: 0),
                Store.Record(scope, "e", "x", null, generation: 3, ordinal: 5),
            ],
            Store.Cancellation);

        var byDocumentThenOrdinal = await Store.ScanIdsAsync(index, new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.DocumentId), new SortField(IndexFields.Ordinal)], BatchSize = 1 });
        var byGenerationDescending = await Store.ScanIdsAsync(index, new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.Generation, Descending: true), new SortField(IndexFields.Ordinal, Descending: true)], BatchSize = 2 });
        var byOrdinal = await Store.ScanIdsAsync(index, new ScanRequest(scope) { OrderBy = [new SortField(IndexFields.Ordinal, Descending: true), new SortField(IndexFields.Id)], BatchSize = 1, Limit = 4 });
        var vectors = new List<IndexRecord>();
        await foreach (var record in index.ScanAsync(new ScanRequest(scope) { Fields = FieldSelection.All, Limit = 1 }, Store.Cancellation))
        {
            vectors.Add(record);
        }

        byDocumentThenOrdinal.Should().Equal("a", "b", "d", "c", "e");
        byGenerationDescending.Should().Equal("e", "a", "b", "d", "c");
        byOrdinal.Should().Equal("e", "b", "a", "d");
        vectors.Single().Vector.ToArray().Should().Equal(1f, 0f, 0f, 0f);
    }

    [Fact]
    public async Task Facets_on_a_scope_field__count_by_its_value_as_the_platform_writes_it()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var store = provider.Store;
        await store.EnsureCollectionAsync(Store.Spec(), Store.Cancellation);
        var index = store.GetIndex(CollectionName.Chunks(4));
        var scope = Store.Own();
        var document = DocumentId.New();
        await index.UpsertAsync([Store.Record(scope, "a", "x", document), Store.Record(scope, "b", "x", document, generation: 2), Store.Record(scope, "c", "x")], Store.Cancellation);

        var documents = await index.FacetAsync(new FacetRequest(scope, IndexFields.DocumentId), Store.Cancellation);
        var generations = await index.FacetAsync(new FacetRequest(scope, IndexFields.Generation), Store.Cancellation);
        var byText = await Store.ScanIdsAsync(index, new ScanRequest(scope) { Filter = Filter.StartsWith(IndexFields.DocumentId, document.ToString()) });

        documents.Should().Equal(new FacetBucket(document.ToString(), 2));
        generations.Should().Equal(new FacetBucket(1L, 2), new FacetBucket(2L, 1));
        byText.Should().BeEquivalentTo("a", "b");
    }
}

/// <summary>
/// The fallback proof on PostgreSQL: the store with a capability masked, answered through the reference
/// computations of the kit, ranks every scenario exactly as the store ranks it with the capability.
/// </summary>
[Trait("Category", "Integration")]
public sealed class PostgresFallbackTests
{
    public static TheoryData<SearchCapabilities> MaskableCapabilities =>
    [
        SearchCapabilities.ServerSideFusion,
        SearchCapabilities.RankFeatures,
        SearchCapabilities.Regex,
        SearchCapabilities.Highlight,
        SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Regex | SearchCapabilities.Highlight,
    ];

    [Theory]
    [MemberData(nameof(MaskableCapabilities))]
    public async Task Masked__every_scenario__ranks_as_the_store_with_the_capability_does(SearchCapabilities masked)
    {
        await using var full = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var lacking = new PostgresSearchIndexProvider(full.Store.Database, TimeProvider.System, masked);
        var corpus = await SearchKit.SeedAsync(full.Store, Store.Cancellation);

        foreach (var scenario in SearchKit.Scenarios(corpus))
        {
            var expected = await full.Store.GetIndex(SearchKit.Collection).SearchAsync(scenario.Request, Store.Cancellation);
            var actual = await SearchKit.SearchAsync(lacking, scenario.Request, Store.Cancellation);

            actual.Hits.Select(hit => hit.Record.Id).Should().Equal(expected.Hits.Select(hit => hit.Record.Id), $"of the scenario '{scenario.Name}' without {masked}");
            actual.Hits.Select(hit => hit.Score).Should().Equal(expected.Hits.Select(hit => hit.Score), (a, b) => Math.Abs(a - b) < 1e-9, $"of the scenario '{scenario.Name}' without {masked}");
            expected.Hits.Should().NotBeEmpty($"the scenario '{scenario.Name}' must find something to rank");
        }

        var refused = SearchKit.Scenarios(corpus).Single(scenario => scenario.Name == masked switch
        {
            SearchCapabilities.RankFeatures => "priority feature",
            SearchCapabilities.Regex => "regular expression",
            SearchCapabilities.Highlight => "highlight",
            _ => "weighted-sum fusion",
        });
        var act = () => lacking.GetIndex(SearchKit.Collection).SearchAsync(refused.Request, Store.Cancellation);
        await act.Should().ThrowAsync<CapabilityNotSupportedException>();
    }

    [Fact]
    public async Task What_the_store_never_declares__is_refused()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        var corpus = await SearchKit.SeedAsync(provider.Store, Store.Cancellation);
        var index = provider.Store.GetIndex(SearchKit.Collection);

        var sparse = () => index.SearchAsync(new SearchRequest(corpus.Scope) { Sparse = new SparseQuery(new SparseVector(new[] { 1 }, new[] { 1f })) }, Store.Cancellation);
        var named = () => index.SearchAsync(new SearchRequest(corpus.Scope) { Dense = new DenseQuery(SearchKit.QueryVector, Field: "other") }, Store.Cancellation);
        var invalid = () => index.SearchAsync(new SearchRequest(corpus.Scope), Store.Cancellation);

        await sparse.Should().ThrowAsync<CapabilityNotSupportedException>();
        await named.Should().ThrowAsync<CapabilityNotSupportedException>();
        await invalid.Should().ThrowAsync<PermanentPortException>();
        (await index.SearchAsync(new SearchRequest(corpus.Scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("solar")] }, Offset = 50 }, Store.Cancellation)).TotalCount.Should().BeNull();
    }
}

[Trait("Category", "Integration")]
public sealed class SearchDatabaseHealthCheckTests
{
    [Fact]
    public async Task Check__database_answers__is_healthy_and_otherwise_unhealthy()
    {
        await using var provider = new Disposing(await SearchServer.CreateAsync(Store.Cancellation));
        await using var missing = new SearchDatabase(new PostgresSearchOptions { ConnectionString = "Host=127.0.0.1;Port=1;Database=none;Timeout=1" });
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration(SearchDatabaseHealthCheck.Name, _ => null!, HealthStatus.Unhealthy, null) };

        var healthy = await new SearchDatabaseHealthCheck(provider.Store.Database).CheckHealthAsync(context, Store.Cancellation);
        var unhealthy = await new SearchDatabaseHealthCheck(missing).CheckHealthAsync(context, Store.Cancellation);

        healthy.Status.Should().Be(HealthStatus.Healthy);
        unhealthy.Status.Should().Be(HealthStatus.Unhealthy);
    }
}

/// <summary>Disposes of a store's connections when a test ends.</summary>
internal sealed class Disposing(PostgresSearchIndexProvider store) : IAsyncDisposable
{
    public PostgresSearchIndexProvider Store { get; } = store;

    public ValueTask DisposeAsync() => Store.Database.DisposeAsync();
}
