using System.Globalization;
using System.Text;

namespace Prism.Agents.Security;

/// <summary>The one format of every content column (design 02, section 9): a byte of format version, a byte of flags, and, when the value is
/// encrypted, a byte of key-id length, the key id in UTF-8 and the 12-byte nonce; then the payload: UTF-8 JSON, or bytes of a file chunk, in
/// clear, or AES-256-GCM ciphertext followed by its 16-byte tag. Format 1 is the only format; compression is not used.</summary>
public static class ContentEnvelope
{
    /// <summary>The format this release writes and reads.</summary>
    public const byte FormatVersion = 1;

    /// <summary>The flag of a compressed payload, which this release neither writes nor reads.</summary>
    public const byte Compressed = 0x01;

    /// <summary>The flag of an encrypted payload.</summary>
    public const byte Encrypted = 0x02;

    /// <summary>The length of the nonce, in bytes.</summary>
    public const int NonceLength = 12;

    /// <summary>The length of the authentication tag, in bytes.</summary>
    public const int TagLength = 16;

    /// <summary>Wraps a payload in clear.</summary>
    /// <param name="payload">The payload.</param>
    /// <returns>The envelope.</returns>
    public static byte[] Wrap(ReadOnlySpan<byte> payload)
    {
        var envelope = new byte[payload.Length + 2];
        envelope[0] = FormatVersion;
        payload.CopyTo(envelope.AsSpan(2));
        return envelope;
    }

    /// <summary>Whether a value is encrypted.</summary>
    /// <param name="envelope">The stored value.</param>
    /// <returns>True when its flags say so.</returns>
    public static bool IsEncrypted(ReadOnlySpan<byte> envelope) => Check(envelope) == Encrypted;

    /// <summary>The id of the key that encrypted a value.</summary>
    /// <param name="envelope">The stored value.</param>
    /// <returns>The key's id; null for a value in clear.</returns>
    public static string? KeyId(ReadOnlySpan<byte> envelope) => Check(envelope) == Encrypted ? Header(envelope).KeyId : null;

    /// <summary>The payload of a value in clear.</summary>
    /// <param name="envelope">The stored value.</param>
    /// <returns>The payload.</returns>
    /// <exception cref="AgentException"><c>content.key_unavailable</c> for an encrypted value; <c>content.corrupt</c> for one this release cannot read.</exception>
    public static ReadOnlyMemory<byte> Unwrap(byte[] envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return Check(envelope) == Encrypted
            ? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ContentKeyUnavailable,
                $"A stored value is encrypted under the key '{KeyId(envelope)}', and no key provider is registered (design 02, section 9)."))
            : envelope.AsMemory(2);
    }

    // The flags of a value this release can read: none, or encrypted.
    internal static byte Check(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < 2 || envelope[0] != FormatVersion)
        {
            throw Corrupt($"A stored value has the envelope format {(envelope.Length == 0 ? "none" : envelope[0].ToString(CultureInfo.InvariantCulture))}, which this release cannot read.");
        }

        if (envelope[1] is not (0 or Encrypted))
        {
            throw Corrupt($"A stored value has the flags {envelope[1]:x2}, which this release cannot read.");
        }

        return envelope[1];
    }

    // The key id of an encrypted value, and where its nonce starts.
    internal static (string KeyId, int PayloadStart) Header(ReadOnlySpan<byte> envelope)
    {
        if (envelope.Length < 3 || envelope.Length < 3 + envelope[2] + NonceLength + TagLength || envelope[2] == 0)
        {
            throw Corrupt("A stored encrypted value is shorter than its header says.");
        }

        return (Encoding.UTF8.GetString(envelope.Slice(3, envelope[2])), 3 + envelope[2]);
    }

    internal static AgentException Corrupt(string message) => new(AgentErrorCatalogue.Create(AgentErrorCodes.ContentCorrupt, message));
}
