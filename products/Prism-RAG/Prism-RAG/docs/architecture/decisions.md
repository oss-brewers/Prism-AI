# Architecture decisions: a digest

**Level:** Intermediate → Advanced · **Status:** Reference — the context layer's records `ADR-R01` to `ADR-R14`, built in phases C0 to C6; and the platform's records `ADR-001` to `ADR-028`, with which of them still stand

## In short

Every significant design choice is written down as an architecture decision record, with its context, the alternatives weighed and the consequences. When the platform became the context layer, a new series of records was written: they start with `ADR-R`, so that they cannot be mistaken for the platform's own (`ADR-001` to `ADR-028`). The platform's records stay in force except where a record of the new series replaces one, or where what a record governed left Prism-RAG.

The full records, which are the authority, are in [design 10](../../../design/design/10-architecture-decision-records.md). The platform's records are kept at the tag `prism-rag-platform-fixed-point`, in its `docs/design/09-architecture-decision-records.md`.

## The context layer's decisions

| ADR | Decision | Why, in one line | State |
|---|---|---|---|
| R01 | **Knowledge only.** Prism-RAG keeps sources, ingestion, document intelligence, compiled knowledge, retrieval with citations, memory and the procedure that configures them; everything else moves or is deleted | The suite has owners for the experience, agents, runs and model access; a team that wants a retrieval backend gets nothing else | Built (C3); architecture tests refuse an agent framework or a product above |
| R02 | **Models through Prism Gateway**, and no other product in the core. `IModelResolver` stays, implemented over `IModelGateway`; no provider instance, connection or usage record here | One ledger and one quota for a tenant, whichever component made the call | Built (C2). Replaces the platform's ADR-003 |
| R03 | **Ingestion is a stage runner on the job queue.** A run is a leased job; stages run in order and a stage whose keyed result exists is skipped. No workflow, checkpoint or run host | The stage results already hold what a checkpoint would; a workflow engine added a second copy of state and a framework dependency | Built (C3). Replaces the platform's ADR-009 for execution and ADR-028 |
| R04 | **Templates are the configuration.** One declarative, versioned document; a published version is immutable and identified by its content; no graph | The same intent was written in five places; configuration becomes data that can be reviewed, tried, compared and rolled back | Built (C4) |
| R05 | **Skills guide, functions clean.** A skill is a folder of instructions and files; a function is named, versioned, deterministic and pure | An extraction is taught without code, and a model in Prism-RAG can call nothing with an effect | Built (C4) |
| R06 | **Strategies over one pipeline.** A strategy is a port given the pipeline as a service; `hybrid`, `graph`, `corrective`, `agentic` and `sql` ship | Access lists, generations, scoring and the trace are the same in every strategy, and tested once | Built (C5) |
| R07 | **A stateless answer.** `POST /answers` retrieves, generates and cites, and stores nothing; `POST /citations:attribute` cites a caller's own text | Budgeting sources and validating citations are knowledge-layer logic; the conversation is the caller's state | Built (C5) |
| R08 | **The caller brings its identity.** A tenant and a principal from a token or a key; keys and grants here, no users, sessions or workspaces; the tenant an opaque string | Prism-RAG works behind any identity provider, as the other components do | Built (C6) |
| R09 | **The host supplies the surroundings.** Audit, agentic retrieval, script running and the principal directory are host interfaces with defaults, two of them "absent" | No dependency on Prism-Agents; agentic retrieval wherever Prism-Agents is present | Built (C1, C6) |
| R10 | **Ports, plugins and conformance kits stay**; ports that served what left are removed; strategies and functions are added | The plugin model is the part of the platform the context layer needs most | Built |
| R11 | **PostgreSQL alone suffices**: relational store, default search store, queue and leases; the MySQL path removed; one migration baseline | The Minimal profile is one container and PostgreSQL | MySQL removed (C0); the baseline is built (C7.1); its tables stay in `public`, and taking the schema `prism_rag` is an open item |
| R12 | **Compiled knowledge carries the access of its sources**: an entity is filtered to readable contributions, a community report is all or nothing | A context layer's first promise is to return only what the caller may read | Built (C5, C6) |
| R13 | **The first release is the context layer.** The platform as built is tagged as the fixed point and not released under this name | No released installation has to be migrated | Taken by the owner on 2026-12-26 |
| R14 | **Ontologies and profiles are template kinds**: a domain's entity and relation types, and a whole RAG architecture with a parameter schema that applying turns into pinned templates | No new store or life cycle; Prism AI Studio renders a profile as a form | Built (C4, C5) |

