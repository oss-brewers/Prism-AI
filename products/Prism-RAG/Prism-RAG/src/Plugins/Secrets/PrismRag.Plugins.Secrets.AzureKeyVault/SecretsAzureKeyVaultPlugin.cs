using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Secrets.AzureKeyVault;
using PrismRag.Plugins.Secrets.Envelope;

[assembly: PrismRagPlugin(typeof(SecretsAzureKeyVaultPlugin))]

namespace PrismRag.Plugins.Secrets.AzureKeyVault;

/// <summary>The secret store on Azure Key Vault, under the provider key <c>azure-key-vault</c>.</summary>
public sealed class SecretsAzureKeyVaultPlugin() : PrismRagPluginBase(PluginId, "Azure Key Vault secret store", PortId.SecretStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "secrets.azure-key-vault";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SecretStore:Provider</c>.</summary>
    public const string ProviderKey = "azure-key-vault";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(AzureKeyVaultSecretsOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder
            .AddSecretStore<AzureKeyVaultSecretStore>(ProviderKey)
            .AddHealthCheck<AzureKeyVaultHealthCheck>(AzureKeyVaultHealthCheck.Name);
    }
}

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault</c> and
/// <c>Prism:Rag:Plugins:SecretStore:Options</c>. The host signs in with its Azure identity (a managed identity, workload
/// identity or the environment's credentials); it needs to get, create and wrap and unwrap with the key, and to get, set,
/// list and delete secrets.
/// </summary>
public sealed class AzureKeyVaultSecretsOptions
{
    /// <summary>The address of the vault, such as <c>https://my-vault.vault.azure.net/</c>.</summary>
    [Required]
    public Uri? VaultUri { get; set; }

    /// <summary>The RSA key that wraps the data keys. The plugin creates it when it is missing, if it may.</summary>
    [Required]
    [RegularExpression("^[0-9A-Za-z-]{1,127}$")]
    public string KeyName { get; set; } = "prismrag-secrets";

    /// <summary>The size of a new version of the key, in bits.</summary>
    [Range(2048, 4096)]
    public int KeySize { get; set; } = 3072;

    /// <summary>The client id of a user-assigned managed identity; empty for the host's default identity.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>
    /// The version of Key Vault's interface to call, such as <c>7.6</c>, for a vault that does not yet serve the newest one
    /// (a sovereign cloud, Azure Stack Hub); empty for the newest the client knows.
    /// </summary>
    [RegularExpression(@"^\d+(\.\d+)+$|^\d{4}-\d{2}-\d{2}$")]
    public string? ApiVersion { get; set; }

    /// <summary>Whether a deleted secret is also purged, so that nothing of it is kept for the vault's retention period. Needs the purge permission.</summary>
    public bool PurgeOnDelete { get; set; }
}

/// <summary>The envelope store over Key Vault's keys and secrets.</summary>
internal sealed class AzureKeyVaultSecretStore : EnvelopeSecretStore
{
    public AzureKeyVaultSecretStore(AzureKeyVaultSecretsOptions options, TimeProvider timeProvider, ILogger<AzureKeyVaultSecretStore> logger)
        : this(AzureKeyVaultClient.Create(options, credential: null, transport: null), timeProvider, logger)
    {
    }

    /// <summary>A store on a client of the caller's making, as the tests' emulator needs.</summary>
    internal AzureKeyVaultSecretStore(AzureKeyVaultClient client, TimeProvider timeProvider, ILogger logger)
        : base(SecretsAzureKeyVaultPlugin.PluginId, SecretsAzureKeyVaultPlugin.ProviderKey, "prismrag", client, client, timeProvider, logger) => Client = client;

    /// <summary>The client of the vault the store calls.</summary>
    internal AzureKeyVaultClient Client { get; }
}

/// <summary>
/// Key Vault through its SDK: data keys are made here and wrapped with RSA-OAEP-256 by the current version of the
/// vault's key, each wrapped key keeping the id of the version that wrapped it; a rotation creates a new version. The
/// entries are secrets of the vault.
/// </summary>
internal sealed class AzureKeyVaultClient(AzureKeyVaultSecretsOptions options, TokenCredential credential, KeyClient keys, SecretClient secrets, CryptographyClientOptions cryptography) : IKeyService, ISecretVault
{
    private volatile KeyVaultKey? _current;

