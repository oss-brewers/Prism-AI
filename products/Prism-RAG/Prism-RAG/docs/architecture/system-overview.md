# System overview

**Level:** Intermediate → Advanced · **Status:** Built (phases C0 to C7, among them the single schema baseline, the index schema on every provider, the deployment assets and the requirement suites); not released: release 1.0 is prepared, and the release itself waits on the owner

## In short

Prism-RAG is one .NET 11 codebase divided into nine **modules** that talk to each other only through small contract projects. The same build runs as an **API host** and a **worker host**, and which background work each process does is chosen in configuration, so a small installation is one container and a large one scales each role apart. Everything outside the domain logic (search store, file storage, queue, parsers, strategies) is reached through a **port** and supplied by a **plugin**. Every model comes from **Prism Gateway**, which Prism-RAG carries in process. **PostgreSQL is the only service you must run.**

It is a backend and nothing more. The screens, assistants, agents, canvas, channels, accounts and workspaces with which the platform was built have left for the components of the suite that own them now ([The Prism AI suite](../Prism-AI/README.md)).

## What it is, and what it is not

| Prism-RAG owns | It does not own, and who does |
|---|---|
| Content: datasets, documents and their generations, chunks, metadata, access lists; connectors and their synchronisation | Any screen, the canvas, assistants, apps and channels: Prism AI Studio |
| Understanding content: parsing and layout analysis, chunking, enrichment, extraction | Users, sign-in and workspaces: Prism AI Studio, or the host's identity provider |
| Templates of six kinds (ingestion, extraction, compilation, retrieval, ontology, profile), the skills they name and the functions they call | An agent loop, tools, a sandbox: Prism-Agents. Agentic retrieval and skill scripts reach it through host interfaces |
| Compiled knowledge: trees, page indexes, graphs, communities, timelines, wikis | A run host and approvals: Prism AI Workflow. Prism-RAG runs no workflow |
| Retrieval: one pipeline, the strategies `hybrid`, `graph`, `corrective`, `agentic` and `sql`, citations, a stateless answer, evaluation | Model access, usage and cost: Prism Gateway, which Prism-RAG uses in process |
| Memory: messages, extracted items, forgetting | Conversations: the caller sends the history it wants an answer to consider |
| Its interfaces: the REST API under `/rag/v1`, the MCP server, the .NET, TypeScript and Python clients, the `prism-rag` tool | |

## Principles

From the [architecture](../../../design/architecture/prism-rag-architecture.md), section 3:

1. **Knowledge only.** A feature belongs here if it is about content: getting it in, understanding it, finding it, remembering it.
2. **Depend on contracts, not products.** Application code references ports. Only a composition root references a plugin.
3. **The database is the source of truth.** Jobs, runs, backlogs and schedules live in PostgreSQL. Brokers and caches accelerate and never own state.
4. **Stages are idempotent and keyed by their inputs.** A stage that ran with the same inputs is found and skipped.
5. **Tenant scope is ambient and enforced three times**: in the query, in the database's row-level security, and in the scope every search and blob call carries.
6. **Every answer can be checked.** Positions travel from the parser to the citation. A statement the sources do not support is found, and said.
7. **Templates configure; they do not program.** A template sets fixed stages. It has no branch and no loop.
8. **A model is asked, never obeyed.** Content is data. A function a model may call is deterministic and has no effect.
9. **Bounded by construction.** Every model-driven step has a limit on rounds, tokens and time, and reaching it returns what there is.
10. **Works alone.** With PostgreSQL and a model endpoint, and no other product of the suite, every strategy but `agentic` works.

## The modular monolith

A module is two projects: `PrismRag.<Module>` (domain, application logic, infrastructure and endpoints, all `internal`) and `PrismRag.<Module>.Contracts` (commands, queries, data contracts, events and the interfaces other modules may use).

| Module | Owns |
|---|---|
| **Knowledge** | Datasets, the file store, documents and their generations, chunks, metadata, tags, access lists, uploads, scanning |
| **Connectors** | Data sources, their links to datasets, sync runs |
| **Templates** | Templates of the six kinds, the skill library, the function catalogue |
| **Ingestion** | Ingestion runs and stages, the stage runner, the caches, index maintenance |
| **Compilation** | Artifacts and their edges, the backlog and its scheduler |
| **Retrieval** | The pipeline, the strategies, answers, citations, the toolset, evaluation |
| **Memory** | Memories, messages, extracted items, forgetting |
| **Access** | The caller's tenant and principal, API keys, grants |
| **Platform** | Settings, a tenant's limits, erasure and export, outbound webhooks, operations, status |

