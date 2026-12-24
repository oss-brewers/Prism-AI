using System.Globalization;
using System.Security.Cryptography;
using NpgsqlTypes;
using Prism.Agents.Files;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The files on PostgreSQL (design 02, section 4.8; design 10, section 15; ART-1 to ART-4): content in rows of 256 KiB, each an envelope
/// sealed for its file and place when content is encrypted (design 02, section 9), written and read as a stream, never held whole. A file that
/// fits one chunk is written in one round trip; a larger one is written as <c>writing</c>, one chunk a batch, and marked <c>complete</c> with its
/// size and SHA-256 at the end, so that a file whose write was interrupted is never read; a write that fails, is cancelled or passes a limit of
/// <c>Prism:Agents:Files</c> removes what it wrote. The SHA-256 is of the content before encryption, and is verified as the last byte is read.</summary>
internal sealed class PostgreSqlFileStore(PostgreSqlDatabase db) : IFileStore
{
    /// <summary>The size of a chunk.</summary>
    public const int ChunkSize = 256 * 1024;

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<FileRecord> WriteAsync(TenantId tenant, NewFile file, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(content);
        var t = Wire.Tenant(tenant);
        db.Files.CheckMediaType(file);
        var allowance = await AllowanceAsync(tenant, file, ct);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var record = new FileRecord
        {
            Tenant = tenant,
            Id = FileId.New(db.Time),
            Name = file.Name,
            MediaType = file.MediaType,
            Run = file.Run,
            Session = file.Session,
            Origin = file.Origin,
            SizeBytes = 0,
            Sha256 = string.Empty,
            CreatedAt = Wire.Micro(file.CreatedAt),
            ExpiresAt = file.ExpiresAt is { } e ? Wire.Micro(e) : null,
        };
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[ChunkSize];
        var first = await FillAsync(content, buffer, ct);
        if (first > allowance.Bytes)
        {
            throw allowance.Exceeded(file);
        }

        hash.AppendData(buffer, 0, first);
        if (first < ChunkSize)
        {
            // The whole file is one chunk: its row and its content in one batch.
            var done = record with { SizeBytes = first, Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()) };
            var only = Chunk(key, tenant, done.Id, 0, buffer.AsSpan(0, first));
            await db.RunAsync(tenant, "file.write", async s =>
            {
                await using var batch = s.Batch(Insert(t, done, "complete"), only);
                return await s.ExecuteAsync(batch, ct);
            }, ct);
            return done;
        }

