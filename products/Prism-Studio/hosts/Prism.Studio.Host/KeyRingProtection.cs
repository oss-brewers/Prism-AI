using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace Prism.Studio.Host;

/// <summary>The protection at rest of the host's Data Protection key ring (T12.4; STATUS, the item of T4.7). The ring is in PostgreSQL, and it wraps
/// secrets' values, the signing keys of service tokens and the content keys, so a deployment encrypts it with a key the database does not hold:
/// <c>Prism:Studio:Host:KeyRing:KeyFile</c>, a file of 32 random bytes in base64 (AES-256-GCM, as Prism-RAG's key-encryption key), or
/// <c>Prism:Studio:Host:KeyRing:CertificateFile</c>, a PKCS #12 file, with <c>CertificatePasswordFile</c> when it has a password. Every instance
/// of a deployment is given the same one. The environment Production refuses a host that keeps a ring without either. Keys written before a
/// protection was set stay readable; new ones are encrypted.</summary>
internal static class KeyRingProtection
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Host:KeyRing";

    /// <summary>The setting of the key file.</summary>
    public const string KeyFileKey = Section + ":KeyFile";

    /// <summary>The setting of the certificate file.</summary>
    public const string CertificateFileKey = Section + ":CertificateFile";

    /// <summary>The setting of the file that holds the certificate's password.</summary>
    public const string CertificatePasswordFileKey = Section + ":CertificatePasswordFile";

    /// <summary>Reads the settings and adds the protection they name. Returns the problems, each naming its key; none when the settings are good.</summary>
    public static IReadOnlyList<string> Add(IServiceCollection services, IConfiguration configuration, bool production)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var keyFile = configuration[KeyFileKey];
        var certificateFile = configuration[CertificateFileKey];
        if (!string.IsNullOrWhiteSpace(keyFile) && !string.IsNullOrWhiteSpace(certificateFile))
        {
            return [$"'{KeyFileKey}' and '{CertificateFileKey}' are both set: the key ring is protected by one of them."];
        }

        if (!string.IsNullOrWhiteSpace(keyFile))
        {
            if (ReadKey(keyFile, out var key) is { } problem)
            {
                return [problem];
            }

            var encryptor = new KeyFileXmlEncryptor(key);
            services.AddSingleton(encryptor);
            services.AddDataProtection().AddKeyManagementOptions(o => o.XmlEncryptor = encryptor);
            return [];
        }

        if (!string.IsNullOrWhiteSpace(certificateFile))
        {
            X509Certificate2 certificate;
            try
            {
                var passwordFile = configuration[CertificatePasswordFileKey];
                var password = string.IsNullOrWhiteSpace(passwordFile) ? null : File.ReadAllText(passwordFile).Trim();
                certificate = X509CertificateLoader.LoadPkcs12FromFile(certificateFile, password, X509KeyStorageFlags.EphemeralKeySet);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
            {
                return [$"'{CertificateFileKey}' names '{certificateFile}', which could not be read as a PKCS #12 certificate with its private key ({exception.GetType().Name}); check the file and '{CertificatePasswordFileKey}'."];
            }

            if (!certificate.HasPrivateKey)
            {
                return [$"'{CertificateFileKey}' names a certificate without its private key: the key ring could be written and never read again."];
            }

            services.AddDataProtection().ProtectKeysWithCertificate(certificate).UnprotectKeysWithAnyCertificate(certificate);
            return [];
        }

        return production
            ? [$"The host's key ring, which wraps secrets' values, signing keys and content keys, is not protected at rest: set '{KeyFileKey}' to a file of 32 random bytes in base64 (deploy/secrets.ps1 makes one), or '{CertificateFileKey}' to a PKCS #12 certificate, and give every instance the same one."]
            : [];
    }

    private static string? ReadKey(string path, out byte[] key)
    {
        key = [];
        string text;
        try
        {
            text = File.ReadAllText(path).Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"'{KeyFileKey}' names '{path}', which could not be read ({exception.GetType().Name}).";
        }

        var buffer = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, buffer, out var written) || written != 32)
        {
            return $"'{KeyFileKey}' names a file that is not 32 bytes in base64: make one with deploy/secrets.ps1, or 'openssl rand -base64 32'.";
        }

        key = buffer[..written];
        return null;
    }
}

/// <summary>Encrypts a key of the ring with AES-256-GCM under the deployment's key-encryption key.</summary>
internal sealed class KeyFileXmlEncryptor(byte[] key) : IXmlEncryptor
{
    /// <summary>The element of an encrypted key.</summary>
    public static readonly XName Element = "encryptedKey";

    private readonly byte[] _key = key.Length == 32 ? key : throw new ArgumentException("The key is 32 bytes.", nameof(key));

    /// <summary>The key's identifier, which an encrypted element names, so that one encrypted under another key is refused with a clear message.</summary>
    public string KeyId { get; } = Convert.ToHexStringLower(SHA256.HashData(key))[..16];

    /// <inheritdoc />
    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        ArgumentNullException.ThrowIfNull(plaintextElement);
        var plain = System.Text.Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(_key, tag.Length))
        {
            aes.Encrypt(nonce, plain, cipher, tag);
        }

        CryptographicOperations.ZeroMemory(plain);
        var element = new XElement(Element, new XAttribute("key", KeyId), new XAttribute("nonce", Convert.ToBase64String(nonce)),
            new XAttribute("tag", Convert.ToBase64String(tag)), Convert.ToBase64String(cipher));
        return new EncryptedXmlInfo(element, typeof(KeyFileXmlDecryptor));
    }

    /// <summary>Decrypts an element this encryptor wrote.</summary>
    public XElement Decrypt(XElement encryptedElement)
    {
        ArgumentNullException.ThrowIfNull(encryptedElement);
        if ((string?)encryptedElement.Attribute("key") != KeyId)
        {
            throw new CryptographicException($"A key of the ring was encrypted under another key-encryption key ({(string?)encryptedElement.Attribute("key")}, this host has {KeyId}): give every instance the same '{KeyRingProtection.KeyFileKey}'.");
        }

        var nonce = Convert.FromBase64String((string)encryptedElement.Attribute("nonce")!);
        var tag = Convert.FromBase64String((string)encryptedElement.Attribute("tag")!);
        var cipher = Convert.FromBase64String(encryptedElement.Value);
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(_key, tag.Length))
        {
            aes.Decrypt(nonce, cipher, tag, plain);
        }

        try
        {
            return XElement.Parse(System.Text.Encoding.UTF8.GetString(plain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}

/// <summary>Decrypts a key of the ring with the host's <see cref="KeyFileXmlEncryptor"/>. Data Protection makes it with the host's services.</summary>
internal sealed class KeyFileXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    /// <inheritdoc />
    public XElement Decrypt(XElement encryptedElement) =>
        (services.GetService<KeyFileXmlEncryptor>() ?? throw new CryptographicException(
            $"A key of the ring is encrypted with a key-encryption key, and this host has none: set '{KeyRingProtection.KeyFileKey}'.")).Decrypt(encryptedElement);
}
