using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Infrastructure.Security;

namespace PrismRag.Plugins.Secrets.DataProtection;

/// <summary>
/// Decrypts the keys of a ring written before the key ring moved to <see cref="DatabaseKeyRing"/>: each stored key names
/// the type that decrypts it, and this was that type. Keys written since name <see cref="Infrastructure.Security.AesGcmXmlDecryptor"/>.
/// </summary>
internal sealed class AesGcmXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement) => services.GetRequiredService<KeyEncryptionKey>().Decrypt(encryptedElement);
}

/// <summary>
/// Builds the plugin's own Data Protection: a container of its own, so that the hosts' Data Protection (for cookies,
/// for example) is neither replaced nor shared. The key ring is in the table <c>data_protection_keys</c>; what protects
/// it is not in the database (<see cref="DatabaseKeyRing"/>).
/// </summary>
internal static class DataProtectionSetup
{
    /// <summary>The application name all hosts share, so that one host reads what another protected.</summary>
    public const string ApplicationName = "PrismRag.Secrets";

    /// <summary>The table of the key ring, which the plugin's script creates.</summary>
    public const string KeyTable = "data_protection_keys";

    /// <exception cref="InvalidOperationException">The key-encryption settings are missing or wrong, or production has none.</exception>
    public static ServiceProvider Build(DataProtectionSecretsOptions options, bool isProduction, NpgsqlDataSource source)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = new KeyRingSettings
        {
            KeyEncryption = options.KeyEncryption switch
            {
                KeyEncryption.None => KeyRingEncryption.None,
                KeyEncryption.Key => KeyRingEncryption.Key,
                KeyEncryption.Certificate => KeyRingEncryption.Certificate,
                _ => throw new InvalidOperationException($"The KeyEncryption setting '{options.KeyEncryption}' is not known."),
            },
            Key = options.Key,
            CertificatePath = options.CertificatePath,
            CertificatePassword = options.CertificatePassword,
            KeyLifetime = options.KeyLifetime,
        };

        var services = new ServiceCollection();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        services.AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToDatabase(_ => source, KeyTable, settings, isProduction, "The secret store's key ring");
        return services.BuildServiceProvider();
    }
}
