using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Storage.FileSystem;

/// <summary>
/// Blobs in a directory. Each key segment is a directory, escaped so that any key is a safe name on any file
/// system, including the case-insensitive ones. A blob is one file: its content, then a trailer with its key,
/// media type, length, SHA-256 and metadata. A write goes to a temporary file beside the blob and is renamed over
/// it when complete, so a reader sees the old blob or the new one and never a part, concurrent writers of one key
/// leave one complete file, and a write that fails leaves nothing. Content is streamed in both directions.
/// </summary>
internal sealed class FileSystemBlobStore : IBlobStore
{
    /// <summary>What the name of a blob's file ends with. An escaped segment never contains '!'.</summary>
    internal const string BlobSuffix = "!blob";

    private const string TemporaryMarker = "!tmp!";
    private const int BufferSize = 81_920;
    private const int MaximumSegmentLength = 200;

    private static readonly byte[] _magic = "PRB1"u8.ToArray();
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> _reservedNames = new(
        ["con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"],
        StringComparer.Ordinal);

    private readonly string _root;
    private readonly bool _flushToDisk;
    private readonly TimeProvider _timeProvider;

    public FileSystemBlobStore(FileSystemBlobOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Root);
        _timeProvider = timeProvider;
        _flushToDisk = options.FsyncOnWrite;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Root));
        try
        {
            Directory.CreateDirectory(_root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidOperationException($"The blob directory '{_root}' (setting Root) does not exist and cannot be created: {exception.Message}", exception);
        }
    }

    /// <summary>The directory the blobs are kept under.</summary>
    public string Root => _root;

    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.RangedReads;

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + TemporaryMarker + Guid.CreateVersion7(_timeProvider.GetUtcNow()).ToString("N");
        try
        {
            BlobTrailer trailer;
            var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (file.ConfigureAwait(false))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[BufferSize];
                long length = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    length += read;
                }

                trailer = new BlobTrailer(
                    key.Value,
                    length,
                    options?.ContentType,
                    Convert.ToHexStringLower(hash.GetHashAndReset()),
                    _timeProvider.GetUtcNow(),
                    new Dictionary<string, string>(options?.Metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal));
                await WriteTrailerAsync(file, trailer, cancellationToken).ConfigureAwait(false);
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (_flushToDisk)
                {
                    RandomAccess.FlushToDisk(file.SafeFileHandle);
                }
            }

            await CommitAsync(temporary, path, overwrite: options?.Overwrite ?? true, key, cancellationToken).ConfigureAwait(false);
            return trailer.ToInfo();
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        FileStream? file = null;
        try
        {
            try
            {
                file = Open(path);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new PermanentPortException($"There is no blob with the key '{key}'.", exception);
            }

            var trailer = await ReadTrailerAsync(file, cancellationToken).ConfigureAwait(false);
            var offset = range?.Offset ?? 0;
            if (offset > trailer.Length)
            {
                throw new PermanentPortException($"The range starts at byte {offset}, beyond the {trailer.Length} bytes of the blob '{key}'.");
            }

            file.Position = offset;
            var content = new ContentStream(file, Math.Min(range?.Length ?? long.MaxValue, trailer.Length - offset));
            file = null;
            return content;
        }
        finally
        {
            if (file is not null)
            {
                await file.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        return await ReadInfoAsync(PathOf(key), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        File.Delete(path);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (prefix.IsEmpty)
        {
            throw new ArgumentException("A listing needs a prefix.", nameof(prefix));
        }

        var directory = DirectoryOf(prefix.Value.TrimEnd('/'));
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        var files = Directory.EnumerateFiles(directory, "*" + BlobSuffix, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchType = MatchType.Simple });
        var infos = new List<BlobInfo>();
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Null for a blob deleted since the directory was read.
            if (await ReadInfoAsync(path, cancellationToken).ConfigureAwait(false) is { } info && prefix.Contains(info.Key))
            {
                infos.Add(info);
            }
        }

        foreach (var info in infos.OrderBy(info => info.Key.Value, StringComparer.Ordinal))
        {
            yield return info;
        }
    }

    /// <inheritdoc />
    public async Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken)
    {
        var info = await HeadAsync(source, cancellationToken).ConfigureAwait(false)
            ?? throw new PermanentPortException($"There is no blob with the key '{source}' to copy.");
        var metadata = await MetadataAsync(source, cancellationToken).ConfigureAwait(false);
        var content = await OpenReadAsync(source, null, cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
        {
            await PutAsync(destination, content, new BlobPutOptions { ContentType = info.ContentType, Metadata = metadata }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);

    /// <summary>
    /// The file of a key. Every segment is checked again and escaped, and the result must lie under the root, so
    /// that no key, however it was made, reaches outside it.
    /// </summary>
    internal string PathOf(BlobKey key)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("The blob key is empty.", nameof(key));
        }

        return PathOf(key.Value);
    }

    internal string PathOf(string keyValue) => DirectoryOf(keyValue) + BlobSuffix;

    /// <summary>Escapes one key segment into a name that is safe and distinct on every file system.</summary>
    internal static string Escape(string segment)
    {
        if (segment.Length == 0 || segment is "." or "..")
        {
            throw new ArgumentException($"'{segment}' is not a key segment.", nameof(segment));
        }

        var escaped = new StringBuilder(segment.Length);
        Span<byte> bytes = stackalloc byte[4];
        foreach (var rune in segment.EnumerateRunes())
        {
            if (rune.Value is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_' or '.')
            {
                escaped.Append((char)rune.Value);
                continue;
            }

            // Everything else, upper-case letters included, becomes %XX of its UTF-8 bytes, so that two keys that
            // differ only in case stay two files on a file system that ignores case.
            var written = rune.EncodeToUtf8(bytes);
            foreach (var value in bytes[..written])
            {
                escaped.Append('%').Append(value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        // Windows drops a trailing dot, and reserves some device names whatever their extension.
        if (escaped[^1] == '.')
        {
            escaped.Length--;
            escaped.Append("%2E");
        }

        var stem = escaped.ToString().Split('.')[0];
        if (_reservedNames.Contains(stem))
        {
            escaped.Remove(0, 1).Insert(0, "%" + ((int)stem[0]).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        // A file name has at most 255 characters; a long segment keeps its start and a hash of the whole.
        if (escaped.Length > MaximumSegmentLength)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(segment)))[..32];
            escaped.Length = MaximumSegmentLength - 33;
            escaped.Append('~').Append(hash);
        }

        return escaped.ToString();
    }

    private string DirectoryOf(string keyValue)
    {
        var path = Path.GetFullPath(Path.Combine([_root, .. keyValue.Split('/').Select(Escape)]));
        return path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new ArgumentException($"The key '{keyValue}' does not lie under the blob directory.", nameof(keyValue));
    }

    // The rename that makes a write visible. On Linux it replaces a blob even while it is being read, and the reader
    // goes on reading what it opened. Windows refuses to replace a file that is open, so there a write over a blob
    // being read, or two renames at the same instant, are tried again for about two seconds; a write still refused
    // then is reported as transient, for the caller to try again.
    private static async Task CommitAsync(string temporary, string path, bool overwrite, BlobKey key, CancellationToken cancellationToken)
    {
        const int Attempts = 20;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite);
                return;
            }
            catch (IOException) when (!overwrite && File.Exists(path))
            {
                throw new PermanentPortException($"A blob with the key '{key}' already exists, and the write did not allow overwriting.");
            }
            catch (Exception exception) when (overwrite && attempt < Attempts && exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(10 * attempt, 200)), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (overwrite && exception is IOException or UnauthorizedAccessException)
            {
                throw new TransientPortException($"The blob '{key}' could not be replaced, because it is being read. Try again.", exception);
            }
        }
    }

    // Delete is shared so that an overwrite or a delete can replace the file while it is being read.
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferSize, FileOptions.Asynchronous);

    private static async Task<BlobTrailer?> ReadTrailerAsync(string path, CancellationToken cancellationToken)
    {
        FileStream file;
        try
        {
            file = Open(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        await using (file.ConfigureAwait(false))
        {
            return await ReadTrailerAsync(file, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<BlobInfo?> ReadInfoAsync(string path, CancellationToken cancellationToken) =>
        (await ReadTrailerAsync(path, cancellationToken).ConfigureAwait(false))?.ToInfo();

    private async Task<IReadOnlyDictionary<string, string>> MetadataAsync(BlobKey key, CancellationToken cancellationToken) =>
        (await ReadTrailerAsync(PathOf(key), cancellationToken).ConfigureAwait(false))?.Metadata
            ?? throw new PermanentPortException($"There is no blob with the key '{key}'.");

    private static async Task WriteTrailerAsync(FileStream file, BlobTrailer trailer, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(trailer, _json);
        var tail = new byte[4 + _magic.Length];
        BinaryPrimitives.WriteInt32LittleEndian(tail, json.Length);
        _magic.CopyTo(tail, 4);
        await file.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await file.WriteAsync(tail, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<BlobTrailer> ReadTrailerAsync(FileStream file, CancellationToken cancellationToken)
    {
        var tail = new byte[4 + _magic.Length];
        if (file.Length < tail.Length)
        {
            throw Corrupt(file.Name);
        }

        file.Position = file.Length - tail.Length;
        await file.ReadExactlyAsync(tail, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(tail);
        if (!tail.AsSpan(4).SequenceEqual(_magic) || length <= 0 || length > file.Length - tail.Length)
        {
            throw Corrupt(file.Name);
        }

        var json = new byte[length];
        file.Position = file.Length - tail.Length - length;
        await file.ReadExactlyAsync(json, cancellationToken).ConfigureAwait(false);
        var trailer = JsonSerializer.Deserialize<BlobTrailer>(json, _json) ?? throw Corrupt(file.Name);
        return trailer.Length == file.Length - tail.Length - length ? trailer : throw Corrupt(file.Name);
    }

    private static PermanentPortException Corrupt(string path) => new($"The blob file '{path}' is damaged: its trailer is missing or does not match its length.");

    // On Windows a scanner can hold a file it has just seen written for a moment, so the delete is tried a few times.
    private static void TryDelete(string path)
    {
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A temporary file that cannot be removed now is ignored by every read and listing.
                Thread.Sleep(10 * attempt);
            }
        }
    }

    /// <summary>What a blob's file says about it, after its content.</summary>
    private sealed record BlobTrailer(string Key, long Length, string? ContentType, string Sha256, DateTimeOffset LastModified, Dictionary<string, string> Metadata)
    {
        public BlobInfo ToInfo() => new(BlobKey.Parse(Key), Length, LastModified, ContentType, $"\"{Sha256}\"")
        {
            Hash = ContentHash.FromBytes(Convert.FromHexString(Sha256)),
        };
    }

    /// <summary>The content of a blob's file, or a range of it, read through: it ends before the trailer.</summary>
    private sealed class ContentStream(FileStream file, long count) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => count;

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = file.Read(buffer[..Allowed(buffer.Length)]);
            _read += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await file.ReadAsync(buffer[..Allowed(buffer.Length)], cancellationToken).ConfigureAwait(false);
            _read += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask DisposeAsync()
        {
            await file.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                file.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Allowed(int wanted) => (int)Math.Min(wanted, count - _read);
    }
}
