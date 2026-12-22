# 03 — Plugin Architecture

Everything Prism-RAG depends on outside its own domain logic is reached through a **port** (a contract) and supplied by a **plugin** (an implementation). This document defines the plugin model, the catalogue of ports with their contracts, how plugins are selected, loaded and isolated, how the platform adapts to what a plugin can do, and how conformance is proven.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. Goals

| # | Goal | Requirement |
|---|---|---|
| 1 | Swap any provider by configuration, with no change to application code | FR-EXT-008 |
| 2 | Add a provider without touching the platform source | FR-EXT-004 |
| 3 | Adapt to what a provider can do instead of testing for product names | FR-EXT-003 |
| 4 | Prove equivalence between providers with shared tests | NFR-MNT-005 |
| 5 | Keep untrusted extension out of the platform process | NFR-SEC-014 |

## 2. The model in one page

```mermaid
flowchart LR
    subgraph Host["Host (PrismRag.Api / PrismRag.Worker)"]
        CR[Composition root]
        PL[Plugin loader]
        REG[Plugin registry\nmanifests + health]
    end
    subgraph Core
        MOD[Modules]
        ABS[PrismRag.Abstractions\nports]
    end
    subgraph Plugins
        P1[search.postgres]
        P2[search.qdrant]
        P3[models.openai]
        P4[parsing.pdf]
        P5[connectors.sharepoint]
    end
    CFG[(Configuration)] --> PL
    PL --> REG
    PL -->|Register| CR
    P1 & P2 & P3 & P4 & P5 -.implements.-> ABS
    MOD -->|depends on| ABS
    CR -->|keyed services| MOD
```

1. A **port** is an interface in `PrismRag.Abstractions` (or `PrismRag.Abstractions.Agents` for contracts that need Agent Framework types).
2. A **plugin** is an assembly that implements one or more ports and exposes one `IPrismRagPlugin` entry point with a **manifest**.
3. The **plugin loader** discovers plugins, validates manifests and options, and lets each plugin register its implementations as **keyed services**.
4. Modules ask for a port through a **resolver** (for example `ISearchIndexProvider` for the configured provider, or `IModelResolver` for a model id); they never name a plugin.
5. Each port has a **conformance kit**: an abstract test suite every implementation must pass.

## 3. Port kinds

| Kind | Meaning | Selection | Examples |
|---|---|---|---|
| **Infrastructure port** | One named provider serves the deployment (named instances allow more than one where useful) | `PrismRag:Plugins:<Port>:Provider` | Search index, blob store, job queue, cache, lease provider, secret store, sandbox, usage sink, workflow host |
| **Catalogue port** | Many implementations are active together; the platform lists them and resources refer to one by id | Enabled list; resources store the plugin id | Model providers, parsers, chunkers, enrichers, compilers, connectors, channels, tools, workflow nodes, web search, text analysers, retrieval steps, fusion strategies, content scanners |

## 4. Plugin entry point and manifest

```csharp
namespace PrismRag.Abstractions.Plugins;

public interface IPrismRagPlugin
{
    PluginManifest Manifest { get; }
    void Register(IPluginBuilder builder);
}

public sealed record PluginManifest
{
    public required string Id { get; init; }                 // "search.postgres" — lower-case, dot-separated, globally unique
    public required string DisplayName { get; init; }
    public required Version Version { get; init; }
    public required string ContractVersion { get; init; }     // version of PrismRag.Abstractions it was built against, e.g. "1.0"
    public required IReadOnlyList<PortId> Implements { get; init; }
    public PluginStability Stability { get; init; } = PluginStability.Stable;   // Stable | Preview | Experimental
    public string? License { get; init; }                     // SPDX identifier of the plugin and its mandatory dependencies
    public IReadOnlyList<string> RequiresPlugins { get; init; } = [];
    public bool HasNativeDependencies { get; init; }
    public Type? OptionsType { get; init; }                   // bound from configuration and validated
}

public interface IPluginBuilder
{
    IServiceCollection Services { get; }
    IConfiguration Configuration { get; }                     // the plugin's own section only
    IHostEnvironment Environment { get; }

    // Infrastructure ports — registered under the plugin's provider key
    IPluginBuilder AddSearchIndexProvider<T>(string key) where T : class, ISearchIndexProvider;
    IPluginBuilder AddBlobStore<T>(string key) where T : class, IBlobStore;
    IPluginBuilder AddJobQueue<T>(string key) where T : class, IJobQueue;
    IPluginBuilder AddEventBus<T>(string key) where T : class, IEventBus;
    IPluginBuilder AddLeaseProvider<T>(string key) where T : class, ILeaseProvider;
    IPluginBuilder AddSecretStore<T>(string key) where T : class, ISecretStore;
    IPluginBuilder AddCodeSandbox<T>(string key) where T : class, ICodeSandbox;
    IPluginBuilder AddUsageSink<T>(string key) where T : class, IUsageSink;

    // Catalogue ports — added to the catalogue under their own descriptor id
    IPluginBuilder AddModelProvider<T>() where T : class, IModelProviderPlugin;
    IPluginBuilder AddDocumentParser<T>() where T : class, IDocumentParser;
    IPluginBuilder AddLayoutAnalyzer<T>() where T : class, ILayoutAnalyzer;
    IPluginBuilder AddChunker<T>() where T : class, IChunker;
    IPluginBuilder AddEnricher<T>() where T : class, IChunkEnricher;
    IPluginBuilder AddKnowledgeCompiler<T>() where T : class, IKnowledgeCompiler;
    IPluginBuilder AddConnector<T>() where T : class, IDataSourceConnector;
    IPluginBuilder AddChannel<T>() where T : class, IChatChannel;
    IPluginBuilder AddWebSearch<T>() where T : class, IWebSearchProvider;
    IPluginBuilder AddTextAnalyzer<T>() where T : class, ITextAnalyzer;
    IPluginBuilder AddRetrievalStep<T>() where T : class, IRetrievalStep;
    IPluginBuilder AddFusionStrategy<T>() where T : class, IFusionStrategy;
    IPluginBuilder AddHealthCheck<T>(string name) where T : class, IHealthCheck;
}
```

Agent-facing registrations (`AddToolProvider<T>`, `AddNodeFactory<T>`, `AddContextProviderFactory<T>`) are extension methods defined in `PrismRag.Abstractions.Agents`, which is the only contract package that references Agent Framework assemblies. They add the implementation to the service collection of the builder as a singleton, once.

Because the builder exposes `IServiceCollection`, `IConfiguration`, `IHostEnvironment` and `IHealthCheck`, `PrismRag.Abstractions` references the four `Microsoft.Extensions` abstraction packages that define them, besides the shared kernel and `Microsoft.Extensions.AI.Abstractions`. It references no implementation package.

A plugin id is words of lower-case letters and digits, hyphenated at will, with at least one dot between them: `search.postgres`, `models.openai-compatible`. `PluginManifest.Validate()` checks the id, the display name, the form of the contract version and that at least one port is implemented; `ContractVersion.IsCompatible` holds the rule of section 12.

**Rules for plugins**

