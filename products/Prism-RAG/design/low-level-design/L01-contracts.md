# L01 — Contracts

The public types of `PrismRag.Abstractions` and of the modules' contracts projects: what a plugin implements, what a host supplies, and what code that embeds Prism-RAG calls. Package `PrismAI.RAG.Abstractions`.

## 1. Identifiers, the principal and results

```csharp
namespace PrismRag.SharedKernel.Ids;

public readonly record struct TenantId(string Value)               // in place of the platform's WorkspaceId(Guid), which is gone
{
    public static TenantId FromGuid(Guid value);                   // a tenant that was a workspace: the Guid's text, as uuid::text writes it
}
public readonly record struct DatasetId(Guid Value);               // stays
public readonly record struct DocumentId(Guid Value);              // stays
public readonly record struct TemplateVersionId(Guid Value);       // new
```

`TenantId` is validated on construction: 1 to 64 characters of `[A-Za-z0-9._-]`. It is compared ordinally. It is never parsed: Prism-RAG gives no meaning to its content. A tenant that was a platform workspace is its Guid's text (`FromGuid`), so that data, secrets and keys made under the workspace stay readable under the tenant of that name (L02, section 2.1).

Owners and actors are subjects: strings of 1 to 200 characters, the credential's `sub` (or the subject of the key's creator, L09, section 2). The platform's `UserId` is not in the contracts or the kept code.

```csharp
namespace PrismRag.Abstractions.Access;                            // new

public enum PrincipalKind { User, App, Key, Service, System }

public sealed record KnowledgePrincipal(TenantId Tenant, string Subject, PrincipalKind Kind)
{
    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlySet<string> Permissions { get; init; } = FrozenSet<string>.Empty;
    public IReadOnlyList<DatasetId>? DatasetScope { get; init; }
    public IReadOnlyList<string> AccessPrincipals => [$"user:{Subject}", .. Groups.Select(g => $"group:{g}")];   // what acl_principals is matched against
}

public interface IKnowledgeContext                                 // replaces IWorkspaceContext of the Identity contracts
{
    TenantId Tenant { get; }                                       // throws outside a scope
    KnowledgePrincipal Principal { get; }
    bool IsSystem { get; }
}

public static class KnowledgeScope
{
    public static IDisposable Begin(KnowledgePrincipal principal);
    public static IDisposable BeginSystem(TenantId? tenant, string reason);
}
```

`Result<T>`, `Error` and `ValidationError` of the shared kernel stay. `Error` gains `Retryable`, and `ErrorKind` gains `Gone`, which the API answers with `410` (a tenant being erased, L09, section 1).

## 2. Ports that stay

Their members are the code's. Listed so that the set is complete.

```csharp
public interface ISearchIndexProvider
{
    string Key { get; }
    SearchCapabilities Capabilities { get; }
    Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken);
    Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken);
    ISearchIndex GetIndex(CollectionName name);
    Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken);
    Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken);   // C7.2; the default refuses (L03, section 3)
}

public interface ISearchIndex
{
    Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken);
    Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken);
    Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken);
    Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken);
    Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken);
    IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken);   // C7.2; the default refuses
}

public interface IBlobStore { /* Capabilities, PutAsync, OpenReadAsync(key, range), and the rest of the existing interface */ }

public interface IJobQueue
{
    QueueCapabilities Capabilities { get; }
    Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken);
    Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken);
    Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken);
    Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken);
    Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken);
    Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken);
    Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken);
    IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken);
}
public interface ILeaseProvider { Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken cancellationToken); }
public interface IEventBus { Task PublishAsync(IntegrationEvent e, CancellationToken ct); IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler); }

public interface ISecretStore
{
    Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken);
    Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken);
    Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken);
    Task RotateKeysAsync(CancellationToken cancellationToken);
}
public interface IContentScanner { Task<ScanVerdict> ScanAsync(Stream content, ScanContext context, CancellationToken cancellationToken); }

public interface IDocumentParser
{
    ParserDescriptor Descriptor { get; }
    bool CanParse(SourceFileInfo file, ParserOptions options);
    Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken);
}
public interface ILayoutAnalyzer { LayoutAnalyzerDescriptor Descriptor { get; } Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken); }
public interface IChunker { ChunkerDescriptor Descriptor { get; } IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken); }
public interface IChunkEnricher { EnricherDescriptor Descriptor { get; } Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken); }
public interface IKnowledgeCompiler { CompilerDescriptor Descriptor { get; } Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken); }
public interface ITextAnalyzer { AnalyzerDescriptor Descriptor { get; } IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode); }

public interface IDataSourceConnector
{
    ConnectorDescriptor Descriptor { get; }
    Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken);
    IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken cancellationToken);
    IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken cancellationToken);
    Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken);
}

public interface IRetrievalStep { string Id { get; } int Order { get; } Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken); }
public interface IFusionStrategy { string Id { get; } IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec); }
public interface IWebSearchProvider { WebSearchDescriptor Descriptor { get; } Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken); }
```

