using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Abstractions.Plugins;

/// <summary>
/// The entry point of a plugin. The host creates one instance, reads the manifest, and calls
/// <see cref="Register"/> once at start-up.
/// </summary>
public interface IPrismRagPlugin
{
    /// <summary>What the plugin says about itself.</summary>
    PluginManifest Manifest { get; }

    /// <summary>Registers what the plugin implements. A plugin registers through the builder only and never replaces platform services.</summary>
    void Register(IPluginBuilder builder);
}

/// <summary>
/// What a plugin registers its implementations with. An infrastructure port is registered under a provider
/// key that configuration selects; a catalogue port is added to the catalogue under its own descriptor id.
/// </summary>
public interface IPluginBuilder
{
    /// <summary>The service collection, for the plugin's own helper services.</summary>
    IServiceCollection Services { get; }

    /// <summary>The plugin's own configuration section and nothing else.</summary>
    IConfiguration Configuration { get; }

    /// <summary>The environment the host runs in.</summary>
    IHostEnvironment Environment { get; }

    /// <summary>Registers a search index provider under a provider key.</summary>
    IPluginBuilder AddSearchIndexProvider<T>(string key)
        where T : class, ISearchIndexProvider;

    /// <summary>Registers a blob store under a provider key.</summary>
    IPluginBuilder AddBlobStore<T>(string key)
        where T : class, IBlobStore;

    /// <summary>Registers a job queue under a provider key.</summary>
    IPluginBuilder AddJobQueue<T>(string key)
        where T : class, IJobQueue;

    /// <summary>Registers an event bus under a provider key.</summary>
    IPluginBuilder AddEventBus<T>(string key)
        where T : class, IEventBus;

    /// <summary>Registers a lease provider under a provider key.</summary>
    IPluginBuilder AddLeaseProvider<T>(string key)
        where T : class, ILeaseProvider;

    /// <summary>Registers a secret store under a provider key.</summary>
    IPluginBuilder AddSecretStore<T>(string key)
        where T : class, ISecretStore;

    /// <summary>Registers a code sandbox under a provider key.</summary>
    IPluginBuilder AddCodeSandbox<T>(string key)
        where T : class, ICodeSandbox;

    /// <summary>Registers a usage sink under a provider key.</summary>
    IPluginBuilder AddUsageSink<T>(string key)
        where T : class, IUsageSink;

    /// <summary>
    /// Registers a provider of an infrastructure port whose interface lives in another contract assembly, such as the
    /// workflow host, under a provider key. The typed methods of those assemblies call it; a plugin calls them.
    /// </summary>
    /// <typeparam name="TPort">The port interface.</typeparam>
    /// <typeparam name="TImplementation">The implementation.</typeparam>
    IPluginBuilder AddProvider<TPort, TImplementation>(PortId port, string key)
        where TPort : class
        where TImplementation : class, TPort;

    /// <summary>Adds a model provider to the catalogue.</summary>
    IPluginBuilder AddModelProvider<T>()
        where T : class, IModelProviderPlugin;

    /// <summary>Adds a document parser to the catalogue.</summary>
    IPluginBuilder AddDocumentParser<T>()
        where T : class, IDocumentParser;

    /// <summary>Adds a layout analyser to the catalogue.</summary>
    IPluginBuilder AddLayoutAnalyzer<T>()
        where T : class, ILayoutAnalyzer;

    /// <summary>Adds a chunker to the catalogue.</summary>
    IPluginBuilder AddChunker<T>()
        where T : class, IChunker;

    /// <summary>Adds a chunk enricher to the catalogue.</summary>
    IPluginBuilder AddEnricher<T>()
        where T : class, IChunkEnricher;

    /// <summary>Adds a knowledge compiler to the catalogue.</summary>
    IPluginBuilder AddKnowledgeCompiler<T>()
        where T : class, IKnowledgeCompiler;

    /// <summary>Adds a data-source connector to the catalogue.</summary>
    IPluginBuilder AddConnector<T>()
        where T : class, IDataSourceConnector;

    /// <summary>Adds a chat channel to the catalogue.</summary>
    IPluginBuilder AddChannel<T>()
        where T : class, IChatChannel;

    /// <summary>Adds a web search provider to the catalogue.</summary>
    IPluginBuilder AddWebSearch<T>()
        where T : class, IWebSearchProvider;

    /// <summary>Adds a text analyser to the catalogue.</summary>
    IPluginBuilder AddTextAnalyzer<T>()
        where T : class, ITextAnalyzer;

    /// <summary>Adds a retrieval step to the pipeline.</summary>
    IPluginBuilder AddRetrievalStep<T>()
        where T : class, IRetrievalStep;

    /// <summary>Adds a fusion strategy to the catalogue.</summary>
    IPluginBuilder AddFusionStrategy<T>()
        where T : class, IFusionStrategy;

    /// <summary>Registers a health check that the host reports under the given name.</summary>
    IPluginBuilder AddHealthCheck<T>(string name)
        where T : class, IHealthCheck;
}
