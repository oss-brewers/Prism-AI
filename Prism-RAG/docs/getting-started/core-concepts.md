# Core concepts

**Level:** Beginner → Intermediate · **Status:** Concepts span all releases; each section names the release that delivers it (see [What works today](../current-status.md))

## In short

Everything in Prism-RAG belongs to a **workspace**. A workspace holds **datasets** of **documents**. Each document is cut into **chunks** and indexed. **Assistants** and **agents** answer questions by retrieving those chunks and handing them to a **model**, and the answer cites the chunks it used. Every external dependency, from models and storage to search and parsers, is reached through a **port** and implemented by a **plugin**. This page introduces each idea in the order you meet it; the [glossary](../reference/glossary.md) gives one-line definitions.

## The map

```mermaid
flowchart TB
    PL[Platform<br/>one deployment] --> WS[Workspace<br/>the tenancy boundary]
    WS --> MEM[Members and roles]
    WS --> KEY[API keys]
    WS --> MP[Model provider instances<br/>and default models]
    WS --> DS[Datasets]
    DS --> DOC[Documents]
    DOC --> CH[Chunks<br/>in an index generation]
    WS --> AS[Chat assistants]
    AS --> CONV[Conversations]
    WS --> AG[Agents]
    AG --> RUN[Runs and sessions]
    WS --> SRC[Data sources]
    SRC -. sync into .-> DS
    WS --> CHAN[Channels]
    CHAN -. publish .-> AS
    CHAN -. publish .-> AG
    AS -. retrieve from .-> DS
    AG -. retrieve from .-> DS
```

## 1. Platform, workspaces and people

*Available now.*

- **Platform**: one deployment of Prism-RAG. It has one or more **platform administrators**, who manage settings, the audit log and the deployment as a whole. A new deployment has no usable account until the first administrator is created with a one-time **bootstrap code** that the API host prints to its log.
- **Workspace**: the boundary that owns everything else: members, model configuration, datasets, assistants, agents and usage. Workspaces are isolated from one another in the application *and* in the database (PostgreSQL row-level security), so a fault in one layer still cannot leak data across. Every user gets a **personal workspace** at sign-up and can be a member of others. You switch the *active* workspace, and every list and operation is scoped to it.
- **Roles** inside a workspace:

| Role | Can |
|---|---|
| **Viewer** | Read and use shared resources |
| **Editor** | Also create resources and edit shared ones. The default role for an invitation |
| **Admin** | Also manage members, sharing and workspace configuration |
| **Owner** | Everything, including deleting or transferring the workspace |

- **Invitations** are sent by e-mail and grant nothing until accepted; invitees can decline, members can leave.
- **Sharing scope**: shareable resources (datasets, agents, ingestion pipelines, memories, search apps) are either **Private** (only the creator) or **Workspace** (all members, by role). Chat assistants and their conversations are private to their creator unless shared.

## 2. Credentials

*Available now; embed tokens become usable when publishing arrives in R3.*

| Credential | Who uses it | For |
|---|---|---|
| **Session** | A person in the web client or CLI | Everything that person may do |
| **API key** | Software calling the API | One workspace, limited by its scopes and expiry. Keys are created and revoked from a signed-in session only, and their secret is shown once |
| **Embed token** | An anonymous visitor of a page that embeds a widget | Exactly one published assistant, agent or search app, from allowed origins only, until it expires |

## 3. Models

*Designed: release R1 (WP-2.1 to WP-2.9).*

Prism-RAG does not ship or host language models; you connect your own.

- A **model provider** is a family of model APIs, such as OpenAI, an OpenAI-compatible server, Azure OpenAI, Anthropic, Google, Amazon Bedrock or Ollama. Each family is one plugin.
- A **provider instance** is one set of credentials and one endpoint for a provider. A workspace can have several.
- A model has **capabilities**: chat, embedding, rerank, vision, speech-to-text, text-to-speech, OCR, video understanding, decision.
- Each workspace picks **default models** per capability, and every feature can override them.
- All calls go through the **model gateway**, which adds resilience, token budgeting, usage metering and tracing on top of `Microsoft.Extensions.AI`.

