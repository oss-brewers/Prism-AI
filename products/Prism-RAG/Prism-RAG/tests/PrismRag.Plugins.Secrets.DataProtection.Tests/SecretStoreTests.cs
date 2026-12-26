using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Security;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Secrets.DataProtection.Tests;

/// <summary>The store on a database of its own, its key ring encrypted with a key-encryption key.</summary>
public sealed class DataProtectionSecretStoreFixture : SecretStoreFixture
{
    private string _database = null!;
    private DataProtectionSecretStore? _store;

    public override ISecretStore Secrets => _store!;

    public override async ValueTask InitializeAsync()
    {
        _database = await SecretsServer.CreateDatabaseAsync(CancellationToken.None);
        _store = SecretsServer.Store(_database);
    }

    // A dump of the two tables: every secret's ciphertext and every key of the ring.
    public override async Task<IReadOnlyList<byte[]>?> ReadStoredPayloadsAsync(CancellationToken cancellationToken) =>
        [
            .. await SecretsServer.ReadAsync(_database, "SELECT ciphertext FROM secrets", cancellationToken),
            .. await SecretsServer.ReadAsync(_database, "SELECT xml FROM data_protection_keys", cancellationToken),
        ];

    public override ValueTask DisposeAsync()
    {
        _store?.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class DataProtectionSecretStoreConformance(DataProtectionSecretStoreFixture fixture)
    : SecretStoreConformanceTests<DataProtectionSecretStoreFixture>(fixture), IClassFixture<DataProtectionSecretStoreFixture>;

[Trait("Category", "Integration")]
public sealed partial class DataProtectionSecretStoreTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reveal__a_secret_of_workspace_a__cannot_be_decrypted_as_workspace_b()
    {
        var database = await SecretsServer.CreateDatabaseAsync(Cancellation);
        using var store = SecretsServer.Store(database);
        var a = WorkspaceId.New();
        var b = WorkspaceId.New();
        var reference = await store.StoreAsync(SecretScope.ForWorkspace(a), "api-key", "sk-of-workspace-a", Cancellation);
        var ciphertext = (await SecretsServer.ReadAsync(database, "SELECT ciphertext FROM secrets", Cancellation)).Single();

        var asB = () => store.ProtectorFor(b).Unprotect(ciphertext);
        await SecretsServer.ExecuteAsync(database, $"UPDATE secrets SET workspace_id = '{b.Value}'", Cancellation);
        var moved = () => store.RevealAsync(reference, Cancellation);

        asB.Should().Throw<CryptographicException>();
        store.ProtectorFor(a).Unprotect(ciphertext).Should().NotBeEmpty();
        await moved.Should().ThrowAsync<PermanentPortException>().WithMessage("*moved*");
    }

    [Fact]
    public async Task Rotate__re_encrypts_with_a_new_key_and_retires_the_old_one_which_still_reads_what_it_wrote()
    {
        var database = await SecretsServer.CreateDatabaseAsync(Cancellation);
        using var store = SecretsServer.Store(database);
        var workspace = WorkspaceId.New();
        var reference = await store.StoreAsync(SecretScope.ForWorkspace(workspace), "api-key", "before the rotation", Cancellation);
        var before = (await SecretsServer.ReadAsync(database, "SELECT ciphertext FROM secrets", Cancellation)).Single();

        await store.RotateKeysAsync(Cancellation);
        var after = (await SecretsServer.ReadAsync(database, "SELECT ciphertext FROM secrets", Cancellation)).Single();

        KeyIdOf(after).Should().NotEqual(KeyIdOf(before), "every secret is encrypted again with the new key");
        var retired = () => store.ProtectorFor(workspace).Unprotect(before);
        retired.Should().Throw<CryptographicException>("the old key is retired: nothing new is encrypted with it");
        var stillReadable = ((IPersistedDataProtector)store.ProtectorFor(workspace)).DangerousUnprotect(before, ignoreRevocationErrors: true, out _, out var revoked);
        System.Text.Encoding.UTF8.GetString(stillReadable).Should().Be("before the rotation", "a retired key stays in the ring to read what it wrote");
        revoked.Should().BeTrue();
        (await store.RevealAsync(reference, Cancellation)).Should().Be("before the rotation");
        var ring = string.Join("\n", (await SecretsServer.ReadAsync(database, "SELECT xml FROM data_protection_keys", Cancellation)).Select(System.Text.Encoding.UTF8.GetString));
        ring.Should().Contain("<revocation");
    }

    [Fact]
    public async Task KeyRing__is_stored_encrypted_and_another_host_with_the_same_key_reads_the_secrets()
    {
        var database = await SecretsServer.CreateDatabaseAsync(Cancellation);
        var key = SecretsServer.NewKey();
        using var first = SecretsServer.Store(database, key);
        using var second = SecretsServer.Store(database, key);
        using var stranger = SecretsServer.Store(database);
        var reference = await first.StoreAsync(SecretScope.Platform, "provider-key", "shared between hosts", Cancellation);

        var ring = System.Text.Encoding.UTF8.GetString((await SecretsServer.ReadAsync(database, "SELECT xml FROM data_protection_keys", Cancellation)).Single());
        var wrongKey = () => stranger.RevealAsync(reference, Cancellation);

        ring.Should().Contain("encryptedKey").And.NotContain("<masterKey", "the key itself is never stored in the clear");
        (await second.RevealAsync(reference, Cancellation)).Should().Be("shared between hosts");
        await wrongKey.Should().ThrowAsync<PermanentPortException>("a host with another key-encryption key cannot read the ring");
    }

    [Fact]
    public async Task KeyRing__protected_with_a_certificate__works_end_to_end()
    {
        var database = await SecretsServer.CreateDatabaseAsync(Cancellation);
        var path = Path.Combine(Path.GetTempPath(), $"prismrag-kek-{IdFactory.System.NewGuid():N}.pfx");
        using (var rsa = RSA.Create(2048))
        {
            var request = new CertificateRequest("CN=PrismRag key ring test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(TimeProvider.System.GetUtcNow().AddDays(-1), TimeProvider.System.GetUtcNow().AddDays(1));
            await File.WriteAllBytesAsync(path, certificate.Export(X509ContentType.Pfx, "test-password"), Cancellation);
        }

        try
        {
            using var store = new DataProtectionSecretStore(
                new DataProtectionSecretsOptions { ConnectionString = database, KeyEncryption = KeyEncryption.Certificate, CertificatePath = path, CertificatePassword = "test-password" },
                new TestEnvironment("Production"),
                TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<DataProtectionSecretStore>.Instance);
            var reference = await store.StoreAsync(SecretScope.Platform, "provider-key", "behind a certificate", Cancellation);

            (await store.RevealAsync(reference, Cancellation)).Should().Be("behind a certificate");
            System.Text.Encoding.UTF8.GetString((await SecretsServer.ReadAsync(database, "SELECT xml FROM data_protection_keys", Cancellation)).Single()).Should().Contain("EncryptedData");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(KeyEncryption.Key, "not base64!", null, "*Key setting is not base64*")]
    [InlineData(KeyEncryption.Key, "AAAA", null, "*32 bytes*")]
    [InlineData(KeyEncryption.Certificate, null, "missing.pfx", "*CertificatePath*")]
    public void Options__wrong_key_encryption_settings__are_refused_naming_them(KeyEncryption encryption, string? key, string? certificate, string message)
    {
        var act = () => new DataProtectionSecretStore(
            new DataProtectionSecretsOptions { ConnectionString = "Host=localhost;Database=never_opened", KeyEncryption = encryption, Key = key, CertificatePath = certificate },
            new TestEnvironment(),
            TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DataProtectionSecretStore>.Instance);

        act.Should().Throw<InvalidOperationException>().WithMessage(message);
    }

    [Fact]
    public void Production__without_a_key_encryption_key__fails_start_up()
    {
        var plugin = () => Host("Production", keyEncryption: null);
        var store = () => new DataProtectionSecretStore(
            new DataProtectionSecretsOptions { ConnectionString = "Host=localhost;Database=never_opened" },
            new TestEnvironment("Production"),
            TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DataProtectionSecretStore>.Instance);

        plugin.Should().Throw<Exception>().Where(exception => exception.ToString().Contains("KeyEncryption", StringComparison.Ordinal));
        store.Should().Throw<InvalidOperationException>().WithMessage("*Production needs a key-encryption key*");
    }

    [Fact]
    public async Task Reveal__is_counted_and_logged_at_debug_without_the_value()
    {
        var database = await SecretsServer.CreateDatabaseAsync(Cancellation);
        using var capture = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(capture));
        using var store = SecretsServer.Store(database, logger: factory.CreateLogger<DataProtectionSecretStore>());
        long reveals = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == "prism.rag.secrets.reveals")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref reveals, value));
        listener.Start();
        var reference = await store.StoreAsync(SecretScope.Platform, "provider-key", "counted-not-logged", Cancellation);

