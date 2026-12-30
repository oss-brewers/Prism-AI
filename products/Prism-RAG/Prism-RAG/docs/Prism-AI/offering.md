# The offering

**Level:** Beginner → Intermediate · **Status:** On 2026-12-30 nothing is released: not the suite, and not any of its five components. The sources carry version 1.0.0 and the repository has a tag `v1.0.0`; both name the version being prepared. Prism-RAG's state is from its [status](../../../design/implementation/STATUS.md), the other components' from their own records of 2026-12-30

## In short

The suite gives a .NET organisation AI that it runs on its own infrastructure and can hold to account: solutions people build without code (Prism AI Studio), answers that cite their sources (Prism-RAG), agents whose every action is bounded and recorded (Prism-Agents), work that survives restarts and waits for people (Prism AI Workflow), and model use that is metered and capped (Prism Gateway). It needs PostgreSQL and a model endpoint, hosted or local, and nothing else. This page says what each component offers, used alone and together, and where each stands.

## Who starts where

| Starting point | First step | Next steps |
|---|---|---|
| AI solutions for an organisation, built without code | Prism AI Studio | Prism-RAG, when a solution needs a context layer; the rest comes with Studio |
| A knowledge backend for an application of one's own | **Prism-RAG** | Prism-Agents when the application's agents should use it; Studio when people should build on it without code |
| An AI feature in a .NET application | Prism-Agents, in process | Prism AI Workflow for runs that survive restarts or wait for approval; Prism-RAG for the organisation's knowledge |
| A business process that must not lose its place | Prism AI Workflow | Prism-Agents for a step done by an agent; Prism-RAG for a step that needs cited evidence |
| Several model providers under one budget | Prism Gateway | Prism-Agents when calls become agents; Prism AI Workflow when they become steps of a process |

## Prism-RAG: the context layer

A knowledge backend with a REST API, an MCP server, clients and a command-line tool, and no screen. See [What is Prism-RAG?](../getting-started/what-is-prism-rag.md).

