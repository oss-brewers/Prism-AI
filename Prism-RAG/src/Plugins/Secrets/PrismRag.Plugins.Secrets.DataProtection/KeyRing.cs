using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace PrismRag.Plugins.Secrets.DataProtection;

/// <summary>Keeps the Data Protection key ring in the table <c>data_protection_keys</c>, one row per key.</summary>
internal sealed class DatabaseXmlRepository(NpgsqlDataSource source) : IXmlRepository
{
    // Data Protection reads and writes its key ring synchronously; the calls are rare (start-up, rotation).
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = source.OpenConnection();
        using var command = new NpgsqlCommand("SELECT xml FROM data_protection_keys ORDER BY id", connection);
        using var reader = command.ExecuteReader();
        var elements = new List<XElement>();
        while (reader.Read())
        {
            elements.Add(XElement.Parse(reader.GetString(0)));
        }

        return elements;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var connection = source.OpenConnection();
        using var command = new NpgsqlCommand("INSERT INTO data_protection_keys (friendly_name, xml) VALUES (@name, @xml)", connection);
        command.Parameters.AddWithValue("name", (object?)friendlyName ?? DBNull.Value);
        command.Parameters.AddWithValue("xml", element.ToString(SaveOptions.DisableFormatting));
        command.ExecuteNonQuery();
    }
}

/// <summary>The key-encryption key of <see cref="KeyEncryption.Key"/>: 32 bytes from outside the database.</summary>
internal sealed class KeyEncryptionKey
{
    public KeyEncryptionKey(byte[] key)
    {
        if (key.Length != 32)
        {
            throw new ArgumentException("A key-encryption key is 32 bytes.", nameof(key));
        }

        Bytes = key;
        Id = Convert.ToHexStringLower(SHA256.HashData(key))[..16];
    }

    public byte[] Bytes { get; }

    /// <summary>A name for the key that does not reveal it, written beside each key it encrypts.</summary>
    public string Id { get; }
}

/// <summary>Encrypts a key of the ring with AES-GCM under the key-encryption key.</summary>
internal sealed class AesGcmXmlEncryptor(KeyEncryptionKey key) : IXmlEncryptor
{
    internal static readonly XName Element = "encryptedKey";

    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        ArgumentNullException.ThrowIfNull(plaintextElement);
        var plaintext = System.Text.Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key.Bytes, tag.Length))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }

        CryptographicOperations.ZeroMemory(plaintext);
        var encrypted = new XElement(
            Element,
            new XAttribute("keyEncryptionKey", key.Id),
            new XElement("nonce", Convert.ToBase64String(nonce)),
            new XElement("value", Convert.ToBase64String(ciphertext)),
            new XElement("tag", Convert.ToBase64String(tag)));
        return new EncryptedXmlInfo(encrypted, typeof(AesGcmXmlDecryptor));
    }
}

/// <summary>Decrypts what <see cref="AesGcmXmlEncryptor"/> wrote. Data Protection creates it with the plugin's container.</summary>
internal sealed class AesGcmXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        ArgumentNullException.ThrowIfNull(encryptedElement);
        var key = services.GetRequiredService<KeyEncryptionKey>();
        if ((string?)encryptedElement.Attribute("keyEncryptionKey") != key.Id)
        {
            throw new CryptographicException("The key ring was encrypted with another key-encryption key than the one configured.");
        }

        var nonce = Convert.FromBase64String((string)encryptedElement.Element("nonce")!);
        var ciphertext = Convert.FromBase64String((string)encryptedElement.Element("value")!);
        var tag = Convert.FromBase64String((string)encryptedElement.Element("tag")!);
        var plaintext = new byte[ciphertext.Length];
        using (var aes = new AesGcm(key.Bytes, tag.Length))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
        }

        try
        {
            return XElement.Parse(System.Text.Encoding.UTF8.GetString(plaintext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}

/// <summary>
/// Builds the plugin's own Data Protection: a container of its own, so that the host's Data Protection (for cookies,
/// for example) is neither replaced nor shared. The key ring is in the database; what protects it is not.
/// </summary>
internal static class DataProtectionSetup
{
    /// <summary>The application name all hosts share, so that one host reads what another protected.</summary>
    public const string ApplicationName = "PrismRag.Secrets";

    /// <exception cref="InvalidOperationException">The key-encryption settings are missing or wrong, or production has none.</exception>
    public static ServiceProvider Build(DataProtectionSecretsOptions options, bool isProduction, IXmlRepository repository)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.KeyEncryption == KeyEncryption.None && isProduction)
        {
            throw new InvalidOperationException(
                "The secret store's key ring would be stored unencrypted. Production needs a key-encryption key: set KeyEncryption to Key (with Key) or Certificate (with CertificatePath).");
        }

        var services = new ServiceCollection();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        var builder = services.AddDataProtection().SetApplicationName(ApplicationName).SetDefaultKeyLifetime(options.KeyLifetime);
        services.Configure<KeyManagementOptions>(management => management.XmlRepository = repository);
        switch (options.KeyEncryption)
        {
            case KeyEncryption.Key:
                var key = new KeyEncryptionKey(DecodeKey(options.Key));
                services.AddSingleton(key);
                services.Configure<KeyManagementOptions>(management => management.XmlEncryptor = new AesGcmXmlEncryptor(key));
                break;
            case KeyEncryption.Certificate:
                var certificate = LoadCertificate(options);
                builder.ProtectKeysWithCertificate(certificate).UnprotectKeysWithAnyCertificate(certificate);
                break;
            case KeyEncryption.None:
                break;
            default:
                throw new InvalidOperationException($"The KeyEncryption setting '{options.KeyEncryption}' is not known.");
        }

        return services.BuildServiceProvider();
    }

    private static byte[] DecodeKey(string? key)
    {
        try
        {
            var bytes = Convert.FromBase64String(key ?? string.Empty);
            return bytes.Length == 32
                ? bytes
                : throw new InvalidOperationException($"The Key setting must be 32 bytes, base64-encoded; it is {bytes.Length}.");
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("The Key setting is not base64.", exception);
        }
    }

    private static X509Certificate2 LoadCertificate(DataProtectionSecretsOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.CertificatePath) || !File.Exists(options.CertificatePath))
        {
            throw new InvalidOperationException($"The CertificatePath setting must name a certificate file; '{options.CertificatePath}' does not exist.");
        }

        var certificate = X509CertificateLoader.LoadPkcs12FromFile(options.CertificatePath, options.CertificatePassword);
        return certificate.HasPrivateKey
            ? certificate
            : throw new InvalidOperationException("The certificate of the CertificatePath setting has no private key, so it cannot decrypt the key ring.");
    }
}
