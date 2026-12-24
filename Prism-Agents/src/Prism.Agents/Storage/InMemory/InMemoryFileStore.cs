using System.Security.Cryptography;
using Prism.Agents.Files;
using Prism.Agents.Tenancy;
using static Prism.Agents.Storage.InMemory.InMemoryStoreState;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The files, in memory (design 02, section 11; design 10, section 15): content is kept in chunks of 256 KiB, written and read as a
/// stream, and its SHA-256 is verified as the last byte is read. A write is held to <c>Prism:Agents:Files</c> while it streams, and is kept only
/// when it completes: one that fails, is cancelled or passes a limit leaves nothing.</summary>
public sealed class InMemoryFileStore : IFileStore
{
    /// <summary>The size of a chunk, as the durable store keeps them.</summary>
    public const int ChunkSize = 256 * 1024;

    private readonly InMemoryStoreState _state;

    internal InMemoryFileStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public async ValueTask<FileRecord> WriteAsync(TenantId tenant, NewFile file, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrEmpty(tenant.Value))
        {
            throw new ArgumentException("The tenant is required; every operation of a store names one (TEN-3).", nameof(tenant));
        }

        _state.Files.CheckMediaType(file);
        FileAllowance allowance;
        lock (_state.Gate)
        {
            var held = _state.Find(tenant)?.Files.Values.Select(f => f.Record).ToList() ?? [];
            allowance = _state.Files.AllowanceFor(file, held.Where(f => f.Run is not null && f.Run == file.Run).Sum(f => f.SizeBytes), held.Sum(f => f.SizeBytes));
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunks = new List<byte[]>();
        long size = 0;
        var buffer = new byte[ChunkSize];
        while (true)
        {
            var filled = 0;
            int read;
            while (filled < ChunkSize && (read = await content.ReadAsync(buffer.AsMemory(filled, ChunkSize - filled), ct)) > 0)
            {
                filled += read;
            }

            if (filled == 0)
            {
                break;
            }

            if (size + filled > allowance.Bytes)
            {
                throw allowance.Exceeded(file);
            }

            chunks.Add(buffer[..filled]);
            hash.AppendData(buffer, 0, filled);
            size += filled;
            if (filled < ChunkSize)
            {
                break;
            }
        }

        var record = new FileRecord
        {
            Tenant = tenant,
            Id = FileId.New(_state.Time),
            Name = file.Name,
            MediaType = file.MediaType,
            Run = file.Run,
            Session = file.Session,
            Origin = file.Origin,
            SizeBytes = size,
            Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()),
            CreatedAt = file.CreatedAt,
            ExpiresAt = file.ExpiresAt,
        };
        lock (_state.Gate)
        {
            _state.For(tenant).Files[record.Id] = new FileEntry(record, chunks);
        }

        return record;
    }

    /// <inheritdoc />
    public ValueTask<FileRecord?> GetAsync(TenantId tenant, FileId file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(_state.Find(tenant)?.Files.GetValueOrDefault(file)?.Record);
        }
    }

    /// <inheritdoc />
    public ValueTask<Stream> OpenReadAsync(TenantId tenant, FileId file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var entry = _state.Find(tenant)?.Files.GetValueOrDefault(file) ?? throw new FileNotFoundException($"The tenant '{tenant}' has no file '{file}'.");
            return ValueTask.FromResult<Stream>(new VerifyingStream(entry.Record, [.. entry.Chunks]));
        }
    }

    /// <inheritdoc />
    public ValueTask<Page<FileRecord>> ListAsync(TenantId tenant, FileQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var files = (_state.Find(tenant)?.Files.Values.Select(f => f.Record) ?? [])
                .Where(f => query.Run is not { } run || f.Run == run)
                .Where(f => query.Session is not { } session || f.Session == session);
            return ValueTask.FromResult(Keyset.Page(files, f => f.CreatedAt, f => f.Id.Value, query.Limit, query.Cursor));
        }
    }

    /// <inheritdoc />
    public ValueTask DeleteAsync(TenantId tenant, FileId file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            _state.Find(tenant)?.Files.Remove(file);
        }

        return ValueTask.CompletedTask;
    }

    // Test access: changes a byte of a stored chunk, as a fault of the medium would. Not part of the store's contract.
    internal void Corrupt(TenantId tenant, FileId file)
    {
        lock (_state.Gate)
        {
            var chunks = _state.For(tenant).Files[file].Chunks;
            var chunk = chunks[^1];
            chunk[^1] ^= 0xFF;
        }
    }

    // Reads the chunks in order and checks the SHA-256 when the last byte has been read.
    private sealed class VerifyingStream(FileRecord record, List<byte[]> chunks) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private int _chunk;
        private int _offset;
        private long _position;
        private bool _verified;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => record.SizeBytes;

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var total = 0;
            while (buffer.Length > 0 && _chunk < chunks.Count)
            {
                var source = chunks[_chunk].AsSpan(_offset);
                var n = Math.Min(source.Length, buffer.Length);
                source[..n].CopyTo(buffer);
                _hash.AppendData(source[..n]);
                buffer = buffer[n..];
                total += n;
                _offset += n;
                if (_offset == chunks[_chunk].Length)
                {
                    _chunk++;
                    _offset = 0;
                }
            }

            _position += total;
            if (_chunk == chunks.Count && !_verified)
            {
                _verified = true;
                if (!string.Equals(Convert.ToHexStringLower(_hash.GetHashAndReset()), record.Sha256, StringComparison.Ordinal))
                {
                    throw new FileIntegrityException(record.Id, "failed its checksum");
                }
            }

            return total;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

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
