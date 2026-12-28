# 01 — Solution Structure and Conventions

Which projects make up Prism-RAG as the context layer, what each may reference, and the rules its code follows. The starting point is the solution in `products/Prism-RAG/Prism-RAG`, a modular monolith of twelve modules; this document is what it becomes.

## 1. Layout

```
products/Prism-RAG/Prism-RAG/
  PrismRag.slnx
  src/
    BuildingBlocks/   PrismRag.Abstractions, PrismRag.Infrastructure, PrismRag.Infrastructure.Migrations.Postgres,
                      PrismRag.Plugins.Sdk, PrismRag.ServiceDefaults, PrismRag.SharedKernel
    Modules/          Knowledge, Templates, Ingestion, Compilation, Retrieval, Memory, Connectors, Access, Platform
    Plugins/          Analysis, Parsing, Processing (Chunking, Enrichment, Compilation, Functions), Retrieval (Strategies, Tools),
                      Search, Storage, Messaging, Cache, Secrets, Scanning, Connectors, WebSearch
    Hosts/            PrismRag.Api, PrismRag.Worker, PrismRag.ParserHost, PrismRag.Migrator, PrismRag.Cli
    Server/           PrismRag.Server
    Clients/          PrismRag.Client, prismrag-client-ts, prismrag-client-python
  tests/
  build/, deploy/, docs/
```

Projects and namespaces keep the prefix `PrismRag.`, as the suite decided for names that exist (simplification plan, SU-6). Package identifiers are `PrismAI.RAG.*`.

## 2. Projects

| Project | Package | State | Content |
|---|---|---|---|
| `PrismRag.SharedKernel` | in `PrismAI.RAG.Abstractions` | Stays | Results, errors, identifiers, domain base types |
| `PrismRag.Abstractions` | `PrismAI.RAG.Abstractions` | Changed | The ports. Gains the template, strategy, function and host interfaces. Loses the sandbox, channel and model-provider ports |
| `PrismRag.Infrastructure` | in `PrismAI.RAG` | Changed | Persistence, tenancy, jobs, outbox, the parser host protocol, plugin loading, the outbound guard, redaction, telemetry. No longer references the Identity, Platform or Models contracts |
| `PrismRag.Infrastructure.Migrations.Postgres` | in `PrismAI.RAG` | Changed | One baseline for each context (C7.1); the schema `prism_rag` waits for the database tiers ([L02](../low-level-design/L02-database.md), section 1.1) |
| `PrismRag.Plugins.Sdk` | `PrismAI.RAG.Plugins.Sdk` | Stays | The plugin base and its template |
| `PrismRag.Knowledge` + `.Contracts` | in `PrismAI.RAG` | Stays | Datasets, files, documents, generations, chunks, metadata, tags, access lists |
| `PrismRag.Templates` + `.Contracts` | in `PrismAI.RAG` | New | Templates, the skill library, the function catalogue |
| `PrismRag.Ingestion` + `.Contracts` | in `PrismAI.RAG` | Changed | The stage runner in place of canvas pipelines |
| `PrismRag.Compilation` + `.Contracts` | in `PrismAI.RAG` | Changed | Template groups become compilation templates; the communities compiler |
| `PrismRag.Retrieval` + `.Contracts` | in `PrismAI.RAG` | Changed | Strategies, answers; the citation registry arrives from `PrismRag.AI` |
| `PrismRag.Memory` + `.Contracts` | in `PrismAI.RAG` | Changed | Extraction runs on a template; deletion by user |
| `PrismRag.Connectors` + `.Contracts` | in `PrismAI.RAG` | Stays | Data sources, links, sync |
| `PrismRag.Access` + `.Contracts` | in `PrismAI.RAG` | New | The caller, API keys, grants. Replaces Identity |
| `PrismRag.Platform` + `.Contracts` | in `PrismAI.RAG` | Changed | Settings, limits, lifecycle, webhooks, status. Loses audit, usage, sandbox administration |
| `PrismRag.Server` | `PrismAI.RAG.Server` | New | The route groups and the MCP server, lifted out of the API host so that another host can map them |
| `PrismRag.Api`, `PrismRag.Worker`, `PrismRag.ParserHost`, `PrismRag.Migrator` | images | Changed | The hosts |
| `PrismRag.Cli` | `PrismAI.RAG.Cli` | Changed | The tool `prism-rag`: knowledge commands only |
| `PrismRag.Client` | `PrismAI.RAG.Client` | Changed | Generated from the description of the whole API |
| `PrismRag.Conformance` | `PrismAI.RAG.Conformance` | Changed | The kits that remain, and the new ones |

| Gone | To |
|---|---|
| Modules Agents, Conversations, Channels, Identity; `PrismRag.AI/Canvas`; `PrismRag.Plugins.Nodes`; `PrismRag.Plugins.Channels`; the tool plugins other than retrieval; `src/Web/prismrag-web` | Prism AI Studio |
| Module Models and `Plugins/Models/*` | Deleted. Prism Gateway has their successors |
| `PrismRag.AI/Agents`, `PrismRag.Abstractions.Agents`, `Plugins/Sandbox/*`, `PrismRag.SandboxExecutor`, `Adapters/*` | Deleted. Prism-Agents has their successors |
| `PrismRag.AI/Runs`, `Plugins/WorkflowHost/*` | Deleted. Ingestion no longer needs a run host |
| `PrismRag.AI/Context` | `PrismAI.Agents.PrismRag`, in Prism-Agents |
| `PrismRag.Infrastructure.Migrations.MySql` | Deleted |

`PrismRag.AI` no longer exists.

