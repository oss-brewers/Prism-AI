using System.Text;
using System.Text.Json.Nodes;
using Amazon.KeyManagementService.Model;
using Azure.Core;
using Azure.Core.Pipeline;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Plugins.Secrets.Aws;
using PrismRag.Plugins.Secrets.AzureKeyVault;
using PrismRag.Plugins.Secrets.Vault;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Secrets.Tests;

/// <summary>The emulators the stores are tested against, each started once for the assembly and removed with it.</summary>
internal static class Emulators
{
    /// <summary>OpenBao, the open-source fork of Vault, in development mode: in memory, unsealed, KV version 2 at <c>secret/</c>.</summary>
    public const string OpenBaoImage = "openbao/openbao:2.4.1";

    /// <summary>Lowkey Vault, a test double of Azure Key Vault's keys and secrets.</summary>
    public const string LowkeyVaultImage = "nagyesta/lowkey-vault:4.0.0";

    /// <summary>Moto's server, a test double of AWS, here of KMS and Secrets Manager.</summary>
    public const string MotoImage = "motoserver/moto:5.1.14";

    private static readonly Lazy<Task<(IContainer Container, string Token)>> _openBao = new(StartOpenBaoAsync);
    private static readonly Lazy<Task<IContainer>> _lowkeyVault = new(() => StartAsync(new ContainerBuilder(LowkeyVaultImage)
        .WithEnvironment("LOWKEY_ARGS", "--LOWKEY_VAULT_RELAXED_PORTS=true")
        .WithPortBinding(8443, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Started LowkeyVaultApp"))));

    private static readonly Lazy<Task<IContainer>> _moto = new(() => StartAsync(new ContainerBuilder(MotoImage)
        .WithPortBinding(5000, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(5000).ForPath("/moto-api/")))));

    private static readonly ServiceProvider _services = BuildServices();

    /// <summary>The host's HTTP client factory, as the plugins get it.</summary>
    public static IHttpClientFactory Clients => _services.GetRequiredService<IHttpClientFactory>();

    /// <summary>The settings of a store on OpenBao, with a transit key of its own.</summary>
    public static async Task<VaultSecretsOptions> VaultAsync()
    {
        var (container, token) = await _openBao.Value.ConfigureAwait(false);
        return new VaultSecretsOptions
        {
            Address = new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(8200)}"),
            Token = token,
            TransitKey = $"tck-{IdFactory.System.NewGuid():N}",
            KvPath = $"tck-{IdFactory.System.NewGuid():N}",
        };
    }

    /// <summary>A store on Lowkey Vault, with a key of its own, through a transport that trusts the emulator's own certificate.</summary>
    public static async Task<AzureKeyVaultClient> AzureKeyVaultAsync(Action<AzureKeyVaultSecretsOptions>? configure = null)
    {
        var container = await _lowkeyVault.Value.ConfigureAwait(false);
        var options = new AzureKeyVaultSecretsOptions
        {
            VaultUri = new Uri($"https://localhost:{container.GetMappedPublicPort(8443)}"),
            KeyName = $"tck-{IdFactory.System.NewGuid():N}",
            KeySize = 2048,

            // Lowkey Vault 4.0 serves the interface up to version 7.6.
            ApiVersion = "7.6",
        };
        configure?.Invoke(options);
        return AzureKeyVaultClient.Create(options, new EmulatorCredential(), new HttpClientTransport(Clients.CreateClient(TrustingClient)));
    }

    /// <summary>The settings of a store on Moto, with a KMS key of its own.</summary>
    public static async Task<AwsSecretsOptions> AwsAsync()
    {
        var container = await _moto.Value.ConfigureAwait(false);
        var options = new AwsSecretsOptions
        {
            ServiceUrl = new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(5000)}"),
            Region = "us-east-1",
            AccessKeyId = "emulator",
            SecretAccessKey = "emulator",
            ForceDeleteWithoutRecovery = true,
        };
        using var client = new AwsSecretsClient(options);
        var key = await client.Kms.CreateKeyAsync(new CreateKeyRequest { Description = "TCK-SECRET" }).ConfigureAwait(false);
        options.KeyId = key.KeyMetadata.KeyId;
        return options;
    }

    private const string TrustingClient = "lowkey-vault";

    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddHttpClient();

