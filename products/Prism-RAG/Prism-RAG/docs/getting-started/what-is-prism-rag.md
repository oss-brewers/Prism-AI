# What is Prism-RAG?

**Level:** Beginner · **Status:** Phases C0 to C6 of the context layer are built; phase C7 (one baseline, deployment assets, the requirement suites, these documents and release 1.0) is under way (see [What works today](../current-status.md))

## In short

Prism-RAG is the **context and knowledge layer** of the Prism AI suite: the backend on which retrieval-augmented generation, GraphRAG, corrective RAG and agentic RAG are built. It gets an organisation's content in, understands it under **templates** that name **skills** and supporting functions, and serves what it knows as ranked passages, as a graph, as memory, or as an answer that cites its sources.

It is a backend and nothing more. It has an API, an MCP server and clients, and no screen, no agent, no workflow, no model gateway and no user accounts. Every model comes from Prism Gateway. Prism AI Studio is where people work with it; Prism-Agents and Prism AI Workflow call it for evidence; your own application can call it, or carry it inside.

## The problem it solves

Language models write fluent answers but know nothing about *your* contracts, manuals, tickets or policies, and an answer nobody can trace to a source is not acted on. Building a knowledge layer that holds up runs into the same problems every time:

1. **Extraction quality decides answer quality.** A scanned, multi-column PDF loses its tables, headings and reading order to naive text extraction.
2. **One way of reading documents does not fit all.** A contract, a manual, an FAQ and a price list need different rules, and what is extracted from them differs by domain.
3. **Answers must be verifiable.** Every statement should point at the passage, page and position that supports it.
4. **Hard questions need more than one search**: about entities and their relations, about a whole corpus, or about something a first search missed.
5. **Knowledge goes stale.** Content lives in other systems and must be kept in sync, deletions and permissions included.
6. **Access must follow the source.** A document a user may not read at its source must not reach them through an answer.
7. **Lock-in is expensive.** Models, search stores and storage change faster than applications do.

## What "RAG" means

**RAG** is *retrieval-augmented generation*: before a model *generates* an answer, the passages that bear on the question are *retrieved* from your content and *augment* its instructions. The model is told to answer from those passages and to cite them.

![What "RAG" means](images/rag-means.svg)

## What Prism-RAG offers

| Principle | What it means for you |
|---|---|
| **One pipeline in, one pipeline out** | Content enters through one line of idempotent stages; every question leaves through one retrieval pipeline, whatever strategy drives it. Access, generations and scores are the same on every path |
| **Templates are the configuration** | How a kind of content is ingested, what is extracted from it, what is compiled and how it is retrieved are versioned declarative documents, inherited, validated and tried before they are published |
| **Architectures and domains are data** | A RAG architecture is a **profile** with parameters; a domain's vocabulary is an **ontology**. Start a dataset from "GraphRAG under a legal ontology" in one call |
| **Every answer can be checked** | Positions travel from the parser to the citation; an optional answer check removes what the sources do not support |
| **Bounded by construction** | Every model-driven step has limits on rounds, tokens and time, and reaching one returns what there is |
| **Access on every path** | Tenants are isolated in the application, the database and the search store; document access lists from the sources apply to retrieval, answers, tools and graph reads alike |
| **Everything is a port** | Search stores, blob stores, queues, secrets, parsers, chunkers, enrichers, compilers, functions, strategies and connectors are plugins behind contracts with conformance kits |
| **Small to start** | PostgreSQL alone carries the relational store, the search store (`pgvector` and full text), the queue and the leases; one container is a deployment |

## The four kinds of context

| Kind | What it is | Served as |
|---|---|---|
| Declarative | What the documents say | Passages with positions; metadata; rows of table datasets |
| Compiled | What the corpus says as a whole | Summaries, claims, wikis, timelines, the graph of entities and relations, communities and their reports |
| Episodic | What happened in conversations | Memory search, by end user, agent and session |
| Procedural | How to do a task | Skills: instructions and their files, for a template's extraction or for any caller |

## Who uses it

| Who | Uses Prism-RAG to… |
|---|---|
| **A knowledge engineer**, usually through Prism AI Studio | Ingest content reliably, write templates and skills, choose a profile, verify retrieval with evaluation sets |
| **An application developer** | Retrieve passages and ask cited answers through the API or a client, or embed Prism-RAG in an ASP.NET Core host |
| **An agent**, of Prism-Agents or any MCP client | Search, read and navigate a corpus with the toolset, remember with memories, read skills |
| **An operator** | Deploy, configure, scale, monitor, back up, and administer tenants |

## What it is not

- **Not a chat product.** It has no assistants, no conversations and no screens: Prism AI Studio offers those, on top of Prism-RAG.
- **Not an agent runtime or a workflow engine.** Agents are Prism-Agents'; flows are Prism AI Workflow's. The `agentic` strategy runs a host's agent, not one of its own.
- **Not a model gateway or a model host.** Prism Gateway reaches the models; Prism-RAG only runs small ONNX models for layout analysis and OCR in its parser host.
- **Not an identity provider.** Callers are the identity provider's subjects and groups.
- **Not a system of record.** It keeps copies for processing and search; the sources stay authoritative.

## How it is built, in one paragraph

Prism-RAG is one .NET 11 application of nine modules with enforced boundaries (Knowledge, Connectors, Templates, Ingestion, Compilation, Retrieval, Memory, Access, Platform), packaged as an engine, a server package and clients. It runs as role-selectable hosts (an API host, workers, a supervised parser host for native code, a migrator) or inside a host of your own. Every model is reached through Prism Gateway and `Microsoft.Extensions.AI`; every other dependency is a port with plugins. PostgreSQL is the only mandatory dependency. Read the [system overview](../architecture/system-overview.md) for the full picture, and [the Prism AI Suite](../Prism-AI/README.md) for where it sits.

## Where to go next

- [Quick start](../quickstart.md): a first cited answer from your own document
- [Core concepts](core-concepts.md): tenants, datasets, templates, strategies, memory, explained one by one
- [What works today](../current-status.md)
