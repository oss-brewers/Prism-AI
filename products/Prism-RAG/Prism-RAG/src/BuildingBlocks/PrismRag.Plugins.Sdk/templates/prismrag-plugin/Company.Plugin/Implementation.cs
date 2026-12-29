#if (kind == "search-index")
using PrismRag.Abstractions.Search;
#elif (kind == "blob")
using PrismRag.Abstractions.Storage;
#elif (kind == "queue")
using PrismRag.Abstractions.Messaging;
#elif (kind == "parser" || kind == "chunker")
using PrismRag.Abstractions.Documents;
#elif (kind == "connector")
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
#endif

namespace Company.Plugin;

// Every member below that throws NotImplementedException is yours to write. Throw a PortException
// subclass for a failure of the service behind the plugin (TransientPortException, ThrottledPortException,
// PermanentPortException), so that the platform can retry, wait or stop.
#if (kind == "search-index")

/// <summary>The search store. It owns collections and hands out an index for each.</summary>
public sealed class Implementation : ISearchIndexProvider
{
    /// <inheritdoc />
    public string Key => PluginEntry.ProviderKey;

    /// <inheritdoc />
    public SearchCapabilities Capabilities => SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.FilterPushdown;

    /// <inheritdoc />
    public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken) => throw new NotImplementedException();
}
#elif (kind == "blob")

/// <summary>The blob store.</summary>
public sealed class Implementation : IBlobStore
{
    /// <inheritdoc />
    public BlobCapabilities Capabilities => BlobCapabilities.None;

    /// <inheritdoc />
    public Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult<Uri?>(null);
}
#elif (kind == "queue")

/// <summary>The job queue. Delivery is at least once.</summary>
public sealed class Implementation : IJobQueue
{
    /// <inheritdoc />
    public QueueCapabilities Capabilities => QueueCapabilities.None;

    /// <inheritdoc />
    public Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken) => throw new NotImplementedException();
}
#elif (kind == "parser")

/// <summary>The document parser.</summary>
public sealed class Implementation : IDocumentParser
{
    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "company.parser",
        DisplayName = "Company.Plugin",
        Version = "1.0.0",
        Formats = ["txt"],
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options) => Descriptor.Formats.Contains(file.Extension);

    /// <inheritdoc />
    public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) => throw new NotImplementedException();
}
#elif (kind == "chunker")

/// <summary>The chunker.</summary>
public sealed class Implementation : IChunker
{
    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "company.chunker", DisplayName = "Company.Plugin" };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken) => throw new NotImplementedException();
}
#elif (kind == "connector")

/// <summary>The data-source connector.</summary>
public sealed class Implementation : IDataSourceConnector
{
    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = "company.connector",
        DisplayName = "Company.Plugin",
        AuthMethods = [ConnectorAuthMethod.ApiKey],
    };

    /// <inheritdoc />
    public Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken) => throw new NotImplementedException();
}
#endif