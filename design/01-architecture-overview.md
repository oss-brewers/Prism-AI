# 01 — Architecture Overview

## 1. Architectural drivers

The requirements that most constrain the architecture, in priority order.

| # | Driver | Source | Architectural consequence |
|---|---|---|---|
| D1 | Every external dependency and processing step is swappable | FR-EXT-001…008 | Ports and plugins everywhere; capability negotiation; conformance kits |
| D2 | Agent and workflow execution on Microsoft Agent Framework | Constraint, G2 | No bespoke graph or agent engine; canvases and pipelines compile to framework workflows |
| D3 | Tenant isolation by construction | NFR-SEC-001 | Workspace scope in the ambient context, enforced in the data layer and again in the database |
| D4 | Durable long-running work | NFR-AVAIL-003, FR-AGT-043, FR-ING-006 | Database as system of record for jobs and checkpoints; idempotent, resumable stages |
| D5 | Small to start, large to grow | NFR-PORT-002…004 | One mandatory dependency; role-selectable hosts; optional specialised stores |
| D6 | Answers users can verify | FR-CHAT-007…008, NFR-QUAL | Positions carried from parser to citation; structured citations; evaluation gates |
| D7 | Hard documents | FR-PARSE-010, NFR-QUAL-007 | Layout analysis with native components isolated in a child process |
| D8 | Enforced engineering quality | NFR-MNT | Testability designed in: deterministic fakes for models, recorded model sessions, conformance kits, gates in CI |
| D9 | Operable by a .NET team | G4 | Standard hosting, configuration, health, telemetry and deployment tooling |

## 2. What changes versus the reference implementation

The reference implementation proves the feature set. The observations below come from reading its source; each motivates a design change. Rows are limited to observations verified in the code or its configuration.

| # | Area | Reference implementation (observed) | Limitation | Prism-RAG design |
|---|---|---|---|---|
| C1 | Agent and workflow engine | A hand-built runtime of roughly 89,000 lines: a superstep graph engine with channels and reducers, checkpoint savers, a ReAct agent loop, a middleware system, sub-agents, cancellation state machine, event log and replay | A large, critical subsystem to own, test and evolve; diverges from ecosystem tooling | **Microsoft Agent Framework** provides the graph engine (`WorkflowBuilder`, executors, supersteps), checkpoints (`CheckpointManager`, `ICheckpointStore`), human-in-the-loop (`RequestPort`), agents (`ChatClientAgent`), context providers, compaction, tool approval and multi-agent orchestration. We write only adapters. (ADR-002) |
| C2 | Model access | About 104 vendor driver types behind one wide interface (chat, streaming chat, embed, rerank, transcribe, speak, OCR, parse, list models, balance, check, tasks, decide). Unsupported operations are methods that return a "no such method" error — roughly 680 such stubs across about 70 driver files — and about 30 drivers derive from an OpenAI-compatible base | Fat interface, unsupported behaviour discovered only at run time, one more driver per vendor | `Microsoft.Extensions.AI` contracts (`IChatClient`, `IEmbeddingGenerator`) plus narrow capability interfaces; a few protocol-family plugins, with one **OpenAI-compatible** plugin covering the long tail by configuration. A provider implements only what it supports. (ADR-003) |
| C3 | Search store abstraction | One engine interface over untyped maps, with product-family conditionals in callers and a relational database handle passed through the search interface for metadata push-down | Leaky abstraction; adding a store means editing callers; no compile-time safety | Typed `ISearchIndex` port, portable filter and query model, declared **capabilities** with platform fallbacks, and a shared conformance kit. (ADR-005, ADR-007) |
| C4 | Queue abstraction | The message-queue interface carries feature-specific operations (a dedicated stream, consumer and lease API for one background feature) | Every new background feature widens the queue contract | Generic `IJobQueue` and `ILeaseProvider`; the database is the scheduling system of record and brokers are optional transports. (ADR-008) |
| C5 | Infrastructure footprint | Minimum deployment needs a relational database, a search engine, a Redis-compatible store, a message broker and object storage | Five services to run before the first document is indexed | **Minimal profile needs PostgreSQL only** (relational, vector and full-text search, queue, leases; blobs on the filesystem). Specialised services are opt-in plugins. (ADR-006) |
| C6 | Process composition | Roles run as goroutines or separate processes around process-wide singletons initialised in a fixed order | Hidden coupling, hard to test in isolation | Dependency injection with a single composition root per host, validated options, health-checked dependencies, role selection by configuration. (ADR-004) |
| C7 | Native build | The server links several native static libraries through CGO; a 77 KB build script and a specific linker version are required, and a mismatched linker yields a binary that hangs at start-up | Fragile build; native faults crash the whole server | Managed code by default. Native components (PDF rendering, ONNX inference) are NuGet packages used only inside a **supervised child process**. `dotnet build` is the build. (ADR-012) |
| C8 | Secrets at rest | API tokens are stored as plain primary-key values; model-provider keys are plain columns queried by value | A database read exposes working credentials | API keys and embed tokens stored as hashes with a lookup prefix; provider and connector secrets envelope-encrypted with keys outside the database. (ADR-014) |
| C9 | API style | Application errors return HTTP 200 with a code in an envelope; several aliased route families; internal-only operations exposed on the public router; administration is a separate service with its own port and login | Clients cannot rely on HTTP semantics; larger attack surface; two identity paths | Resource-oriented API, RFC 9457 problem details, one host, administration as a role-gated area, internal operations not routable. (ADR-013) |
| C10 | Tenancy in the search store | Index or table names are derived per tenant and, in the store-creation interface, per dataset | Index, shard and table counts grow with tenants and datasets | Shared indexes partitioned by embedding dimension with a mandatory workspace filter and routing; per-store strategy is a plugin detail. (ADR-007) |
| C11 | Schema migration | Applied automatically at start-up in the single-process mode | Start-up and migration failures are entangled; unsafe with several instances | A separate migrator step with a schema version check; hosts refuse an incompatible schema. (ADR-015) |
| C12 | Quality gates | Coverage is reported but project and patch status checks are disabled | Coverage can fall silently | Coverage, mutation, conformance, architecture and retrieval-quality gates fail the build. (ADR-018) |
| C13 | Blob handling | The storage interface reads and writes whole byte arrays | Memory grows with file size | Stream-based `IBlobStore` with ranged reads and content addressing. |
| C14 | Configuration | Default passwords and connection settings ship in a configuration file | Insecure defaults | No default credentials; secrets from a secret store or environment; options validated at start-up. |
| C15 | Editions | Enterprise behaviour is selected by build tags with stub files in the open tree | Two builds to keep working | One build; optional capabilities are plugins and feature flags. |

