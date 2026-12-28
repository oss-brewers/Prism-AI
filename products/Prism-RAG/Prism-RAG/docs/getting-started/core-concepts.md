# Core concepts

**Level:** Beginner → Intermediate · **Status:** Describes Prism-RAG as the context layer, as built in phases C0 to C6 (see [What works today](../current-status.md))

## In short

Everything in Prism-RAG belongs to a **tenant**. A tenant holds **datasets** of **documents**; each document is ingested under **templates** into **chunks** in a search index; questions are answered by **retrieval**, with a **strategy**, and optionally by an **answer** that cites its sources. **Memories** keep what conversations taught a caller; **skills** tell a model how to do a task. Callers are **subjects** of an identity provider, with **groups** and **permissions**. Every model comes from **Prism Gateway**, and every other external dependency is a **port** with **plugins**. This page introduces each idea in the order you meet it; the [glossary](../reference/glossary.md) gives one-line definitions.

## 1. Tenants and callers

- **Tenant**: the boundary that owns everything: datasets, templates, skills, memories, sources, keys. Tenants are isolated in the application, in the database (PostgreSQL row-level security on every tenant-owned table) and in every search and blob call, so a fault in one layer cannot leak data across.
- **Caller**: whoever sends a request, with a bearer token of an identity provider the deployment trusts or with an API key. A credential names the tenant, the **subject** (who), the **groups** and the **permissions** (`rag.knowledge.read`, `rag.knowledge.write`, `rag.knowledge.create`, `rag.templates.publish`, `rag.sources.manage`, `rag.admin.manage`).
- **Grant**: a role (`reader`, `editor`, `owner`) on one dataset or memory, given to a subject or a group.
- **Access list**: who may read a document, from its source's permissions; applied on every path.

Prism-RAG has no user accounts, sessions or screens of its own: the identity provider and Prism AI Studio own those. See [Access and API keys](../guide/access-and-api-keys.md).

## 2. Models

Prism-RAG neither hosts nor connects to model providers itself. Every chat, embedding and rerank model comes from **Prism Gateway**, run in process, which owns the connections, the catalogue, routes, defaults, credentials, quotas and the ledger of usage. Prism-RAG names a **model target** (`connection/model`, `route:<name>` or `default:<kind>`) and a **feature** (`answers.generate`, `ingestion.embed`, …) for each call. See [Models through Prism Gateway](../guide/models-through-prism-gateway.md).

## 3. Datasets, documents and ingestion

![What "RAG" means](images/rag-means.svg)

- A **dataset** is a collection of documents ingested under its pinned templates and searched with one **embedding model**.
- A **document** is one source file in a dataset: uploaded, imported from a URL, linked from the file store, or synced from a **data source**.
- **Ingestion** turns a document into searchable records through fixed **stages**: parse, chunk, enrich, extract, compile, embed, index. Each stage's result is stored under a key made of its inputs, so a stage that already ran with the same inputs is skipped, and a lost worker's run continues at the first stage without a result.
- A **chunk** is a passage of a document, with its pages, positions and heading path. Chunks can be inspected, corrected and disabled by hand.
- A **generation** is one complete indexed version of a document. A re-parse builds a new generation and switches to it in one step: search never sees a half-ingested document.

See [Datasets and documents](../guide/datasets-and-documents.md) and [Parsing and chunking](../guide/parsing-and-chunking.md).

## 4. Templates, skills and functions