## The platform's decisions, and where each stands

| ADR | The platform decided | For the context layer |
|---|---|---|
| 001 | Target .NET 10 (LTS) | Superseded by the suite's decision of 2026-12-23: every component targets .NET 11 (RAG-PLT-6) |
| 002 | Microsoft Agent Framework for all agent and workflow execution | No longer applies: Prism-RAG runs no agent and no workflow, and no project may reference the framework (ADR-R01, ADR-R03) |
| 003 | Model access through `Microsoft.Extensions.AI` and protocol-family plugins | Replaced by ADR-R02: the contracts stay, the plugins are Prism Gateway's providers |
| 004 | A modular monolith with role-selectable hosts, a migrator and a parser host | Stands, with nine modules and the server package |
| 005 | Ports, plugins, capability negotiation and conformance kits | Stands (ADR-R10) |
| 006 | PostgreSQL as the only mandatory dependency | Stands (ADR-R11) |
| 007 | A typed search port with shared collections split by dimension | Stands; the tenant is a keyword string in every provider |
| 008 | The database is the system of record for background work | Stands |
| 009 | Ingestion pipelines are workflows that pass handles | Replaced for execution by ADR-R03; stage results by handle and content hash stay |
| 010 | Own canvas format compiled to the workflow API | Left with the canvas, for Prism AI Studio |
| 011 | Atomic re-indexing through generations and a transition guard | Stands |
| 012 | Native code runs in a supervised parser host | Stands |
| 013 | Resource-oriented API, one host, role-gated administration | Stands, under the suite's conventions: the root `/rag/v1`, actions as `POST /{resource}:{verb}`, `retryable` on every problem |
| 014 | Standard authentication, hashed keys, encrypted secrets | Cookie sessions, external sign-in and embed tokens left with accounts (ADR-R08); hashed keys and the secret store stand |
| 015 | An explicit migration step with expand and contract | Stands, with one baseline replacing the platform's migration history (C7.1) |
| 016 | A React single-page application for the web client | Left with the web client: Prism AI Studio builds its own |
| 017 | Its own OpenAI-compatible façade | Left: model access over HTTP in OpenAI's form is Prism Gateway's optional host |
| 018 | Quality gates fail the build | Stands |
| 019 | Its own parsed-document model, with a bridge to ecosystem readers | Stands |
| 020 | Structured citations with two-stage attribution | Stands, now served by the answer operation and citation attribution (ADR-R07) |
| 021 | Chunks are durable stage results; the index is a projection | Stands |
| 022 | Three-layer tenant isolation | Stands, with the tenant as a string and the policy `tenant_isolation` |
| 023 | Managed, pluggable text analysis | Stands |
| 024 | Permissively licensed dependencies only in the core | Stands (RAG-PLT-10) |
| 025 | Explicit agent composition for agentic retrieval | Left: the agent behind the `agentic` strategy is the host's (`IAgenticRetriever`), in the suite Prism-Agents' |
| 026 | No wire compatibility with the reference implementation | Stands |
| 027 | Deterministic model test seams are part of the product | Stands |
| 028 | The workflow host is a port; Prism Workflow (now Prism AI Workflow) an optional provider | Replaced by ADR-R03: Prism-RAG needs no workflow host |

## Related

- [System overview](system-overview.md) · [Architecture index](README.md) · [The Prism AI suite](../Prism-AI/README.md)
- Design: [design README](../../../design/design/README.md) (the decisions that shape everything), [design 10](../../../design/design/10-architecture-decision-records.md)
