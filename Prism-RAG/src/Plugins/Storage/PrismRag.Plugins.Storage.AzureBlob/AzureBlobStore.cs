using System.Buffers;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;
using BlobInfo = PrismRag.Abstractions.Storage.BlobInfo;

namespace PrismRag.Plugins.Storage.AzureBlob;

/// <summary>
/// Blobs in an Azure Blob Storage container, one block blob per key under the configured prefix. A write is streamed:
/// a blob smaller than one block is put at once, a larger one is staged block by block from one reused buffer and
/// committed with its SHA-256 in the metadata, so memory stays at a block whatever the size. A write without overwrite
/// is conditional on the service (<c>If-None-Match: *</c>), a copy happens on the service, and a read URL is signed
/// with the account key or, under a managed identity, with a user delegation key.
/// </summary>
internal sealed class AzureBlobStore : IBlobStore, IDisposable
{
    /// <summary>The metadata key the SHA-256 of the content is kept under. Azure asks for a C# identifier.</summary>
    internal const string HashMetadata = "prismrag_sha256";

    private readonly BlobContainerClient _container;
    private readonly string _prefix;
    private readonly int _blockSize;
    private readonly bool _createContainer;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _delegation = new(1, 1);
    private Task? _containerReady;
    private UserDelegationKey? _delegationKey;

    public AzureBlobStore(AzureBlobOptions options, TimeProvider clock)
        : this(CreateContainerClient(options), options, clock)
    {
    }

    internal AzureBlobStore(BlobContainerClient container, AzureBlobOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(options);
        _container = container;
        _prefix = string.IsNullOrWhiteSpace(options.Prefix) ? string.Empty : options.Prefix.Trim().Trim('/') + "/";
        _blockSize = options.BlockSizeMegabytes * 1024 * 1024;
        _createContainer = options.CreateContainer;
        _clock = clock;
    }

    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.SignedUrls | BlobCapabilities.RangedReads | BlobCapabilities.ServerSideCopy;

    /// <inheritdoc />
    public async Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
        options ??= new BlobPutOptions();
        var blob = _container.GetBlockBlobClient(BlobName(key));
        var headers = new BlobHttpHeaders { ContentType = options.ContentType };
        var conditions = options.Overwrite ? null : new BlobRequestConditions { IfNoneMatch = ETag.All };
        var buffer = ArrayPool<byte>.Shared.Rent(_blockSize);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            var filled = await FillAsync(content, buffer, _blockSize, cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, filled);
            if (filled < _blockSize)
            {
                var digest = hash.GetHashAndReset();
                using var body = new MemoryStream(buffer, 0, filled, writable: false);
                var put = await CallAsync(
                    () => blob.UploadAsync(body, new BlobUploadOptions { HttpHeaders = headers, Metadata = Metadata(options, digest), Conditions = conditions }, cancellationToken),
                    key).ConfigureAwait(false);
                return new BlobInfo(key, filled, put.Value.LastModified, options.ContentType, put.Value.ETag.ToString()) { Hash = ContentHash.FromBytes(digest) };
            }

            // Blocks staged and not committed are removed by the service after a week, so a write that fails leaves nothing.
            var blocks = new List<string>();
            long length = 0;
            while (filled > 0)
            {
                var id = Convert.ToBase64String(Encoding.ASCII.GetBytes(blocks.Count.ToString("D6", CultureInfo.InvariantCulture)));
                using (var body = new MemoryStream(buffer, 0, filled, writable: false))
                {
                    await CallAsync(() => blob.StageBlockAsync(id, body, new BlockBlobStageBlockOptions(), cancellationToken), key).ConfigureAwait(false);
                }

                blocks.Add(id);
                length += filled;
                filled = await FillAsync(content, buffer, _blockSize, cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, filled);
            }

