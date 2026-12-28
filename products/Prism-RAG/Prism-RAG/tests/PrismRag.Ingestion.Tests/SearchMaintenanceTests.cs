using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// The maintenance tests, one class after another: each starts a host with a worker and two stores' connections, and side
/// by side with the other hosts of the tier they ran the shared PostgreSQL server out of connections.
/// </summary>
[CollectionDefinition(Name)]
public sealed class MaintenanceCollection
{
    public const string Name = "Search maintenance";
}

/// <summary>One Qdrant container for the maintenance tests of this assembly.</summary>
internal static class QdrantTestServer
{
    private static readonly Lazy<Task<QdrantFixture>> _server = new(async () =>
    {
        var server = new QdrantFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    });

    public static async Task<Uri> EndpointAsync() => (await _server.Value.ConfigureAwait(false)).Endpoint;
}

/// <summary>What the maintenance tests share: a host whose worker runs the real pipeline, with the Qdrant plugin enabled beside the PostgreSQL store it uses.</summary>
internal static class Maintenance
{
    public const string Qdrant = "qdrant";

    /// <summary>A host on the PostgreSQL store, with Qdrant beside it; or, with <paramref name="onQdrant"/>, on Qdrant alone.</summary>
    public static async Task<IngestionApiHost> StartAsync(bool onQdrant = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:7"] = "search.qdrant",
            ["Prism:Rag:Plugins:Catalogue:search.qdrant:Endpoint"] = (await QdrantTestServer.EndpointAsync()).ToString(),

            // The integration tier runs its hosts side by side, and every one of them writes to the same Qdrant.
            ["Prism:Rag:Plugins:Catalogue:search.qdrant:Timeout"] = "00:03:00",
        };
        if (onQdrant)
        {
            settings["Prism:Rag:Plugins:SearchIndex:Provider"] = Qdrant;
        }