1. A plugin registers services only through `IPluginBuilder`; it must not replace platform services.
2. A plugin reads only its own configuration section and receives secrets through `ISecretStore` references, never from raw configuration in production. The one exception is a plugin the secret store itself stands on: the PostgreSQL queue reads the platform database's connection string from its settings, as the hosts read `ConnectionStrings:prismrag`.
3. A plugin holds no static mutable state; lifetime is managed by the container.
4. All I/O is asynchronous and honours the cancellation token.
5. A plugin throws `PortException` subclasses (`TransientPortException` and its `TimeoutPortException`, `ThrottledPortException` with retry-after, `PermanentPortException` and its `AuthenticationPortException`, `CapabilityNotSupportedException`) so the platform can apply uniform resilience. A plugin that calls a model provider over HTTP takes the instance's client from `IProviderHttpClientFactory`, which carries the platform's resilience pipeline and the guard against private addresses.
6. A plugin emits telemetry through the supplied `ActivitySource` and `Meter` names (`PrismRag.Plugin.<id>`).
7. A plugin that keeps tables in the platform's database ships them as ordered SQL scripts (`PluginSchema` in the SDK), which the migrator applies; a host never changes the schema.

## 5. Configuration

```jsonc
{
  "PrismRag": {
    "Plugins": {
      "Load": {
        "Enabled": [ "search.postgres", "storage.filesystem", "queue.postgres",
                     "models.openai", "models.openai-compatible", "models.ollama",
                     "parsing.pdf", "parsing.office", "parsing.web", "chunking.builtin" ],
        "DynamicDirectory": null,              // set to enable loading from disk
        "AllowList": []                        // SHA-256 of permitted dynamically loaded plugin assemblies
      },
      "SearchIndex": { "Provider": "postgres", "Options": { "HnswM": 16, "HnswEfConstruction": 64 } },
      "BlobStore":   { "Provider": "filesystem", "Options": { "Root": "/var/lib/prismrag/blobs" } },
      "JobQueue":    { "Provider": "postgres" },
      "EventBus":    { "Provider": "postgres" },
      "Leases":      { "Provider": "postgres" },
      "Cache":       { "Provider": "memory" },
      "SecretStore": { "Provider": "dataprotection" },
      "Sandbox":     { "Provider": "none" },
      "WorkflowHost": { "Provider": "inprocess" },   // "prismworkflow" selects Prism Workflow (ADR-028)
      "Catalogue": {
        "parsing.pdf": { "LayoutModelPack": "default", "RenderDpi": 200 },
        "models.openai-compatible": { "DefaultTimeoutSeconds": 120 }
      }
    }
  }
}
```

**Where a plugin reads its settings.** A plugin sees one section and nothing else: `PrismRag:Plugins:Catalogue:<plugin id>`, overlaid by `PrismRag:Plugins:<Port>:Options` of every infrastructure port the plugin implements. When the manifest names an `OptionsType`, the host binds that type from the section, validates its data annotations and puts the instance in the container; a failure names the full key, for example `PrismRag:Plugins:BlobStore:Options:Root`.

**Required and optional ports.** A host cannot start without a provider for `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases` and `SecretStore`. `WorkflowHost` joins them when the port arrives with WP-3.15; its built-in provider is `inprocess`. `Sandbox` and `UsageSink` may be left unset or set to `none`. The selected provider of each required port is also registered as a plain service, so application code asks for `IBlobStore` and never for a key; `PortResolver<TPort>` is there for code that must cope with an optional port.

**Start-up validation** (FR-EXT-002). The host fails fast, naming the setting, when: a required infrastructure port has no provider; the named provider is not registered; a plugin's options fail validation; a plugin's contract version is unsupported; a required plugin dependency is missing; or a dynamically loaded assembly is not on the allow-list. `prismrag admin plugins list` and `GET /api/v1/admin/plugins` report the same information at run time.

## 6. Capability negotiation

Plugins declare what they can do. The platform reads capabilities and either uses the feature or supplies a fallback. Application code never tests for a product.

```csharp
[Flags]
public enum SearchCapabilities
{
    None              = 0,
    Lexical           = 1 << 0,   // ranked full-text search with field boosts
    Dense             = 1 << 1,   // approximate nearest-neighbour vector search
    Sparse            = 1 << 2,   // learned or BM25 sparse vectors
    ServerSideFusion  = 1 << 3,   // weighted-sum and/or RRF computed by the store
    RankFeatures      = 1 << 4,   // additive numeric boosts (priority, tag features)
    Regex             = 1 << 5,   // regular-expression match over text
    FilterPushdown    = 1 << 6,   // full Filter AST evaluated by the store
    Highlight         = 1 << 7,
    Facets            = 1 << 8,
    OrderedScan       = 1 << 9,   // stable ordered iteration by fields
    PartialUpdate     = 1 << 10,  // patch fields without re-sending the record
    ServerSideAnalysis= 1 << 11,  // language analysers run in the store
    MultiVector       = 1 << 12   // several named vectors per record
}
```

| Missing capability | Platform fallback |
|---|---|
| `ServerSideFusion` | Run lexical and dense queries separately and fuse with the configured `IFusionStrategy` |
| `RankFeatures` | Fetch feature fields and add boosts during ranking |
| `Lexical` | Dense-only recall, with keyword similarity computed during ranking over the candidate set; the UI states reduced keyword recall |
| `Regex` | Ordered scan within the scope with managed regular-expression matching, bounded by a scan budget |
| `FilterPushdown` (partial) | Push down the supported sub-expression, post-filter the rest; refuse if the unfiltered candidate set exceeds a safety bound |
| `Highlight` | Managed highlighting over returned text |
| `PartialUpdate` | Read–modify–write |
| `ServerSideAnalysis` | Index pre-analysed token fields produced by `ITextAnalyzer` |
| `Facets` | Aggregate from the relational store where the field is mirrored, otherwise bounded scan |

The same pattern applies to other ports: `BlobCapabilities` (signed URLs, ranged reads, server-side copy), `QueueCapabilities` (priorities, delayed delivery, push signals), `ModelCapabilities` (streaming, tools, structured output, vision, reasoning), `ConnectorCapabilities` (incremental cursor, deletion detection, permissions), `SandboxCapabilities` (languages, network policy, file I/O).

`search.postgres` declares every capability but `Sparse` and `MultiVector`. `search.qdrant` declares `Lexical`, `Dense`, `ServerSideFusion`, `RankFeatures`, `FilterPushdown`, `Facets`, `OrderedScan` and `PartialUpdate`. It fetches both legs and fuses them itself, as the reference does, because Qdrant's own reciprocal-rank fusion counts ranks from 0 and it has no weighted sum of min-max normalised scores. It tests a suffix again on the records it reads back, as Qdrant has no suffix match, and it orders a scan in memory, within a bound, as Qdrant orders by one numeric field only. It asks Qdrant to match a share of the terms (`min_should`) only while the combinations of that share stay within 10,000, as Qdrant plans such a condition through every combination of its terms and runs out of memory on a long question; past the bound Qdrant returns the records with any of the terms, and the plugin counts the terms of each record again (D-R1-94). The platform highlights and matches regular expressions for it.

