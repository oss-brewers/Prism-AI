using System.Security.Cryptography;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Storage;

/// <summary>What a migration of blobs did.</summary>
/// <param name="Copied">The blobs copied and verified.</param>
/// <param name="Skipped">The blobs the target held already with the same content.</param>
/// <param name="Bytes">The bytes copied.</param>
public sealed record BlobMigrationResult(long Copied, long Skipped, long Bytes);

/// <summary>
/// Copies the blobs under some prefixes from one store into another (WP-9.6, <c>prism-rag admin storage migrate</c>). Each
/// blob is streamed with its media type, hashed on the way, and read back from the target and hashed again, so a copy
/// that differs from its source fails the migration. A blob the target holds already with the same length and the same
/// SHA-256 is skipped, so a migration that stopped carries on where it was when it is started again; the hash a store
/// does not keep is read from the content, which costs a read and never a write.
/// </summary>
public static class BlobMigrator
{
    /// <summary>Copies every blob under the prefixes, and reports after every hundred blobs and at the end.</summary>
    /// <exception cref="PermanentPortException">A copy read back differs from its source.</exception>
    public static async Task<BlobMigrationResult> CopyAsync(
        IBlobStore source,
        IBlobStore target,
        IEnumerable<BlobPrefix> prefixes,
        Func<BlobMigrationResult, CancellationToken, Task>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(prefixes);
        long copied = 0, skipped = 0, bytes = 0;
        foreach (var prefix in prefixes)
        {
            await foreach (var listed in source.ListAsync(prefix, cancellationToken).ConfigureAwait(false))
            {
                // A blob deleted since the listing is left alone.
                if (await source.HeadAsync(listed.Key, cancellationToken).ConfigureAwait(false) is not { } blob)
                {
                    continue;
                }

                if (await HoldsAsync(source, target, blob, cancellationToken).ConfigureAwait(false))
                {
                    skipped++;
                }
                else
                {
                    await CopyAsync(source, target, blob, cancellationToken).ConfigureAwait(false);
                    copied++;
                    bytes += blob.Length;
                }

                if (progress is not null && (copied + skipped) % 100 == 0)
                {
                    await progress(new BlobMigrationResult(copied, skipped, bytes), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var result = new BlobMigrationResult(copied, skipped, bytes);
        if (progress is not null)
        {
            await progress(result, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    // True when the target has the blob with the same length and the same content.
    private static async Task<bool> HoldsAsync(IBlobStore source, IBlobStore target, BlobInfo blob, CancellationToken cancellationToken)
    {
        if (await target.HeadAsync(blob.Key, cancellationToken).ConfigureAwait(false) is not { } held || held.Length != blob.Length)
        {
            return false;
        }

        var theirs = held.Hash ?? await HashAsync(target, blob.Key, cancellationToken).ConfigureAwait(false);
        var ours = blob.Hash ?? await HashAsync(source, blob.Key, cancellationToken).ConfigureAwait(false);
        return theirs == ours;
    }

    private static async Task<ContentHash> HashAsync(IBlobStore store, BlobKey key, CancellationToken cancellationToken)
    {
        var content = await store.OpenReadAsync(key, null, cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
        {
            return ContentHash.FromBytes(await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false));
        }
    }

    private static async Task CopyAsync(IBlobStore source, IBlobStore target, BlobInfo blob, CancellationToken cancellationToken)
    {
        byte[] sent;
        var content = await source.OpenReadAsync(blob.Key, null, cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
        {
            using var hashing = new HashingReadStream(content);
            await target.PutAsync(blob.Key, hashing, new BlobPutOptions { ContentType = blob.ContentType, Overwrite = true }, cancellationToken).ConfigureAwait(false);
            sent = hashing.Hash();
        }

        var back = await target.OpenReadAsync(blob.Key, null, cancellationToken).ConfigureAwait(false);
        byte[] received;
        await using (back.ConfigureAwait(false))
        {
            received = await SHA256.HashDataAsync(back, cancellationToken).ConfigureAwait(false);
        }

        if (!received.AsSpan().SequenceEqual(sent))
        {
            throw new PermanentPortException($"The copy of the blob '{blob.Key}' read back from the target differs from its source.");
        }

        if (blob.Hash is { } known && known != ContentHash.FromBytes(sent))
        {
            throw new PermanentPortException($"The blob '{blob.Key}' read from the source differs from the hash the source keeps for it.");
        }
    }

    /// <summary>A stream that hashes what is read through it.</summary>
    private sealed class HashingReadStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public byte[] Hash() => _hash.GetHashAndReset();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            _hash.AppendData(buffer, offset, read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            _hash.AppendData(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
