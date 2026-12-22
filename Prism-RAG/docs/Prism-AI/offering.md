# The offering

**Level:** Beginner → Intermediate · **Status:** Partly available — every row below says whether it is built or designed, and which work package and release bring what is not built yet

## In short

The suite offers two things an organisation adopting AI needs: **knowledge it can trust** (Prism-RAG) and **processes it can govern** (Prism Workflow). This page lists what each product offers, area by area, with an honest status: *Built* means on the product's main branch and tested; *Designed — WP-x.y (Rn)* means specified in full and scheduled, but not usable yet. Prism-RAG's statuses come from its [status tracker](../../../implementation/STATUS.md); Prism Workflow's from its own [README](https://github.com/oss-brewers/Prism-Workflow#readme) and [wiki](https://github.com/oss-brewers/Prism-Workflow/blob/master/docs/wiki.md#current-implementation-status).

## Who the suite is for

| Organisation | Starts with | Adds |
|---|---|---|
| A .NET shop that wants answers from its own documents, with sources | Prism-RAG: datasets, retrieval, chat assistants | Prism Workflow when answers must feed an approved process |
| A team automating regulated or long-running processes | Prism Workflow: workflows, gates, audit records | Prism-RAG when a step needs evidence from documents |
| A platform team that wants one place to operate every AI workflow | Both, with Prism Workflow hosting Prism-RAG's runs | — |

## Prism-RAG

A self-hostable knowledge and agent platform for .NET. See [What is Prism-RAG?](../getting-started/what-is-prism-rag.md).

| Area | What it offers | Status |
|---|---|---|
| **Accounts and workspaces** | Local accounts, bootstrap of the first administrator, workspaces with owner, admin, editor and viewer roles, invitations, API keys with scopes, embed tokens, workspace isolation in the application and the database | Built (Phase 1) |
| **Administration** | Runtime settings, hash-chained append-only audit log with export and verification, operations, system information, rate and body-size limits | Built (Phase 1) |
| **Plugins** | Every external dependency behind a port, with conformance kits; compiled-in and dynamically loaded plugins | Built (Phase 0) |
| **Clients and tools** | Versioned REST API with its OpenAPI description, a .NET client, a TypeScript client, the `prismrag` CLI, the web shell | Built (WP-1.11, WP-1.12) |
| **Model providers** | Provider catalogue and instances, model registry and defaults, usage metering; OpenAI, OpenAI-compatible and Ollama providers first, then Azure OpenAI, Anthropic, Google and Bedrock | Designed — Phase 2 (R1); the further providers R2–R3 |
| **Datasets and ingestion** | Upload, parse, chunk with templates, embed and index; ingestion as durable workflow runs; chunk inspection and correction | Designed — Phase 3 (R1) |
| **Retrieval and chat** | Hybrid keyword and vector retrieval, reranking, cited answers, chat assistants, an OpenAI-compatible API | Designed — Phase 4 (R1) |
| **Document intelligence** | Layout-aware PDF parsing with OCR and table recognition, enrichment | Designed — Phase 5 (R2) |
| **Agents and workflows** | Agents and canvas workflows on Agent Framework, tools, MCP, a code sandbox, approvals, triggers; the workflow host port with a built-in host | Designed — Phase 6 (R3); port WP-3.15 |
| **Knowledge depth and reach** | Knowledge compilation, memory, connectors to drives, wikis and mail, chat channels | Designed — Phases 7 and 8 (R4) |
| **Enterprise hardening** | Selected P3 requirements, more provider plugins, a migration toolkit | Designed — Phase 10 (R5) |

Deployment: one container and PostgreSQL at the smallest, scaling out to separate workers and specialised stores; see [deployment profiles](../operate/deployment-profiles.md). Licence: Apache 2.0.

## Prism Workflow

