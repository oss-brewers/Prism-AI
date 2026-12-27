using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Testing.Plugins;

[assembly: PrismRagPlugin(typeof(InMemoryPlugin))]

namespace PrismRag.Testing.Plugins;

/// <summary>
/// The in-memory implementations as one plugin. A host that enables <c>testing.memory</c> and selects the
/// provider <c>memory</c> for every required port starts without any outside service, which is what
/// component tests and the walking skeleton run on.
/// </summary>
public sealed class InMemoryPlugin : IPrismRagPlugin
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "testing.memory";

    /// <summary>The provider key every in-memory implementation is registered under.</summary>
    public const string ProviderKey = "memory";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "In-memory providers (testing)",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.SearchIndex, PortId.BlobStore, PortId.JobQueue, PortId.EventBus, PortId.Leases, PortId.SecretStore, PortId.Sandbox, PortId.WorkflowHost, PortId.GatewayProvider],
        Stability = PluginStability.Preview,
        License = "Apache-2.0",
    };

    /// <summary>The settings that enable the plugin and select it for every port it serves, for a test that builds a configuration.</summary>
    public static IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Prism:Rag:Plugins:Load:Enabled:0"] = PluginId,
        ["Prism:Rag:Plugins:SearchIndex:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:BlobStore:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:JobQueue:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:EventBus:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:Leases:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:SecretStore:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:Sandbox:Provider"] = ProviderKey,
        ["Prism:Rag:Plugins:WorkflowHost:Provider"] = ProviderKey,

        // Prism Gateway in memory, its connections served by the scripted providers (C2.3).
        ["Prism:Rag:Models:Store"] = "memory",
        ["Prism:Gateway:Connections:main:Provider"] = Models.ScriptedModelProvider.ProviderId,
        ["Prism:Gateway:Connections:fixtureai:Provider"] = Models.ScriptedModelProvider.ProviderId,
        ["Prism:Gateway:Connections:echo:Provider"] = Models.ScriptedModelProvider.ProviderId,
        ["Prism:Gateway:Connections:echo:Settings:mode"] = "echo",
        ["Prism:Gateway:Connections:nowhere:Provider"] = Models.UnreachableModelProvider.ProviderId,
        ["Prism:Gateway:Defaults:Chat"] = "main/" + Models.ScriptedModelProvider.ChatModel,
        ["Prism:Gateway:Defaults:Embedding"] = "main/" + Models.ScriptedModelProvider.EmbeddingModel,
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // The implementations take their time from the host, so a test that registers a fake clock controls them all.
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<InMemoryWorkflowHostState>();
        builder
            .AddSearchIndexProvider<InMemorySearchIndexProvider>(ProviderKey)
            .AddBlobStore<InMemoryBlobStore>(ProviderKey)
            .AddJobQueue<InMemoryJobQueue>(ProviderKey)
            .AddEventBus<InMemoryEventBus>(ProviderKey)
            .AddLeaseProvider<InMemoryLeaseProvider>(ProviderKey)
            .AddSecretStore<InMemorySecretStore>(ProviderKey)
            .AddCodeSandbox<FakeSandbox>(ProviderKey)
            .AddWorkflowHost<InMemoryWorkflowHost>(ProviderKey);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<Prism.Gateway.Providers.IModelProvider, Models.ScriptedModelProvider>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<Prism.Gateway.Providers.IModelProvider, Models.UnreachableModelProvider>());
    }
}