        // The emulator serves HTTPS with a certificate of its own making, which the tests trust and nothing else does.
        services.AddHttpClient(TrustingClient).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        });
        return services.BuildServiceProvider();
    }

    private static async Task<(IContainer, string)> StartOpenBaoAsync()
    {
        var token = $"tck-{IdFactory.System.NewGuid():N}";
        var container = await StartAsync(new ContainerBuilder(OpenBaoImage)
            .WithEnvironment("BAO_DEV_ROOT_TOKEN_ID", token)
            .WithEnvironment("BAO_DEV_LISTEN_ADDRESS", "0.0.0.0:8200")
            .WithPortBinding(8200, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8200).ForPath("/v1/sys/health")))).ConfigureAwait(false);

        // Development mode mounts KV version 2 at secret/; the transit engine is mounted here.
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"http://{container.Hostname}:{container.GetMappedPublicPort(8200)}/v1/sys/mounts/transit"))
        {
            Content = new StringContent(new JsonObject { ["type"] = "transit" }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Vault-Token", token);
        using var response = await Clients.CreateClient().SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return (container, token);
    }

    private static async Task<IContainer> StartAsync(ContainerBuilder builder)
    {
        var container = builder.Build();
        await container.StartAsync().ConfigureAwait(false);
        return container;
    }

    /// <summary>Lowkey Vault takes any bearer token; the client asks for one after the vault's challenge.</summary>
    private sealed class EmulatorCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => new("emulator", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}

/// <summary>A store on its emulator, and what the emulator holds at rest under the store's prefix.</summary>
public abstract class VaultStoreFixture : SecretStoreFixture
{
    private ISecretStore? _store;

    public override ISecretStore Secrets => _store!;

    private protected abstract Task<(ISecretStore Store, Func<CancellationToken, Task<IReadOnlyList<byte[]>>> Read)> CreateAsync();

    private Func<CancellationToken, Task<IReadOnlyList<byte[]>>>? _read;

    public override async ValueTask InitializeAsync() => (_store, _read) = await CreateAsync();

    public override async Task<IReadOnlyList<byte[]>?> ReadStoredPayloadsAsync(CancellationToken cancellationToken) => await _read!(cancellationToken);

    public override async ValueTask DisposeAsync()
    {
        (_store as IDisposable)?.Dispose();
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Every entry a vault holds under the store's prefix, as bytes.</summary>
    private protected static async Task<IReadOnlyList<byte[]>> ReadAllAsync(
        Func<string, CancellationToken, IAsyncEnumerable<string>> list, Func<string, CancellationToken, Task<string?>> get, CancellationToken cancellationToken)
    {
        var payloads = new List<byte[]>();
        await foreach (var name in list("prismrag-", cancellationToken))
        {
            if (await get(name, cancellationToken) is { } value)
            {
                payloads.Add(Encoding.UTF8.GetBytes(value));
            }
        }

        return payloads;
    }
}

public sealed class OpenBaoFixture : VaultStoreFixture
{
    private protected override async Task<(ISecretStore Store, Func<CancellationToken, Task<IReadOnlyList<byte[]>>> Read)> CreateAsync()
    {
        var store = new VaultSecretStore(await Emulators.VaultAsync(), Emulators.Clients, TimeProvider.System, NullLogger<VaultSecretStore>.Instance);
        return (store, cancellationToken => ReadAllAsync(store.Client.ListAsync, store.Client.GetAsync, cancellationToken));
    }
}

public sealed class LowkeyVaultFixture : VaultStoreFixture
{
    private protected override async Task<(ISecretStore Store, Func<CancellationToken, Task<IReadOnlyList<byte[]>>> Read)> CreateAsync()
    {
        var store = new AzureKeyVaultSecretStore(await Emulators.AzureKeyVaultAsync(), TimeProvider.System, NullLogger<AzureKeyVaultSecretStore>.Instance);
        return (store, cancellationToken => ReadAllAsync(store.Client.ListAsync, store.Client.GetAsync, cancellationToken));
    }
}

public sealed class MotoFixture : VaultStoreFixture
{
    private protected override async Task<(ISecretStore Store, Func<CancellationToken, Task<IReadOnlyList<byte[]>>> Read)> CreateAsync()
    {
        var store = new AwsSecretStore(await Emulators.AwsAsync(), TimeProvider.System, NullLogger<AwsSecretStore>.Instance);
        return (store, cancellationToken => ReadAllAsync(store.Client.ListAsync, store.Client.GetAsync, cancellationToken));
    }
}

/// <summary><c>TCK-SECRET</c> against Vault's transit and KV engines on OpenBao.</summary>
[Trait("Category", "Conformance")]
public sealed class VaultSecretStoreConformance(OpenBaoFixture fixture) : SecretStoreConformanceTests<OpenBaoFixture>(fixture), IClassFixture<OpenBaoFixture>;

/// <summary><c>TCK-SECRET</c> against Key Vault's keys and secrets on Lowkey Vault.</summary>
[Trait("Category", "Conformance")]
public sealed class AzureKeyVaultSecretStoreConformance(LowkeyVaultFixture fixture) : SecretStoreConformanceTests<LowkeyVaultFixture>(fixture), IClassFixture<LowkeyVaultFixture>;

/// <summary><c>TCK-SECRET</c> against KMS and Secrets Manager on Moto.</summary>
[Trait("Category", "Conformance")]
public sealed class AwsSecretStoreConformance(MotoFixture fixture) : SecretStoreConformanceTests<MotoFixture>(fixture), IClassFixture<MotoFixture>;