        return await IngestionApiHost.StartAsync(
            runsJobs: true,
            realPipeline: true,
            extra: settings,
            plugins: [typeof(PrismRag.Plugins.Search.Qdrant.SearchQdrantPlugin).Assembly],
            postgresSearch: !onQdrant);
    }

    public static ISearchIndexProvider Source(IngestionApiHost host) => host.Host.App.Services.GetRequiredService<ISearchIndexProvider>();

    public static ISearchIndexProvider Target(IngestionApiHost host) => host.Host.App.Services.GetRequiredKeyedService<ISearchIndexProvider>(Qdrant);

    /// <summary>Some text files, each about one thing, so that each is one chunk with a vector of its own.</summary>
    public static IEnumerable<(string Name, byte[] Content)> Files(string prefix, int count) =>
        Enumerable.Range(0, count).Select(index => ($"{prefix}-{index}.txt", System.Text.Encoding.UTF8.GetBytes($"{prefix} note {index}: the {Topic(index)} report of {Guid.CreateVersion7():N}.")));

    /// <summary>A dataset of the team, with the embedding model given, or the scripted one.</summary>
    public static async Task<string> DatasetAsync(PrismRagClient owner, string name, string? model = null)
    {
        var (status, dataset) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name, embeddingModel = model ?? $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        status.Should().Be(HttpStatusCode.Created, dataset.ToString());
        return dataset.GetProperty("id").GetString()!;
    }

    /// <summary>An embedding model whose vectors have the width given: the scripted provider reads it from the name (C2.3).</summary>
    public static Task<string> ModelAsync(PrismRagClient owner, int dimensions)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return Task.FromResult($"main/scripted-embed-{dimensions}");
    }

    /// <summary>Starts an operation and waits for its end; answers the operation as the API shows it.</summary>
    public static async Task<JsonElement> OperateAsync(PrismRagClient client, string path, object body) =>
        await WaitAsync(client, await StartOperationAsync(client, path, body));

    public static async Task<string> StartOperationAsync(PrismRagClient client, string path, object body)
    {
        var (status, accepted) = await IngestionApiHost.SendPatientlyAsync(client, HttpMethod.Post, path, body);
        status.Should().Be(HttpStatusCode.Accepted, accepted.ToString());
        return accepted.GetProperty("operationId").GetString()!;
    }

    public static async Task<JsonElement> WaitAsync(PrismRagClient client, string operation, Func<Task>? meanwhile = null)
    {
        var until = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(5);
        while (true)
        {
            var (status, body) = await IngestionApiHost.SendPatientlyAsync(client, HttpMethod.Get, $"api/v1/operations/{operation}");
            status.Should().Be(HttpStatusCode.OK, body.ToString());
            if (body.GetProperty("status").GetString() != "running")
            {
                return body;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"The operation did not end: {body}");
            }

            if (meanwhile is not null)
            {
                await meanwhile();
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    public static JsonElement Result(JsonElement operation)
    {
        operation.GetProperty("status").GetString().Should().Be("succeeded", operation.ToString());
        return JsonElement.Parse(operation.GetProperty("result").GetString()!).Clone();
    }

    /// <summary>The records of a dataset in a store, by id; none when the collection is not there.</summary>
    public static async Task<Dictionary<string, IndexRecord>> RecordsAsync(ISearchIndexProvider store, string workspace, string dataset, int dimensions = 64)
    {
        var records = new Dictionary<string, IndexRecord>(StringComparer.Ordinal);
        try
        {
            await store.GetStatsAsync(CollectionName.Chunks(dimensions), TestContext.Current.CancellationToken);
        }
        catch (PrismRag.Abstractions.Errors.PermanentPortException)
        {
            return records;
        }

        var scan = new ScanRequest(new IndexScope(TenantId.Parse(workspace), DatasetId.Parse(dataset))) { Fields = FieldSelection.All, IncludeUnavailable = true };
        await foreach (var record in store.GetIndex(CollectionName.Chunks(dimensions)).ScanAsync(scan, TestContext.Current.CancellationToken))
        {
            records[record.Id] = record;
        }

        return records;
    }

    private static string Topic(int index) => (index % 4) switch
    {
        0 => "solar energy",
        1 => "wind turbine",
        2 => "river water",
        _ => "coal mine",
    };
}

[Trait("Category", "Integration")]
[Collection(MaintenanceCollection.Name)]
public sealed class SearchMigrationTests
{
    [Fact]
    public async Task A_migration__copies_every_record_with_its_vector__and_verify_finds_the_two_stores_alike()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();
        var second = await Maintenance.DatasetAsync(owner, "Second");
        await host.UploadFilesAsync(owner, Maintenance.Files("first", 3));
        await host.UploadFilesAsync(owner, Maintenance.Files("second", 2), dataset: second);
        await host.SettledAsync(owner);
        await host.SettledAsync(owner, dataset: second);

        var migrated = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/migrate", new { target = Maintenance.Qdrant }));
        var verified = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/verify", new { target = Maintenance.Qdrant, samples = 2 }));

        long copied = 0;
        foreach (var dataset in new[] { host.Dataset, second })
        {
            var source = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, dataset);
            var target = await Maintenance.RecordsAsync(Maintenance.Target(host), host.Team, dataset);
            source.Should().NotBeEmpty();
            target.Keys.Should().BeEquivalentTo(source.Keys);
            foreach (var (id, record) in source)
            {
                target[id].Vector.ToArray().Should().Equal(record.Vector.ToArray(), (left, right) => Math.Abs(left - right) < 1e-5, "the vectors are copied, not made again");
                target[id].Fields[IndexFields.Text].Should().Be(record.Fields[IndexFields.Text]);
                target[id].Generation.Should().Be(record.Generation);
            }

            copied += source.Count;
        }

        migrated.GetProperty("records").GetInt64().Should().Be(copied);
        migrated.GetProperty("datasets").GetInt32().Should().Be(2);
        migrated.GetProperty("source").GetString().Should().Be("postgres");
        verified.GetProperty("matches").GetBoolean().Should().BeTrue(verified.ToString());
        verified.GetProperty("datasets").EnumerateArray().Should().OnlyContain(dataset => dataset.GetProperty("samples").GetInt32() > 0);

        // A copy whose text changed since is found by the samples, though the counts are the same.
        var first = (await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset)).Keys.Order(StringComparer.Ordinal).First();
        var scope = new IndexScope(TenantId.Parse(host.Team), DatasetId.Parse(host.Dataset));
        await Maintenance.Target(host).GetIndex(CollectionName.Chunks(64)).PatchAsync(scope, Filter.Eq(IndexFields.Id, first), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Text] = "changed in the copy" }), TestContext.Current.CancellationToken);
        var changed = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/verify", new { target = Maintenance.Qdrant, samples = 2 }));
        changed.GetProperty("matches").GetBoolean().Should().BeFalse();
        var mismatched = changed.GetProperty("datasets").EnumerateArray().Single(item => item.GetProperty("datasetId").GetString() == host.Dataset);
        mismatched.GetProperty("sampleMismatches").GetInt32().Should().Be(1);
        mismatched.GetProperty("targetRecords").GetInt64().Should().Be(mismatched.GetProperty("sourceRecords").GetInt64());
    }

    [Fact]
    public async Task An_interrupted_migration__carries_on_from_its_cursor__and_verify_finds_a_record_that_is_missing()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();
        var second = await Maintenance.DatasetAsync(owner, "Second");
        await host.UploadFilesAsync(owner, Maintenance.Files("first", 2));
        await host.UploadFilesAsync(owner, Maintenance.Files("second", 2), dataset: second);
        await host.SettledAsync(owner);
        await host.SettledAsync(owner, dataset: second);

        // A run that stopped after copying the first dataset left its cursor, and nothing of the first dataset in the store, as if it had been lost since.
        await IngestionServer.ScalarAsync(host.Host.Database, $"INSERT INTO search_migrations (target, completed, started_at, updated_at) VALUES ('qdrant', '[\"{DatasetId.Parse(host.Dataset).Value}\"]', now(), now())");
        var resumed = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/migrate", new { target = Maintenance.Qdrant }));
        var notCopied = await Maintenance.RecordsAsync(Maintenance.Target(host), host.Team, host.Dataset);
        var copied = await Maintenance.RecordsAsync(Maintenance.Target(host), host.Team, second);
        var mismatch = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/verify", new { target = Maintenance.Qdrant }));

        resumed.GetProperty("resumed").GetInt32().Should().Be(1);
        resumed.GetProperty("datasets").GetInt32().Should().Be(1);
        notCopied.Should().BeEmpty("the cursor said the first dataset was copied");
        copied.Should().HaveCount((await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, second)).Count);
        mismatch.GetProperty("matches").GetBoolean().Should().BeFalse();
        var first = mismatch.GetProperty("datasets").EnumerateArray().Single(dataset => dataset.GetProperty("datasetId").GetString() == host.Dataset);
        first.GetProperty("targetRecords").GetInt64().Should().Be(0);
        first.GetProperty("sourceRecords").GetInt64().Should().BePositive();

        // The migration finished, so the next one copies every dataset again, and the stores are alike.
        var again = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/migrate", new { target = Maintenance.Qdrant }));
        again.GetProperty("datasets").GetInt32().Should().Be(2);
        Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/verify", new { target = Maintenance.Qdrant })).GetProperty("matches").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_target_that_is_not_another_enabled_store__is_refused()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();

        var (unknown, unknownBody) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/admin/search/migrate", new { target = "elasticsearch" });
        var (same, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/admin/search/verify", new { target = "postgres" });
        var (none, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/admin/search/migrate", new { target = " " });
        var (samples, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/admin/search/verify", new { target = Maintenance.Qdrant, samples = 500 });

        unknown.Should().Be(HttpStatusCode.NotFound);
        unknownBody.GetProperty("code").GetString().Should().Be("search.unknown_target");
        same.Should().Be(HttpStatusCode.Conflict);
        none.Should().Be(HttpStatusCode.BadRequest);
        samples.Should().Be(HttpStatusCode.BadRequest);
    }
}

/// <summary>
/// <c>prism-rag admin search migrate --schema</c> (C7.2) through the API on the PostgreSQL store and on Qdrant: the
/// collection reaches the chunk schema of L03, section 2.1 in place, every record keeps its identifier, generation and
/// vector, and a verification against a copy taken before reports nothing.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MaintenanceCollection.Name)]
public sealed class SearchSchemaMigrationOnStoresTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_migration_of_the_schema__adds_the_fields_in_place__and_every_record_keeps_its_identifier(bool onQdrant)
    {
        await using var host = await Maintenance.StartAsync(onQdrant);
        using var owner = await host.OwnerAsync();
        await host.UploadFilesAsync(owner, Maintenance.Files("schema", 3));
        await host.SettledAsync(owner);
        var store = Maintenance.Source(host);
        var before = await Maintenance.RecordsAsync(store, host.Team, host.Dataset);
        if (!onQdrant)
        {
            Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/migrate", new { target = Maintenance.Qdrant }));
        }

        var migrated = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/migrate", new { schema = true }));
        var after = await Maintenance.RecordsAsync(store, host.Team, host.Dataset);
        var (both, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/admin/search/migrate", new { schema = true, target = Maintenance.Qdrant });

        migrated.GetProperty("store").GetString().Should().Be(onQdrant ? Maintenance.Qdrant : "postgres");
        migrated.GetProperty("collections").EnumerateArray().Should().Contain(collection => collection.GetProperty("collection").GetString() == "chunks_d64" && collection.GetProperty("mode").GetString() == "altered");
        before.Should().NotBeEmpty();
        after.Keys.Should().BeEquivalentTo(before.Keys, "every record keeps its identifier");
        foreach (var (id, record) in before)
        {
            after[id].Generation.Should().Be(record.Generation);
            after[id].Vector.ToArray().Should().Equal(record.Vector.ToArray(), (left, right) => Math.Abs(left - right) < 1e-5);
        }

        await store.EnsureCollectionAsync(ChunkCollection.Spec(64), TestContext.Current.CancellationToken);
        both.Should().Be(HttpStatusCode.BadRequest, "a migration of the schema names no target");
        if (!onQdrant)
        {
            var verified = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/verify", new { target = Maintenance.Qdrant, samples = 3 }));
            verified.GetProperty("matches").GetBoolean().Should().BeTrue($"search verify reports nothing after a migration of the schema: {verified}");
        }
    }
}

[Trait("Category", "Integration")]
[Collection(MaintenanceCollection.Name)]
public sealed class IndexRebuildTests
{
    [Fact]
    public async Task A_dropped_collection__is_rebuilt_from_the_stage_results_and_the_cache__without_a_model_call__with_its_manual_changes()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();
        const int Width = 48;
        var dataset = await Maintenance.DatasetAsync(owner, "Rebuilt", await Maintenance.ModelAsync(owner, Width));
        var documents = await host.UploadFilesAsync(owner, Maintenance.Files("rebuilt", 2), dataset: dataset);
        await host.SettledAsync(owner, dataset: dataset);
        var document = documents.Values.First();
        var (_, chunks) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/chunks");
        var chunk = chunks.GetProperty("items")[0].GetProperty("id").GetString();
        var (edited, editBody) = await IngestionApiHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{dataset}/documents/{document}/chunks/{chunk}", new { text = "A chunk changed by hand about tidal power." });
        edited.Should().Be(HttpStatusCode.OK, editBody.ToString());
        var before = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, dataset, Width);
        var calls = HashEmbeddingGenerator.CallsFor(Width);

        await Maintenance.Source(host).DropCollectionAsync(CollectionName.Chunks(Width), TestContext.Current.CancellationToken);
        var rebuilt = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/rebuild", new { datasetIds = new[] { dataset } }));
        var settled = await host.SettledAsync(owner, dataset: dataset);
        var after = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, dataset, Width);

        rebuilt.GetProperty("documents").GetInt32().Should().Be(2);
        rebuilt.GetProperty("datasets").GetInt32().Should().Be(1);
        settled.Values.Should().OnlyContain(item => item.GetProperty("status").GetString() == "succeeded");
        after.Should().HaveCount(before.Count);
        HashEmbeddingGenerator.CallsFor(Width).Should().Be(calls, "every vector came from the embedding cache");
        after.Values.Should().ContainSingle(record => (string?)record.Fields[IndexFields.Text] == "A chunk changed by hand about tidal power.")
            .Which.Fields[IndexFields.IsManual].Should().Be(true);
        after.Values.Should().OnlyContain(record => record.Generation == 2, "each document was built again as a generation of its own");
        var (_, view) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/chunks");
        view.GetProperty("items").EnumerateArray().Should().Contain(item => item.GetProperty("text").GetString() == "A chunk changed by hand about tidal power." && item.GetProperty("manual").GetBoolean());
    }

    /// <summary>
    /// D-R1-06: before WP-9.9 the Qdrant store matched no document id written as the platform writes it, so the deletes of
    /// a document's removal and of a generation's retirement or abandonment removed nothing, and search went on showing
    /// those records. The test writes them back into a Qdrant collection, as such a collection still holds them, and the
    /// rebuild removes them.
    /// </summary>
    [Fact]
    public async Task On_Qdrant__the_records_a_delete_missed__of_a_removed_document_and_of_other_generations__go_with_a_rebuild()
    {
        await using var host = await Maintenance.StartAsync(onQdrant: true);
        using var owner = await host.OwnerAsync();
        const int Width = 40;
        var store = Maintenance.Source(host);
        var dataset = await Maintenance.DatasetAsync(owner, "Kept from before the fix", await Maintenance.ModelAsync(owner, Width));
        var documents = await host.UploadFilesAsync(owner, Maintenance.Files("kept", 3), dataset: dataset);
        await host.SettledAsync(owner, dataset: dataset);
        var before = await Maintenance.RecordsAsync(store, host.Team, dataset, Width);
        var (kept, removed) = (DocumentId.Parse(documents["kept-0.txt"]), DocumentId.Parse(documents["kept-1.txt"]));
        var (deleted, deleteBody) = await IngestionApiHost.SendPatientlyAsync(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/documents/{removed}");
        deleted.Should().Be(HttpStatusCode.NoContent, deleteBody.ToString());

        // What a collection written before the fix holds: the removed document's records, a generation the kept document
        // replaced, and one it abandoned.
        var orphans = before.Values.Where(record => record.Document == removed).ToList();
        var kept0 = before.Values.Where(record => record.Document == kept).ToList();
        var index = store.GetIndex(CollectionName.Chunks(Width));
        await index.UpsertAsync(
            [
                .. orphans,
                .. kept0.Select(record => record with { Id = $"{record.Id}-replaced", Generation = record.Generation - 1 }),
                .. kept0.Select(record => record with { Id = $"{record.Id}-abandoned", Generation = record.Generation + 1 }),
            ],
            TestContext.Current.CancellationToken);
        var stale = await Maintenance.RecordsAsync(store, host.Team, dataset, Width);
        var orphanText = (string)orphans.Should().ContainSingle().Which.Fields[IndexFields.Text]!;
        var (_, served) = await IngestionApiHost.SendPatientlyAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = orphanText, datasets = new[] { dataset }, settings = new { keywordWeight = 1.0, similarityThreshold = 0.0 } });

        var rebuilt = Maintenance.Result(await Maintenance.OperateAsync(owner, "api/v1/admin/search/rebuild", new { datasetIds = new[] { dataset } }));
        var settled = await host.SettledAsync(owner, dataset: dataset);
        var after = await Maintenance.RecordsAsync(store, host.Team, dataset, Width);
        var (_, answer) = await IngestionApiHost.SendPatientlyAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = orphanText, datasets = new[] { dataset }, settings = new { keywordWeight = 1.0, similarityThreshold = 0.0 } });

        store.Key.Should().Be(Maintenance.Qdrant);
        stale.Should().HaveCount(before.Count + kept0.Count * 2);
        served.GetProperty("chunks").EnumerateArray().Should().Contain(chunk => chunk.GetProperty("document").GetString() == removed.ToString(), "search showed the removed document's records the delete missed");
        settled.Values.Should().OnlyContain(item => item.GetProperty("status").GetString() == "succeeded");
        after.Values.Should().NotContain(record => record.Document == removed, "the removed document's records went");
        answer.GetProperty("chunks").EnumerateArray().Should().NotContain(chunk => chunk.GetProperty("document").GetString() == removed.ToString());
        after.Values.GroupBy(record => record.Document).Should().OnlyContain(group => group.Select(record => record.Generation).Distinct().Count() == 1, "each document keeps the generation the rebuild made active, and no other");
        after.Values.Select(record => record.Document).Distinct().Should().HaveCount(2);
        after.Should().HaveCount(before.Count - orphans.Count);
        rebuilt.GetProperty("removed").GetInt32().Should().Be(2, "the removed document's records and the kept document's other generations went");
    }
}

