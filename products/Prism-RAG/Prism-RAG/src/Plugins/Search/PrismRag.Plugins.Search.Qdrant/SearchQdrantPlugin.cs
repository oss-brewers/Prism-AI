using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.Qdrant;

[assembly: PrismRagPlugin(typeof(SearchQdrantPlugin))]

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>The search store on Qdrant, under the provider key <c>qdrant</c>.</summary>
public sealed class SearchQdrantPlugin() : PrismRagPluginBase(PluginId, "Qdrant search index", PortId.SearchIndex)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "search.qdrant";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SearchIndex:Provider</c>.</summary>
    public const string ProviderKey = "qdrant";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(QdrantSearchOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder
            .AddSearchIndexProvider<QdrantSearchIndexProvider>(ProviderKey)
            .AddHealthCheck<QdrantHealthCheck>(QdrantHealthCheck.Name);
    }
}

/// <summary>Healthy while Qdrant answers.</summary>
internal sealed class QdrantHealthCheck(QdrantSearchOptions options) : IHealthCheck, IDisposable
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "search.qdrant";

    private readonly global::Qdrant.Client.QdrantClient _client = new(options.Endpoint, options.ApiKey, options.Timeout);

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await QdrantSearchIndexProvider.CallAsync(() => _client.HealthAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is Abstractions.Errors.TransientPortException or Abstractions.Errors.PermanentPortException or Abstractions.Errors.AuthenticationPortException or Abstractions.Errors.TimeoutPortException or HttpRequestException)
        {
            return new HealthCheckResult(context?.Registration.FailureStatus ?? HealthStatus.Unhealthy, "Qdrant cannot be reached.", exception);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}
