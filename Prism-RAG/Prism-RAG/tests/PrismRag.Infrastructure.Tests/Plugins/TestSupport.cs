using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel.Ids;
using HealthReport = PrismRag.Abstractions.Operations.HealthReport;

namespace PrismRag.Infrastructure.Tests.Plugins;

internal static class Config
{
    /// <summary>Builds configuration from settings. A setting given twice takes its last value.</summary>
    public static IConfiguration From(params (string Key, string? Value)[] settings)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    public static IConfiguration Empty { get; } = From();
}

internal sealed class FakeHostEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";

    public string ApplicationName { get; set; } = "PrismRag.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>A plugin whose manifest and registration a test supplies.</summary>
internal sealed class DelegatePlugin(PluginManifest manifest, Action<IPluginBuilder> register) : IPrismRagPlugin
{
    public PluginManifest Manifest { get; } = manifest;

    public void Register(IPluginBuilder builder) => register(builder);
}

internal static class TestPlugins
{
    public static PluginManifest Manifest(string id, params PortId[] implements) => new()
    {
        Id = id,
        DisplayName = id,
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = implements,
    };

    public static PluginCandidate Candidate(PluginManifest manifest, Action<IPluginBuilder> register) =>
        new(new DelegatePlugin(manifest, register), manifest, PluginOrigin.CompiledIn, "PrismRag.Infrastructure.Tests");

    public static PluginCandidate Blob(string id = "test.blob", string key = "fake") =>
        Candidate(Manifest(id, PortId.BlobStore), builder => builder.AddBlobStore<FakeBlobStore>(key));

    public static PluginCandidate Fusion(string id = "test.fusion") =>
        Candidate(Manifest(id, PortId.FusionStrategy), builder => builder.AddFusionStrategy<FakeFusion>());

    /// <summary>One plugin for each required infrastructure port, each under the key "fake".</summary>
    public static PluginCandidate[] AllRequired() =>
    [
        Candidate(Manifest("test.search", PortId.SearchIndex), builder => builder.AddSearchIndexProvider<FakeSearchIndexProvider>("fake")),
        Blob(),
        Candidate(Manifest("test.queue", PortId.JobQueue, PortId.EventBus, PortId.Leases), builder => builder
            .AddJobQueue<FakeJobQueue>("fake")
            .AddEventBus<FakeEventBus>("fake")
            .AddLeaseProvider<FakeLeaseProvider>("fake")),
        Candidate(Manifest("test.secrets", PortId.SecretStore), builder => builder.AddSecretStore<FakeSecretStore>("fake")),
        WorkflowHost(),
    ];

    public static PluginCandidate WorkflowHost(string id = "test.workflow", string key = "fake") =>
        Candidate(Manifest(id, PortId.WorkflowHost), builder => builder.AddWorkflowHost<FakeWorkflowHost>(key));

    public static (string Key, string? Value)[] SelectAllRequired(params (string Key, string? Value)[] more) =>
    [
        .. PortSelectionOptions.RequiredPorts.Select(port => (PortSelectionOptions.SettingPath(port), (string?)"fake")),
        .. more,
    ];

    public static (string Key, string? Value)[] Enable(params string[] ids) =>
        [.. ids.Select((id, index) => ($"{PluginLoadOptions.SectionPath}:Enabled:{index}", (string?)id))];
}

internal sealed class FakeWorkflowHost : IWorkflowHost
{
    public WorkflowHostDescriptor Descriptor { get; } = new("workflowhost.fake");

    public Task StartAsync(HostStartRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task ReplyAsync(RunId run, WorkspaceId workspace, HostReply reply, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task CancelAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task ExpireAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, WorkspaceId workspace, long afterSequence, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<HostRunState?> GetStateAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(new HealthReport(HealthState.Healthy));
}

internal sealed class FakeSearchIndexProvider : ISearchIndexProvider
{
    public string Key => "fake";

    public SearchCapabilities Capabilities => SearchCapabilities.None;

    public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ISearchIndex GetIndex(CollectionName name) => throw new NotSupportedException();

    public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal class FakeBlobStore : IBlobStore
{
    public BlobCapabilities Capabilities => BlobCapabilities.None;

    public Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> DeleteAsync(BlobKey key, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>A blob store the container cannot create, because nothing registers what it asks for.</summary>
internal sealed class BlobStoreWithMissingDependency : FakeBlobStore
{
    public BlobStoreWithMissingDependency(IFormatProvider missing) => _ = missing;
}

/// <summary>A blob store that is handed the settings the host bound for its plugin.</summary>
internal sealed class BlobStoreWithOptions(FakeBlobOptions options) : FakeBlobStore
{
    public FakeBlobOptions Options { get; } = options;
}

internal sealed class FakeBlobOptions
{
    [System.ComponentModel.DataAnnotations.Required]
    public string? Root { get; set; }

    [System.ComponentModel.DataAnnotations.Range(1, 64)]
    public int Parallelism { get; set; } = 4;

    public string? Region { get; set; }
}

internal sealed class FakeJobQueue : IJobQueue
{
    public QueueCapabilities Capabilities => QueueCapabilities.None;

    public Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeEventBus : IEventBus
{
    public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler) => throw new NotSupportedException();
}

internal sealed class FakeLeaseProvider : ILeaseProvider
{
    public Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeSecretStore : ISecretStore
{
    public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task RotateKeysAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeSandbox : ICodeSandbox
{
    public SandboxDescriptor Descriptor => throw new NotSupportedException();

    public Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeUsageSink : IUsageSink
{
    public Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeModelProvider : IModelProviderPlugin
{
    public ModelProviderDescriptor Descriptor => throw new NotSupportedException();

    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeParser : IDocumentParser
{
    public ParserDescriptor Descriptor => throw new NotSupportedException();

    public bool CanParse(SourceFileInfo file, ParserOptions options) => throw new NotSupportedException();

    public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeLayoutAnalyzer : ILayoutAnalyzer
{
    public LayoutAnalyzerDescriptor Descriptor => throw new NotSupportedException();

    public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeChunker : IChunker
{
    public ChunkerDescriptor Descriptor => throw new NotSupportedException();

    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeEnricher : IChunkEnricher
{
    public EnricherDescriptor Descriptor => throw new NotSupportedException();

    public Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeCompiler : IKnowledgeCompiler
{
    public CompilerDescriptor Descriptor => throw new NotSupportedException();

    public Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeConnector : IDataSourceConnector
{
    public ConnectorDescriptor Descriptor => throw new NotSupportedException();

    public Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeChannel : IChatChannel
{
    public ChannelDescriptor Descriptor => throw new NotSupportedException();

    public Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeWebSearch : IWebSearchProvider
{
    public WebSearchDescriptor Descriptor => throw new NotSupportedException();

    public Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeAnalyzer : ITextAnalyzer
{
    public AnalyzerDescriptor Descriptor => throw new NotSupportedException();

    public IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode) => throw new NotSupportedException();
}

internal sealed class FakeRetrievalStep : IRetrievalStep
{
    public string Id => "fake";

    public int Order => 150;

    public Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken) => throw new NotSupportedException();
}

internal sealed class FakeFusion : IFusionStrategy
{
    public string Id => "fake";

    public IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec) => [];
}

internal sealed class HealthyCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Healthy());
}

internal sealed class DegradedCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Degraded());
}

internal sealed class UnhealthyCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Unhealthy("The disk is full."));
}

internal sealed class ThrowingCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        throw new TimeoutException("No answer in 5 s.");
}

internal sealed class CancelledCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(HealthCheckResult.Healthy());
    }
}
