# Architecture

**Level:** Intermediate → Advanced · **Status:** Reference — each page states how much of what it describes exists in code today

## In short

This section explains how Prism-RAG is built and why. It summarises the design specification for readers who want the shape of the system without reading a megabyte of design documents, and it says plainly which parts exist in code and which are still designs. Start with the system overview; go to the other pages for the area you care about.

## Pages

| Page | What it covers | Status of the subject |
|---|---|---|
| [System overview](system-overview.md) | Drivers, what changes versus the reference implementation, principles, the modular monolith of twelve modules, contracts-only references, role-selectable hosts, the parser host, deployment profiles, the technology stack with pinned versions | Partly available |
| [Domain and data](domain-and-data.md) | Bounded contexts and aggregates, schema conventions and highlights, tenancy and row-level security, outbox and inbox, queues, the search index and index generations, blob layout | Partly available |
| [Ingestion pipeline](ingestion-pipeline.md) | Stages, runs and workers, pipelines as workflows, the parsed-document model, parser selection and the parser host, chunking, enrichment, embedding, indexing, compilation and connector sync | Designed (foundations available) |
| [Retrieval pipeline and chat](retrieval-pipeline.md) | The step pipeline, query analysis, hybrid recall, fusion and ranking formulas, citations, the chat completion, agentic retrieval | Designed (search port and kit available) |
| [AI runtime](ai-runtime.md) | Model gateway, agents and context providers, canvas compilation, runs, checkpoints and human-in-the-loop, the workflow host port, tools, MCP, sandbox | Designed (framework probe and contracts available) |
| [Security model](security-model.md) | Authentication, authorization, tenancy enforcement, secrets, the request pipeline, threat-model highlights | Partly available |
| [Threat-model review](threat-model-review.md) | The review of every module against the threat model (WP-9.10): entry points, assets, threats, mitigations, tests, and the findings, fixed or open | Available now |
| [Decisions](decisions.md) | A digest of all 28 architecture decision records, with where each stands in code | Reference |

For extension points (ports, plugins, conformance kits) see [Extending Prism-RAG](../extending/README.md).

## The system on one page

```mermaid
flowchart TB
    subgraph Clients
        WEB[Web client<br/>React]
        CLI[prismrag CLI]
        PROG[Programs and agents<br/>REST, OpenAI-compatible, MCP]
    end
    subgraph Hosts["Hosts (one build)"]
        API[PrismRag.Api]
        WRK[PrismRag.Worker<br/>roles by configuration]
        PH[PrismRag.ParserHost<br/>native parsing]
        MIG[PrismRag.Migrator]
    end
    subgraph Modules["Twelve modules, contracts-only references"]
        direction LR
        ID[Identity] --- PF[Platform] --- MD[Models] --- KN[Knowledge]
        IN[Ingestion] --- CP[Compilation] --- RT[Retrieval] --- CV[Conversations]
        AG[Agents] --- MM[Memory] --- CN[Connectors] --- CH[Channels]
    end
    subgraph BB["Building blocks"]
        AI[PrismRag.AI<br/>Agent Framework integration]
        INF[PrismRag.Infrastructure<br/>persistence, tenancy, outbox, jobs, plugin loader]
        ABS[PrismRag.Abstractions<br/>ports]
    end
    subgraph Plugins["Plugins (selected by configuration)"]
        P1[search, blob, queue,<br/>secrets, sandbox …]
        P2[models, parsers, chunkers,<br/>connectors, channels, tools, nodes …]
    end
    PG[(PostgreSQL<br/>the one mandatory service)]
    Clients --> API
    API --> Modules
    WRK --> Modules
    WRK --> PH
    Modules --> BB
    Plugins -.implement.-> ABS
    INF --> PG
    P1 --> PG
```

## What exists today

On 2026-11-26 ([`implementation/STATUS.md`](../../../implementation/STATUS.md)): Phase 0 (foundations) is done or in review, and Phase 1 (platform core) is complete and awaiting review. That means the solution structure, build and quality gates, the shared kernel, every port contract, the plugin loader and SDK, the test toolkit and six conformance kits, persistence with the migrator and two-layer tenancy, the outbox and inbox, the PostgreSQL queue, bus and leases with the job worker, the file-system blob store, the Data Protection secret store, users, workspaces, API keys and embed tokens, authorization, the API conventions and the Platform module, the client libraries, the CLI skeleton and the web shell. Nothing from Phase 2 onwards (models, datasets, ingestion, retrieval, chat, agents) exists in code yet. The phases map to releases R1 to R5 in [`implementation/README.md`](../../../implementation/README.md).

## How to read these pages

- Every page opens with **In short**, in plain language, then builds up to exact types, keys and formulas.
- **Status** lines are honest: *Available now*, *Partly available* (which part) or *Designed — arrives with WP-x.y (release Rn)*.
- Names are normative. A type or setting in `code` font is the name in the specification and, where it exists, in the code. Where the compiled code differs from a design sketch, the page says so; the code is what exists.
- The specification documents are the authority. Each page links to the sections it summarises.

## Related

- [Extending Prism-RAG](../extending/README.md), [Glossary](../reference/glossary.md), [Current status](../current-status.md)
- [Getting started: core concepts](../getting-started/core-concepts.md), [Contributing: specifications and work packages](../contributing/specifications-and-work-packages.md)
- Specification: [design README](../../../design/README.md), [implementation plan](../../../implementation/README.md), [traceability matrix](../../../implementation/12-traceability-matrix.md)
