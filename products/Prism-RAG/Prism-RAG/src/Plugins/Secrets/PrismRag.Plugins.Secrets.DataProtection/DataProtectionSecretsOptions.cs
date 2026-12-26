using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Secrets.DataProtection;

/// <summary>What protects the key ring, which itself protects the secrets.</summary>
public enum KeyEncryption
{
    /// <summary>Nothing: the key ring is stored as it is. For development only; refused in production.</summary>
    None,

    /// <summary>A 256-bit key supplied from outside the database, such as an environment variable (<see cref="DataProtectionSecretsOptions.Key"/>).</summary>
    Key,

    /// <summary>An X.509 certificate with its private key (<see cref="DataProtectionSecretsOptions.CertificatePath"/>).</summary>
    Certificate,
}

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:secrets.dataprotection</c> and
/// <c>Prism:Rag:Plugins:SecretStore:Options</c>.
/// </summary>
public sealed class DataProtectionSecretsOptions
{
    /// <summary>The platform's database, whose migrator created the plugin's tables. The login needs only to read and write rows.</summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>What protects the key ring. Production refuses <see cref="KeyEncryption.None"/>.</summary>
    public KeyEncryption KeyEncryption { get; set; } = KeyEncryption.None;

    /// <summary>The key-encryption key for <see cref="KeyEncryption.Key"/>: 32 bytes, base64-encoded. Supplied from the environment, never stored in the database.</summary>
    public string? Key { get; set; }

    /// <summary>The certificate file (PKCS #12) for <see cref="KeyEncryption.Certificate"/>.</summary>
    public string? CertificatePath { get; set; }

    /// <summary>The password of the certificate file, if it has one.</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>How long a key of the ring is used for new secrets before a new one takes over. Old keys stay to read old secrets.</summary>
    public TimeSpan KeyLifetime { get; set; } = TimeSpan.FromDays(90);
}