See [Model providers](../guide/model-providers.md).

## 4. Datasets, documents and ingestion

*Designed: R1 for the basics (Phase 3), R2 for document intelligence (Phase 5), R3 for custom pipelines (WP-6.13).*

- A **dataset** is a collection of documents processed with one configuration and searched with one **embedding model**.
- A **document** is one source file in a dataset: uploaded, or synced from a data source.
- **Ingestion** turns a document into searchable chunks by running an **ingestion pipeline**, a graph of stages:

```mermaid
flowchart LR
    F[File] --> PA[Parser] --> CK[Chunker] --> TR[Transformer<br/>enrichment] --> CO[Compiler<br/>optional] --> IX[Indexer] --> SI[(Search index)]
```

| Stage | Does |
|---|---|
| **Parser** | Reads the file into a structured document: blocks of text, headings, tables, figures, and page positions where the format has them. For PDFs, *layout analysis* finds columns, tables and reading order, and OCR reads scanned pages |
| **Chunker** | Cuts the structured document into **chunks** according to a **template** |
| **Transformer** | *Enrichment*: asks a model for keywords, likely questions, tags, a summary or metadata per chunk |
| **Compiler** | *Knowledge compilation* (optional): builds artifacts such as a mind map or a graph from the chunks |
| **Indexer** | Embeds the chunks and writes them to the search index |

- A **chunking template** is a built-in parsing and chunking method for a kind of document: `general`, `qa`, `manual`, `table`, `paper`, `book`, `laws`, `presentation`, `picture`, `one`, `audio`, `email`. A legal text is split by article, a FAQ by question-and-answer pair, a slide deck by slide. R1 ships `general` and `one`; R2 adds the rest.
- **Parent-child chunks**: small child chunks are used to *match* a question, and the larger parent they belong to is what the model *reads*.
- An **index generation** is one complete indexed version of a document. Re-parsing builds a new generation beside the old one and switches over atomically, so search never sees a half-processed document.
- Every pipeline compiles to a **Microsoft Agent Framework workflow** with durable checkpoints, so a run that is interrupted resumes where it stopped.

See [Datasets and documents](../guide/datasets-and-documents.md) and [Parsing and chunking](../guide/parsing-and-chunking.md).

## 5. Retrieval

*Designed: R1 (WP-4.1 to WP-4.5); reranking and metadata filters in R2 (WP-5.10).*

- **Embedding**: a vector of numbers that represents the meaning of a text. Two passages about the same thing have vectors that are close together.
- **Hybrid retrieval** runs two searches and combines them:
  - **full-text search** finds the exact words and identifiers (a part number, a clause number);
  - **vector search** finds passages with the same meaning in different words.
- **Fusion** merges the two result lists into one ranking. **Reranking** optionally re-scores the top candidates with a dedicated relevance model.
- **Similarity threshold** drops chunks below a minimum relevance; **top N** is how many chunks reach the model. **Retrieval priority** boosts some datasets when several are searched together.
- **Retrieval testing** lets you type a query and see the ranked chunks with their scores, so you can tune a dataset before anyone chats with it.

See [Retrieval and search](../guide/retrieval-and-search.md) and the [retrieval pipeline](../architecture/retrieval-pipeline.md) for the formulas.

## 6. Assistants, conversations and citations

*Designed: R1 (WP-4.5 to WP-4.10).*

- A **chat assistant** is a configured question-answering application over selected datasets: a model, a prompt, retrieval settings.
- A **conversation** is one thread of messages with an assistant.
- A **citation** links a sentence of the answer to the chunk that supports it. In the web client you hover over it to see the passage, or click it to open the source page.
- **Thinking mode** is chosen per message: **Naive** (one retrieval, then the answer) or **Agentic** (an agent plans, searches several times and reads before answering; R4).

See [Chat assistants](../guide/chat-assistants.md).

## 7. Agents and workflows

*Designed: R3 (Phase 6).*