`search.elasticsearch` and `search.opensearch` declare every capability but `Sparse`, `Regex` and `MultiVector`, and so does `search.azure-ai-search`, which fetches the two legs of a hybrid search side by side and fuses them itself, as the service's own fusion is reciprocal rank with constants of its own, and measures the dense similarity from the vectors it reads back. `search.vectordata`, the bridge over `Microsoft.Extensions.VectorData` connectors, declares `Dense`, `FilterPushdown`, `RankFeatures`, `Facets`, `OrderedScan` and `PartialUpdate`: the connector selects the records of a scope and finds the nearest vectors among them, and the plugin does the rest of a filter, the ordering, the counts, the patches and the rank features over those records, within a bound. It declares no `Lexical`: the abstraction has no portable full-text query, so recall is dense only, as the `Lexical` row above says, and `TCK-SEARCH` searches its dense leg in the cases about scope, availability, rank features and paging (WP-10.3).

`TCK-SEARCH` runs each ranking fixture twice — with the capability and with it masked — and requires identical ordering, which proves the fallbacks. The kit holds a reference computation for each of them, written against the port alone (`SearchKit` in `PrismRag.Conformance`), and that computation is the definition of the fallback.

**How a search is ranked.** The steps are the same in every store. Each query leg produces its own list: the lexical leg its best `LexicalQuery.K` matches, the dense leg its `DenseQuery.K` nearest neighbours. Several lists are fused: for a weighted sum each list is scaled to 0–1 by its own lowest and highest score (a list of equal scores counts as all 1), multiplied by its weight, and added; for reciprocal-rank fusion a record scores the weight of each list divided by the rank constant plus its rank in that list, counted from 1. Rank features are then added to the score of every candidate: the priority times its weight, plus the weight of each tag times the record's feature for that tag. The candidates are sorted by score and then by id, and only then paged, so the candidates do not depend on the page that is asked for. A regular expression on its own returns its matches in reading order; with other legs it acts as a filter.

## 7. Port catalogue

The sketches below are abridged. They write `ct` for the cancellation token, which the contracts name `cancellationToken`, and they leave out the small records a signature mentions. The contract assemblies are the authority: their public surface is pinned by a committed baseline (`PublicAPI.Unshipped.txt`) at contract version `1.0`.

### 7.1 Models

`Microsoft.Extensions.AI` already defines the chat and embedding contracts; Prism-RAG adds only what is missing.

```csharp
namespace PrismRag.Abstractions.Models;

public interface IModelProviderPlugin
{
    ModelProviderDescriptor Descriptor { get; }   // id, display name, capabilities, JSON schema of instance settings, regions
    Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken ct);
    Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken ct);
}

// A provider implements only the factories for capabilities it supports.
public interface IChatModelFactory
{ IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model); }

public interface IEmbeddingModelFactory
{ IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model); }

public interface IRerankModelFactory        { IReranker CreateReranker(ProviderInstance instance, ModelDescriptor model); }
public interface ISpeechToTextModelFactory  { ISpeechToText CreateSpeechToText(ProviderInstance instance, ModelDescriptor model); }
public interface ITextToSpeechModelFactory  { ITextToSpeech CreateTextToSpeech(ProviderInstance instance, ModelDescriptor model); }
public interface IDocumentOcrModelFactory   { IDocumentOcr CreateDocumentOcr(ProviderInstance instance, ModelDescriptor model); }
public interface IAccountBalanceProvider    { Task<AccountBalance?> GetBalanceAsync(ProviderInstance instance, CancellationToken ct); }
public interface IModelPresets              { IReadOnlyList<ModelDescriptor> Presets { get; } }   // the models the plugin knows: listed when the provider has no listing, and filling in what a listing leaves out (FR-MOD-006)

public interface IReranker
{
    Task<IReadOnlyList<RerankScore>> RerankAsync(
        string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken ct = default);
}

public interface ISpeechToText
{
    Task<Transcript> TranscribeAsync(Stream audio, TranscriptionOptions? options = null, CancellationToken ct = default);
}

public interface ITextToSpeech
{
    IAsyncEnumerable<AudioChunk> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken ct = default);
}

public interface IDocumentOcr
{
    Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken ct = default);   // page image or document → text blocks with positions
}

public sealed record ModelDescriptor(
    string Name, ModelCapabilities Capabilities, int? ContextWindow, int? MaxOutputTokens,
    int? EmbeddingDimensions, IReadOnlyList<int>? SelectableDimensions, string? TokenizerId,
    IReadOnlyDictionary<string, string> Extra);
```

`ProviderInstance` gives the plugin the endpoint, region, non-secret settings and a `SecretRef` for credentials. The platform — not the plugin — wraps every returned client with the gateway pipeline (telemetry, usage metering, rate limiting, resilience, caching where safe); see document 04, section 2.

Where `Microsoft.Extensions.AI` gains a stable interface for speech or other capabilities, the corresponding Prism-RAG interface becomes a thin adapter over it without changing callers.

### 7.2 Search index

```csharp
namespace PrismRag.Abstractions.Search;

public interface ISearchIndexProvider
{
    string Key { get; }
    SearchCapabilities Capabilities { get; }
    Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken ct);        // idempotent; additive schema changes only
    Task DropCollectionAsync(CollectionName name, CancellationToken ct);
    ISearchIndex GetIndex(CollectionName name);
    Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken ct);
}

public interface ISearchIndex
{
    Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken ct);
    Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken ct);
    Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken ct);
    Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken ct);
    Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken ct);
    IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, CancellationToken ct);
    Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken ct);
}

public sealed record IndexScope(WorkspaceId Workspace, IReadOnlyList<DatasetId> Datasets);   // no public parameterless constructor

public sealed record SearchRequest(IndexScope Scope)
{
    public LexicalQuery? Lexical { get; init; }       // weighted terms, phrases with slop, field boosts, minimum-should-match
    public DenseQuery? Dense { get; init; }           // vector, vector field, k, minimum similarity
    public SparseQuery? Sparse { get; init; }
    public RegexQuery? Regex { get; init; }
    public FusionSpec Fusion { get; init; } = FusionSpec.WeightedSum(lexical: 0.7, dense: 0.3);
    public Filter? Filter { get; init; }              // portable expression tree: And, Or, Not, Eq, In, Range, Contains, StartsWith, Exists
    public RankFeatures? RankFeatures { get; init; }  // additive boosts: dataset priority, tag features
    public int Offset { get; init; }
    public int Limit { get; init; } = 64;
    public FieldSelection Fields { get; init; } = FieldSelection.Default;
    public HighlightSpec? Highlight { get; init; }
    public bool IncludeUnavailable { get; init; }     // default false: only active generation, enabled documents and chunks
}
```

`IndexScope` is a required constructor argument of every read and write request, so a query without a workspace cannot be expressed. Two scopes are equal when they name the same workspace and the same set of datasets, whatever the order.

