# Glossary

**Level:** Beginner · **Status:** Available now — the terms of Prism-RAG as the context layer of the Prism AI suite

## In short

One-line definitions of the words used across Prism-RAG and these guides, in alphabetical order. Where a term has its own page, the definition links to it. The [system requirements](../../../design/product/requirements/system-requirements.md) and the [low-level design](../../../design/low-level-design/README.md) are the authority. Terms of the platform Prism-RAG was carved from that now belong to another component are listed at the end, with where they went.

| Term | Definition |
|---|---|
| **Access list (document)** | Who may read a document at its source, as a connector reports it, mapped to the tenant's subjects and groups by the host's principal directory. Retrieval, the toolset and answers show the document only to those principals, on every path. See [Access and API keys](../guide/access-and-api-keys.md). |
| **Agentic retrieval** | The strategy `agentic`: an agent of the host searches, reads and navigates the datasets with the retrieval toolset over several steps, within an effort level. Prism-RAG builds no agent; the host supplies `IAgenticRetriever`. See [Retrieval strategies](../guide/retrieval-strategies.md). |
| **Allow-list (plugins)** | The SHA-256 hashes of plugin assemblies that a host may load from disk (`Prism:Rag:Plugins:Load:AllowList`). See [Configuration and loading](../extending/configuration-and-loading.md). |
| **Answer** | A cited answer to a question, from `POST /rag/v1/answers`, streamed as events or given whole. Nothing of it is stored: the caller sends the history it needs. See [Answers and citations](../guide/answers-and-citations.md). |
| **Answer check** | An optional step of an answer: each factual sentence is checked against the sources it cites; an unsupported one causes one regeneration, and what is still unsupported is removed and listed as `unsupported`. |
| **API key** | A credential for software, `prk_<prefix>_<secret>`, sent as `Authorization: Bearer …`; it acts as the subject that made it, within the permissions and dataset scope it was given. |
| **Artifact (compiled)** | What compilation builds from a document or a dataset: a tree, a page index, a mind map, the graph of entities and relations, communities, a timeline, wiki pages, a skills directory. |
| **Building block** | A shared project under `src/BuildingBlocks/`: the shared kernel, the abstractions, the infrastructure, the migrations, the plugin SDK, the service defaults. |
| **Capability (plugin)** | A feature a provider declares so that Prism-RAG can adapt, for example server-side fusion in a search store. |
| **Catalogue port** | A port that many implementations serve at once, such as document parsers, chunkers, functions or strategies; a template or request names one by its identifier. Contrast with *infrastructure port*. |
| **Chunk** | The unit of indexed knowledge: a passage of a document with its position, metadata and enrichments. |
| **Citation** | A span of an answer's text and the numbers of the sources that support it. Markers (`[ID:n]`) written by the model are validated against the sources; uncited factual sentences may be attributed by similarity. `POST /rag/v1/citations:attribute` attributes a text the caller generated itself. |
| **Claim** | An atomic statement extracted from content, with the quote it rests on, found verbatim in its source chunk. |
| **Community** | A cluster of related entities of a dataset's graph, at one level of a hierarchy, with a report (title, summary, findings) written by a model; read by the global mode of the strategy `graph`. |
| **Compilation** | Building compiled artifacts from a dataset's chunks, incrementally, from a backlog, under a compilation template. See [Enrichment and knowledge compilation](../guide/enrichment-and-knowledge-compilation.md). |
| **Completeness** | Whether a retrieval or an answer finished its work, or stopped at a bound (rounds, budget, deadline, missing requirements), and which. A bounded step returns what it has, never an error. |
| **Conformance kit (TCK)** | The shared test suite every implementation of a port must pass, named `TCK-…`. See [Conformance kits](../extending/conformance-kits.md). |
| **Connector** | A plugin that reads content from an external system: object storage, web sites and feeds, SharePoint, Confluence, GitHub and others. |
| **Context layer** | What Prism-RAG is in the Prism AI suite: the component that gets an organisation's content in, understands it, and serves it as passages, a graph, memory or cited answers to the other components. |
| **Contract version** | The version (`major.minor`, 2.2 today) of the port contracts in `PrismRag.Abstractions`. A plugin loads when its major version matches the host's and its minor version is not newer. |
| **Contracts project** | `PrismRag.<Module>.Contracts`, the public face of a module. Modules reference one another only through these. |
| **Data source** | A configured connection to an external system through a connector, with its credential by reference. Linked to datasets, it is synchronised on a schedule. See [Data sources](../guide/data-sources.md). |
| **Dataset** | A collection of documents ingested under pinned templates and searched with one embedding model. |
| **Deployment profile** | A supported way to deploy: *Minimal* (one container and PostgreSQL), *Standard* (replicated hosts, optional specialised stores), *Scale* (Kubernetes, independent roles). See [Deployment profiles](../operate/deployment-profiles.md). |
| **Deviation** | A recorded difference between the plan and what was built, logged in [`STATUS.md`](../../../design/implementation/STATUS.md) with a correction of the plan or the design. |
| **Document** | One source file inside a dataset, with its generations, chunks, metadata and access list. |
| **Dynamic plugin** | A plugin loaded from a folder at start-up rather than compiled into the host. It must be enabled and on the allow-list. |
| **Effort level** | `low`, `medium`, `high` or `ultra`: the limits on model calls, tool calls, tokens and time of an agentic retrieval, which the host's retriever enforces. |
| **Embedding** | A numeric vector representing text, used for semantic search. Every embedding model is reached through Prism Gateway. |
| **Enrichment** | Model-generated additions to chunks, named by an ingestion template: keywords, questions, summaries, metadata, tags. |
| **Entity** | A named thing of a dataset's graph (a person, an organisation, a statute), of a type the ontology declares, with its relations and the chunks it was found in. |
| **Extraction** | A stage that asks a model for structured output under an extraction template: metadata, records, graph contributions, claims, memory items or an artifact's contribution, cleaned by supporting functions. |
| **Function (supporting)** | A deterministic function without effects, named by a template as `id@version`, that cleans or checks what a model produced (`dates.normalise@1`, `json.validate@1`) or that an extraction's model may call. See [Templates and skills](../guide/templates-and-skills.md). |
| **Fusion** | Combining the results of full-text and vector search into one ranking: `weighted-sum` or `rrf`. |
| **Generation (index)** | One complete indexed version of a document. Ingesting again builds a new generation and switches to it atomically; a failed run leaves the previous one searchable. |
| **Grant** | A role (`reader`, `editor`, `owner`) on one dataset, memory or template for a principal, `user:<subject>` or `group:<group>`, beyond the resource's sharing. |
| **Group** | A group of the identity provider, named in the caller's token; grants and access lists may name it. |
| **Host** | A runnable process: `PrismRag.Api`, `PrismRag.Worker`, `PrismRag.ParserHost`, `PrismRag.Migrator`, the `prism-rag` tool, or another application that embeds Prism-RAG through `AddPrismRag`. See [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md). |
| **Host interface** | Something the application Prism-RAG runs in supplies in place of a default: the authoriser, the principal directory, the audit sink, the agentic retriever, the skill script runner. See [Host interfaces](../extending/host-interfaces.md). |
| **Host role** | A slice of background work a host is configured to run (`Prism:Rag:Host:Roles`): `ingestion`, `compilation`, `sync`, `scheduler`, or all of them, besides `api`. |
| **Hybrid retrieval** | The strategy `hybrid`, the default: full-text and vector search fused, with optional reranking and model steps, through the one retrieval pipeline. |
| **Inbox / outbox** | Tables that make messaging reliable: an event is written to the *outbox* in the same transaction as the change that caused it, and a handler records it in its *inbox* so that it is applied once. Audit records travel the same way. |
| **Infrastructure port** | A port that exactly one provider serves in a deployment, chosen by `Prism:Rag:Plugins:<Port>:Provider`: search index, blob store, job queue, event bus, leases, secret store, usage sink, cache. |
| **Ingestion** | Turning a document into indexed chunks: the stages parse, chunk, enrich, extract, compile, embed and index, configured by the dataset's pinned ingestion templates, each stage keyed by its inputs and skipped when its result exists. |
| **Issuer** | An identity provider whose access tokens Prism-RAG trusts (`Prism:Rag:Access:Issuers`); a token names the tenant, the subject, the groups and the permissions or roles. |
| **Job queue** | The port through which background work is handed to workers. PostgreSQL is the default. |
| **Layout analysis** | Finding the regions of a page (text, titles, tables, figures), their reading order and table structure, with ONNX models run in the parser host. |
| **Lease** | A time-limited claim on a piece of work or a resource, so that only one worker acts on it at a time. |
| **Link (data-source link)** | A binding between a data source and a dataset, with a sync schedule. |
| **Manifest (plugin)** | What a plugin says about itself: id, display name, version, contract version, the ports it implements, stability, licence, required plugins, native dependencies, options type. |
| **MCP** | Model Context Protocol, an open protocol for exposing tools to models. Prism-RAG is an MCP server at `/mcp`: listing, retrieving, answering, the retrieval toolset, memory and skills as tools. See [Tools and the MCP server](../guide/tools-and-mcp.md). |
| **Memory** | A store of what a caller's conversations hold: messages, and items extracted from them (`raw`, `semantic`, `episodic` and others), searchable by user, agent and session, and forgettable by subject. See [Memory](../guide/memory.md). |
| **Microsoft.Extensions.AI** | The .NET abstractions (`IChatClient`, `IEmbeddingGenerator`) through which every model is reached, as Prism Gateway gives them. |
| **Migrator** | `PrismRag.Migrator`, which applies the database migrations, upserts the built-in templates and skills, and exits. Hosts refuse to start against a schema older than they need. |
| **Model target** | How a template or setting names a model, resolved by Prism Gateway at use: `route:<name>` (a route of the tenant), `default:<kind>` (the tenant's default chat, embedding or rerank model), or `connection/model` (a model of a gateway connection). A feature with no target takes the one `Prism:Rag:Models:Features` gives it. See [Models through Prism Gateway](../guide/models-through-prism-gateway.md). |
| **Modular monolith** | One application built from modules with enforced boundaries. Prism-RAG has nine modules, each a pair of projects. |
| **Module** | A bounded part of Prism-RAG: Knowledge, Connectors, Templates, Ingestion, Compilation, Retrieval, Memory, Access, Platform. |
| **Ontology** | A template of kind `ontology` that names a domain's entity types and relation types, so that extraction and the graph work in the domain's vocabulary. Built in: `general`, `organisation`, `legal`, `biomedical`. |
| **Operation** | A long-running request tracked by id, polled at `GET /rag/v1/operations/{id}`, such as a tenant's erasure or export. |
| **Parser host** | `PrismRag.ParserHost`, a supervised child process that runs native parsing code (PDF rendering, ONNX inference) so that a crash cannot take down a worker. |
| **Passage handle (`ref`)** | An opaque token on each retrieved passage that encodes its dataset, document, chunk and generation, signed by the deployment and valid for an hour. `POST /rag/v1/citations:attribute` accepts it, so that an answer can be attributed only to text the caller was given. |
| **Permission** | What a caller may do, `rag.<resource>.<action>`, from the token's claims, the role map, or the API key. |
| **pgvector** | The PostgreSQL extension for vector search, used by the default search store. |
| **Pin (template)** | The ordered list of ingestion templates a dataset uses, each pinned to a version; a document takes the first whose `match` accepts it. |
| **Pipeline (retrieval)** | The one sequence of steps every retrieval runs through, whatever strategy drives it: scope, access, query processing, recall, fusion, ranking, the generation guard. Scope, access and the generation guard always run. |
| **Plugin** | A replaceable implementation of one or more ports. See [Extending Prism-RAG](../extending/README.md). |
| **Port** | A published contract through which Prism-RAG reaches an external dependency or a processing step. See [Port reference](../extending/port-reference.md). |
| **Principal** | The caller a request runs as: a tenant, a subject, its groups and permissions. |
| **Principal directory** | The host interface that maps the principals a source reports to the tenant's subjects and groups; by default it passes them through. |
| **Prism AI Studio** | The suite's experience: the screens, solutions and designers. It holds the assistants, chat, the canvas and the user experience that Prism-RAG once had, and calls Prism-RAG for knowledge. |
| **Prism AI Suite** | The five components: Prism AI Studio on top, Prism-Agents, Prism Workflow, Prism-RAG as the context layer, and Prism Gateway. See [The Prism AI Suite](../Prism-AI/README.md). |
| **Prism-Agents** | The suite's agent runtime. It calls Prism-RAG for retrieval and memory and, in a host that has both, supplies Prism-RAG's agentic retriever and skill script runner. |
| **Prism Gateway** | The suite's model gateway. Prism-RAG obtains every chat, embedding and rerank model from it, with the tenant and the feature; usage and cost are in its ledger. |
| **Prism Workflow** | The suite's durable workflow runtime. A step of a workflow may call Prism-RAG for cited evidence; Prism-RAG runs no workflow. |
| **Problem details** | The standard JSON error format (`application/problem+json`, RFC 9457) every API error uses, with a stable `code`, `retryable` and a `traceId`. |
| **Profile** | A template of kind `profile` that names a whole RAG architecture (`naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki`) with the parameters a user may set. Applying it to a dataset pins its templates. |
| **Provider key** | The short name under which a plugin registers an infrastructure port implementation, for example `postgres` or `filesystem`, and by which configuration selects it. |
| **Prune** | Removing documents whose source item no longer exists. |
| **Rerank** | Re-scoring retrieval candidates with a dedicated relevance model, through Prism Gateway. |
| **Retrieval** | Finding the passages that best answer a question, `POST /rag/v1/retrieval`, under a retrieval template or a strategy and settings. See [Retrieval and search](../guide/retrieval-and-search.md). |
| **Retrieval priority** | A per-dataset score added to relevance when several datasets are searched together. |
| **Route group** | A group of Prism-RAG's routes (`Knowledge`, `Ingestion`, `Templates`, `Skills`, `Retrieval`, `Memory`, `Sources`, `Access`, `Administration` and others) that a host chooses to serve with `MapPrismRag`. |
| **Row-level security** | A PostgreSQL feature that filters rows by the current tenant inside the database, as a second line of tenant isolation behind the application's own checks. |
| **Search index** | The port that stores searchable records: PostgreSQL by default; Qdrant, Elasticsearch, OpenSearch, Azure AI Search or a VectorData connector as plugins. |
| **Secret store** | The port that keeps credentials (connector tokens, webhook secrets) encrypted: ASP.NET Core Data Protection by default; Vault, Azure Key Vault or AWS as plugins. |
| **Shared kernel** | `PrismRag.SharedKernel`: `Result`, `Error`, strongly typed ids, the tenant identifier, guards and paging primitives used everywhere. |
| **Skill** | A versioned folder of instructions (`SKILL.md`) and resources, and optionally scripts, that a template names to guide a model, or that any caller reads. Its version is its content's hash. See [Templates and skills](../guide/templates-and-skills.md). |
| **Similarity threshold** | The minimum relevance a retrieved chunk must reach. |
| **SSE** | Server-sent events, the streaming format of answers and of a dataset's ingestion progress. |
| **Stability (plugin)** | Stable, Preview or Experimental, as the plugin's manifest says. |
| **Stage** | One step of ingestion (parse, chunk, enrich, extract, compile, embed, index), whose result is stored under a key made of its inputs. |
| **Strategy** | How a retrieval drives the pipeline: `hybrid`, `corrective` (grades passages and corrects the query), `graph` (entities, relations and communities), `agentic` (a host's agent), and `sql` (table datasets). See [Retrieval strategies](../guide/retrieval-strategies.md). |
| **Subject** | The identifier of a caller in its identity provider (`sub`); what grants, access lists, memories and audit records name. |
| **Template** | A versioned, declarative document (`prism.rag/1.0`) that configures Prism-RAG, of one of six kinds: `ingestion`, `extraction`, `compilation`, `retrieval`, `ontology`, `profile`. Drafted, validated, tested and published; built-in ones are named `builtin/<name>`. See [Templates and skills](../guide/templates-and-skills.md). |
| **Tenant** | The isolation boundary: an opaque identifier of 1 to 64 characters that the host and the identity provider choose, named in every credential. Every row, record and blob carries it. |
| **Toolset (retrieval)** | Deterministic tools over the datasets: grep, keyword and semantic search of chunks, reading chunks in order, metadata search, navigating compiled structure and the graph. Routes under `/rag/v1/tools/…` and MCP tools. |
| **Top N** | The number of chunks returned or supplied to the model. |
| **Usage sink** | The port that would export usage records; model usage itself is recorded by Prism Gateway. |
| **Work package** | One unit of the plan, `C<phase>.<n>`, with its tests, code and checks. See [Specifications and work packages](../contributing/specifications-and-work-packages.md). |
| **Worker** | `PrismRag.Worker`, the host that runs background roles. |

## Terms that left Prism-RAG

These belonged to the platform Prism-RAG was carved from. They are not Prism-RAG's now.

| Term | Now |
|---|---|
| Assistant, chat, conversation, search app, embed token | Prism AI Studio; a cited answer without stored conversation is Prism-RAG's `POST /rag/v1/answers` |
| Agent, run, session, human-in-the-loop, tool (for agents), context provider | Prism-Agents |
| Canvas, node, ingestion pipeline as a graph, workflow, checkpoint | Prism AI Studio and Prism Workflow; ingestion is configured by templates |
| Channel | Prism AI Studio |
| Workspace, user, member, invitation, password, sign-in session | Prism AI Studio and the deployment's identity provider; Prism-RAG knows a tenant, subjects and groups |
| Model provider instance, model playground, OpenAI-compatible API | Prism Gateway |
| Sandbox | Prism-Agents' sandbox providers; Prism-RAG runs a skill's script only through a host's runner |
| Workflow host | Not needed: ingestion runs on Prism-RAG's own stage runner |
| Release R1–R5, `WP-p.n`, `FR-…`, `NFR-…` | The platform's plan and requirements, at the tag `prism-rag-platform-fixed-point`; Prism-RAG's are release 1.0, `C<p>.<n>` and `RAG-…` |

## Related

- [Core concepts](../getting-started/core-concepts.md): the same ideas, explained in order
- [FAQ](faq.md)