Design choices that go beyond the reference without a specific observed defect — atomic index generations, structured citations, embed tokens bound to one resource, an out-of-process parser, recorded-model-session testing — are recorded as ADRs in document 09.

## 3. Architecture principles

1. **Depend on contracts, not products.** Application code references ports in `PrismRag.Abstractions`; only composition roots reference plugins.
2. **The framework runs the graph.** Anything shaped like "steps, branches, loops, pause and resume" is an Agent Framework workflow.
3. **The database is the source of truth.** Jobs, runs, checkpoints and schedules live in PostgreSQL; brokers and caches accelerate but never own state.
4. **Workspace scope is ambient and mandatory.** No repository method takes a workspace id from its caller; it comes from the request or job context and is enforced twice.
5. **Stages are idempotent and resumable.** Every stage can run again with the same inputs and produce the same effects.
6. **Large data moves by reference.** Workflow messages and checkpoints carry handles to blobs, never document bodies.
7. **Untrusted by default.** Document content, model output and tool results are data, never instructions or markup.
8. **Deterministic tests first.** Every model-dependent behaviour is testable with deterministic fakes or recorded sessions.
9. **One way to do each thing.** One error model, one pagination style, one configuration mechanism, one logging pattern.
10. **Stable packages in the core.** Preview dependencies are confined to optional adapters behind our own ports.

## 4. System context

```mermaid
flowchart LR
    subgraph Users
        KE[Knowledge engineer]
        AB[Assistant builder]
        EU[End user]
        DEV[Application developer]
        OPS[Operator / administrator]
    end

    subgraph PrismRAG["Prism-RAG"]
        WEB[Web client]
        API[API host]
        WRK[Worker hosts]
    end

    KE --> WEB
    AB --> WEB
    EU --> WEB
    OPS --> WEB
    DEV -->|REST, OpenAI-compatible, MCP, CLI| API
    WEB -->|REST + SSE| API

    API --> MODELS[(Model endpoints\nchat, embedding, rerank, speech)]
    WRK --> MODELS
    WRK --> SOURCES[(Data sources\nstorage, wikis, mail, code, tickets)]
    WRK --> PARSERS[(Remote parser services)]
    API --> TOOLS[(Tool APIs and MCP servers)]
    WRK --> TOOLS
    CHAN[(Messaging platforms)] <--> WRK
    EXT[(External systems)] -->|agent webhooks| API
    API -->|outbound webhooks| EXT
    API --> IDP[(Identity providers)]
    API --> OTEL[(Telemetry backend)]
    WRK --> OTEL
```

## 5. Containers and stores

```mermaid
flowchart TB
    subgraph Hosts
        API["PrismRag.Api\nREST, SSE, OpenAI-compatible, MCP server,\nBFF auth, static web client"]
        WRK["PrismRag.Worker\nroles: ingestion, compilation, sync,\nruns, channels, scheduler"]
        PH["PrismRag.ParserHost\nchild process pool:\nPDF rendering, ONNX layout/OCR/table"]
        SBX["Sandbox\ncontainer or remote executor"]
        MIG["PrismRag.Migrator\nschema and index migrations"]
        CLI["prismrag CLI"]
    end

    subgraph Ports["Ports (plugins)"]
        DB[(Relational store\nPostgreSQL)]
        SI[(Search index\nPostgreSQL · Qdrant · Elasticsearch · OpenSearch · Azure AI Search)]
        BS[(Blob store\nfilesystem · S3 · Azure Blob · GCS)]
        JQ[(Job queue / event bus\nPostgreSQL · NATS · RabbitMQ · Azure Service Bus)]
        CA[(Cache / leases\nin-process · Redis/Valkey · PostgreSQL)]
        SEC[(Secret store\nData Protection · Key Vault · Vault)]
    end

    WEBC["prismrag-web\nReact single-page application"] --> API
    CLI --> API
    API --> DB & SI & BS & JQ & CA & SEC
    WRK --> DB & SI & BS & JQ & CA & SEC
    WRK --> PH
    WRK --> SBX
    API --> SBX
    MIG --> DB & SI
```

