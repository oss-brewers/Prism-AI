using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>The infrastructure ports and the service type each is resolved as.</summary>
internal static class InfrastructurePorts
{
    private static readonly Dictionary<Type, PortId> _byType = new()
    {
        [typeof(ISearchIndexProvider)] = PortId.SearchIndex,
        [typeof(IBlobStore)] = PortId.BlobStore,
        [typeof(IJobQueue)] = PortId.JobQueue,
        [typeof(IEventBus)] = PortId.EventBus,
        [typeof(ILeaseProvider)] = PortId.Leases,
        [typeof(ISecretStore)] = PortId.SecretStore,
        [typeof(ICodeSandbox)] = PortId.Sandbox,
        [typeof(IUsageSink)] = PortId.UsageSink,
        [typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache)] = PortId.Cache,
    };

    public static bool TryGetPort(Type serviceType, out PortId port) => _byType.TryGetValue(serviceType, out port);

    public static Type ServiceType(PortId port) => _byType.Single(pair => pair.Value == port).Key;
}

/// <summary>
/// What one plugin registers through. It puts an infrastructure provider in the container under its key and
/// a catalogue implementation in the container as one of many, records each in the registry, and refuses a
/// registration for a port the manifest of the plugin does not declare.
/// </summary>
internal sealed class PluginBuilder(
    PluginManifest manifest,
    IServiceCollection services,
    IConfiguration configuration,
    IHostEnvironment environment,
    PluginRegistry registry) : IPluginBuilder
{
    public IServiceCollection Services { get; } = services;

    public IConfiguration Configuration { get; } = configuration;

    public IHostEnvironment Environment { get; } = environment;

    public IPluginBuilder AddSearchIndexProvider<T>(string key)
        where T : class, ISearchIndexProvider => AddKeyed<ISearchIndexProvider, T>(PortId.SearchIndex, key);

    public IPluginBuilder AddBlobStore<T>(string key)
        where T : class, IBlobStore => AddKeyed<IBlobStore, T>(PortId.BlobStore, key);

    public IPluginBuilder AddJobQueue<T>(string key)
        where T : class, IJobQueue => AddKeyed<IJobQueue, T>(PortId.JobQueue, key);

    public IPluginBuilder AddEventBus<T>(string key)
        where T : class, IEventBus => AddKeyed<IEventBus, T>(PortId.EventBus, key);

    public IPluginBuilder AddLeaseProvider<T>(string key)
        where T : class, ILeaseProvider => AddKeyed<ILeaseProvider, T>(PortId.Leases, key);

    public IPluginBuilder AddSecretStore<T>(string key)
        where T : class, ISecretStore => AddKeyed<ISecretStore, T>(PortId.SecretStore, key);

    public IPluginBuilder AddCodeSandbox<T>(string key)
        where T : class, ICodeSandbox => AddKeyed<ICodeSandbox, T>(PortId.Sandbox, key);

    public IPluginBuilder AddUsageSink<T>(string key)
        where T : class, IUsageSink => AddKeyed<IUsageSink, T>(PortId.UsageSink, key);

    public IPluginBuilder AddProvider<TPort, TImplementation>(PortId port, string key)
        where TPort : class
        where TImplementation : class, TPort
    {
        if (!port.IsInfrastructure)
        {
            throw new ArgumentException($"{port} is a catalogue port; only an infrastructure port has providers under keys.", nameof(port));
        }

        return AddKeyed<TPort, TImplementation>(port, key);
    }

    public IPluginBuilder AddModelProvider<T>()
        where T : class, IModelProviderPlugin => AddToCatalogue<IModelProviderPlugin, T>(PortId.ModelProvider);

    public IPluginBuilder AddDocumentParser<T>()
        where T : class, IDocumentParser => AddToCatalogue<IDocumentParser, T>(PortId.DocumentParser);

    public IPluginBuilder AddLayoutAnalyzer<T>()
        where T : class, ILayoutAnalyzer => AddToCatalogue<ILayoutAnalyzer, T>(PortId.LayoutAnalyzer);

    public IPluginBuilder AddChunker<T>()
        where T : class, IChunker => AddToCatalogue<IChunker, T>(PortId.Chunker);

    public IPluginBuilder AddEnricher<T>()
        where T : class, IChunkEnricher => AddToCatalogue<IChunkEnricher, T>(PortId.Enricher);

    public IPluginBuilder AddKnowledgeCompiler<T>()
        where T : class, IKnowledgeCompiler => AddToCatalogue<IKnowledgeCompiler, T>(PortId.KnowledgeCompiler);

    public IPluginBuilder AddConnector<T>()
        where T : class, IDataSourceConnector => AddToCatalogue<IDataSourceConnector, T>(PortId.Connector);

    public IPluginBuilder AddChannel<T>()
        where T : class, IChatChannel => AddToCatalogue<IChatChannel, T>(PortId.Channel);

    public IPluginBuilder AddWebSearch<T>()
        where T : class, IWebSearchProvider => AddToCatalogue<IWebSearchProvider, T>(PortId.WebSearch);

    public IPluginBuilder AddTextAnalyzer<T>()
        where T : class, ITextAnalyzer => AddToCatalogue<ITextAnalyzer, T>(PortId.TextAnalyzer);

    public IPluginBuilder AddRetrievalStep<T>()
        where T : class, IRetrievalStep => AddToCatalogue<IRetrievalStep, T>(PortId.RetrievalStep);

    public IPluginBuilder AddFusionStrategy<T>()
        where T : class, IFusionStrategy => AddToCatalogue<IFusionStrategy, T>(PortId.FusionStrategy);

    public IPluginBuilder AddHealthCheck<T>(string name)
        where T : class, IHealthCheck
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Services.TryAddSingleton<T>();
        registry.Add(new PluginHealthCheck(manifest.Id, name, typeof(T)));
        return this;
    }

    internal void RequireDeclared(PortId port)
    {
        if (!manifest.Implements.Contains(port))
        {
            throw new PluginLoadException(
                $"The plugin '{manifest.Id}' registers an implementation of the {port} port, which its manifest does not declare. " +
                $"The manifest declares: {string.Join(", ", manifest.Implements)}.")
            {
                PluginId = manifest.Id,
            };
        }
    }

    private PluginBuilder AddKeyed<TPort, TImplementation>(PortId port, string key)
        where TPort : class
        where TImplementation : class, TPort
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        RequireDeclared(port);

        if (string.Equals(key, PortSelectionOptions.None, StringComparison.OrdinalIgnoreCase))
        {
            throw new PluginLoadException($"The plugin '{manifest.Id}' registers a {port} provider under the key '{key}', which is reserved for 'no provider'.")
            {
                PluginId = manifest.Id,
            };
        }

        if (registry.FindProvider(port, key) is { } existing)
        {
            throw new PluginLoadException(
                $"The plugin '{manifest.Id}' registers the {port} provider '{key}', which the plugin '{existing.PluginId}' has already registered. A provider key must be unique for its port.")
            {
                PluginId = manifest.Id,
            };
        }

        Services.AddKeyedSingleton<TPort, TImplementation>(key);
        registry.Add(new PortRegistration(port, key, manifest.Id, typeof(TImplementation)) { ServiceType = typeof(TPort) });
        return this;
    }

    private PluginBuilder AddToCatalogue<TPort, TImplementation>(PortId port)
        where TPort : class
        where TImplementation : class, TPort
    {
        RequireDeclared(port);
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<TPort, TImplementation>());
        registry.Add(new PortRegistration(port, null, manifest.Id, typeof(TImplementation)));
        return this;
    }
}
