using System.Buffers.Binary;
using System.IO.Compression;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// Looks inside an upload before it is kept (NFR-SEC-007, threat T6 of design document 07, WP-9.10): a container (a Word,
/// Excel or PowerPoint document, an e-book) must not expand beyond the deployment's limits, in its number of entries, in
/// what it expands to, in its compression ratio or in how deeply containers nest in it; an image must not declare more
/// pixels than the limit, read from its header before anything decodes it. Each entry is expanded for real, counting what
/// comes out, so that a container whose directory lies about its sizes is caught as well as one that tells the truth.
/// </summary>
internal sealed class UploadInspector(IBlobStore blobs)
{
    /// <summary>Entries smaller than this when expanded are not held to the ratio: a small part may compress well by nature.</summary>
    public const long RatioFloorBytes = 1024 * 1024;

    private static readonly byte[] _zip = [0x50, 0x4B, 0x03, 0x04];

    /// <summary>Whether a media type is a ZIP container.</summary>
    public static bool IsContainer(string mediaType) =>
        mediaType.StartsWith("application/vnd.openxmlformats", StringComparison.Ordinal) || mediaType is "application/epub+zip" or "application/vnd.ms-excel.sheet.macroEnabled.12";

    /// <summary>Inspects stored content; a failure names what is wrong with it.</summary>
    public async Task<Result> InspectAsync(BlobKey key, string mediaType, string fileName, UploadOptions limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (IsContainer(mediaType))
        {
            await using var content = await SeekableAsync(key, cancellationToken).ConfigureAwait(false);
            return InspectArchive(content, fileName, limits, cancellationToken);
        }

        if (mediaType.StartsWith("image/", StringComparison.Ordinal))
        {
            await using var content = await SeekableAsync(key, cancellationToken).ConfigureAwait(false);
            return InspectImage(content, fileName, limits);
        }

        return Result.Success();
    }

    /// <summary>Checks a container against the limits.</summary>
    public static Result InspectArchive(Stream content, string fileName, UploadOptions limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(limits);
        var budget = new ArchiveBudget(limits);
        try
        {
            return Walk(content, 1, budget, cancellationToken) is { } problem ? Refused(fileName, problem) : Result.Success();
        }
        catch (InvalidDataException exception)
        {
            return Refused(fileName, $"it is not a readable container ({exception.Message})");
        }
    }

    /// <summary>Checks an image's declared size against the limit.</summary>
    public static Result InspectImage(Stream content, string fileName, UploadOptions limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (ImageHeader.TryRead(content) is not { } size)
        {
            return Result.Success();
        }

        var pixels = (long)size.Width * size.Height;
        return pixels <= limits.MaxImagePixels
            ? Result.Success()
            : new ValidationError([new("files", $"{fileName} declares {size.Width} × {size.Height} pixels, more than the {limits.MaxImagePixels:N0} the deployment decodes.")], UploadErrorCodes.ImageTooLarge);
    }

    private static ValidationError Refused(string fileName, string problem) =>
        new([new("files", $"{fileName} was refused: {problem}.")], UploadErrorCodes.ArchiveRejected);

    // The problem with the archive, or null; nested containers are walked with the same budget.
    private static string? Walk(Stream content, int depth, ArchiveBudget budget, CancellationToken cancellationToken)
    {
        if (depth > budget.Limits.MaxArchiveDepth)
        {
            return $"it nests containers more than {budget.Limits.MaxArchiveDepth} deep";
        }

        using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++budget.Entries > budget.Limits.MaxArchiveEntries)
            {
                return $"it holds more than {budget.Limits.MaxArchiveEntries:N0} entries";
            }

            if (entry.FullName.EndsWith('/', StringComparison.Ordinal))
            {
                continue;
            }

