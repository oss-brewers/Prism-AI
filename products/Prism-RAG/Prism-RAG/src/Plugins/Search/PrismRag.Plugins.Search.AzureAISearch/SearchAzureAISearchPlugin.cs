using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.AzureAISearch;

[assembly: PrismRagPlugin(typeof(SearchAzureAISearchPlugin))]

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>The search store on Azure AI Search, under the provider key <c>azure-ai-search</c>.</summary>
public sealed class SearchAzureAISearchPlugin() : PrismRagPluginBase(PluginId, "Azure AI Search index", PortId.SearchIndex)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "search.azure-ai-search";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SearchIndex:Provider</c>.</summary>
    public const string ProviderKey = "azure-ai-search";

    /// <summary>The name of the plugin's HTTP client.</summary>
    internal const string ClientName = "PrismRag.Search.AzureAISearch";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(AzureAISearchOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<AzureSearchCredential>();

        // The plugin keeps its own time limit: the hosts' standard retries would cut a long indexing request short.
        builder.Services.AddHttpClient(ClientName, client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan).RemoveAllResilienceHandlers();
        builder
            .AddSearchIndexProvider<AzureSearchIndexProvider>(ProviderKey)
            .AddHealthCheck<AzureAISearchHealthCheck>(AzureAISearchHealthCheck.Name);
    }
}

/// <summary>The identity the plugin signs in with when it has no API key: the host's Azure identity.</summary>
public sealed class AzureSearchCredential(AzureAISearchOptions options)
{
    private readonly Lazy<TokenCredential?> _credential = new(() =>
        !string.IsNullOrEmpty(options.ApiKey) || !string.IsNullOrEmpty(options.ApiKeyFile)
            ? null
            : new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = options.ManagedIdentityClientId }));

    /// <summary>The credential, or null when the plugin signs with an API key.</summary>
    public TokenCredential? Credential => _credential.Value;
}

/// <summary>Healthy while the service answers with its statistics.</summary>
internal sealed class AzureAISearchHealthCheck(AzureAISearchOptions options, IHttpClientFactory clients, AzureSearchCredential credential) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "search.azure-ai-search";

    private readonly AzureSearchTransport _transport = new(clients, SearchAzureAISearchPlugin.ClientName, options, credential.Credential);

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await _transport.SendAsync(HttpMethod.Get, "servicestats", null, cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy("Azure AI Search answers.");
        }
        catch (PortException exception)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "Azure AI Search cannot be reached.", exception);
        }
    }
}
