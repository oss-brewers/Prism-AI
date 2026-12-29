# Port reference

**Level:** Intermediate → Advanced · **Status:** Available now — contract version 2.2; every port listed here has at least one first-party provider, save `UsageSink`, `RetrievalStep` and `FusionStrategy`, which the built-in pipeline serves itself

## In short

This page lists every port of Prism-RAG: its id, its interface, what it is for, its main members, the capabilities it can declare, the conformance kit that proves an implementation, the first-party providers, and the `IPluginBuilder` method a plugin registers it with. The members are taken from the compiled contracts in [`src/BuildingBlocks/PrismRag.Abstractions`](../../src/BuildingBlocks/PrismRag.Abstractions); where this page and the code differ, the code is what exists.

## How to read this page

- **Port id** is the `PortId` value a manifest lists in `Implements` and, for an infrastructure port, the name in the setting `Prism:Rag:Plugins:<Port>:Provider`.
- **Key** is the provider key an infrastructure provider is registered under; configuration selects one key per port.
- **Plugin id** is what `Prism:Rag:Plugins:Load:Enabled` lists. Every first-party plugin named here is compiled into the hosts through [`build/Plugins.props`](../../build/Plugins.props), except `parsing.markitdown`, which rests on a preview library and is added as a dynamic plugin.
- `testing.memory` (in `tests/PrismRag.Testing`) serves every infrastructure port under the key `memory`, for tests and development only.

Models are not a port of Prism-RAG. Every chat, embedding and rerank model is obtained from Prism Gateway through `IModelResolver`; see [Models through Prism Gateway](../guide/models-through-prism-gateway.md).

## Summary table

| Port id | Kind | Interface | Register with | Kit | First-party providers |
|---|---|---|---|---|---|
| `SearchIndex` | Infrastructure, required | `ISearchIndexProvider` | `AddSearchIndexProvider<T>(key)` | `TCK-SEARCH` | `postgres` (default), `qdrant`, `elasticsearch`, `opensearch`, `azure-ai-search`, `vectordata` |
| `BlobStore` | Infrastructure, required | `IBlobStore` | `AddBlobStore<T>(key)` | `TCK-BLOB` | `filesystem` (default), `s3`, `azure-blob`, `gcs` |
| `JobQueue` | Infrastructure, required | `IJobQueue` | `AddJobQueue<T>(key)` | `TCK-QUEUE` | `postgres` (default), `nats`, `rabbitmq`, `azure-service-bus` |
| `EventBus` | Infrastructure, required | `IEventBus` | `AddEventBus<T>(key)` | `TCK-BUS` | `postgres` (default), `nats`, `rabbitmq`, `azure-service-bus` |
| `Leases` | Infrastructure, required | `ILeaseProvider` | `AddLeaseProvider<T>(key)` | `TCK-LEASE` | `postgres` (default), `redis` |
| `SecretStore` | Infrastructure, required | `ISecretStore` | `AddSecretStore<T>(key)` | `TCK-SECRET` | `dataprotection` (default), `vault`, `azure-key-vault`, `aws` |
| `UsageSink` | Infrastructure, optional | `IUsageSink` | `AddUsageSink<T>(key)` | — | None. Model usage and cost are kept in Prism Gateway's ledger |
| `Cache` | Infrastructure, optional | `IDistributedCache` | `AddProvider<IDistributedCache, T>(PortId.Cache, key)` | — | `redis`; `memory`, the default, means none |
| `DocumentParser` | Catalogue | `IDocumentParser` | `AddDocumentParser<T>()` | `TCK-PARSER` | `parsing.text`, `parsing.web`, `parsing.office`, `parsing.pdf`, `parsing.email`, `parsing.media`, `parsing.vision`, `parsing.document-intelligence`, `parsing.docling`, `parsing.markitdown` |
| `LayoutAnalyzer` | Catalogue | `ILayoutAnalyzer` | `AddLayoutAnalyzer<T>()` | — | `layout.onnx` |
| `Chunker` | Catalogue | `IChunker` | `AddChunker<T>()` | `TCK-CHUNKER` | `chunking.builtin` |
| `Enricher` | Catalogue | `IChunkEnricher` | `AddEnricher<T>()` | — | `enrichment.builtin` |
| `KnowledgeCompiler` | Catalogue | `IKnowledgeCompiler` | `AddKnowledgeCompiler<T>()` | `TCK-COMPILER` | `compilation.builtin` |
| `KnowledgeFunction` | Catalogue | `IKnowledgeFunction` | `AddKnowledgeFunction<T>()` | `TCK-FUNCTION` | `functions.builtin` |
| `RetrievalStrategy` | Catalogue | `IRetrievalStrategy` | `AddRetrievalStrategy<T>()` | `TCK-STRATEGY` | `strategies.builtin`; `hybrid` and `sql` are built into the Retrieval module |
| `Connector` | Catalogue | `IDataSourceConnector` (+ `IOAuthConnector`) | `AddConnector<T>()` | `TCK-CONNECTOR` | The `connector.*` plugins of three projects |
| `WebSearch` | Catalogue | `IWebSearchProvider` | `AddWebSearch<T>()` | — | `websearch.searxng`, `websearch.brave` |
| `TextAnalyzer` | Catalogue | `ITextAnalyzer` | `AddTextAnalyzer<T>()` | `TCK-ANALYZER` | `analysis.standard` (every language), `analysis.cjk` |
| `RetrievalStep` | Catalogue | `IRetrievalStep` | `AddRetrievalStep<T>()` | — | The pipeline's own steps |
| `FusionStrategy` | Catalogue | `IFusionStrategy` | `AddFusionStrategy<T>()` | Reference computations of `TCK-SEARCH` | The pipeline's `weighted-sum` and `rrf` |
| `ContentScanner` | Catalogue | `IContentScanner` | `Services.AddSingleton<IContentScanner, T>()` | — | `scanning.clamd` |
| `GatewayProvider` | Catalogue | Prism Gateway's `IModelProvider` | `Services.TryAddEnumerable(...)` | Prism Gateway's | `rerank.http` |

