using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Secrets.DataProtection;

[assembly: PrismRagPlugin(typeof(SecretsDataProtectionPlugin))]

namespace PrismRag.Plugins.Secrets.DataProtection;

/// <summary>
/// The secret store on Data Protection, under the provider key <c>dataprotection</c>. In production the plugin
/// refuses to start without a key-encryption key, because the key ring would otherwise sit unencrypted beside the
/// secrets it protects.
/// </summary>
public sealed class SecretsDataProtectionPlugin() : PrismRagPluginBase(PluginId, "Data Protection secret store", PortId.SecretStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "secrets.dataprotection";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SecretStore:Provider</c>.</summary>
    public const string ProviderKey = "dataprotection";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(DataProtectionSecretsOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Checked here, before anything runs, so that a production host without key encryption does not start.
        var encryption = builder.Configuration[nameof(DataProtectionSecretsOptions.KeyEncryption)];
        if (builder.Environment.IsProduction() && (string.IsNullOrWhiteSpace(encryption) || string.Equals(encryption, nameof(KeyEncryption.None), StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "The secret store's key ring would be stored unencrypted. Production needs a key-encryption key: set the KeyEncryption setting to Key (with Key) or Certificate (with CertificatePath).");
        }

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.AddSecretStore<DataProtectionSecretStore>(ProviderKey);
    }
}