[Trait("Category", "Integration")]
[Collection(MaintenanceCollection.Name)]
public sealed class ReembedDatasetTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Search_answers_from_the_old_vectors_throughout__then_every_document_and_the_dataset_switch_at_once()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();
        var model = await Maintenance.ModelAsync(owner, 32);
        var documents = await host.UploadFilesAsync(owner, Maintenance.Files("reembed", 3));
        await host.SettledAsync(owner);
        var old = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset);
        var (_, before) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "solar energy report", datasets = new[] { host.Dataset } });
        before.GetProperty("chunks").EnumerateArray().Should().NotBeEmpty(before.ToString());

        var operation = await Maintenance.StartOperationAsync(owner, $"api/v1/datasets/{host.Dataset}/reembed", new { model });
        var again = await Maintenance.StartOperationAsync(owner, $"api/v1/datasets/{host.Dataset}/reembed", new { model });
        var (missing, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{DatasetId.New()}/reembed", new { model });
        var (invalid, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/reembed", new { model = "not a model reference" });
        var (parse, parseBody) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:parse", new { documentIds = documents.Values.Take(1) });
        var (retry, retryBody) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:retry", new { documentIds = documents.Values.Take(1) });
        var searches = 0;
        var ended = await Maintenance.WaitAsync(owner, operation, async () =>
        {
            var (status, answer) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "solar energy report", datasets = new[] { host.Dataset } });
            status.Should().Be(HttpStatusCode.OK, answer.ToString());
            answer.GetProperty("chunks").EnumerateArray().Should().NotBeEmpty($"search keeps answering while the dataset is embedded again: {answer}");
            searches++;
        });
        var result = Maintenance.Result(ended);
        var (_, dataset) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}");
        var fresh = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset, 32);
        var stale = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset);
        var (searched, after) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "solar energy report", datasets = new[] { host.Dataset } });

        again.Should().Be(operation, "asking again while the re-embedding runs answers the operation that runs");
        missing.Should().Be(HttpStatusCode.NotFound);
        invalid.Should().Be(HttpStatusCode.BadRequest);
        parse.Should().Be(HttpStatusCode.Conflict, "a dataset being embedded again parses nothing");
        parseBody.GetProperty("code").GetString().Should().Be("ingestion.reembedding");
        retry.Should().Be(HttpStatusCode.Conflict, "nor does it retry a run");
        retryBody.GetProperty("code").GetString().Should().Be("ingestion.reembedding");
        searches.Should().BePositive();
        result.GetProperty("documents").GetInt32().Should().Be(3);
        result.GetProperty("dimensions").GetInt32().Should().Be(32);
        ended.GetProperty("progress").GetInt32().Should().Be(100);
        ended.GetProperty("message").GetString().Should().Contain("Embedded 3 of 3");
        dataset.GetProperty("embeddingModel").GetString().Should().Be(model);
        fresh.Should().HaveCount(old.Count);
        fresh.Values.Should().OnlyContain(record => record.Generation == 1 && record.Vector.Length == 32, "each document keeps its generation, and its vectors move to the collection of the new width");
        stale.Should().BeEmpty("the old records go once the dataset has switched");
        searched.Should().Be(HttpStatusCode.OK);
        after.GetProperty("chunks").EnumerateArray().Should().NotBeEmpty("search reads the new vectors with the new model");
        var (parsedAgain, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:parse", new { documentIds = documents.Values.Take(1) });
        parsedAgain.Should().Be(HttpStatusCode.Accepted, "the dataset parses again once the re-embedding is done");
    }

    [Fact]
    public async Task A_model_of_the_same_width__builds_a_generation_beside_the_active_one__and_switches_it_with_the_model()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();
        var model = await Maintenance.ModelAsync(owner, 64);
        var documents = await host.UploadFilesAsync(owner, Maintenance.Files("twin", 2));
        await host.SettledAsync(owner);
        var (_, chunks) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/documents/{documents.Values.First()}/chunks");
        var chunk = chunks.GetProperty("items")[0].GetProperty("id").GetString();
        await IngestionApiHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/datasets/{host.Dataset}/documents/{documents.Values.First()}/chunks/{chunk}", new { text = "Edited by hand before the new model." });
        var old = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset);

        var result = Maintenance.Result(await Maintenance.OperateAsync(owner, $"api/v1/datasets/{host.Dataset}/reembed", new { model }));
        var after = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset);
        var (_, dataset) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}");
        var (_, view) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/documents/{documents.Values.First()}/chunks");

        result.GetProperty("documents").GetInt32().Should().Be(2);
        dataset.GetProperty("embeddingModel").GetString().Should().Be(model);
        after.Should().HaveCount(old.Count);
        after.Values.Should().OnlyContain(record => record.Generation == 2, "the old generation's records went once the new one was active");
        after.Values.Should().ContainSingle(record => (string?)record.Fields[IndexFields.Text] == "Edited by hand before the new model.");
        view.GetProperty("items").EnumerateArray().Should().Contain(item => item.GetProperty("text").GetString() == "Edited by hand before the new model." && item.GetProperty("manual").GetBoolean(), "the manual change is kept with the new generation");
    }

    [Fact]
    public async Task A_failure_mid_way__leaves_search_on_the_old_model__and_asking_again_carries_the_work_on()
    {
        await using var host = await Maintenance.StartAsync();
        using var owner = await host.OwnerAsync();
        var model = await Maintenance.ModelAsync(owner, 24);
        var documents = await host.UploadFilesAsync(owner, Maintenance.Files("resumed", 2));
        await host.SettledAsync(owner);
        var old = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset);

        // The chunks of the last document, as the re-embedding reads them, are away for a while.
        var blobs = host.Host.App.Services.GetRequiredService<IBlobStore>();
        var stageResult = (string)(await IngestionServer.ScalarAsync(
            host.Host.Database,
            "SELECT stage_results ->> (jsonb_array_length(stage_results) - 1) FROM document_generations WHERE document_id = ANY(@documents) AND state = 'Active' ORDER BY document_id DESC LIMIT 1",
            ("documents", documents.Values.Select(id => DocumentId.Parse(id).Value).ToArray())))!;
        var key = BlobKey.Parse(stageResult);
        using var kept = new MemoryStream();
        await using (var stream = await blobs.OpenReadAsync(key, null, Cancellation))
        {
            await stream.CopyToAsync(kept, Cancellation);
        }

        await blobs.DeleteAsync(key, Cancellation);
        var failed = await Maintenance.WaitAsync(owner, await Maintenance.StartOperationAsync(owner, $"api/v1/datasets/{host.Dataset}/reembed", new { model }));
        var (_, during) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}");
        var stillOld = await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset);
        var (other, _) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/reembed", new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });

        await blobs.PutAsync(key, new MemoryStream(kept.ToArray()), new BlobPutOptions { ContentType = "application/x-prismrag-stage+br" }, Cancellation);
        var carried = await Maintenance.WaitAsync(owner, await Maintenance.StartOperationAsync(owner, $"api/v1/datasets/{host.Dataset}/reembed", new { model }));
        var (_, done) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}");

        failed.GetProperty("status").GetString().Should().Be("failed");
        failed.GetProperty("errorMessage").GetString().Should().Contain("cannot be read");
        during.GetProperty("embeddingModel").GetString().Should().Be($"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}");
        stillOld.Keys.Should().BeEquivalentTo(old.Keys, "search reads the old records until the switch");
        other.Should().Be(HttpStatusCode.Conflict, "an unfinished re-embedding is carried on with its own model");
        carried.GetProperty("kind").GetString().Should().Be("dataset.reembed");
        Maintenance.Result(carried).GetProperty("documents").GetInt32().Should().Be(2);
        done.GetProperty("embeddingModel").GetString().Should().Be(model);
        (await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset, 24)).Should().HaveCount(old.Count);
        (await Maintenance.RecordsAsync(Maintenance.Source(host), host.Team, host.Dataset)).Should().BeEmpty();
    }
}