## Infrastructure ports

An infrastructure provider is registered under a **provider key** (`AddXxx<T>(string key)`), and `Prism:Rag:Plugins:<Port>:Provider` selects one key. The key `none` is reserved. For the six required ports the selected provider is also registered as a plain singleton, so modules take `IBlobStore` (and so on) directly; `ISecretStore` is wrapped so that every revealed value is masked in logs from then on. A provider's options are read from `Prism:Rag:Plugins:<Port>:Options` ([Configuration and loading](configuration-and-loading.md#a-plugins-own-settings)); [Configuration options](../reference/options.md) lists every key.

### SearchIndex — `ISearchIndexProvider`, `ISearchIndex`

**Namespace:** `PrismRag.Abstractions.Search` · **For:** the index of every searchable record: chunks, and the compiled records (summaries, claims, entities, communities, wiki pages) and memory items, in collections by embedding dimension. See [Retrieval and search](../guide/retrieval-and-search.md).

| Member | Purpose |
|---|---|
| `string Key { get; }`, `SearchCapabilities Capabilities { get; }` | The provider's key; what the store does itself |
| `EnsureCollectionAsync(CollectionSpec, …)`, `DropCollectionAsync(CollectionName, …)` | Creates a collection or adds fields, idempotent and additive; removes one |
| `GetIndex(CollectionName)`, `GetStatsAsync(CollectionName, …)` | The index of one collection; counts and sizes |
| `ISearchIndex.UpsertAsync(IReadOnlyList<IndexRecord>, …)` | Writes records |
| `ISearchIndex.DeleteAsync(IndexScope, Filter, …)`, `PatchAsync(IndexScope, Filter, RecordPatch, …)` | Removes or patches what a filter selects within a scope |
| `ISearchIndex.GetAsync(IndexScope, string recordId, FieldSelection, …)` | One record |
| `ISearchIndex.SearchAsync(SearchRequest, …)` | Lexical, dense, sparse and regex legs, fusion, filter, rank features, paging, highlighting |
| `ISearchIndex.ScanAsync(ScanRequest, …)`, `FacetAsync(FacetRequest, …)` | Iteration and counts by value |

