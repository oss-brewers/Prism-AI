using Google;
using Google.Cloud.Storage.V1;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Storage.Gcs;

[assembly: PrismRagPlugin(typeof(StorageGcsPlugin))]

namespace PrismRag.Plugins.Storage.Gcs;

/// <summary>The blob store on Google Cloud Storage, under the provider key <c>gcs</c>.</summary>
public sealed class StorageGcsPlugin() : PrismRagPluginBase(PluginId, "Google Cloud Storage blob store", PortId.BlobStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "storage.gcs";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:BlobStore:Provider</c>.</summary>
    public const string ProviderKey = "gcs";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(GcsBlobOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder
            .AddBlobStore<GcsBlobStore>(ProviderKey)
            .AddHealthCheck<GcsHealthCheck>(GcsHealthCheck.Name);
    }
}

/// <summary>Healthy while the bucket can be read.</summary>
internal sealed class GcsHealthCheck(GcsBlobOptions options) : IHealthCheck, IDisposable
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "storage.gcs";

    private readonly StorageClient _client = GcsBlobStore.CreateClient(options);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.GetBucketAsync(options.Bucket, cancellationToken: cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The bucket '{options.Bucket}' can be read.");
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == System.Net.HttpStatusCode.NotFound && options.CreateBucket)
        {
            await _client.CreateBucketAsync(options.ProjectId ?? "prismrag", options.Bucket, cancellationToken: cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The bucket '{options.Bucket}' was created.");
        }
        catch (Exception exception) when (exception is GoogleApiException or HttpRequestException)
        {
            return HealthCheckResult.Unhealthy($"The bucket '{options.Bucket}' cannot be read: {exception.Message}");
        }
    }

    public void Dispose() => _client.Dispose();
}
