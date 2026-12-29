using Azure;
using Azure.Storage.Blobs;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Storage.AzureBlob;

[assembly: PrismRagPlugin(typeof(StorageAzureBlobPlugin))]

namespace PrismRag.Plugins.Storage.AzureBlob;

/// <summary>The blob store on Azure Blob Storage, under the provider key <c>azure-blob</c>.</summary>
public sealed class StorageAzureBlobPlugin() : PrismRagPluginBase(PluginId, "Azure Blob Storage blob store", PortId.BlobStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "storage.azure-blob";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:BlobStore:Provider</c>.</summary>
    public const string ProviderKey = "azure-blob";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(AzureBlobOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder
            .AddBlobStore<AzureBlobStore>(ProviderKey)
            .AddHealthCheck<AzureBlobHealthCheck>(AzureBlobHealthCheck.Name);
    }
}

/// <summary>Healthy while the container can be read; creates it first when the settings ask for that.</summary>
internal sealed class AzureBlobHealthCheck(AzureBlobOptions options) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "storage.azure-blob";

    private readonly BlobContainerClient _container = AzureBlobStore.CreateContainerClient(options);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (options.CreateContainer && (await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)) is not null)
            {
                return HealthCheckResult.Healthy($"The container '{options.Container}' was created.");
            }

            await _container.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The container '{options.Container}' can be read.");
        }
        catch (RequestFailedException exception)
        {
            return HealthCheckResult.Unhealthy($"The container '{options.Container}' cannot be read: {exception.Message}");
        }
        catch (Azure.Identity.AuthenticationFailedException exception)
        {
            return HealthCheckResult.Unhealthy($"The host has no identity the storage account accepts: {exception.Message}");
        }
    }
}
