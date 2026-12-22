using System.Buffers;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;
using ByteRange = PrismRag.Abstractions.Storage.ByteRange;

namespace PrismRag.Plugins.Storage.S3;

/// <summary>
/// Blobs in an S3 bucket, one object per key under the configured prefix. A write is streamed: an object smaller than
/// one part is put at once, a larger one is uploaded in parts from one reused buffer, so memory stays at a part
/// whatever the size; a write that fails aborts its upload. A
/// write without overwrite is conditional on the server (<c>If-None-Match: *</c>), and a copy happens on the server.
/// The SHA-256 is kept with an object put whole; S3 takes an upload's metadata before its parts, so an object
/// uploaded in parts is kept without it, and its write alone returns the hash.
/// </summary>
internal sealed class S3BlobStore : IBlobStore, IDisposable
{
    /// <summary>The metadata key the SHA-256 of the content is kept under.</summary>
    internal const string HashMetadata = "prismrag-sha256";

    private readonly IAmazonS3 _client;
    private readonly bool _ownsClient;
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly int _partSize;
    private readonly bool _createBucket;
    private readonly Protocol _protocol;
    private readonly TimeProvider _clock;
    private Task? _bucketReady;

    public S3BlobStore(S3BlobOptions options, TimeProvider clock)
        : this(CreateClient(options), options, clock, ownsClient: true)
    {
    }

