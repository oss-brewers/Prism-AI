using System.Globalization;
using System.Runtime.CompilerServices;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.ParserHost;

/// <summary>
/// The blob store of the parser host. The host reaches no store: what a parser stores during an operation is written to
/// files of the operation's output folder and named in the reply, and the worker uploads it under the same keys. Only what
/// the operation stored can be read back.
/// </summary>
internal sealed class RequestBlobStore(TimeProvider time) : IBlobStore
{
    /// <summary>The folder, inside the output folder, the blobs are written to.</summary>
    public const string BlobFolder = "blobs";

    private readonly AsyncLocal<Scope?> _current = new();

    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.None;

    /// <summary>Begins an operation that writes to the output folder. Dispose the scope when the operation ends.</summary>
    public Scope Begin(string outputDirectory)
    {
        var scope = new Scope(this, outputDirectory);
        _current.Value = scope;
        return scope;
    }

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var scope = Current();
        if (options is { Overwrite: false } && scope.Find(key) is not null)
        {
            throw new PermanentPortException($"A blob with the key '{key}' exists.");
        }

        var relative = scope.NextFile();
        var path = Path.Combine(scope.Directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = File.Create(path);
        await using (file.ConfigureAwait(false))
        {
            await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }

        var info = new BlobInfo(key, new FileInfo(path).Length, time.GetUtcNow(), options?.ContentType);
        scope.Add(new ParserHostBlob(key.Value, relative, options?.ContentType), info);
        return info;
    }

    /// <inheritdoc />
    public Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        var scope = Current();
        var entry = scope.Find(key) ?? throw new PermanentPortException($"There is no blob with the key '{key}' in this operation; the parser host reads only what the operation stored.");
        Stream stream = File.OpenRead(Path.Combine(scope.Directory, entry.Blob.File));
        if (range is { } part)
        {
            stream.Seek(part.Offset, SeekOrigin.Begin);
        }

        return Task.FromResult(stream);
    }

    /// <inheritdoc />
    public Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken) => Task.FromResult(Current().Find(key)?.Info);

    /// <inheritdoc />
    public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken) => Task.FromResult(Current().Remove(key));

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var info in Current().Infos.Where(info => prefix.Contains(info.Key)))
        {
            yield return info;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken)
    {
        var entry = Current().Find(source) ?? throw new PermanentPortException($"There is no blob with the key '{source}' in this operation.");
        var content = await OpenReadAsync(source, null, cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
        {
            await PutAsync(destination, content, new BlobPutOptions { ContentType = entry.Blob.ContentType }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);

    private Scope Current() => _current.Value ?? throw new InvalidOperationException("The parser host stores blobs only during an operation.");

    /// <summary>The blobs of one operation.</summary>
    internal sealed class Scope(RequestBlobStore store, string directory) : IDisposable
    {
        private readonly List<(ParserHostBlob Blob, BlobInfo Info)> _entries = [];
        private int _files;

        public string Directory { get; } = directory;

        /// <summary>The blobs stored, in the order they were stored, the last write of a key winning.</summary>
        public IReadOnlyList<ParserHostBlob> Blobs => [.. _entries.Select(entry => entry.Blob)];

        public IEnumerable<BlobInfo> Infos => _entries.Select(entry => entry.Info);

        public (ParserHostBlob Blob, BlobInfo Info)? Find(BlobKey key) => _entries.FindIndex(entry => entry.Info.Key == key) is var index and >= 0 ? _entries[index] : null;

        public string NextFile() => Path.Combine(BlobFolder, (++_files).ToString("D5", CultureInfo.InvariantCulture));

        public void Add(ParserHostBlob blob, BlobInfo info)
        {
            Remove(info.Key);
            _entries.Add((blob, info));
        }

        public bool Remove(BlobKey key) => _entries.RemoveAll(entry => entry.Info.Key == key) > 0;

        public void Dispose()
        {
            if (store._current.Value == this)
            {
                store._current.Value = null;
            }
        }
    }
}