Building blocks below the modules: `PrismRag.SharedKernel` (identifiers, `Result<T>`, errors, paging), `PrismRag.Abstractions` (the ports and host interfaces), `PrismRag.Infrastructure` (persistence, tenancy, the outbox and inbox, jobs, plugin loading, the outbound guard, redaction, the API conventions, the model path), `PrismRag.ServiceDefaults` (telemetry, health) and `PrismRag.Plugins.Sdk`.

**Reference rules**, held by the architecture tests in [`tests/PrismRag.ArchitectureTests`](../../tests/PrismRag.ArchitectureTests) ([design 01](../../../design/design/01-solution-structure-and-conventions.md), section 3):

1. A module references another module only through its `Contracts` project.
2. No module references a plugin project. Only hosts and tests do.
3. `PrismRag.Abstractions` references only the shared kernel, `Microsoft.Extensions.AI.Abstractions`, `PrismAI.Gateway.Abstractions` and the `Microsoft.Extensions` abstraction packages.
4. Module dependencies form an acyclic graph: Knowledge depends on Access and Platform only; Templates on Knowledge; Ingestion on Knowledge and Templates; Compilation on Knowledge and Templates; Retrieval on Knowledge, Templates and Compilation's navigation contract; Memory on Templates; Connectors on Knowledge and Ingestion.
5. Domain types reference neither Entity Framework, ASP.NET Core nor a model client.
6. Cross-module effects travel as integration events through the outbox, unless a synchronous answer is needed.
7. No project references Microsoft Agent Framework, Prism-Agents or Prism AI Workflow.
8. No project constructs a provider's model client: a model is obtained from `IModelResolver`, implemented over Prism Gateway's `IModelGateway`.
9. Only the Retrieval module calls `ISearchIndex.SearchAsync`, save the Memory module for its own collections.

## Hosts and roles

| Host | Runs |
|---|---|
| `PrismRag.Api` | The REST API, the MCP server, event streams and uploads. May run every background role too |
| `PrismRag.Worker` | Background roles chosen by configuration; serves no public HTTP and refuses the role `api` |
| `PrismRag.ParserHost` | Native parsing for one worker, as a supervised child process |
| `PrismRag.Migrator` | Schema migrations and the built-in templates and skills, then exits; `--bootstrap <tenant>` makes a tenant's first API key |
| `prism-rag` | The command-line tool (`PrismAI.RAG.Cli`): datasets, sources, templates and skills, retrieval, administration |

| Setting | Values | Effect |
|---|---|---|
| `Prism:Rag:Host:Roles` | `api`, `ingestion`, `compilation`, `sync`, `scheduler`, or `all` | Which background services the process starts |
| `Prism:Rag:Jobs:Queues:<queue>:Concurrency` | integer | Parallel jobs of that queue (`ingestion`, `memory`, `connectors`, `webhooks`) in this process; a queue that is not named is not served |
| `Prism:Rag:Plugins:<Port>:Provider` | a provider key | Which plugin serves each infrastructure port ([Configuration and loading](../extending/configuration-and-loading.md)) |

The roles `runs` and `channels` of the platform are gone with what they served. Singleton work of the `scheduler` role (sync schedules, retention, partitions, the blob collector) is guarded by leases, so any number of instances may run it. In the Minimal profile the API host runs every role (`Roles = all`): one application container.

## The server package

The routes and the MCP server are not tied to the reference API host. `src/Server/PrismRag.Server` (package `PrismAI.RAG.Server`) holds the composition, so that another host — the suite's, or an application's own — can embed Prism-RAG ([L11](../../../design/low-level-design/L11-hosting-and-operations.md), section 2):

```csharp
builder.AddPrismRag(rag => rag.UsePlugins(catalog).UseBearerAndKeyAuthentication());
var app = builder.Build();
app.UsePrismRag();
app.MapPrismRagDescription();                      // /openapi/v1.json and Scalar at /scalar
app.MapPrismRag(PrismRagRouteGroups.All);          // or a subset, behind the host's policy
app.MapPrismRagMcp();                              // /mcp
```