        await store.RevealAsync(reference, Cancellation);
        await store.RevealAsync(reference, Cancellation);

        Interlocked.Read(ref reveals).Should().Be(2);
        capture.Entries.Should().Contain(entry => entry.Contains(reference.Value, StringComparison.Ordinal));
        capture.All.Should().NotContain("counted-not-logged");
    }

    [Fact]
    public async Task Reveal__a_reference_of_another_store__fails_permanently()
    {
        using var store = SecretsServer.Store(await SecretsServer.CreateDatabaseAsync(Cancellation));

        var act = () => store.RevealAsync(new SecretRef("mem:platform:x:1"), Cancellation);

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*not issued by this secret store*");
    }

    /// <summary>
    /// The completion criterion: nothing logged anywhere in a host's pipeline holds a secret's value, whether the
    /// store logs, a caller logs a property named like a secret, or a caller logs a revealed value by mistake.
    /// </summary>
    [Fact]
    public async Task Logs__of_a_host_using_the_store__hold_no_secret_value()
    {
        const string Value = "sk-live-fixture-secret-0123456789";
        var database = await SecretsServer.CreateDatabaseAsync(Cancellation);
        using var capture = new CapturingLoggerProvider();
        await using var provider = Host("Development", "Key", database, capture).BuildServiceProvider();
        var secrets = provider.GetRequiredService<ISecretStore>();
        var logger = provider.GetRequiredService<ILogger<DataProtectionSecretStoreTests>>();

        var reference = await secrets.StoreAsync(SecretScope.ForWorkspace(WorkspaceId.New()), "provider-key", Value, Cancellation);
        var revealed = await secrets.RevealAsync(reference, Cancellation);
        await secrets.RotateKeysAsync(Cancellation);
        LogConnecting(logger, revealed);
        LogRefused(logger, "the key " + revealed);
        LogFailed(logger, reference.Value, new InvalidOperationException($"401 for key {revealed}"));

        secrets.Should().BeOfType<RedactingSecretStore>();
        capture.Entries.Should().HaveCountGreaterThan(3);
        capture.All.Should().NotContain(Value);
        capture.All.Should().Contain(SecretRedactor.Mask).And.Contain(reference.Value);
    }

    private static IServiceCollection Host(string environment, string? keyEncryption, string database = "Host=localhost;Database=never_opened", CapturingLoggerProvider? capture = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = SecretsDataProtectionPlugin.PluginId,
            ["Prism:Rag:Plugins:SecretStore:Provider"] = SecretsDataProtectionPlugin.ProviderKey,
            ["Prism:Rag:Plugins:SecretStore:Options:ConnectionString"] = database,
            ["Prism:Rag:Plugins:SecretStore:Options:KeyEncryption"] = keyEncryption,
            ["Prism:Rag:Plugins:SecretStore:Options:Key"] = keyEncryption == "Key" ? SecretsServer.NewKey() : null,
        };
        var hostEnvironment = new TestEnvironment(environment);
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(hostEnvironment);
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Debug);
            if (capture is not null)
            {
                logging.AddProvider(capture);
            }
        });
        services.AddPrismRagSecretRedaction();
        services.AddPrismRagPlugins(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), hostEnvironment, PluginCatalog.FromAssemblies(typeof(SecretsDataProtectionPlugin).Assembly));
        return services;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting with {ApiKey}")]
    private static partial void LogConnecting(ILogger logger, string apiKey);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The provider refused {Detail}")]
    private static partial void LogRefused(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "The call failed for {Reference}")]
    private static partial void LogFailed(ILogger logger, string reference, Exception exception);

    // A Data Protection payload starts with a 4-byte magic header, then the 16-byte id of the key that wrote it.
    private static byte[] KeyIdOf(byte[] payload) => payload[4..20];
}
