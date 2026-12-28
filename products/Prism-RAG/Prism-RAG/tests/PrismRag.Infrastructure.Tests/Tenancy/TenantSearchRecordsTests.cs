using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.Tenancy;

/// <summary>
/// A tenant's records in the search store, found and removed whichever datasets the platform's rows still name (L09,
/// section 9; C7.2): the tenant erasure's index erasers remove them and its completeness check looks for them, in every
/// collection of a family, a schema migration's staging copy included, and in no other tenant's records.
/// </summary>
[Trait("Category", "Unit")]
public sealed class TenantSearchRecordsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_tenants_records__in_every_collection_of_the_family__are_found_by_dataset__and_another_tenants_are_not()
    {
        var (store, tenant, _, gone) = await SeedAsync();

        var chunks = await TenantSearchRecords.FindAsync(store, TenantSearchRecords.Chunks, tenant, Cancellation);
        var memory = await TenantSearchRecords.FindAsync(store, TenantSearchRecords.Memory, tenant, Cancellation);

        chunks.Should().NotBeNull();
        chunks!.Select(found => (found.Collection.Value, found.Records)).Should().BeEquivalentTo([("chunks_d4", 3L), ("chunks_d8", 1L), ("next_chunks_d4", 1L)]);
        chunks.Single(found => found.Collection == CollectionName.Chunks(4)).Scopes.Should().Contain(new ScopeRecordCount(tenant, gone, 2), "a dataset whose rows are gone is found by the store's own count");
        chunks.SelectMany(found => found.Scopes).Should().OnlyContain(scope => scope.Tenant == tenant);
        memory!.Select(found => found.Collection).Should().Equal([CollectionName.Memory(4)]);
        (await TenantSearchRecords.FindAsync(store, TenantSearchRecords.Chunks, TenantId.New(), Cancellation)).Should().BeEmpty();
    }

    [Fact]
    public async Task Erasing__removes_every_record_of_the_tenant_in_the_family__and_can_run_again()
    {
        var (store, tenant, other, _) = await SeedAsync();

        var removed = await TenantSearchRecords.EraseAsync(store, TenantSearchRecords.Chunks, tenant, Cancellation);
        var again = await TenantSearchRecords.EraseAsync(store, TenantSearchRecords.Chunks, tenant, Cancellation);

        removed.Should().Be(5);
        again.Should().Be(0);
        (await TenantSearchRecords.FindAsync(store, TenantSearchRecords.Chunks, tenant, Cancellation)).Should().BeEmpty();
        (await TenantSearchRecords.FindAsync(store, TenantSearchRecords.Memory, tenant, Cancellation)).Should().ContainSingle("the memory family is the memory module's to erase");
        (await store.GetIndex(CollectionName.Chunks(4)).CountScopesAsync(other, Cancellation)).Should().ContainSingle().Which.Records.Should().Be(1);
    }

    [Fact]
    public async Task A_store_that_cannot_list_its_collections_or_count_across_datasets__answers_null()
    {
        var store = new Unlisted();

        (await TenantSearchRecords.FindAsync(store, TenantSearchRecords.Chunks, TenantId.New(), Cancellation)).Should().BeNull();
        (await TenantSearchRecords.EraseAsync(store, TenantSearchRecords.Chunks, TenantId.New(), Cancellation)).Should().BeNull();
    }

    [Theory]
    [InlineData("chunks_d1024", "chunks", true)]
    [InlineData("next_chunks_d1024", "chunks", true)]
    [InlineData("memory_d4", "chunks", false)]
    [InlineData("memory_d4", "memory", true)]
    [InlineData("chunks_extra_d4", "chunks", false)]
    [InlineData("tck_schema_d4", "chunks", false)]
    public void A_collection_is_of_a_family__by_its_name(string name, string family, bool expected) =>
        TenantSearchRecords.IsOfFamily(new CollectionName(name), family).Should().Be(expected);

    // A tenant with records in two chunk collections (one of a dataset whose rows are gone), a staging copy and a memory
    // collection, and another tenant with a record in the same collection.
    private static async Task<(InMemorySearchIndexProvider Store, TenantId Tenant, TenantId Other, DatasetId Gone)> SeedAsync()
    {
        var store = new InMemorySearchIndexProvider();
        var (tenant, other) = (TenantId.New(), TenantId.New());
        var (live, gone) = (DatasetId.New(), DatasetId.New());
        foreach (var spec in new[] { ChunkCollection.Spec(4), ChunkCollection.Spec(8), new CollectionSpec(new CollectionName("next_chunks_d4"), ChunkCollection.Spec(4).Fields), MemoryCollection.Spec(4) })
        {
            await store.EnsureCollectionAsync(spec, Cancellation);
        }

        await store.GetIndex(CollectionName.Chunks(4)).UpsertAsync([Record(tenant, live, "a", 4), Record(tenant, gone, "b", 4), Record(tenant, gone, "c", 4), Record(other, DatasetId.New(), "a", 4)], Cancellation);
        await store.GetIndex(CollectionName.Chunks(8)).UpsertAsync([Record(tenant, gone, "d", 8)], Cancellation);
        await store.GetIndex(new CollectionName("next_chunks_d4")).UpsertAsync([Record(tenant, gone, "b", 4)], Cancellation);
        await store.GetIndex(CollectionName.Memory(4)).UpsertAsync([Record(tenant, DatasetId.New(), "m", 4)], Cancellation);
        return (store, tenant, other, gone);
    }

    private static IndexRecord Record(TenantId tenant, DatasetId dataset, string id, int width) => new()
    {
        Id = id,
        Workspace = tenant,
        Dataset = dataset,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Kind] = "text", [IndexFields.Text] = id, [IndexFields.Available] = true },
        Vector = new float[width],
    };

    /// <summary>A store written before C7.2: it lists no collections and counts nothing across datasets.</summary>
    private sealed class Unlisted : ISearchIndexProvider
    {
        public string Key => "unlisted";

        public SearchCapabilities Capabilities => SearchCapabilities.None;

        public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken) => Task.CompletedTask;

        public ISearchIndex GetIndex(CollectionName name) => throw new CapabilityNotSupportedException(Key, nameof(GetIndex));

        public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken) => Task.FromResult(new CollectionStats(0));
    }
}