Every request takes an `IndexScope` (the tenant plus datasets) as a constructor argument, so a query without a tenant cannot be expressed. A `Filter` is a portable tree (`AndFilter`, `OrFilter`, `NotFilter`, `EqualsFilter`, `InFilter`, `RangeFilter`, `ContainsFilter`, `StartsWithFilter`, `EndsWithFilter`, `ExistsFilter`) that a plugin translates with `IFilterVisitor<TResult>`; `FilterSerializer` gives the JSON form. The record's fields, among them the access principals (`acl_principals`) that every search filters on, are declared by `ChunkCollection.Spec` in `SearchSchema.cs`.

**Capabilities:** `Lexical`, `Dense`, `Sparse`, `ServerSideFusion`, `RankFeatures`, `Regex`, `FilterPushdown`, `Highlight`, `Facets`, `OrderedScan`, `PartialUpdate`, `ServerSideAnalysis`, `MultiVector`. Where a store lacks server-side fusion, the pipeline runs the lexical and dense legs and fuses them itself. A store without `Lexical` does not serve the keyword search tool. **Kit:** `TCK-SEARCH`. **Errors:** a collection the store does not hold is a `CollectionNotFoundException`.

| Plugin | Key | Notes |
|---|---|---|
| `search.postgres` | `postgres` | The default: `pgvector` and full text in the database, with row-level security. Options include `ConnectionString`, `ApplicationRole` (`prism_rag_app`), `Partitions`, the HNSW parameters and `StatementTimeout` |
| `search.qdrant` | `qdrant` | Qdrant |
| `search.elasticsearch`, `search.opensearch` | `elasticsearch`, `opensearch` | Elasticsearch and OpenSearch |
| `search.azure-ai-search` | `azure-ai-search` | Azure AI Search |
| `search.vectordata` | `vectordata` | A bridge over `Microsoft.Extensions.VectorData` connectors |

`prism-rag admin search migrate`, `verify` and `rebuild` (and `POST /rag/v1/admin/search/…`) move an index to another store, compare it with the stage results, and rebuild it from them without parsing again.

### BlobStore — `IBlobStore`

**Namespace:** `PrismRag.Abstractions.Storage` · **For:** uploaded originals, parsed documents, stage results, page images, compiled artifacts, skill files and quarantined uploads.

| Member | Purpose |
|---|---|
| `BlobCapabilities Capabilities { get; }` | `SignedUrls`, `RangedReads`, `ServerSideCopy` |
| `PutAsync(BlobKey, Stream, BlobPutOptions?, …)` | Writes; `BlobPutOptions` has `ContentType`, `Overwrite` (default `true`) and `Metadata` |
| `OpenReadAsync(BlobKey, ByteRange?, …)` | Reads all or part; a missing blob is a `PermanentPortException` |
| `HeadAsync(BlobKey, …)` | Length, last modified, content type, entity tag, hash; null when missing |
| `DeleteAsync(BlobKey, …)` | Idempotent; says whether there was a blob |
| `ListAsync(BlobPrefix, …)`, `CopyAsync(BlobKey, BlobKey, …)` | Everything under a prefix; copy |
| `CreateReadUrlAsync(BlobKey, TimeSpan, …)` | A time-limited URL, or null without `SignedUrls` |

A `BlobKey` can only be built in the documented layout, under a tenant's prefix or the deployment's, through factories such as `BlobKey.ContentAddressed`, `StageResult`, `DocumentImage`, `Artifact`, `Quarantine`, `Temporary` and `ModelPack`; `BlobKey.Parse` applies the same rules. **Kit:** `TCK-BLOB`.

