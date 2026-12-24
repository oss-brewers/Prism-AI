using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Storage.V1;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;
using StorageObject = Google.Apis.Storage.v1.Data.Object;

namespace PrismRag.Plugins.Storage.Gcs;

/// <summary>
/// Blobs in a Google Cloud Storage bucket, one object per key under the configured prefix. A blob smaller than one
/// chunk is uploaded at once with its SHA-256 in the metadata; a larger one goes up in a resumable upload, chunk by
/// chunk, and its hash is added to the metadata when it is complete. A write without overwrite is conditional on the
/// service (<c>ifGenerationMatch=0</c>), a read is streamed as it arrives, a copy happens on the service, and a read
/// URL is a V4 signed URL when the credential can sign (a service account key, or the environment's account through
/// the IAM API).
/// </summary>
internal sealed class GcsBlobStore : IBlobStore, IDisposable
{
    /// <summary>The metadata key the SHA-256 of the content is kept under.</summary>
    internal const string HashMetadata = "prismrag-sha256";

    private readonly StorageClient _client;
    private readonly UrlSigner? _signer;
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly int _chunkSize;
    private readonly bool _createBucket;
    private readonly string? _projectId;
    private readonly TimeProvider _clock;
    private Task? _bucketReady;

    public GcsBlobStore(GcsBlobOptions options, TimeProvider clock)
        : this(CreateClient(options), CreateSigner(options), options, clock)
    {
    }

