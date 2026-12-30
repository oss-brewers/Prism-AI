# Architecture

**Level:** Intermediate → Advanced · **Status:** Reference — phases C0 to C7 of the context layer are built, and nothing is released; each page says what is still open

## In short

This section explains how Prism-RAG is built and why, for readers who want the shape of the system without reading the whole design set. Prism-RAG is the **context layer** of the Prism AI suite: a backend that gets an organisation's content in, understands it under templates, and serves what it knows as passages, as a graph, as memory or as a cited answer. It has an API, an MCP server, clients and a command-line tool, and no screen, no agent, no workflow, no model gateway and no user accounts.

Start with the system overview; go to the other pages for the area you care about.

## Pages

| Page | What it covers |
|---|---|
| [System overview](system-overview.md) | What Prism-RAG is and is not, its principles, the nine modules and their reference rules, the hosts and roles, the embeddable server package, deployment profiles, the technology stack |
| [Domain and data](domain-and-data.md) | Aggregates and tables, tenancy in the data, the outbox and inbox, the search index and its generations, the blob layout, caches, deletion |
| [Ingestion pipeline](ingestion-pipeline.md) | Templates and the stage runner: parse, chunk, enrich, extract, compile, embed, index; triggers, durability, the parser host, compilation and connector sync |
| [Retrieval pipeline](retrieval-pipeline.md) | The step pipeline, ranking and fusion, the strategies `hybrid`, `graph`, `corrective`, `agentic` and `sql`, the answer operation, citations and the toolset |
| [Models and strategies](models-and-strategies.md) | How every model is obtained from Prism Gateway, the features that name model uses, and how each model-driven step is bounded |
| [Security model](security-model.md) | The caller as a tenant and a principal from a token or a key, permissions and grants, document access lists, the three layers of tenancy, content as data, outbound calls, secrets, audit |
| [Threat-model review](threat-model-review.md) | The platform's module-by-module review of 2026-12-07, what of it still applies to the context layer, and what is reviewed again before release |
| [Decisions](decisions.md) | A digest of the context layer's decision records (`ADR-R01` to `ADR-R14`), and which of the platform's records still stand |

For extension points (ports, plugins, conformance kits and host interfaces) see [Extending Prism-RAG](../extending/README.md).

## Where the design lives

The pages here summarise the design set in [`products/Prism-RAG/design`](../../../design/README.md), which is the authority when the two disagree:

| Document | Read it for |
|---|---|
| [Architecture](../../../design/architecture/prism-rag-architecture.md) | The system view: modules, the two pipelines, deployment, trust, seams |
| [Design 01 to 11](../../../design/design/README.md) | What the product is made of and why |
| [Low-level design L01 to L11](../../../design/low-level-design/README.md) | Contracts, the database schema, the index, algorithms, wire formats |
| [Implementation plan](../../../design/implementation/README.md) and [status](../../../design/implementation/STATUS.md) | How the platform's code became the context layer, package by package |

## How to read these pages

- Every page opens with **In short**, in plain language, then builds up to exact types, keys and formulas.
- Names are normative. A type, route or setting in `code` font is the name in the code. Where the code and the design differ, the page says so; the code is what exists.
- What *left* Prism-RAG (assistants, agents, canvas, channels, accounts and workspaces, the model gateway, the run host, the sandbox) is named only to say where it went.

## Related

- [Extending Prism-RAG](../extending/README.md) · [Glossary](../reference/glossary.md) · [What works today](../current-status.md)
- [Getting started: core concepts](../getting-started/core-concepts.md) · [The Prism AI suite](../Prism-AI/README.md)
