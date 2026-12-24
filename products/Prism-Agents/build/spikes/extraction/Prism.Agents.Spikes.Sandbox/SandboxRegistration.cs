using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Spike: replaces ContainerSandboxPlugin and RemoteSandboxPlugin of Prism-RAG (PrismRagPluginBase.Register with IPluginBuilder.AddCodeSandbox,
// keyed by the provider key, chosen by the operator in Prism-RAG's settings): registration methods on PrismAgentsBuilder (design 01 section 11).
namespace Prism.Agents.Spikes.Sandbox;

/// <summary>The registration of the lifted sandboxes.</summary>
public static class SandboxRegistration
{
    /// <summary>Adds the container sandbox, keyed by <see cref="ContainerSandbox.ProviderKey"/>.</summary>
    public static PrismAgentsBuilder AddContainerSandbox(this PrismAgentsBuilder builder, Action<ContainerSandboxOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = new ContainerSandboxOptions();
        configure?.Invoke(options);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddKeyedSingleton<ICodeSandbox>(ContainerSandbox.ProviderKey, (provider, _) => new ContainerSandbox(options, provider.GetRequiredService<TimeProvider>()));
        return builder;
    }

    /// <summary>Adds the remote sandbox, keyed by <see cref="RemoteSandbox.ProviderKey"/>, with its HTTP client.</summary>
    public static PrismAgentsBuilder AddRemoteSandbox(this PrismAgentsBuilder builder, Action<RemoteSandboxOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = new RemoteSandboxOptions();
        configure?.Invoke(options);

        // A run is posted once. Spike: Prism-RAG also called RemoveAllResilienceHandlers(), from Microsoft.Extensions.Http.Resilience, to take
        // off the standard resilience its hosts add to every client; that package is not referenced here, so a host that adds standard
        // resilience to every client (ConfigureHttpClientDefaults) would post a run again after a failure. WP-6.5 must close that.
        builder.Services.AddHttpClient(RemoteSandbox.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        builder.Services.AddKeyedSingleton<ICodeSandbox>(RemoteSandbox.ProviderKey, (provider, _) => new RemoteSandbox(provider.GetRequiredService<IHttpClientFactory>(), options));
        return builder;
    }
}
