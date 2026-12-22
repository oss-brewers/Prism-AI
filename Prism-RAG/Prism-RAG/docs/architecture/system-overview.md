# System overview

**Level:** Intermediate → Advanced · **Status:** Partly available — the solution structure, both hosts with role selection, the migrator, the CLI skeleton, the application model, the web shell and two of the twelve modules (Identity, Platform) exist; the other ten modules, the parser host's protocol and the deployment profiles arrive with later phases

## In short

Prism-RAG is one .NET 10 codebase divided into twelve **modules** that talk to each other only through small contract projects. The same build runs as an **API host** and a **worker host**, and which background jobs each process does is chosen in configuration, so a small installation is one container and a large one scales each role apart. Everything outside the domain logic (search store, file storage, queue, models, parsers) is reached through a **port** and supplied by a **plugin**, and **PostgreSQL is the only service you must run**. Agents and pipelines execute on Microsoft Agent Framework rather than an engine of Prism-RAG's own.

## Architectural drivers

The requirements that constrain the architecture most, in priority order ([design 01 §1](../../../design/01-architecture-overview.md#1-architectural-drivers)):

| # | Driver | Consequence |
|---|---|---|
| D1 | Every external dependency and processing step is swappable | Ports and plugins everywhere, capability negotiation, conformance kits |
| D2 | Agent and workflow execution on Microsoft Agent Framework | No bespoke engine; canvases and pipelines compile to framework workflows |
| D3 | Tenant isolation by construction | Workspace scope in the ambient context, enforced in the data layer and again in the database |
| D4 | Durable long-running work | The database is the system of record for jobs and checkpoints; stages idempotent and resumable |
| D5 | Small to start, large to grow | One mandatory dependency; role-selectable hosts; optional specialised stores |
| D6 | Answers users can verify | Positions carried from parser to citation; structured citations; evaluation gates |
| D7 | Hard documents | Layout analysis, with native components isolated in a child process |
| D8 | Enforced engineering quality | Deterministic model fakes, recorded sessions, conformance kits, gates in CI |
| D9 | Operable by a .NET team | Standard hosting, configuration, health, telemetry and deployment tooling |

## What changes versus the reference implementation

The product's functional scope was derived by analysing an existing open-source platform, which the specifications call *the reference implementation*. Prism-RAG is a re-architecture for .NET, not a translation, and there is no wire compatibility (ADR-026). The main changes, each motivated by an observation of the reference's source ([design 01 §2](../../../design/01-architecture-overview.md#2-what-changes-versus-the-reference-implementation)):

| # | Area | Prism-RAG design |
|---|---|---|
| C1 | Agent and workflow engine | Microsoft Agent Framework provides the graph engine, checkpoints, human-in-the-loop, agents and multi-agent orchestration, instead of a hand-built runtime of about 89,000 lines; Prism-RAG writes adapters (ADR-002) |
| C2 | Model access | `Microsoft.Extensions.AI` contracts plus narrow capability interfaces and a few protocol-family plugins, instead of about 104 driver types behind one wide interface with run-time "not supported" stubs (ADR-003) |
| C3 | Search store abstraction | A typed `ISearchIndex` port with a portable query and filter model, declared capabilities and fallbacks, and a conformance kit (ADR-005, ADR-007) |
| C4 | Queues | Generic `IJobQueue` and `ILeaseProvider`; the database schedules, brokers are optional transports (ADR-008) |
| C5 | Footprint | PostgreSQL only for the minimal profile, instead of five services before the first document (ADR-006) |
| C6 | Process composition | Dependency injection with one composition root per host and validated options, instead of process-wide singletons in a fixed order (ADR-004) |
| C7 | Native build | Managed code by default; native components only inside a supervised child process; `dotnet build` is the build (ADR-012) |
| C8 | Secrets at rest | Hashed API keys and embed tokens; envelope-encrypted provider secrets (ADR-014) |
| C9 | API style | Resource-oriented API, RFC 9457 problem details, one host, administration as a role-gated area (ADR-013) |
| C10 | Tenancy in the search store | Shared indexes split by embedding dimension with a mandatory workspace filter, not indexes per tenant (ADR-007) |
| C11 | Schema migration | A separate migrator step with a schema version check (ADR-015) |
| C12 | Quality gates | Coverage, mutation, conformance, architecture and retrieval-quality gates fail the build (ADR-018) |
| C13–C15 | Blobs, configuration, editions | Stream-based blob store with ranged reads and content addressing; no default credentials; one build, optional capabilities as plugins and feature flags |

## Principles

1. **Depend on contracts, not products.** Application code references ports; only composition roots reference plugins.
2. **The framework runs the graph.** Anything shaped like steps, branches, loops, pause and resume is an Agent Framework workflow.
3. **The database is the source of truth.** Jobs, runs, checkpoints and schedules live in PostgreSQL; brokers and caches accelerate but never own state.
4. **Workspace scope is ambient and mandatory**, enforced twice.
5. **Stages are idempotent and resumable.**
6. **Large data moves by reference.** Messages and checkpoints carry handles to blobs, never document bodies.
7. **Untrusted by default.** Document content, model output and tool results are data, never instructions or markup.
8. **Deterministic tests first.**
9. **One way to do each thing**: one error model, one pagination style, one configuration mechanism, one logging pattern.
10. **Stable packages in the core.** Preview dependencies only in optional adapters behind Prism-RAG's own ports.

## System context and containers

```mermaid
flowchart TB
    subgraph Clients
        WEB[prismrag-web<br/>React single-page app]
        CLI[prismrag CLI]
        DEV[Programs<br/>REST, OpenAI-compatible, MCP]
    end
    subgraph Hosts["One build, several processes"]
        API[PrismRag.Api<br/>REST, SSE, auth, static web client;<br/>may also run worker roles]
        WRK[PrismRag.Worker<br/>roles: ingestion, compilation, sync,<br/>runs, channels, scheduler]
        PH[PrismRag.ParserHost<br/>child process for native parsing]
        MIG[PrismRag.Migrator<br/>applies schema, then exits]
    end
    subgraph Ports["Ports, served by plugins"]
        DB[(PostgreSQL<br/>relational store)]
        SI[(Search index)]
        BS[(Blob store)]
        JQ[(Job queue, event bus, leases)]
        SEC[(Secret store)]
    end
    EXT[(Model endpoints, MCP servers,<br/>data sources, messaging platforms)]
    WEB --> API
    CLI --> API
    DEV --> API
    API --> DB & SI & BS & JQ & SEC
    WRK --> DB & SI & BS & JQ & SEC
    WRK --> PH
    MIG --> DB
    API --> EXT
    WRK --> EXT
```

| Container | Responsibility | In code today |
|---|---|---|
| `PrismRag.Api` | All inbound HTTP: management API, streaming chat and runs, OpenAI-compatible API, MCP server, webhooks, authentication, the web client's static files | Yes: Identity and Platform endpoints, `GET /api/v1/system/info`, `/health/live`, `/health/ready`, OpenAPI |
| `PrismRag.Worker` | Background roles selected by configuration; serves no public HTTP | Yes: roles, the job worker and the outbox dispatcher |
| `PrismRag.ParserHost` | Native parsing work for one worker, restarted on fault | A placeholder that exits with code 64; its protocol arrives with WP-5.1 |
| `PrismRag.Migrator` | Applies relational migrations and plugin schemas, records the version, exits | Yes (WP-1.1) |
| `prismrag` | Administration and scripting client | Skeleton: `auth`, `workspace`, `key`, `admin bootstrap`, `admin migrate`, `admin status`, `admin config explain` (WP-1.12) |
| `PrismRag.AppHost` | The Aspire application model: PostgreSQL (with `pgvector`), the migrator, both hosts and the web dev server, for local development | Yes |
| `prismrag-web` | Browser client; talks only to the public API | The web shell (WP-1.12) |

## The modular monolith

A module is two projects: `PrismRag.<Module>` (domain, application logic and infrastructure, all `internal`) and `PrismRag.<Module>.Contracts` (public commands, queries, DTOs, events). Other modules may reference only the contracts project (ADR-004).

| Module | Owns | Publishes | In code |
|---|---|---|---|
| **Identity** | Users, workspaces, memberships, invitations, roles, API keys, embed tokens, sessions | `IWorkspaceContext`, `IPermissionService`, user and workspace queries, membership events | Yes |
| **Platform** | Settings, feature flags, audit log, usage aggregation, quotas, admin operations, outbound webhooks | `IAuditLog`, `IQuotaService`, `ISettings` | Settings, audit, operations, system info |
| **Models** | Provider catalogue and instances, model registry, defaults, groups, usage metering, rate limits | `IModelResolver` | Phase 2 |
| **Knowledge** | Datasets, file manager, documents, generations, chunk management, metadata, tags | Dataset and document commands, `IChunkStore` | Phase 3 |
| **Ingestion** | Pipeline definitions, ingestion runs and stages, parse and embedding caches | `IIngestionService` | Phase 3 |
| **Compilation** | Templates, artefacts, compile backlog and scheduler | Artefact and navigation queries | Phase 7 |
| **Retrieval** | Query analysis, retrieval pipeline, ranking, citations, evaluation sets | `IRetrievalService`, `ICitationService` | Phase 4 |
| **Conversations** | Chat assistants, conversations, messages, feedback, search apps | Completion commands, conversation queries | Phase 4 |
| **Agents** | Agent definitions and versions, node and tool catalogue, runs and events, sessions, triggers, MCP registrations, tool credentials | Run commands, run event stream, catalogue queries | Phases 3 and 6 |
| **Memory** | Memories, messages, extracted items | `IMemoryService` | Phase 7 |
| **Connectors** | Data sources, links, sync runs and checkpoints | Sync commands and events | Phase 8 |
| **Channels** | Channel configuration, platform sessions | Channel events | Phase 8 |

Building blocks below the modules: `PrismRag.SharedKernel` (ids, `Result<T>`, errors, paging), `PrismRag.Abstractions` and `PrismRag.Abstractions.Agents` (the ports), `PrismRag.Infrastructure` (persistence, tenancy, outbox and inbox, jobs, plugin loader, API conventions), `PrismRag.AI` (the Agent Framework integration, empty until Phase 3), `PrismRag.ServiceDefaults` (telemetry, health), `PrismRag.Plugins.Sdk`.

**Dependency rules**, enforced by the architecture tests in [`tests/PrismRag.ArchitectureTests`](../../tests/PrismRag.ArchitectureTests) (NFR-MNT-006):

1. A module references other modules only through their `*.Contracts` project.
2. No module references a plugin project; only hosts and test projects do.
3. `PrismRag.Abstractions` references only the shared kernel, `Microsoft.Extensions.AI.Abstractions` and the four `Microsoft.Extensions` abstraction packages whose types the plugin builder exposes.
4. Module dependencies form an acyclic graph (for example Conversations → Retrieval → Knowledge; Agents → Retrieval, Models, Memory).
5. Domain types never reference Entity Framework, ASP.NET Core or Agent Framework types.
6. Cross-module side effects travel as integration events through the outbox, unless a synchronous answer is required.

## Hosts and roles

| Setting | Values | Effect |
|---|---|---|
| `PrismRag:Host:Roles` | `api`, `ingestion`, `compilation`, `sync`, `runs`, `channels`, `scheduler`, or `all`; a list or a comma-separated string | Which background services the process starts. The API host always has `api` and may add roles; the worker with no roles listed runs every background role, and refuses `api` |
| `PrismRag:Jobs:Queues:<queue>:Concurrency` | integer | Parallel jobs of that queue in this process (the code's setting; the design writes `PrismRag:Host:Concurrency:<role>`) |
| `PrismRag:Plugins:<Port>:Provider` | a provider key | Which plugin serves each infrastructure port ([Configuration and loading](../extending/configuration-and-loading.md)) |

An unknown role stops the host with a message that lists the valid ones. Singleton responsibilities of the `scheduler` role (sync schedules, compile backlog, retention purges, lease reaping) are guarded by leases, so any number of instances may run it. In the minimal profile the API host runs every role in-process (`Roles = all`), giving one application container.

Both hosts share their set-up through `AddPrismRagHost` ([`HostServiceCollectionExtensions.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Hosting/HostServiceCollectionExtensions.cs)): roles, secret redaction, tenancy, persistence (with the schema-version check), plugins (with the readiness check), the dispatcher, outbox and event consumers, the job worker, graceful shutdown and the heartbeat.

## The parser host

Native code (PDF rendering through PDFium, ONNX inference for layout, OCR and tables) runs only in `PrismRag.ParserHost`, a child process pool per ingestion worker, speaking length-prefixed JSON over standard streams, with time and memory limits, killed and restarted on a crash or hang so that a bad document fails alone (ADR-012). Designed — WP-5.1 (R2); see [Ingestion pipeline](ingestion-pipeline.md#the-parser-host).

## Deployment profiles

| | **Minimal** | **Standard** | **Scale** |
|---|---|---|---|
| Purpose | Evaluation, small teams, edge | Departments, most production use | Large corpora, many workspaces |
| Application | 1 container (`PrismRag.Api`, roles = all) | `PrismRag.Api` ×2, `PrismRag.Worker` ×2 | API and each worker role scaled independently on Kubernetes |
| Relational store | PostgreSQL | PostgreSQL (managed or HA) | PostgreSQL HA with a read replica |
| Search store | PostgreSQL (`pgvector` and full text) | PostgreSQL, or Qdrant or Elasticsearch | Qdrant, Elasticsearch, OpenSearch or Azure AI Search |
| Blob store | Local volume | S3-compatible or Azure Blob | Same |
| Queue | PostgreSQL | PostgreSQL | NATS JetStream, RabbitMQ or Azure Service Bus |
| Cache and leases | In-process + PostgreSQL | Redis or Valkey | Redis or Valkey cluster |
| Sandbox | Optional | Container sandbox | Remote executor pool |
| Upper bound | about 1 M chunks | about 5 M chunks on PostgreSQL; more with a specialised store | 100 M chunks |

**Status.** Today the system runs locally through the Aspire application model (`PrismRag.AppHost`), which starts PostgreSQL, runs the migrator to completion, then starts both hosts and the web client's dev server, passing the plugins' connection strings and blob root as environment variables. The Docker Compose files of the minimal and standard profiles arrive with WP-4.12 (R1) and WP-9.7 (R3), specified in [`implementation/13-docker-compose.md`](../../../implementation/13-docker-compose.md); Kubernetes assets with WP-9.7. See [Operate: deployment profiles](../operate/deployment-profiles.md) and [Getting started: run locally](../getting-started/run-locally.md).

## Technology stack

Pinned centrally in `Directory.Packages.props` and the root `package.json`; the authority is [design 01 §10](../../../design/01-architecture-overview.md#10-technology-stack) and [implementation 00 §4](../../../implementation/00-solution-structure-and-bootstrap.md). Highlights:

| Concern | Choice | Version |
|---|---|---|
| Runtime, language | .NET 10 (LTS), C# 14 | SDK 10.0.4xx (`global.json` pins 10.0.400) |
| Web framework | ASP.NET Core minimal APIs; `Microsoft.AspNetCore.OpenApi` (OpenAPI 3.1), Scalar | 10.0.x; 3.2.0 |
| Validation | FluentValidation | 12.2.0 |
| Orchestration | Aspire (AppHost, test host, Kubernetes publisher) | 17.0.0 |
| Resilience, caching | `Microsoft.Extensions.Http.Resilience`, `Microsoft.Extensions.Caching.Hybrid` | 11.0.1 |
| Feature flags | `Microsoft.FeatureManagement.AspNetCore` | 4.8.0 |
| Telemetry | OpenTelemetry (OTLP) | 1.21.0 |
| CLI | `System.CommandLine`, Spectre.Console | 3.0.0, 0.57.2 |
| Agents and workflows | `Microsoft.Agents.AI`, `.Abstractions`, `.Workflows`, `.Workflows.Generators`, `.Harness` | 1.28.0 (stable) |
| Model abstractions | `Microsoft.Extensions.AI` | 11.0.1 |
| Host abstractions | `Microsoft.Extensions.*` abstractions the plugin builder exposes | 11.0.0 |
| MCP | `ModelContextProtocol`, `ModelContextProtocol.AspNetCore` | 2.4.0 |
| Tokenizers | `Microsoft.ML.Tokenizers` | 3.0.0 |
| ONNX inference | `Microsoft.ML.OnnxRuntime` (parser host only) | 1.32.0 |
| Relational | PostgreSQL 17, EF Core, Npgsql provider, Npgsql | 10.0.x |
| Search (default) | `pgvector` ≥ 0.8 and `tsvector` | — |
| PDF | PdfPig; PDFium via `PDFtoImage` | —; 5.4.0 |
| Office, HTML, Markdown, email | `DocumentFormat.OpenXml`, NPOI, AngleSharp, Markdig, MimeKit | 3.5.1, 2.8.1, 1.10.5, 1.6.0, 5.0.0 |
| Web client | React, TypeScript (strict), Vite, Fluent UI React, `react-router`, TanStack Query | 19.3.1, 6.0.3, 8.3.8, 9.75.2, 8.5.2, 5.108.4 |
| Canvas | `@xyflow/react` with `@dagrejs/dagre` | 13.0.3, 3.1.3 |
| API clients | `openapi-typescript` with `openapi-fetch`; Kiota for `PrismRag.Client` | 7.13.0, 0.17.0; 2.2.0 |
| Tests | xUnit v3 on Microsoft.Testing.Platform (`xunit.v3.mtp-v2`), AwesomeAssertions, NSubstitute, Testcontainers, WireMock.Net, Verify, Playwright, NetArchTest, Stryker.NET, Vitest | 4.0.3, 9.6.0, 6.2.0, 4.17.0, 2.32.0, 33.7.2, 1.65.1, 1.4.5, 5.1.0, 5.1.1 |

TypeScript is 6.0.3 rather than 7 because the TypeScript 7 package no longer ships the JavaScript compiler API that `typescript-eslint` and `openapi-typescript` need. Mandatory dependencies are permissively licensed (ADR-024).

## Cross-cutting concepts

| Concept | Approach |
|---|---|
| Workspace scope | `IWorkspaceContext` set by authentication (API) or the job envelope (worker); EF Core query filters and PostgreSQL row-level security; mandatory scope in search and blob ports |
| Errors | `Result<T>` with a typed `Error` (code, kind, message, metadata) in application code, mapped once to problem details; exceptions only for defects |
| Transactions and events | Unit of work per command; integration events written to the outbox in the same transaction |
| Time and ids | `TimeProvider` everywhere; UUID version 7 ids generated in the application |
| Configuration | Options bound per module and per plugin, validated at start-up |
| Telemetry | Activity sources and meters per module and plugin under `PrismRag.*`; OTLP export when `OTEL_EXPORTER_OTLP_ENDPOINT` is set |

## Related

- [Architecture index](README.md), [Domain and data](domain-and-data.md), [Security model](security-model.md), [Decisions](decisions.md)
- [Extending: the plugin model](../extending/README.md)
- [Getting started: what is Prism-RAG](../getting-started/what-is-prism-rag.md), [core concepts](../getting-started/core-concepts.md); [Contributing: repository layout](../contributing/repository-layout.md); [Current status](../current-status.md)
- Specification: [design 01 — Architecture overview](../../../design/01-architecture-overview.md), [design README](../../../design/README.md); ADR-001 to ADR-006, ADR-012, ADR-024, ADR-026
