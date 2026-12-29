using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.Json.Nodes;
using Amazon.KeyManagementService.Model;
using Amazon.Runtime;
using Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Plugins.Secrets.Aws;
using PrismRag.Plugins.Secrets.AzureKeyVault;
using PrismRag.Plugins.Secrets.Vault;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Secrets.Tests;

/// <summary>What the stores do beyond the kit, against their emulators: tampering, the refusals, deletion and health.</summary>
[Trait("Category", "Integration")]
public sealed class VaultStoreTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_entry_moved_to_another_scope_or_changed__does_not_decrypt__and_a_foreign_reference_is_refused()
    {
        using var store = new VaultSecretStore(await Emulators.VaultAsync(), Emulators.Clients, TimeProvider.System, NullLogger<VaultSecretStore>.Instance);
        var mine = TenantId.FromGuid(Guid.CreateVersion7());
        var reference = await store.StoreAsync(SecretScope.ForWorkspace(mine), "api-key", "the value", Cancellation);
        var entry = reference.Value["vault:".Length..];
        var stored = (await store.Client.GetAsync(entry, Cancellation))!;
        var elsewhere = entry.Replace(Guid.Parse(mine.Value).ToString("N"), Guid.CreateVersion7().ToString("N"), StringComparison.Ordinal);
        await store.Client.PutAsync(elsewhere, stored, Cancellation);
        var tampered = JsonNode.Parse(stored)!;
        tampered["ciphertext"] = Convert.ToBase64String(new byte[Convert.FromBase64String(tampered["ciphertext"]!.GetValue<string>()).Length]);
        await store.Client.PutAsync(entry, tampered.ToJsonString(), Cancellation);
        await store.Client.PutAsync(entry.Replace(Guid.Parse(mine.Value).ToString("N"), "platform", StringComparison.Ordinal), "not an entry", Cancellation);

        await FluentActions.Awaiting(() => store.RevealAsync(new SecretRef("vault:" + elsewhere), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => store.RevealAsync(reference, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => store.RevealAsync(new SecretRef("dp:0123"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => store.RevealAsync(new SecretRef("vault:prismrag-x-y"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => store.RevealAsync(new SecretRef("vault:" + entry.Replace(Guid.Parse(mine.Value).ToString("N"), "platform", StringComparison.Ordinal)), Cancellation))
            .Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => store.RotateKeysAsync(Cancellation)).Should().ThrowAsync<PermanentPortException>("an entry not written by the store is not rewrapped silently");
    }

    [Fact]
    public async Task A_token_from_a_file__is_read_for_each_call__and_a_refused_token_fails_authentication()
    {
        var options = await Emulators.VaultAsync();
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, options.Token + "\n", Cancellation);
            options.TokenFile = file;
            options.Token = null;
            using var store = new VaultSecretStore(options, Emulators.Clients, TimeProvider.System, NullLogger<VaultSecretStore>.Instance);
            var reference = await store.StoreAsync(SecretScope.Platform, "from-file", "value", Cancellation);

            await File.WriteAllTextAsync(file, "revoked", Cancellation);

            await FluentActions.Awaiting(() => store.RevealAsync(reference, Cancellation)).Should().ThrowAsync<AuthenticationPortException>();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task The_plugin__registers_the_store_with_a_health_check_that_reaches_Vault__and_needs_a_token()
    {
        var options = await Emulators.VaultAsync();
        await using var provider = Host(SecretsVaultPlugin.PluginId, SecretsVaultPlugin.ProviderKey, typeof(SecretsVaultPlugin), new()
        {
            ["Address"] = options.Address.ToString(),
            ["Token"] = options.Token,
        });

        var store = provider.GetRequiredService<PortResolver<ISecretStore>>().Resolve();
        var health = provider.GetRequiredService<VaultHealthCheck>();
        var unreachable = new VaultHealthCheck(new VaultSecretsOptions { Address = new Uri("http://127.0.0.1:9"), Token = "x", Timeout = TimeSpan.FromSeconds(2) }, Emulators.Clients);
        var manifest = new SecretsVaultPlugin().Manifest;

        store.Should().BeOfType<VaultSecretStore>();
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        (await unreachable.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("v", unreachable, HealthStatus.Degraded, null) }, Cancellation)).Status.Should().Be(HealthStatus.Degraded);
        manifest.Implements.Should().Equal(PortId.SecretStore);
        manifest.License.Should().Be("Apache-2.0");
        Validate(new VaultSecretsOptions()).Should().ContainSingle().Which.ErrorMessage.Should().Contain("token");
    }

    internal static ServiceProvider Host(string pluginId, string providerKey, Type plugin, Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = pluginId,
            ["Prism:Rag:Plugins:SecretStore:Provider"] = providerKey,
        };
        foreach (var (key, value) in settings)
        {
            configuration[$"Prism:Rag:Plugins:Catalogue:{pluginId}:{key}"] = value;
        }

        services.AddPrismRagPlugins(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(), new Environment(), PluginCatalog.FromAssemblies(plugin.Assembly));
        return services.BuildServiceProvider();
    }

    internal static List<ValidationResult> Validate(object options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Secrets.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>The Key Vault store against Lowkey Vault, beyond the kit.</summary>
[Trait("Category", "Integration")]
public sealed class AzureKeyVaultStoreTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_deletion_and_a_rotation__leave_the_store_consistent__and_the_health_check_reads_the_key()
    {
        // Lowkey Vault's vaults do not allow purging, so the purge after a deletion is not exercised here.
        var client = await Emulators.AzureKeyVaultAsync();
        using var store = new AzureKeyVaultSecretStore(client, TimeProvider.System, NullLogger<AzureKeyVaultSecretStore>.Instance);
        var kept = await store.StoreAsync(SecretScope.Platform, "kept", "value", Cancellation);
        var gone = await store.StoreAsync(SecretScope.Platform, "gone", "value", Cancellation);

        await store.DeleteAsync(gone, Cancellation);
        await store.DeleteAsync(gone, Cancellation);
        await store.RotateKeysAsync(Cancellation);

        (await store.RevealAsync(kept, Cancellation)).Should().Be("value");
        await FluentActions.Awaiting(() => store.RevealAsync(gone, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        (await new AzureKeyVaultHealthCheck(client).CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task The_plugin__registers_the_store__and_needs_the_vaults_address()
    {
        await using var provider = VaultStoreTests.Host(SecretsAzureKeyVaultPlugin.PluginId, SecretsAzureKeyVaultPlugin.ProviderKey, typeof(SecretsAzureKeyVaultPlugin), new()
        {
            ["VaultUri"] = "https://example.vault.azure.net/",
        });
        var unreachable = new AzureKeyVaultHealthCheck(await Emulators.AzureKeyVaultAsync(options => options.VaultUri = new Uri("https://127.0.0.1:9")));

        provider.GetRequiredService<PortResolver<ISecretStore>>().Resolve().Should().BeOfType<AzureKeyVaultSecretStore>();
        (await unreachable.CheckHealthAsync(new HealthCheckContext { Registration = new HealthCheckRegistration("k", unreachable, HealthStatus.Degraded, null) }, Cancellation)).Status.Should().Be(HealthStatus.Degraded);
        new SecretsAzureKeyVaultPlugin().Manifest.License.Should().Be("MIT");
        VaultStoreTests.Validate(new AzureKeyVaultSecretsOptions()).Should().ContainSingle().Which.MemberNames.Should().Contain(nameof(AzureKeyVaultSecretsOptions.VaultUri));
        FluentActions.Invoking(() => AzureKeyVaultClient.Create(new AzureKeyVaultSecretsOptions { VaultUri = new Uri("https://x.vault.azure.net/"), ApiVersion = "1.0" }, null, null)).Should().Throw<ArgumentException>();
    }
}

/// <summary>The AWS store against Moto, beyond the kit.</summary>
[Trait("Category", "Integration")]
public sealed class AwsStoreTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_deletion_with_a_recovery_window__hides_the_secret__and_the_health_check_reads_the_keys_state()
    {
        var options = await Emulators.AwsAsync();
        options.ForceDeleteWithoutRecovery = false;
        using var store = new AwsSecretStore(options, TimeProvider.System, NullLogger<AwsSecretStore>.Instance);
        var reference = await store.StoreAsync(SecretScope.ForWorkspace(TenantId.New()), "api-key", "value", Cancellation);

        await store.DeleteAsync(reference, Cancellation);
        await store.DeleteAsync(reference, Cancellation);

        await FluentActions.Awaiting(() => store.RevealAsync(reference, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        using var health = new AwsSecretsHealthCheck(options);
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Healthy);
        await store.Client.Kms.DisableKeyAsync(new DisableKeyRequest { KeyId = options.KeyId }, Cancellation);
        (await health.CheckHealthAsync(new HealthCheckContext(), Cancellation)).Status.Should().Be(HealthStatus.Unhealthy, "the key is disabled");
    }

    [Fact]
    public async Task The_plugin__registers_the_store__and_an_unreachable_endpoint_is_transient()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "emulator\n", Cancellation);
            await using var provider = VaultStoreTests.Host(SecretsAwsPlugin.PluginId, SecretsAwsPlugin.ProviderKey, typeof(SecretsAwsPlugin), new()
            {
                ["KeyId"] = "alias/prismrag",
                ["ServiceUrl"] = "http://127.0.0.1:9",
                ["AccessKeyId"] = "emulator",
                ["SecretAccessKeyFile"] = file,
            });

            var store = provider.GetRequiredService<PortResolver<ISecretStore>>().Resolve();

            store.Should().BeOfType<AwsSecretStore>();
            await FluentActions.Awaiting(() => store.StoreAsync(SecretScope.Platform, "x", "y", Cancellation)).Should().ThrowAsync<TransientPortException>();
            VaultStoreTests.Validate(new AwsSecretsOptions()).Should().ContainSingle().Which.MemberNames.Should().Contain(nameof(AwsSecretsOptions.KeyId));
        }
        finally
        {
            File.Delete(file);
        }
    }
}

/// <summary>What each vault's refusals mean to the platform, without a vault.</summary>
[Trait("Category", "Unit")]
public sealed class VaultErrorTests
{
    [Theory]
    [InlineData(401, typeof(AuthenticationPortException))]
    [InlineData(403, typeof(AuthenticationPortException))]
    [InlineData(429, typeof(ThrottledPortException))]
    [InlineData(503, typeof(TransientPortException))]
    [InlineData(0, typeof(TransientPortException))]
    [InlineData(400, typeof(PermanentPortException))]
    public void A_Key_Vault_refusal__is_translated_by_its_status(int status, Type expected) =>
        AzureKeyVaultClient.Translate(new RequestFailedException(status, "refused")).Should().BeOfType(expected);

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "x", typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.BadRequest, "AccessDeniedException", typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, "x", typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.BadRequest, "ThrottlingException", typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.InternalServerError, "x", typeof(TransientPortException))]
    [InlineData(HttpStatusCode.BadRequest, "ValidationException", typeof(PermanentPortException))]
    public void An_AWS_refusal__is_translated_by_its_status_and_code(HttpStatusCode status, string code, Type expected) =>
        AwsSecretsClient.Translate(new AmazonServiceException("refused", ErrorType.Sender, code, "request", status)).Should().BeOfType(expected);

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ThrottledPortException))]
    [InlineData(HttpStatusCode.BadGateway, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(PermanentPortException))]
    public async Task A_Vault_refusal__is_translated_by_its_status(HttpStatusCode status, Type expected)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("PrismRag.Secrets.Vault").ConfigurePrimaryHttpMessageHandler(() => new Answer(status));
        await using var provider = services.BuildServiceProvider();
        var client = new VaultClient(new VaultSecretsOptions { Token = "t" }, provider.GetRequiredService<IHttpClientFactory>());

        var failure = await FluentActions.Awaiting(() => client.UnwrapAsync("vault:v1:x", "c", TestContext.Current.CancellationToken)).Should().ThrowAsync<PortException>();

        failure.Which.Should().BeOfType(expected);
        (await client.HealthAsync(TestContext.Current.CancellationToken)).Healthy.Should().Be(status == HttpStatusCode.TooManyRequests, "a standby answers 429 and is healthy");
    }

    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("""{"errors":["refused"]}""") });
    }
}
