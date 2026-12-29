using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Storage.S3;

[assembly: PrismRagPlugin(typeof(StorageS3Plugin))]

namespace PrismRag.Plugins.Storage.S3;

/// <summary>The blob store on Amazon S3 or an S3-compatible server, under the provider key <c>s3</c>.</summary>
public sealed class StorageS3Plugin() : PrismRagPluginBase(PluginId, "S3-compatible blob store", PortId.BlobStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "storage.s3";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:BlobStore:Provider</c>.</summary>
    public const string ProviderKey = "s3";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(S3BlobOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder
            .AddBlobStore<S3BlobStore>(ProviderKey)
            .AddHealthCheck<S3HealthCheck>(S3HealthCheck.Name);
    }
}

/// <summary>Healthy while the bucket can be read.</summary>
internal sealed class S3HealthCheck(S3BlobOptions options) : IHealthCheck, IDisposable
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "storage.s3";

    private readonly AmazonS3Client _client = S3BlobStore.CreateClient(options);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = options.Bucket, MaxKeys = 1 }, cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The bucket '{options.Bucket}' can be read.");
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode == "NoSuchBucket" && options.CreateBucket)
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = options.Bucket }, cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The bucket '{options.Bucket}' was created.");
        }
        catch (Exception exception) when (exception is AmazonS3Exception or Amazon.Runtime.AmazonClientException or HttpRequestException)
        {
            return HealthCheckResult.Unhealthy($"The bucket '{options.Bucket}' cannot be read: {exception.Message}");
        }
    }

    public void Dispose() => _client.Dispose();
}