| Plugin | Key | Notes |
|---|---|---|
| `storage.filesystem` | `filesystem` | The default. Content, key, media type, length, SHA-256 and metadata in one file, replaced atomically. Options `Root` (required), `FsyncOnWrite` |
| `storage.s3` | `s3` | Amazon S3 or any S3-compatible server; pre-signed URLs |
| `storage.azure-blob` | `azure-blob` | Block blobs committed with their hash; account-key or user-delegation SAS |
| `storage.gcs` | `gcs` | Resumable uploads; V4 signed URLs when the credential can sign |

`prism-rag admin storage migrate --target <key>` copies every blob into another enabled store, each read back and verified by its SHA-256; started again, it skips what the target already holds.

### JobQueue — `IJobQueue`

**Namespace:** `PrismRag.Abstractions.Messaging` · **For:** background work on the queues `ingestion`, `memory`, `connectors` and `webhooks`. Delivery is at least once; the job *record* stays in the database and the queue carries an envelope with the tenant, a deduplication key and the trace context.

| Member | Purpose |
|---|---|
| `QueueCapabilities Capabilities { get; }` | `Priorities`, `DelayedDelivery`, `PushSignals`, `Deduplication`, `FairShare`, `UncountedRelease` |
| `EnqueueAsync(JobEnvelope, EnqueueOptions?, …)` | Enqueue with delay, priority, deduplication key |
| `LeaseAsync(LeaseRequest, …)` | `LeaseRequest(string Queue, int MaximumCount, TimeSpan VisibilityTimeout)` |
| `RenewAsync`, `CompleteAsync`, `AbandonAsync(token, delay, reason, …)`, `DeadLetterAsync(token, reason, …)` | The lease's life cycle by `LeaseToken` |
| `ReleaseAsync(LeaseToken, …)` | A default interface member: a stopping worker gives a job back; uncounted with `UncountedRelease` |
| `GetStatsAsync(string queue, …)`, `WaitForWorkAsync(string queue, …)` | Ready, leased, delayed, dead-lettered, oldest ready age; wake-up hints (the worker also polls) |

**Kit:** `TCK-QUEUE`.

| Plugin | Key | Notes |
|---|---|---|
| `queue.postgres` | `postgres` | One plugin for the queue, the event bus and the leases, with a lease reaper. Its tables are created by the migrator from `QueuePostgresSchema` |
| `queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus` | `nats`, `rabbitmq`, `azure-service-bus` | Each needs `queue.postgres` enabled: the jobs' rows stay in its tables, where they are leased, and the broker carries a wake-up signal to the workers (a worker still polls, so an outage delays work and loses none). The event bus is the broker's own |

### EventBus — `IEventBus`

**For:** integration events between modules and hosts, published through the outbox; the event relay of the API host feeds open event streams from it.

| Member | Purpose |
|---|---|
| `PublishAsync(IntegrationEvent, …)` | Publish |
| `Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)` | A durable, named subscription; handlers in several hosts share it; disposing ends it |

Payload types implement `IIntegrationEventPayload` with a `static abstract string EventType`. **Kit:** `TCK-BUS`. **Providers:** `queue.postgres`, `queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus`, under the keys above.

### Leases — `ILeaseProvider`

**For:** mutual exclusion across hosts: the compilation scheduler of a dataset and kind, the sync scheduler, the maintenance singletons.

| Member | Purpose |
|---|---|
| `TryAcquireAsync(string resource, TimeSpan ttl, …)` | Null when someone else holds it |
| `ILease.Resource`, `FencingToken` (grows with every grant), `IsHeld` | State |
| `ILease.RenewAsync(TimeSpan ttl, …)`, `ReleaseAsync(…)`, `DisposeAsync()` | Life cycle |

**Kit:** `TCK-LEASE`. **Providers:** `queue.postgres` (key `postgres`), `cache.redis` (key `redis`: a key set only when absent with the lease's time to live, a fencing counter beside it, renewal and release by the holder's token).

### SecretStore — `ISecretStore`

**Namespace:** `PrismRag.Abstractions.Security` · **For:** the credentials of connectors, web search and remote parsers. Callers keep a `SecretRef`, never the value. Model credentials are Prism Gateway's.

