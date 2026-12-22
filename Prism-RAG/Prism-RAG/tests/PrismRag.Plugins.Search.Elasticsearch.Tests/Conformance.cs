using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Elasticsearch.Tests;

/// <summary>
/// One Elasticsearch container for every test of this assembly, with a small heap. The image is Elastic's own, under
/// licences that are not permissive: it is pulled for the tests and never redistributed.
/// </summary>
internal static class ElasticsearchServer
{
    /// <summary>The image the tests run.</summary>
    public const string Image = "docker.elastic.co/elasticsearch/elasticsearch:9.2.0";

    private const int Port = 9200;

    private static readonly Lazy<Task<IContainer>> _server = new(StartAsync);

    private static readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();

    /// <summary>The host's HTTP client factory, as the plugin gets it.</summary>
    public static IHttpClientFactory Clients => _services.GetRequiredService<IHttpClientFactory>();

    /// <summary>The address of the server, started on first use.</summary>
    public static async Task<Uri> EndpointAsync()
    {
        var container = await _server.Value.ConfigureAwait(false);
        return new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(Port)}");
    }

    /// <summary>The store on the server, its indexes under a prefix of their own, and some capabilities masked if asked.</summary>
    public static async Task<ElasticsearchSearchIndexProvider> CreateAsync(SearchCapabilities masked = SearchCapabilities.None, Action<ElasticsearchSearchOptions>? configure = null)
    {
        // Each fixture has indexes of its own: the lexical scores read the statistics of the index, which another class's
        // writes would change between two searches of one case.
        var options = new ElasticsearchSearchOptions
        {
            Endpoint = await EndpointAsync().ConfigureAwait(false),
            IndexPrefix = $"tck_{IdFactory.System.NewGuid():N}_",
            Replicas = 0,
            Timeout = TimeSpan.FromMinutes(3),
        };
        configure?.Invoke(options);
        return new ElasticsearchSearchIndexProvider(options, Clients, TimeProvider.System, masked);
    }

    private static async Task<IContainer> StartAsync()
    {
        var container = new ContainerBuilder(Image)
            .WithEnvironment("discovery.type", "single-node")
            .WithEnvironment("xpack.security.enabled", "false")
            .WithEnvironment("xpack.ml.enabled", "false")
            .WithEnvironment("cluster.routing.allocation.disk.threshold_enabled", "false")
            .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m")
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(Port).ForPath("/_cluster/health?wait_for_status=yellow&timeout=60s")))
            .Build();
        await container.StartAsync().ConfigureAwait(false);
        return container;
    }
}

/// <summary>The store on the shared server, with some capabilities masked for the runs that prove the platform's fallbacks.</summary>
public abstract class ElasticsearchSearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    private ElasticsearchSearchIndexProvider? _provider;

    public override ISearchIndexProvider Provider => _provider!;

    public override async ValueTask InitializeAsync() => _provider = await ElasticsearchServer.CreateAsync(masked);
}

public sealed class ElasticsearchSearchIndexFixture() : ElasticsearchSearchFixture(SearchCapabilities.None);

public sealed class ElasticsearchWithoutOptionalCapabilitiesFixture() : ElasticsearchSearchFixture(
    SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Highlight | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The whole kit against the store with every capability it declares.</summary>
[Trait("Category", "Conformance")]
public sealed class ElasticsearchSearchIndexConformance(ElasticsearchSearchIndexFixture fixture)
    : SearchIndexConformanceTests<ElasticsearchSearchIndexFixture>(fixture), IClassFixture<ElasticsearchSearchIndexFixture>;

// The whole kit again with the plugin's own fusion, rank features and highlighting masked: those cases are answered by the
// reference computation of the kit over the store's single legs, as the platform answers them, or skipped.

[Trait("Category", "Conformance")]
public sealed class ElasticsearchSearchIndexWithoutOptionalCapabilitiesConformance(ElasticsearchWithoutOptionalCapabilitiesFixture fixture)
    : SearchIndexConformanceTests<ElasticsearchWithoutOptionalCapabilitiesFixture>(fixture), IClassFixture<ElasticsearchWithoutOptionalCapabilitiesFixture>;
