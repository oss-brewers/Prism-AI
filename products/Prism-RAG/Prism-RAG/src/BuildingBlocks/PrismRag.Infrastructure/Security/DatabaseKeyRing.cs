using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace PrismRag.Infrastructure.Security;

/// <summary>What protects a Data Protection key ring kept in the database.</summary>
public enum KeyRingEncryption
{
    /// <summary>Nothing: the key ring is stored as it is. For development and tests only; refused in production.</summary>
    None,

    /// <summary>A 256-bit key supplied from outside the database, such as a mounted secret file (<see cref="KeyRingSettings.Key"/>).</summary>
    Key,

    /// <summary>An X.509 certificate with its private key (<see cref="KeyRingSettings.CertificatePath"/>).</summary>
    Certificate,
}

/// <summary>How a Data Protection key ring kept in the database is encrypted, and how long each of its keys is used.</summary>
public sealed class KeyRingSettings
{
    /// <summary>What protects the key ring. Production refuses <see cref="KeyRingEncryption.None"/>.</summary>
    public KeyRingEncryption KeyEncryption { get; set; } = KeyRingEncryption.None;

    /// <summary>The key-encryption key for <see cref="KeyRingEncryption.Key"/>: 32 bytes, base64-encoded. Supplied from outside the database.</summary>
    public string? Key { get; set; }

    /// <summary>The certificate file (PKCS #12) for <see cref="KeyRingEncryption.Certificate"/>.</summary>
    public string? CertificatePath { get; set; }

    /// <summary>The password of the certificate file, if it has one.</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>How long a key of the ring is used to protect before a new one takes over. Old keys stay to read what they protected.</summary>
    public TimeSpan KeyLifetime { get; set; } = TimeSpan.FromDays(90);
}

/// <summary>
/// A Data Protection key ring kept in a table of the platform's database, one row per key, encrypted with a key-encryption
/// key that is not in the database (design document 07, section 4). Every host that uses the same table, application name
/// and key-encryption key reads what any of them protected, including after a restart. The secret store's key ring
/// (<c>secrets.dataprotection</c>) and the hosts' own (session cookies, anti-forgery, embed tokens, external sign-in) are two.
/// </summary>
public static class DatabaseKeyRing
{
    /// <summary>
    /// Keeps the key ring of <paramref name="builder"/> in <paramref name="table"/> (columns <c>id</c>, <c>friendly_name</c>,
    /// <c>xml</c>, <c>created_at</c>), encrypted as <paramref name="settings"/> says.
    /// </summary>
    /// <param name="builder">The Data Protection being configured.</param>
    /// <param name="source">The platform's database, from the container Data Protection runs in; whoever creates it disposes of it.</param>
    /// <param name="table">The table of the key ring, which a migration created.</param>
    /// <param name="settings">How the key ring is encrypted.</param>
    /// <param name="isProduction">Whether the host runs in production, which refuses an unencrypted key ring.</param>
    /// <param name="ring">What the key ring protects, for the message of a refusal, such as <c>The secret store's key ring</c>.</param>
    /// <param name="settingPrefix">What the names of the settings start with in messages, such as <c>Prism:Rag:Identity:DataProtection:</c>; may be empty.</param>
    /// <exception cref="InvalidOperationException">The key-encryption settings are missing or wrong, or production has none.</exception>
    public static IDataProtectionBuilder PersistKeysToDatabase(
        this IDataProtectionBuilder builder,
        Func<IServiceProvider, NpgsqlDataSource> source,
        string table,
        KeyRingSettings settings,
        bool isProduction,
        string ring,
        string settingPrefix = "")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.KeyEncryption == KeyRingEncryption.None && isProduction)
        {
            throw new InvalidOperationException(
                $"{ring} would be stored unencrypted. Production needs a key-encryption key: set {settingPrefix}KeyEncryption to Key (with {settingPrefix}Key) or Certificate (with {settingPrefix}CertificatePath).");
        }

        builder.SetDefaultKeyLifetime(settings.KeyLifetime);
        builder.Services.AddOptions<KeyManagementOptions>().Configure<IServiceProvider>((management, services) => management.XmlRepository = new DatabaseXmlRepository(source(services), table));
        switch (settings.KeyEncryption)
        {
            case KeyRingEncryption.Key:
                var key = new KeyEncryptionKey(DecodeKey(settings.Key, settingPrefix));
                builder.Services.AddSingleton(key);
                builder.Services.Configure<KeyManagementOptions>(management => management.XmlEncryptor = new AesGcmXmlEncryptor(key));
                break;
            case KeyRingEncryption.Certificate:
                var certificate = LoadCertificate(settings, settingPrefix);
                builder.ProtectKeysWithCertificate(certificate).UnprotectKeysWithAnyCertificate(certificate);
                break;
            case KeyRingEncryption.None:
                break;
            default:
                throw new InvalidOperationException($"The {settingPrefix}KeyEncryption setting '{settings.KeyEncryption}' is not known.");
        }

        return builder;
    }

    private static byte[] DecodeKey(string? key, string settingPrefix)
    {
        try
        {
            var bytes = Convert.FromBase64String(key ?? string.Empty);
            return bytes.Length == 32
                ? bytes
                : throw new InvalidOperationException($"The {settingPrefix}Key setting must be 32 bytes, base64-encoded; it is {bytes.Length}.");
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"The {settingPrefix}Key setting is not base64.", exception);
        }
    }

    private static X509Certificate2 LoadCertificate(KeyRingSettings settings, string settingPrefix)
    {
        if (string.IsNullOrWhiteSpace(settings.CertificatePath) || !File.Exists(settings.CertificatePath))
        {
            throw new InvalidOperationException($"The {settingPrefix}CertificatePath setting must name a certificate file; '{settings.CertificatePath}' does not exist.");
        }

        var certificate = X509CertificateLoader.LoadPkcs12FromFile(settings.CertificatePath, settings.CertificatePassword);
        return certificate.HasPrivateKey
            ? certificate
            : throw new InvalidOperationException($"The certificate of the {settingPrefix}CertificatePath setting has no private key, so it cannot decrypt the key ring.");
    }
}

