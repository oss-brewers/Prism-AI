using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel;

namespace PrismRag.Abstractions.Storage;

/// <summary>What a blob store can do itself.</summary>
[Flags]
public enum BlobCapabilities
{
    /// <summary>Nothing beyond the basics.</summary>
    None = 0,

    /// <summary>Time-limited URLs a browser can read from directly.</summary>
    SignedUrls = 1 << 0,

    /// <summary>Reading part of a blob.</summary>
    RangedReads = 1 << 1,

    /// <summary>Copying without the bytes passing through the platform.</summary>
    ServerSideCopy = 1 << 2,
}

/// <summary>What a store knows about a blob.</summary>
/// <param name="Key">Its key.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="LastModified">When it was last written.</param>
/// <param name="ContentType">Its media type, when one was given.</param>
/// <param name="ETag">The store's version tag, when it has one.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record BlobInfo(BlobKey Key, long Length, DateTimeOffset LastModified, string? ContentType = null, string? ETag = null)
{
    /// <summary>The SHA-256 of the content, when the store keeps it.</summary>
    public ContentHash? Hash { get; init; }
}

/// <summary>How a blob is written.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record BlobPutOptions
{
    /// <summary>The media type to store with the blob.</summary>
    public string? ContentType { get; init; }

    /// <summary>False to fail when a blob with the key already exists.</summary>
    public bool Overwrite { get; init; } = true;

    /// <summary>Named values to store with the blob.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>A part of a blob: where it starts and how long it is.</summary>
public readonly record struct ByteRange
{
    /// <summary>Creates a range.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The offset is negative or the length is not positive.</exception>
    public ByteRange(long offset, long? length = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (length is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "The length of a range must be positive.");
        }

        Offset = offset;
        Length = length;
    }

    /// <summary>The first byte.</summary>
    public long Offset { get; }

    /// <summary>The number of bytes, or null to read to the end.</summary>
    public long? Length { get; }

    /// <summary>The last byte of the range, or null when it runs to the end.</summary>
    public long? End => Length is { } length ? Offset + length - 1 : null;
}

/// <summary>A pointer to a blob that another record keeps: the key and what is needed to serve it.</summary>
/// <param name="Key">The key.</param>
/// <param name="Length">The length in bytes.</param>
/// <param name="ContentType">The media type.</param>
/// <param name="FileName">The name to offer when the blob is downloaded.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record BlobRef(BlobKey Key, long Length, string? ContentType = null, string? FileName = null);

/// <summary>Stores files: uploaded originals, parsed documents, images, artifacts and run output.</summary>
public interface IBlobStore
{
    /// <summary>What the store can do itself.</summary>
    BlobCapabilities Capabilities { get; }

    /// <summary>Writes a blob and returns what was stored.</summary>
    Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken);

    /// <summary>Opens a blob, or a part of it, for reading. The caller disposes the stream.</summary>
    /// <exception cref="Errors.PermanentPortException">There is no blob with the key.</exception>
    Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken);

    /// <summary>What the store knows about a blob, or null when there is none.</summary>
    Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken);

    /// <summary>Deletes a blob, and says whether there was one.</summary>
    Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken);

    /// <summary>Lists the blobs under a prefix.</summary>
    IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, CancellationToken cancellationToken);

    /// <summary>Copies a blob to another key.</summary>
    Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken);

    /// <summary>A URL a browser can read the blob from for a limited time, or null when the store has no such thing.</summary>
    Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken);
}
