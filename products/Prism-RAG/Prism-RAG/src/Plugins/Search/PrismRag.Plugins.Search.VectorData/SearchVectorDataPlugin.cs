using CommunityToolkit.VectorData.InMemory;
using CommunityToolkit.VectorData.PgVector;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.VectorData;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.VectorData;

[assembly: PrismRagPlugin(typeof(SearchVectorDataPlugin))]

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>The search store over a <c>Microsoft.Extensions.VectorData</c> connector, under the provider key <c>vectordata</c>.</summary>
public sealed class SearchVectorDataPlugin() : PrismRagPluginBase(PluginId, "Vector store bridge search index", PortId.SearchIndex)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "search.vectordata";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SearchIndex:Provider</c>.</summary>
    public const string ProviderKey = "vectordata";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(VectorDataSearchOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<VectorDataStore>();
        builder
            .AddSearchIndexProvider<VectorDataSearchIndexProvider>(ProviderKey)
            .AddHealthCheck<VectorDataHealthCheck>(VectorDataHealthCheck.Name);
    }
}

/// <summary>The connector the options name: one the plugin makes and disposes of, or the deployment's own service.</summary>
public sealed class VectorDataStore : IDisposable
{
    private readonly Lazy<(VectorStore Store, bool Owned)> _store;

    /// <summary>Creates the holder; the connector is made when it is first used.</summary>
    public VectorDataStore(VectorDataSearchOptions options, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);
        _store = new(() => options.Connector switch
        {
            VectorDataConnector.InMemory => (new InMemoryVectorStore(), true),
            VectorDataConnector.Postgres => (new PostgresVectorStore(options.ConnectionString!), true),
            _ => (options.ServiceKey is null ? services.GetRequiredService<VectorStore>() : services.GetRequiredKeyedService<VectorStore>(options.ServiceKey), false),
        });
    }

    /// <summary>The connector.</summary>
    public VectorStore Store => _store.Value.Store;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_store.IsValueCreated && _store.Value.Owned)
        {
            _store.Value.Store.Dispose();
        }
    }
}

/// <summary>Healthy while the connector lists its collections.</summary>
internal sealed class VectorDataHealthCheck(VectorDataStore store) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "search.vectordata";

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await VectorDataSearchIndexProvider.CallAsync(async () =>
            {
                await foreach (var _ in store.Store.ListCollectionNamesAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }, cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is PortException or InvalidOperationException)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "The vector store cannot be reached.", exception);
        }
    }
}