| Member | Purpose |
|---|---|
| `StoreAsync(SecretScope, string name, string value, …)` | `SecretScope.Platform`, or a tenant's scope (`SecretScope.ForWorkspace(tenant)`, a name kept from the platform) |
| `RevealAsync(SecretRef, …)`, `DeleteAsync(SecretRef, …)` | The value; delete |
| `RotateKeysAsync(…)` | A new key; old secrets stay readable |

**Kit:** `TCK-SECRET`.

| Plugin | Key | Notes |
|---|---|---|
| `secrets.dataprotection` | `dataprotection` | The default: Data Protection, its key ring in the database. In the `Production` environment it refuses to register without a key-encryption key (`KeyEncryption` `Key` or `Certificate`) |
| `secrets.vault`, `secrets.azure-key-vault`, `secrets.aws` | `vault`, `azure-key-vault`, `aws` | Envelope encryption: a data key per secret wrapped by the vault's key; `RotateKeysAsync` makes a new key version current and wraps every data key again |

### UsageSink — `IUsageSink` (optional)

`Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken)`. An export of usage records to another system. No first-party provider: model usage and cost are recorded by Prism Gateway, by tenant and feature. Code resolves it with `PortResolver<IUsageSink>.TryResolve`.

### Cache — `IDistributedCache` (optional)

**Namespace:** `Microsoft.Extensions.Caching.Distributed` · **For:** the second level of the hosts' caches, such as the query vectors of retrieval, so that a query embedded on one host is not embedded again on another. Without a provider, or with `memory`, each host keeps its caches in its own memory. The second level failing is a miss, never a failure. **Provider:** `cache.redis` (key `redis`; Redis or Valkey), which serves `Leases` as well.

## Catalogue ports

A catalogue implementation is registered with an `Add…<T>()` method and carries a descriptor with its identifier. Templates and requests name implementations by that identifier ([Templates and skills](../guide/templates-and-skills.md)); the catalogue routes under `/rag/v1/catalog/` list them with their option schemas, which template validation checks options against (`TPL-302`).

### DocumentParser — `IDocumentParser`

**Namespace:** `PrismRag.Abstractions.Documents` · `ParserDescriptor Descriptor`, `bool CanParse(SourceFileInfo, ParserOptions)`, `Task<ParsedDocument> ParseAsync(ParseRequest, IProgress<StageProgress>, CancellationToken)`. Turns a file into the canonical `ParsedDocument`: typed blocks in reading order, with positions where the format has them, which travel to the citations. A parser whose descriptor asks for `IsolationMode.ParserHost` runs in the supervised parser host. An ingestion template names a parser by id or `auto` under `stages.parse` ([Parsing and chunking](../guide/parsing-and-chunking.md)). **Kit:** `TCK-PARSER`.

| Plugin | Parses |
|---|---|
| `parsing.text` | Plain text, Markdown, CSV and similar |
| `parsing.web` | HTML and EPUB |
| `parsing.office` | Word, Excel, PowerPoint and the older Office formats |
| `parsing.pdf` | PDF, as text or with layout analysis |
| `parsing.email` | `.eml` and `.msg` |
| `parsing.media` | Images (text recognition) and audio (a transcript, from a speech-to-text model) |
| `parsing.vision` | PDF pages read by a vision model |
| `parsing.document-intelligence`, `parsing.docling` | Remote parsing services; read nothing until configured |
| `parsing.markitdown` | A reader on a preview library; a dynamic plugin |

### LayoutAnalyzer — `ILayoutAnalyzer`

`LayoutAnalyzerDescriptor Descriptor`, `Task<PageLayout> AnalyzeAsync(PageImage, LayoutOptions, CancellationToken)`. Finds the regions of a page image (text, titles, tables, figures) for the layout mode of the PDF parser. **Plugin:** `layout.onnx`, which runs ONNX models of a model pack (`prism-rag admin models install`) in the parser host.

### Chunker — `IChunker`