| Container | Responsibility | Scaling |
|---|---|---|
| `PrismRag.Api` | All inbound HTTP: management API, streaming chat and agent runs, OpenAI-compatible API, MCP server, webhooks, authentication, serving the web client | Stateless; scale on request rate and open streams |
| `PrismRag.Worker` | Background roles selected by configuration: `ingestion`, `compilation`, `sync`, `runs` (detached and resumed agent runs), `channels`, `scheduler` | Scale each role on its queue depth and age |
| `PrismRag.ParserHost` | Executes native parsing work for one worker; restarted on fault | One pool per ingestion worker |
| `PrismRag.Migrator` | Applies relational migrations and search-index definitions; exits | Run once per deployment step |
| `prismrag-web` | Browser client (React, TypeScript); talks only to the public API | Static assets served by the API host |
| `prismrag` | Administration and scripting client | — |

In the minimal profile, `PrismRag.Api` hosts all worker roles in-process (`Roles = all`), which gives a single application container.

## 6. Module structure

Prism-RAG is a **modular monolith**: one deployable codebase divided into modules that own their data and expose a small contract. A module is two projects — `PrismRag.<Module>` (domain, application logic and infrastructure, all `internal`) and `PrismRag.<Module>.Contracts` (public commands, queries, DTOs, events) — and other modules may reference only the contracts project.

```mermaid
flowchart TB
    subgraph Hosts
        Api[PrismRag.Api]
        Worker[PrismRag.Worker]
    end

    subgraph Modules
        Identity
        Models[Models\nmodel gateway]
        Knowledge[Knowledge\ndatasets, files, documents, chunks]
        Ingestion
        Compilation
        Retrieval
        Conversations[Conversations\nassistants, search apps]
        Agents
        Memory
        Connectors
        Channels
        Platform[Platform\nsettings, audit, usage, admin]
    end

    subgraph BuildingBlocks["Building blocks"]
        AI[PrismRag.AI\nAgent Framework integration]
        Infra[PrismRag.Infrastructure\nEF Core, outbox, tenancy, caching]
        Abs[PrismRag.Abstractions\nports]
        SK[PrismRag.SharedKernel]
    end

    Api --> Modules
    Worker --> Modules
    Conversations --> Retrieval
    Conversations --> Models
    Agents --> Retrieval
    Agents --> Models
    Agents --> Memory
    Agents --> Knowledge
    Retrieval --> Knowledge
    Retrieval --> Models
    Ingestion --> Knowledge
    Ingestion --> Models
    Compilation --> Knowledge
    Compilation --> Models
    Connectors --> Knowledge
    Connectors --> Ingestion
    Channels --> Conversations
    Channels --> Agents
    Memory --> Models
    Knowledge --> Models
    Modules --> Identity
    Modules --> Platform
    Modules --> AI
    Modules --> Infra
    AI --> Abs
    Infra --> Abs
    Abs --> SK
```

| Module | Owns | Publishes (contracts) |
|---|---|---|
| **Identity** | Users, workspaces, memberships, invitations, roles, API keys, embed tokens, sessions | `IWorkspaceContext`, `IPermissionService`, user and workspace queries, membership events |
| **Models** | Provider catalogue, provider instances, model registry, default models, model groups, usage metering, rate limits | `IModelResolver` (returns `IChatClient`, `IEmbeddingGenerator`, `IReranker`, …), usage events |
| **Knowledge** | Datasets, file manager, documents, document generations, chunk management, metadata, tags | Dataset and document commands and queries, `IChunkStore` (chunk read/write over the search index), `IDatasetCatalog` (the readable datasets and the document names retrieval needs), document events |
| **Ingestion** | Pipeline definitions and versions, ingestion runs and stages, parse cache, embedding cache | `IIngestionService` (start, cancel, retry), run events |
| **Compilation** | Compilation templates and groups, artifacts, compilation backlog and scheduler | Artifact queries, navigation and claim queries, compile commands |
| **Retrieval** | Query analysis, retrieval pipeline, ranking, citation attribution, evaluation sets | `IRetrievalService`, `ICitationService` |
| **Conversations** | Chat assistants, conversations, messages, feedback, search apps, completion orchestration | Completion commands, conversation queries |
| **Agents** | Agent definitions and versions, node and tool catalogue, runs, run events, sessions, triggers, MCP registrations, tool credentials, skill spaces and their index (WP-10.6) | Run commands, run event stream, catalogue queries |
| **Memory** | Memories, messages, extracted items, forgetting | `IMemoryService` (write, search) |
| **Connectors** | Data sources, credentials, links, sync runs and checkpoints | Sync commands, sync events |
| **Channels** | Channel configuration, platform sessions, runtime status | Channel events |
| **Platform** | System settings, feature flags, audit log, usage aggregation, quotas, admin operations, outbound webhooks | `IAuditLog`, `IQuotaService`, `ISettings` |

**Dependency rules** (enforced by architecture tests, NFR-MNT-006):

1. A module references other modules only through their `*.Contracts` project.
2. No module references a plugin project. Only hosts and test projects do.
3. `PrismRag.Abstractions` references only `PrismRag.SharedKernel`, `Microsoft.Extensions.AI.Abstractions`, the four `Microsoft.Extensions` abstraction packages whose types the plugin builder exposes (dependency injection, configuration, hosting, health checks) and base class library packages.
4. Dependencies between modules form the acyclic graph above.
5. Domain types never reference Entity Framework, ASP.NET Core or Agent Framework types.
6. Cross-module side effects travel as integration events through the outbox, not as direct calls, unless a synchronous answer is required.

## 7. Runtime views