| Changed in a descriptor | How |
|---|---|
| Every descriptor that has options | Gains `OptionsSchema` where it lacks one (`ParserDescriptor`, `ChunkerDescriptor`, `EnricherDescriptor` have options classes today; `CompilerDescriptor` already carries a schema). Template validation and the catalogue need a schema for each |
| `EnrichmentContext`, `CompilationContext` | Lose the model reference string of the form `model@instance@provider`. They carry a `ModelTargets` (section 5) and the instructions of the stage's skill |
| `RetrievalContext` | `Workspace` becomes `Tenant`; gains `Principal` |

## 3. New ports

### 3.1 Retrieval strategies

```csharp
namespace PrismRag.Abstractions.Retrieval;

public interface IRetrievalStrategy
{
    StrategyDescriptor Descriptor { get; }
    Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken);
}

public sealed record StrategyDescriptor(string Id, string DisplayName)
{
    public string? Description { get; init; }
    public JsonSchemaDocument SettingsSchema { get; init; } = JsonSchemaDocument.Empty;
    public StrategyRequirements Requires { get; init; }               // flags: Graph, Communities, GraderModel, HostRetriever, RowProjection, WebSearch (optional)
    public bool ProducesAnswer { get; init; }                         // agentic: the retriever may return the answer itself
}

public sealed class StrategyContext
{
    public required ResolvedRetrieval Request { get; init; }          // section 4.1
    public required KnowledgePrincipal Principal { get; init; }
    public required JsonElement Settings { get; init; }               // the strategy's own section of the template
    public required DateTimeOffset Deadline { get; init; }
    public required StrategyBudget Budget { get; init; }              // model calls, tokens; decremented by the services below
    public required IRetrievalPipeline Pipeline { get; init; }
    public required INavigationService Navigation { get; init; }
    public required IStrategyModels Models { get; init; }             // a chat client for a named feature, within the budget
    public required RetrievalTraceBuilder Trace { get; init; }
    public IWebSearchProvider? WebSearch { get; init; }
    public IAgenticRetriever? Agentic { get; init; }
}

public interface IRetrievalPipeline
{
    Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken);
}
public sealed record PipelineRequest(string Question)
{
    public IReadOnlyList<RetrievalTurn> History { get; init; } = [];
    public RetrievalSettings? Settings { get; init; }                 // null: the resolved request's
    public IReadOnlyList<string>? Kinds { get; init; }
    public Filter? ExtraFilter { get; init; }                         // combined with the scope's by "and"; it can only narrow
    public IReadOnlyList<DatasetId>? Datasets { get; init; }          // a subset of the resolved request's
}
```

`IRetrievalPipeline` is the only way a strategy reaches the index. It always applies steps 100, 150 and 700 (scope, access, generation guard), whatever the request asks.

### 3.2 Functions

