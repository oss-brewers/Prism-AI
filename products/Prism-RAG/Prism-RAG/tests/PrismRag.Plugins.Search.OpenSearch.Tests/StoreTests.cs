using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Plugins.Search.Engines;
using PrismRag.Plugins.Search.Engines.Tests;

namespace PrismRag.Plugins.Search.OpenSearch.Tests;

/// <summary>The shared store cases against OpenSearch.</summary>
[Trait("Category", "Integration")]
public sealed class OpenSearchStoreTests : EngineStoreTests
{
    private protected override async Task<EngineSearchIndexProvider> CreateAsync() => await OpenSearchServer.CreateAsync();
}

/// <summary>OpenSearch's vectors without a server.</summary>
[Trait("Category", "Unit")]
public sealed class OpenSearchDialectTests
{
    [Fact]
    public void OpenSearch_scores__are_turned_back_into_similarities_and_its_vectors_mapped_on_the_Lucene_engine()
    {
        var dialect = new OpenSearchDialect(new OpenSearchSearchOptions { NumCandidates = 50 });
        var body = new System.Text.Json.Nodes.JsonObject();
        dialect.AddNearestNeighbours(body, "vector", new float[] { 1, 0 }, 64, new System.Text.Json.Nodes.JsonObject());

        dialect.Similarity(0.8, VectorMetric.Cosine).Should().BeApproximately(0.6, 1e-9);
        dialect.Similarity(1.5, VectorMetric.DotProduct).Should().BeApproximately(0.5, 1e-9);
        dialect.Similarity(1.0 / 26, VectorMetric.Euclidean).Should().BeApproximately(-5, 1e-9);
        body["query"]!["knn"]!["vector"]!["k"]!.GetValue<int>().Should().Be(64);
        dialect.IndexSettings()["knn"]!.GetValue<bool>().Should().BeTrue();
        dialect.VectorMapping(FieldSpec.DenseVector("v", 2, VectorMetric.DotProduct))["method"]!["space_type"]!.GetValue<string>().Should().Be("innerproduct");
        dialect.VectorMapping(FieldSpec.DenseVector("v", 2, VectorMetric.Euclidean))["method"]!["space_type"]!.GetValue<string>().Should().Be("l2");
        dialect.VectorMapping(FieldSpec.DenseVector("v", 2))["method"]!["engine"]!.GetValue<string>().Should().Be("lucene");
    }
}

/// <summary>The plugin as a host loads it: the store under its key, its health check, and its manifest.</summary>
[Trait("Category", "Integration")]
public sealed class OpenSearchPluginTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_plugin__registers_the_store_under_its_key_with_a_health_check_that_reaches_the_cluster()
    {
        var endpoint = await OpenSearchServer.EndpointAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = SearchOpenSearchPlugin.PluginId,
            ["Prism:Rag:Plugins:SearchIndex:Provider"] = SearchOpenSearchPlugin.ProviderKey,
            ["Prism:Rag:Plugins:Catalogue:search.opensearch:Endpoint"] = endpoint.ToString(),
        }).Build();
        services.AddPrismRagPlugins(configuration, new Environment(), PluginCatalog.FromAssemblies(typeof(SearchOpenSearchPlugin).Assembly));
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
        var health = provider.GetRequiredService<OpenSearchHealthCheck>();
        var manifest = new SearchOpenSearchPlugin().Manifest;
        var unreachable = new OpenSearchHealthCheck(new OpenSearchSearchOptions { Endpoint = new Uri("http://127.0.0.1:9"), Timeout = TimeSpan.FromSeconds(2) }, OpenSearchServer.Clients);

        store.Should().BeOfType<OpenSearchSearchIndexProvider>().Which.Key.Should().Be("opensearch");
        store.Capabilities.Should().Be(EngineSearchIndexProvider.AllCapabilities);
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        (await unreachable.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("e", unreachable, HealthStatus.Degraded, null) }, Cancellation)).Status.Should().Be(HealthStatus.Degraded);
        manifest.Id.Should().Be("search.opensearch");
        manifest.Implements.Should().Equal(PortId.SearchIndex);
        manifest.OptionsType.Should().Be<OpenSearchSearchOptions>();
        manifest.License.Should().Be("Apache-2.0");
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Search.OpenSearch.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
