# Prism-RAG — Architecture and Design

**Status:** Draft v1.0 · **Date:** 2026-11-23 · **Target:** .NET 10 (LTS), Microsoft Agent Framework for .NET 1.28

This folder specifies **how** Prism-RAG is built. It is a re-architecture, not a translation: the functional scope comes from analysing an existing open-source platform (the *reference implementation*), while the structure, technology choices and quality bar are designed for .NET and improve on the reference where its design limits reliability, security, operability or extensibility. The product requirements these documents satisfy are in `../product/`. The detailed, low-level plan for building it — work packages, code deliverables, tests, coverage targets and verification commands — is in `../implementation/`.

These documents contain specifications only. Contract sketches in C# are normative for names and shapes; they are not the implementation.

## Documents

| # | Document | Read it for |
|---|---|---|
| 01 | [Architecture overview](01-architecture-overview.md) | Drivers, what changes versus the reference and why, system and module structure, hosts, deployment profiles, technology stack with pinned versions |
| 02 | [Domain and data design](02-domain-and-data-design.md) | Bounded contexts, aggregates, relational schema, search-index schema, object layout, tenancy, queues and outbox |
| 03 | [Plugin architecture](03-plugin-architecture.md) | The plugin model, every port with its contract, capability negotiation, configuration, loading, isolation, conformance kits, provider matrix |
| 04 | [AI runtime on Microsoft Agent Framework](04-ai-runtime-agent-framework.md) | Model gateway, agents, context providers, workflows, canvas compilation, checkpoints, human-in-the-loop, tools, MCP, sandbox |
| 05 | [Ingestion and document intelligence](05-ingestion-and-document-intelligence.md) | Jobs, pipeline execution, parsers, layout analysis, chunkers, enrichment, embedding, index generations, knowledge compilation, connector sync |
| 06 | [Retrieval and RAG](06-retrieval-and-rag.md) | Query analysis, hybrid search, fusion and ranking formulas, citations, chat pipeline, agentic retrieval, memory |
| 07 | [API, security and operations](07-api-security-operations.md) | API design rules, authentication, authorization, tenancy enforcement, secrets, threat model, observability, configuration, deployment, resilience |
| 08 | [Front-end design](08-frontend-design.md) | Web client architecture, component map, canvas, streaming, localisation, accessibility |
| 09 | [Architecture decision records](09-architecture-decision-records.md) | Every significant decision with context, alternatives and consequences |
| 10 | [Test strategy and quality gates](10-test-strategy-and-quality-gates.md) | Test tiers, tooling, coverage and mutation gates, conformance kits, evaluation harness, CI pipeline, definition of done |
| → | [Implementation plan](../implementation/README.md) (separate folder) | The executable low-level plan: solution layout, bootstrap commands, phases, work packages with code deliverables, tests, coverage targets, verification commands and exit criteria; traceability matrix |

## Reading order

- **Decision makers:** 01 → 09 → `../implementation/README.md` (phase summaries and milestones).
- **Engineers starting work:** 01 → 03 → 10 → `../implementation/`, then the domain document for the area being built (02, 04, 05, 06, 07 or 08).
- **Plugin authors:** 03, then the relevant port's section and its conformance kit in 10.

## Identifier conventions

| Prefix | Meaning | Defined in |
|---|---|---|
| `FR-…`, `NFR-…` | Product requirements | `../product/` |
| `ADR-nnn` | Architecture decision | 09 |
| `WP-p.n` | Work package *n* of phase *p* | `../implementation/` |
| `TCK-…` | Conformance kit for a port | 03, 10 |
| `PrismRag.*` | Project and namespace names | 01, `../implementation/00-solution-structure-and-bootstrap.md` |

## The ten decisions that shape everything

| # | Decision | ADR |
|---|---|---|
| 1 | Use Microsoft Agent Framework for all agent and workflow execution; build no graph or agent engine of our own | ADR-002 |
| 2 | Reach every model through `Microsoft.Extensions.AI` abstractions; a handful of protocol-family plugins instead of one driver per vendor | ADR-003 |
| 3 | Modular monolith with enforced module boundaries, deployed as role-selectable hosts | ADR-004 |
| 4 | Ports and plugins for every external dependency and processing step, with capability negotiation and conformance kits | ADR-005 |
| 5 | PostgreSQL as the only mandatory dependency: relational store, default search store, default queue | ADR-006, ADR-007, ADR-008 |
| 6 | Ingestion pipelines and agent canvases both compile to Agent Framework workflows with durable checkpoints | ADR-009, ADR-010 |
| 7 | Atomic document re-indexing through index generations | ADR-011 |
| 8 | Native code (PDF rendering, ONNX inference) runs in a supervised child process | ADR-012 |
| 9 | Resource-oriented API with problem details, one host, role-gated administration, standard authentication | ADR-013, ADR-014 |
| 10 | Quality is gated: coverage, mutation, conformance, architecture and retrieval-quality thresholds fail the build | ADR-018 |
