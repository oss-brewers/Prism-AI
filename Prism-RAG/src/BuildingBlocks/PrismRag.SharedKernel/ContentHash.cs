using System.Security.Cryptography;
using System.Text;

namespace PrismRag.SharedKernel;

/// <summary>
/// A SHA-256 hash of some content. It is used to recognise unchanged content (cache keys, idempotency keys)
/// and to derive stable identifiers. Two hashes are equal when their bytes are equal.
/// </summary>
public readonly struct ContentHash : IEquatable<ContentHash>
{
    /// <summary>The length of a hash in bytes.</summary>
    public const int ByteLength = 32;

    /// <summary>The length of the base32 form of a whole hash.</summary>
    public const int MaximumShortLength = 52;

    /// <summary>The default length of <see cref="ToShortString(int)"/>: 130 bits, which is ample for an identifier.</summary>
    public const int DefaultShortLength = 26;

    private readonly byte[]? _bytes;

    private ContentHash(byte[] bytes) => _bytes = bytes;

    /// <summary>True for <c>default</c>, which is the hash of nothing at all (not of empty content).</summary>
    public bool IsEmpty => _bytes is null;

    /// <summary>The 32 bytes of the hash; empty for <c>default</c>.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes;

    /// <summary>Compares two hashes.</summary>
    public static bool operator ==(ContentHash left, ContentHash right) => left.Equals(right);

    /// <summary>Compares two hashes.</summary>
    public static bool operator !=(ContentHash left, ContentHash right) => !left.Equals(right);

    /// <summary>The hash of a sequence of bytes.</summary>
    public static ContentHash OfBytes(ReadOnlySpan<byte> data) => new(SHA256.HashData(data));

    /// <summary>A hash computed elsewhere, for example while content was streamed to a store, from its 32 bytes.</summary>
    /// <exception cref="ArgumentException">The value is not 32 bytes long.</exception>
    public static ContentHash FromBytes(ReadOnlySpan<byte> sha256) =>
        sha256.Length == ByteLength
            ? new ContentHash(sha256.ToArray())
            : throw new ArgumentException($"A SHA-256 hash is {ByteLength} bytes, not {sha256.Length}.", nameof(sha256));

    /// <summary>The hash of the UTF-8 encoding of a text.</summary>
    public static ContentHash OfString(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return OfBytes(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>The hash of everything that remains in a stream. The stream is read to its end and left open.</summary>
    public static async Task<ContentHash> OfStreamAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new ContentHash(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// One hash for several. The order matters: combining the same hashes in another order gives another result.
    /// </summary>
    /// <exception cref="ArgumentException">A part is the empty hash.</exception>
    public static ContentHash Combine(params ReadOnlySpan<ContentHash> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
        {
            if (part.IsEmpty)
            {
                throw new ArgumentException("An empty hash cannot be combined.", nameof(parts));
            }

            hash.AppendData(part.Bytes);
        }

        return new ContentHash(hash.GetHashAndReset());
    }

    /// <summary>The hash as 64 lower-case hexadecimal digits.</summary>
    public string ToHex() => Convert.ToHexStringLower(Bytes);

    /// <summary>The first <paramref name="length"/> characters of the lower-case base32 form, for use as a short identifier.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The length is not between 1 and <see cref="MaximumShortLength"/>.</exception>
    /// <exception cref="InvalidOperationException">The hash is empty.</exception>
    public string ToShortString(int length = DefaultShortLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, MaximumShortLength);

        return IsEmpty
            ? throw new InvalidOperationException("An empty hash has no short form.")
            : Base32.Encode(Bytes)[..length];
    }

    /// <inheritdoc />
    public bool Equals(ContentHash other) => Bytes.SequenceEqual(other.Bytes);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ContentHash other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _bytes is null ? 0 : BitConverter.ToInt32(_bytes, 0);

    /// <inheritdoc />
    public override string ToString() => ToHex();
}
