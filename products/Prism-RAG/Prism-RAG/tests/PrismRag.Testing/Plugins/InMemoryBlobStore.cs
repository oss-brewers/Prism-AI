using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// A blob store that keeps everything in memory. It honours the semantics of the port (ranged reads,
/// overwrite rules, listing by prefix, copy), so code tested against it behaves the same against a real
/// store. Content is held in blocks, so a large blob never needs one large array.
/// </summary>
public sealed class InMemoryBlobStore(TimeProvider? timeProvider = null) : IBlobStore
{
    private const int BlockSize = 64 * 1024;

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Entry> _blobs = new(StringComparer.Ordinal);
    private long _versions;

    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.RangedReads | BlobCapabilities.ServerSideCopy;

    /// <summary>The number of blobs in the store.</summary>
    public int Count => _blobs.Count;

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        RequireKey(key);

        var blocks = new List<byte[]>();
        long length = 0;
        while (true)
        {
            var block = new byte[BlockSize];
            var read = await content.ReadAtLeastAsync(block, BlockSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            blocks.Add(read == BlockSize ? block : block[..read]);
            length += read;
            if (read < BlockSize)
            {
                break;
            }
        }

        var info = new BlobInfo(key, length, _timeProvider.GetUtcNow(), options?.ContentType, $"\"{Interlocked.Increment(ref _versions)}\"");
        var entry = new Entry(blocks, info);

        if (options is { Overwrite: false })
        {
            if (!_blobs.TryAdd(key.Value, entry))
            {
                throw new PermanentPortException($"A blob with the key '{key}' already exists, and the write did not allow overwriting.");
            }
        }
        else
        {
            _blobs[key.Value] = entry;
        }

        return info;
    }

    /// <inheritdoc />
    public Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = Find(key);

        var offset = range?.Offset ?? 0;
        if (offset > entry.Info.Length)
        {
            throw new PermanentPortException($"The range starts at byte {offset}, beyond the {entry.Info.Length} bytes of the blob '{key}'.");
        }

        var count = Math.Min(range?.Length ?? long.MaxValue, entry.Info.Length - offset);
        return Task.FromResult<Stream>(new BlockStream(entry.Blocks, offset, count));
    }

    /// <inheritdoc />
    public Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireKey(key);
        return Task.FromResult(_blobs.TryGetValue(key.Value, out var entry) ? entry.Info : null);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireKey(key);
        return Task.FromResult(_blobs.TryRemove(key.Value, out _));
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (prefix.IsEmpty)
        {
            throw new ArgumentException("A listing needs a prefix.", nameof(prefix));
        }

        var infos = _blobs.Values.Select(entry => entry.Info).Where(info => prefix.Contains(info.Key)).OrderBy(info => info.Key.Value, StringComparer.Ordinal).ToArray();
        foreach (var info in infos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return info;
        }
    }

    /// <inheritdoc />
    public Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireKey(destination);
        var entry = Find(source);

        // Blocks are never changed after a write, so the copy can share them.
        var info = entry.Info with { Key = destination, LastModified = _timeProvider.GetUtcNow(), ETag = $"\"{Interlocked.Increment(ref _versions)}\"" };
        _blobs[destination.Value] = new Entry(entry.Blocks, info);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);

    private static void RequireKey(BlobKey key)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("The blob key is empty.", nameof(key));
        }
    }

    private Entry Find(BlobKey key)
    {
        RequireKey(key);
        return _blobs.TryGetValue(key.Value, out var entry)
            ? entry
            : throw new PermanentPortException($"There is no blob with the key '{key}'.");
    }

    private sealed record Entry(IReadOnlyList<byte[]> Blocks, BlobInfo Info);

    /// <summary>A read-only view of a range of a blob's blocks.</summary>
    private sealed class BlockStream(IReadOnlyList<byte[]> blocks, long offset, long count) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => count;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var total = 0;
            while (buffer.Length > 0 && _position < count)
            {
                var absolute = offset + _position;
                var block = blocks[(int)(absolute / BlockSize)];
                var within = (int)(absolute % BlockSize);
                var take = (int)Math.Min(Math.Min(buffer.Length, block.Length - within), count - _position);
                block.AsSpan(within, take).CopyTo(buffer);
                buffer = buffer[take..];
                _position += take;
                total += take;
            }

            return total;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
