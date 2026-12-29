using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Runtime.CompilerServices;
using Amazon;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Secrets.Aws;
using PrismRag.Plugins.Secrets.Envelope;
using KmsDataKeySpec = Amazon.KeyManagementService.DataKeySpec;

[assembly: PrismRagPlugin(typeof(SecretsAwsPlugin))]

namespace PrismRag.Plugins.Secrets.Aws;

/// <summary>The secret store on AWS KMS and Secrets Manager, under the provider key <c>aws</c>.</summary>
public sealed class SecretsAwsPlugin() : PrismRagPluginBase(PluginId, "AWS secret store", PortId.SecretStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "secrets.aws";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SecretStore:Provider</c>.</summary>
    public const string ProviderKey = "aws";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(AwsSecretsOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder
            .AddSecretStore<AwsSecretStore>(ProviderKey)
            .AddHealthCheck<AwsSecretsHealthCheck>(AwsSecretsHealthCheck.Name);
    }
}

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:secrets.aws</c> and
/// <c>Prism:Rag:Plugins:SecretStore:Options</c>. Without an access key the plugin uses the environment's credentials
/// (an instance or pod role); they need <c>kms:GenerateDataKey</c>, <c>kms:Decrypt</c>, <c>kms:ReEncrypt*</c>,
/// <c>kms:RotateKeyOnDemand</c> on the key, and to create, read, update, list and delete secrets under the prefix.
/// </summary>
public sealed class AwsSecretsOptions
{
    /// <summary>The KMS key that makes and wraps the data keys: its id, ARN or alias (<c>alias/…</c>).</summary>
    [Required]
    public string KeyId { get; set; } = string.Empty;

    /// <summary>The region of the key and the secrets.</summary>
    [Required]
    public string Region { get; set; } = "us-east-1";

    /// <summary>The address of a compatible endpoint for both services, such as a local emulator; empty for AWS itself.</summary>
    public Uri? ServiceUrl { get; set; }

    /// <summary>The access key id. Empty to use the credentials of the environment.</summary>
    public string? AccessKeyId { get; set; }

    /// <summary>The secret access key. <see cref="SecretAccessKeyFile"/> is preferred, so that the key is not in the environment.</summary>
    public string? SecretAccessKey { get; set; }

    /// <summary>A file that holds the secret access key, such as a mounted secret.</summary>
    public string? SecretAccessKeyFile { get; set; }

    /// <summary>
    /// Whether a deleted secret is removed at once. Off by default: Secrets Manager keeps it for its recovery window
    /// (<see cref="RecoveryWindowDays"/>), during which it cannot be read.
    /// </summary>
    public bool ForceDeleteWithoutRecovery { get; set; }

    /// <summary>How many days a deleted secret can be restored, when it is not removed at once.</summary>
    [Range(7, 30)]
    public int RecoveryWindowDays { get; set; } = 7;
}

/// <summary>The envelope store over KMS and Secrets Manager.</summary>
internal sealed class AwsSecretStore : EnvelopeSecretStore
{
    public AwsSecretStore(AwsSecretsOptions options, TimeProvider timeProvider, ILogger<AwsSecretStore> logger)
        : this(new AwsSecretsClient(options), timeProvider, logger)
    {
    }

    private AwsSecretStore(AwsSecretsClient client, TimeProvider timeProvider, ILogger logger)
        : base(SecretsAwsPlugin.PluginId, SecretsAwsPlugin.ProviderKey, "prismrag", client, client, timeProvider, logger) => Client = client;

    /// <summary>The client of the services the store calls.</summary>
    internal AwsSecretsClient Client { get; }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Client.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// KMS and Secrets Manager through the AWS SDK: KMS makes each data key and wraps it under the key, bound to the entry's
/// context as its encryption context; a rotation asks KMS for new key material at once, and a rewrap re-encrypts under it.
/// The entries are secrets of Secrets Manager.
/// </summary>
internal sealed class AwsSecretsClient : IKeyService, ISecretVault, IDisposable
{
    private const string ContextKey = "prismrag";

