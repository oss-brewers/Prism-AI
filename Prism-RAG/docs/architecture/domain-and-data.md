# Domain and data

**Level:** Intermediate → Advanced · **Status:** Partly available — the conventions, tenancy enforcement, outbox and inbox, the PostgreSQL queue, bus and leases, the secret store, and the Identity and Platform tables exist (relational schema version 1.5); the knowledge, ingestion, agent and other module tables, the search index and index generations are designed

## In short

Each of Prism-RAG's twelve modules owns its own data and never reads another module's tables. Everything a workspace owns carries a `workspace_id`, and that boundary is enforced three times: by the application, by PostgreSQL row-level security, and by the search and blob ports, which cannot even express a request without a workspace. Changes that other modules must hear about leave through an outbox written in the same transaction, so nothing is lost or half-done. Chunks live in the search index for searching, but their durable copy is a file in the blob store, so the index can be rebuilt or moved.

## Bounded contexts

A module is a bounded context: it owns its tables and its rules, and others reach it only through its contract project or its events ([design 02 §1](../../../design/02-domain-and-data-design.md#1-bounded-contexts)).

| Context | Aggregates (root → parts) | Key invariants | In code |
|---|---|---|---|
| **Identity** | `User`; `Workspace` → `Membership`, `Invitation`; `ApiKey`; `EmbedToken` | One personal workspace per user; exactly one owner per workspace; key and token secrets exist only as hashes | Yes (WP-1.7 to WP-1.9) |
| **Platform** | `Setting`; `AuditEvent`; `Quota`; `WebhookSubscription` → `Delivery`; `Operation` | Audit events are append-only | Settings, audit, operations (WP-1.11); quotas and webhooks later |
| **Models** | `ProviderInstance` → `InstanceModel`; `DefaultModels`; `ModelGroup` | Instance name unique per workspace and provider; a default model must be enabled and capable | Phase 2 |
| **Knowledge** | `Dataset`; `Document` → `DocumentGeneration`; `Folder`; `File`; `Blob`; `TagSet` | At most one active generation per document; a blob is deleted only at reference count zero; the embedding model is immutable while incompatible chunks exist | Phase 3 |
| **Ingestion** | `Pipeline` → `PipelineVersion`; `IngestionRun` → `StageRun` | Published versions immutable; at most one non-terminal run per document | Phase 3 |
| **Compilation** | `TemplateGroup` → `Template`; `Artifact`; `CompileBacklogItem` | Artifact identity is (dataset, kind, slug); manual edits survive unrelated compiles | Phase 7 |
| **Retrieval** | `EvaluationSet` → `EvaluationCase`; `EvaluationRun` | Otherwise stateless services | Phase 4 |
| **Conversations** | `Assistant`; `Conversation` → `Message` → `Reference`, `Feedback`; `SearchApp` | Messages append-only except deletion of a whole exchange | Phase 4 |
| **Agents** | `Agent` → `AgentVersion`; `AgentSession`; `Run` → `RunEvent`, `PendingRequest`; `Webhook`; `Schedule`; `McpServer`; `ToolCredential` | Published versions immutable; run events append-only with gap-free sequence per run | Phases 3 and 6 |
| **Memory** | `Memory` → `MemoryMessage`, `MemoryItem` | Embedding model and types fixed once messages exist; size limit with FIFO eviction | Phase 7 |
| **Connectors** | `DataSource` → `Link`; `SyncRun`; `SourceItem` | One active sync per link; source item identity is (link, external id) | Phase 8 |
| **Channels** | `Channel`; `ChannelConversation` | One session per platform conversation | Phase 8 |

```mermaid
erDiagram
    WORKSPACE ||--o{ MEMBERSHIP : has
    USER ||--o{ MEMBERSHIP : joins
    WORKSPACE ||--o{ DATASET : owns
    DATASET ||--o{ DOCUMENT : contains
    DOCUMENT ||--o{ DOCUMENT_GENERATION : "indexed as"
    DOCUMENT }o--|| BLOB : original
    DOCUMENT ||--o{ INGESTION_RUN : "processed by"
    WORKSPACE ||--o{ ASSISTANT : owns
    ASSISTANT }o--o{ DATASET : searches
    ASSISTANT ||--o{ CONVERSATION : has
    CONVERSATION ||--o{ MESSAGE : contains
    MESSAGE ||--o{ REFERENCE : cites
    WORKSPACE ||--o{ AGENT : owns
    AGENT ||--o{ AGENT_VERSION : "published as"
    AGENT_SESSION ||--o{ RUN : has
    RUN ||--o{ RUN_EVENT : emits
    RUN ||--o{ WORKFLOW_CHECKPOINT : "saved as"
```

Chunks are not a relational entity: they live in the search index and, durably, as stage results in the blob store.

## Conventions every table follows

From [design 02 §3](../../../design/02-domain-and-data-design.md#3-conventions), implemented in `PrismRag.Infrastructure/Persistence` (WP-1.1):

| Topic | Rule |
|---|---|
| Naming | `snake_case`, plural table names |
| Keys | `uuid` generated in the application as UUID version 7 (time-ordered), wrapped in strongly typed ids (`WorkspaceId`, `UserId`, `DatasetId`, `DocumentId`, `RunId` in `PrismRag.SharedKernel`) |
| Tenancy column | `workspace_id uuid not null`, first column of every secondary index |
| Timestamps and authorship | `created_at`, `updated_at`, `created_by`, `updated_by` set by an interceptor from `TimeProvider` |
| Concurrency | PostgreSQL `xmin` as the EF concurrency token, surfaced to the API as an entity tag |
| Foreign keys | Within a module only; across modules, ids without a database foreign key, kept consistent by events |
| Enumerations | Short text values with check constraints |
| Structured settings | `jsonb` mapped to typed owned objects with a `schema_version` |
| Soft delete | Only where recovery or audit needs it (`datasets`, `documents`, `agents`, `assistants`) |
| Large tables | Monthly range partitions (`run_events`, `usage_events`, `audit_events`, …), retention by dropping partitions |

## Schema highlights

The full schema is [design 02 §4](../../../design/02-domain-and-data-design.md#4-relational-schema). The tables that exist today:

| Owner | Tables | Notes |
|---|---|---|
| Identity | `users`, `user_logins`, `user_tokens`, `user_sessions`, `workspaces`, `workspace_members`, `invitations`, `api_keys`, `embed_tokens` | Only hashes of tokens, keys and session keys are stored; `api_keys` are looked up by an 8-character `prefix` with a constant-time hash compare |
| Platform | `platform_settings`, `workspace_settings`, `audit_events`, `operations` | `audit_events` is partitioned by month, append-only (the application role may only insert; a trigger refuses updates and deletes) and hash-chained (`prev_hash`, `hash`) |
| Infrastructure | `outbox_messages`, `inbox_messages`, `idempotency_records`, `schema_info` | Reliable messaging, idempotency keys (24 hours) and the schema version |
| `queue.postgres` | `jobs`, `job_dead_letters`, `job_fair_keys`, `leases`, `bus_subscriptions`, `bus_events`, `bus_deliveries` | Created by the migrator from the plugin's `PluginSchema` |
| `secrets.dataprotection` | `secrets`, `data_protection_keys` | Ciphertext names the key that wrote it; the key ring is encrypted with a key-encryption key outside the database |

Designed tables that shape the rest of the system:

| Table | Why it matters |
|---|---|
| `documents` | `active_generation` and `indexing_generation` drive index generations; a partial index on `indexing_generation is not null` is the *transition set* |
| `document_generations` | `stage_results` points to the durable parsed-document and chunk files in the blob store |
| `chunk_overrides` | Manual chunk edits, re-applied on an index rebuild, dropped on a re-parse |
| `ingestion_runs` | A unique partial index allows one non-terminal run per document |
| `runs`, `run_events`, `pending_requests`, `workflow_checkpoints` | One table for every workflow run (agent, pipeline, compile, iteration child); events append-only and partitioned; checkpoints wrapped in an envelope with format, framework version and definition hash |
| `embedding_cache` | Keyed by model and SHA-256 of the text |

## Tenancy and row-level security

```mermaid
flowchart LR
    REQ[Request credential<br/>or job envelope] --> WC[IWorkspaceContext<br/>ambient workspace scope]
    WC --> EF[EF Core: named query filter<br/>workspace_id = current;<br/>stamps workspace_id on insert]
    EF --> CONN[Connection interceptor:<br/>SET ROLE prismrag_app;<br/>set prismrag.workspace_id, prismrag.scope]
    CONN --> RLS[(PostgreSQL row-level security<br/>policy on every workspace-owned table)]
    WC --> PORTS[Search and blob ports:<br/>IndexScope required,<br/>BlobKey starts ws/&lt;workspace&gt;]
```

| Layer | Mechanism | Status |
|---|---|---|
| **Application** | `IWorkspaceContext` is set once per request (from the credential) or per job (from the envelope). Every `IWorkspaceOwned` entity gets the named query filter `workspace`, and `workspace_id` is stamped on insert; saving another workspace's entity, or any entity outside a scope, throws. Repositories take no workspace parameter. `IgnoreQueryFilters` is a banned API; `AcrossWorkspaces()` is the one way past the filter, and it throws outside a system scope | Available now (WP-1.2) |
| **Database** | Row-level security on every workspace-owned table with `workspace_id = current_setting('prismrag.workspace_id', true)::uuid`, which admits nothing when the variable is unset, or when `prismrag.scope` is `system`. A connection interceptor runs `SET ROLE prismrag_app` and sets both variables each time a connection opens. The application role does not own the tables and cannot bypass the policy; the migrator role can | Available now (WP-1.2); a migration helper creates each policy and a test fails if a table with `workspace_id` lacks one |
| **Search and blobs** | `IndexScope` is a required constructor argument of every search request; a plugin adds the workspace filter unconditionally (proven by `TCK-SEARCH`). Blob keys can only be built through factories that start with `ws/<workspace>/` | Contracts and kits available; real search store with WP-3.3 |

Cross-workspace work (administration, schedulers) opens an explicit `SystemScope` in code, with a reason; it is audited and forbidden in endpoints and request handlers by an architecture test. Even inside it, a query sees one workspace unless it says `AcrossWorkspaces()`.

Deliberate exceptions, each documented in design 02: tables read before any workspace scope exists (`workspace_members`, `invitations`, `api_keys`, `embed_tokens`), tables read only by the platform's own machinery across workspaces (`outbox_messages`, `jobs`, `audit_events`), and `secrets`, where isolation is cryptographic (each secret's protection purpose names its workspace, so a row moved elsewhere does not decrypt). See [Security model](security-model.md).

## Outbox and inbox

The database is the system of record for background work (ADR-008). Writing to the database and then to a broker is two writes, and a crash between them loses or duplicates work; the outbox removes the second write from the request path ([design 02 §8.1](../../../design/02-domain-and-data-design.md#81-outbox-and-inbox), WP-1.3).

```mermaid
sequenceDiagram
    autonumber
    participant H as Command handler
    participant DB as PostgreSQL (one transaction)
    participant D as Outbox dispatcher (every host)
    participant B as IEventBus / IJobQueue
    participant C as Consumer
    H->>DB: change aggregates, raise domain events
    DB->>DB: interceptor maps to integration events,<br/>inserts outbox_messages rows (same transaction)
    DB-->>D: NOTIFY prismrag_outbox
    D->>DB: claim oldest due row per ordering key<br/>(FOR UPDATE SKIP LOCKED)
    D->>B: publish event or enqueue job
    D->>DB: mark dispatched (in the claiming transaction)
    B->>C: deliver (at least once)
    C->>DB: effect + inbox_messages(consumer, message_id), one transaction
```

- A row's ordering key is the aggregate type and id, so one aggregate's events leave in order.
- A failed send is retried after a delay that doubles from 1 s to at most 5 min; after 20 attempts the row is set aside as dead and stops holding back its aggregate.
- Enqueuing a job is itself an outbox effect (`IJobScheduler`), so "create the document and queue its ingestion" is atomic.
- Consumers record `(consumer, message_id)` in `inbox_messages` with their effect, so handling is idempotent.

## Queues and the job worker

`queue.postgres` implements `IJobQueue`, `IEventBus` and `ILeaseProvider` on PostgreSQL ([design 02 §8.2](../../../design/02-domain-and-data-design.md#82-job-queue-on-postgresql), WP-1.4):

- **Leasing** selects ready and due jobs (or leased jobs whose lease ran out and that have leases left), with `FOR UPDATE SKIP LOCKED`. A job's turn is the number of jobs its `fair_key` (usually the workspace) holds leased plus its place among that key's jobs, so every key gets a turn before any gets a second; between equal turns the key served longest ago goes first (`job_fair_keys`); then priority and age.
- `NOTIFY` on enqueue gives sub-second pickup; polling (`PollInterval`) is the fallback. Each host listens on a channel with one connection, shared by all its worker loops and bus subscriptions. A reaper returns expired leases and sets aside jobs that used their last lease (`MaximumLeases`).
- A completed job's row is deleted; a dead one moves to `job_dead_letters`. The owning module keeps the job's history in its own record. A stopping worker gives jobs back with `ReleaseAsync`, uncounted.
- The **bus** keeps durable subscriptions and one delivery row per subscription and event; handlers in any host share a subscription.
- Brokers planned for larger deployments (`queue.nats`, `queue.rabbitmq`, WP-9.6) carry only `{ jobId, queue, fairKey }`; the job row stays authoritative.

The job worker framework in `PrismRag.Infrastructure/Jobs` serves the queues a host is configured for (`PrismRag:Jobs:Queues:<queue>:Concurrency`; the Development worker serves `ingestion` with concurrency 1). The worker restores the trace context from the envelope's `traceparent` routing value.

## Search index and index generations

*Designed — the record layout and generations arrive with WP-3.3 and WP-3.12.*

Records are grouped into **collections by vector dimension and metric**, shared by all workspaces: `chunks_d{dimensions}` (for example `chunks_d1024`) and `memory_d{dimensions}`, created on first use through `EnsureCollectionAsync`. `CollectionName.Chunks(dimensions)` and `CollectionName.Memory(dimensions)` build the names, and `ChunkCollection.Spec` and `MemoryCollection.Spec` describe their fields. Isolation comes from the mandatory scope, not from one index per tenant (ADR-007). On PostgreSQL, `chunks_d{n}` is hash-partitioned on `workspace_id`, with row-level security, an HNSW index per partition and GIN indexes on the `tsvector` and on `metadata`.

A record has a deterministic `id` (hash of document id, generation, kind, ordinal, content hash), scope fields, `generation`, `kind` (`chunk`, `child`, `table`, `figure`, `summary`, `wiki`, `claim`, `tree_node`, `question`), text fields with lexical boosts (`text` 2, `title` 2, `keywords` 30 exact and 20 analysed, `questions` 20), rank features (`priority`, `tag_features`), `available`, positions, `vector` and optional `sparse` ([design 02 §5.2](../../../design/02-domain-and-data-design.md#52-record-schema)).

**Index generations** make re-indexing atomic (ADR-011). The relational store decides which generation is visible; the search store only holds records:

```mermaid
sequenceDiagram
    autonumber
    participant I as Index stage
    participant DB as documents row
    participant S as Search index
    I->>DB: indexing_generation = g+1 (joins the transition set)
    I->>I: wait guard delay (cache TTL + margin)
    I->>S: upsert records with generation g+1
    I->>DB: active_generation = g+1, indexing_generation = g (one transaction)
    I->>S: delete records with generation g
    I->>I: wait guard delay
    I->>DB: indexing_generation = null (leaves the transition set)
```

At query time, retrieval loads the transition set of the datasets in scope from a 2-second cache and discards any hit of a transition-set document whose generation is not active. Because a document stays in the set for longer than the cache lifetime on both sides of the switch, every query that could see two generations also knows which one is active.

**The index is a projection** (ADR-021). Each generation's `stage_results` points to the durable chunk file (`ws/{workspace}/doc/{document}/gen/{n}/chunks.jsonl.zst`), and `chunk_overrides` holds manual changes, so `prismrag admin search rebuild` can recreate the index, and store-to-store migration copies records with `ScanAsync` then `UpsertAsync`.

## Blob layout

`BlobKey` factories enforce this layout today ([`BlobKey.cs`](../../src/BuildingBlocks/PrismRag.Abstractions/Storage/BlobKey.cs)):

| Prefix | Content | Factory |
|---|---|---|
| `ws/{workspace}/cas/{sha256[0..2]}/{sha256}` | Uploaded originals, content-addressed | `BlobKey.ContentAddressed` |
| `ws/{workspace}/doc/{document}/gen/{n}/parsed.json.zst` | The parsed document | `BlobKey.ParsedDocument` |
| `ws/{workspace}/doc/{document}/gen/{n}/chunks.jsonl.zst` | Chunks with enrichment | `BlobKey.Chunks` |
| `ws/{workspace}/doc/{document}/img/{hash}.{ext}` | Images, thumbnails | `BlobKey.DocumentImage` |
| `ws/{workspace}/artifact/{artifact}/…` | Large artefact bodies | `BlobKey.Artifact` |
| `ws/{workspace}/run/{run}/…` | Run attachments, generated files, large state values | `BlobKey.Run` |
| `ws/{workspace}/tmp/{id}` | Resumable upload parts, test output (24 hours) | `BlobKey.Temporary` |
| `platform/models/{pack}/{file}` | Layout model packs | `BlobKey.ModelPack` |

On the file system (`storage.filesystem`) each key segment is an escaped directory and a blob is one file: content, then a trailer with key, media type, length, SHA-256 and metadata, written to a temporary file and renamed over the blob.

## Caching and migrations

Caching uses `HybridCache` (in-process, optional distributed level). Notable entries: model clients keyed by credential version; membership and permissions (60 s), evicted on every host at once by a `prismrag_membership` database notification rather than the bus, since a bus subscription reaches only one host of a consumer; runtime settings (5 min, evicted on `prismrag_settings`); the transition set (2 s); compiled workflows by definition hash ([design 02 §9](../../../design/02-domain-and-data-design.md#9-caching)).

Migrations run in a separate step (ADR-015): `PrismRag.Migrator` applies the EF Core migrations of `PrismRag.Infrastructure.Migrations.Postgres` (module by module: Infrastructure, Identity, Platform), then the plugins' SQL scripts, and records the version in `schema_info`. Hosts refuse a database with no version, an older version or a newer major version; a newer minor version is accepted, which allows rolling upgrades with expand-then-contract changes. `prismrag admin migrate` runs the migrator from the command line. See [Operate: database and migrations](../operate/database-and-migrations.md).

MySQL 8.4 is the relational tier 2 (WP-10.3): `PrismRag.Infrastructure.Migrations.MySql` holds an `Initial` migration per module generated from the same model, adapted by `MySqlModelCustomizer`, and the migrator applies it when `PrismRag:Database:Provider` is `MySql`. A change of the model therefore needs a migration in both assemblies: `MySqlModelTests` (unit tier) fails while a module's model and its MySQL snapshot differ. Add one with `dotnet ef migrations add <Name> --project src/BuildingBlocks/PrismRag.Infrastructure.Migrations.MySql --startup-project src/BuildingBlocks/PrismRag.Infrastructure.Migrations.MySql --context <Module>DbContext --output-dir Migrations/<Module>`, and call `EnableWorkspaceGuard` for a new workspace-owned table, as the PostgreSQL migration calls `EnableWorkspaceRls`. MySQL has no row-level security: the guard's triggers refuse writes of another workspace's rows, and the query filters keep reads to the workspace.

## Related

- [System overview](system-overview.md), [Security model](security-model.md), [Ingestion pipeline](ingestion-pipeline.md), [Retrieval pipeline](retrieval-pipeline.md)
- [Extending: port reference](../extending/port-reference.md) (search, blob, queue, bus, lease and secret ports)
- [Operate: database and migrations](../operate/database-and-migrations.md), [scaling and resilience](../operate/scaling-and-resilience.md)
- Specification: [design 02 — Domain and data design](../../../design/02-domain-and-data-design.md); ADR-007, ADR-008, ADR-011, ADR-021, ADR-022 in [design 09](../../../design/09-architecture-decision-records.md)
