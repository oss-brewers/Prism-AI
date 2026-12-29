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

namespace PrismRag.Plugins.Search.Elasticsearch.Tests;

/// <summary>The shared store cases against Elasticsearch.</summary>
[Trait("Category", "Integration")]
public sealed class ElasticsearchStoreTests : EngineStoreTests
{
    private protected override async Task<EngineSearchIndexProvider> CreateAsync() => await ElasticsearchServer.CreateAsync();
}

/// <summary>The plugin as a host loads it: the store under its key, its health check, and its manifest.</summary>
[Trait("Category", "Integration")]
public sealed class ElasticsearchPluginTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_plugin__registers_the_store_under_its_key_with_a_health_check_that_reaches_the_cluster()
    {
        var endpoint = await ElasticsearchServer.EndpointAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = SearchElasticsearchPlugin.PluginId,
            ["Prism:Rag:Plugins:SearchIndex:Provider"] = SearchElasticsearchPlugin.ProviderKey,
            ["Prism:Rag:Plugins:Catalogue:search.elasticsearch:Endpoint"] = endpoint.ToString(),
        }).Build();
        services.AddPrismRagPlugins(configuration, new Environment(), PluginCatalog.FromAssemblies(typeof(SearchElasticsearchPlugin).Assembly));
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
        var health = provider.GetRequiredService<ElasticsearchHealthCheck>();
        var manifest = new SearchElasticsearchPlugin().Manifest;
        var unreachable = new ElasticsearchHealthCheck(new ElasticsearchSearchOptions { Endpoint = new Uri("http://127.0.0.1:9"), Timeout = TimeSpan.FromSeconds(2) }, ElasticsearchServer.Clients);

        store.Should().BeOfType<ElasticsearchSearchIndexProvider>().Which.Key.Should().Be("elasticsearch");
        store.Capabilities.Should().Be(EngineSearchIndexProvider.AllCapabilities);
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        (await unreachable.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("e", unreachable, HealthStatus.Degraded, null) }, Cancellation)).Status.Should().Be(HealthStatus.Degraded);
        manifest.Id.Should().Be("search.elasticsearch");
        manifest.Implements.Should().Equal(PortId.SearchIndex);
        manifest.OptionsType.Should().Be<ElasticsearchSearchOptions>();
        manifest.License.Should().Be("Apache-2.0");
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Search.Elasticsearch.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