    /// <summary>A client of the configured vault, with the host's identity unless a credential is given.</summary>
    public static AzureKeyVaultClient Create(AzureKeyVaultSecretsOptions options, TokenCredential? credential, Azure.Core.Pipeline.HttpPipelineTransport? transport)
    {
        ArgumentNullException.ThrowIfNull(options);
        var vault = options.VaultUri ?? throw new ArgumentException("The vault's address is required.", nameof(options));
        credential ??= new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = options.ManagedIdentityClientId });
        var version = options.ApiVersion is { Length: > 0 } text ? "V" + text.Replace('.', '_').Replace('-', '_') : null;
        var keyOptions = new KeyClientOptions(Version(version, KeyClientOptions.ServiceVersion.V2025_07_01)) { DisableChallengeResourceVerification = transport is not null };
        var secretOptions = new SecretClientOptions(Version(version, SecretClientOptions.ServiceVersion.V2025_07_01)) { DisableChallengeResourceVerification = transport is not null };
        var cryptographyOptions = new CryptographyClientOptions(Version(version, CryptographyClientOptions.ServiceVersion.V2025_07_01)) { DisableChallengeResourceVerification = transport is not null };
        if (transport is not null)
        {
            keyOptions.Transport = transport;
            secretOptions.Transport = transport;
            cryptographyOptions.Transport = transport;
        }

        return new AzureKeyVaultClient(options, credential, new KeyClient(vault, credential, keyOptions), new SecretClient(vault, credential, secretOptions), cryptographyOptions);
    }

    // The version of the interface by its name, or the newest when none is named.
    private static TVersion Version<TVersion>(string? name, TVersion newest)
        where TVersion : struct, Enum =>
        name is null ? newest : Enum.TryParse<TVersion>(name, ignoreCase: true, out var version) ? version : throw new ArgumentException($"Key Vault's client has no interface version '{name}'.", nameof(name));

    /// <inheritdoc />
    public async Task<DataKey> GenerateAsync(string context, CancellationToken cancellationToken)
    {
        var key = await CurrentAsync(cancellationToken).ConfigureAwait(false);
        var plaintext = RandomNumberGenerator.GetBytes(32);
        var wrapped = await CallAsync(() => Cryptography(key.Id).WrapKeyAsync(KeyWrapAlgorithm.RsaOaep256, plaintext, cancellationToken), cancellationToken).ConfigureAwait(false);
        return new DataKey(plaintext, $"{wrapped.KeyId} {Convert.ToBase64String(wrapped.EncryptedKey)}");
    }

    /// <inheritdoc />
    public async Task<byte[]> UnwrapAsync(string wrapped, string context, CancellationToken cancellationToken)
    {
        var (keyId, encrypted) = Split(wrapped);
        var unwrapped = await CallAsync(() => Cryptography(keyId).UnwrapKeyAsync(KeyWrapAlgorithm.RsaOaep256, encrypted, cancellationToken), cancellationToken).ConfigureAwait(false);
        return unwrapped.Key;
    }

    /// <inheritdoc />
    public async Task<string> RewrapAsync(string wrapped, string context, CancellationToken cancellationToken)
    {
        var key = await UnwrapAsync(wrapped, context, cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await CurrentAsync(cancellationToken).ConfigureAwait(false);
            var again = await CallAsync(() => Cryptography(current.Id).WrapKeyAsync(KeyWrapAlgorithm.RsaOaep256, key, cancellationToken), cancellationToken).ConfigureAwait(false);
            return $"{again.KeyId} {Convert.ToBase64String(again.EncryptedKey)}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <inheritdoc />
    public async Task RotateAsync(CancellationToken cancellationToken)
    {
        // A new version of the key is current from now; the older versions stay enabled and unwrap what they wrapped.
        _current = await CallAsync(() => keys.CreateRsaKeyAsync(NewVersion(), cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task PutAsync(string name, string value, CancellationToken cancellationToken) =>
        CallAsync(() => secrets.SetSecretAsync(name, value, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            return (await CallAsync(() => secrets.GetSecretAsync(name, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false)).Value;
        }
        catch (PermanentPortException failure) when (failure.InnerException is RequestFailedException { Status: 404 })
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var deletion = await secrets.StartDeleteSecretAsync(name, cancellationToken).ConfigureAwait(false);
            if (options.PurgeOnDelete)
            {
                await deletion.WaitForCompletionAsync(cancellationToken).ConfigureAwait(false);
                await secrets.PurgeDeletedSecretAsync(name, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (RequestFailedException failure) when (failure.Status == 404)
        {
            // Already gone.
        }
        catch (RequestFailedException failure)
        {
            throw Translate(failure);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var names = new List<string>();
        try
        {
            await foreach (var secret in secrets.GetPropertiesOfSecretsAsync(cancellationToken).ConfigureAwait(false))
            {
                if (secret.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    names.Add(secret.Name);
                }
            }
        }
        catch (RequestFailedException failure)
        {
            throw Translate(failure);
        }

        foreach (var name in names)
        {
            yield return name;
        }
    }

    /// <summary>Reads the key, which says whether the vault answers and grants the plugin's identity access.</summary>
    public Task<KeyVaultKey> CheckAsync(CancellationToken cancellationToken) => CurrentAsync(cancellationToken, refresh: true);

    /// <summary>What a refused call means: a missing or refused identity is an authentication failure, an overloaded or failing vault transient.</summary>
    internal static PortException Translate(RequestFailedException failure)
    {
        var message = $"Azure Key Vault refused the call ({failure.Status} {failure.ErrorCode}): {failure.Message}";
        return failure.Status switch
        {
            401 or 403 => new AuthenticationPortException(message, failure),
            429 => new ThrottledPortException(message, failure),
            0 or 408 or >= 500 => new TransientPortException(message, failure),
            _ => new PermanentPortException(message, failure),
        };
    }

    private static (Uri KeyId, byte[] Encrypted) Split(string wrapped)
    {
        var space = wrapped.IndexOf(' ', StringComparison.Ordinal);
        return space > 0 && Uri.TryCreate(wrapped[..space], UriKind.Absolute, out var keyId)
            ? (keyId, Convert.FromBase64String(wrapped[(space + 1)..]))
            : throw new PermanentPortException("The wrapped data key was not made by this secret store.");
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (RequestFailedException failure)
        {
            throw Translate(failure);
        }
        catch (AuthenticationFailedException failure)
        {
            throw new AuthenticationPortException($"The host's Azure identity could not sign in to Key Vault: {failure.Message}", failure);
        }
        catch (AggregateException failure)
        {
            // The client's retries gave up on a vault it could not reach.
            throw new TransientPortException($"Azure Key Vault cannot be reached: {failure.InnerExceptions[^1].Message}", failure);
        }
        catch (OperationCanceledException failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException("Azure Key Vault did not answer in time.", failure);
        }
    }

    private static async Task<T> CallAsync<T>(Func<Task<Response<T>>> call, CancellationToken cancellationToken) =>
        (await CallAsync<Response<T>>(call, cancellationToken).ConfigureAwait(false)).Value;

    private CryptographyClient Cryptography(Uri keyId) => new(keyId, credential, cryptography);

    // A new version of the key, for wrapping only. Wrapping is encryption with the key, which some vaults check as such.
    private CreateRsaKeyOptions NewVersion()
    {
        var version = new CreateRsaKeyOptions(options.KeyName) { KeySize = options.KeySize };
        foreach (var operation in new[] { KeyOperation.WrapKey, KeyOperation.UnwrapKey, KeyOperation.Encrypt, KeyOperation.Decrypt })
        {
            version.KeyOperations.Add(operation);
        }

        return version;
    }

    // The current version of the key, created when the vault has none.
    private async Task<KeyVaultKey> CurrentAsync(CancellationToken cancellationToken, bool refresh = false)
    {
        if (!refresh && _current is { } current)
        {
            return current;
        }

        try
        {
            _current = await CallAsync(() => keys.GetKeyAsync(options.KeyName, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (PermanentPortException failure) when (failure.InnerException is RequestFailedException { Status: 404 })
        {
            _current = await CallAsync(() => keys.CreateRsaKeyAsync(NewVersion(), cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return _current;
    }
}

/// <summary>Healthy while the vault answers and lets the host read the key.</summary>
internal sealed class AzureKeyVaultHealthCheck(AzureKeyVaultClient client) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "secrets.azure-key-vault";

    public AzureKeyVaultHealthCheck(AzureKeyVaultSecretsOptions options)
        : this(AzureKeyVaultClient.Create(options, credential: null, transport: null))
    {
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var key = await client.CheckAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"The key '{key.Name}' can be read.");
        }
        catch (PortException exception)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "Azure Key Vault cannot be reached or refuses the host.", exception);
        }
    }
}
