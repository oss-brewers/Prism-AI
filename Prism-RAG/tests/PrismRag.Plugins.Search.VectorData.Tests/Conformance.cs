using CommunityToolkit.VectorData.InMemory;
using CommunityToolkit.VectorData.PgVector;
using Microsoft.Extensions.VectorData;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Search.VectorData.Tests;

/// <summary>The store over a connector, with some capabilities masked if asked.</summary>
public abstract class VectorDataSearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    private VectorStore? _store;
    private VectorDataSearchIndexProvider? _provider;

    public override ISearchIndexProvider Provider => _provider!;

    public override async ValueTask InitializeAsync()
    {
        _store = await CreateStoreAsync();
        _provider = new VectorDataSearchIndexProvider(new VectorDataSearchOptions(), _store, masked);
    }

    public override async ValueTask DisposeAsync()
    {
        _provider?.Dispose();
        _store?.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private protected abstract Task<VectorStore> CreateStoreAsync();
}

/// <summary>The in-memory connector: the records in the memory of the test process.</summary>
public abstract class InMemoryVectorDataFixture(SearchCapabilities masked) : VectorDataSearchFixture(masked)
{
    private protected override Task<VectorStore> CreateStoreAsync() => Task.FromResult<VectorStore>(new InMemoryVectorStore());
}

public sealed class InMemoryVectorDataSearchIndexFixture() : InMemoryVectorDataFixture(SearchCapabilities.None);

public sealed class InMemoryVectorDataWithoutOptionalCapabilitiesFixture() : InMemoryVectorDataFixture(
    SearchCapabilities.RankFeatures | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The pgvector connector, on PostgreSQL with pgvector in a container: a database of its own for the class.</summary>
public sealed class PostgresVectorDataSearchIndexFixture() : VectorDataSearchFixture(SearchCapabilities.None)
{
    private readonly PostgresFixture _server = new();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _server.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private protected override async Task<VectorStore> CreateStoreAsync()
    {
        await _server.InitializeAsync();
        return new PostgresVectorStore(await _server.CreateDatabaseAsync("vectordata"));
    }
}

/// <summary>The whole kit against the in-memory connector with every capability the bridge declares.</summary>
[Trait("Category", "Conformance")]
public sealed class InMemoryVectorDataSearchIndexConformance(InMemoryVectorDataSearchIndexFixture fixture)
    : SearchIndexConformanceTests<InMemoryVectorDataSearchIndexFixture>(fixture), IClassFixture<InMemoryVectorDataSearchIndexFixture>;

// The whole kit again with the bridge's rank features, counts by value and patches masked: those cases are answered by
// the reference computation of the kit, as the platform answers them, or skipped.

[Trait("Category", "Conformance")]
public sealed class InMemoryVectorDataSearchIndexWithoutOptionalCapabilitiesConformance(InMemoryVectorDataWithoutOptionalCapabilitiesFixture fixture)
    : SearchIndexConformanceTests<InMemoryVectorDataWithoutOptionalCapabilitiesFixture>(fixture), IClassFixture<InMemoryVectorDataWithoutOptionalCapabilitiesFixture>;

/// <summary>The whole kit against the pgvector connector.</summary>
[Trait("Category", "Conformance")]
public sealed class PostgresVectorDataSearchIndexConformance(PostgresVectorDataSearchIndexFixture fixture)
    : SearchIndexConformanceTests<PostgresVectorDataSearchIndexFixture>(fixture), IClassFixture<PostgresVectorDataSearchIndexFixture>;
