#if (kind == "search-index")
using PrismRag.Abstractions.Search;
#elif (kind == "blob")
using PrismRag.Abstractions.Storage;
#elif (kind == "queue")
using PrismRag.Abstractions.Messaging;
#elif (kind == "model")
using PrismRag.Abstractions.Models;
#elif (kind == "parser" || kind == "chunker")
using PrismRag.Abstractions.Documents;
#elif (kind == "connector")
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
#elif (kind == "channel")
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
#elif (kind == "tool")
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
#elif (kind == "node")
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
#else
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Sandbox;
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
#elif (kind == "model")

/// <summary>
/// The model provider. Implement <c>IChatModelFactory</c>, <c>IEmbeddingModelFactory</c> and the other
/// factory interfaces on this class for what the provider's models can do.
/// </summary>
public sealed class Implementation : IModelProviderPlugin
{
    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = "company",
        DisplayName = "Company.Plugin",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming,
    };

    /// <inheritdoc />
    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) => throw new NotImplementedException();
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
#elif (kind == "channel")

/// <summary>The chat channel.</summary>
public sealed class Implementation : IChatChannel
{
    /// <inheritdoc />
    public ChannelDescriptor Descriptor { get; } = new()
    {
        Id = "company.channel",
        DisplayName = "Company.Plugin",
        Transport = ChannelTransport.Webhook,
    };

    /// <inheritdoc />
    public Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) =>
        throw new NotImplementedException();

    /// <inheritdoc />
    public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken) => throw new NotImplementedException();
}
#elif (kind == "tool")

/// <summary>The tool provider. The tools are ordinary <see cref="AITool"/> instances.</summary>
public sealed class Implementation : IAgentToolProvider
{
    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor { Name = "echo", Description = "Returns the text it is given." },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<AITool>>([AIFunctionFactory.Create((string text) => text, "echo", "Returns the text it is given.")]);
}
#elif (kind == "node")

/// <summary>The factory of one type of canvas node.</summary>
public sealed class Implementation : IWorkflowNodeFactory
{
    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = "company.node",
        DisplayName = "Company.Plugin",
        Category = NodeCategory.Shared,
        Inputs = [new NodePort("in", "text")],
        Outputs = [new NodePort("out", "text")],
    };

    /// <inheritdoc />
    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

    /// <inheritdoc />
    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) => throw new NotImplementedException();
}
#else

/// <summary>The code sandbox.</summary>
public sealed class Implementation : ICodeSandbox
{
    /// <inheritdoc />
    public SandboxDescriptor Descriptor { get; } = new()
    {
        Id = PluginEntry.ProviderKey,
        DisplayName = "Company.Plugin",
        Languages = ["python"],
    };

    /// <inheritdoc />
    public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
}
#endif