```csharp
namespace PrismRag.Abstractions.Functions;

public interface IKnowledgeFunction
{
    FunctionDescriptor Descriptor { get; }
    ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken);
}

public sealed record FunctionDescriptor(string Id, int Version)
{
    public required string Summary { get; init; }
    public required JsonSchemaDocument InputSchema { get; init; }
    public required JsonSchemaDocument OutputSchema { get; init; }
    public FunctionCost Cost { get; init; } = FunctionCost.Constant;  // Constant, Linear, Heavy
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(2);
    public bool ReadsReferenceData { get; init; }
    public string Reference => $"{Id}@{Version}";
}

public sealed class FunctionContext
{
    public required TenantId Tenant { get; init; }
    public required DateTimeOffset Now { get; init; }                 // the run's start time: the same on a repeat
    public string? Language { get; init; }
    public IReferenceData? Reference { get; init; }                   // rows of the tenant's table datasets; null unless ReadsReferenceData
    public JsonElement Options { get; init; }                         // what the template passed with the reference
}

public interface IReferenceData
{
    ValueTask<IReadOnlyList<JsonObject>> LookupAsync(string dataset, string column, JsonNode value, int limit, CancellationToken cancellationToken);
    string GenerationKey(string dataset);                             // part of the cache key of whatever used the lookup
}
```

## 4. Services

What the API, the MCP server and an embedding host call. Each is in its module's contracts project.

### 4.1 Retrieval

```csharp
public interface IRetrievalService                                   // changed
{
    Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken);
    Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken);
}

public sealed record RetrievalRequest(string Question, IReadOnlyList<DatasetId> Datasets)      // changed: gains Template, Strategy
{
    public string? Template { get; init; }                           // "name@version" or "name": the tenant's current published version
    public string? Strategy { get; init; }
    public IReadOnlyList<DocumentId> Documents { get; init; } = [];
    public RetrievalSettings? Settings { get; init; }
    public JsonElement? StrategySettings { get; init; }              // only without a template
    public IReadOnlyList<RetrievalTurn> History { get; init; } = [];
    public int Offset { get; init; }
    public bool IncludeTrace { get; init; }
    public DateTimeOffset? Deadline { get; init; }
}

public sealed record ResolvedRetrieval(RetrievalRequest Request, string Strategy, RetrievalSettings Settings, IReadOnlyList<DatasetId> Datasets)
{
    public TemplateVersionId? Template { get; init; }
    public JsonElement StrategySettings { get; init; }
    public AnswerSettings? Answer { get; init; }
}

public sealed record RetrievalResponse(IReadOnlyList<RankedChunk> Chunks, IReadOnlyList<DocumentAggregate> Documents, int Total, RetrievalTrace? Trace)   // changed
{
    public string Strategy { get; init; } = "hybrid";
    public Completeness Completeness { get; init; } = Completeness.Complete;     // Complete, or Partial(bound)
    public RetrievalIdentity Identity { get; init; }                 // kind, subject, whether access lists were applied
    public GraphContext? Graph { get; init; }                        // entities and relations used, for the graph strategy
    public string? Answer { get; init; }                             // only when an agentic retriever returned one
}
```

`RankedChunk`, `DocumentAggregate`, `RetrievalTrace` and `RetrievalSettings` stay. Since C5.1 the request, the response and these records live in `PrismRag.Abstractions.Retrieval`, beside the strategy port, so that a plugin strategy can use them; `IRetrievalService`, its errors and the citation records stay in `PrismRag.Retrieval.Contracts`. `ResolvedRetrieval` holds the template's identity as text, and `StrategyContext` gives a service provider until `Navigation` (C5.4) and the agentic retriever (C5.7) arrive. `RankedChunk` gains `Grade` (`relevant`, `partial`, `irrelevant`, with a score and spans) and `Via` gains the values `entity` and `community` beside `graph`. `RetrievalSettings.RerankModel` and `QueryModel` change from the three-part reference to a model target.

### 4.2 Answers and citations

```csharp
public interface IAnswerService                                      // new
{
    IAsyncEnumerable<AnswerEvent> AnswerAsync(AnswerRequest request, CancellationToken cancellationToken);
}
public sealed record AnswerRequest(RetrievalRequest Retrieval)
{
    public AnswerOverrides? Answer { get; init; }                    // what the template allows a request to set: citations mode, max output tokens
    public bool Stream { get; init; } = true;
}
public abstract record AnswerEvent                                   // RetrievalCompleted, ContentDelta, ReasoningDelta, Citations, AnswerRevised, Usage, AnswerCompleted, Failed
{ public required long Sequence { get; init; } }

public interface ICitationService                                    // stays
{
    Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken);
    string RenderInline(CitedAnswer answer);
}
```