/// <summary>Keeps a Data Protection key ring in a table of the database, one row per key.</summary>
/// <param name="source">The database.</param>
/// <param name="table">The table, which a migration or a plugin's script created.</param>
public sealed class DatabaseXmlRepository(NpgsqlDataSource source, string table) : IXmlRepository
{
    private readonly string _select = $"SELECT xml FROM {Identifier(table)} ORDER BY id";
    private readonly string _insert = $"INSERT INTO {Identifier(table)} (friendly_name, xml, created_at) VALUES (@name, @xml, now())";

    /// <inheritdoc />
    /// <remarks>Data Protection reads and writes its key ring synchronously; the calls are rare (start-up, rotation, refresh).</remarks>
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = source.OpenConnection();
        using var command = new NpgsqlCommand(_select, connection);
        using var reader = command.ExecuteReader();
        var elements = new List<XElement>();
        while (reader.Read())
        {
            elements.Add(XElement.Parse(reader.GetString(0)));
        }

        return elements;
    }

    /// <inheritdoc />
    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var connection = source.OpenConnection();
        using var command = new NpgsqlCommand(_insert, connection);
        command.Parameters.AddWithValue("name", (object?)friendlyName ?? DBNull.Value);
        command.Parameters.AddWithValue("xml", element.ToString(SaveOptions.DisableFormatting));
        command.ExecuteNonQuery();
    }

    private static string Identifier(string table) =>
        !string.IsNullOrEmpty(table) && table.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '_')
            ? table
            : throw new ArgumentException($"'{table}' is not a table name of lower-case letters, digits and underscores.", nameof(table));
}

/// <summary>A key-encryption key for <see cref="KeyRingEncryption.Key"/>: 32 bytes from outside the database.</summary>
public sealed class KeyEncryptionKey
{
    /// <summary>Wraps the key.</summary>
    /// <exception cref="ArgumentException">The key is not 32 bytes.</exception>
    public KeyEncryptionKey(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != 32)
        {
            throw new ArgumentException("A key-encryption key is 32 bytes.", nameof(key));
        }

        Bytes = key;
        Id = Convert.ToHexStringLower(SHA256.HashData(key))[..16];
    }

    /// <summary>The key.</summary>
    internal byte[] Bytes { get; }

    /// <summary>A name for the key that does not reveal it, written beside each key it encrypts.</summary>
    public string Id { get; }

    /// <summary>Decrypts a key that <see cref="AesGcmXmlEncryptor"/> encrypted with this key.</summary>
    /// <exception cref="CryptographicException">The key was encrypted with another key-encryption key, or was changed.</exception>
    public XElement Decrypt(XElement encryptedElement)
    {
        ArgumentNullException.ThrowIfNull(encryptedElement);
        if ((string?)encryptedElement.Attribute("keyEncryptionKey") != Id)
        {
            throw new CryptographicException("The key ring was encrypted with another key-encryption key than the one configured.");
        }

        var nonce = Convert.FromBase64String((string)encryptedElement.Element("nonce")!);
        var ciphertext = Convert.FromBase64String((string)encryptedElement.Element("value")!);
        var tag = Convert.FromBase64String((string)encryptedElement.Element("tag")!);
        var plaintext = new byte[ciphertext.Length];
        using (var aes = new AesGcm(Bytes, tag.Length))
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

/// <summary>Encrypts a key of the ring with AES-GCM under the key-encryption key.</summary>
/// <param name="key">The key-encryption key.</param>
public sealed class AesGcmXmlEncryptor(KeyEncryptionKey key) : IXmlEncryptor
{
    /// <inheritdoc />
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
            "encryptedKey",
            new XAttribute("keyEncryptionKey", key.Id),
            new XElement("nonce", Convert.ToBase64String(nonce)),
            new XElement("value", Convert.ToBase64String(ciphertext)),
            new XElement("tag", Convert.ToBase64String(tag)));
        return new EncryptedXmlInfo(encrypted, typeof(AesGcmXmlDecryptor));
    }
}

/// <summary>
/// Decrypts what <see cref="AesGcmXmlEncryptor"/> wrote, with the <see cref="KeyEncryptionKey"/> of the container Data
/// Protection creates it with.
/// </summary>
/// <param name="services">The container of the Data Protection that reads the key ring.</param>
public sealed class AesGcmXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    /// <inheritdoc />
    public XElement Decrypt(XElement encryptedElement) => services.GetRequiredService<KeyEncryptionKey>().Decrypt(encryptedElement);
}