| Area | What it offers | State |
|---|---|---|
| Content | Datasets, documents with generations, chunks you can inspect and correct, metadata, tags, access lists; streamed, resumable, scanned uploads | Built |
| Sources | Thirteen connectors (drives, wikis, object stores, sites, feeds, REST, GitHub), scheduled sync, prune, permissions from the source | Built |
| Understanding | Parsing with layout analysis in a supervised child process, chunking, enrichment, extraction to metadata, records, a graph or claims | Built |
| Templates, skills and functions | Versioned templates of six kinds (ingestion, extraction, compilation, retrieval, ontology, profile), tested before publication; skills that guide a model; deterministic supporting functions; built-in ontologies (general, organisation, legal, biomedical) and seven profiles | Built (C4, C5) |
| Compiled knowledge | Trees, page indexes, timelines, wikis, the graph of entities and relations, communities and their reports | Built (C4, C5) |
| Retrieval | One pipeline; the strategies `hybrid`, `graph`, `corrective`, `agentic` (with a host's agent) and `sql`; reranking; evaluation by strategy | Built (C5); each strategy's record under real models at the milestone *Four forms of RAG* |
| Answers | A stateless, streamed, cited answer; an answer check that removes unsupported sentences; attribution of a caller's own text | Built (C5) |
| Memory | Messages and extracted items, searched by user, agent and session; an end user's data forgotten in one call | Built (C6) |
| Access | Tenants and principals from any identity provider's tokens, `prk_` API keys, grants, document access on every path | Built (C6) |
| Operations | Tenant limits, erasure and export, outbound webhooks, index migration and rebuild, re-embedding, health, telemetry | Built (C6); deployment assets and images (C7.3) |
| Embedding | The server package: `AddPrismRag` and `MapPrismRag` in another host, with chosen route groups behind its policy | Built (C6.6); packable with the engine's packages (C7.3); published with release 1.0, which is not made yet |

Deployment: one container and PostgreSQL at the smallest, scaling out to separate workers and specialised stores. Licence: Apache 2.0. All 58 work packages of the context layer are done, and release 1.0 is prepared (C7.6); the release itself, publishing the packages and the images, waits on the owner. Prism-RAG was first built as a whole platform; the owner decided before any release that it is the context layer, so its first release will be the context layer.

## The other components

| Component | Used alone, it offers | State |
|---|---|---|
| Prism AI Studio | Not used alone: it is the composition of the others. A visual canvas for agents, teams of agents, flows and context layers; a catalogue; publication as immutable versions; apps for end users (chat, API, webhooks, schedules, channels); accounts, workspaces and roles; one console | Built on .NET 11: 96 work packages, all done; its milestone *Release* is not reached, and it is not released ([status](../../../../../design/Prism-Studio/implementation/STATUS.md)) |
| Prism-Agents | Governed agents in a .NET application: limits, budgets and loop control, tools and MCP connections under policy, a code sandbox, guardrails, approvals of tool calls, tenant policy and quotas, an audit record, a kit to test and evaluate agents | Built on .NET 11: of 98 work packages, 65 done and 33 in review; not released |
| Prism AI Workflow | Durable business processes, with or without AI: runs that survive restarts, approval gates with quorum, deadlines and segregation of duties, triggers on events, an event history for each run, an operator console; workflows in C# or as a JSON document | `PrismAI.Workflow` 1.0.0 built with the suite's changes on .NET 11; not released. The latest published version is Prism Flowline 1.1.1, its former name |
| Prism Gateway | Model access for any .NET code: providers and connections, a tenant's own credentials, a catalogue with capability checks, routes and defaults, retry, fallback and rate limits, usage and cost for every call, quotas and a ledger; an optional host in OpenAI's form | Built on .NET 11: of 62 work packages, 45 done, 13 in review, 2 in progress and 2 not started; version 1.0.0 in its source since 2026-12-29, as every component of the suite; not released. Prism-RAG uses this version in process |

## Together

| Pair | What the pair adds | State |
|---|---|---|
| Prism-Agents and Prism-RAG | Agents that know what the organisation's content says: retrieval with citations, the toolset and memory, as the user who asked. In one process Prism-Agents also supplies the agent behind Prism-RAG's `agentic` strategy and the runner of skill scripts | Prism-Agents' adapter was built against Prism-RAG's earlier API; the strategies, the answer operation and the host interfaces it implements now exist in Prism-RAG. The acceptance of agentic retrieval waits for Prism-Agents' side |
| Prism AI Workflow and Prism-RAG | Business processes that ask for cited evidence, or a cited answer, before a step decides or a person approves | Works over the REST API with a key; no adapter is needed |
| Prism AI Studio and Prism-RAG | Context layers drawn on Studio's canvas and published as Prism-RAG templates; datasets and sources managed from Studio; a profile's parameters shown as a form | Prism-RAG's side (templates, catalogue, profiles, the route groups a designer uses) is built, and so are Studio's context layers (its phase T10): its milestone *A solution with one* was reached on 2026-12-29, against Prism-RAG's own hosts |
| Every component and Prism Gateway | One registration of the gateway in a process: one set of connections, one price table, one ledger and one quota for each tenant | Prism-RAG obtains every model from the gateway since phase C2 |

## Licensing and support

Every component is licensed under the Apache License 2.0 (Prism AI Workflow from version 1.0.0; Prism Flowline's published releases stay MIT). Prism-RAG's third-party licences are checked by the `scan` gate against a permitted list and listed in [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md). No commercial support offering is described.

## Related

- [The Prism AI suite](README.md) · [Suite architecture](suite-architecture.md) · [What works today](../current-status.md)
- [Suite architecture](../../../../../design/architecture/prism-suite-architecture.md), sections 1 and 2