### 7.1 A chat turn (Naive mode)

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as API host
    participant CV as Conversations
    participant R as Retrieval
    participant M as Models (gateway)
    participant S as Search index
    participant L as Chat model

    C->>A: POST /assistants/{id}/completions (stream)
    A->>CV: StartCompletion (workspace scope from credential)
    CV->>CV: Load assistant, conversation, budget
    CV->>R: Retrieve(question, history, settings)
    R->>M: (optional) rewrite / keywords / translate
    R->>M: Embed query
    R->>S: Hybrid search (lexical + dense, filter, fusion)
    S-->>R: Candidates
    R->>M: (optional) rerank
    R-->>CV: Ranked passages with positions
    CV-->>C: event retrieval.completed
    CV->>L: Run ChatClientAgent (system prompt + passages + history)
    loop tokens
        L-->>CV: delta
        CV-->>C: event content.delta / reasoning.delta
    end
    CV->>R: Attribute citations (markers, then similarity fallback)
    CV-->>C: event citations, usage, message.completed
    CV->>CV: Persist message, references, usage (one transaction + outbox)
```

### 7.2 Document ingestion

```mermaid
sequenceDiagram
    autonumber
    participant A as API host
    participant K as Knowledge
    participant Q as Job queue
    participant W as Worker (ingestion)
    participant WF as Pipeline workflow
    participant P as Parser host
    participant M as Models
    participant S as Search index
    participant B as Blob store

    A->>B: Stream upload (content-addressed)
    A->>K: Create document (Pending)
    A->>Q: Enqueue ingestion run (same transaction via outbox)
    W->>Q: Lease job
    W->>WF: Run workflow with checkpoint manager
    WF->>P: Parse (file handle) 
    P-->>WF: Parsed document handle
    WF->>WF: Chunk
    WF->>M: Enrich (optional), Embed (batched, cached)
    WF->>S: Upsert chunks into new generation
    WF->>K: Activate generation (atomic switch)
    WF->>S: Delete previous generation
    W->>Q: Complete job
    Note over W,WF: Each stage checkpoints; a restarted worker resumes after the last completed stage
```

### 7.3 An agent run with human input

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant A as API host
    participant AG as Agents
    participant WF as Agent workflow
    participant CP as Checkpoint store

    C->>A: POST /agents/{id}/runs (stream)
    A->>AG: StartRun (published version)
    AG->>WF: Compile canvas → Workflow, RunStreamingAsync
    WF-->>C: run.started, node.started, content.delta…
    WF->>CP: Checkpoint at each superstep
    WF-->>AG: RequestInfoEvent (Await response node)
    AG-->>C: input.requested, run.suspended
    Note over AG,CP: Stream closes. No compute is held.
    C->>A: POST /agents/{id}/runs/{runId}/responses
    A->>AG: Resume
    AG->>CP: Load latest checkpoint
    AG->>WF: ResumeStreamingAsync + SendResponseAsync
    WF-->>C: node.completed … run.completed
```

## 8. Hosts and roles

One build, several ways to run it.

| Setting | Values | Effect |
|---|---|---|
| `PrismRag:Host:Roles` | `api`, `ingestion`, `compilation`, `sync`, `runs`, `channels`, `scheduler`, or `all` | Which background services the process starts. `PrismRag.Api` always serves HTTP and may add roles; `PrismRag.Worker` serves no public HTTP. |
| `PrismRag:Host:Concurrency:<role>` | integer | Parallel jobs for the role in this process |
| `PrismRag:Plugins:<port>:Provider` | plugin id | Which plugin implements each port |

**Singleton responsibilities** (`scheduler` role: sync schedules, compile backlog scanning, retention purges, lease reaping) are guarded by leases so that any number of instances may run the role safely.

## 9. Deployment profiles

| | **Minimal** | **Standard** | **Scale** |
|---|---|---|---|
| Purpose | Evaluation, small teams, edge | Departments, most production use | Large corpora, many workspaces |
| Application | 1 container (`PrismRag.Api`, roles = all) | `PrismRag.Api` ×2, `PrismRag.Worker` ×2 | API and each worker role scaled independently on Kubernetes |
| Relational store | PostgreSQL | PostgreSQL (managed or HA) | PostgreSQL HA with read replica |
| Search store | PostgreSQL (pgvector + full text) | PostgreSQL, or Qdrant / Elasticsearch | Qdrant, Elasticsearch, OpenSearch or Azure AI Search cluster |
| Blob store | Local volume | S3-compatible or Azure Blob | Same |
| Queue | PostgreSQL | PostgreSQL | NATS JetStream, RabbitMQ or Azure Service Bus |
| Cache and leases | In-process + PostgreSQL | Redis/Valkey | Redis/Valkey cluster |
| Sandbox | Optional | Container sandbox | Remote executor pool |
| Upper bound | ~1 M chunks | ~5 M chunks on PostgreSQL; more with a specialised store | 100 M chunks |

One Aspire application model (`PrismRag.AppHost`) describes the system for local orchestration and the end-to-end test host. The Scale profile ships as maintained Kustomize manifests (`deploy/kubernetes`: a base, a component for the layout model pack, and overlays for a production cluster and for a cluster on one machine; WP-9.7), and the Minimal and Standard profiles as maintained Docker Compose files with optional service profiles (search store, object storage, cache, broker, sandbox, observability); their specification is `../implementation/13-docker-compose.md`, and automated tests keep them valid and consistent with the application's options.

## 10. Technology stack

Versions were verified on NuGet on 2026-11-23. They are pinned centrally (`Directory.Packages.props`); WP-0.1 re-verifies and locks them.

