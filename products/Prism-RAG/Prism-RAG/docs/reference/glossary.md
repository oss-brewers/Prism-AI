# Glossary

**Level:** Beginner · **Status:** Covers every release; terms for features that are not built yet describe the design

## In short

One-line definitions of the words used across the platform and this wiki, in alphabetical order. Product terms come from the [product glossary](../../../product/glossary.md), which is the authority. Technical terms used by the architecture, plugin and contributor pages are added here. Where a term has its own page, the definition links to it.

| Term | Definition |
|---|---|
| **ADR** | Architecture decision record: one significant design decision with its context, alternatives and consequences, numbered `ADR-nnn`. See [Decisions](../architecture/decisions.md). |
| **Agent** | A workflow built on the canvas from nodes and edges that combines models, retrieval, tools and logic to perform a task. Also the name of the canvas node that lets a model reason and call tools. See [Agents and workflows](../guide/agents-and-workflows.md). |
| **Agent Framework** | Microsoft Agent Framework for .NET, the library that runs every agent, workflow and ingestion pipeline in Prism-RAG. The platform builds no agent or graph engine of its own. |
| **Agentic retrieval** | A retrieval mode in which an agent plans, searches and reads over several steps before answering, as opposed to a single retrieval. |
| **Allow-list (plugins)** | The SHA-256 hashes of plugin assemblies that a host may load from disk (`PrismRag:Plugins:Load:AllowList`). See [Configuration and loading](../extending/configuration-and-loading.md). |
| **Anti-forgery token** | A token that a cookie-authenticated request must send in the `X-CSRF-TOKEN` header on any method other than GET or HEAD, to defeat cross-site request forgery. Requests with an API key or embed token are exempt. |
| **API key** | A workspace-scoped credential for software, sent as `Authorization: Bearer prismrag_…`, limited by scopes and an optional expiry. |
| **Application model (AppHost)** | `PrismRag.AppHost`, the .NET Aspire project that describes the whole system and starts it for local development, with a dashboard. See [Run it locally](../getting-started/run-locally.md). |
| **Artifact** | A structured knowledge product built by knowledge compilation: tree, page index, mind map, graph, timeline, wiki or skills. |
| **Assistant (chat assistant)** | A configured question-answering application over selected datasets. See [Chat assistants](../guide/chat-assistants.md). |
| **Audit log** | The platform's record of privileged and security-relevant actions, kept as a hash chain so that a changed or removed record is detectable. |
| **Blob store** | The port that stores files (originals, page images, intermediate outputs): a filesystem, S3, Azure Blob or Google Cloud Storage. |
| **Blueprint** | The planned topic and page structure produced before wiki pages are written by knowledge compilation. |
| **Bootstrap code** | The one-time code a new deployment's API host prints to its log while no user exists. It creates the first platform administrator. |
| **Building block** | A shared project under `src/BuildingBlocks/` that modules and plugins build on: the shared kernel, the abstractions, the infrastructure, the AI runtime, the plugin SDK, the service defaults. |
| **Canvas** | The visual editor for agents and ingestion pipelines. |
| **Capability (model)** | What a model can do: chat, embedding, rerank, vision, speech-to-text, text-to-speech, OCR, video understanding, decision. |
| **Capability (plugin)** | A feature a plugin declares so that the platform can adapt, for example server-side fusion in a search store. |
| **Catalogue port** | A port that many implementations serve at once, such as document parsers, model providers or tools. Contrast with *infrastructure port*. |
| **Channel** | A binding between a published assistant or agent and a messaging platform. |
| **Checkpoint** | A saved state of a workflow run from which it can resume. |
| **Chunk** | The unit of indexed knowledge: a passage of a document with its position, metadata and enrichments. |
| **Citation** | A link from a sentence of an answer to the chunk that supports it. |
| **Claim** | An atomic statement extracted from content, with its verbatim evidence and source chunk. |
| **Compilation template / template group** | The rules for producing one artifact type, and a bundle of such templates used by a pipeline's Compiler stage. |
| **Conformance kit (TCK)** | The shared test suite every implementation of a port must pass, named `TCK-…`. See [Conformance kits](../extending/conformance-kits.md). |
| **Connector** | A plugin that reads content from an external system. |
| **Context provider** | An Agent Framework component that adds information (retrieved knowledge, memory) to an agent's context before the model is called. |
| **Contract version** | The version (`major.minor`) of the port contracts in `PrismRag.Abstractions`. A plugin loads when its major version matches the host's and its minor version is not newer. |
| **Contracts project** | `PrismRag.<Module>.Contracts`, the public face of a module: commands, queries, DTOs, events, error codes. Modules reference one another only through these. |
| **Conversation** | One thread of messages with a chat assistant. |
| **Data source** | A configured connection to an external system through a connector. |
| **Dataset** | A collection of documents processed with one configuration and searched with one embedding model. |
| **Deployment profile** | A supported way to deploy: *Minimal* (one container and PostgreSQL), *Standard* (replicated hosts, optional specialised stores), *Scale* (Kubernetes, independent roles). See [Deployment profiles](../operate/deployment-profiles.md). |
| **Deviation** | A recorded difference between the plan and what was built, logged in `implementation/STATUS.md` together with a correction of the plan. |
| **Document** | One source file inside a dataset. |
| **Document access list** | Who may read a document at its source, as a connector reports it, mapped to the platform's users and groups; retrieval and the document's pages show the document only to them, to the workspace's owners and admins and to the dataset's owner. See [Workspaces and accounts](../guide/workspaces-and-accounts.md#documents-restricted-at-their-source). |
| **Dynamic plugin** | A plugin loaded from a folder at start-up rather than compiled into the host. It must be enabled and on the allow-list. |
| **Effort level** | Low, Medium, High or Ultra: the budget of steps, tool calls and tokens for agentic retrieval. |
| **Embed token** | A signed, expiring token that allows public use of exactly one published assistant, agent or search app, from allowed origins. |
| **Embedding** | A numeric vector representing text, used for semantic search. |
| **Enrichment** | Model-generated additions to chunks: keywords, questions, tags, summaries, metadata. |
| **FR / NFR** | Functional requirement (`FR-<AREA>-nnn`) and non-functional requirement (`NFR-<CATEGORY>-nnn`) in `product/`. |
| **Fusion** | Combining the results of full-text and vector search into one ranking. |
| **Generation (index)** | One complete indexed version of a document. Re-parsing builds a new generation and switches to it atomically. |
| **Grant** | An explicit role — viewer, editor or admin — on one resource for a member of its workspace or a provisioned group, beyond the resource's sharing scope. See [Workspaces and accounts](../guide/workspaces-and-accounts.md#grants-on-a-resource). |
| **Host** | A runnable process built from the solution: `PrismRag.Api`, `PrismRag.Worker`, `PrismRag.ParserHost`, `PrismRag.Migrator`, the `prismrag` CLI. |
| **Host role** | A slice of background work a host is configured to run (`PrismRag:Host:Roles`): ingestion, compilation, sync, runs, channels, scheduler, or all of them. |
| **Human-in-the-loop** | A workflow step that suspends a run until a person answers, for example to approve an action. |
| **Hybrid retrieval** | Retrieval that combines full-text and vector search. |
| **Inbox / outbox** | Tables that make messaging reliable: an event is written to the *outbox* in the same transaction as the change that caused it, and a handler records it in its *inbox* so that it is applied once. |
| **Infrastructure port** | A port that exactly one provider serves in a deployment, chosen by `PrismRag:Plugins:<Port>:Provider`: search index, blob store, job queue, event bus, leases, secret store, sandbox, usage sink. |
| **Ingestion** | Turning a document into indexed chunks by running a pipeline. |
| **Instance (provider instance)** | One set of credentials and an endpoint for a model provider. |
| **Job queue** | The port through which background work is handed to workers. PostgreSQL is the default. |
| **Knowledge compilation** | Building structured artifacts from chunks with a language model. |
| **Layout analysis** | Finding the regions of a page (text, titles, tables, figures), their reading order and table structure, with ONNX models run in the parser host. |
| **Lease** | A time-limited claim on a piece of work or a resource, so that only one worker acts on it at a time. |
| **Link (data-source link)** | A binding between a data source and a dataset, with a sync schedule. |
| **Manifest (plugin)** | What a plugin says about itself: id, display name, version, contract version, the ports it implements, stability, licence, required plugins, native dependencies, options type. |
| **MCP** | Model Context Protocol, an open protocol for exposing tools and data to models. Prism-RAG is both an MCP client (agents call MCP tools) and an MCP server. |
| **Memory** | A store of what assistants and agents learn across conversations: raw, semantic, episodic and procedural items. |
| **Microsoft.Extensions.AI** | The .NET abstractions (`IChatClient`, `IEmbeddingGenerator`) through which every model is reached. |
| **Migrator** | `PrismRag.Migrator`, which applies database migrations and search-index definitions and exits. Hosts refuse to start against a schema they do not match. |
| **Modular monolith** | One application built from modules with enforced boundaries. Prism-RAG has twelve modules, each a pair of projects. |
| **Module** | A bounded part of the platform (Identity, Platform, Models, Knowledge, Ingestion, Compilation, Retrieval, Conversations, Agents, Memory, Connectors, Channels). |
| **Naive mode** | A single retrieval followed by answer generation. |
| **Node** | One step on the canvas. |
| **OpenAI-compatible API** | An endpoint set under `/openai/v1` that existing OpenAI client libraries can call for chat, models and embeddings. |
| **Operation** | A long-running request tracked by id, polled at `GET /api/v1/operations/{operationId}`. |
| **Parent-child chunks** | Small child chunks used for matching, each belonging to a larger parent chunk returned as context. |
| **Parser host** | `PrismRag.ParserHost`, a supervised child process that runs native parsing code (PDF rendering, ONNX inference) so that a crash cannot take down a worker. |
| **pgvector** | The PostgreSQL extension for vector search, used by the default search store. |
| **Pipeline (ingestion pipeline)** | The graph of stages that processes a document: Parser, Chunker, Transformer, Compiler, Indexer. |
| **Plugin** | A replaceable implementation of one or more ports. See [Extending Prism-RAG](../extending/README.md). |
| **Prism AI Suite** | The name for Prism-RAG and Prism Workflow used together: knowledge with citations, and governed, durable processes. Not a product of its own. See [The Prism AI Suite](../Prism-AI/README.md). |
| **Prism Workflow** | A .NET workflow runtime and HTTP host of the same owner, built on Agent Framework workflows, with approval gates, an event history and an event broker. Designed as an optional workflow host of Prism-RAG (ADR-028). See [Prism Workflow as Prism-RAG's workflow host](../Prism-AI/prism-workflow-as-workflow-host.md). |
| **Port** | A published contract through which the platform reaches an external dependency or a processing step. See [Port reference](../extending/port-reference.md). |
| **Problem details** | The standard JSON error format (`application/problem+json`, RFC 9457) every API error uses. |
| **Provider key** | The short name under which a plugin registers an infrastructure port implementation, for example `postgres` or `filesystem`, and by which configuration selects it. |
| **Prune** | Removing documents whose source item no longer exists. |
| **Release (R1–R5)** | A shippable increment of the product: R1 MVP, R2 document intelligence, R3 agents (general availability), R4 knowledge and reach, R5 enterprise hardening. |
| **Rerank** | Re-scoring retrieval candidates with a dedicated relevance model. |
| **Retrieval priority** | A per-dataset score added to relevance when several datasets are searched together. |
| **Row-level security** | A PostgreSQL feature that filters rows by the current workspace inside the database, as a second line of tenant isolation behind the application's own checks. |
| **Run** | One execution of an agent or pipeline. |
| **Sandbox** | The isolated environment in which code written by a user or a model runs. |
| **Search app** | A search-style application over datasets with an optional summary, related searches and a mind map. |
| **Search index** | The port that stores chunks for full-text and vector search: PostgreSQL by default; Qdrant, Elasticsearch, OpenSearch or Azure AI Search as plugins. |
| **Secret store** | The port that keeps credentials (model API keys, connector tokens) encrypted: ASP.NET Core Data Protection by default; Azure Key Vault or HashiCorp Vault as plugins. |
| **Session (agent)** | The conversational state of an agent across runs. |
| **Session (sign-in)** | A signed-in person's cookie-based session in the web client or CLI. |
| **Shared kernel** | `PrismRag.SharedKernel`: `Result`, `Error`, strongly typed ids, the clock, guards and paging primitives used everywhere. |
| **Sharing scope** | Private (creator only) or Workspace (all members, by role). |
| **Similarity threshold** | The minimum relevance a retrieved chunk must reach. |
| **Skills** | A navigable, summarised directory of a dataset for agents; also reusable instruction packages attachable to agents. |
| **SSE** | Server-sent events, the streaming format for chat answers and run progress. |
| **Stability (plugin)** | Stable, Preview or Experimental. A host can refuse anything but stable plugins in production. |
| **Template (chunking)** | A built-in parsing and chunking method for a kind of document: `general`, `qa`, `manual`, `table`, `paper`, `book`, `laws`, `presentation`, `picture`, `one`, `audio`, `email`. |
| **Thinking mode** | The retrieval behaviour chosen per message: Naive or Agentic. |
| **Tool** | A function an agent can call. |
| **Top N** | The number of chunks returned or supplied to the model. |
| **Transformer** | The pipeline stage that performs enrichment. |
| **Usage sink** | The port that receives metered usage (tokens, calls) for export. |
| **Work package (WP)** | One unit of the build plan, `WP-<phase>.<n>`, with its tests, code, coverage and checks. See [Specifications and work packages](../contributing/specifications-and-work-packages.md). |
| **Worker** | `PrismRag.Worker`, the host that runs background roles. |
| **Workflow host** | The port behind which workflow runs are executed, kept durable, suspended, resumed and recovered. The built-in host runs on PostgreSQL alone; Prism Workflow is an optional one. |
| **Workspace** | The tenancy boundary that owns resources, members, model configuration and usage. |

## Related

- [Core concepts](../getting-started/core-concepts.md): the same ideas, explained in order
- [Product glossary](../../../product/glossary.md)
- [FAQ](faq.md)