    internal GcsBlobStore(StorageClient client, UrlSigner? signer, GcsBlobOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Bucket);
        _client = client;
        _signer = signer;
        _bucket = options.Bucket;
        _prefix = string.IsNullOrWhiteSpace(options.Prefix) ? string.Empty : options.Prefix.Trim().Trim('/') + "/";
        _chunkSize = options.ChunkSizeMegabytes * 1024 * 1024;
        _createBucket = options.CreateBucket;
        _projectId = options.ProjectId;
        _clock = clock;
    }

    /// <inheritdoc />
    public BlobCapabilities Capabilities =>
        BlobCapabilities.RangedReads | BlobCapabilities.ServerSideCopy | (_signer is null ? BlobCapabilities.None : BlobCapabilities.SignedUrls);

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        await EnsureBucketAsync(cancellationToken).ConfigureAwait(false);
        options ??= new BlobPutOptions();
        var upload = new UploadObjectOptions { ChunkSize = _chunkSize, IfGenerationMatch = options.Overwrite ? null : 0 };
        var buffer = ArrayPool<byte>.Shared.Rent(_chunkSize);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            var filled = await FillAsync(content, buffer, _chunkSize, cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, filled);
            if (filled < _chunkSize)
            {
                var digest = hash.GetHashAndReset();
                using var body = new MemoryStream(buffer, 0, filled, writable: false);
                var whole = await CallAsync(() => _client.UploadObjectAsync(Describe(key, options, digest), body, upload, cancellationToken), key).ConfigureAwait(false);
                return Info(key, whole) with { Hash = ContentHash.FromBytes(digest) };
            }

            using var rest = new HashingStream(buffer, filled, content, hash);
            var uploaded = await CallAsync(() => _client.UploadObjectAsync(Describe(key, options, null), rest, upload, cancellationToken), key).ConfigureAwait(false);
            var complete = hash.GetHashAndReset();
            uploaded.Metadata ??= new Dictionary<string, string>(StringComparer.Ordinal);
            uploaded.Metadata[HashMetadata] = Convert.ToHexStringLower(complete);
            var described = await CallAsync(() => _client.PatchObjectAsync(uploaded, new PatchObjectOptions { IfMetagenerationMatch = uploaded.Metageneration }, cancellationToken), key).ConfigureAwait(false);
            return Info(key, described) with { Hash = ContentHash.FromBytes(complete) };
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public async Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        var stored = await CallAsync(() => _client.GetObjectAsync(_bucket, ObjectName(key), cancellationToken: cancellationToken), key).ConfigureAwait(false);
        var length = (long)(stored.Size ?? 0);
        var options = new DownloadObjectOptions();
        if (range is { } part)
        {
            if (part.Offset > length)
            {
                throw new PermanentPortException($"The range starts at byte {part.Offset}, beyond the {length} bytes of the blob '{key}'.");
            }

            if (part.Offset == length)
            {
                return new MemoryStream([], writable: false);
            }

            // The object's checksum covers the whole object, so it cannot check a part of it.
            options.Range = new RangeHeaderValue(part.Offset, part.End is { } end ? Math.Min(end, length - 1) : null);
            options.DownloadValidationMode = DownloadValidationMode.Never;
        }

        // The client writes a download into a stream; a pipe hands what has arrived to the reader as it arrives, and a
        // failure of the download fails the read.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: _chunkSize, resumeWriterThreshold: _chunkSize / 2));
        _ = Task.Run(
            async () =>
            {
                Exception? failure = null;
                try
                {
                    await using var writer = pipe.Writer.AsStream(leaveOpen: true);
                    await _client.DownloadObjectAsync(stored, writer, options, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is GoogleApiException or HttpRequestException or IOException or InvalidOperationException)
                {
                    failure = exception is GoogleApiException api ? Translate(api, key) : new TransientPortException($"The download of the blob '{key}' failed: {exception.Message}", exception);
                }

                await pipe.Writer.CompleteAsync(failure).ConfigureAwait(false);
            },
            CancellationToken.None);
        return pipe.Reader.AsStream();
    }

    /// <inheritdoc />
    public async Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        try
        {
            var stored = await _client.GetObjectAsync(_bucket, ObjectName(key), cancellationToken: cancellationToken).ConfigureAwait(false);
            return Info(key, stored) with { Hash = Hash(stored.Metadata?.TryGetValue(HashMetadata, out var hex) == true ? hex : null) };
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (GoogleApiException exception)
        {
            throw Translate(exception, key);
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken)
    {
        try
        {
            await _client.DeleteObjectAsync(_bucket, ObjectName(key), cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (GoogleApiException exception)
        {
            throw Translate(exception, key);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var objects = _client.ListObjectsAsync(_bucket, _prefix + prefix.Value).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            StorageObject stored;
            try
            {
                if (!await objects.MoveNextAsync().ConfigureAwait(false))
                {
                    yield break;
                }

                stored = objects.Current;
            }
            catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound && _createBucket)
            {
                // The bucket is made with the first write; until then there is nothing in it.
                yield break;
            }
            catch (GoogleApiException exception)
            {
                throw Translate(exception, null);
            }

            if (stored.Name.Length > _prefix.Length && BlobKey.TryParse(stored.Name[_prefix.Length..], out var key))
            {
                yield return Info(key, stored);
            }
        }
    }

    /// <inheritdoc />
    public Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken) =>
        CallAsync(() => _client.CopyObjectAsync(_bucket, ObjectName(source), _bucket, ObjectName(destination), cancellationToken: cancellationToken), source);

    /// <inheritdoc />
    public async Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        if (_signer is null)
        {
            return null;
        }

        var url = await _signer.SignAsync(
            UrlSigner.RequestTemplate.FromBucket(_bucket).WithObjectName(ObjectName(key)),
            UrlSigner.Options.FromDuration(lifetime).WithSigningVersion(SigningVersion.V4),
            cancellationToken).ConfigureAwait(false);
        return new Uri(url, UriKind.Absolute);
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();

    /// <summary>The client the options describe.</summary>
    internal static StorageClient CreateClient(GcsBlobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = new StorageClientBuilder { UnauthenticatedAccess = options.Unauthenticated };
        if (options.BaseUri is { } baseUri)
        {
            builder.BaseUri = baseUri.ToString();
        }

        if (!options.Unauthenticated && options.CredentialsFile is { Length: > 0 } file)
        {
            builder.Credential = CredentialFactory.FromFile<ServiceAccountCredential>(file).ToGoogleCredential();
        }

        return builder.Build();
    }

    /// <summary>The signer of read URLs the options allow, or null when the store signs none.</summary>
    internal static UrlSigner? CreateSigner(GcsBlobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Unauthenticated)
        {
            return null;
        }

        if (options.CredentialsFile is { Length: > 0 } file)
        {
            return UrlSigner.FromCredential(CredentialFactory.FromFile<ServiceAccountCredential>(file));
        }

        try
        {
            return UrlSigner.FromCredential(GoogleCredential.GetApplicationDefault());
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // The environment's credential cannot sign; read URLs are then not offered.
            return null;
        }
    }

    /// <summary>The port's error for an error of the service.</summary>
    internal static PortException Translate(GoogleApiException exception, BlobKey? key)
    {
        var about = key is { } blob ? $" for the blob '{blob}'" : string.Empty;
        return exception.HttpStatusCode switch
        {
            HttpStatusCode.NotFound => new PermanentPortException($"There is no blob with the key '{key}'.", exception),
            HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict => new PermanentPortException($"A blob with the key '{key}' already exists.", exception),
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new AuthenticationPortException($"Cloud Storage refused the credentials{about}: {exception.Message}", exception),
            HttpStatusCode.TooManyRequests => new ThrottledPortException($"Cloud Storage asks to slow down{about}.", exception),
            >= HttpStatusCode.InternalServerError => new TransientPortException($"Cloud Storage failed{about}: {exception.Message}", exception),
            _ => new PermanentPortException($"Cloud Storage refused the request{about}: {exception.Message}", exception),
        };
    }

    // The time is read from the raw value: an emulator may write more fractional digits than the client parses.
    private BlobInfo Info(BlobKey key, StorageObject stored) =>
        new(key, (long)(stored.Size ?? 0), DateTimeOffset.TryParse(stored.UpdatedRaw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var updated) ? updated : _clock.GetUtcNow(), string.IsNullOrEmpty(stored.ContentType) ? null : stored.ContentType, stored.ETag);

    // The hash kept in the metadata, or null when there is none or it is not a SHA-256.
    private static ContentHash? Hash(string? hex)
    {
        if (hex is not { Length: 64 })
        {
            return null;
        }

        try
        {
            return ContentHash.FromBytes(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // Reads until the buffer holds the count or the stream ends, and says how much it holds.
    private static async Task<int> FillAsync(Stream content, byte[] buffer, int count, CancellationToken cancellationToken)
    {
        var filled = 0;
        while (filled < count)
        {
            var read = await content.ReadAsync(buffer.AsMemory(filled, count - filled), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return filled;
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call, BlobKey? key)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (GoogleApiException exception)
        {
            throw Translate(exception, key);
        }
    }

    private StorageObject Describe(BlobKey key, BlobPutOptions options, byte[]? digest)
    {
        var metadata = new Dictionary<string, string>(options.Metadata, StringComparer.Ordinal);
        if (digest is not null)
        {
            metadata[HashMetadata] = Convert.ToHexStringLower(digest);
        }

        return new StorageObject { Bucket = _bucket, Name = ObjectName(key), ContentType = options.ContentType, Metadata = metadata };
    }

    private string ObjectName(BlobKey key) => _prefix + key.Value;

    private Task EnsureBucketAsync(CancellationToken cancellationToken)
    {
        if (!_createBucket)
        {
            return Task.CompletedTask;
        }

        var ready = _bucketReady ??= CreateBucketAsync();
        if (ready.IsFaulted)
        {
            _bucketReady = null;
        }

        return ready.WaitAsync(cancellationToken);
    }

    private async Task CreateBucketAsync()
    {
        try
        {
            await _client.GetBucketAsync(_bucket).ConfigureAwait(false);
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            await CallAsync(() => _client.CreateBucketAsync(_projectId ?? "prismrag", _bucket), null).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What was read ahead, then the rest of the content, hashing the rest as the upload reads it. It cannot seek, so
    /// the client uploads it in chunks.
    /// </summary>
    private sealed class HashingStream(byte[] head, int headLength, Stream rest, IncrementalHash hash) : Stream
    {
        private int _headPosition;
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read;
            if (_headPosition < headLength)
            {
                read = Math.Min(buffer.Length, headLength - _headPosition);
                head.AsMemory(_headPosition, read).CopyTo(buffer);
                _headPosition += read;
            }
            else
            {
                read = await rest.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer.Span[..read]);
            }

            _position += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