A `Filter` is a tree of records (`AndFilter`, `OrFilter`, `NotFilter`, `EqualsFilter`, `InFilter`, `RangeFilter`, `ContainsFilter`, `StartsWithFilter`, `EndsWithFilter`, `ExistsFilter`) built with the static factory methods or the fluent `AndAlso`, `OrElse` and `Negate`, compared by structure, and translated by a plugin through `IFilterVisitor<TResult>`. The value a filter compares with is a `FilterValue`: text, a whole number, a number, a boolean, an instant or null, so that a filter means the same in every store. `FilterSerializer` writes a filter as JSON with an `op` discriminator, for example `{"op":"eq","field":"lang","value":"en"}`, and a value keeps its kind across the round trip (`2` is a whole number, `2.0` is not, and an instant is written as `{"date":"…"}`). `IndexFields` holds the names of the fields in document 02, section 5.2. `CollectionSpec` describes fields with portable types (`Keyword`, `Text(language)`, `Integer`, `Float`, `Boolean`, `DateTime`, `DenseVector(dimensions, metric)`, `SparseVector`, `Json`) and each plugin maps them to its native schema. The record and field layout is in document 02, section 5.

### 7.3 Storage, queue, coordination

```csharp
namespace PrismRag.Abstractions.Storage;

public interface IBlobStore
{
    BlobCapabilities Capabilities { get; }
    Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken ct);
    Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken ct);
    Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken ct);
    Task<bool> DeleteAsync(BlobKey key, CancellationToken ct);
    IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, CancellationToken ct);
    Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken ct);
    Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken ct);   // null when unsupported
}

namespace PrismRag.Abstractions.Messaging;

public interface IJobQueue
{
    QueueCapabilities Capabilities { get; }
    Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken ct);      // options: delay, priority, dedup key
    Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken ct);  // queue, max count, visibility timeout, fair-share key
    Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken ct);
    Task CompleteAsync(LeaseToken token, CancellationToken ct);
    Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken ct);
    Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken ct);
    Task ReleaseAsync(LeaseToken token, CancellationToken ct);   // a stopping worker gives the job back; uncounted with QueueCapabilities.UncountedRelease
    Task<QueueStats> GetStatsAsync(string queue, CancellationToken ct);
    IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken ct);     // wake-up hints; polling fallback
}

public interface IDeadLetterQueue   // optional, beside IJobQueue: the dead letters an operator reaches (WP-9.2)
{
    Task<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(string? queue, string? after, int limit, CancellationToken ct);  // newest first
    Task<JobEnvelope?> RedriveAsync(string id, CancellationToken ct);   // back on its queue, attempts reset, in one step: once only
    Task<bool> DiscardAsync(string id, CancellationToken ct);
}

public interface IEventBus
{
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken ct);
    IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler);
}

public interface ILeaseProvider
{
    Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken ct);     // ILease: RenewAsync, ReleaseAsync, IsHeld, fencing token
}
```

Delivery is at-least-once; handlers are idempotent (document 02, section 8). The job *record* (status, attempts, result) lives in the relational store regardless of the queue plugin, so a broker carries only a job id and routing data. The broker plugins of WP-9.6 (`queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus`) keep the jobs' rows in the tables of `queue.postgres`, which they require and through which they lease, and carry each job's id, queue and fair-share key to the listening workers as a wake-up signal; a listener also signals once each time it starts to listen, since a job signalled before then reached no one; a worker still polls at its interval, so a broker outage delays work and loses none. Their event buses are the brokers' own. A queue that keeps its dead letters where an operator can reach them implements `IDeadLetterQueue` beside the port (`queue.postgres`, and the broker plugins through its tables); the admin console lists, re-drives and discards them, and shows a queue without it as keeping none.

The **cache** is the eleventh infrastructure port, optional: its interface is `Microsoft.Extensions.Caching.Distributed.IDistributedCache`, registered with `AddProvider<IDistributedCache, T>(PortId.Cache, key)`, the second level of the platform's caches shared by the hosts (the query vectors of retrieval, WP-9.6). With no provider, or `memory`, each host keeps its caches in its own memory and none is registered; a provider reports a server it cannot reach as a `TransientPortException`, which a cache takes as a miss. A blob store adds `BlobPrefix.Roots`, the prefixes every key lies under, for a walk of the whole store.

### 7.4 Document processing

```csharp
namespace PrismRag.Abstractions.Documents;

public interface IDocumentParser
{
    ParserDescriptor Descriptor { get; }      // id, formats, options schema, IsolationMode (InProcess | ParserHost | Remote), produces positions?
    bool CanParse(SourceFileInfo file, ParserOptions options);
    Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken ct);
}

public interface ILayoutAnalyzer            // the "model pack" seam for layout-aware PDF and image parsing
{
    LayoutAnalyzerDescriptor Descriptor { get; }
    Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken ct);    // regions, text lines (PageLayout.Lines), table structures (cells with their boxes)
}

public interface IParserModels              // handed to a parser on ParseRequest.Models by the parser stage; null in the parser host
{
    Task<ISpeechToText> GetSpeechToTextAsync(string? model, CancellationToken ct);    // model@instance@provider, or the workspace default
    Task<IChatClient> GetVisionChatClientAsync(string? model, CancellationToken ct);  // the workspace default vision model when none is named
}

public interface IPageImages                // handed to a parser on ParseRequest.Pages: the file's pages, rendered in the parser host when the renderer asks for it
{
    Task<IReadOnlyList<PageImage>> RenderAsync(IReadOnlyList<int> pageIndexes, int dpi, CancellationToken ct);
}

public interface IPageRenderer              // registered by a parser plugin as a service, like IThumbnailRenderer
{
    PageRendererDescriptor Descriptor { get; }
    Task<IReadOnlyList<PageImage>> RenderAsync(PageRenderRequest request, CancellationToken ct);
}

public interface IParserAvailability        // a parser that can say it cannot run now, and why (FR-PARSE-014); ParserDescriptor.RequiredModels names the models it calls
{
    ParserAvailability Availability { get; }
}

public interface IThumbnailRenderer         // registered by a parser plugin as a service; one that asks for ParserHost runs there
{
    ThumbnailRendererDescriptor Descriptor { get; }   // id, formats, IsolationMode
    Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken ct);    // first page or slide, or the image made small; null for nothing to show
}

public interface IChunker
{
    ChunkerDescriptor Descriptor { get; }     // id, options schema, accepted block kinds
    IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken ct);
}

public interface IChunkEnricher
{
    EnricherDescriptor Descriptor { get; }    // id, produces fields, requires model capability, whole document or batches
    Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken ct);
}

public interface IKnowledgeCompiler
{
    CompilerDescriptor Descriptor { get; }    // artifact kind, scope (Document | Dataset), options schema
    Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken ct);
}

public interface ITextAnalyzer
{
    AnalyzerDescriptor Descriptor { get; }    // id, languages
    IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode);   // Index | Query | Fine
    ITextAnalyzer ForLanguage(string? language) => this;   // an analyser of several languages bound to one; "auto" detects per text
}
```