    internal S3BlobStore(IAmazonS3 client, S3BlobOptions options, TimeProvider clock, bool ownsClient = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Bucket);
        _client = client;
        _ownsClient = ownsClient;
        _bucket = options.Bucket;
        _prefix = NormalisePrefix(options.Prefix);
        _partSize = options.PartSizeMegabytes * 1024 * 1024;
        _createBucket = options.CreateBucket;
        _protocol = options.ServiceUrl is { Scheme: "http" } ? Protocol.HTTP : Protocol.HTTPS;
        _clock = clock;
    }

    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.SignedUrls | BlobCapabilities.RangedReads | BlobCapabilities.ServerSideCopy;

    /// <summary>The bucket.</summary>
    public string Bucket => _bucket;

    /// <summary>The largest object a single copy request copies, 5 GiB on S3; a larger one is copied in parts.</summary>
    internal long SingleCopyLimit { get; init; } = 5L * 1024 * 1024 * 1024;

    /// <summary>The size of each part of a copy in parts.</summary>
    internal long CopyPartSize { get; init; } = 512L * 1024 * 1024;

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        await EnsureBucketAsync(cancellationToken).ConfigureAwait(false);
        options ??= new BlobPutOptions();
        var objectKey = ObjectKey(key);
        var buffer = ArrayPool<byte>.Shared.Rent(_partSize);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            var filled = await FillAsync(content, buffer, _partSize, cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, filled);
            if (filled < _partSize)
            {
                var digest = hash.GetHashAndReset();
                using var body = new MemoryStream(buffer, 0, filled, writable: false);
                var put = new PutObjectRequest
                {
                    BucketName = _bucket,
                    Key = objectKey,
                    InputStream = body,
                    AutoCloseStream = false,
                    ContentType = options.ContentType,
                    IfNoneMatch = options.Overwrite ? null : "*",
                };
                Describe(put.Metadata, options, digest);
                var stored = await CallAsync(() => _client.PutObjectAsync(put, cancellationToken), key).ConfigureAwait(false);
                return new BlobInfo(key, filled, _clock.GetUtcNow(), options.ContentType, stored.ETag) { Hash = ContentHash.FromBytes(digest) };
            }

            return await PutInPartsAsync(key, objectKey, content, options, buffer, filled, hash, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public async Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        var request = new GetObjectRequest { BucketName = _bucket, Key = ObjectKey(key) };
        if (range is { } part)
        {
            request.ByteRange = part.End is { } end ? new Amazon.S3.Model.ByteRange(part.Offset, end) : new Amazon.S3.Model.ByteRange($"bytes={part.Offset}-");
        }

        try
        {
            var response = await _client.GetObjectAsync(request, cancellationToken).ConfigureAwait(false);
            return new ResponseStream(response);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && range is { } requested)
        {
            // A range that starts exactly at the end of the blob is empty; one that starts beyond it is not a part of it.
            var info = await HeadAsync(key, cancellationToken).ConfigureAwait(false)
                ?? throw new PermanentPortException($"There is no blob with the key '{key}'.", exception);
            return requested.Offset == info.Length
                ? new MemoryStream([], writable: false)
                : throw new PermanentPortException($"The range starts at byte {requested.Offset}, beyond the {info.Length} bytes of the blob '{key}'.", exception);
        }
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException)
        {
            throw Translate(exception, key);
        }
    }

    /// <inheritdoc />
    public async Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        try
        {
            var head = await _client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = _bucket, Key = ObjectKey(key) }, cancellationToken).ConfigureAwait(false);
            var contentType = head.Headers.ContentType;
            var hash = head.Metadata[HashMetadata];
            return new BlobInfo(key, head.ContentLength, head.LastModified is { } modified ? new DateTimeOffset(modified.ToUniversalTime(), TimeSpan.Zero) : _clock.GetUtcNow(), string.IsNullOrEmpty(contentType) ? null : contentType, head.ETag)
            {
                Hash = Hash(hash),
            };
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException)
        {
            throw Translate(exception, key);
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken)
    {
        // S3 answers a delete the same whether there was an object or not, so the head says which it was.
        var existed = await HeadAsync(key, cancellationToken).ConfigureAwait(false) is not null;
        await CallAsync(() => _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = ObjectKey(key) }, cancellationToken), key).ConfigureAwait(false);
        return existed;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = new ListObjectsV2Request { BucketName = _bucket, Prefix = _prefix + prefix.Value };
        do
        {
            var page = await CallAsync(() => _client.ListObjectsV2Async(request, cancellationToken), null).ConfigureAwait(false);
            foreach (var entry in page.S3Objects ?? [])
            {
                if (entry.Key.Length > _prefix.Length && BlobKey.TryParse(entry.Key[_prefix.Length..], out var key))
                {
                    var modified = entry.LastModified is { } at ? new DateTimeOffset(at.ToUniversalTime(), TimeSpan.Zero) : _clock.GetUtcNow();
                    yield return new BlobInfo(key, entry.Size ?? 0, modified, ETag: entry.ETag);
                }
            }

            request.ContinuationToken = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (request.ContinuationToken is not null);
    }

    /// <inheritdoc />
    public async Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken)
    {
        var info = await HeadAsync(source, cancellationToken).ConfigureAwait(false)
            ?? throw new PermanentPortException($"There is no blob with the key '{source}' to copy.");
        if (info.Length <= SingleCopyLimit)
        {
            await CallAsync(
                () => _client.CopyObjectAsync(
                    new CopyObjectRequest
                    {
                        SourceBucket = _bucket,
                        SourceKey = ObjectKey(source),
                        DestinationBucket = _bucket,
                        DestinationKey = ObjectKey(destination),
                        MetadataDirective = S3MetadataDirective.COPY,
                    },
                    cancellationToken),
                source).ConfigureAwait(false);
            return;
        }

        await CopyInPartsAsync(source, destination, info, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var url = await _client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = ObjectKey(key),
            Verb = HttpVerb.GET,
            Protocol = _protocol,
            Expires = _clock.GetUtcNow().Add(lifetime).UtcDateTime,
        }).ConfigureAwait(false);
        return new Uri(url, UriKind.Absolute);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    /// <summary>The client the options describe.</summary>
    internal static AmazonS3Client CreateClient(S3BlobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var config = new AmazonS3Config
        {
            AuthenticationRegion = options.Region,
            ForcePathStyle = options.ForcePathStyle ?? options.ServiceUrl is not null,
        };
        if (options.ServiceUrl is null)
        {
            config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region);
        }
        else
        {
            config.ServiceURL = options.ServiceUrl.ToString();
        }

        var secret = options.SecretAccessKeyFile is { Length: > 0 } file ? File.ReadAllText(file).Trim() : options.SecretAccessKey;
        return string.IsNullOrWhiteSpace(options.AccessKeyId)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(options.AccessKeyId, secret ?? throw new InvalidOperationException("The setting AccessKeyId is set, but neither SecretAccessKey nor SecretAccessKeyFile is.")), config);
    }

    /// <summary>The port's error for an error of the client.</summary>
    internal static PortException Translate(Exception exception, BlobKey? key)
    {
        var about = key is { } blob ? $" for the blob '{blob}'" : string.Empty;
        return exception switch
        {
            AmazonS3Exception { StatusCode: HttpStatusCode.NotFound } => new PermanentPortException($"There is no blob with the key '{key}'.", exception),
            AmazonS3Exception { StatusCode: HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict } => new PermanentPortException($"A blob with the key '{key}' already exists.", exception),
            AmazonS3Exception { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => new AuthenticationPortException($"The object store refused the credentials{about}: {exception.Message}", exception),
            AmazonS3Exception { StatusCode: HttpStatusCode.TooManyRequests } or AmazonS3Exception { ErrorCode: "SlowDown" } => new ThrottledPortException($"The object store asks to slow down{about}.", exception),
            AmazonS3Exception { StatusCode: >= HttpStatusCode.InternalServerError } => new TransientPortException($"The object store failed{about}: {exception.Message}", exception),
            AmazonS3Exception or AmazonServiceException => new PermanentPortException($"The object store refused the request{about}: {exception.Message}", exception),
            _ => new TransientPortException($"The object store could not be reached{about}: {exception.Message}", exception),
        };
    }

    private static string NormalisePrefix(string? prefix) =>
        string.IsNullOrWhiteSpace(prefix) ? string.Empty : prefix.Trim().Trim('/') + "/";

    private static void Describe(MetadataCollection metadata, BlobPutOptions options, byte[] digest)
    {
        foreach (var (name, value) in options.Metadata)
        {
            metadata[name] = value;
        }

        metadata[HashMetadata] = Convert.ToHexStringLower(digest);
    }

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
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException)
        {
            throw Translate(exception, key);
        }
    }

    private string ObjectKey(BlobKey key) => _prefix + key.Value;

    private async Task<BlobInfo> PutInPartsAsync(BlobKey key, string objectKey, Stream content, BlobPutOptions options, byte[] buffer, int filled, IncrementalHash hash, CancellationToken cancellationToken)
    {
        var start = new InitiateMultipartUploadRequest { BucketName = _bucket, Key = objectKey, ContentType = options.ContentType };
        foreach (var (name, value) in options.Metadata)
        {
            start.Metadata[name] = value;
        }

        // S3 keeps the metadata given at the start, before the hash is known, so an object uploaded in parts is kept
        // without it: the write returns the hash, and a head of the object later has none.
        var upload = await CallAsync(() => _client.InitiateMultipartUploadAsync(start, cancellationToken), key).ConfigureAwait(false);
        var parts = new List<PartETag>();
        long length = 0;
        CompleteMultipartUploadResponse completed;
        try
        {
            while (filled > 0)
            {
                using var body = new MemoryStream(buffer, 0, filled, writable: false);
                var number = parts.Count + 1;
                var part = await CallAsync(
                    () => _client.UploadPartAsync(
                        new UploadPartRequest { BucketName = _bucket, Key = objectKey, UploadId = upload.UploadId, PartNumber = number, InputStream = body, PartSize = filled },
                        cancellationToken),
                    key).ConfigureAwait(false);
                parts.Add(new PartETag(number, part.ETag));
                length += filled;
                filled = await FillAsync(content, buffer, _partSize, cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, filled);
            }

            var complete = new CompleteMultipartUploadRequest
            {
                BucketName = _bucket,
                Key = objectKey,
                UploadId = upload.UploadId,
                PartETags = parts,
                IfNoneMatch = options.Overwrite ? null : "*",
            };
            completed = await CallAsync(() => _client.CompleteMultipartUploadAsync(complete, cancellationToken), key).ConfigureAwait(false);
        }
        catch
        {
            await AbortQuietlyAsync(objectKey, upload.UploadId).ConfigureAwait(false);
            throw;
        }

        return new BlobInfo(key, length, _clock.GetUtcNow(), options.ContentType, completed.ETag) { Hash = ContentHash.FromBytes(hash.GetHashAndReset()) };
    }

    private async Task CopyInPartsAsync(BlobKey source, BlobKey destination, BlobInfo info, CancellationToken cancellationToken)
    {
        var start = new InitiateMultipartUploadRequest { BucketName = _bucket, Key = ObjectKey(destination), ContentType = info.ContentType };

        // A single copy request keeps the metadata by itself; an upload in parts has only what it is started with.
        var described = await CallAsync(() => _client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = _bucket, Key = ObjectKey(source) }, cancellationToken), source).ConfigureAwait(false);
        foreach (var name in described.Metadata.Keys)
        {
            start.Metadata[name] = described.Metadata[name];
        }

        var upload = await CallAsync(() => _client.InitiateMultipartUploadAsync(start, cancellationToken), destination).ConfigureAwait(false);
        try
        {
            var parts = new List<PartETag>();
            for (long offset = 0; offset < info.Length; offset += CopyPartSize)
            {
                var number = parts.Count + 1;
                var last = Math.Min(offset + CopyPartSize, info.Length) - 1;
                var first = offset;
                var copied = await CallAsync(
                    () => _client.CopyPartAsync(
                        new CopyPartRequest
                        {
                            SourceBucket = _bucket,
                            SourceKey = ObjectKey(source),
                            DestinationBucket = _bucket,
                            DestinationKey = ObjectKey(destination),
                            UploadId = upload.UploadId,
                            PartNumber = number,
                            FirstByte = first,
                            LastByte = last,
                        },
                        cancellationToken),
                    source).ConfigureAwait(false);
                parts.Add(new PartETag(number, copied.ETag));
            }

            await CallAsync(
                () => _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = _bucket, Key = ObjectKey(destination), UploadId = upload.UploadId, PartETags = parts }, cancellationToken),
                destination).ConfigureAwait(false);
        }
        catch
        {
            await AbortQuietlyAsync(ObjectKey(destination), upload.UploadId).ConfigureAwait(false);
            throw;
        }
    }

    private async Task AbortQuietlyAsync(string objectKey, string uploadId)
    {
        try
        {
            await _client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = _bucket, Key = objectKey, UploadId = uploadId }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is AmazonServiceException or AmazonClientException)
        {
            // The bucket's lifecycle rule for incomplete uploads removes what is left.
        }
    }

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
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
            // Made before, by this host or another.
        }
    }

    /// <summary>The content of an object, which releases the response when it is disposed.</summary>
    private sealed class ResponseStream(GetObjectResponse response) : Stream
    {
        private readonly Stream _inner = response.ResponseStream;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => response.ContentLength;

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => _inner.Read(buffer);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);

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
                _inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
