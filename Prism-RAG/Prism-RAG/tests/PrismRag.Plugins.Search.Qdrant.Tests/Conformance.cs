using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Search.Qdrant.Tests;

/// <summary>One Qdrant container for every test of this assembly.</summary>
internal static class QdrantServer
{
    private static readonly Lazy<Task<QdrantFixture>> _server = new(StartAsync);

    /// <summary>The address of the server, started on first use.</summary>
    public static async Task<Uri> EndpointAsync() => (await _server.Value.ConfigureAwait(false)).Endpoint;

    /// <summary>The store on the server, with the standard analyser, and some capabilities masked if asked.</summary>
    public static async Task<QdrantSearchIndexProvider> CreateAsync(SearchCapabilities masked = SearchCapabilities.None, Action<QdrantSearchOptions>? configure = null)
    {
        // The kit writes ten thousand records in each class, while the other kits run beside it: a call may wait its turn.
        var options = new QdrantSearchOptions { Endpoint = await EndpointAsync().ConfigureAwait(false), Timeout = TimeSpan.FromMinutes(3) };
        configure?.Invoke(options);
        return new QdrantSearchIndexProvider(options, [new StandardTextAnalyzer()], TimeProvider.System, masked);
    }

    private static async Task<QdrantFixture> StartAsync()
    {
        var server = new QdrantFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

/// <summary>The store on the shared server, with some capabilities masked for the runs that prove the platform's fallbacks.</summary>
public abstract class QdrantSearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    private QdrantSearchIndexProvider? _provider;

    public override ISearchIndexProvider Provider => _provider!;

    public override async ValueTask InitializeAsync() => _provider = await QdrantServer.CreateAsync(masked);

    public override async ValueTask DisposeAsync()
    {
        _provider?.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class QdrantSearchIndexFixture() : QdrantSearchFixture(SearchCapabilities.None);

public sealed class QdrantWithoutOptionalCapabilitiesFixture() : QdrantSearchFixture(
    SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The whole kit against the store with every capability it declares.</summary>
[Trait("Category", "Conformance")]
public sealed class QdrantSearchIndexConformance(QdrantSearchIndexFixture fixture)
    : SearchIndexConformanceTests<QdrantSearchIndexFixture>(fixture), IClassFixture<QdrantSearchIndexFixture>;

// The whole kit again with the plugin's own fusion and rank features masked: those cases are answered by the reference
// computation of the kit over the store's single legs, as the platform answers them, or skipped.

[Trait("Category", "Conformance")]
public sealed class QdrantSearchIndexWithoutOptionalCapabilitiesConformance(QdrantWithoutOptionalCapabilitiesFixture fixture)
    : SearchIndexConformanceTests<QdrantWithoutOptionalCapabilitiesFixture>(fixture), IClassFixture<QdrantWithoutOptionalCapabilitiesFixture>;
