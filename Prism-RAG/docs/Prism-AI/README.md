# The Prism AI Suite

**Level:** Beginner → Intermediate · **Status:** Partly available — both products exist as separate repositories; Prism-RAG's platform core and Prism Workflow's workflow runtime are built, Prism-RAG's knowledge and agent features are designed, and running Prism-RAG's workflows on Prism Workflow is designed for release R3 (WP-6.18)

## In short

The Prism AI Suite is the name for two .NET products of the same owner used together: **Prism-RAG**, a self-hostable knowledge and agent platform, and **Prism Workflow**, a durable workflow runtime and host. Prism-RAG turns an organisation's documents into searchable, cited knowledge and runs assistants and agents over it. Prism Workflow runs long-lived, observable business workflows with approval gates, retries, checkpoints and event-driven triggers. Both are built on .NET 10 and Microsoft Agent Framework, so a workflow can call the knowledge platform today, and Prism-RAG's own agent runs are designed to be hosted on Prism Workflow, giving one operations surface for both.

The suite is not a third product: there is no suite installer, licence or repository. These pages describe how the two products divide the work, how they connect, and what each offers, with the status of every part.

## The two products

| | **Prism-RAG** | **Prism Workflow** |
|---|---|---|
| **What it is** | A knowledge and agent platform: ingestion, hybrid retrieval with citations, chat assistants, agents and canvas workflows | A workflow runtime and HTTP host for durable, observable workflow instances |
| **The question it answers** | "What does our content say, and where exactly does it say it?" | "Did this process run, who approved each step, and what happens if a server dies halfway?" |
| **Typical user** | Knowledge engineers, assistant builders, application developers, operators | Developers of business processes, operations teams, approvers |
| **Main ideas** | Workspace, dataset, document, chunk, retrieval, assistant, agent, run | Workflow definition and version, instance, executor node, approval gate, tenant, domain event |
| **Built on** | .NET 10, Agent Framework, `Microsoft.Extensions.AI`, ASP.NET Core, EF Core, React | .NET 10, Agent Framework 1.28.0 workflows, ASP.NET Core, Razor Pages control plane |
| **Must provide** | PostgreSQL | Nothing (in-memory stores); SQL Server, Redis or RabbitMQ for durable or distributed use |
| **Licence** | [Apache 2.0](../../../LICENSE) | MIT |
| **Source** | This repository | [oss-brewers/Prism-Workflow](https://github.com/oss-brewers/Prism-Workflow) |
| **Where it stands** | Platform core built (accounts, workspaces, keys, administration, plugins, hosts, CLI, web shell); knowledge, chat and agents designed, arriving from release R1 ([What works today](../current-status.md)) | Runtime, HTTP API, control plane, DSL, approvals, event broker and SQL Server stores built; the library was published to nuget.org as `OssBrewers.Prism.Flowline` up to 1.1.1; Prism Workflow 1.0.0 renames it `PrismAI.Workflow` (namespaces `Prism.Workflows`, Apache-2.0) |

```mermaid
flowchart LR
    subgraph Suite["Prism AI Suite"]
        direction LR
        RAG["<b>Prism-RAG</b><br/>knowledge, retrieval with citations,<br/>assistants, agents"]
        FL["<b>Prism Workflow</b><br/>durable workflows, approvals,<br/>event-driven pipelines"]
        RAG <-- "REST API, API keys (today)<br/>workflow host port (designed, R3)" --> FL
    end
    People["People: chat, review, approve"] --> RAG
    People --> FL
    Apps["Your applications"] --> RAG
    Apps --> FL
    RAG --> Models["Model providers"]
    FL --> Models
    RAG --> Content["Your content: files, wikis, mail, drives"]
    FL --> Systems["Your systems: ledgers, CRMs, ticketing"]
```

## What they offer together

Each product is complete on its own. Together they cover the path from *knowing* to *doing*:

| Need | Prism-RAG alone | Prism Workflow alone | Together |
|---|---|---|---|
| Answer a question from company documents, with citations | Yes (designed, R1) | No | Same as Prism-RAG |
| Run a business process with human approvals, quorum and expiry | Approval nodes in agent canvases (designed, R3) | Yes | A process in Prism Workflow asks Prism-RAG for the evidence a decision needs, then waits for an approver |
| Survive a crash in the middle of a long run | Built-in host on PostgreSQL (designed, R1) | Yes, with durable stores | Prism-RAG's runs on Prism Workflow's runtime (designed, R3) |
| See and operate every running workflow in one place | Prism-RAG's run API and run views (designed, R3) | Prism Workflow's control plane and instance API | Prism-RAG's runs visible by their run id in Prism Workflow's instance interface (built, R3; read only, for platform administrators) |
| Start work when something happens elsewhere | Triggers, connectors and webhooks (designed, R3 and R4) | Topic event broker: start on a message, or park until one arrives | A domain event in Prism Workflow starts a workflow that queries or updates Prism-RAG |
| Govern who may change a step | Workspace roles and audit log (built) | Per-tenant gate policies, locked floors, segregation of duties | Gate policies per Prism-RAG workspace (designed, R3) |

The [offering](offering.md) page lists every capability with its status.

## Read next

| You want to… | Read |
|---|---|
| See how the pieces fit, from the shared foundation to deployment | [Suite architecture](suite-architecture.md) |
| Know what each product does, and what works today | [The offering](offering.md) |
| Understand the planned deep integration, and decide on a workflow host | [Prism Workflow as Prism-RAG's workflow host](prism-workflow-as-workflow-host.md) |
| Learn Prism-RAG itself | [What is Prism-RAG?](../getting-started/what-is-prism-rag.md) · [System overview](../architecture/system-overview.md) |
| Learn Prism Workflow itself | Its [README](https://github.com/oss-brewers/Prism-Workflow#readme) and [wiki](https://github.com/oss-brewers/Prism-Workflow/blob/master/docs/wiki.md) |

## Related

- [System overview](../architecture/system-overview.md) · [AI runtime](../architecture/ai-runtime.md) · [Agents and workflows](../guide/agents-and-workflows.md) · [Decisions](../architecture/decisions.md)
- [ADR-028 — The workflow host is a port; Prism Workflow is an optional provider](../../../design/09-architecture-decision-records.md#adr-028--the-workflow-host-is-a-port-prism-workflow-is-an-optional-provider)
- Requirements FR-EXT-009 and FR-EXT-010 in [functional requirements](../../../product/02-functional-requirements.md); release scope in [roadmap and release criteria](../../../product/06-roadmap-and-release-criteria.md)