As built in C7.3, "in `PrismAI.RAG`" is not one package: the engine ships one package for each project, `PrismAI.RAG.<name>` (`PrismAI.RAG.SharedKernel`, `PrismAI.RAG.Infrastructure`, `PrismAI.RAG.Knowledge`, `PrismAI.RAG.Knowledge.Contracts` and so on), which `PrismAI.RAG.Server` depends on ([L11](../low-level-design/L11-hosting-and-operations.md), section 2). The images are `prism-rag` (the API host), `prism-rag-parser` (the worker host), `prism-rag-migrator` and `prism-rag-cli`.

## 3. Reference rules

Held by architecture tests, as today.

| # | Rule | State |
|---|---|---|
| 1 | A module references another module only through its `Contracts` project | Stays |
| 2 | No module references a plugin project. Only hosts and tests do | Stays |
| 3 | `PrismRag.Abstractions` references `PrismRag.SharedKernel`, `Microsoft.Extensions.AI.Abstractions`, `PrismAI.Gateway.Abstractions`, the `Microsoft.Extensions` abstraction packages, and base class library packages | Changed: the gateway's abstractions are added |
| 4 | Dependencies between modules form the acyclic graph below | Changed: a smaller graph |
| 5 | Domain types reference neither Entity Framework, ASP.NET Core nor a model client | Stays |
| 6 | Cross-module effects travel as integration events through the outbox, unless a synchronous answer is needed | Stays |
| 7 | No project references a package of Microsoft Agent Framework, of Prism-Agents or of Prism AI Workflow | New |
| 8 | No project constructs a provider's model client. A model is obtained from `IModelResolver`, which is implemented over `IModelGateway` | Changed: was "from the model resolver" of the Models module |
| 9 | Only the Retrieval module calls `ISearchIndex.SearchAsync`, save the Memory module for its own collections | Stays |
| 10 | `PrismRag.Infrastructure` references no module's contracts | New |

![The module graph. An arrow is a reference to the target's contracts project](images/module-graph.svg)

*Figure 1. The module graph. An arrow is a reference to the target's contracts project.*

Two contracts keep the graph one-directional where the natural call goes the other way, as today: the Knowledge module declares `IDocumentLifecycle` and `IChunkIndexer`, which the Ingestion module implements; and `INavigationService` is declared in `PrismRag.Abstractions`, implemented by Compilation and consumed by Retrieval.

## 4. Module shape

Two projects each, unchanged: `PrismRag.<Module>` holds `Domain`, `Application`, `Infrastructure` and `Endpoints`, all internal; `PrismRag.<Module>.Contracts` holds commands, queries, data contracts, events and the interfaces other modules may use.

A module's endpoints are route groups that `PrismRag.Server` maps. They take the host's authorisation policy, so that a host other than `PrismRag.Api` can expose a subset.

## 5. Conventions

| Topic | Convention | State |
|---|---|---|
| Results | `Result<T>` with a typed `Error`. Exceptions are for defects. A port failure that may pass is a `TransientPortException` | Stays |
| Errors over HTTP | RFC 9457 problem details with a stable code, field errors, a trace identifier and `retryable`. A model refusal carries Prism Gateway's code unchanged | Changed: `retryable`, and the gateway's codes |
| Tenancy | The tenant is ambient. No repository takes it from its caller. A query filter, then row-level security, then a mandatory scope on search and blob calls | Stays; "workspace" in code is the tenant |
| Identifiers | Time-ordered and opaque | Stays |
| Time | UTC; an injected clock; PostgreSQL's microsecond precision respected when comparing | Stays |
| Configuration | Under `Prism:Rag:`. Validated at start-up. The old root `PrismRag:` is not read: nothing was released under it | Changed |
| Telemetry | Sources and meters `Prism.Rag.<Area>`; metrics `prism.rag.<area>.<name>`; attributes `prism.tenant.id`, `prism.run.id`, `prism.session.id` | Changed |
| Content in telemetry | None by default | Stays |
| Large data | Moves by reference: a blob key, never a body, in a job, an event or a stage hand-off | Stays |
| Analyzers | All rules, warnings as errors; a suppression in `.editorconfig` with its reason | Stays |
| Tests | Written first. Deterministic: `PrismAI.Gateway.Testing` stands in for every model | Changed: the gateway's testing package replaces the platform's fakes |

## 6. Configuration root

| Key | Meaning |
|---|---|
| `Prism:Rag:Host:Roles` | `api`, `ingestion`, `compilation`, `sync`, `scheduler`, or `all` |
| `Prism:Rag:Host:Concurrency:<role>` | Parallel jobs for the role in this process |
| `Prism:Rag:Plugins:<port>:Provider` | Which plugin implements a port |
| `Prism:Rag:Access:*` | Token validation, the claims that carry tenant, subject, groups and roles; key settings |
| `Prism:Rag:Models:*` | The features' default targets: which route or default a stage uses when a template names none |
| `Prism:Rag:Ingestion:*`, `:Compilation:*`, `:Retrieval:*`, `:Memory:*`, `:Templates:*` | Each module's options |
| `Prism:Rag:Limits:*` | A deployment's defaults for a tenant's limits |
| `Prism:Gateway:*` | Prism Gateway's own, bound by the host and not copied |

## 7. Versions

| | Version | Rule |
|---|---|---|
| .NET | 11 | The suite's. The platform is on .NET 10 today |
| `Microsoft.Extensions.AI` | The version Prism Gateway needs | — |
| Microsoft Agent Framework | None | Rule 7 |
| PostgreSQL | 16 or later, with `pgvector` | As today |
| EF Core, Npgsql, ASP.NET Core | Those of .NET 11 | — |

Exact numbers stay where the as-built documents keep them: `Directory.Packages.props`, and the bootstrap work package.