`ParsedDocument` is the canonical structured model every parser returns: document metadata, an ordered list of typed blocks (`Heading`, `Paragraph`, `ListItem`, `Table`, `Figure`, `Formula`, `Code`, `HeaderFooter`, `MediaSegment`, `Record`), each with reading order and optional `Position` (page index, bounding box), an optional outline, and references to extracted images in the blob store. It is defined in document 05, section 4.

`EnrichmentContext` and `CompilationContext` hand the plugin scoped services — resolved models, a chunk reader, an artifact writer, a content-hash cache and a progress sink — so plugins never touch stores directly. An enrichment context also names the document (its file name and when its generation began) and takes the enricher's warnings, which the stage hands on with the run; an enricher whose descriptor says `WholeDocument` is given every chunk of the document at once and batches its own model calls.

### 7.5 Retrieval

```csharp
namespace PrismRag.Abstractions.Retrieval;

public interface IRetrievalStep            // middleware in the retrieval pipeline
{
    string Id { get; }
    int Order { get; }                     // built-in steps occupy documented order slots
    Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken ct);
}

public interface IFusionStrategy
{
    string Id { get; }                     // "weighted-sum", "rrf"
    IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec);
}

public interface IWebSearchProvider
{
    WebSearchDescriptor Descriptor { get; }
    Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken ct);
}
```

### 7.6 Connectors and channels

```csharp
namespace PrismRag.Abstractions.Connectors;

public interface IDataSourceConnector
{
    ConnectorDescriptor Descriptor { get; }                    // id, config schema, auth methods, capabilities
    Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken ct);
    IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken ct);       // one sync window; each batch carries items + a resumable checkpoint
    IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken ct);   // slim full listing for prune
    Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken ct);       // lazy body download
}

public interface IOAuthConnector                               // optional
{
    OAuthDescriptor OAuth { get; }                             // authorize/token endpoints, scopes
    Task<ConnectorCredential> ExchangeAsync(OAuthCallback callback, CancellationToken ct);
    Task<ConnectorCredential> RefreshAsync(ConnectorCredential credential, CancellationToken ct);
}

namespace PrismRag.Abstractions.Channels;

public interface IChatChannel
{
    ChannelDescriptor Descriptor { get; }                      // id, config schema, transport (Webhook | LongLived), formatting limits
    Task<ValidationOutcome> ValidateAsync(ChannelConfig config, CancellationToken ct);
    Task<IAsyncDisposable> ConnectAsync(ChannelConfig config, IChannelInbox inbox, CancellationToken ct);    // long-lived transports
    Task<WebhookReply> HandleWebhookAsync(ChannelConfig config, InboundHttpRequest request, IChannelInbox inbox, CancellationToken ct);
    Task SendAsync(ChannelConfig config, OutboundMessage message, CancellationToken ct);
}

public interface IChannelConnection : IAsyncDisposable    // optional: what ConnectAsync may return, so that the runtime reconnects a dropped connection (WP-8.6)
{
    Task Completion { get; }                               // completes when closed; faulted with the reason when the platform dropped it
}
```

A channel's secrets are the fields of its schema whose format is `secret`. The Channels module takes them out of the settings it stores and shows, and keeps them together in the secret store as one JSON object by name, merging a change into what was kept; `ChannelConfig.Credential` refers to it (WP-8.7). A channel with a single secret may take it as one value instead. The first-party adapters (Teams, Slack with the Events API or Socket Mode, Discord, Telegram by webhook or long polling, WhatsApp) call their platforms over the guarded HTTP client and open their WebSockets through its handler, with no platform SDK.

### 7.7 Agents, tools and sandbox

```csharp
namespace PrismRag.Abstractions.Agents;      // references Microsoft.Agents.AI.Abstractions and Microsoft.Agents.AI.Workflows

public interface IAgentToolProvider
{
    IReadOnlyList<ToolDescriptor> Describe();    // name, description, parameter schema, credential kinds, HasSideEffects, RequiresApprovalByDefault
    ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct);
}

public interface IToolCredentialTester            // optional, one per credential kind: POST /tool-credentials/{id}:test runs it with the stored value (WP-8.10)
{
    string Kind { get; }                          // such as database
    Task<ToolCredentialTestResult> TestAsync(string value, CancellationToken ct);   // succeeded, and a message that never repeats the value
}

public interface IWorkflowNodeFactory
{
    NodeDescriptor Descriptor { get; }           // type id, category (Agent | Ingestion | Shared), config schema, input/output ports (ConfiguredOutputs: ports a config array names), UI hints; a type has one factory, or one for agent canvases and one for pipelines
    ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph);
    ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);
}

public interface IWorkflowHost                    // infrastructure port: executes runs and keeps them durable (ADR-028; document 04, section 6.7)
{
    WorkflowHostDescriptor Descriptor { get; }    // id, capabilities
    Task StartAsync(HostStartRequest request, CancellationToken ct);            // the caller chooses the run id; a second start with the same id is ignored
    Task ReplyAsync(RunId run, WorkspaceId workspace, HostReply reply, CancellationToken ct);          // answers a pending request; idempotent on the request id; the run continues on any replica
    Task CancelAsync(RunId run, WorkspaceId workspace, CancellationToken ct);
    Task ExpireAsync(RunId run, WorkspaceId workspace, CancellationToken ct);                         // ends a suspended run past its suspension limit with run.expired; any other run is left as it is (WP-6.2)
    IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, WorkspaceId workspace, long afterSequence, CancellationToken ct);   // stored events after the sequence, then live ones, until the run rests
    Task<HostRunState?> GetStateAsync(RunId run, WorkspaceId workspace, CancellationToken ct);         // status, last sequence, pending requests; null for an unknown run
    Task<HealthReport> CheckHealthAsync(CancellationToken ct);
}

public sealed record HostStartRequest(RunId Run, WorkspaceId Workspace, WorkflowRef Workflow, JsonElement Input, HostStartMode Mode);   // Interactive: begin at once in this process. Detached: any replica with the runs role
public sealed record WorkflowRef(string DefinitionId, string VersionHash, RunKind Kind);     // what a host stores of a workflow; never the graph
public sealed record HostReply(string RequestId, JsonElement Payload);
public sealed record HostEvent(RunId Run, long Sequence, DateTimeOffset At, string Kind, string? ExecutorId, JsonElement Payload);     // serialisable; kinds in document 04, section 6.7
public sealed record HostRunState(RunId Run, WorkspaceId Workspace, HostRunStatus Status, long LastSequence, IReadOnlyList<HostPendingRequest> Pending);   // statuses: Pending, Running, Suspended, Completed, Failed, Cancelled, Expired
public enum RunKind { Agent, Pipeline, Compile, IterationChild }   // the kind column of runs
public static class HostEventSerializer { /* Serialize and Deserialize, through a source-generated context */ }
public static class HostEventMapping { /* Map(WorkflowEvent) -> HostEventData(Kind, ExecutorId, Payload): the same for every host; a custom event keeps every public property, a failure its kind and message */ }

[Flags] public enum WorkflowHostCapabilities { None = 0, ApprovalPolicies = 1, ExternalOperations = 2, Rerun = 4 }

public interface IWorkflowSource                  // implemented by PrismRag.AI, called by a host: rebuilds the graph for a start, a resume or a recovery
{ ValueTask<Workflow> BuildAsync(WorkflowRef reference, RunId run, WorkspaceId workspace, CancellationToken ct); }   // built for that one run (WP-6.1)

public interface IHostRunObserver                 // implemented by PrismRag.AI, called by a host at least once whenever a run comes to rest, unless the run has left that rest before it is told
{ ValueTask OnRestingAsync(HostRunState state, CancellationToken ct); }

public interface IContextProviderFactory         // contributes AIContextProvider instances to agents
{
    string Id { get; }
    AIContextProvider Create(ContextProviderActivationContext context);
}

namespace PrismRag.Abstractions.Sandbox;

public interface ICodeSandbox
{
    SandboxDescriptor Descriptor { get; }        // languages, limits, capabilities, settings schema
    Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken ct);   // code, language, inputs, files, limits, settings → stdout, stderr, result, files, exit status
    Task<HealthReport> CheckHealthAsync(CancellationToken ct);
}

public interface ISandboxAccess                  // the operator's selection, its settings applied (WP-6.10)
{
    Task<ICodeSandbox?> GetAsync(CancellationToken ct);   // null: no sandbox, code cannot run (FR-TOOL-022)
}
```