            if (Expand(entry, depth, budget, cancellationToken) is { } problem)
            {
                return problem;
            }
        }

        var compressed = Math.Max(1, content.CanSeek ? content.Length : 1);
        return budget.Expanded > RatioFloorBytes && depth == 1 && budget.Expanded > budget.Limits.MaxCompressionRatio * compressed
            ? $"it expands more than {budget.Limits.MaxCompressionRatio} times its size"
            : null;
    }

    // Expands one entry, counting what comes out against the budget; a nested container is walked in its turn, from a
    // temporary file, so that memory stays bounded.
    private static string? Expand(ZipArchiveEntry entry, int depth, ArchiveBudget budget, CancellationToken cancellationToken)
    {
        // Deflate never makes data much larger: an entry whose data is longer than the size it declares lies about its
        // size, which a reader that trusts the directory stops at and one that does not expands in full.
        if (entry.CompressedLength > entry.Length + (entry.Length / 1000) + 1024)
        {
            return $"its entry {entry.FullName} declares {entry.Length} bytes but holds {entry.CompressedLength} bytes of data";
        }

        using var expanded = entry.Open();
        var buffer = new byte[81920];
        var header = new byte[4];
        var headerLength = 0;
        long length = 0;
        Stream? nested = null;
        try
        {
            int read;
            while ((read = expanded.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (headerLength < header.Length)
                {
                    var take = Math.Min(read, header.Length - headerLength);
                    Array.Copy(buffer, 0, header, headerLength, take);
                    headerLength += take;
                    if (headerLength == header.Length && header.AsSpan().SequenceEqual(_zip))
                    {
                        nested = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
                    }
                }

                length += read;
                budget.Expanded += read;
                if (budget.Expanded > budget.Limits.MaxArchiveExpandedBytes)
                {
                    return $"it expands to more than {budget.Limits.MaxArchiveExpandedBytes:N0} bytes";
                }

                if (length > RatioFloorBytes && length > budget.Limits.MaxCompressionRatio * Math.Max(1, entry.CompressedLength))
                {
                    return $"its entry {entry.FullName} expands more than {budget.Limits.MaxCompressionRatio} times";
                }

                nested?.Write(buffer, 0, read);
            }

            if (nested is null)
            {
                return null;
            }

            nested.Position = 0;
            return Walk(nested, depth + 1, budget, cancellationToken);
        }
        finally
        {
            nested?.Dispose();
        }
    }

    // The stored content as a stream that can seek, which a container's directory needs: the store's own when it can, else
    // a temporary file that goes when it is closed.
    private async Task<Stream> SeekableAsync(BlobKey key, CancellationToken cancellationToken)
    {
        var stream = await blobs.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false);
        if (stream.CanSeek)
        {
            return stream;
        }

        await using (stream.ConfigureAwait(false))
        {
            var copy = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            copy.Position = 0;
            return copy;
        }
    }

    private sealed class ArchiveBudget(UploadOptions limits)
    {
        public UploadOptions Limits { get; } = limits;

        public long Entries { get; set; }

        public long Expanded { get; set; }
    }
}

/// <summary>
/// Reads an image's width and height from its header, without decoding it: PNG, GIF, BMP, WebP, JPEG and TIFF. A format it
/// does not know, or a header it cannot read, gives nothing, and the parser decides.
/// </summary>
internal static class ImageHeader
{
    /// <summary>How far into a JPEG the reader looks for its frame header, past metadata such as EXIF.</summary>
    public const int JpegSearchBytes = 4 * 1024 * 1024;