`PrismRagBuilder` lets the host replace the defaults of five host interfaces: `UseAuthorizer<T>`, `UsePrincipalDirectory<T>`, `UseAuditSink<T>`, `UseAgenticRetriever<T>` and `UseSkillScriptRunner<T>`. `MapPrismRag(groups, authorizationPolicy)` serves only the route groups given (`Knowledge`, `Ingestion`, `Templates`, `Skills`, `Catalogue`, `Compilation`, `Graph`, `Retrieval`, `Tools`, `Evaluation`, `Memory`, `Sources`, `Access`, `Administration`, `External`). The reference host is exactly these calls, plus `AddPrismRagLegacyRoot()`, which answers the platform's old root `/api/v1` as `/rag/v1`. Since C7.3 the package `PrismAI.RAG.Server` and the engine's projects it references are packable, one `PrismAI.RAG.*` package per project; they are published with release 1.0 (C7.6). The guide is [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md).

## The parser host

Native code (PDF rendering, ONNX inference for layout, recognition and tables) runs only in `PrismRag.ParserHost`, a child-process pool for each ingestion worker. It speaks length-prefixed JSON over its standard streams, has time and memory limits, and is killed and restarted on a crash or hang, so that a bad document fails alone. See [Ingestion pipeline](ingestion-pipeline.md#the-parser-host).

## Deployment profiles

| | **Minimal** | **Standard** | **Scale** |
|---|---|---|---|
| Application | One container: the API host with every role | API ×2, workers ×2 | Each role on its own |
| Relational store | PostgreSQL | PostgreSQL, managed or highly available | The same, with a read replica |
| Search store | PostgreSQL: `pgvector` and full text | PostgreSQL, or Qdrant, Elasticsearch | A specialised store's cluster |
| Blob store | A local volume | Object storage | The same |
| Queue | PostgreSQL | PostgreSQL | NATS, RabbitMQ or Azure Service Bus |
| Models | Prism Gateway, in process | The same | The same, or its own host as one point of egress |

The Compose files (profiles minimal and standard), the Kubernetes assets and the images `prism-rag`, `prism-rag-parser`, `prism-rag-migrator` and `prism-rag-cli` were reworked for the context layer in work package C7.3. See [Deployment profiles](../operate/deployment-profiles.md).

## Technology stack

Pinned centrally in `Directory.Packages.props`. Highlights:

| Concern | Choice | Version |
|---|---|---|
| Runtime | .NET 11 (`net11.0`) | SDK 11.0.100 (`global.json`) |
| Web framework | ASP.NET Core minimal APIs; `Microsoft.AspNetCore.OpenApi`; Scalar | 11.0.x; 3.2.0 |
| Model abstractions | `Microsoft.Extensions.AI` | 11.1.0 |
| Model access | Prism Gateway (`PrismAI.Gateway`, its PostgreSQL stores and its provider packages) | 1.0.0 |
| MCP | `ModelContextProtocol`, `ModelContextProtocol.AspNetCore` | 2.4.0 |
| Relational | PostgreSQL 17, EF Core with the Npgsql provider, `pgvector` | 11.0.x |
| Tokenizers, ONNX | `Microsoft.ML.Tokenizers`; `Microsoft.ML.OnnxRuntime` (parser host only) | 3.0.0; 1.32.0 |
| Telemetry | OpenTelemetry (OTLP) | 1.21.0 |
| Tests | xUnit v3 on Microsoft.Testing.Platform, Testcontainers | 4.0.3, 4.17.0 |

No package of Microsoft Agent Framework is referenced: the context layer has no agent and no workflow.

## Cross-cutting concepts

| Concept | Approach |
|---|---|
| Tenant scope | The tenant and principal from the credential (API) or the job envelope (worker); EF Core query filters and PostgreSQL row-level security; a mandatory scope on every search and blob call |
| Errors | `Result<T>` with a typed `Error` in application code, mapped once to RFC 9457 problem details with a stable `code` and `retryable` |
| Transactions and events | A unit of work for each command; integration events written to the outbox in the same transaction |
| Time and identifiers | `TimeProvider` everywhere; time-ordered identifiers made in the application |
| Configuration | Options bound under `Prism:Rag:` for each module and plugin, validated at start-up; the old root `PrismRag:` is read by nothing |
| Telemetry | Activity sources `Prism.Rag.*` and the meter `Prism.Rag`; service name `prism-rag`; attributes `prism.tenant.id` and `prism.run.id` |

## Related

- [Architecture index](README.md) · [Domain and data](domain-and-data.md) · [Security model](security-model.md) · [Decisions](decisions.md)
- [Extending Prism-RAG](../extending/README.md) · [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)
- Design: [architecture](../../../design/architecture/prism-rag-architecture.md), [design 01](../../../design/design/01-solution-structure-and-conventions.md), [design 09](../../../design/design/09-api-hosting-and-operations.md), [L11](../../../design/low-level-design/L11-hosting-and-operations.md)
