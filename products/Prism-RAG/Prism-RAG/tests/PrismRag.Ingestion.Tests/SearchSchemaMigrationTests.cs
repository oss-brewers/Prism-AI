using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Maintenance;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// <c>prism-rag admin search migrate --schema</c> (C7.2; RAG-OPS-4, RAG-PLT-8): a chunk collection of the schema before
/// C7.2, without <c>acl_documents</c>, <c>entity_type</c>, <c>level</c> and <c>source_documents</c>, reaches the schema of
/// L03, section 2.1. A store that adds fields in place has them added; a store that cannot has the collection rebuilt
/// under its name from its own records, and a rebuild that stopped carries on where it was. Every record keeps its
/// identifier, its generation, its text and its vector, and the comparison of <c>search verify</c> with a copy taken before
/// the migration reports nothing.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SearchSchemaMigrationTests
{
    private const int Width = 4;

    private static readonly string[] _added = [IndexFields.AclDocuments, IndexFields.EntityType, IndexFields.Level, IndexFields.SourceDocuments];

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static CollectionName Chunks => CollectionName.Chunks(Width);

    /// <summary>The chunk collection as it was before C7.2.</summary>
    private static CollectionSpec OldSpec => new(Chunks, [.. ChunkCollection.Spec(Width).Fields.Where(candidate => !_added.Contains(candidate.Name))]);

    [Fact]
    public void The_chunk_schema__holds_every_field_of_L03__and_no_sparse_vector()
    {
        var spec = ChunkCollection.Spec(Width);

        spec.Fields.Select(field => field.Name).Should().Contain(
            [
                IndexFields.Kind, IndexFields.ChunkId, IndexFields.ParentId, IndexFields.Text, IndexFields.Title, IndexFields.Summary, IndexFields.Keywords,
                IndexFields.Questions, IndexFields.HeadingPath, IndexFields.Tags, IndexFields.TagFeatures, IndexFields.Pages, IndexFields.Positions,
                IndexFields.Ordinal, IndexFields.TokenCount, IndexFields.Metadata, IndexFields.Language, IndexFields.SourceUrl, IndexFields.ImageRef,
                IndexFields.Priority, IndexFields.Share, IndexFields.Available, IndexFields.IsManual, IndexFields.AclPrincipals, IndexFields.AclDocuments,
                IndexFields.EntityType, IndexFields.Level, IndexFields.SourceDocuments, IndexFields.UpdatedAt, IndexFields.Vector,
            ]);
        spec.FindField(IndexFields.AclDocuments).Should().BeEquivalentTo(FieldSpec.Keyword(IndexFields.AclDocuments, isArray: true));
        spec.FindField(IndexFields.SourceDocuments).Should().BeEquivalentTo(FieldSpec.Keyword(IndexFields.SourceDocuments, isArray: true));
        spec.FindField(IndexFields.EntityType).Should().BeEquivalentTo(FieldSpec.Keyword(IndexFields.EntityType));
        spec.FindField(IndexFields.Level).Should().BeEquivalentTo(FieldSpec.Integer(IndexFields.Level));
        spec.Fields.Should().NotContain(field => field.Type == FieldType.SparseVector, "no pipeline writes or reads a sparse vector (C7.2)");
    }

    [Fact]
    public async Task A_store_that_adds_fields__has_them_added_in_place__and_every_record_keeps_its_identifier()
    {
        var store = new InMemorySearchIndexProvider();
        var records = await SeedAsync(store);
        var copy = await CopyAsync(records);

        var result = await new SearchSchemaMigrator(store, new Cursors(), _clock).MigrateAsync([Width], Cancellation);

        result.Store.Should().Be(store.Key);
        result.Collections.Should().Equal(new CollectionSchemaMigration(Chunks.Value, CollectionSchemaMigration.Altered, 0));
        await SameRecordsAsync(store, records);
        await VerifiesAsync(copy, store, records);
        await NewFieldsFilterAsync(store);
    }

    [Fact]
    public async Task A_store_that_cannot_add_fields__has_the_collection_rebuilt_under_its_name__and_every_record_keeps_its_identifier()
    {
        var store = new InMemorySearchIndexProvider(SearchCapabilities.AddFields);
        var records = await SeedAsync(store);
        var copy = await CopyAsync(records);
        await FluentActions.Awaiting(() => store.EnsureCollectionAsync(ChunkCollection.Spec(Width), Cancellation)).Should().ThrowAsync<CapabilityNotSupportedException>("the store cannot add the fields in place");
        var cursors = new Cursors();

        var result = await new SearchSchemaMigrator(store, cursors, _clock).MigrateAsync([Width], Cancellation);
        var again = await new SearchSchemaMigrator(store, cursors, _clock).MigrateAsync([Width], Cancellation);

        result.Collections.Should().Equal(new CollectionSchemaMigration(Chunks.Value, CollectionSchemaMigration.Rebuilt, records.Count));
        again.Collections.Should().Equal([new CollectionSchemaMigration(Chunks.Value, CollectionSchemaMigration.Current, 0)], "the rebuilt collection holds every field");
        (await store.ListCollectionsAsync(Cancellation)).Should().Equal([Chunks], "the staging collection is dropped once the records are back");
        await SameRecordsAsync(store, records);
        await VerifiesAsync(copy, store, records);
        await NewFieldsFilterAsync(store);
    }

    [Theory]
    [InlineData("next_chunks_d4", 1)]
    [InlineData("next_chunks_d4", 3)]
    [InlineData("chunks_d4", 1)]
    [InlineData("chunks_d4", 2)]
    public async Task A_rebuild_that_stopped__carries_on_where_it_was__and_loses_no_record(string failingCollection, int failingWrite)
    {
        // The rebuild stops on the given write into the staging copy (copying out) or into the collection (copying back).
        var inner = new InMemorySearchIndexProvider(SearchCapabilities.AddFields);
        var records = await SeedAsync(inner);
        var copy = await CopyAsync(records);
        var store = new FailingStore(inner, new CollectionName(failingCollection), failingWrite);
        var cursors = new Cursors();

        await FluentActions.Awaiting(() => new SearchSchemaMigrator(store, cursors, _clock).MigrateAsync([Width], Cancellation)).Should().ThrowAsync<TransientPortException>();
        var resumed = await new SearchSchemaMigrator(store, cursors, _clock).MigrateAsync([Width], Cancellation);

        resumed.Collections.Should().Equal(new CollectionSchemaMigration(Chunks.Value, CollectionSchemaMigration.Rebuilt, records.Count));
        cursors.Find($"schema:{Chunks}:copy")!.FinishedAt.Should().NotBeNull();
        cursors.Find($"schema:{Chunks}:back")!.FinishedAt.Should().NotBeNull();
        (store.WritesBeforeFailure + store.WritesAfterFailure).Should().Be(2 * DatasetCount + 1, "each dataset is written once out and once back, and only the write that failed is done again");
        (await inner.ListCollectionsAsync(Cancellation)).Should().Equal([Chunks]);
        await SameRecordsAsync(inner, records);
        await VerifiesAsync(copy, inner, records);
    }

    [Fact]
    public async Task A_store_that_cannot_list_its_collections__migrates_the_chunk_collections_of_the_widths_of_the_datasets()
    {
        var inner = new InMemorySearchIndexProvider();
        var records = await SeedAsync(inner);
        var store = new FailingStore(inner, new CollectionName("unused_d1"), int.MaxValue) { Lists = false };

        var result = await new SearchSchemaMigrator(store, new Cursors(), _clock).MigrateAsync([Width, 8], Cancellation);

        result.Collections.Should().Equal([new CollectionSchemaMigration(Chunks.Value, CollectionSchemaMigration.Altered, 0)], "a width with no collection has nothing to migrate");
        await SameRecordsAsync(inner, records);
    }

    [Fact]
    public async Task The_memory_collections__are_brought_to_their_schema_too()
    {
        var store = new InMemorySearchIndexProvider();
        await store.EnsureCollectionAsync(new CollectionSpec(CollectionName.Memory(Width), [.. MemoryCollection.Spec(Width).Fields.Where(field => field.Name != IndexFields.Forgotten)]), Cancellation);

        var result = await new SearchSchemaMigrator(store, new Cursors(), _clock).MigrateAsync([], Cancellation);

        result.Collections.Should().Equal(new CollectionSchemaMigration(CollectionName.Memory(Width).Value, CollectionSchemaMigration.Altered, 0));
        await store.EnsureCollectionAsync(MemoryCollection.Spec(Width), Cancellation);
    }

    private const int DatasetCount = 3;

    // Records of three datasets of two tenants in a collection of the old schema: chunks of two generations, a parent, a
    // switched-off chunk, and compiled records of dataset scope (no document) written before the fields existed.
    private async Task<IReadOnlyList<IndexRecord>> SeedAsync(ISearchIndexProvider store)
    {
        await store.EnsureCollectionAsync(OldSpec, Cancellation);
        var (tenant, other) = (TenantId.New(), TenantId.New());
        var scopes = new[] { new IndexScope(tenant, DatasetId.New()), new IndexScope(tenant, DatasetId.New()), new IndexScope(other, DatasetId.New()) };
        var records = new List<IndexRecord>();
        foreach (var (scope, position) in scopes.Select((scope, position) => (scope, position)))
        {
            var document = DocumentId.New();
            for (var ordinal = 0; ordinal < 4 + position; ordinal++)
            {
                records.Add(Chunk(scope, document, ordinal, generation: 1 + (ordinal % 2), available: ordinal != 2));
            }

            records.Add(new IndexRecord
            {
                Id = $"entity-{position}",
                Workspace = scope.Workspace,
                Dataset = scope.Datasets[0],
                Generation = 0,
                Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Kind] = "entity", [IndexFields.ChunkId] = $"entity/{position}", [IndexFields.Title] = "Ada", [IndexFields.Text] = "A person.", [IndexFields.Available] = true },
                Vector = new float[] { 0, 1, 0, position },
            });
        }

        await store.GetIndex(Chunks).UpsertAsync(records, Cancellation);
        return records;
    }

    private static IndexRecord Chunk(IndexScope scope, DocumentId document, int ordinal, int generation, bool available) => new()
    {
        Id = $"{scope.Datasets[0].Value:N}-{ordinal}",
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Document = document,
        Generation = generation,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = "text",
            [IndexFields.ChunkId] = $"chunk-{ordinal}",
            [IndexFields.Ordinal] = ordinal,
            [IndexFields.Text] = $"chunk {ordinal} of {document}",
            [IndexFields.Available] = available,
            [IndexFields.Tags] = new[] { "leave" },
        },
        Vector = new float[] { 1, ordinal, generation, 0 },
    };

    // Another store holding what the migrated one held before, as a migration between stores would have copied it.
    private static async Task<InMemorySearchIndexProvider> CopyAsync(IReadOnlyList<IndexRecord> records)
    {
        var copy = new InMemorySearchIndexProvider();
        await copy.EnsureCollectionAsync(OldSpec, Cancellation);
        await copy.GetIndex(Chunks).UpsertAsync(records, Cancellation);
        return copy;
    }

    private static async Task SameRecordsAsync(ISearchIndexProvider store, IReadOnlyList<IndexRecord> records)
    {
        var index = store.GetIndex(Chunks);
        foreach (var expected in records)
        {
            var actual = await index.GetAsync(new IndexScope(expected.Workspace, expected.Dataset), expected.Id, FieldSelection.All, Cancellation);
            actual.Should().NotBeNull($"the record {expected.Id} keeps its identifier");
            actual!.Generation.Should().Be(expected.Generation);
            actual.Document.Should().Be(expected.Document);
            actual.Fields.Should().BeEquivalentTo(expected.Fields);
            actual.Vector.ToArray().Should().Equal(expected.Vector.ToArray());
        }

        (await store.GetStatsAsync(Chunks, Cancellation)).RecordCount.Should().Be(records.Count);
    }

    // search verify: each dataset's count in both stores, and samples read back from the migrated store by their ids.
    private static async Task VerifiesAsync(ISearchIndexProvider before, ISearchIndexProvider after, IReadOnlyList<IndexRecord> records)
    {
        foreach (var scope in records.Select(record => new IndexScope(record.Workspace, record.Dataset)).Distinct())
        {
            var verification = await SearchMaintenance.CompareAsync(before, after, Chunks, scope, SearchVerificationRequest.MaximumSamples, Cancellation);
            verification.Matches.Should().BeTrue($"search verify reports nothing for {scope.Datasets[0]} after the migration: {verification}");
            verification.Samples.Should().BeGreaterThan(0);
        }
    }

    private static async Task NewFieldsFilterAsync(ISearchIndexProvider store)
    {
        var scope = new IndexScope(TenantId.New(), DatasetId.New());
        var source = DocumentId.New().ToString();
        await store.GetIndex(Chunks).UpsertAsync(
            [
                new IndexRecord
                {
                    Id = "wiki",
                    Workspace = scope.Workspace,
                    Dataset = scope.Datasets[0],
                    Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        [IndexFields.Kind] = "wiki", [IndexFields.Text] = "A page.", [IndexFields.Available] = true,
                        [IndexFields.SourceDocuments] = new[] { source }, [IndexFields.AclDocuments] = new[] { source }, [IndexFields.Level] = 1L, [IndexFields.EntityType] = "page",
                    },
                    Vector = new float[] { 0, 0, 1, 0 },
                },
            ],
            Cancellation);

        foreach (var filter in new[] { Filter.Eq(IndexFields.AclDocuments, source), Filter.Eq(IndexFields.SourceDocuments, source), Filter.Eq(IndexFields.Level, 1), Filter.Eq(IndexFields.EntityType, "page") })
        {
            var found = new List<string>();
            await foreach (var record in store.GetIndex(Chunks).ScanAsync(new ScanRequest(scope) { Filter = filter }, Cancellation))
            {
                found.Add(record.Id);
            }

            found.Should().Equal(["wiki"], $"the migrated collection filters on {filter}");
        }

        await store.EnsureCollectionAsync(ChunkCollection.Spec(Width), Cancellation);
    }

    /// <summary>The cursors in memory, as the module's table keeps them.</summary>
    private sealed class Cursors : ISearchMigrationCursors
    {
        private readonly Dictionary<string, SearchMigration> _rows = new(StringComparer.Ordinal);

        public SearchMigration? Find(string key) => _rows.GetValueOrDefault(key);

        public Task<SearchMigration?> FindAsync(string key, CancellationToken cancellationToken) => Task.FromResult(Find(key));

        public Task<SearchMigration> StartAsync(string key, CancellationToken cancellationToken)
        {
            var row = new SearchMigration { Target = key, StartedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch };
            _rows.Add(key, row);
            return Task.FromResult(row);
        }

        public Task SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken cancellationToken)
        {
            _rows.Remove(key);
            return Task.CompletedTask;
        }
    }

    /// <summary>A store that fails once, on a given write into a given collection, and can pretend it cannot list its collections.</summary>
    private sealed class FailingStore(InMemorySearchIndexProvider inner, CollectionName failing, int failingWrite) : ISearchIndexProvider
    {
        private int _writes;
        private bool _failed;

        public bool Lists { get; init; } = true;

        public int WritesBeforeFailure { get; private set; }

        public int WritesAfterFailure { get; private set; }

        public string Key => inner.Key;

        public SearchCapabilities Capabilities => inner.Capabilities;

        public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken) => inner.EnsureCollectionAsync(spec, cancellationToken);

        public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken) => inner.DropCollectionAsync(name, cancellationToken);

        public ISearchIndex GetIndex(CollectionName name) => new Index(this, name, inner.GetIndex(name));

        public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken) => inner.GetStatsAsync(name, cancellationToken);

        public Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken) =>
            Lists ? inner.ListCollectionsAsync(cancellationToken) : throw new CapabilityNotSupportedException(Key, nameof(ListCollectionsAsync));

        private void Written(CollectionName name)
        {
            if (_failed)
            {
                WritesAfterFailure++;
                return;
            }

            WritesBeforeFailure++;
            if (name == failing && ++_writes == failingWrite)
            {
                _failed = true;
                throw new TransientPortException($"The store went away on write {failingWrite} into {name}.");
            }
        }

        private sealed class Index(FailingStore store, CollectionName name, ISearchIndex inner) : ISearchIndex
        {
            public Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
            {
                if (records.Count > 0)
                {
                    store.Written(name);
                }

                return inner.UpsertAsync(records, cancellationToken);
            }

            public Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken) => inner.DeleteAsync(scope, filter, cancellationToken);

            public Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken) => inner.PatchAsync(scope, filter, patch, cancellationToken);

            public Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken) => inner.GetAsync(scope, recordId, fields, cancellationToken);

            public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken) => inner.SearchAsync(request, cancellationToken);

            public IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, CancellationToken cancellationToken) => inner.ScanAsync(request, cancellationToken);

            public Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken) => inner.FacetAsync(request, cancellationToken);

            public Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken) => inner.CountScopesAsync(tenant, cancellationToken);
        }
    }
}