### 4.3 The toolset, navigation, memory

```csharp
public interface IChunkReader                                        // stays
{
    ChunkSearchModes Modes { get; }
    Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken);
    Task<Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken);
}

public interface INavigationService                                  // changed: gains the graph members. The five existing members are shown in the shape this design needs:
                                                                     // each takes a scope with the principal. Their other parameters are the code's
{
    Task<bool> HasArtifactsAsync(NavigationScope scope, string kind, CancellationToken ct);
    Task<IReadOnlyList<RouteMatch>> RouteAsync(NavigationScope scope, string query, CancellationToken ct);
    Task<DocumentStructure?> StructureAsync(NavigationScope scope, DocumentId document, string? query, CancellationToken ct);
    Task<SectionRef?> SectionOfAsync(NavigationScope scope, string chunkId, CancellationToken ct);
    Task<IReadOnlyList<Neighbour>> NeighboursAsync(NavigationScope scope, string entityKey, int depth, int limit, CancellationToken ct);
    Task<IReadOnlyList<EntityView>> EntitiesAsync(NavigationScope scope, IReadOnlyList<string> keys, CancellationToken ct);            // new
    Task<IReadOnlyList<CommunityView>> CommunitiesAsync(NavigationScope scope, int level, string? entityKey, CancellationToken ct);     // new
    Task<CommunityView?> CommunityAsync(NavigationScope scope, string key, CancellationToken ct);                                       // new
}
// NavigationScope carries the tenant, the datasets and the principal, so that every member applies the access rules of L07, section 4.

public interface IMemoryService                                      // changed: gains ForgetUserAsync
{
    Task<Result<MemoryWriteReceipt>> WriteAsync(Guid memory, IReadOnlyList<MemoryMessageInput> messages, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<MemoryHit>>> SearchAsync(MemoryQuery query, CancellationToken cancellationToken);
    Task<Result<UserForgetReport>> ForgetUserAsync(string subject, CancellationToken cancellationToken);
}
```

### 4.4 Templates and skills

```csharp
public interface ITemplateService                                    // new
{
    Task<Result<TemplateDraft>> SaveDraftAsync(TemplateKind kind, string name, JsonNode document, string? baseHash, CancellationToken ct);
    Task<ValidationReport> ValidateAsync(JsonNode document, ValidationStage stage, CancellationToken ct);
    Task<Result<TemplateVersion>> PublishAsync(TemplateKind kind, string name, string draftHash, string? notes, CancellationToken ct);
    Task<Result> RetireAsync(TemplateKind kind, string name, int version, CancellationToken ct);
    Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, CancellationToken ct);      // "name", "name@n", "name@sha256:…", "builtin/…"
    Task<Result<TemplateTestResult>> TestAsync(TemplateTestRequest request, CancellationToken ct);
}

public sealed record ResolvedTemplate(TemplateVersionId Id, TemplateKind Kind, string Name, int Version, string Identity, JsonElement Document);

public interface ISkillLibrary                                       // new
{
    Task<Result<SkillVersion>> PutVersionAsync(string name, IAsyncEnumerable<SkillFileUpload> files, string? label, CancellationToken ct);
    Task<IReadOnlyList<SkillSummary>> SearchAsync(string? query, int limit, CancellationToken ct);
    Task<SkillVersion?> FindAsync(string name, string? version, CancellationToken ct);
    Task<Stream?> OpenFileAsync(string name, string version, string path, CancellationToken ct);
    Task<Result<SkillPrompt>> BuildPromptAsync(string reference, int tokenBudget, CancellationToken ct);       // instructions and the files they name
}

public interface IFunctionCatalogue                                  // new
{
    IReadOnlyList<FunctionDescriptor> All { get; }
    IKnowledgeFunction? Find(string reference);                      // "id@version"
}
```

### 4.5 Contracts between modules that stay

`IDatasetCatalog`, `IDocumentLifecycle`, `IDocumentSink`, `IChunkStore`, `IChunkIndexer`, `ITransitionSetProvider`, `IDatasetRowQueries`, `IKnowledgeBrowser`, `IFileTree`, `IIngestionService`, with the members the code has. `IPipelineVersionDirectory` goes, with pipelines. `IDocumentLifecycle.BeginGenerationAsync` keeps its `configHash` argument, which is now the hash of the effective template configuration.