        var head = Chunk(key, tenant, record.Id, 0, buffer);
        await db.RunAsync(tenant, "file.write", async s =>
        {
            await using var batch = s.Batch(Insert(t, record, "writing"), head);
            return await s.ExecuteAsync(batch, ct);
        }, ct);
        try
        {
            long size = first;
            var ordinal = 1;
            while (true)
            {
                var filled = await FillAsync(content, buffer, ct);
                if (filled > 0)
                {
                    if (size + filled > allowance.Bytes)
                    {
                        throw allowance.Exceeded(file);
                    }

                    hash.AppendData(buffer, 0, filled);
                    size += filled;
                    var chunk = Chunk(key, tenant, record.Id, ordinal++, buffer.AsSpan(0, filled));
                    await db.RunAsync(tenant, "file.write_chunk", async s =>
                    {
                        await using var batch = s.Batch(chunk);
                        return await s.ExecuteAsync(batch, ct);
                    }, ct);
                }

                if (filled < ChunkSize)
                {
                    break;
                }
            }

            var complete = record with { SizeBytes = size, Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()) };
            await db.RunAsync(tenant, "file.complete", async s =>
            {
                await using var batch = s.Command("UPDATE prism_agents.files SET state = 'complete', size_bytes = $3, sha256 = $4 WHERE tenant_id = $1 AND id = $2",
                    t, complete.Id.Value, size, Convert.FromHexString(complete.Sha256));
                return await s.ExecuteAsync(batch, ct);
            }, ct);
            return complete;
        }
        catch
        {
            // A write that fails, is cancelled or passes a limit leaves nothing: its chunks go with its row.
            await DeleteAsync(tenant, record.Id, CancellationToken.None);
            throw;
        }
    }

    public async ValueTask<FileRecord?> GetAsync(TenantId tenant, FileId file, CancellationToken ct) =>
        await db.RunAsync(tenant, "file.get", async s =>
        {
            await using var batch = s.Command($"SELECT {FileColumns} FROM prism_agents.files WHERE tenant_id = $1 AND id = $2 AND state = 'complete'", Wire.Tenant(tenant), file.Value);
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? File(reader) : null;
        }, ct);

    public async ValueTask<Stream> OpenReadAsync(TenantId tenant, FileId file, CancellationToken ct)
    {
        // The chunks a file has follow from its size, so that a chunk that is missing is found wherever it was.
        var record = await GetAsync(tenant, file, ct) ?? throw new FileNotFoundException($"The tenant '{tenant}' has no file '{file}'.");
        return new ChunkStream(this, tenant, record, (int)((record.SizeBytes + ChunkSize - 1) / ChunkSize));
    }

    public async ValueTask<Page<FileRecord>> ListAsync(TenantId tenant, FileQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Cursor.Limit(query.Limit);
        var parameters = new List<object?> { Wire.Tenant(tenant) };
        var where = "tenant_id = $1 AND state = 'complete'";
        if (query.Run is { } run)
        {
            parameters.Add(run.Value);
            where += $" AND run_id = ${parameters.Count}";
        }

        if (query.Session is { } session)
        {
            parameters.Add(session.Value);
            where += $" AND session_id = ${parameters.Count}";
        }

        if (query.Cursor is { } cursor)
        {
            var (created, id, _) = Cursor.Decode(cursor);
            parameters.Add(created.UtcDateTime);
            parameters.Add(id);
            where += $" AND (created_at, id) < (${parameters.Count - 1}, ${parameters.Count})";
        }

        parameters.Add(limit + 1);
        return await db.RunAsync(tenant, "file.list", async s =>
        {
            await using var batch = s.Command($"SELECT {FileColumns} FROM prism_agents.files WHERE {where} ORDER BY created_at DESC, id DESC LIMIT ${parameters.Count}", [.. parameters]);
            return await PostgreSqlRunStore.PageAsync(s, batch, limit, File, r => Cursor.Encode(r.CreatedAt, r.Id.Value), ct);
        }, ct);
    }

    public async ValueTask DeleteAsync(TenantId tenant, FileId file, CancellationToken ct) =>
        await db.RunAsync(tenant, "file.delete", async s =>
        {
            await using var batch = s.Command("DELETE FROM prism_agents.files WHERE tenant_id = $1 AND id = $2", Wire.Tenant(tenant), file.Value);
            return await s.ExecuteAsync(batch, ct);
        }, ct);

    private async Task<byte[]> ReadChunkAsync(TenantId tenant, FileId file, int ordinal, CancellationToken ct)
    {
        var envelope = await db.RunAsync(tenant, "file.read_chunk", async s =>
        {
            await using var batch = s.Command("SELECT data FROM prism_agents.file_chunks WHERE tenant_id = $1 AND file_id = $2 AND ordinal = $3", Wire.Tenant(tenant), file.Value, ordinal);
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? reader.GetFieldValue<byte[]>(0) : throw new FileIntegrityException(file, string.Create(CultureInfo.InvariantCulture, $"lacks its chunk {ordinal}"));
        }, ct);
        try
        {
            return (await db.Content.OpenAsync(Bind.Chunk(tenant, file.Value, ordinal), envelope, ct)).ToArray();
        }
        catch (AgentException exception) when (exception.Error.Code == AgentErrorCodes.ContentCorrupt)
        {
            throw new FileIntegrityException(file, string.Create(CultureInfo.InvariantCulture, $"has a chunk ({ordinal}) that failed its authentication or cannot be read"));
        }
    }

    // What the file may hold: the least of the file's limit and what remains of its run's and its tenant's, counted in one round trip when a limit
    // needs a count. Files still being written count, so that two writes at once cannot both take what remains.
    private async ValueTask<FileAllowance> AllowanceAsync(TenantId tenant, NewFile file, CancellationToken ct)
    {
        if (file.Run is null && !db.Files.LimitsTenant)
        {
            return db.Files.AllowanceFor(file, 0, 0);
        }

        var (run, all) = await db.RunAsync(tenant, "file.usage", async s =>
        {
            await using var batch = db.Files.LimitsTenant
                ? s.Command("SELECT coalesce(sum(size_bytes) FILTER (WHERE run_id = $2), 0)::bigint, coalesce(sum(size_bytes), 0)::bigint FROM prism_agents.files WHERE tenant_id = $1",
                    Wire.Tenant(tenant), Typed(NpgsqlDbType.Text, file.Run?.Value))
                : s.Command("SELECT coalesce(sum(size_bytes), 0)::bigint, 0::bigint FROM prism_agents.files WHERE tenant_id = $1 AND run_id = $2", Wire.Tenant(tenant), file.Run!.Value.Value);
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return (reader.GetInt64(0), reader.GetInt64(1));
        }, ct);
        return db.Files.AllowanceFor(file, run, all);
    }

    private static (string, object?[]) Insert(string tenant, FileRecord file, string state) =>
        ("""
         INSERT INTO prism_agents.files (tenant_id, id, run_id, session_id, name, media_type, size_bytes, sha256, origin, state, created_at, expires_at)
         VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
         """,
        [tenant, file.Id.Value, Typed(NpgsqlDbType.Text, file.Run?.Value), Typed(NpgsqlDbType.Text, file.Session?.Value), file.Name, file.MediaType, file.SizeBytes,
            Typed(NpgsqlDbType.Bytea, file.Sha256.Length == 0 ? null : Convert.FromHexString(file.Sha256)), Wire.Name(file.Origin), state, Wire.Utc(file.CreatedAt),
            Typed(NpgsqlDbType.TimestampTz, Wire.Utc(file.ExpiresAt))]);

    private static (string, object?[]) Chunk(DataKey? key, TenantId tenant, FileId file, int ordinal, ReadOnlySpan<byte> data) =>
        ("INSERT INTO prism_agents.file_chunks (tenant_id, file_id, ordinal, data) VALUES ($1, $2, $3, $4)",
            [tenant.Value, file.Value, ordinal, ContentProtector.Seal(key, Bind.Chunk(tenant, file.Value, ordinal), data)]);

    private static async Task<int> FillAsync(Stream content, byte[] buffer, CancellationToken ct)
    {
        var filled = 0;
        int read;
        while (filled < buffer.Length && (read = await content.ReadAsync(buffer.AsMemory(filled), ct)) > 0)
        {
            filled += read;
        }

        return filled;
    }

    // Reads the chunks in order, one round trip a chunk, and checks the SHA-256 when the last byte has been read.
    private sealed class ChunkStream(PostgreSqlFileStore store, TenantId tenant, FileRecord record, int chunks) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private byte[] _current = [];
        private int _offset;
        private int _next;
        private long _position;
        private bool _verified;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => record.SizeBytes;

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read the file asynchronously.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset == _current.Length && _next < chunks)
            {
                _current = await store.ReadChunkAsync(tenant, record.Id, _next++, cancellationToken);
                _offset = 0;
            }

            var n = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, n).CopyTo(buffer);
            _hash.AppendData(_current, _offset, n);
            _offset += n;
            _position += n;
            if (_offset == _current.Length && _next == chunks && !_verified)
            {
                _verified = true;
                if (!string.Equals(Convert.ToHexStringLower(_hash.GetHashAndReset()), record.Sha256, StringComparison.Ordinal) || _position != record.SizeBytes)
                {
                    throw new FileIntegrityException(record.Id, "failed its checksum");
                }
            }

            return n;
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