**Versioning rule.** Packages that ship with the runtime (ASP.NET Core, Entity Framework Core and their providers) use the **10.0.x** servicing line to match `net10.0`. Independently versioned packages use the version listed.

### 10.1 Platform

| Concern | Choice | Version | Notes |
|---|---|---|---|
| Runtime, language | .NET 10 (LTS), C# 14 | SDK 10.0.4xx | .NET 11 (STS) reached GA on 2026-11-10; a non-blocking CI job builds against it for forward compatibility |
| Web framework | ASP.NET Core minimal APIs | 10.0.x | Built-in OpenAPI, validation, server-sent events |
| API description | `Microsoft.AspNetCore.OpenApi`, Scalar | 10.0.x, 3.2.0 | OpenAPI 3.1 |
| Validation | FluentValidation | 12.2.0 | Plus data-annotation validation on options |
| Orchestration | Aspire | 17.0.0 | AppHost, hosting integrations (including the JavaScript integration that runs the web client's dev server), test host. Not the Kubernetes publisher: the Scale profile's manifests are maintained, not generated (WP-9.7) |
| Resilience | `Microsoft.Extensions.Http.Resilience` (Polly 8) | 11.0.1 | Standard pipelines per named client |
| Caching | `Microsoft.Extensions.Caching.Hybrid` | 11.0.1 | In-process L1, optional distributed L2 |
| Feature flags | `Microsoft.FeatureManagement.AspNetCore` | 4.8.0 | |
| Password hashing | `BouncyCastle.Cryptography` (Argon2id) | 2.7.0 | MIT, no dependencies; the Identity module only (FR-ID-002, D-R1-08), the version MimeKit already brings |
| Telemetry | OpenTelemetry | 1.21.0 | OTLP exporter |
| CLI | `System.CommandLine`, Spectre.Console | 3.0.0, 0.57.2 | |

### 10.2 AI

| Concern | Choice | Version | Stability |
|---|---|---|---|
| Agents | `Microsoft.Agents.AI`, `.Abstractions` | 1.28.0 | Stable — core |
| Workflows | `Microsoft.Agents.AI.Workflows`, `.Workflows.Generators` | 1.28.0 | Stable — core |
| Agent presets | `Microsoft.Agents.AI.Harness` | 1.28.0 | Stable — used for agentic retrieval and deep agents |
| Provider bridges | `Microsoft.Agents.AI.OpenAI`, `.Anthropic` | 1.28.0 | Stable. The model plugins make the `IChatClient` the bridges wrap, from the provider SDKs' own `Microsoft.Extensions.AI` clients (WP-9.5), and reference no bridge |
| Declarative workflows | `Microsoft.Agents.AI.Workflows.Declarative` | 1.28.0 | Stable — optional import/export adapter |
| Workflow host (optional) | `PrismAI.Workflow` (Apache-2.0; MIT as Prism Flowline; dependencies `JsonSchema.Net` 7.3.4, `Microsoft.Agents.AI.Workflows` ≥ 1.28.0 and `Microsoft.Extensions.AI.Abstractions` ≥ 10.11.0, all MIT); `PrismAI.Workflow.Testing` for the plugin's store tests | 1.0.0 | Stable. The plugin `workflowhost.prismworkflow` (WP-6.18, R4, ADR-028). Referenced from source until 1.0.0 is on nuget.org: a clone of `oss-brewers/Prism-Workflow` beside the repository (`PrismWorkflowRoot` in `Directory.Build.props`), which the pipeline checks out at a pinned commit. 1.0.0 is Prism Flowline 1.1.1 renamed (`OssBrewers.Prism.Flowline`) and relicensed from MIT to Apache-2.0: new package IDs, namespaces and licence, no other change. 1.1.1 carried the fixes made after 1.1.0: a dispatcher that can be stopped after it is disposed, and thread-safe DSL schema validation |
| Hosting, A2A, AG-UI, DevUI, MCP skills, shell tools, Hyperlight | `Microsoft.Agents.AI.Hosting.*`, `.A2A`, `.Hosting.AGUI.AspNetCore`, `.DevUI`, `.Mcp`, `.Tools.Shell`, `.Hyperlight` | 1.28.0-preview / -alpha; the A2A and AG-UI adapters use `Microsoft.Agents.AI.Hosting.A2A.AspNetCore` and `.Hosting.AGUI.AspNetCore` 1.28.0-preview.261106.1 (WP-10.6) | **Preview — optional adapters only, never referenced by modules or hosts** |
| Model abstractions | `Microsoft.Extensions.AI` | 11.0.1 | Stable; resolved transitively from the agent packages |
| Host abstractions | `Microsoft.Extensions.DependencyInjection`, `.DependencyInjection.Abstractions`, `.Configuration`, `.Configuration.Abstractions`, `.Configuration.Binder`, `.Hosting.Abstractions`, `.Logging.Abstractions`, `.Diagnostics.HealthChecks.Abstractions` | 11.0.0 | Stable — the types the plugin builder exposes, and what the plugin loader binds settings and logs with |
| Evaluation | `Microsoft.Extensions.AI.Evaluation`, `.Quality`, `.Reporting` | 11.0.1 | Stable |
| Vector abstractions | `Microsoft.Extensions.VectorData.Abstractions` | 11.0.1 | Stable — used by the generic vector-data search plugin |
| Vector connectors | `CommunityToolkit.VectorData.*` (Qdrant, PgVector, AzureAISearch, InMemory, Redis, SqlServer, Weaviate, CosmosNoSql) | 1.0.x; pinned: `.InMemory` 1.0.1, `.PgVector` 1.0.2 (WP-10.3, built into `search.vectordata`; MIT, stable, built against `Microsoft.Extensions.VectorData.Abstractions` 10.8.2 and run on 11.0.1) | Stable |
| MCP | `ModelContextProtocol`, `ModelContextProtocol.AspNetCore` | 2.4.0 | Stable |
| Tokenizers | `Microsoft.ML.Tokenizers` (+ data packages) | 3.0.0 | Stable |
| ONNX inference | `Microsoft.ML.OnnxRuntime` | 1.32.0 | Stable — parser host only |
| Provider SDKs | `OpenAI` 2.15.0 · `Azure.AI.OpenAI` 2.1.0 · `Anthropic` 13.13.0 · `OllamaSharp` 5.5.2 · `Google.GenAI` 2.2.0 · `AWSSDK.Extensions.Bedrock.MEAI` 4.0.101.8 | | In model plugins. The Azure OpenAI plugin (WP-9.5) uses the `OpenAI` SDK on the resource's v1 API with `Azure.Identity` 1.21.0, so `Azure.AI.OpenAI` is pinned but not referenced |

**How the framework surface was verified.** Type and member names used in these documents were read from the framework source at tag `dotnet-1.16.0`, then checked against an extracted public-API inventory of the 1.22.0 core packages: all 47 types the design depends on are present, as are 42 of the 46 members checked. The remaining four (`ProvideAIContextAsync`, `StoreAIContextAsync`, `ProvideChatHistoryAsync`, `StoreChatHistoryAsync`) are protected override points, which a public inventory does not list; they are confirmed in the 1.16.0 source only. WP-0.6 has since compiled and run a probe against the pinned 1.28.0: every type and member is present, including those four, and the three behavioural findings it made are recorded in section 14 of design document 04.

### 10.3 Data and infrastructure plugins

| Concern | Default | Alternatives (plugins) |
|---|---|---|
| Relational | PostgreSQL 17 · EF Core 10.0.x · Npgsql provider 10.0.x · Npgsql 10.0.x (the queue plugin) | MySQL 8.4 (tier 2, WP-10.3: a migration assembly of its own generated from the same model; `Microting.EntityFrameworkCore.MySql` 10.0.14, MIT, the maintained fork of the Pomelo provider and the only permissively licensed MySQL provider built for EF Core 10, over `MySqlConnector` 2.6.2 (MIT), the version it asks for, while the SQL tool keeps 3.0.0; Oracle's `MySql.EntityFrameworkCore` is GPL and not used; the migrator only for now, see design document 02, section 10) · SQL Server: not offered, for the same reason as the SQL tool's below (`Microsoft.Data.SqlClient` 6.1 depends on `Microsoft.Data.SqlClient.SNI.runtime`, a native library under the Microsoft Software License Terms with distribution requirements, and on `Microsoft.Identity.Client.Broker`'s native interop under Microsoft's own licence) |
| Search | PostgreSQL: `pgvector` ≥ 0.8 + `tsvector` | Qdrant (`Qdrant.Client` 1.20.0) · Elasticsearch 9 and OpenSearch 3 (WP-10.3: their REST interfaces through the host's HTTP client factory, one query translation for both; the pinned `Elastic.Clients.Elasticsearch` 9.5.3 and `OpenSearch.Client` 2.3.0 are not used, see the deviations of WP-10.3) · Azure AI Search (WP-10.3: its REST interface through the host's HTTP client factory, with an API key or the host's Azure identity through `Azure.Identity`; `Azure.Search.Documents` is not used) · generic `Microsoft.Extensions.VectorData` bridge (WP-10.3: `CommunityToolkit.VectorData.InMemory` 1.0.1 and `CommunityToolkit.VectorData.PgVector` 1.0.2 built in; any other connector registered by the deployment) |
| Blob | Filesystem | S3-compatible (`AWSSDK.S3` 4.1.2) · Azure Blob (`Azure.Storage.Blobs` 12.30.2, with `Azure.Identity` 1.21.0 for a managed identity) · Google Cloud Storage (`Google.Cloud.Storage.V1` 5.1.0) — WP-9.6 |
| Queue / bus | PostgreSQL | NATS JetStream (`NATS.Net` 3.4.1) · RabbitMQ (`RabbitMQ.Client` 7.3.0, Apache-2.0 or MPL-2.0, taken under Apache-2.0) · Azure Service Bus (`Azure.Messaging.ServiceBus` 7.21.0) — WP-9.6; the jobs' rows stay in PostgreSQL |
| Cache / leases | In-process + PostgreSQL advisory locks | Redis/Valkey (`StackExchange.Redis` 3.4.35) — WP-9.6 |
| External databases (the SQL tool, WP-8.10) | PostgreSQL through `Npgsql` 10.0.x · MySQL and MariaDB through `MySqlConnector` 3.0.0 (MIT) | SQL Server: not shipped, because its driver's native network library is under Microsoft's proprietary licence terms |
| Secrets | ASP.NET Core Data Protection (keys in the database or a mounted volume) | Azure Key Vault (`Azure.Security.KeyVault.Keys` 4.10.2, `Azure.Security.KeyVault.Secrets` 4.11.1, MIT, with `Azure.Identity` 1.21.0) · HashiCorp Vault or OpenBao (its HTTP interface through the host's HTTP client factory) · AWS KMS and Secrets Manager (`AWSSDK.KeyManagementService` 4.1.0, `AWSSDK.SecretsManager` 4.1.1, Apache-2.0) — WP-10.3 |

### 10.4 Document processing

| Format | Library | Licence |
|---|---|---|
| PDF text, positions, outline | `PdfPig` 0.1.16 | Apache-2.0 |
| PDF rendering | PDFium via `PDFtoImage` 5.4.0 (PDFium build 152.0.7961 in the `bblanchon.PDFium` packages) | Apache-2.0 packages of a BSD-3 library / MIT |
| Layout, OCR, table models | ONNX models in a replaceable **model pack** (default: permissively licensed detection, recognition, layout and table-structure models) | Apache-2.0 models |
| DOCX, XLSX, PPTX | `DocumentFormat.OpenXml` 3.5.1 | MIT |
| DOC, XLS, PPT | DOC and PPT through readers of the platform's own on its compound-file reader; XLS through `ExcelDataReader` 3.9.0; optional converter sidecar for difficult legacy files | MIT |
| HTML | `AngleSharp` 1.10.5 | MIT |
| Markdown | `Markdig` 1.6.0 | BSD-2 |
| Email | `MimeKit` 5.0.0 (EML); MSG through the platform's own reader on the same compound-file reader | MIT |
| EPUB | `VersOne.Epub` 3.3.6 | Unlicense |
| Ecosystem reader (optional adapter) | `Microsoft.Extensions.DataIngestion.MarkItDown` 11.0.0-preview.1.26560.3, confined to `PrismRag.Plugins.Parsing.MarkItDown` | MIT |
| CSV | `CsvHelper` 34.1.0 | MS-PL / Apache-2.0 |
| Images | `SkiaSharp` 4.157.0, with `SkiaSharp.NativeAssets.Linux.NoDependencies` pinned at the same version: `PDFtoImage` 5.4.0 asks for 4.150.1 of it, and SkiaSharp 4.157.0 refuses to load that native library (found by WP-0.9) | MIT |
| Charset detection | `UTF.Unknown` 2.8.0 | MPL-1.1 / GPL-2 / LGPL-2.1 tri-licence (used under MPL) |
| CJK segmentation | No package: the `analysis.cjk` plugin segments Chinese itself over two data files compiled into it, the jieba word dictionary (MIT) and the OpenCC traditional-to-simplified character table (Apache-2.0). `jieba.NET` 0.42.2 was not taken (WP-5.14): it depends on `Newtonsoft.Json` 12.0.3, which has a published advisory, reads its dictionary from a folder beside the application, and has had no release since 2020 | MIT · Apache-2.0 (data) |
| Script sandbox for calculations | `Jint` 4.18.1 | BSD-2 |
| Canvas templates (prompt and message fields) | `Fluid.Core` 3.0.0, a Liquid implementation, run with an allow-list of filters, without the tags that read files, and with step, output, collection and time limits (WP-6.1); it brings `Parlot` 2.3.1 | MIT · BSD-3 (Parlot) |
| Schedules of connector links (five-field cron in a time zone) | `Cronos` 0.11.1 (WP-8.1) | MIT |

### 10.5 Web client

A React single-page application in TypeScript (ADR-016). Versions were verified on the npm registry on 2026-11-24 and are pinned by the committed lock file.

| Concern | Choice | Version |
|---|---|---|
| Framework and language | `react`, `react-dom`; `typescript` (strict) | 19.3.1; 6.0.3 (TypeScript 7 no longer ships the JavaScript compiler API that `typescript-eslint` and `openapi-typescript` are built on) |
| Build | `vite` with `@vitejs/plugin-react`; npm workspaces; Node.js 22.22.2 or later | 8.3.8; 6.3.0 |
| Components | Fluent UI React (`@fluentui/react-components`, `@fluentui/react-icons`) | 9.75.2; 2.0.347 |
| Routing | `react-router` | 8.5.2 |
| Server state / local state | `@tanstack/react-query` / `zustand` | 5.108.4 / 5.1.0 |
| API client | `openapi-typescript` (generated types) with `openapi-fetch`; `eventsource-parser` for streams | 7.13.0; 0.17.0; 4.1.3 |
| Forms | `@rjsf/core`, `@rjsf/utils` for schema-driven forms, with a Fluent theme and a schema validator of the web client's own: the library's Fluent theme needs a Fluent v0 package that does not support React 19, and its validator compiles each schema to code, which the content security policy forbids; `react-hook-form` with `zod` | 6.11.1; 7.92.0; 4.6.7 |
| Canvas | `@xyflow/react` with `@dagrejs/dagre` for automatic layout | 13.0.3; 3.1.3 |
| Markdown | `react-markdown`, `remark-gfm`, `remark-math`, `rehype-katex`, `rehype-sanitize`; `shiki`; `mermaid` | 10.1.0; 4.0.1; 6.0.0; 7.0.1; 6.0.0; 4.6.0; 12.3.0 |
| Document viewing | `pdfjs-dist` with an in-house highlight overlay | 6.5.438 |
| Code editing | `@monaco-editor/react` | 4.7.0 |
| Graph and charts | `cytoscape`; `recharts` | 3.35.0; 3.11.1 |
| Lists | `@tanstack/react-virtual` | 3.14.28 |
| Localisation | `i18next`, `react-i18next` | 27.2.6; 18.0.3 |
| Sanitising HTML previews | `dompurify` | 3.5.0 |
| Lint and format | `eslint` with `typescript-eslint`, `eslint-plugin-react-hooks`, `eslint-plugin-jsx-a11y`; `prettier` | 10.15.0; 8.74.0; 7.1.1; 6.10.2; 3.10.1 |

The .NET client library (`PrismRag.Client`, used by the CLI and by .NET integrators) is generated separately with Kiota 2.2.0 from the same OpenAPI description. The Python client (`prismrag-client`, WP-9.4) is generated in the release pipeline with OpenAPI Generator 7.17.0 (its `python` generator, Apache-2.0), run from the image `openapitools/openapi-generator-cli` pinned by digest in `build/tools.json`, from an OpenAPI 3.0 copy of the description; the generated package depends on `urllib3`, `pydantic`, `python-dateutil` and `typing-extensions` (MIT, Apache-2.0 or BSD, and the PSF licence of Python itself), within the ranges the generator writes. The npm package is published with npm 11.5.1, the first version with trusted publishing.

### 10.6 Testing and quality

| Concern | Choice | Version |
|---|---|---|
| Test framework and runner | xUnit v3 on Microsoft.Testing.Platform 2 (package `xunit.v3.mtp-v2`) | 4.0.3 |
| Coverage | `Microsoft.Testing.Extensions.CodeCoverage` + ReportGenerator | 18.12.0, 5.6.1 |
| Assertions, substitutes | AwesomeAssertions, NSubstitute | 9.6.0, 6.2.0 |
| Snapshots | Verify | 33.7.2 |
| Property-based | CsCheck | 5.0.1 |
| Containers | Testcontainers | 4.17.0 |
| HTTP fakes | WireMock.Net.Minimal | 2.32.0 |
| Full-system tests | `Aspire.Hosting.Testing` | 17.0.0 |
| Web unit and component tests | Vitest with `@vitest/coverage-v8`, React Testing Library, `user-event`, jsdom, Mock Service Worker, `axe-core` | 5.1.1; 16.3.3; 14.6.13; 31.0.1; 3.0.7; 4.14.1 |
| Browser tests | Playwright for .NET with `Deque.AxeCore.Playwright` | 1.65.1; 4.14.0 |
| Architecture tests | NetArchTest | 1.4.5 |
| Mutation testing | Stryker.NET | 5.1.0 |
| Benchmarks | BenchmarkDotNet | 0.15.8 |
| Time control | `Microsoft.Extensions.TimeProvider.Testing` | 11.0.1 |
| Deployment assets (WP-9.7) | YamlDotNet (the deployment tests); kubectl and its kustomize, kind with the node image `kindest/node` 1.37.0, kubeconform, KEDA (the test cluster's autoscaler); syft and Trivy (the images' bills of materials and scan) — all Apache-2.0 but YamlDotNet (MIT), pinned in `build/tools.json` | 18.1.1; 1.37.3, 0.33.0, 0.8.0, 2.21.1; 1.57.2, 0.77.0 |

Assertion and mocking libraries were chosen for permissive licences; libraries that moved to commercial licensing are not used.

## 11. Cross-cutting concepts

| Concept | Approach | Detail in |
|---|---|---|
| Workspace scope | `IWorkspaceContext` set by authentication middleware (API) or job envelope (worker); EF Core global query filters and PostgreSQL row-level security; mandatory filter in search queries | 02, 07 |
| Errors | `Result<T>` in application code with typed `Error` (code, kind, message, metadata); mapped once to problem details at the API edge; exceptions only for defects | 07 |
| Transactions and events | Unit of work per command; domain events collected and written to the outbox in the same transaction; dispatcher publishes to the bus | 02 |
| Time and identifiers | `TimeProvider` everywhere; UUID version 7 identifiers generated in the application | 02 |
| Configuration | Options classes bound per module and per plugin, validated at start-up, documented by generation | 07 |
| Resilience | Named resilience pipelines per outbound dependency (retry with jitter, timeout, circuit breaker, rate limiter, hedging where safe) | 07 |
| Telemetry | Activity sources and meters per module; generative-AI conventions through the framework's instrumentation | 07 |
| Localisation | Resource files per module for server messages; client resources per feature | 08 |
| Auditing | Interceptor-written audit columns; explicit audit records for security events | 02, 07 |

## 12. Quality attribute tactics

| Attribute | Tactics |
|---|---|
| **Extensibility** | Ports; capability negotiation; keyed service registration; conformance kits; plugin SDK; out-of-process extension through MCP and OpenAI-compatible endpoints |
| **Reliability** | Outbox; leased jobs with heartbeats; idempotent stages; workflow checkpoints; generation switch; dead-letter store; child-process isolation |
| **Performance** | Streaming end to end; token-aware batching; embedding and parse caches; hybrid cache; server-side fusion where available; lazy model loading; pooled inference sessions |
| **Scalability** | Stateless API; role-separated workers; per-workspace fair queuing; shared indexes with routing; backpressure by bounded channels and 429 |
| **Security** | Two-layer tenant isolation; policy-based authorization; hashed keys; envelope-encrypted secrets; SSRF guard; sandboxed code; sanitised rendering; allow-listed plugins |
| **Testability** | Deterministic fake model clients; recorded model sessions; in-memory plugins for every port; time abstraction; Aspire test host; golden files |
| **Operability** | Health endpoints; OpenTelemetry; persisted run timelines; runtime settings; explicit migrator; generated deployment assets |
| **Modifiability** | Module contracts; architecture tests; one composition root per host; preview dependencies quarantined |
