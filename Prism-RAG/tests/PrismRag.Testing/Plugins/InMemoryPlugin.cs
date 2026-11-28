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
        Implements = [PortId.SearchIndex, PortId.BlobStore, PortId.JobQueue, PortId.EventBus, PortId.Leases, PortId.SecretStore, PortId.Sandbox, PortId.WorkflowHost, PortId.ModelProvider],
        Stability = PluginStability.Preview,
        License = "Apache-2.0",
    };

    /// <summary>The settings that enable the plugin and select it for every port it serves, for a test that builds a configuration.</summary>
    public static IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["PrismRag:Plugins:Load:Enabled:0"] = PluginId,
        ["PrismRag:Plugins:SearchIndex:Provider"] = ProviderKey,
        ["PrismRag:Plugins:BlobStore:Provider"] = ProviderKey,
        ["PrismRag:Plugins:JobQueue:Provider"] = ProviderKey,
        ["PrismRag:Plugins:EventBus:Provider"] = ProviderKey,
        ["PrismRag:Plugins:Leases:Provider"] = ProviderKey,
        ["PrismRag:Plugins:SecretStore:Provider"] = ProviderKey,
        ["PrismRag:Plugins:Sandbox:Provider"] = ProviderKey,
        ["PrismRag:Plugins:WorkflowHost:Provider"] = ProviderKey,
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
            .AddWorkflowHost<InMemoryWorkflowHost>(ProviderKey)
            .AddModelProvider<Models.ScriptedModelProvider>()
            .AddModelProvider<Models.UnreachableModelProvider>();
    }
}