    /// <summary>The size the header declares, or null.</summary>
    public static (int Width, int Height)? TryRead(Stream content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var head = new byte[32];
        var length = content.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        var span = head.AsSpan(0, length);
        if (span.Length >= 24 && span.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47]) && span[12..16].SequenceEqual("IHDR"u8))
        {
            return Checked(BinaryPrimitives.ReadUInt32BigEndian(span[16..]), BinaryPrimitives.ReadUInt32BigEndian(span[20..]));
        }

        if (span.Length >= 10 && (span.StartsWith("GIF87a"u8) || span.StartsWith("GIF89a"u8)))
        {
            return Checked(BinaryPrimitives.ReadUInt16LittleEndian(span[6..]), BinaryPrimitives.ReadUInt16LittleEndian(span[8..]));
        }

        if (span.Length >= 26 && span.StartsWith("BM"u8))
        {
            // The width and the height of a BITMAPINFOHEADER and its successors; a negative height is a top-down image.
            return Checked((uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(span[18..])), (uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(span[22..])));
        }

        if (span.Length >= 30 && span.StartsWith("RIFF"u8) && span[8..12].SequenceEqual("WEBP"u8))
        {
            return WebP(span);
        }

        if (span.Length >= 3 && span[0] == 0xFF && span[1] == 0xD8 && span[2] == 0xFF)
        {
            return content.CanSeek ? Jpeg(content) : null;
        }

        if (span.Length >= 8 && (span.StartsWith((byte[])[0x49, 0x49, 0x2A, 0x00]) || span.StartsWith((byte[])[0x4D, 0x4D, 0x00, 0x2A])))
        {
            return content.CanSeek ? Tiff(content) : null;
        }

        return null;
    }

    // A dimension of zero is no image the header describes; one beyond what a number of the decoder holds is the largest.
    private static (int Width, int Height)? Checked(ulong width, ulong height) =>
        width == 0 || height == 0 ? null : ((int)Math.Min(width, int.MaxValue), (int)Math.Min(height, int.MaxValue));

    private static (int Width, int Height)? WebP(ReadOnlySpan<byte> span)
    {
        var chunk = span[12..16];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            // 24-bit width and height, each less one.
            var width = (uint)(span[24] | (span[25] << 8) | (span[26] << 16)) + 1;
            var height = (uint)(span[27] | (span[28] << 8) | (span[29] << 16)) + 1;
            return Checked(width, height);
        }

        if (chunk.SequenceEqual("VP8L"u8) && span[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(span[21..]);
            return Checked((bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8 "u8) && span[23] == 0x9D && span[24] == 0x01 && span[25] == 0x2A)
        {
            return Checked((uint)(BinaryPrimitives.ReadUInt16LittleEndian(span[26..]) & 0x3FFF), (uint)(BinaryPrimitives.ReadUInt16LittleEndian(span[28..]) & 0x3FFF));
        }

        return null;
    }

    // The first start-of-frame marker of a JPEG, found by walking its segments.
    private static (int Width, int Height)? Jpeg(Stream content)
    {
        content.Position = 2;
        var segment = new byte[7];
        while (content.Position < JpegSearchBytes)
        {
            if (content.ReadAtLeast(segment.AsSpan(0, 4), 4, throwOnEndOfStream: false) < 4 || segment[0] != 0xFF)
            {
                return null;
            }

            var marker = segment[1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(2));
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (content.ReadAtLeast(segment.AsSpan(0, 5), 5, throwOnEndOfStream: false) < 5)
                {
                    return null;
                }

                return Checked(BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(3)), BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(1)));
            }

            if (length < 2)
            {
                return null;
            }

            content.Position += length - 2;
        }

        return null;
    }

    // The largest image among a TIFF's directories, each of whose width (tag 256) and length (tag 257) is read.
    private static (int Width, int Height)? Tiff(Stream content)
    {
        content.Position = 0;
        var header = new byte[8];
        if (content.ReadAtLeast(header, 8, throwOnEndOfStream: false) < 8)
        {
            return null;
        }

        var little = header[0] == 0x49;
        uint U32(ReadOnlySpan<byte> bytes) => little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
        ushort U16(ReadOnlySpan<byte> bytes) => little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
        (int Width, int Height)? largest = null;
        var offset = U32(header.AsSpan(4));
        var entry = new byte[12];
        for (var directories = 0; offset != 0 && offset < content.Length && directories < 256; directories++)
        {
            content.Position = offset;
            var count = new byte[2];
            if (content.ReadAtLeast(count, 2, throwOnEndOfStream: false) < 2)
            {
                break;
            }

            ulong width = 0, height = 0;
            for (var index = 0; index < U16(count); index++)
            {
                if (content.ReadAtLeast(entry, 12, throwOnEndOfStream: false) < 12)
                {
                    return largest;
                }

                var tag = U16(entry);
                var type = U16(entry.AsSpan(2));
                var value = type == 3 ? U16(entry.AsSpan(8)) : U32(entry.AsSpan(8));
                if (tag == 256)
                {
                    width = value;
                }
                else if (tag == 257)
                {
                    height = value;
                }
            }

            if (width > 0 && height > 0 && Checked(width, height) is { } size && (largest is null || (long)size.Width * size.Height > (long)largest.Value.Width * largest.Value.Height))
            {
                largest = size;
            }

            var next = new byte[4];
            if (content.ReadAtLeast(next, 4, throwOnEndOfStream: false) < 4)
            {
                break;
            }

            offset = U32(next);
        }

        return largest;
    }
}