- An **agent** is a workflow built on the **canvas** from **nodes** connected by edges. Nodes include models that reason and call tools, retrieval, routing, loops, code and human input. *Agent* is also the name of the node that lets a model reason and call tools.
- A **tool** is a function an agent can call: retrieval, web search, HTTP, SQL, code, e-mail, or anything an **MCP** server exposes. MCP (Model Context Protocol) is an open protocol for exposing tools and data to models.
- The **sandbox** is the isolated environment where code written by a user or a model runs.
- A **run** is one execution of an agent or pipeline. A **checkpoint** is a saved state from which a run can resume. A run that needs a person, for example an approval, suspends and resumes when the person answers (*human-in-the-loop*).
- A **session** is an agent's conversational state across runs.
- Agents have **versions**. A published version can be called through the API, embedded in a website, or bound to a chat platform.
- Runs are executed by a **workflow host**. The built-in host needs only PostgreSQL; Prism Flowline is an optional alternative.

See [Agents and workflows](../guide/agents-and-workflows.md) and [Tools, MCP and sandbox](../guide/tools-mcp-and-sandbox.md).

## 8. Deeper knowledge and wider reach

*Designed: R4 (Phases 7 and 8).*

| Concept | What it is |
|---|---|
| **Agentic retrieval** | An agent plans, searches and reads over several steps, within an **effort level** (Low, Medium, High, Ultra) that caps steps, tool calls and tokens |
| **Knowledge compilation** | A model builds structured **artifacts** from a dataset's chunks: tree, page index, mind map, graph, timeline, wiki, skills |
| **Memory** | What assistants and agents learn across conversations: raw, semantic, episodic and procedural items |
| **Search app** | A search-style application over datasets, with an optional summary, related searches and a mind map |
| **Data source** | A connection to an external system (storage, wiki, mail, code, tickets) through a **connector**. A **link** binds a data source to a dataset with a sync schedule; **prune** removes documents whose source item has gone |
| **Channel** | A binding between a published assistant or agent and a messaging platform |

## 9. Ports and plugins

*The contracts, loader and SDK are available now; most implementations arrive with the feature that needs them.*

This is the idea that makes Prism-RAG replaceable piece by piece.

- A **port** is a published contract (a C# interface) through which the platform reaches an external dependency or a processing step: the search index, the blob store, the job queue, the secret store, model providers, document parsers, chunkers, connectors, channels, tools, workflow nodes, and more.
- A **plugin** is a replaceable implementation of one or more ports, packaged as a .NET assembly with a **manifest** (its id, version, the ports it implements, its licence).
- **Infrastructure ports** have exactly one active provider, chosen by configuration: "use PostgreSQL for search", "use S3 for blobs". **Catalogue ports** can have many active implementations side by side: every parser, every model provider, every tool.
- A **capability** is a feature a plugin declares so that the platform can adapt. For example, a search store that can fuse results itself is left to do so.
- A **conformance kit** is the shared test suite every implementation of a port must pass. A plugin is finished when its kit passes.

See [Extending Prism-RAG](../extending/README.md).

## 10. Hosts and roles

*Available now: the API host, the worker, the migrator, the CLI and the local application model. The parser host is a placeholder until its protocol arrives with WP-5.1 (R2); deployment profiles arrive with WP-4.12 and WP-9.7.*

One build runs as several processes:

| Host | Does |
|---|---|
| `PrismRag.Api` | All inbound HTTP: the API, streaming, authentication, serving the web client |
| `PrismRag.Worker` | Background work, by **role**: ingestion, compilation, sync, runs, channels, scheduler |
| `PrismRag.ParserHost` | A supervised child process for native parsing code (PDF rendering, ONNX models), restarted if it fails |
| `PrismRag.Migrator` | Applies database migrations, then exits. Hosts refuse to start against a schema they do not match |
| `prismrag` | The command-line tool |

In the smallest deployment the API host runs every worker role itself, which gives a single application container plus PostgreSQL.

## Related

- [Glossary](../reference/glossary.md)
- [What is Prism-RAG?](what-is-prism-rag.md)
- [System overview](../architecture/system-overview.md)
- [Product glossary](../../../product/glossary.md) and [functional requirements](../../../product/02-functional-requirements.md)