    private readonly AwsSecretsOptions _options;

    public AwsSecretsClient(AwsSecretsOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        var credentials = Credentials(options);
        var kms = new AmazonKeyManagementServiceConfig { RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region) };
        var manager = new AmazonSecretsManagerConfig { RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region) };
        if (options.ServiceUrl is { } url)
        {
            kms.ServiceURL = url.ToString();
            manager.ServiceURL = url.ToString();
            kms.AuthenticationRegion = options.Region;
            manager.AuthenticationRegion = options.Region;
        }

        Kms = credentials is null ? new AmazonKeyManagementServiceClient(kms) : new AmazonKeyManagementServiceClient(credentials, kms);
        Secrets = credentials is null ? new AmazonSecretsManagerClient(manager) : new AmazonSecretsManagerClient(credentials, manager);
    }

    internal AmazonKeyManagementServiceClient Kms { get; }

    internal AmazonSecretsManagerClient Secrets { get; }

    /// <inheritdoc />
    public async Task<DataKey> GenerateAsync(string context, CancellationToken cancellationToken)
    {
        var key = await CallAsync(() => Kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = _options.KeyId, KeySpec = KmsDataKeySpec.AES_256, EncryptionContext = Context(context) }, cancellationToken), cancellationToken).ConfigureAwait(false);
        return new DataKey(key.Plaintext.ToArray(), Convert.ToBase64String(key.CiphertextBlob.ToArray()));
    }

    /// <inheritdoc />
    public async Task<byte[]> UnwrapAsync(string wrapped, string context, CancellationToken cancellationToken)
    {
        using var blob = new MemoryStream(Convert.FromBase64String(wrapped));
        var key = await CallAsync(() => Kms.DecryptAsync(new DecryptRequest { CiphertextBlob = blob, KeyId = _options.KeyId, EncryptionContext = Context(context) }, cancellationToken), cancellationToken).ConfigureAwait(false);
        return key.Plaintext.ToArray();
    }

    /// <inheritdoc />
    public async Task<string> RewrapAsync(string wrapped, string context, CancellationToken cancellationToken)
    {
        using var blob = new MemoryStream(Convert.FromBase64String(wrapped));
        var again = await CallAsync(
            () => Kms.ReEncryptAsync(
                new ReEncryptRequest { CiphertextBlob = blob, SourceKeyId = _options.KeyId, SourceEncryptionContext = Context(context), DestinationKeyId = _options.KeyId, DestinationEncryptionContext = Context(context) },
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return Convert.ToBase64String(again.CiphertextBlob.ToArray());
    }

    /// <inheritdoc />
    public Task RotateAsync(CancellationToken cancellationToken) =>
        CallAsync(() => Kms.RotateKeyOnDemandAsync(new RotateKeyOnDemandRequest { KeyId = _options.KeyId }, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task PutAsync(string name, string value, CancellationToken cancellationToken)
    {
        try
        {
            await Secrets.CreateSecretAsync(new CreateSecretRequest { Name = name, SecretString = value }, cancellationToken).ConfigureAwait(false);
        }
        catch (ResourceExistsException)
        {
            await CallAsync(() => Secrets.PutSecretValueAsync(new PutSecretValueRequest { SecretId = name, SecretString = value }, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException failure)
        {
            throw Translate(failure);
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            return (await Secrets.GetSecretValueAsync(new GetSecretValueRequest { SecretId = name }, cancellationToken).ConfigureAwait(false)).SecretString;
        }
        catch (Amazon.SecretsManager.Model.ResourceNotFoundException)
        {
            return null;
        }
        catch (Amazon.SecretsManager.Model.InvalidRequestException)
        {
            // A secret scheduled for deletion cannot be read; to the platform it is gone.
            return null;
        }
        catch (AmazonServiceException failure)
        {
            throw Translate(failure);
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        var request = _options.ForceDeleteWithoutRecovery
            ? new DeleteSecretRequest { SecretId = name, ForceDeleteWithoutRecovery = true }
            : new DeleteSecretRequest { SecretId = name, RecoveryWindowInDays = _options.RecoveryWindowDays };
        try
        {
            await Secrets.DeleteSecretAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Amazon.SecretsManager.Model.ResourceNotFoundException)
        {
            // Already gone.
        }
        catch (Amazon.SecretsManager.Model.InvalidRequestException)
        {
            // Already scheduled for deletion.
        }
        catch (AmazonServiceException failure)
        {
            throw Translate(failure);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? next = null;
        do
        {
            var page = await CallAsync(
                () => Secrets.ListSecretsAsync(new ListSecretsRequest { Filters = [new Amazon.SecretsManager.Model.Filter { Key = FilterNameStringType.Name, Values = [prefix] }], NextToken = next, MaxResults = 100 }, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            foreach (var secret in page.SecretList ?? [])
            {
                if (secret.Name.StartsWith(prefix, StringComparison.Ordinal) && secret.DeletedDate is null)
                {
                    yield return secret.Name;
                }
            }

            next = page.NextToken;
        }
        while (!string.IsNullOrEmpty(next));
    }

    /// <summary>Describes the key, which says whether KMS answers, grants the host access and the key is enabled.</summary>
    public async Task<string> CheckAsync(CancellationToken cancellationToken)
    {
        var key = await CallAsync(() => Kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = _options.KeyId }, cancellationToken), cancellationToken).ConfigureAwait(false);
        return key.KeyMetadata.KeyState.Value;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Kms.Dispose();
        Secrets.Dispose();
    }

    /// <summary>What a refused call means, by its status: a refused credential an authentication failure, a throttled or failing service transient.</summary>
    internal static PortException Translate(AmazonServiceException failure) =>
        failure.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException($"AWS refused the host's credentials: {failure.Message}", failure),
            HttpStatusCode.TooManyRequests => new ThrottledPortException($"AWS throttled the call: {failure.Message}", failure),
            >= HttpStatusCode.InternalServerError => new TransientPortException($"AWS failed the call: {failure.Message}", failure),
            _ when failure.ErrorCode is "ThrottlingException" => new ThrottledPortException($"AWS throttled the call: {failure.Message}", failure),
            _ when failure.ErrorCode is "AccessDeniedException" or "UnrecognizedClientException" or "InvalidSignatureException" => new AuthenticationPortException($"AWS refused the host's credentials: {failure.Message}", failure),
            _ => new PermanentPortException($"AWS refused the call ({failure.ErrorCode}): {failure.Message}", failure),
        };

    private static Dictionary<string, string> Context(string context) => new(StringComparer.Ordinal) { [ContextKey] = context };

    private static BasicAWSCredentials? Credentials(AwsSecretsOptions options)
    {
        if (string.IsNullOrEmpty(options.AccessKeyId))
        {
            return null;
        }

        var secret = !string.IsNullOrEmpty(options.SecretAccessKeyFile) ? File.ReadAllText(options.SecretAccessKeyFile).Trim() : options.SecretAccessKey;
        return new BasicAWSCredentials(options.AccessKeyId, secret);
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AmazonServiceException failure)
        {
            throw Translate(failure);
        }
        catch (Exception failure) when (failure is AmazonClientException or HttpRequestException)
        {
            throw new TransientPortException($"AWS cannot be reached: {failure.Message}", failure);
        }
        catch (OperationCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException("AWS did not answer in time.", failure);
        }
    }
}

/// <summary>Healthy while KMS answers and the key is enabled.</summary>
internal sealed class AwsSecretsHealthCheck(AwsSecretsOptions options) : IHealthCheck, IDisposable
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "secrets.aws";

    private readonly AwsSecretsClient _client = new(options);

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var state = await _client.CheckAsync(cancellationToken).ConfigureAwait(false);
            return state == KeyState.Enabled.Value
                ? HealthCheckResult.Healthy("The KMS key is enabled.")
                : new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, $"The KMS key is {state}.");
        }
        catch (PortException exception)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "AWS KMS cannot be reached or refuses the host.", exception);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}
