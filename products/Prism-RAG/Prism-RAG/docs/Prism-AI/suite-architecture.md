# Suite architecture

**Level:** Intermediate → Advanced · **Status:** Target architecture (the suite's draft 0.5, 2026-12-25), summarised for a reader of Prism-RAG. Where the owner has not decided, it says so

## In short

Five components, one direction of dependency, a short written contract that every component implements, and one of each thing for the operator: one mandatory dependency (PostgreSQL), one tenant, one console, one run host, one approval queue, one model ledger, one audit trail, one telemetry pipeline. This page summarises the suite's architecture with Prism-RAG's part in it. The authority is the [suite architecture](../../../../../design/architecture/prism-suite-architecture.md).

## The layers

| Layer | Component | Owns | Does not own |
|---|---|---|---|
| Experience and composition | Prism AI Studio | Accounts, sign-in, workspaces and roles; solutions, designs, versions and releases; the canvas language and its compilation into artefacts; apps (chat, API, webhooks, schedules, channels); the catalogue; one console for operators | Any engine: an agent runs in Prism-Agents, a flow in Prism AI Workflow, a model call passes Prism Gateway, knowledge comes from Prism-RAG |
| Agents | Prism-Agents | The agent definition, loop controls, budgets and the step journal; tools, MCP connections and tool policy; the code sandbox; guardrails; tenant policy for agents; the deployment's audit store; the agent behind Prism-RAG's agentic retrieval | Model access, durable execution and approvals, retrieval and memory, authentication |
| Runs | Prism AI Workflow | The life of a run (lease, checkpoints, resumption, retries, cancellation); approvals and the approval queue; a run's event history; triggers and waits on events; workflows in C# or as a JSON document | What an agent may do inside a step, model access, knowledge, identity |
| Context | **Prism-RAG** | Content and connectors; parsing, chunking, enrichment, extraction; templates, skills and functions; compiled knowledge; retrieval with its strategies, citations and a stateless answer; memory; its REST API, MCP server, clients and command-line tool | Any screen, assistants or channels; users and workspaces; an agent loop, tools, a sandbox, a run host or approvals; model access, usage and cost |
| Model access | Prism Gateway | Providers, connections and credentials, the catalogue, routes and defaults, retry, fallback and rate limits, usage and cost, quotas and a ledger | The agent loop, retrieval, workflows, identity |

A concern has one owner, and the others reach it through the owner's interface. For Prism-RAG that means: model access through Prism Gateway, the audit trail through Prism-Agents' store, agentic retrieval and skill scripts through host interfaces that Prism-Agents fills, and identity from the caller.

## Where Prism-RAG meets the others

The suite numbers its seams. Loose (HTTP, independent versions) is the default; tight (one process) is chosen where one record of a run, or one ledger, is worth the coupling.

| # | From and to | What crosses | Contract | Coupling |
|---|---|---|---|---|
| S2 | Prism-Agents to Prism-RAG | Retrieval as a strategy, cited answers, the search and navigation toolset, memory, skills | The REST API with `PrismAI.RAG.Client`; the MCP server; or the same contracts in process (`PrismAI.Agents.PrismRag`) | Loose by default |
| S5 | Prism AI Workflow to Prism-RAG | Cited evidence, or a cited answer, for a step | The REST API with a key | Loose |
| S10 | Prism-RAG to Prism Gateway | Every chat, embedding and reranking model | `IModelGateway`, in process | Tight |
| S14 | Prism AI Studio to Prism-RAG | Templates and skills at publication; the catalogue of stages, functions, strategies and profiles; management of datasets and sources; retrieval tests | `PrismAI.RAG.Client` over the published API, or the contracts in process | Loose by default; optional |
| S15 | Prism-Agents to Prism-RAG, as its host | The agent behind the `agentic` strategy, and a runner for skill scripts | Prism-RAG's host interfaces `IAgenticRetriever` and `ISkillScriptRunner`, implemented in `PrismAI.Agents.PrismRag` | In process |

Seams S3 (an agent of Prism-RAG's own) and S4 (Prism AI Workflow as Prism-RAG's workflow host) are withdrawn: Prism-RAG runs no agent and no workflow.

## A request, end to end

An employee asks a chat app that Studio serves. Prism-Agents runs the published agent on a Prism AI Workflow instance, retrieves passages from Prism-RAG **as that employee**, so their access to documents applies, and calls the model through Prism Gateway. A tool call that policy says a person must approve parks the run; the approver decides in Studio's inbox, which is Prism AI Workflow's queue; the run resumes and answers with citations. One tenant, one run identifier and one trace connect all of it: Prism-RAG reads the run from the header `X-Prism-Run-Id`, puts it on its spans and passes it to Prism Gateway, so the retrievals and model calls made for the run are found by it. Without a context layer, the retrieval steps do not happen and nothing else changes.

## The suite contract, as Prism-RAG implements it

| Topic | Convention | In Prism-RAG |
|---|---|---|
| Tenant | One identifier, bound to the authenticated principal; a Studio workspace is the tenant in every component | The `tenant_id` claim of a configured issuer's token, or the tenant of an API key; an opaque string of 1 to 64 characters |
| Run identifier and trace | One run id in every component; W3C `traceparent` on every call between components | `X-Prism-Run-Id` and `X-Prism-Session-Id` read, put on spans and passed to the gateway as tags; `traceparent` continued |
| Telemetry names | Service names `prism-<component>`; attributes `prism.tenant.id`, `prism.run.id`; metrics under `prism.<component>.` | Service `prism-rag`; activity sources `Prism.Rag.*`; meter `Prism.Rag`; metrics `prism.rag.*` |
| Configuration | Keys under `Prism:<Component>:` | `Prism:Rag:` (environment variables `Prism__Rag__…`); the gateway it carries reads `Prism:Gateway:` |
| Errors | Problem details with a stable code and a retry flag; model refusals with Prism Gateway's codes | `code` and `retryable` on every problem; `model.*`, `quota.*` and `gateway.*` passed through |
| Health | `/health/live` and `/health/ready`; readiness reflects required dependencies only | The same; the gateway's providers are not part of readiness |
| Database | One PostgreSQL database, one schema for each component, row-level security on every tenant-owned table | Row-level security on every tenant-owned table; its tables are in `public` for now, with the application role `prism_rag_app`; taking its own schema `prism_rag` is an open item (the baseline of C7.1 is built) |
| Outbound guard | The same refusal rules and test vectors in every component | Prism-RAG's guard, also registered as the gateway's endpoint guard |
| Audit record | One shape, one trail for the deployment | `IKnowledgeAuditSink`; the default writes a log record, the suite's host writes to Prism-Agents' store |

The HTTP conventions (base paths, actions, permission names, OpenAPI with a Scalar reference) are a proposal of 2026-12-26 in the suite's API-surface report; Prism-RAG follows them with the root `/rag/v1`, actions as `POST /{resource}:{verb}` and permissions `rag.<resource>.<action>`. Whether its `access.*` error codes are renamed to the shared codes the proposal names is an open decision for the owner and the suite.

## Deployment shapes

| | Prism-RAG alone | In the suite |
|---|---|---|
| Processes | The API host with every role (Minimal), or API hosts and workers by role | Studio's host with the role `context`, which runs Prism-RAG's API and workers, in process in the Minimal profile; Prism-RAG as its own deployment, over HTTP, at scale |
| Composition | The reference host: `AddPrismRag`, `UsePrismRag`, `MapPrismRag`, `MapPrismRagMcp` | The same calls in Studio's host, once beside the other components, with the host interfaces filled by Prism-Agents and Studio |
| Database | PostgreSQL | One PostgreSQL database, one schema for each component |
| Models | Prism Gateway, in process | One registration of Prism Gateway shared by every component in the process: one set of connections, one price table, one ledger |

## Decisions and their state

| Decision | State |
|---|---|
| Five components, with Prism AI Studio above the other four; a solution complete with or without a context layer | Taken by the owner on 2026-12-24 |
| Prism-RAG is the context layer only; its first release is the context layer, and the platform as built is tagged as the fixed point (`prism-rag-platform-fixed-point`) | Taken by the owner before any release: the owner asked on 2026-12-26 for the change to be built, and it is built (58 of 58 work packages on 2026-12-30). The Prism-RAG design records it in ADR-R13. The suite architecture and the simplification plan were written before the decision and still describe parts of the earlier plan, in which Prism-RAG would first ship as the platform it was built as; where they differ, the decision stands |
| Prism-RAG needs no workflow host (ADR-R03, replacing the platform's ADR-028 and the suite's earlier decision that Prism-RAG adopts Prism AI Workflow as its host) | Built in phase C3; the change document lists it for the owner's confirmation |
| Every component targets .NET 11; PostgreSQL is the suite's SQL backend | Taken by the owner on 2026-12-23 |
| Studio as the suite's identity and its one console | Taken by the owner on 2026-12-28 (decisions S6 and S7 of Studio's requirements) |
| The simplification plan | Draft 0.4, written for four components and not yet revised for Studio |

## Related

- [The Prism AI suite](README.md) · [The offering](offering.md) · [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)
- [Suite architecture](../../../../../design/architecture/prism-suite-architecture.md) · [Changes to Prism-RAG](../../../../../design/design-changes/prism-rag-changes.md) · [Prism-RAG's architecture](../../../design/architecture/prism-rag-architecture.md), section 11 (seams)