Tools are `Microsoft.Extensions.AI` `AITool` instances (normally `AIFunction`), so anything the ecosystem produces — including MCP tools from the official client — plugs in unchanged.

Every method but `StartAsync` names the run's workspace as well as its id, as the other ports name the workspace of what they touch: a run of another workspace is, to the host, a run that does not exist, so it cannot be observed, answered or cancelled from there. A workflow host never sees a canvas, a module or a model. It is given a reference to a workflow and asks `IWorkflowSource` for the graph whenever it needs one, naming the run the graph is for, which is what lets a run resume in another process; the graph's nodes keep large values and start child runs under that run, and the run's environment values are resolved into it in memory. It stores events in a serialisable form of its own; the public run events are projected from them by `PrismRag.AI`. It takes its checkpoint store from the container (`ICheckpointStore<JsonElement>`, which `PrismRag.AI` registers), so checkpoints have one format and one home under every host. The capabilities say what a host offers beyond the contract: approval policies set outside the workflow, an operations interface of its own, and reruns. Nothing in the platform depends on them.

### 7.8 Security and operations

```csharp
namespace PrismRag.Abstractions.Security;

public interface ISecretStore
{
    Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken ct);
    Task<string> RevealAsync(SecretRef reference, CancellationToken ct);      // audited
    Task DeleteAsync(SecretRef reference, CancellationToken ct);
    Task RotateKeysAsync(CancellationToken ct);
}

public interface IContentScanner            // catalogue port ContentScanner: every one enabled scans each upload (FR-FILE-008)
{ Task<ScanVerdict> ScanAsync(Stream content, ScanContext context, CancellationToken ct); }

public interface IRedactor                  // optional redaction before model calls and logging
{ string Redact(string text, RedactionContext context); }

namespace PrismRag.Abstractions.Operations;

public interface IUsageSink
{ Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken ct); }
```

A plugin implements the content scanner by registering `IContentScanner` in its builder's services and declaring the
port `ContentScanner`; the host records the registration as it does the agent ports. The Knowledge module's
`ContentScanning` calls every registered scanner between storing an upload under a temporary key and keeping it, and
quarantines what one flags (WP-9.10). The reference redactor, `PatternRedactor`, is part of the platform
(`PrismRag:Redaction`), not a plugin; a plugin may register another `IRedactor`, and the last registered serves.

A **protocol adapter** (catalogue port `ProtocolAdapter`, WP-10.6) is an optional surface of the API host that exposes
published agents through another protocol: Agent-to-Agent, AG-UI, or the declarative-workflow conversion. It registers an
`IEndpointModule` (`PrismRag.Infrastructure.Api`) in its builder's services; the host records it under the port and maps
its routes with the modules' own. An adapter on a preview package is loaded dynamically, since no host may resolve one
(`build/PreviewAdapters.txt`).

Authentication providers use the standard ASP.NET Core authentication handler model and need no Prism-RAG-specific port.

## 8. Discovery and loading

| Mode | How | When to use |
|---|---|---|
| **Compiled-in** (default) | Hosts reference plugin projects or packages listed in `build/Plugins.props`. An assembly-level `[assembly: PrismRagPlugin(typeof(MyPlugin))]` attribute lets the loader find the entry point without reflection over all types. | First-party and vetted plugins; trimming- and AOT-friendly |
| **Dynamic** (opt-in) | At start-up the loader scans `DynamicDirectory/<plugin-id>/` for a `plugin.json` and assemblies, verifies the entry assembly's SHA-256 against the allow-list, and loads it into its own `AssemblyLoadContext` that shares the contract assemblies with the host. | Operators adding a plugin without rebuilding |
| **Out-of-process** | No plugin code: MCP servers (tools), OpenAI-compatible endpoints (models), the remote parser protocol, the remote sandbox protocol, webhooks. | Untrusted or non-.NET extensions |

**How a host finds its compiled-in plugins.** The build writes the name of every plugin assembly in `build/Plugins.props` into the metadata of the host assembly (`AssemblyMetadata("PrismRag.Plugin", "<assembly name>")`). `PluginCatalog.FromHost` loads those assemblies and reads their `PrismRagPlugin` attributes. A plugin is therefore found although no code of the host mentions a type of it, without a scan of the output folder, and in a single-file deployment too.

**What a dynamic plugin folder holds.** `DynamicDirectory/<plugin-id>/plugin.json` is `{"id":"<plugin-id>","assembly":"<file name>"}`. The loader reads the entry assembly into memory, hashes those bytes and loads those same bytes, so the file cannot be swapped between the check and the load. The folder name, the id in `plugin.json` and the id in the manifest must agree. An assembly the host already has is taken from the host, which is what makes the contract types the same types on both sides; the plugin's own libraries are loaded from its folder, also from memory, so its files are never held open. A refusal reports the hash of the assembly, so that an operator who trusts the plugin knows what to put on the allow-list.

**Loader sequence**

1. Read `Load.Enabled`; resolve each id to a compiled-in or dynamic plugin. A plugin that is present but not listed is recorded as disabled.
2. Check contract version compatibility: same major version, plugin minor ≤ host minor (FR-EXT-007).
3. Check `RequiresPlugins`.
4. Bind and validate options.
5. Call `Register`, then check what it did: a registration for a port the manifest does not declare, a declared port for which nothing was registered, a provider key another plugin already holds, and a service of the host that was removed or replaced each stop the host with a message that names the plugin.
6. After the container is built, resolve each selected infrastructure provider once to surface construction errors, then run health checks. An unhealthy plugin that serves a selected infrastructure port stops the host; any other unhealthy or degraded plugin is recorded and logged.
7. Record manifests, status and health in the plugin registry.