- A **template** is a versioned declarative document of one of six kinds: **ingestion** (how a kind of content is parsed, chunked, enriched, extracted from and indexed), **extraction** (what a model pulls out, in what shape, into which target), **compilation** (what is built over a dataset), **retrieval** (the strategy, datasets, settings and answer), **ontology** (a domain's entity and relation types) and **profile** (a whole RAG architecture with parameters). Templates inherit, are validated, are tried on samples and are published as immutable versions identified by a hash.
- A **skill** is a folder with a `SKILL.md` of instructions and the files they mention; a template names it, and its instructions are what the model is told.
- A **function** is a deterministic, side-effect-free operation (normalise a date, resolve an entity, validate a schema) that a template applies to a model's output, or lets the model call.

See [Templates and skills](../guide/templates-and-skills.md).

## 5. Compiled knowledge

**Compilation** builds structured **artifacts** from chunks, per document and per dataset: summary trees with claims, page indexes, mind maps, timelines, wikis, a skills directory, and the **graph** of entities and relations with its **communities** and their reports. Compiled records are searched like chunks, and back navigation, graph retrieval and the graph tools. See [Enrichment and knowledge compilation](../guide/enrichment-and-knowledge-compilation.md).

## 6. Retrieval, strategies and answers

- **Retrieval** finds the passages that answer a question: keyword and vector search, fused, ranked, filtered by metadata and access, expanded. `POST /rag/v1/retrieval` returns them, each with a signed handle (`ref`) that cites it later.
- A **strategy** decides how the one pipeline is used: `hybrid`, `corrective` (grade and search again), `graph` (entities, relations and communities), `agentic` (a host's agent investigates) and `sql` (tables). Each is bounded and says whether it finished (**completeness**).
- An **answer** (`POST /rag/v1/answers`) is written by a chat model from the passages, with **citations**: spans of the text and the sources they rest on. An optional **answer check** removes what the sources do not support. Nothing of a question or an answer is stored: a caller that holds a conversation sends its history.
- The **toolset** (grep, keyword-only and meaning-only search, reading chunks, metadata search, navigation, graph neighbours) and the **MCP server** let an agent of the caller's investigate itself.

See [Retrieval and search](../guide/retrieval-and-search.md), [Retrieval strategies](../guide/retrieval-strategies.md), [Answers and citations](../guide/answers-and-citations.md) and [Tools and the MCP server](../guide/tools-and-mcp.md).

## 7. Memory

A **memory** keeps what a caller's conversations taught it: the messages written to it, and the **items** a model extracts from them (facts, events, procedures), searchable by end user, agent, session and time. An end user can be forgotten across every memory of the tenant. See [Memory](../guide/memory.md).

## 8. Ports, plugins and host interfaces

- A **port** is a contract for an external dependency or an extension point: the search store, the blob store, the queue, the secret store, parsers, chunkers, enrichers, compilers, functions, strategies, connectors, rerankers, web search, content scanners.
- A **plugin** implements ports. Each port has a **conformance kit**, a shared test suite every implementation must pass. PostgreSQL alone carries the relational store, the default search store (`pgvector` and full text), the queue and the leases.
- A **host interface** is what a host that embeds Prism-RAG may supply: its authoriser, its directory of principals, its audit sink, an agentic retriever, a runner for skills' scripts. Each has a default.

See [Extending Prism-RAG](../extending/README.md) and [Host interfaces](../extending/host-interfaces.md).

## 9. Hosts and roles

One build runs as several hosts: `PrismRag.Api` (the API, the MCP server, event streams, uploads; it may run every background role too), `PrismRag.Worker` (the roles `ingestion`, `compilation`, `sync`, `scheduler`), `PrismRag.ParserHost` (native parsing in a supervised child process), `PrismRag.Migrator` (schema migrations, then exits) and the command-line tool `prism-rag`. The smallest deployment is one container and PostgreSQL; the same build scales out to separate workers and specialised stores. Or a host of your own carries it in process ([Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)). See [Deployment profiles](../operate/deployment-profiles.md).

## What is not here

Assistants, agents, chat and conversations, workspaces with members and invitations, user accounts, model provider management, canvas workflows and the code sandbox were part of the platform Prism-RAG was built from. Each now belongs to another component of the Prism AI suite ([The Prism AI Suite](../Prism-AI/README.md)): the experience to Prism AI Studio, agents to Prism-Agents, models to Prism Gateway, workflows to Prism AI Workflow.

## Related

- [What is Prism-RAG?](what-is-prism-rag.md) · [Quick start](../quickstart.md) · [Glossary](../reference/glossary.md) · [System overview](../architecture/system-overview.md)