`ChunkerDescriptor Descriptor`, `IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument, ChunkerOptions, CancellationToken)`. **Kit:** `TCK-CHUNKER`. **Plugin:** `chunking.builtin`, with the chunkers `token`, `title`, `one`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio` and `email`, which the built-in ingestion templates name.

### Enricher — `IChunkEnricher`

`EnricherDescriptor Descriptor`, `Task EnrichAsync(EnrichmentContext, IReadOnlyList<Chunk> batch, CancellationToken)`. Adds keywords, questions, summaries, metadata or tags to chunks, usually with a model and a skill named by the template's `stages.enrich`. **Plugin:** `enrichment.builtin`. See [Enrichment and knowledge compilation](../guide/enrichment-and-knowledge-compilation.md).

### KnowledgeCompiler — `IKnowledgeCompiler`

`CompilerDescriptor Descriptor`, `Task<CompilationOutcome> CompileAsync(CompilationContext, CancellationToken)`. Builds compiled artifacts from a document or a whole dataset. **Kit:** `TCK-COMPILER`. **Plugin:** `compilation.builtin`, with `compilation.tree`, `compilation.page_index`, `compilation.mind_map`, `compilation.graph` (entities, relations and their communities), `compilation.timeline`, `compilation.wiki` and `compilation.skills`. A compilation template names them.

### KnowledgeFunction — `IKnowledgeFunction`

**Namespace:** `PrismRag.Abstractions.Functions` · `FunctionDescriptor Descriptor` (an id and a version, with input and output schemas, a cost class and a timeout), `ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken)`. A **supporting function** that a template names by `id@version`: to clean a field of an extraction (`map`), to check a result (`validate`), as a tool an extraction's model may call (`tools`), or on each passage of a retrieval (`postprocess`). Both schemas are checked on every call. A function is deterministic and has no effect: it calls no model and touches no network, file system, clock or random source; one that reads reference data (a dataset's entities, a table dataset) is deterministic for a given state of that data, through `IReferenceData`. **Kit:** `TCK-FUNCTION`, which runs each function a thousand times over inputs generated from its schema. **Plugin:** `functions.builtin`, with `dates.normalise`, `entities.resolve`, `text.normalise`, `text.split`, `headings.detect`, `table.infer-types`, `cluster.threshold`, `tags.infer`, `json.validate`, `text.redact`, `lookup.reference` and `ids.hash`, each at version 1 (`GET /rag/v1/catalog/functions`).

### RetrievalStrategy — `IRetrievalStrategy`

**Namespace:** `PrismRag.Abstractions.Retrieval` · `StrategyDescriptor Descriptor` (an id, the settings' JSON Schema, and the requirements: a compiled graph, a row projection, a host retriever), `Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext, CancellationToken)`. A strategy drives the one retrieval pipeline (`IRetrievalPipeline`) through its context and may run it several times; it cannot widen the datasets in scope or skip the access and generation steps, which always run. It reports whether it finished its work or stopped at a bound (`Completeness`). **Kit:** `TCK-STRATEGY`. **Providers:** `hybrid` and `sql` in the Retrieval module; `corrective`, `graph` and `agentic` in `strategies.builtin`. `agentic` needs a host's `IAgenticRetriever` ([Host interfaces](host-interfaces.md)). See [Retrieval strategies](../guide/retrieval-strategies.md).

### Connector — `IDataSourceConnector`, optional `IOAuthConnector`

**Namespace:** `PrismRag.Abstractions.Connectors` · `ConnectorDescriptor Descriptor`, `ValidateAsync(ConnectorConfig, …)`, `IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest, …)`, `IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest, …)`, `Task<Stream> FetchAsync(ConnectorConfig, SourceItemRef, …)`. `IOAuthConnector` adds an `OAuthDescriptor` for a source that signs in with OAuth. A connector reports the source's principals on each item where it can (`Permissions`); they become the document's access list, mapped by the host's `IPrincipalDirectory`. A connector calls its source through `ConnectorHttp`, which passes the outbound guard. **Capabilities:** `IncrementalCursor`, `DeletionDetection`, `Permissions`. **Kit:** `TCK-CONNECTOR`. See [Data sources](../guide/data-sources.md).

| Project | Plugins |
|---|---|
| `PrismRag.Plugins.Connectors.Storage` | `connector.s3`, `connector.azure-blob`, `connector.gcs`, `connector.webdav` |
| `PrismRag.Plugins.Connectors.Web` | `connector.sitemap`, `connector.rss`, `connector.rest` |
| `PrismRag.Plugins.Connectors.Productivity` | `connector.sharepoint`, `connector.onedrive`, `connector.google-drive`, `connector.confluence`, `connector.notion`, `connector.github` |

### WebSearch — `IWebSearchProvider`

`WebSearchDescriptor Descriptor`, `Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest, CancellationToken)`. Used by the `corrective` strategy when a template allows the web and the passages do not suffice; each result becomes a source of kind `web`. Calls pass the outbound guard. **Plugins:** `websearch.searxng`, `websearch.brave`; each reads nothing until configured.

### TextAnalyzer — `ITextAnalyzer`

`AnalyzerDescriptor Descriptor` (an id and its languages), `IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char>, AnalysisMode)`, `ITextAnalyzer ForLanguage(string?)`. Tokenises text for the lexical index and queries. **Kit:** `TCK-ANALYZER`. **Plugins:** `analysis.standard` (the fallback for every language), `analysis.cjk` (Chinese, Japanese and Korean, once enabled).

### RetrievalStep and FusionStrategy

`IRetrievalStep` (`string Id`, `int Order`, `Task InvokeAsync(RetrievalContext, RetrievalDelegate next, CancellationToken)`) is middleware of the retrieval pipeline: the built-in steps occupy documented order slots, and a plugin step slots in by `Order`. The steps of scope, access and the generation guard always run. `IFusionStrategy` (`string Id`, `Fuse(IReadOnlyList<RankedList>, FusionSpec)`) merges the lexical and dense lists where the store does not fuse; the setting `fusion` names one (`weighted-sum`, `rrf` or a plugin's id). Both are open to plugins; no first-party plugin adds one.

### ContentScanner — `IContentScanner`

**Namespace:** `PrismRag.Abstractions.Security` · `Task<ScanVerdict> ScanAsync(Stream content, ScanContext context, CancellationToken)`. Every scanner the deployment enables scans each upload before it is kept; a file found infected is quarantined (`upload.quarantined`). **Plugin:** `scanning.clamd`, over the clamd protocol.

### GatewayProvider — Prism Gateway's `IModelProvider`

A model provider that a Prism-RAG plugin hands to Prism Gateway, for a kind of model the gateway does not ship. The plugin registers Prism Gateway's `IModelProvider` in `Register`; the gateway then offers it to connections that name it. **Plugin:** `rerank.http`, the provider `rerank-http`, for the rerank APIs of Cohere, Jina and Voyage and for text-embeddings-inference. Every other model provider is Prism Gateway's own.

## Errors every port uses

From `PrismRag.Abstractions.Errors`:

| Exception | Throw when | The modules |
|---|---|---|
| `TransientPortException` | The service may succeed if asked again | Retry |
| `ThrottledPortException` (a transient one, with `RetryAfter`) | The service asked you to slow down | Wait, then retry |
| `PermanentPortException` | Asking again will not help (missing blob, bad input) | Stop and report |
| `CapabilityNotSupportedException(provider, capability)` (a permanent one) | Asked for a capability not declared | Stop; usually a bug in the caller |
| `CollectionNotFoundException` (a permanent one) | A search store is asked for a collection it does not hold | Retrieval takes the collection for empty; a writer ensures it first |

## Related

- [The plugin model](README.md), [Writing a plugin](writing-a-plugin.md), [Conformance kits](conformance-kits.md), [Configuration and loading](configuration-and-loading.md), [Host interfaces](host-interfaces.md)
- [Configuration options](../reference/options.md), [Architecture](../architecture/README.md)
- Specification: [design 03 — Ports and plugins](../../../design/design/03-ports-and-plugins.md); [L01 — Contracts](../../../design/low-level-design/L01-contracts.md)
