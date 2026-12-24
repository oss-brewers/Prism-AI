using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace PrismRag.SharedKernel.Paging;

/// <summary>
/// Turns the position of a page into an opaque token for the caller and back. The token is signed, so a
/// caller cannot craft or alter one to read rows it should not reach, and it carries a format version, so
/// a token from an older release is rejected cleanly instead of being misread.
/// </summary>
/// <remarks>
/// Layout before encoding: one version byte, the payload, then the first 16 bytes of an HMAC-SHA-256 over
/// the version and the payload. The whole is written as unpadded base64url.
/// </remarks>
public static class Cursor
{
    /// <summary>The format version this release writes and accepts.</summary>
    public const byte CurrentVersion = 1;

    private const int SignatureLength = 16;

    private static readonly Error _invalid = Error.Validation("cursor.invalid", "The cursor is not valid. Start again from the first page.");

    private static readonly Error _unsupportedVersion = Error.Validation(
        "cursor.unsupported_version",
        "The cursor was issued by a different version. Start again from the first page.");

    /// <summary>Creates the token for a payload, signed with <paramref name="key"/>.</summary>
    public static string Encode(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> key) => Encode(payload, key, CurrentVersion);

    /// <summary>Creates the token for a text payload, signed with <paramref name="key"/>.</summary>
    public static string Encode(string payload, ReadOnlySpan<byte> key)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return Encode(Encoding.UTF8.GetBytes(payload), key, CurrentVersion);
    }

    /// <summary>
    /// Reads the payload back from a token. Fails with <c>cursor.invalid</c> when the token is malformed or
    /// was not signed with <paramref name="key"/>, and with <c>cursor.unsupported_version</c> when it is
    /// genuine but of another format version.
    /// </summary>
    public static Result<byte[]> Decode(string? token, ReadOnlySpan<byte> key)
    {
        if (string.IsNullOrEmpty(token) || !Base64Url.IsValid(token))
        {
            return _invalid;
        }

        var bytes = Base64Url.DecodeFromChars(token);
        if (bytes.Length < 1 + SignatureLength)
        {
            return _invalid;
        }

        var signed = bytes.AsSpan(0, bytes.Length - SignatureLength);
        var signature = bytes.AsSpan(bytes.Length - SignatureLength);
        if (!CryptographicOperations.FixedTimeEquals(signature, Sign(signed, key)))
        {
            return _invalid;
        }

        return signed[0] == CurrentVersion ? signed[1..].ToArray() : _unsupportedVersion;
    }

    /// <summary>Reads a text payload back from a token. See <see cref="Decode(string?, ReadOnlySpan{byte})"/> for the failures.</summary>
    public static Result<string> DecodeString(string? token, ReadOnlySpan<byte> key) =>
        Decode(token, key).Map(Encoding.UTF8.GetString);

    internal static string Encode(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> key, byte version)
    {
        var bytes = new byte[1 + payload.Length + SignatureLength];
        bytes[0] = version;
        payload.CopyTo(bytes.AsSpan(1));

        var signed = bytes.AsSpan(0, 1 + payload.Length);
        Sign(signed, key).CopyTo(bytes.AsSpan(signed.Length));

        return Base64Url.EncodeToString(bytes);
    }

    private static ReadOnlySpan<byte> Sign(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("A signing key is required.", nameof(key));
        }

        return HMACSHA256.HashData(key, data).AsSpan(0, SignatureLength);
    }
}