**Trust model.** In-process plugins run with the full trust of the host; .NET offers no in-process sandbox. Dynamic loading is therefore off by default and allow-listed (NFR-SEC-014). Anything untrusted must use an out-of-process extension point.

## 9. Isolation tiers

| Tier | Runs in | Used for | Failure containment |
|---|---|---|---|
| **In-process** | Host process | Pure managed plugins | Exceptions mapped to `PortException`; resilience pipeline; health check |
| **Parser host** | Supervised child process pool per worker | Parsers and layout analysers with native dependencies, or any parser marked `IsolationMode.ParserHost` | Crash, hang or memory limit fails one document; the pool restarts the process |
| **Sandbox** | Container or remote executor | User and model-written code | No host filesystem, network or secrets |
| **Remote service** | Another machine | Remote parsers, MCP servers, model endpoints | Timeouts, circuit breakers, SSRF guard |

The parser host protocol (length-prefixed JSON messages over standard streams; file content passed by blob handle or temporary path) is specified in document 05, section 5.

## 10. Conformance kits

Each port has an abstract xUnit suite in `PrismRag.Conformance`. A plugin's test project derives one class per port and supplies a fixture; passing the kit is a merge requirement.

```csharp
// In the plugin's test project
public sealed class PostgresSearchIndexConformance(PostgresFixture fx)
    : SearchIndexConformanceTests<PostgresFixture>(fx), IClassFixture<PostgresFixture>;
```