            var whole = hash.GetHashAndReset();
            var committed = await CallAsync(
                () => blob.CommitBlockListAsync(blocks, new CommitBlockListOptions { HttpHeaders = headers, Metadata = Metadata(options, whole), Conditions = conditions }, cancellationToken),
                key).ConfigureAwait(false);
            return new BlobInfo(key, length, committed.Value.LastModified, options.ContentType, committed.Value.ETag.ToString()) { Hash = ContentHash.FromBytes(whole) };
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public async Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(BlobName(key));
        var options = new BlobDownloadOptions();
        if (range is { } part)
        {
            options.Range = new HttpRange(part.Offset, part.Length);
        }

        try
        {
            var download = await blob.DownloadStreamingAsync(options, cancellationToken).ConfigureAwait(false);
            return download.Value.Content;
        }
        catch (RequestFailedException exception) when (exception.Status == (int)HttpStatusCode.RequestedRangeNotSatisfiable && range is { } requested)
        {
            // A range that starts exactly at the end of the blob is empty; one that starts beyond it is not a part of it.
            var info = await HeadAsync(key, cancellationToken).ConfigureAwait(false)
                ?? throw new PermanentPortException($"There is no blob with the key '{key}'.", exception);
            return requested.Offset == info.Length
                ? new MemoryStream([], writable: false)
                : throw new PermanentPortException($"The range starts at byte {requested.Offset}, beyond the {info.Length} bytes of the blob '{key}'.", exception);
        }
        catch (RequestFailedException exception)
        {
            throw Translate(exception, key);
        }
    }

    /// <inheritdoc />
    public async Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken)
    {
        try
        {
            var properties = (await _container.GetBlobClient(BlobName(key)).GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
            return new BlobInfo(key, properties.ContentLength, properties.LastModified, string.IsNullOrEmpty(properties.ContentType) ? null : properties.ContentType, properties.ETag.ToString())
            {
                Hash = Hash(properties.Metadata.TryGetValue(HashMetadata, out var hex) ? hex : null),
            };
        }
        catch (RequestFailedException exception) when (exception.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (RequestFailedException exception)
        {
            throw Translate(exception, key);
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken) =>
        (await CallAsync(() => _container.GetBlobClient(BlobName(key)).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken), key).ConfigureAwait(false)).Value;

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pages = _container.GetBlobsAsync(new GetBlobsOptions { Prefix = _prefix + prefix.Value }, cancellationToken).AsPages();
        await using var enumerator = pages.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            Page<BlobItem> page;
            try
            {
                if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    yield break;
                }

                page = enumerator.Current;
            }
            catch (RequestFailedException exception) when (exception.Status == (int)HttpStatusCode.NotFound && _createContainer)
            {
                // The container is made with the first write; until then there is nothing in it.
                yield break;
            }
            catch (RequestFailedException exception)
            {
                throw Translate(exception, null);
            }

            foreach (var item in page.Values)
            {
                if (item.Name.Length > _prefix.Length && BlobKey.TryParse(item.Name[_prefix.Length..], out var key))
                {
                    yield return new BlobInfo(key, item.Properties.ContentLength ?? 0, item.Properties.LastModified ?? _clock.GetUtcNow(), item.Properties.ContentType, item.Properties.ETag?.ToString());
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken)
    {
        var from = _container.GetBlobClient(BlobName(source));
        if (await HeadAsync(source, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new PermanentPortException($"There is no blob with the key '{source}' to copy.");
        }

        // Within one account the service copies on the destination's authority, and keeps the content type and metadata.
        var copy = await CallAsync(() => _container.GetBlobClient(BlobName(destination)).StartCopyFromUriAsync(from.Uri, cancellationToken: cancellationToken), source).ConfigureAwait(false);
        try
        {
            await copy.WaitForCompletionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException exception)
        {
            throw Translate(exception, source);
        }
    }

    /// <inheritdoc />
    public async Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(BlobName(key));
        var expires = _clock.GetUtcNow().Add(lifetime);
        if (blob.CanGenerateSasUri)
        {
            return blob.GenerateSasUri(BlobSasPermissions.Read, expires);
        }

        var builder = new BlobSasBuilder(BlobSasPermissions.Read, expires)
        {
            BlobContainerName = _container.Name,
            BlobName = blob.Name,
            Resource = "b",
        };
        var delegation = await DelegationKeyAsync(expires, cancellationToken).ConfigureAwait(false);
        return new BlobUriBuilder(blob.Uri) { Sas = builder.ToSasQueryParameters(delegation, _container.AccountName) }.ToUri();
    }

    /// <inheritdoc />
    public void Dispose() => _delegation.Dispose();

    /// <summary>The container client the options describe.</summary>
    internal static BlobContainerClient CreateContainerClient(AzureBlobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Container);
        var connection = options.ConnectionStringFile is { Length: > 0 } file ? File.ReadAllText(file).Trim() : options.ConnectionString;
        if (!string.IsNullOrWhiteSpace(connection))
        {
            return new BlobContainerClient(connection, options.Container);
        }

        if (options.ServiceUri is not { } service)
        {
            throw new InvalidOperationException("Set ConnectionString, ConnectionStringFile or ServiceUri for the Azure blob store.");
        }

        var identity = new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = options.ManagedIdentityClientId });
        return new BlobServiceClient(service, identity).GetBlobContainerClient(options.Container);
    }

    /// <summary>The port's error for an error of the service.</summary>
    internal static PortException Translate(RequestFailedException exception, BlobKey? key)
    {
        var about = key is { } blob ? $" for the blob '{blob}'" : string.Empty;
        return exception.Status switch
        {
            (int)HttpStatusCode.NotFound => new PermanentPortException($"There is no blob with the key '{key}'.", exception),
            (int)HttpStatusCode.Conflict or (int)HttpStatusCode.PreconditionFailed => new PermanentPortException($"A blob with the key '{key}' already exists.", exception),
            (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.Unauthorized => new AuthenticationPortException($"The storage account refused the credentials{about}: {exception.Message}", exception),
            (int)HttpStatusCode.TooManyRequests or (int)HttpStatusCode.ServiceUnavailable => new ThrottledPortException($"The storage account asks to slow down{about}.", exception),
            0 or >= 500 => new TransientPortException($"The storage account could not be reached{about}: {exception.Message}", exception),
            _ => new PermanentPortException($"The storage account refused the request{about}: {exception.Message}", exception),
        };
    }

    private static Dictionary<string, string> Metadata(BlobPutOptions options, byte[] digest) =>
        new(options.Metadata, StringComparer.Ordinal) { [HashMetadata] = Convert.ToHexStringLower(digest) };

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
        catch (RequestFailedException exception)
        {
            throw Translate(exception, key);
        }
    }

    private string BlobName(BlobKey key) => _prefix + key.Value;

    // A user delegation key lasts up to seven days; one is fetched when the one held ends before the URL would.
    private async Task<UserDelegationKey> DelegationKeyAsync(DateTimeOffset expires, CancellationToken cancellationToken)
    {
        await _delegation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_delegationKey is { } held && held.SignedExpiresOn >= expires)
            {
                return held;
            }

            var now = _clock.GetUtcNow();
            var service = _container.GetParentBlobServiceClient();
            var key = await CallAsync(() => service.GetUserDelegationKeyAsync(now.AddMinutes(-5), now.AddDays(7), cancellationToken), null).ConfigureAwait(false);
            return _delegationKey = key.Value;
        }
        finally
        {
            _delegation.Release();
        }
    }

    private Task EnsureContainerAsync(CancellationToken cancellationToken)
    {
        if (!_createContainer)
        {
            return Task.CompletedTask;
        }

        var ready = _containerReady ??= CallAsync(() => _container.CreateIfNotExistsAsync(cancellationToken: CancellationToken.None), null);
        if (ready.IsFaulted)
        {
            _containerReady = null;
        }

        return ready.WaitAsync(cancellationToken);
    }
}