## 5. Models

```csharp
namespace PrismRag.Abstractions.Models;

public interface IModelResolver                                      // stays as the interface call sites use; implemented over Prism.Gateway.IModelGateway.
                                                                     // Shown in the shape this design needs: where the code's member names differ, the code's are kept
{
    ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken ct);
    ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken ct);
    ValueTask<IReranker?> RerankerAsync(ModelUse use, string? target, CancellationToken ct);
    ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken ct);        // context window, maximum output, dimensions, token counter
}

public sealed record ModelUse(string Feature)                        // changed: Feature is the gateway's
{
    public ModelLane Lane { get; init; } = ModelLane.Interactive;    // Background for ingestion and compilation
    public string? ResourceId { get; init; }                         // a dataset, a document, a memory
    public string? RunId { get; init; }  public string? SessionId { get; init; }  public string? UserId { get; init; }
    public DateTimeOffset? Deadline { get; init; }
}

public sealed record ModelTargets(string? Chat, string? Embedding, string? Rerank, string? Grader);   // from a template's `models`
```

| A target | Becomes for the gateway |
|---|---|
| `null` | The first set of: the template's `models`; `Prism:Rag:Models:<feature>`; `ModelTarget.Default(kind)` |
| `route:<name>` | `ModelTarget.Route(name)` |
| `default:<kind>` | `ModelTarget.Default(kind)` |
| `connection/model` | `ModelTarget.Model(ModelRef.Parse(text))` |

The tenant is always the ambient one, passed as `ModelRequest.Tenant`. `ModelUse` maps to the gateway's `ModelUse(Feature) { Lane, Tags }`, with the resource, run, session and user as tags.

## 6. Host interfaces

```csharp
namespace PrismRag.Abstractions.Hosting;                             // all new, except where noted

public interface IPrincipalAccessor                                  // what the host's authentication produced for this request
{
    KnowledgePrincipal? Current { get; }
}

public interface IKnowledgeAuthorizer
{
    ValueTask<bool> IsAllowedAsync(KnowledgePrincipal principal, string action, ResourceRef resource, CancellationToken ct);
    ValueTask<IReadOnlyList<DatasetId>> ReadableDatasetsAsync(KnowledgePrincipal principal, IReadOnlyCollection<DatasetId>? among, CancellationToken ct);
}

public interface IPrincipalDirectory
{
    ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken ct);
}

public interface IKnowledgeAuditSink
{
    ValueTask WriteAsync(KnowledgeAuditRecord record, CancellationToken ct);
}
public sealed record KnowledgeAuditRecord(TenantId? Tenant, string ActorKind, string ActorId, string Action, string TargetKind, string TargetId, string Outcome, DateTimeOffset At)
{
    public string? TraceId { get; init; }  public string? RunId { get; init; }
    public IReadOnlyDictionary<string, string> Details { get; init; } = FrozenDictionary<string, string>.Empty;
}

public interface IAgenticRetriever
{
    Task<Result<AgenticResult>> RetrieveAsync(AgenticRequest request, CancellationToken cancellationToken);
}
public sealed record AgenticRequest(string Question, KnowledgePrincipal Principal, IReadOnlyList<DatasetId> Datasets)
{
    public IReadOnlyList<RetrievalTurn> History { get; init; } = [];
    public string Effort { get; init; } = "medium";                  // low, medium, high, ultra
    public bool WantAnswer { get; init; }
    public bool AllowWebSearch { get; init; }
    public required DateTimeOffset Deadline { get; init; }
    public string? RunId { get; init; }  public string? SessionId { get; init; }
}
public sealed record AgenticResult(IReadOnlyList<RankedChunk> Read, string? Answer, Completeness Completeness, RetrievalTrace Trace);

public interface ISkillScriptRunner
{
    Task<Result<JsonNode?>> RunAsync(SkillScriptRequest request, CancellationToken cancellationToken);
}
public sealed record SkillScriptRequest(TenantId Tenant, string Skill, string Version, string ScriptPath, JsonNode? Input)
{
    public required Func<string, CancellationToken, Task<Stream?>> OpenFile { get; init; }            // the skill's files, read-only
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
}
```