| Kit | Port | What it proves (selection) |
|---|---|---|
| `TCK-SEARCH` | `ISearchIndexProvider`, `ISearchIndex` | Scope enforcement (a record is never returned outside its workspace); upsert idempotency; filter semantics for every operator, and on the document id as the platform writes it (scan, search, facet, delete); the document access filter of `acl_principals` (open records, the caller's principals, unrestricted datasets; patched in place where `PartialUpdate` is declared; WP-10.2); lexical ranking fixtures; dense ranking fixtures; fusion equivalence with and without server-side fusion; rank features; generation visibility; pagination stability; a collection never ensured refused with `CollectionNotFoundException`; regex; ordered scan; unicode and CJK round-trip; 10,000-record bulk behaviour |
| `TCK-BLOB` | `IBlobStore` | Streamed put/get of a 256 MiB object with bounded memory; ranged reads; overwrite rules; listing by prefix; copy; delete idempotency; key escaping |
| `TCK-QUEUE` | `IJobQueue` | At-least-once delivery; lease expiry and redelivery; renew; delayed delivery; dedup key; dead-letter after max attempts; fair-share ordering; concurrent consumers never double-lease; release without counting the attempt (with `UncountedRelease`) |
| `TCK-LEASE` | `ILeaseProvider` | Mutual exclusion under contention; expiry; fencing token monotonicity |
| `TCK-BUS` | `IEventBus` | Fan-out to subscriptions; redelivery on handler failure; ordering not assumed |
| `TCK-SECRET` | `ISecretStore` | Round-trip; ciphertext differs from plaintext; rotation keeps old secrets readable |
| `TCK-MODEL-CHAT` | `IChatModelFactory` | Non-streaming and streaming responses; cancellation; tool-call round trip; structured output; usage reporting; error mapping for 401, 429 and 5xx — against a scripted HTTP fake, plus an opt-in live tier |
| `TCK-MODEL-EMBED` | `IEmbeddingModelFactory` | Batch order preserved; dimensions as declared; over-length input behaviour; usage reporting |
| `TCK-MODEL-RERANK` | `IRerankModelFactory` | One score per document by its index, the query and documents sent in order; scores independent of the order the provider lists them in; raw scores normalised to 0–1 keeping their order; no documents → no scores and no request; error mapping for 429 (with `Retry-After`), 5xx and 4xx — against a scripted HTTP fake, once per dialect |
| `TCK-PARSER` | `IDocumentParser` | Golden `ParsedDocument` per fixture file; reading order monotonic; positions inside page bounds; progress reported; cancellation honoured; malformed input yields `PermanentPortException`, never a crash |
| `TCK-CHUNKER` | `IChunker` | Token budget respected except for indivisible blocks; no content lost or duplicated beyond overlap (a heading path a chunker prefixes, and child chunks, which repeat their parent, are not counted twice); deterministic ids; positions preserved |
| `TCK-CONNECTOR` | `IDataSourceConnector` | Full load; incremental window returns only changes; resume from every checkpoint; snapshot completeness; throttling surfaced as `ThrottledPortException`; permissions in the forms of `SourcePrincipals`, and only from a connector that declares them (WP-10.2) — against the kit's in-memory fake source protocol or recorded HTTP |
| `TCK-CHANNEL` | `IChatChannel` | Signature verification; inbound mapping to the common message; outbound splitting at platform limits; retry on rate limit |
| `TCK-SANDBOX` | `ICodeSandbox` | Result and output capture; time, memory and output limits enforced; network and filesystem denied; file in/out |
| `TCK-TOOL` | `IAgentToolProvider` | Schema validity; argument validation; SSRF guard on outbound calls; credential never appears in results |
| `TCK-NODE` | `IWorkflowNodeFactory` | Config schema validity; validation messages; executor handles its declared message types; checkpoint round-trip of node state |
| `TCK-WORKFLOWHOST` | `IWorkflowHost` | Events in order with gap-free sequences, stored before they are delivered; an observer that joins late replays, then follows, on another replica too; a request suspends the run and no process holds it; a reply resumes it on another replica and a second reply is ignored; cancel while running and while suspended; a run whose replica died is taken over from its last checkpoint without repeating finished supersteps; two replicas never execute one run; a second start with the same run id is ignored; a detached start is picked up by a replica with the runs role; `IHostRunObserver` is called for every resting state; a run of one workspace cannot be observed, answered or cancelled from another — on the kit's own workflows (linear, branch, fan-out, request port, failing executor, slow executor) |
| `TCK-WEBSEARCH` | `IWebSearchProvider` | Result shape; empty results; error mapping |
| `TCK-ANALYZER` | `ITextAnalyzer` | Tokenisation fixtures per language; offsets; idempotence |

## 11. Provider matrix

| Port | Default (in every build) | First-party alternatives | Release |
|---|---|---|---|
| Relational database | PostgreSQL | MySQL (tier 2; the migrator in R5, the hosts later); SQL Server not offered (licence of its driver's native library) | R1 / R5 |
| Search index | `search.postgres` | `search.qdrant`, `search.elasticsearch`, `search.opensearch`, `search.azure-ai-search`, `search.vectordata` (generic bridge), `search.memory` (tests) | R1 / R2–R5 |
| Blob store | `storage.filesystem` | `storage.s3`, `storage.azure-blob`, `storage.gcs`, `storage.memory` (tests) | R1 / R3 |
| Job queue, event bus | `queue.postgres` | `queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus` (each keeping the jobs' rows in `queue.postgres`), `queue.memory` (tests) | R1 / R3 |
| Leases, cache | `queue.postgres` (leases), in-process caches | `cache.redis` (the `Cache` port and leases) | R1 / R3 |
| Secret store | `secrets.dataprotection` | `secrets.azure-key-vault`, `secrets.vault`, `secrets.aws` | R1 / R5 |
| Chat and embedding models | `models.openai`, `models.openai-compatible`, `models.ollama` | `models.azure-openai`, `models.anthropic`, `models.google`, `models.bedrock` | R1 / R2–R3 |
| Rerank | — | `models.rerank-http` (Cohere/Jina/Voyage-style, text-embeddings-inference) | R2 |
| Speech, OCR | — | `models.openai` (speech), `models.azure-speech`, `parsing.document-intelligence` | R2–R4 |
| Parsers | `parsing.text`, `parsing.web`, `parsing.office`, `parsing.pdf` (plain text mode) | `parsing.pdf` layout mode with `layout.onnx`, `parsing.email`, `parsing.media`, `parsing.vision`, `parsing.document-intelligence`, `parsing.docling`, `parsing.mineru`, `parsing.markitdown` | R1 / R2 |
| Chunkers | `chunking.builtin` (token, one) | Title, Q&A, table, manual, paper, book, laws, presentation, picture, audio, email (same plugin) | R1 / R2 |
| Enrichers | — | `enrichment.builtin` (keywords, questions, tags, summary, metadata) | R2 |
| Knowledge compilers | — | `compilation.builtin` (tree, page index, mind map, graph, timeline, wiki, skills) | R4 |
| Text analysers | `analysis.standard` (Unicode segmentation, stemming, stop words) | `analysis.cjk` (dictionary segmentation of Chinese with traditional-to-simplified folding; overlapping character pairs for Japanese and Korean) | R1 / R2 |
| Fusion | `weighted-sum`, `rrf` | — | R1 / R2 |
| Web search | — | Two providers at R3, one key-less | R3 |
| Tools | `tools.retrieval` | `tools.web`, `tools.http`, `tools.sql`, `tools.code`, `tools.scholar`, `tools.email`, `tools.mcp` | R3 |
| Workflow nodes | — | `nodes.builtin` | R3 |
| Sandbox | `none` | `sandbox.container`, `sandbox.remote`, hosted services | R3 |
| Content scanners | — | `scanning.clamd` (our own client of the clamd protocol, for a scanning daemon the operator runs; no daemon code shipped) | R3 |
| Workflow host | `workflowhost.inprocess` | `workflowhost.prismworkflow` (Prism Workflow 1.1.1, with its seven stores on PostgreSQL; ADR-028), `workflowhost.memory` (tests) | R1 / R4 |
| Connectors | — | Tiers in FR-CON-010 | R4–R5 |
| Channels | — | Teams, Slack, Discord, Telegram, WhatsApp; others optional | R4–R5 |

## 12. Contract versioning

- `PrismRag.Abstractions` follows semantic versioning. Additive members on interfaces are introduced as **new interfaces** (for example `ISearchIndexV2 : ISearchIndex`) or default interface members, so existing plugins keep compiling and loading.
- Public API baselines (shipped/unshipped files) are checked in; an unintended change fails the build (NFR-MNT-008).
- The host supports the current major version and announces deprecations one minor version ahead.
- Conformance kits are versioned with the contracts; a plugin states the kit version it passes in its package metadata.

## 13. Worked examples

### 13.1 Moving the search store from PostgreSQL to Qdrant

1. Add `search.qdrant` to `Load.Enabled`; configure its endpoint (`PrismRag:Plugins:Catalogue:search.qdrant:Endpoint`, the gRPC port, and `ApiKey` if Qdrant asks for one). The PostgreSQL store stays enabled and selected.
2. Run `prismrag admin search migrate --target qdrant --wait`. A platform administrator's request starts an operation, which a job of the ingestion queue runs: it creates the collections of every dataset's width from the same `CollectionSpec`s, then streams each dataset's records from the current store with `ScanAsync` (every field, the vectors, the records switched off) and writes them with `UpsertAsync`. Vectors are copied, not recomputed. The cursor (`search_migrations`) lists the datasets copied: a migration that stopped carries on with the next one, and one that finished copies them all again.
3. Run `prismrag admin search verify --target qdrant --wait`: each dataset's count of records in both stores, and samples of it read back from Qdrant by id with the same text, generation and direction of vector. It exits with 1 when a dataset differs. Records are compared rather than rankings, so that two approximate indexes do not disagree about near ties, and because searching is the retrieval module's alone.
4. Set `SearchIndex:Provider` to `qdrant` and roll the hosts. No application code changes; the same end-to-end suite passes on both stores (FR-EXT-008).

The blob store moves the same way (WP-9.6): enable the target's plugin with its settings, run `prismrag admin storage migrate --target s3 --wait` (optionally `--workspace <id>`), which copies every blob under `BlobPrefix.Roots` with its media type, reads each copy back and compares its SHA-256, and, started again, skips what the target holds already; then set `BlobStore:Provider` and roll the hosts.

If the store was lost, `prismrag admin search rebuild [--dataset id] --wait` builds the index again: it starts an ingestion run with the trigger `rebuild` for every document with an active generation, which reads the parse and chunk results its stage results kept and the vectors of the embedding cache, so no model is called for an unchanged chunk, and applies the document's manual chunk changes again. Before it starts the runs of a dataset it removes the records that search must not show and no run would replace: every record of a document that no longer exists, and, of a document without a run that has not ended, the records of each generation other than its active one (the result counts them as `removed`). A delete that matched nothing leaves such records; the Qdrant store before WP-9.9 matched no document id written as the platform writes it, so a deployment whose Qdrant collections were written by such a build runs a rebuild once (D-R1-06). `prismrag dataset reembed <dataset> --model <model> --wait` embeds every chunk of a dataset again with another model (FR-DS-004): search reads the old vectors until the dataset switches, and the switch is one transaction. A model of another width writes the collection of that width, so each document keeps its generation and only its vectors move; a model of the same width builds a generation of each document beside the active one, which the switch makes active with the model. Meanwhile the dataset's documents are not parsed, and a re-embedding that failed is carried on by asking again with the same model.

### 13.2 Adding a model vendor that speaks the OpenAI protocol

No code. A workspace admin adds an instance of `models.openai-compatible` with the vendor's base URL and key, checks the connection, and enables the listed models or adds them by name with their capabilities.

### 13.3 Writing a connector

1. `dotnet new prismrag-plugin --kind connector --name Acme.PrismRag.Connectors.Tickets`.
2. Implement `IDataSourceConnector` (and `IOAuthConnector` if needed); describe configuration in the descriptor's JSON schema, which the UI renders as a form.
3. Derive `ConnectorConformanceTests`, pointing its fixture at a WireMock recording of the vendor API.
4. Ship as a NuGet package referenced from `build/Plugins.props`, or drop into the dynamic directory with its hash on the allow-list.

### 13.4 Adding a canvas node

Implement `IWorkflowNodeFactory`: return a `NodeDescriptor` (type id `acme.sentiment`, config schema, one input port, two output ports), validate configuration, and return an `ExecutorBinding` for an `Executor` subclass. The node appears in the palette from the catalogue endpoint, with its form generated from the schema.
