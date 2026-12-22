# Suite architecture

**Level:** Intermediate → Advanced · **Status:** Partly available — each product's architecture as described is built where its own documentation says so; coupling over Prism-RAG's REST API works today for the routes that exist; Prism-RAG's runs on Prism Workflow are designed (WP-3.14, WP-3.15, WP-6.18; release R3)

## In short

Prism-RAG and Prism Workflow share one foundation (.NET 10, ASP.NET Core, and Microsoft Agent Framework's workflow engine) and keep separate responsibilities above it. Prism-RAG owns knowledge: content, its processing, retrieval, assistants and the meaning of an agent run. Prism Workflow owns process: keeping a workflow instance alive, gating its steps, and reacting to events. They meet at three seams: a workflow in Prism Workflow calling Prism-RAG's public API, an agent in Prism-RAG calling a Prism Workflow workflow, and Prism Workflow executing Prism-RAG's runs beneath the workflow host port. The first works today, the second needs no work package, and the third is designed for release R3.

## The suite in layers

```mermaid
flowchart TB
    subgraph Experience["Experience"]
        Web["prismrag-web<br/>React: chat, datasets, canvas, admin"]
        CLI["prismrag CLI"]
        CP["Prism Workflow control plane<br/>Razor Pages: dashboard, catalogue,<br/>instance graph, approval queue"]
    end
    subgraph APIs["Public interfaces"]
        RAGAPI["Prism-RAG API /api/v1<br/>+ OpenAI-compatible /openai/v1, MCP (designed)"]
        FLAPI["Prism Workflow HTTP API<br/>/workflows, /instances, /approvals, /events, /dsl"]
    end
    subgraph Products["Product logic"]
        RAG["Prism-RAG modules<br/>Identity · Platform · Models · Knowledge · Ingestion · Compilation<br/>Retrieval · Conversations · Agents · Memory · Connectors · Channels"]
        FL["Prism Workflow runtime<br/>registry · dispatcher · runner · executors · gates<br/>event history · broker · DSL · audit records"]
    end
    subgraph Foundation["Shared foundation"]
        MAF["Microsoft Agent Framework workflows<br/>(one pinned version: 1.28.0)"]
        NET[".NET 10 · ASP.NET Core · OpenTelemetry"]
    end
    subgraph Infra["Infrastructure, behind ports and adapters"]
        PG[("PostgreSQL<br/>Prism-RAG: required")]
        Plug["Prism-RAG plugins: search stores, blob stores,<br/>queues, model providers, parsers, sandboxes"]
        FLInfra[("Prism Workflow adapters: SQL Server stores,<br/>Redis, RabbitMQ; in-memory by default")]
    end
    Web --> RAGAPI
    CLI --> RAGAPI
    CP --> FLAPI
    RAGAPI --> RAG
    FLAPI --> FL
    RAG --> MAF
    FL --> MAF
    MAF --> NET
    RAG --> PG
    RAG --> Plug
    FL --> FLInfra
```

Both products follow the same three habits, which is what makes them combinable:

| Habit | In Prism-RAG | In Prism Workflow |
|---|---|---|
| **Every dependency is replaceable** | Ports with plugin implementations, each certified by a conformance kit (`TCK-…`) | Store interfaces, each held to a runnable contract of the `OssBrewers.Prism.Workflows.Testing` package |
| **The interface is the API** | The web client uses only the public, versioned API | The control plane reaches the runtime only through the HTTP API |
| **The framework is used, not rebuilt** | Agents, ingestion pipelines and canvases compile to Agent Framework workflows; no engine of its own | Workflows are Agent Framework workflows; the runtime adds durability, gates and history around them |

## Who owns what

The governing rule comes from Prism Workflow's own embedding design: *the embedding host owns the definitions, the tenants and the database; Prism Workflow owns the run.*

| Concern | Prism-RAG | Prism Workflow |
|---|---|---|
| Content, chunks, indexes, citations | Owns | — |
| Model providers and the model registry | Owns, behind `IChatClient` and `IEmbeddingGenerator` | Calls models from its `LlmExecutor`, with cost and drift signals |
| Users, workspaces, roles, API keys | Owns | Knows a tenant per request (`X-Tenant-Id` or the `tenant_id` claim) |
| What a workflow *means*: agent canvas, its version, quotas, the public run record | Owns (`WorkflowRunService`, the `runs` table) | — |
| Keeping a run *alive*: leases, recovery, event history, pending requests | The built-in host `workflowhost.inprocess` (designed, R1) | Its runtime, when selected as the host (designed, R3) |
| Approval gates: quorum, expiry, escalation, segregation of duties, per-tenant policy | Approval nodes in a canvas (designed, R3) | Owns |
| Business events between services | Outbox and event bus inside the platform | Topic broker: start on a message, park until one arrives |
| Operations interface for runs | Run API and views (designed, R3) | Control plane and instance API |

## The three seams

```mermaid
flowchart LR
    subgraph RAG["Prism-RAG"]
        Agents["Agents module<br/>WorkflowRunService"]
        Port["IWorkflowHost port"]
        InProc["workflowhost.inprocess<br/>(built-in, PostgreSQL)"]
        Tool["HTTP tool or canvas node"]
        API["Prism-RAG REST API"]
        Agents --> Port
        Port --> InProc
        Agents --> Tool
    end
    subgraph FL["Prism Workflow"]
        WF["Prism Workflow workflow<br/>(C# or JSON DSL)"]
        Http["http or custom node"]
        FLAPI["Prism Workflow HTTP API"]
        Runtime["Prism Workflow runtime"]
        WF --> Http
    end
    Http -- "① calls, with an API key" --> API
    Tool -- "② starts or signals a workflow" --> FLAPI
    Port -- "③ workflowhost.prismworkflow (R3)" --> Runtime
```

| Seam | What it is | Status | Coupling |
|---|---|---|---|
| **① Prism Workflow calls Prism-RAG** | A Prism Workflow workflow reaches Prism-RAG's REST API with an API key, through the DSL's `http` node (with `allowedHosts`) or a custom node built on the [.NET client](../guide/apis-sdks-and-cli.md) | Works today for the routes that exist (accounts, workspaces, keys, settings, audit); retrieval and chat routes arrive with R1 | Loose: HTTP only; versions of the two products are independent |
| **② Prism-RAG calls Prism Workflow** | An agent's tool or canvas node starts a Prism Workflow workflow, signals it, or reads its state over Prism Workflow's HTTP API | No work package yet. ADR-028 keeps it as worth doing; Prism-RAG's HTTP and MCP tools are designed for R3 | Loose: HTTP only |
| **③ Prism Workflow hosts Prism-RAG's runs** | Prism Workflow's runtime executes Prism-RAG's agent, ingestion and compilation runs beneath the `IWorkflowHost` port, on PostgreSQL stores in Prism-RAG's database | Designed: probe WP-3.14, port WP-3.15, provider WP-6.18 (release R3), selected by configuration | Tight: one process, one pinned Agent Framework version, shared database and tenancy. See [Prism Workflow as Prism-RAG's workflow host](prism-workflow-as-workflow-host.md) |

Seams ① and ② let the products run anywhere, at any version. Seam ③ trades that independence for one record of runs and one operations surface.

## Deployment topologies

### Side by side (works today)

Each product runs its own hosts and keeps its own data. Prism Workflow calls Prism-RAG over HTTPS.

```mermaid
flowchart LR
    subgraph RAGDeploy["Prism-RAG deployment"]
        Api["PrismRag.Api"] --- Worker["PrismRag.Worker"]
        Api --- PGR[("PostgreSQL")]
        Worker --- PGR
    end
    subgraph FLDeploy["Prism Workflow deployment"]
        Svc["Prism.Workflows.Service<br/>API + control plane"] --- SQL[("SQL Server")]
        Svc --- Bus["Redis or RabbitMQ<br/>(optional)"]
    end
    Svc -- "HTTPS, Bearer prismrag_… key" --> Api
```

- Prism-RAG uses its [deployment profiles](../operate/deployment-profiles.md) (minimal, standard, scale), all on PostgreSQL.
- Prism Workflow runs its reference host or its container image `ghcr.io/oss-brewers/prism-workflow`; with no connection strings it uses in-memory stores, which suit development only.
- Each keeps its own identities: Prism Workflow holds a Prism-RAG API key scoped to the workspace it works in (`datasets:read`, `chat:use`, …).

### Embedded (designed, R3)

Prism Workflow's runtime runs inside Prism-RAG's hosts as the workflow host plugin. There is no second deployment and no second database.

```mermaid
flowchart LR
    subgraph Hosts["Prism-RAG hosts"]
        Api2["PrismRag.Api<br/>interactive starts"]
        Runs["PrismRag.Worker, role runs<br/>Prism Workflow dispatcher and sweepers"]
    end
    subgraph DB["PostgreSQL (one database)"]
        Platform[("platform schemas<br/>runs, checkpoints, …")]
        Flow[("schema prism_workflow<br/>instances, events, approvals, …<br/>workspace_id under row-level security")]
    end
    Api2 --> Platform
    Api2 --> Flow
    Runs --> Platform
    Runs --> Flow
    Ops["Operators"] -. "optional: /internal/prism-workflow" .-> Api2
```

## Tenancy and identity

| Prism-RAG | Prism Workflow | When Prism Workflow hosts Prism-RAG's runs (designed) |
|---|---|---|
| Workspace | Tenant | The workspace id is the instance's tenant |
| Run (`runs` row, run id) | Instance | The run id is the instance's idempotency key, so a run is found by its id in Prism Workflow's instance interface |
| Agent definition version | Workflow name and version | Resolved on demand from Prism-RAG's definitions, not registered at start-up |
| Row-level security on every workspace-owned table (ADR-022) | Tenant-scoped queries | Prism Workflow's tables carry `workspace_id` under the same row-level policy |
| Workspace roles (owner, admin, editor, viewer) | Approver principals and groups on a gate | Gate policies set per workspace outside the canvas (capability `ApprovalPolicies`) |

## Security

- **Side by side:** each product authenticates its own callers. Prism Workflow calls Prism-RAG with a scoped API key, sent as a bearer token over HTTPS; Prism-RAG accepts credentials only over HTTPS outside development. Prism Workflow's `http` node enforces an egress allow-list (`allowedHosts`, and `WorkflowHost:Egress` host-wide).
- **Embedded:** Prism Workflow's records fall under Prism-RAG's workspace isolation, migrations and audit, and no Prism Workflow HTTP route is exposed unless an operator maps its instance interface. See the [security model](../architecture/security-model.md).

## Observability and operations

| Signal | Prism-RAG | Prism Workflow |
|---|---|---|
| Traces and metrics | OpenTelemetry through the service defaults, exported to the configured collector | OpenTelemetry middleware |
| Run history | Public run events, projected from the host's events (designed) | Durable, gap-free event log per instance, with server-sent events and `Last-Event-ID` catch-up |
| Model calls | Usage metering per model and workspace (designed, R1) | `llm.completed` per call: model, tokens, cost, latency, finish reason; a cost-drift signal |
| Audit | Hash-chained, append-only audit log of privileged actions (built) | Audit records per workflow: plan, input and output sections |
| Health | `/health/live`, `/health/ready` | `/health/live`, `/health/ready` |

## Related

- [The Prism AI Suite](README.md) · [The offering](offering.md) · [Prism Workflow as Prism-RAG's workflow host](prism-workflow-as-workflow-host.md)
- [System overview](../architecture/system-overview.md) · [AI runtime](../architecture/ai-runtime.md) · [Security model](../architecture/security-model.md) · [Deployment profiles](../operate/deployment-profiles.md)
- Design: [plugin architecture §7.7](../../../design/03-plugin-architecture.md), [AI runtime §6.7](../../../design/04-ai-runtime-agent-framework.md), [ADR-028](../../../design/09-architecture-decision-records.md#adr-028--the-workflow-host-is-a-port-prism-workflow-is-an-optional-provider)
- Prism Workflow: [README](https://github.com/oss-brewers/Prism-Workflow#readme), [Embedding Prism Workflow](https://github.com/oss-brewers/Prism-Workflow/blob/master/docs/wiki.md#embedding-prism-workflow)
