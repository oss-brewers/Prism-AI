# Port reference

**Level:** Intermediate → Advanced · **Status:** Partly available — every port's contract exists (contract version 1.0); real providers exist for the job queue, event bus, leases, blob store and secret store; the rest arrive with the work packages named below

## In short

This page lists every port Prism-RAG defines: its id, its interface, what it is for, its main members, what capabilities it can declare, the conformance kit that proves an implementation, the providers that exist or are planned, and the `IPluginBuilder` method a plugin registers it with. A port's contract existing does not mean the feature that uses it exists: most modules that consume these ports arrive in later phases.

## How to read this page

- **Port id** is the `PortId` value a manifest lists in `Implements` and, for an infrastructure port, the name in the setting `PrismRag:Plugins:<Port>:Provider`.
- **Members** are taken from the compiled contracts in [`src/BuildingBlocks/PrismRag.Abstractions`](../../src/BuildingBlocks/PrismRag.Abstractions) and [`PrismRag.Abstractions.Agents`](../../src/BuildingBlocks/PrismRag.Abstractions.Agents). The contract sketches in [design 03 §7](../../../design/03-plugin-architecture.md#7-port-catalogue) are abridged (they write `ct`; the contracts name it `cancellationToken`). Where the two differ, the code is what exists.
- **Status** has three values:

| Status | Meaning |
|---|---|
| **Contract only** | The interface is compiled and frozen at 1.0; no provider and no consumer exist yet |
| **Implementation available** | At least one real provider exists in the repository and a host can select it |
| **Test double only** | Only the in-memory or fake implementation in `PrismRag.Testing` exists |

Provider ids and release targets come from the provider matrix in [design 03 §11](../../../design/03-plugin-architecture.md#11-provider-matrix); work packages from the [implementation plan](../../../implementation/README.md). Check [`implementation/STATUS.md`](../../../implementation/STATUS.md) for current state.

## Summary table

| Port id | Kind | Interface | Register with | Kit | Status |
|---|---|---|---|---|---|
| `SearchIndex` | Infrastructure (required) | `ISearchIndexProvider` | `AddSearchIndexProvider<T>(key)` | `TCK-SEARCH` | `search.postgres` (`postgres`, the default); the test double `memory` |
| `BlobStore` | Infrastructure (required) | `IBlobStore` | `AddBlobStore<T>(key)` | `TCK-BLOB` | **Implementations available** (`filesystem`, `s3`, `azure-blob`, `gcs`) |
| `JobQueue` | Infrastructure (required) | `IJobQueue` | `AddJobQueue<T>(key)` | `TCK-QUEUE` | **Implementations available** (`postgres`, `nats`, `rabbitmq`, `azure-service-bus`) |
| `EventBus` | Infrastructure (required) | `IEventBus` | `AddEventBus<T>(key)` | `TCK-BUS` | **Implementations available** (`postgres`, `nats`, `rabbitmq`, `azure-service-bus`) |
| `Leases` | Infrastructure (required) | `ILeaseProvider` | `AddLeaseProvider<T>(key)` | `TCK-LEASE` | **Implementations available** (`postgres`, `redis`) |
| `SecretStore` | Infrastructure (required) | `ISecretStore` | `AddSecretStore<T>(key)` | `TCK-SECRET` | **Implementation available** (`dataprotection`) |
| `Sandbox` | Infrastructure (optional) | `ICodeSandbox` | `AddCodeSandbox<T>(key)` | `TCK-SANDBOX` (WP-6.10) | Test double only (`memory`, a fake) |
| `UsageSink` | Infrastructure (optional) | `IUsageSink` | `AddUsageSink<T>(key)` | — | Contract only |
| `Cache` | Infrastructure (optional) | `IDistributedCache` | `AddProvider<IDistributedCache, T>(PortId.Cache, key)` | — | **Implementation available** (`redis`); `memory`, the default, means none |
| `ModelProvider` | Catalogue | `IModelProviderPlugin` (+ factories) | `AddModelProvider<T>()` | `TCK-MODEL-CHAT`, `-EMBED` (WP-2.5), `-RERANK` (WP-5.10) | Contract only |
| `DocumentParser` | Catalogue | `IDocumentParser` | `AddDocumentParser<T>()` | `TCK-PARSER` (WP-3.7) | Contract only |
| `LayoutAnalyzer` | Catalogue | `ILayoutAnalyzer` | `AddLayoutAnalyzer<T>()` | — | Contract only |
| `Chunker` | Catalogue | `IChunker` | `AddChunker<T>()` | `TCK-CHUNKER` (WP-3.7) | Contract only |
| `Enricher` | Catalogue | `IChunkEnricher` | `AddEnricher<T>()` | — | Contract only |
| `KnowledgeCompiler` | Catalogue | `IKnowledgeCompiler` | `AddKnowledgeCompiler<T>()` | `TCK-COMPILER` (WP-7.3) | Contract only |
| `Connector` | Catalogue | `IDataSourceConnector` (+ `IOAuthConnector`) | `AddConnector<T>()` | `TCK-CONNECTOR` (WP-8.1) | Contract only (a scriptable fake exists) |
| `Channel` | Catalogue | `IChatChannel` | `AddChannel<T>()` | `TCK-CHANNEL` (WP-8.6), available | Teams, Slack, Discord, Telegram, WhatsApp (WP-8.7) |
| `WebSearch` | Catalogue | `IWebSearchProvider` | `AddWebSearch<T>()` | `TCK-WEBSEARCH` (WP-6.8) | Contract only |
| `TextAnalyzer` | Catalogue | `ITextAnalyzer` | `AddTextAnalyzer<T>()` | `TCK-ANALYZER` | `analysis.standard` (the fallback for every language) |
| `RetrievalStep` | Catalogue | `IRetrievalStep` | `AddRetrievalStep<T>()` | — | Contract only |
| `FusionStrategy` | Catalogue | `IFusionStrategy` | `AddFusionStrategy<T>()` | Via `TCK-SEARCH` reference computations | Contract only |
| `AgentTool` | Catalogue | `IAgentToolProvider` | `AddToolProvider<T>()` (extension) | `TCK-TOOL` (WP-6.8) | Contract only |
| `WorkflowNode` | Catalogue | `IWorkflowNodeFactory` | `AddNodeFactory<T>()` (extension) | `TCK-NODE` (WP-3.11) | Contract only |
| `ContextProvider` | Catalogue | `IContextProviderFactory` | `AddContextProviderFactory<T>()` (extension) | — | Contract only |
| `ProtocolAdapter` | Catalogue | `IEndpointModule` (`PrismRag.Infrastructure.Api`) | `Services.AddEndpointModule<T>()` | — | `adapters.a2a`, `adapters.agui` (dynamic plugins on preview packages) and `adapters.declarative` (compiled in), WP-10.6; each maps nothing until it is enabled |
| `WorkflowHost` | Infrastructure (required once it exists) | `IWorkflowHost` | `AddWorkflowHost` (planned) | `TCK-WORKFLOWHOST` (WP-3.15) | **Designed — not in code**; arrives with WP-3.15 (R1) |

The three `(extension)` methods live in `PluginBuilderAgentExtensions` in `PrismRag.Abstractions.Agents`, so that a plugin unrelated to agents never loads Agent Framework assemblies. They add the implementation with `TryAddEnumerable`; the loader recognises the service type afterwards and records the registration ([`PluginHost.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginHost.cs)). They are covered in [Agent tools, nodes and context providers](agent-tools-nodes-and-context-providers.md).

## Infrastructure ports

An infrastructure provider is registered under a **provider key** (`AddXxx<T>(string key)`), and `PrismRag:Plugins:<Port>:Provider` selects one key. The key `none` is reserved. For the six required ports the selected provider is also registered as a plain singleton, so modules take `IBlobStore` (and so on) directly; `ISecretStore` is wrapped so that every revealed value is masked in logs from then on.

### SearchIndex — `ISearchIndexProvider`, `ISearchIndex`

**Namespace:** `PrismRag.Abstractions.Search` · **For:** the chunk index (lexical and vector search, filters, scans) every dataset is searched through. See [Architecture: retrieval pipeline](../architecture/retrieval-pipeline.md).

| Member | Purpose |
|---|---|
| `string Key { get; }` | The provider's key |
| `SearchCapabilities Capabilities { get; }` | What the store does itself |
| `Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken)` | Creates a collection or adds fields; idempotent, additive changes only |
| `Task DropCollectionAsync(CollectionName name, CancellationToken)` | Removes a collection |
| `ISearchIndex GetIndex(CollectionName name)` | The index of one collection |
| `Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken)` | Counts and sizes |
| `ISearchIndex.UpsertAsync(IReadOnlyList<IndexRecord>, …)` | Writes records |
| `ISearchIndex.DeleteAsync(IndexScope, Filter, …)` / `PatchAsync(IndexScope, Filter, RecordPatch, …)` | Removes or patches what a filter selects within a scope; return the count |
| `ISearchIndex.GetAsync(IndexScope, string recordId, FieldSelection, …)` | One record |
| `ISearchIndex.SearchAsync(SearchRequest, …)` | Lexical, dense, sparse and regex legs, fusion, filter, rank features, paging, highlighting |
| `ISearchIndex.ScanAsync(ScanRequest, …)` / `FacetAsync(FacetRequest, …)` | Iteration and counts by value |

Every request takes an `IndexScope` (workspace plus datasets) as a constructor argument, so a query without a workspace cannot be expressed. A `Filter` is a portable tree (`AndFilter`, `OrFilter`, `NotFilter`, `EqualsFilter`, `InFilter`, `RangeFilter`, `ContainsFilter`, `StartsWithFilter`, `EndsWithFilter`, `ExistsFilter`) that a plugin translates with `IFilterVisitor<TResult>`; values are `FilterValue`s, and `FilterSerializer` gives the JSON form. `LexicalQuery.K` (default 64) and `DenseQuery.K` bound each leg's candidates.

**Capabilities:** `SearchCapabilities` — `Lexical`, `Dense`, `Sparse`, `ServerSideFusion`, `RankFeatures`, `Regex`, `FilterPushdown`, `Highlight`, `Facets`, `OrderedScan`, `PartialUpdate`, `ServerSideAnalysis`, `MultiVector`. Platform fallbacks for the missing ones are listed in [design 03 §6](../../../design/03-plugin-architecture.md#6-capability-negotiation).

**Kit:** `TCK-SEARCH` (`SearchIndexConformanceTests<TFixture>`, fixture `SearchIndexFixture`) — available now.

| Provider | Key | Status |
|---|---|---|
| `testing.memory` → `InMemorySearchIndexProvider` (with a capability mask) | `memory` | Available, tests and development only |
| `search.postgres` (pgvector plus full text; the default) | `postgres` | Available — WP-3.3 (R1) |
| `search.qdrant` | | Designed — WP-5.13 (R2) |
| `search.elasticsearch`, `search.opensearch` (one index per collection routed by workspace; the engine's own language analysers and BM25; `dense_vector` or Lucene `knn_vector`; both legs of a hybrid search in one multi-search, fused by the plugin; every capability but `Sparse`, `Regex` and `MultiVector`) | `elasticsearch`, `opensearch` | **Available now** (WP-10.3). Options in the [configuration reference](../operate/configuration.md) |
| `search.azure-ai-search` (one index per collection with filterable scope fields; the service's analysers and BM25 through the Lucene query syntax; an HNSW vector profile per metric, searched with the scope as a pre-filter; the portable filter as OData; both legs fused by the plugin; every capability but `Sparse`, `Regex` and `MultiVector`) | `azure-ai-search` | **Available now** (WP-10.3); `TCK-SEARCH` runs only against a service an owner names (see the [conformance kits](conformance-kits.md)) |
| `search.vectordata` (a bridge over a `Microsoft.Extensions.VectorData` connector: the in-memory and pgvector connectors built in, or a `VectorStore` the deployment registers; `Dense`, `FilterPushdown`, `RankFeatures`, `Facets`, `OrderedScan` and `PartialUpdate`, the last four done by the plugin over the records of the scope; no lexical leg, so the platform searches the dense leg alone) | `vectordata` | **Available now** (WP-10.3) |

### BlobStore — `IBlobStore`

**Namespace:** `PrismRag.Abstractions.Storage` · **For:** uploaded originals, parsed documents, chunk files, images, artefacts and run output.

| Member | Purpose |
|---|---|
| `BlobCapabilities Capabilities { get; }` | `SignedUrls`, `RangedReads`, `ServerSideCopy` |
| `Task<BlobInfo> PutAsync(BlobKey key, Stream content, BlobPutOptions? options, CancellationToken)` | Writes; `BlobPutOptions` has `ContentType`, `Overwrite` (default `true`) and `Metadata` |
| `Task<Stream> OpenReadAsync(BlobKey key, ByteRange? range, CancellationToken)` | Reads all or part; a missing blob is a `PermanentPortException` |
| `Task<BlobInfo?> HeadAsync(BlobKey key, CancellationToken)` | Length, last modified, content type, ETag, hash; null when missing |
| `Task<bool> DeleteAsync(BlobKey key, CancellationToken)` | Idempotent; says whether there was a blob |
| `IAsyncEnumerable<BlobInfo> ListAsync(BlobPrefix prefix, CancellationToken)` | Everything under a prefix |
| `Task CopyAsync(BlobKey source, BlobKey destination, CancellationToken)` | Copy |
| `Task<Uri?> CreateReadUrlAsync(BlobKey key, TimeSpan lifetime, CancellationToken)` | A time-limited browser URL, or null without `SignedUrls` |

A `BlobKey` can only be built in the documented layout (`ws/<workspace>/…` or `platform/…`) through factories such as `BlobKey.ContentAddressed`, `ParsedDocument`, `Chunks`, `DocumentImage`, `Artifact`, `Run`, `Temporary` and `ModelPack`; `BlobKey.Parse` applies the same rules. `BlobPrefix` has `ForWorkspace`, `ForDocument`, `ForRun`, `Temporary` and `ModelPack`, and `Roots`, the two prefixes every key lies under, which a walk of the whole store lists (WP-9.6).

**Kit:** `TCK-BLOB` (17 cases) — available now.

| Provider | Key | Status |
|---|---|---|
| `storage.filesystem` (the default; content, key, media type, length, SHA-256 and metadata in one file; atomic replace) | `filesystem` | **Available now** (WP-1.5, Done). Options: `Root` (required), `FsyncOnWrite` (default `true`) |
| `testing.memory` → `InMemoryBlobStore` | `memory` | Tests and development only |
| `storage.s3` (Amazon S3 or any S3-compatible server: parts from one reused buffer, conditional writes, pre-signed URLs) | `s3` | **Available now** (WP-9.6). Options: `Bucket` (required), `ServiceUrl`, `Region` (`us-east-1`), `ForcePathStyle`, `AccessKeyId`, `SecretAccessKey` or `SecretAccessKeyFile` (else the environment's credentials), `Prefix`, `PartSizeMegabytes` (16, 5–512), `CreateBucket` (`false`) |
| `storage.azure-blob` (block blobs committed with their hash; account-key or user-delegation SAS) | `azure-blob` | **Available now** (WP-9.6). Options: `Container` (required), `ConnectionString` or `ConnectionStringFile`, or `ServiceUri` with the host's identity (`ManagedIdentityClientId`); `Prefix`, `BlockSizeMegabytes` (8), `CreateContainer` (`false`) |
| `storage.gcs` (resumable uploads; V4 signed URLs when the credential can sign) | `gcs` | **Available now** (WP-9.6). Options: `Bucket` (required), `CredentialsFile` (else application default credentials), `BaseUri` and `Unauthenticated` (an emulator), `Prefix`, `ChunkSizeMegabytes` (8), `CreateBucket` and `ProjectId` |

`prismrag admin storage migrate --target <key> [--workspace <id>] --wait` copies every blob into another enabled store, each read back and verified by its SHA-256; started again, it skips what the target holds already.

### JobQueue — `IJobQueue`

**Namespace:** `PrismRag.Abstractions.Messaging` · **For:** background work (ingestion, compilation, detached runs). Delivery is at least once; the job *record* stays in the relational store and the queue carries only an envelope.

| Member | Purpose |
|---|---|
| `QueueCapabilities Capabilities { get; }` | `Priorities`, `DelayedDelivery`, `PushSignals`, `Deduplication`, `FairShare`, `UncountedRelease` |
| `Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken)` | Enqueue with delay, priority, deduplication key |
| `Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken)` | `LeaseRequest(string Queue, int MaximumCount, TimeSpan VisibilityTimeout)` |
| `RenewAsync`, `CompleteAsync`, `AbandonAsync(token, delay, reason, …)`, `DeadLetterAsync(token, reason, …)` | Lease lifecycle by `LeaseToken` |
| `Task ReleaseAsync(LeaseToken, CancellationToken)` | Default interface method (added in WP-1.4): a stopping worker gives a job back; uncounted with `UncountedRelease` |
| `Task<QueueStats> GetStatsAsync(string queue, …)` | Ready, leased, delayed, dead-lettered, oldest ready age |
| `IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, …)` | Wake-up hints; the worker also polls |

**Kit:** `TCK-QUEUE` (19 cases) — available now.

| Provider | Key | Status |
|---|---|---|
| `queue.postgres` (one plugin serving the queue, the bus and the leases, with a lease reaper) | `postgres` | **Available now** (WP-1.4, complete, in review). Options below |
| `testing.memory` → `InMemoryJobQueue` | `memory` | Tests and development only |
| `queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus` | `nats`, `rabbitmq`, `azure-service-bus` | **Available now** (WP-9.6). Each needs `queue.postgres` enabled: the jobs' rows stay in its tables, where they are leased, and the broker carries each job's id, queue and fair-share key to the workers as a wake-up signal (a worker still polls, so an outage delays work and loses none). The event bus is the broker's own |

`queue.postgres` options (`QueuePostgresOptions`): `ConnectionString` (required), `PollInterval` (5 s), `MaximumLeases` (10, range 1–1000), `ReaperInterval` (30 s), `EventVisibilityTimeout` (5 min), `EventRetryDelay` (1 s), `EventMaximumRetryDelay` (5 min), `EventMaximumDeliveries` (20, range 1–1000), `EventRetention` (1 h). Its tables are created by the migrator from `QueuePostgresSchema`, whether or not a host enables the plugin.

> **Code versus design.** The provider matrix of design 03 lists `leases.postgres` as a separate plugin. The code has one plugin, `queue.postgres`, registering all three ports under the key `postgres` (deviations log, WP-1.4).

### EventBus — `IEventBus`

**For:** integration events between modules (published through the outbox).

| Member | Purpose |
|---|---|
| `Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken)` | Publish |
| `IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)` | A durable, named subscription; handlers in several hosts share it; disposing ends it |

Payload types implement `IIntegrationEventPayload` with a `static abstract string EventType`. **Kit:** `TCK-BUS` (4 cases). **Providers:** `queue.postgres` (key `postgres`, durable subscriptions with one delivery row per subscription and event), `queue.nats` (a durable JetStream consumer per subscription), `queue.rabbitmq` (a durable queue per subscription, and a delay queue for retries), `queue.azure-service-bus` (a topic subscription per name, dead-lettering after the last delivery), `testing.memory`.

### Leases — `ILeaseProvider`

**For:** mutual exclusion across hosts (a run, a scheduler, a sync).

| Member | Purpose |
|---|---|
| `Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken)` | Null when someone else holds it |
| `ILease.Resource`, `FencingToken` (grows with every grant), `IsHeld` | State |
| `ILease.RenewAsync(TimeSpan ttl, …)` → `bool`, `ReleaseAsync(…)`, `DisposeAsync()` | Lifecycle |

**Kit:** `TCK-LEASE` (8 cases). **Providers:** `queue.postgres` (key `postgres`), `cache.redis` (key `redis`: a key set only when absent with the lease's time to live, a fencing counter beside it, renew and release by the holder's token), `testing.memory`.

### Cache — `IDistributedCache` (optional)

**Namespace:** `Microsoft.Extensions.Caching.Distributed` · **For:** the second level of the platform's caches, shared by its hosts (WP-9.6): today the query vectors of retrieval, so a query embedded on one host is not embedded again on another. Without a provider, or with `memory`, each host keeps its caches in its own memory and nothing is registered. The second level failing is a miss, never a failure: a provider reports an unreachable server as a `TransientPortException`. **Providers:** `cache.redis` (key `redis`; Redis or Valkey; options `Configuration` (`localhost:6379`), `PasswordFile`, `KeyPrefix` (`prismrag:`)), which serves `Leases` as well.

### SecretStore — `ISecretStore`

**Namespace:** `PrismRag.Abstractions.Security` · **For:** credentials of model providers, tools, connectors and channels. Callers keep a `SecretRef`, never the value.

| Member | Purpose |
|---|---|
| `Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken)` | `SecretScope.Platform` or `SecretScope.ForWorkspace(workspace)` |
| `Task<string> RevealAsync(SecretRef reference, CancellationToken)` | The value |
| `Task DeleteAsync(SecretRef reference, CancellationToken)` | Delete |
| `Task RotateKeysAsync(CancellationToken)` | New key; old secrets stay readable |

**Kit:** `TCK-SECRET` (8 cases).

| Provider | Key | Status |
|---|---|---|
| `secrets.dataprotection` (Data Protection, key ring in the platform database) | `dataprotection` | **Available now** (WP-1.6, complete, in review) |
| `testing.memory` → `InMemorySecretStore` | `memory` | Tests and development only |
| `secrets.vault` (Vault or OpenBao: transit engine and KV version 2), `secrets.azure-key-vault` (a Key Vault RSA key and Key Vault secrets), `secrets.aws` (a KMS key and Secrets Manager) | `vault`, `azure-key-vault`, `aws` | **Available now** (WP-10.3): envelope encryption, a data key per secret wrapped by the vault's key; `RotateKeysAsync` makes a new key version current and wraps every data key again. Options in the [configuration reference](../operate/configuration.md) |

`secrets.dataprotection` options (`DataProtectionSecretsOptions`): `ConnectionString` (required), `KeyEncryption` (`None` default, `Key`, `Certificate`), `Key` (32 bytes, base64), `CertificatePath`, `CertificatePassword`, `KeyLifetime` (90 days). In the `Production` environment the plugin refuses to register with `KeyEncryption` unset or `None`.

### Sandbox — `ICodeSandbox` (optional)

**Namespace:** `PrismRag.Abstractions.Sandbox` · **For:** code nodes, the code tool and calculations; nothing user- or model-written runs in a host.

| Member | Purpose |
|---|---|
| `SandboxDescriptor Descriptor { get; }` | `Id`, `DisplayName`, `Languages`, `Capabilities`, `MaximumTimeout` (1 min), `MaximumMemoryBytes` (512 MiB) |
| `Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken)` | `SandboxRequest(string Language, string Code)` → `SandboxResult(int ExitCode, string StandardOutput, string StandardError)` |
| `Task<HealthReport> CheckHealthAsync(CancellationToken)` | Health |

**Capabilities:** `SandboxCapabilities` — `FileInput`, `FileOutput`, `NetworkAccess`, `PackageInstall`. **Kit:** `TCK-SANDBOX` — WP-6.10. **Providers:** `none` is the default; `testing.memory` registers `FakeSandbox` under `memory` (selected in the Development settings so the hosts start); `sandbox.container` and `sandbox.remote` with WP-6.10 (R3). Resolve it with `PortResolver<ICodeSandbox>.TryResolve`.

### UsageSink — `IUsageSink` (optional)

**Namespace:** `PrismRag.Abstractions.Operations` · `Task WriteAsync(IReadOnlyList<UsageRecord> batch, CancellationToken)`. **For:** exporting model and tool usage records (`UsageKind`: `Chat`, `Embedding`, `Rerank`, `SpeechToText`, `TextToSpeech`, `DocumentOcr`, `WebSearch`, `Sandbox`). **Status:** contract only. The plan's default sink, `DatabaseUsageSink` in the Models module, arrives with WP-2.7 (R1).

### WorkflowHost — `IWorkflowHost` (designed)

Not in contract 1.0 yet. WP-3.15 adds `PortId.WorkflowHost` (the twenty-fourth port id), `IWorkflowHost` and its records in `PrismRag.Abstractions.Agents`, `AddWorkflowHost`, the in-memory host and `TCK-WORKFLOWHOST`; the built-in provider `workflowhost.inprocess` (key `inprocess`) arrives with WP-3.6, and `workflowhost.prismworkflow` (Prism Workflow) with WP-6.18 (R3). See [Agent tools, nodes and context providers](agent-tools-nodes-and-context-providers.md#the-workflow-host-port).

## Catalogue ports

A catalogue implementation is added with `AddXxx<T>()` and stays active alongside others. Each describes itself with a descriptor whose `Id` a resource stores, and many descriptors carry a `JsonSchemaDocument` from which the web client renders a settings form.

### ModelProvider — `IModelProviderPlugin`

**Namespace:** `PrismRag.Abstractions.Models` · **For:** model vendors. Chat and embedding contracts come from `Microsoft.Extensions.AI` (`IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>`); Prism-RAG adds only what is missing.

| Member | Purpose |
|---|---|
| `ModelProviderDescriptor Descriptor { get; }` | `Id`, `DisplayName`, `Capabilities`, `SettingsSchema`, `Regions` |
| `Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken)` | `ConnectionCheck.Success(latency)` / `Failure(message)` |
| `Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken)` | `ModelDescriptor(Name, Capabilities, ContextWindow, MaxOutputTokens, EmbeddingDimensions, SelectableDimensions, TokenizerId, Extra)` |

The same class implements only the factories for what its models do: `IChatModelFactory.CreateChatClient`, `IEmbeddingModelFactory.CreateEmbeddingGenerator`, `IRerankModelFactory.CreateReranker` (`IReranker`), `ISpeechToTextModelFactory` (`ISpeechToText`), `ITextToSpeechModelFactory` (`ITextToSpeech`), `IDocumentOcrModelFactory` (`IDocumentOcr`), and optionally `IAccountBalanceProvider`. The platform, not the plugin, wraps every returned client with the gateway pipeline (metering, telemetry, redaction, rate limiting, failover).

**Capabilities:** `ModelCapabilities` — `Chat`, `Streaming`, `Tools`, `StructuredOutput`, `Vision`, `Reasoning`, `Embedding`, `Rerank`, `SpeechToText`, `TextToSpeech`, `DocumentOcr`. **Kits:** `TCK-MODEL-CHAT`, `TCK-MODEL-EMBED` (WP-2.5), `TCK-MODEL-RERANK` (WP-5.10). **Providers:** `models.openai`, `models.openai-compatible` (WP-2.5), `models.ollama` (WP-2.6), `models.rerank-http` (WP-5.10), and `models.azure-openai`, `models.anthropic`, `models.google` and `models.bedrock` (WP-9.5), the vendor plugins of the [provider matrix](../../../design/03-plugin-architecture.md#11-provider-matrix). `IAccountBalanceProvider` is answered at `GET /api/v1/provider-instances/{id}/balance`. **Status:** contract only; test doubles `ScriptedChatClient`, `HashEmbeddingGenerator`, `ScriptedReranker` and others exist in `PrismRag.Testing`. See [Guide: model providers](../guide/model-providers.md).

### DocumentParser — `IDocumentParser`

**Namespace:** `PrismRag.Abstractions.Documents` · **For:** turning a file into the canonical `ParsedDocument` (typed blocks in reading order with optional positions).

| Member | Purpose |
|---|---|
| `ParserDescriptor Descriptor { get; }` | `Id`, `DisplayName`, `Version`, `Formats`, `Isolation` (`IsolationMode`, default `InProcess`), `ProducesPositions`, `OptionsSchema` |
| `bool CanParse(SourceFileInfo file, ParserOptions options)` | Whether it takes a file |
| `Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken)` | Parse, reporting progress; malformed input is a `PermanentPortException` |

**Kit:** `TCK-PARSER` (WP-3.7). **Providers:** `parsing.text`, `parsing.web`, `parsing.office` (WP-3.7), `parsing.pdf` plain-text mode (WP-3.8) and layout mode (WP-5.3), `parsing.email` (WP-5.4), `parsing.media` (WP-5.5), `parsing.vision`, `parsing.document-intelligence`, `parsing.docling`, `parsing.markitdown` and others (WP-5.6). Parsers with native code run in the parser host (WP-5.1). See [Guide: parsing and chunking](../guide/parsing-and-chunking.md).

### LayoutAnalyzer — `ILayoutAnalyzer`

`LayoutAnalyzerDescriptor Descriptor` (`Id`, `DisplayName`, `ModelPack`, `RegionKinds`); `Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken)` returns regions, text lines and table structures. **For:** the model-pack seam of layout-aware PDF and image parsing. **Provider:** `layout.onnx` (`PrismRag.Plugins.Parsing.Layout.Onnx`, WP-5.2, R2). **Status:** contract only.

### Chunker — `IChunker`

`ChunkerDescriptor Descriptor` (`Id`, `DisplayName`, `OptionsSchema`, `AcceptedBlockTypes`); `IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken)`. Chunks have deterministic ids. **Kit:** `TCK-CHUNKER` (WP-3.7). **Provider:** `chunking.builtin` — token and one-chunk modes (WP-3.9), title and parent-child (WP-5.7), template chunkers (WP-5.8). **Status:** contract only.

### Enricher — `IChunkEnricher`

`EnricherDescriptor Descriptor` (`Id`, `DisplayName`, `ProducesFields`, `RequiredCapabilities`, `OptionsSchema`); `Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken)`. The context hands the plugin resolved models and scoped services, so it never touches stores directly. **Provider:** `enrichment.builtin` — keywords, questions, tags, summary, metadata (WP-5.9, R2). **Status:** contract only. See [Guide: enrichment and knowledge compilation](../guide/enrichment-and-knowledge-compilation.md).

### KnowledgeCompiler — `IKnowledgeCompiler`

`CompilerDescriptor Descriptor` (`Id`, `DisplayName`, `ArtifactKind`, `Scope` — `CompilationScope.Document` by default — and `OptionsSchema`); `Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken)`. The context also hands it the dataset's embedding model (`EmbeddingModel`, null when unreachable), the kind's stored artifacts (`ReadArtifactsAsync`), a writer of edges between artifacts by key (`WriteEdgeAsync` with a `CompiledEdge`; a compilation's edges replace its kind's), and, at the dataset scope, the `CompilationPlan` of the changed and removed documents and `DeleteArtifactAsync`. **Kit:** `TCK-COMPILER` (`CompilerConformanceTests`, WP-7.3; not in the kit table of design 03 §10). **Provider:** `compilation.builtin` — tree, page index, mind map (WP-7.4, built), graph, timeline (WP-7.5, built), wiki, skills (WP-7.6, built), release R4. **Status:** built; the framework and the seven compilers. A stored artifact a person edited comes back with `Manual` set.

### Connector — `IDataSourceConnector`, optional `IOAuthConnector`

**Namespace:** `PrismRag.Abstractions.Connectors`

| Member | Purpose |
|---|---|
| `ConnectorDescriptor Descriptor { get; }` | `Id`, `DisplayName`, `AuthMethods` (`ConnectorAuthMethod`), `Capabilities`, `ConfigSchema` |
| `Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken)` | Check a configuration |
| `IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken)` | One sync window; each batch carries items and a resumable checkpoint |
| `IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken)` | A slim full listing, for pruning |
| `Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken)` | The body, lazily |
| `IOAuthConnector.OAuth`, `ExchangeAsync(OAuthCallback, …)`, `RefreshAsync(ConnectorCredential, …)` | OAuth, PKCE by default |

**Capabilities:** `ConnectorCapabilities` — `IncrementalCursor`, `DeletionDetection`, `Permissions`. **Kit:** `TCK-CONNECTOR` (WP-8.1). **Providers:** storage and web connectors (WP-8.3), productivity and collaboration connectors (WP-8.4), release R4. **Status:** contract only; `FakeConnectorSource` in `PrismRag.Testing` is a scriptable double. See [Guide: data sources and channels](../guide/data-sources-and-channels.md).

### Channel — `IChatChannel`

**Namespace:** `PrismRag.Abstractions.Channels`

| Member | Purpose |
|---|---|
| `ChannelDescriptor Descriptor { get; }` | `Id`, `DisplayName`, `Transport` (`ChannelTransport.Webhook` or `ChannelTransport.LongLived`), `ConfigSchema`, `MaximumMessageLength` (4000), `SupportsMarkdown`, `SupportsMessageEdit` |
| `ValidateAsync(ChannelConfig, …)` | Check a configuration |
| `Task<IAsyncDisposable> ConnectAsync(ChannelConfig, IChannelInbox inbox, …)` | Long-lived transports; returning an `IChannelConnection` lets the runtime see, through its `Completion`, that the platform dropped it |
| `Task<WebhookReply> HandleWebhookAsync(ChannelConfig, InboundHttpRequest, IChannelInbox, …)` | Webhook transports |
| `Task SendAsync(ChannelConfig, OutboundMessage, …)` | Outbound |

`IChannelInbox.DeliverAsync(InboundMessage, …)` hands inbound messages to the platform. **Kit:** `TCK-CHANNEL` (WP-8.6), available. **Providers:** `channel.teams`, `channel.slack`, `channel.slack-socket`, `channel.discord`, `channel.telegram`, `channel.telegram-polling`, `channel.whatsapp` (WP-8.7). A channel's secrets are the fields of its schema with the format `secret`, which the module keeps together as one JSON object behind `ChannelConfig.Credential`. **Status:** the Channels module uses it (WP-8.6); `FakeChannelPlatform` is a scriptable double, and the kit's `FakeChatChannel` a fake platform's channel.

### WebSearch — `IWebSearchProvider`

`WebSearchDescriptor Descriptor` (`Id`, `DisplayName`, `SettingsSchema`, `RequiresCredential` default `true`); `Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken)`. **Kit:** `TCK-WEBSEARCH` (WP-6.8). **Providers:** two providers, one key-less (WP-6.8, R3). **Status:** contract only.

### TextAnalyzer — `ITextAnalyzer`

`AnalyzerDescriptor Descriptor` (`AnalyzerDescriptor(string Id, IReadOnlyList<string> Languages)`); `IReadOnlyList<AnalyzedToken> Analyze(ReadOnlySpan<char> text, AnalysisMode mode)` with `AnalysisMode` `Index`, `Query` or `Fine`; `ITextAnalyzer ForLanguage(string? language)`, which binds an analyser of several languages to one (`auto` detects per text) and by default returns the analyser itself. `AnalyzerRegistry.For(language)` in `PrismRag.Infrastructure.Text` chooses one. **For:** tokenisation for lexical search when a store lacks `ServerSideAnalysis`, and query analysis. **Kit:** `TCK-ANALYZER` (`TextAnalyzerConformanceTests<TFixture>`, fixture `TextAnalyzerFixture`) — available now. **Providers:** `analysis.standard` (available, WP-3.4), `analysis.cjk` (WP-5.14, R2).

### RetrievalStep — `IRetrievalStep`

**Namespace:** `PrismRag.Abstractions.Retrieval` · `string Id`, `int Order`, `Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken)`. Middleware in the retrieval pipeline: built-in steps occupy documented order slots (for example the recall step at 600), and a plugin step slots in by `Order`. **Status:** contract only; the pipeline arrives with WP-4.3 (R1). See [Architecture: retrieval pipeline](../architecture/retrieval-pipeline.md).

### FusionStrategy — `IFusionStrategy`

`string Id` (`"weighted-sum"`, `"rrf"`), `IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec)`. **For:** combining lexical and dense result lists when the store does not fuse server-side. **Status:** contract only; the built-in `WeightedSumFusion` and `ReciprocalRankFusion` arrive with WP-4.2 (R1). Until then `SearchKit` in the conformance kit holds the reference computation both must reproduce.

### AgentTool, WorkflowNode, ContextProvider

`IAgentToolProvider`, `IWorkflowNodeFactory` and `IContextProviderFactory` in `PrismRag.Abstractions.Agents`. Covered in full in [Agent tools, nodes and context providers](agent-tools-nodes-and-context-providers.md). **Status:** contract only. Tools arrive with WP-6.8 (built-in tools), WP-6.9 (MCP) and WP-7.1; pipeline nodes with WP-3.11 and agent nodes with WP-6.5 to WP-6.7.

### ProtocolAdapter — `IEndpointModule`

An optional surface of the API host that exposes published agents through another protocol (FR-API-021, WP-10.6). The plugin registers an endpoint module with `builder.Services.AddEndpointModule<T>()`; the loader records it under this port, and the API host maps its routes with the modules' own. Such a plugin references `PrismRag.Infrastructure` and the contracts of the module it exposes, which a plugin of another port does not. **Status:** three adapters, described in [Protocol adapters](protocol-adapters.md).

## Contracts without a port id

Two interfaces in `PrismRag.Abstractions.Security` are optional hooks rather than ports: they have no `PortId` and no `IPluginBuilder` method in contract 1.0.

| Interface | Member | Planned use |
|---|---|---|
| `IContentScanner` | `Task<ScanVerdict> ScanAsync(Stream content, ScanContext context, CancellationToken)` | Upload scanning before a file becomes available (FR-FILE-008), WP-9.10 |
| `IRedactor` | `string Redact(string text, RedactionContext context)` (`RedactionPurpose.ModelCall` or `Logging`) | Redaction before model calls (`RedactionChatClient`, WP-2.3) and a reference implementation with WP-9.10 |

How they are registered is not yet specified; treat them as not extensible by plugins today.

## Errors every port uses

From `PrismRag.Abstractions.Errors`:

| Exception | Throw when | The platform |
|---|---|---|
| `TransientPortException` | The service may succeed if asked again | Retries |
| `ThrottledPortException` (a transient one, with `RetryAfter`) | The service asked you to slow down | Waits, then retries |
| `PermanentPortException` | Asking again will not help (missing blob, bad input) | Stops and reports |
| `CapabilityNotSupportedException(provider, capability)` (a permanent one) | Asked for a capability not declared | Stops; usually a bug in the caller |
| `CollectionNotFoundException` (a permanent one; `CollectionNotFoundException.For(name)`) | A search store is asked for a collection it does not hold | Retrieval takes the collection for empty; a writer ensures it first. `TCK-SEARCH` checks every store throws it |

## Related

- [The plugin model](README.md), [Writing a plugin](writing-a-plugin.md), [Conformance kits](conformance-kits.md), [Configuration and loading](configuration-and-loading.md)
- [Architecture: system overview](../architecture/system-overview.md), [domain and data](../architecture/domain-and-data.md)
- Specification: [design 03 §7 Port catalogue](../../../design/03-plugin-architecture.md#7-port-catalogue), [§10 Conformance kits](../../../design/03-plugin-architecture.md#10-conformance-kits), [§11 Provider matrix](../../../design/03-plugin-architecture.md#11-provider-matrix); [WP-0.4 port contracts](../../../implementation/01-phase-0-foundations.md)
