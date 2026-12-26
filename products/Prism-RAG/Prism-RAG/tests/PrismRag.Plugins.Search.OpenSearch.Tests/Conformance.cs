using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.OpenSearch.Tests;

/// <summary>One OpenSearch container for every test of this assembly, with a small heap and without the security plugin.</summary>
internal static class OpenSearchServer
{
    /// <summary>The image the tests run.</summary>
    public const string Image = "public.ecr.aws/opensearchproject/opensearch:3.3.0";

    private const int Port = 9200;

    private static readonly Lazy<Task<IContainer>> _server = new(StartAsync);

    private static readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();

    /// <summary>The host's HTTP client factory, as the plugin gets it.</summary>
    public static IHttpClientFactory Clients => _services.GetRequiredService<IHttpClientFactory>();

    /// <summary>The address of the server, started on first use.</summary>
    public static async Task<Uri> EndpointAsync()
    {
        if (Environment.GetEnvironmentVariable("PRISM_RAG_TEST_OPENSEARCH") is { Length: > 0 } running)
        {
            return new Uri(running);
        }

        var container = await _server.Value.ConfigureAwait(false);
        return new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(Port)}");
    }

    /// <summary>The store on the server, its indexes under a prefix of their own, and some capabilities masked if asked.</summary>
    public static async Task<OpenSearchSearchIndexProvider> CreateAsync(SearchCapabilities masked = SearchCapabilities.None, Action<OpenSearchSearchOptions>? configure = null)
    {
        // Each fixture has indexes of its own: the lexical scores read the statistics of the index, which another class's
        // writes would change between two searches of one case.
        var options = new OpenSearchSearchOptions
        {
            Endpoint = await EndpointAsync().ConfigureAwait(false),
            IndexPrefix = $"tck_{IdFactory.System.NewGuid():N}_",
            Replicas = 0,
            Timeout = TimeSpan.FromMinutes(3),
        };
        configure?.Invoke(options);
        return new OpenSearchSearchIndexProvider(options, Clients, TimeProvider.System, masked);
    }

    private static async Task<IContainer> StartAsync()
    {
        var container = new ContainerBuilder(Image)
            .WithEnvironment("discovery.type", "single-node")
            .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
            .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true")
            .WithEnvironment("cluster.routing.allocation.disk.threshold_enabled", "false")
            .WithEnvironment("OPENSEARCH_JAVA_OPTS", "-Xms512m -Xmx512m")
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(Port).ForPath("/_cluster/health?wait_for_status=yellow&timeout=60s")))
            .Build();
        await container.StartAsync().ConfigureAwait(false);
        return container;
    }
}

/// <summary>The store on the shared server, with some capabilities masked for the runs that prove the platform's fallbacks.</summary>
public abstract class OpenSearchSearchFixture(SearchCapabilities masked) : SearchIndexFixture
{
    private OpenSearchSearchIndexProvider? _provider;

    public override ISearchIndexProvider Provider => _provider!;

    public override async ValueTask InitializeAsync() => _provider = await OpenSearchServer.CreateAsync(masked);
}

public sealed class OpenSearchSearchIndexFixture() : OpenSearchSearchFixture(SearchCapabilities.None);

public sealed class OpenSearchWithoutOptionalCapabilitiesFixture() : OpenSearchSearchFixture(
    SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures | SearchCapabilities.Highlight | SearchCapabilities.Facets | SearchCapabilities.PartialUpdate);

/// <summary>The whole kit against the store with every capability it declares.</summary>
[Trait("Category", "Conformance")]
public sealed class OpenSearchSearchIndexConformance(OpenSearchSearchIndexFixture fixture)
    : SearchIndexConformanceTests<OpenSearchSearchIndexFixture>(fixture), IClassFixture<OpenSearchSearchIndexFixture>;

// The whole kit again with the plugin's own fusion, rank features and highlighting masked: those cases are answered by the
// reference computation of the kit over the store's single legs, as the platform answers them, or skipped.

[Trait("Category", "Conformance")]
public sealed class OpenSearchSearchIndexWithoutOptionalCapabilitiesConformance(OpenSearchWithoutOptionalCapabilitiesFixture fixture)
    : SearchIndexConformanceTests<OpenSearchWithoutOptionalCapabilitiesFixture>(fixture), IClassFixture<OpenSearchWithoutOptionalCapabilitiesFixture>;