| Interface | Registered by default | Start-up report |
|---|---|---|
| `Prism.Gateway.IModelGateway` | No: required | Fails with the name of the missing registration |
| `IPrincipalAccessor` | The reference host's, over ASP.NET Core authentication | — |
| `IKnowledgeAuthorizer` | `GrantsAuthorizer` | — |
| `IPrincipalDirectory` | A pass-through, which admits the source's own names: the identity provider's subjects and groups | "source principals are not mapped" |
| `IKnowledgeAuditSink` | `LoggingAuditSink` | "audit records go to the log" |
| `IAgenticRetriever` | None | "strategy agentic: not supplied" |
| `ISkillScriptRunner` | None | "skill scripts: not supplied" |

A host supplies five of them through `PrismRagBuilder` (L11, section 2): `UseAuthorizer<T>()`, `UsePrincipalDirectory<T>()`, `UseAuditSink<T>()`, `UseAgenticRetriever<T>()` and `UseSkillScriptRunner<T>()`. A replacement keeps the default's lifetime.

`IPrincipalDirectory.ResolveAsync` returns, for each source principal, the principals it stands for; the first `user:<subject>` or `group:<group>` of the source principal's kind is the one admitted, and a source principal for which nothing is returned is unmapped (L09, section 4). `ITenantDirectory` (`PrismRag.Abstractions.Access`, implemented over the `tenants` table) answers a tenant's state and its own domains: `OwnDomainsAsync` returns none by default. `IDocumentSink.SetAccessAsync` returns `DocumentAccessUpdate(Changed, Unmapped)`, from which a sync run counts unmapped principals.

Prism-RAG also registers three things for Prism Gateway to use: its `ISecretStore` behind `Prism.Gateway.ISecretProvider`, its outbound guard behind `IEndpointGuard`, and its redactor behind `IRedactor`.

## 7. The plugin entry point

```csharp
public interface IPrismRagPlugin { PluginManifest Manifest { get; } void Register(IPluginBuilder builder); }      // stays

public interface IPluginBuilder                                      // changed
{
    IServiceCollection Services { get; }
    IConfiguration Configuration { get; }
    IHostEnvironment Environment { get; }
    IPluginBuilder AddSearchIndexProvider<T>(string key) where T : class, ISearchIndexProvider;
    IPluginBuilder AddBlobStore<T>(string key) where T : class, IBlobStore;
    IPluginBuilder AddJobQueue<T>(string key) where T : class, IJobQueue;
    IPluginBuilder AddEventBus<T>(string key) where T : class, IEventBus;
    IPluginBuilder AddLeaseProvider<T>(string key) where T : class, ILeaseProvider;
    IPluginBuilder AddSecretStore<T>(string key) where T : class, ISecretStore;
    IPluginBuilder AddProvider<TPort, TImplementation>(PortId port, string key) where TPort : class where TImplementation : class, TPort;
    IPluginBuilder AddRetrievalStrategy<T>() where T : class, IRetrievalStrategy;           // new
    IPluginBuilder AddKnowledgeFunction<T>() where T : class, IKnowledgeFunction;           // new
    // removed: AddCodeSandbox, AddUsageSink, AddModelProvider
}
```

`PortId` keeps `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases`, `SecretStore`, `Cache`, `DocumentParser`, `LayoutAnalyzer`, `Chunker`, `Enricher`, `KnowledgeCompiler`, `Connector`, `WebSearch`, `TextAnalyzer`, `RetrievalStep`, `FusionStrategy`, `ContentScanner`; gains `RetrievalStrategy` and `KnowledgeFunction`; loses `Sandbox`, `UsageSink`, `WorkflowHost`, `ModelProvider`, `Channel`, `AgentTool`, `WorkflowNode`, `ContextProvider`, `ProtocolAdapter`.

A manifest's contract version rises to 2.0 with these removals. A plugin built for 1.x that uses only ports that stay loads after a recompile; one that registers a removed port is refused with a message that names the port and where it went.