A .NET workflow runtime and HTTP host for durable, observable workflow instances, built on Agent Framework workflows. See its [README](https://github.com/oss-brewers/Prism-Workflow#readme).

| Area | What it offers | Status |
|---|---|---|
| **Authoring** | Workflows in C# (`IWorkflowDefinition`) or as JSON documents in the Prism DSL (`prism.workflow/1.0`), validated against a published schema; node kinds `transform`, `http`, `llm`, `delay`, `approval`, `publish`, `wait-event`, `fan-in`, `custom` | Built |
| **Durable execution** | Version resolution, bounded concurrency, leases, retries with failure classification, checkpoints, cancellation, suspend and resume, retry and rerun | Built; the [wiki](https://github.com/oss-brewers/Prism-Workflow/blob/master/docs/wiki.md#current-implementation-status) names one gap: an instance parked on an approval re-runs its graph from the start after the decision |
| **Human approval gates** | Gates on any node, always or under a predicate; assignees, quorum, expiry with `deadStop`, `reject`, `autoApprove` or `escalate`; segregation of duties; locked gates as floors | Built |
| **Per-tenant configuration** | Tenants change whether each node runs autonomously or waits for approval, per workflow version, without a redeploy | Built (API only; not yet in the control plane) |
| **Events and history** | A durable, gap-free event log per instance; server-sent events with `Last-Event-ID` catch-up; notification levels per workflow | Built |
| **Event-driven pipelines** | A topic broker: publish a domain event, start a workflow on one, or park an instance until one arrives; in-process by default, RabbitMQ or Redis across services | Built |
| **Model calls** | `LlmExecutor` with `llm.completed` per call (model, prompt version, tokens, cost, latency), optional streamed deltas, cost drift | Built |
| **Audit records** | Per-workflow records of plan, input and output sections, read back with the instance's state | Built |
| **Operations** | Control plane (dashboard, workflow catalogue, instance detail with a live graph and event stream, approval queue), health probes, OpenTelemetry | Built |
| **Embedding** | The runtime without its HTTP interface beneath another platform: workflows from a run-time source, Agent Framework executors with gates, every engine event recorded, store contracts for a host's own stores | Built (Prism Workflow's commit `d315645`, 2026-11-25) |
| **Durable infrastructure** | SQL Server stores, Redis Streams and broker, RabbitMQ broker; in-memory stores by default (development only) | Built |

Delivery: the library `OssBrewers.Prism.Workflows` on nuget.org with its contract kit `OssBrewers.Prism.Workflows.Testing`; the reference host as a container image, `ghcr.io/oss-brewers/prism-workflow`. Licence: MIT.

## Together

| Capability | How | Status |
|---|---|---|
| A Prism Workflow workflow that asks Prism-RAG for cited evidence before an approver decides | Seam ① of the [architecture](suite-architecture.md#the-three-seams): an `http` or custom node calling Prism-RAG's API with an API key | The coupling works today; Prism-RAG's retrieval and chat routes are designed for R1 |
| A Prism-RAG agent that hands a decision to a governed business process | Seam ②: an HTTP or MCP tool, or a canvas node, calling Prism Workflow's API | Prism-RAG's HTTP and MCP tools are designed for R3; no work package names Prism Workflow yet |
| Prism-RAG's agent, ingestion and compilation runs executed by Prism Workflow, on PostgreSQL in Prism-RAG's database | Seam ③: the `workflowhost.prismworkflow` provider beneath `IWorkflowHost` | Designed — WP-6.18 (R3), after the probe WP-3.14 |
| One operations surface for the workflows of both products | Prism Workflow's instance interface showing Prism-RAG's runs by their run id | Built — WP-6.18 (R3), read only, off by default |
| Approval policies set per Prism-RAG workspace outside the canvas | Prism Workflow's per-tenant gate policies, with the workspace as tenant | Designed — WP-6.18 (R3) |

## Licensing and support

| | Prism-RAG | Prism Workflow |
|---|---|---|
| Licence | Apache 2.0 | MIT |
| Third-party licences | Checked by the `scan` gate against a permitted list; see [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) | Listed in its repository |
| When embedded | Prism Workflow's licence must pass Prism-RAG's licence gate (ADR-024), question 9 of the probe WP-3.14 | — |
| Support | Self-hosted, open source; no commercial support offering is described in either repository | |

## Related

- [The Prism AI Suite](README.md) · [Suite architecture](suite-architecture.md) · [Prism Workflow as Prism-RAG's workflow host](prism-workflow-as-workflow-host.md)
- [What works today](../current-status.md) · [Roadmap and release criteria](../../../product/06-roadmap-and-release-criteria.md) · [Functional requirements](../../../product/02-functional-requirements.md)
