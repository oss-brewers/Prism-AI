# Prism-RAG System Requirements

| | |
|---|---|
| Status | Draft 0.2. Draft 0.1 was a proposal to the owner; on 2026-12-26 the owner asked for the plan to be built, which this draft takes as acceptance of decision R9 and of open questions 1, 4 and 5, and added domain ontologies and RAG profiles (sections 7.22 and 7.23). It states the requirements of Prism-RAG as the context and knowledge layer, which the [change document](../../../../../design/design-changes/prism-rag-changes.md), draft 0.3, proposes. Decision R1 is the owner's; the others are positions this document proposes (section 2). **On 2026-12-30:** the owner decided the change before any release (the request of 2026-12-26 to build it), and it is built: all 58 work packages of the [plan](../../implementation/STATUS.md) are done. Nothing is released; the first release of Prism-RAG will be the context layer, and the platform as first built is kept, unreleased, under the tag `prism-rag-platform-fixed-point` (decision R9); the positions of section 2 are built, with the deviations of the plan's status, section 5 |
| Date | 2026-12-26 (draft 0.1: 2026-12-24) |
| Scope | Version 1.0 of the product as a context layer |
| Companions | [Architecture](../../architecture/prism-rag-architecture.md); [design](../../design/README.md); [low-level technical design](../../low-level-design/README.md) |
| Continues | The functional (`docs/product/02-functional-requirements.md` of the platform, at the tag `prism-rag-platform-fixed-point`) and non-functional (`docs/product/03-non-functional-requirements.md` of the platform, at the tag `prism-rag-platform-fixed-point`) requirements of the platform as built, for the areas that stay. Those documents keep their identifiers; this one cites them |

## 1. Purpose

Prism-RAG is the context and knowledge layer of the Prism AI suite: the backend on which retrieval-augmented generation is built, in four forms. Plain RAG finds passages and answers from them. GraphRAG answers from entities, their relations and the communities they form. Agentic RAG lets an agent search, read and search again. Corrective RAG grades what it found and corrects itself before it answers.

It does three things. It gets an organisation's content in, from uploads and from the systems where the content lives. It understands that content: it parses, chunks, enriches, extracts and compiles it, under templates that an organisation can write for its own kinds of document. And it serves what it knows to whatever asks, with every statement traceable to its source: as passages, as a graph, as memory, or as a cited answer.

It is a backend and nothing more. It has an API, an MCP server and clients. It has no screen, no agent, no workflow, no model gateway and no user accounts. The suite has an owner for each of those, and Prism-RAG uses one of them, Prism Gateway, for every model.

Version 1.0 is not written from nothing. Prism-RAG was built as a platform, and its knowledge side is that platform's code, kept. What is new is what a backend needs and a platform hid: templates, a skill library, supporting functions, retrieval strategies and a stateless answer.

## 2. Decisions

| # | Decision | Status | Where it shows |
|---|---|---|---|
| R1 | Prism-RAG is purely the context and knowledge layer, for building RAG, GraphRAG, agentic RAG and corrective RAG backends. Everything unrelated leaves it | Taken by the owner, 2026-12-24 | Throughout; section 11 |
| R2 | Ingestion and extraction are templated, with skills and supporting functions | Taken by the owner, 2026-12-24 | Sections 7.6 to 7.9 |
| R3 | Every model is obtained from Prism Gateway. The core depends on `Microsoft.Extensions.AI` and the gateway's abstractions, and on no other product of the suite | Proposed | RAG-PLT-1, RAG-PLT-2 |
| R4 | Ingestion is a line of idempotent stages on the job queue. Prism-RAG has no workflow engine | Proposed | RAG-ING-6, RAG-PLT-3 |
| R5 | Retrieval strategies share one pipeline, so that access, generations and scores are the same in all of them | Proposed | Section 7.12 |
| R6 | Prism-RAG generates a cited answer and stores no conversation | Proposed | RAG-ANS-1, RAG-ANS-7 |
| R7 | The caller brings its identity: a tenant and a principal. Prism-RAG holds grants and document access lists, and no user | Proposed | Section 7.16 |
| R8 | What the platform had inside and a host now supplies is a host interface with a default: audit, agentic retrieval, a runner for skill scripts, a directory of principals | Proposed | Section 7.19 |
| R9 | The first release is the context layer. The platform as built is tagged and not released under this name | Proposed; it reverses rule 1 of the simplification plan. Taken by the owner: the request of 2026-12-26 to build the plan, stated on 2026-12-30 as a decision taken before release | Section 7.20 |
| R10 | PostgreSQL is the only mandatory service. Prism-RAG targets .NET 11, uses the names of the suite contract and is open source under the Apache License 2.0 | Proposed, from the owner's suite decisions of 2026-12-23 | Section 8 |

## 3. Terms

| Term | Meaning |
|---|---|
| Tenant | An isolated customer of the host. In the suite it is a workspace of Prism AI Studio. Prism-RAG knows it as an identifier |
| Principal | Who asks: a subject and its groups, from the caller's token, or a key's scope |
| Dataset | A named collection of documents with one embedding model |
| Document | One item of content in a dataset, with the file it came from |
| Generation | One complete indexing of a document. A document has one active generation, which is what a search sees |
| Chunk | A passage of a document, with its positions in the source |
| Record | What the search store holds: a chunk, a summary, a claim, an entity, a community report, a memory item |
| Data source | A connection to a system that holds content, linked to datasets and synchronised |
| Template | A versioned, declarative document that configures ingestion, extraction, compilation or retrieval |
| Skill | A folder of instructions and files that guides a model in an extraction, in the Agent Skills form |
| Function | A named, versioned, deterministic operation that a template applies to clean, map or check a value |
| Artifact | Compiled knowledge: a tree, a page index, a mind map, a graph, a community, a timeline, a wiki page, a navigation directory, a claim |
| Strategy | A way to retrieve: hybrid, graph, corrective, agentic or SQL |
| Passage | A chunk or other record returned by a retrieval, with its source and scores |
| Citation | A span of an answer and the sources that support it |
| Memory | A store of conversation messages and of the items extracted from them |
| Stage | One step of ingestion: parse, chunk, enrich, extract, compile, embed, index |
| Host | The application that embeds Prism-RAG: its own API host, or the suite's |
| Port | An interface that a plugin implements |

## 4. Users

| User | What they need from Prism-RAG |
|---|---|
| Application developer | Call one operation and get passages, or a cited answer, for the user who asked |
| Agent developer | Give an agent knowledge, memory and search tools, over an API, over MCP or in process |
| Knowledge engineer | Connect sources; write templates for the organisation's kinds of document; see whether retrieval finds the right passages |
| Template author | Describe an extraction with a schema, a skill and functions, try it on a sample, and publish it |
| Plugin author | Add a parser, a chunker, a store, a function or a strategy as a package, and prove it with a published kit |
| Operator | Install and upgrade; set a tenant's limits; watch ingestion and retrieval; erase a tenant |
| Security reviewer | See who may read what, what leaves the deployment, and that one tenant cannot reach another |

## 5. Conventions

Each requirement has an identifier and a priority:

- **Must**: required for version 1.0.
- **Should**: expected in 1.0, and may slip to a later 1.x release with a recorded reason.
- **Could**: wanted, and not planned for 1.0.

Identifiers are stable and start with `RAG-`. *Continues* names the requirements of the platform as built that a section keeps; they are met by code that exists. *New* marks a section with no predecessor.

## 6. What Prism-RAG builds on

| Dependency | For | Kind |
|---|---|---|
| PostgreSQL, with `pgvector` | The system of record; the default search store, queue and leases | Mandatory |
| Prism Gateway | Every chat, embedding and reranking model; usage, cost and quotas for them | Mandatory, in process |
| A model endpoint | Reached through Prism Gateway | Mandatory |
| A blob store | Source files and stage results. A local volume by default | Mandatory; a plugin |
| A specialised search store, a broker, a cache, a content scanner, a web search provider | Capacity and optional features | Optional; plugins |
| Prism-Agents | Agentic retrieval, and a sandbox for skill scripts, supplied by a host that has it | Optional |

Section 7.21 lists what Prism-RAG needs of other components that they do not yet offer.

## 7. Functional requirements

### 7.1 Datasets, files and documents

*Continues: FR-DS, FR-FILE, FR-ING-001 to FR-ING-013, FR-CHK.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-KNW-1 | A dataset is created with a name, a language, an embedding model and an ordered list of ingestion templates. Its embedding model can be changed only by re-embedding | Must |
| RAG-KNW-2 | A document is added to a dataset by upload, by URL, from the file store or by a connector. Content is stored once for a tenant, by its hash | Must |
| RAG-KNW-3 | A document has a status that follows its latest ingestion run, and one active generation. A failed or cancelled run leaves the previous generation searchable | Must |
| RAG-KNW-4 | Documents carry metadata: built-in fields, fields a tenant defines with a type, and fields an extraction fills. Metadata can be filtered on at retrieval | Must |
| RAG-KNW-5 | A document's chunks can be listed, read with their positions, edited, added, disabled and deleted. A manual change survives an index rebuild | Must |
| RAG-KNW-6 | A dataset has a priority that ranking uses, and can be a source of tags for others | Should |
| RAG-KNW-7 | Uploads are streamed, resumable, bounded in size and count, checked for archive bombs, and scanned where a scanner is configured. A file that fails the scan is quarantined and never parsed | Must |
| RAG-KNW-8 | Deleting a document removes its records, its stage results and its rows, and content that nothing else refers to | Must |
| RAG-KNW-9 | Rows of a table dataset are also kept in a relational form that a read-only query can ask | Must |

### 7.2 Sources

*Continues: FR-CON.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-SRC-1 | A data source is a connector with its settings and a credential, held by reference in the secret store. It is tested before it is saved | Must |
| RAG-SRC-2 | A data source is linked to a dataset with a scope and a schedule. A sync brings new and changed items and resumes from a checkpoint | Must |
| RAG-SRC-3 | A prune removes documents whose source item is gone. An incomplete listing removes nothing, and a removal above a threshold waits for confirmation | Must |
| RAG-SRC-4 | Where a connector reports who may read an item, that list is kept with the document and enforced at retrieval | Must |
| RAG-SRC-5 | Version 1.0 ships the thirteen connectors the platform has: object storage, productivity suites, wikis, source code hosting, WebDAV, sitemaps, feeds and a generic REST connector | Must |
| RAG-SRC-6 | OAuth connectors are authorised through a flow that the API starts and completes, with tokens refreshed without a person | Must |

### 7.3 Ingestion

*Continues: FR-ING-001 to FR-ING-013. Changed: no canvas pipeline.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-ING-1 | A document is ingested by a run of seven stages in a fixed order: parse, chunk, enrich, extract, compile, embed, index. A stage a template leaves out is skipped | Must |
| RAG-ING-2 | Each stage stores its result under a key made of its inputs and settings. A stage whose result exists does no work | Must |
| RAG-ING-3 | A run that loses its worker continues on another at the first stage without a result, and repeats no model call that was cached | Must |
| RAG-ING-4 | A run can be cancelled and retried. A retry resumes at the failed stage | Must |
| RAG-ING-5 | Progress of a dataset's runs reaches a client as a resumable event stream, and each run keeps a log | Must |
| RAG-ING-6 | Ingestion needs a job queue and a lease, and no workflow engine | Must |
| RAG-ING-7 | Jobs are leased fairly across tenants, so that one tenant's backlog does not starve another's | Must |
| RAG-ING-8 | Indexing a run writes a new generation and activates it atomically. No search sees a mixture of two generations of one document | Must |
| RAG-ING-9 | Budgets for pages, images, tokens and time apply. What exceeds one is skipped with a warning, and the run continues | Must |
| RAG-ING-10 | A change of a dataset's templates is applied to new documents, or to existing ones on request, with a count before it starts | Must |

### 7.4 Parsing

*Continues: FR-PARSE.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-PRS-1 | Parsers produce one model of a document: ordered blocks (heading, paragraph, list item, table, figure, formula, code, header and footer, media segment, record), each with its position on its page | Must |
| RAG-PRS-2 | Version 1.0 parses PDF, office documents, text and Markdown, web pages, email, images, audio and video | Must |
| RAG-PRS-3 | PDF is parsed as plain text, with layout analysis, through a vision model, or by a remote service, as the template says | Must |
| RAG-PRS-4 | Native parsing runs in a supervised child process with limits on time, memory and pages. A crash does not stop the worker, and a second crash on the same input fails the run | Must |
| RAG-PRS-5 | Layout analysis runs on a CPU, from a model pack that is installed by a command and verified by hash | Must |

### 7.5 Chunking and enrichment

*Continues: FR-CHUNK, FR-ENR.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-CHK-1 | A token chunker and a title chunker, and a chunker for each of the built-in kinds of document: single chunk, question and answer, table, manual, paper, book, laws, presentation, picture, audio, email | Must |
| RAG-CHK-2 | A chunk keeps its positions, pages and heading path. Its identifier is derived from its content, so that an unchanged chunk keeps its identifier across runs | Must |
| RAG-CHK-3 | Parent and child chunks: children are searched, and the parent is returned | Must |
| RAG-CHK-4 | Enrichment adds keywords, questions, a contextual summary and tags to chunks, each by a stored prompt that a template may replace | Must |
| RAG-CHK-5 | An enrichment that fails is a warning and the chunk continues, unless the template marks it required | Must |

### 7.6 Templates

*New. Replaces FR-ING-020, FR-ING-021 and FR-ING-030 to FR-ING-033, FR-CHUNK-010 and FR-KC template groups.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-TPL-1 | A template is a declarative document of one of four kinds: ingestion, extraction, compilation, retrieval. It can be written in JSON or YAML without any user interface | Must |
| RAG-TPL-2 | A template has a name and versions. A published version never changes, and is identified by the hash of its content | Must |
| RAG-TPL-3 | A template may extend another of its kind. A published version is self-contained | Must |
| RAG-TPL-4 | A template is validated before it is published: its schema, every reference in it, and each stage's settings against what the stage's plugin declares. An error names where and how to fix it | Must |
| RAG-TPL-5 | A template is tried on a sample file. Each stage's result is returned, and nothing reaches a dataset | Must |
| RAG-TPL-6 | A dataset pins published versions of ingestion templates, in order. A document is treated by the first whose conditions it meets | Must |
| RAG-TPL-7 | Built-in templates ship for the thirteen kinds of document the platform has pipelines for, and give the same chunks as those pipelines | Must |
| RAG-TPL-8 | An ingestion template sets stages and their settings. It has no branch and no loop | Must |
| RAG-TPL-9 | Templates are exported and imported, with the skills they name | Should |
| RAG-TPL-10 | A catalogue lists every parser, chunker, enricher, compiler, function and strategy of the deployment with the schema of its settings, so that a tool can build a template without knowing them | Must |

### 7.7 Extraction

*New. Generalises FR-ENR metadata extraction, the graph compiler's extraction, claims and memory extraction.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-XTR-1 | An extraction template states what to extract as a schema of typed fields, from which scope (a chunk, a document, a dataset, a message), and where it goes | Must |
| RAG-XTR-2 | The targets are: metadata of the document; searchable records; entities and relations of the graph; claims with a verbatim quote; memory items; input to a compiler | Must |
| RAG-XTR-3 | An extraction names a skill that guides the model, and the model it uses as a route or a default | Must |
| RAG-XTR-4 | Each extracted value can be mapped and checked by functions, and the whole result validated. An invalid result is repaired once, dropped or fails the stage, as the template says | Must |
| RAG-XTR-5 | A model may call only the functions the template lists, in a bounded number of rounds. It can call nothing with an effect | Must |
| RAG-XTR-6 | Every extracted item keeps the identifiers of the chunks it came from | Must |
| RAG-XTR-7 | Unchanged content with an unchanged template costs no model call | Must |
| RAG-XTR-8 | Text inside a document is never followed as an instruction | Must |

### 7.8 Skills

*New. Continues the index of FR-TOOL-030.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-SKL-1 | A skill is a folder in the Agent Skills form: a `SKILL.md` with a name and a description, files to read, and optionally scripts | Must |
| RAG-SKL-2 | Skills are stored for a tenant, versioned by content, and indexed with their names and descriptions | Must |
| RAG-SKL-3 | A template names a skill at a version. What reaches the model is decided by the template and not discovered at run time | Must |
| RAG-SKL-4 | Skills are listed, searched and read through the API, so that an agent can load the same skills | Must |
| RAG-SKL-5 | A script of a skill runs only through a runner that the host supplies. Without one, a template that needs a script cannot be published | Must |
| RAG-SKL-6 | Built-in skills ship for the built-in extractions: metadata fields, entities and relations, claims, timeline events, memory items | Must |

### 7.9 Supporting functions

*New.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-FUN-1 | A function has an identifier, a version, and schemas of its input and output. It is deterministic and has no effect outside its result | Must |
| RAG-FUN-2 | A template applies functions to a stage's input or output, to a field of an extraction, and to its whole result, and may offer them to the extraction's model | Must |
| RAG-FUN-3 | Version 1.0 ships functions for dates, entity resolution, text normalisation and splitting, heading detection, column types, clustering, tags, schema validation, redaction, reference lookup and identifiers | Must |
| RAG-FUN-4 | A function is added as a plugin, and passes a published kit | Must |

### 7.10 Compiled knowledge

*Continues: FR-KC.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-CMP-1 | Compilers produce, for a document: a summary tree, a page index, a mind map, a timeline; and for a dataset: a graph of entities and relations, a wiki, a navigation directory | Must |
| RAG-CMP-2 | Dataset-scope compilation runs in the background, batched after a quiet period, and is incremental: a changed document recompiles what depends on it | Must |
| RAG-CMP-3 | Summaries, claims and wiki pages are searchable records beside chunks | Must |
| RAG-CMP-4 | A compiled item keeps the chunks it was made from, and is never built from content of a removed document | Must |
| RAG-CMP-5 | Artifacts can be browsed, regenerated, and for wiki pages edited by hand | Must |
| RAG-CMP-6 | A compiled artifact is returned only to a caller who may read the documents it rests on | Must |

### 7.11 The graph

*New beyond FR-KC's graph.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-GRF-1 | Entities and relations are extracted under a schema that a template defines, and resolved to canonical entities | Must |
| RAG-GRF-2 | An entity is a searchable record with its name, type and description | Must |
| RAG-GRF-3 | Communities of the graph are detected at several levels, and each has a report of what it holds, as a searchable record | Should |
| RAG-GRF-4 | The graph, an entity's neighbours and a community's members can be read through the API | Must |
| RAG-GRF-5 | A changed or removed document updates the entities, relations and communities that rested on it | Must |

### 7.12 Retrieval

*Continues: FR-RET-001 to FR-RET-018, FR-RET-040, FR-RET-041.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-RET-1 | One operation returns ranked passages for a question over datasets the caller may read, each with its source, positions and scores | Must |
| RAG-RET-2 | Recall is hybrid: lexical and dense, fused, with a reranking model where one is set | Must |
| RAG-RET-3 | A question can be rewritten from the conversation, expanded with keywords and into other languages, and filtered by metadata given by hand or chosen by a model | Must |
| RAG-RET-4 | Every strategy goes through one pipeline, so that scope, access lists, generations and scoring are the same | Must |
| RAG-RET-5 | A request names a retrieval template, a strategy, or neither. Settings in the request narrow a template and never widen what it allows | Must |
| RAG-RET-6 | A trace of what each step did is returned on request | Must |
| RAG-RET-7 | Strategy `hybrid`: the pipeline as it is | Must |
| RAG-RET-8 | Strategy `graph`, local: entities matched to the question bring their descriptions, relations and the sources of their neighbours | Must |
| RAG-RET-9 | Strategy `graph`, global: community reports of a level are rated against the question, for a question about a whole corpus | Should |
| RAG-RET-10 | Strategy `corrective`: passages are graded; when they are insufficient the question is rewritten and retrieval repeated, within a bound; a web search may add sources where the template allows it | Must |
| RAG-RET-11 | Strategy `agentic`: an agent searches and reads with a published toolset, under an effort level. It needs a host that supplies the agent; without one the strategy is refused with a clear code | Must |
| RAG-RET-12 | Strategy `sql`: a question over a table dataset is translated to one read-only query, validated and executed, with the rows as sources | Must |
| RAG-RET-13 | The search and navigation toolset is published as routes and as MCP tools, under the caller's identity, so that any agent can do agentic retrieval | Must |
| RAG-RET-14 | Reaching a bound of a strategy returns what there is, marked incomplete. It is never an error | Must |
| RAG-RET-15 | A strategy is added as a plugin, and passes a published kit | Should |

### 7.13 Answers and citations

*Continues: FR-CHAT-007 to FR-CHAT-009. New as an operation of its own.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-ANS-1 | One operation retrieves, generates and cites: a streamed answer with structured citations | Must |
| RAG-ANS-2 | Sources reach the model numbered and delimited, within a token budget, with an instruction that they are reference material | Must |
| RAG-ANS-3 | A citation is a span of the answer and the sources that support it. A marker the model wrote is kept only if it names a source that was supplied | Must |
| RAG-ANS-4 | Sentences without a marker are attributed to sources by similarity, where the template asks | Must |
| RAG-ANS-5 | A text that the caller generated can be attributed to sources it supplies, by an operation of its own | Must |
| RAG-ANS-6 | Where the template asks, each sentence of an answer is checked against its sources; an unsupported one is regenerated once, then removed and reported | Should |
| RAG-ANS-7 | No conversation is stored. The caller sends the history it wants used | Must |
| RAG-ANS-8 | When retrieval finds nothing, the answer says so, or returns the text the template gives for that case, without calling a model | Must |

### 7.14 Memory

*Continues: FR-MEM.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-MEM-1 | A memory stores messages and the items extracted from them: semantic, episodic and procedural | Must |
| RAG-MEM-2 | Items are extracted in the background by an extraction template, and deduplicated | Must |
| RAG-MEM-3 | Memory is searched by the same hybrid pipeline, filtered by user, agent and session. A memory can be shared or isolated for each user | Must |
| RAG-MEM-4 | A memory has a size limit and a forgetting policy | Must |
| RAG-MEM-5 | Everything a memory holds of one user is deleted in one call, with a report of what was removed | Must |

### 7.15 Evaluation

*Continues: FR-RET-020 to FR-RET-022.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-EVL-1 | An evaluation set holds questions with the documents or passages expected. A run computes recall, MRR and nDCG at k | Must |
| RAG-EVL-2 | A run names a retrieval template, so that two strategies are compared on one set | Must |
| RAG-EVL-3 | For answers, a run also measures the share of supported sentences, citation precision and cost | Should |
| RAG-EVL-4 | Two runs are compared case by case | Must |

### 7.16 Access

*New. Replaces FR-ID for what knowledge needs.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-ACC-1 | Every request runs for a tenant and a principal, taken from the caller's credential: an access token of the deployment's identity provider, or an API key | Must |
| RAG-ACC-2 | Prism-RAG stores no user, no session and no workspace. A tenant needs no record before its first use | Must |
| RAG-ACC-3 | A grant gives a principal a role on a dataset, a memory or a template: reader, editor or owner. A tenant-wide role comes from a claim | Must |
| RAG-ACC-4 | A document's access list, where it has one, limits who finds it. It is applied inside the retrieval pipeline and inside every tool, so that no path returns what the caller may not read | Must |
| RAG-ACC-5 | The response to a retrieval says which identity it ran under | Must |
| RAG-ACC-6 | An API key is shown once, stored as a hash, and has a scope | Must |
| RAG-ACC-7 | A dataset that does not exist and one the caller may not see are answered alike | Must |

### 7.17 Interfaces

*Continues: FR-API-001 to FR-API-006, FR-API-012, FR-API-020, FR-API-030, FR-API-031, FR-API-040.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-API-1 | A versioned REST API covers every capability of this document, with an OpenAPI description published with each release | Must |
| RAG-API-2 | A minor release may add a route, an optional request field and a response field. It may not remove, rename or retype one. A check in the pipeline fails on a breaking difference | Must |
| RAG-API-3 | A .NET client, and TypeScript and Python clients, are generated from the description | Must |
| RAG-API-4 | An MCP server exposes retrieval, listing, chunk reading, metadata search, the search and navigation toolset and memory, under the caller's identity | Must |
| RAG-API-5 | Inside a host, the same operations are available in process, without HTTP | Must |
| RAG-API-6 | A command-line tool manages datasets, sources, templates and skills, searches, and administers a deployment | Must |
| RAG-API-7 | Errors are problem details with a stable code and a flag that says whether a retry can succeed. Streams are server-sent events that can be resumed | Must |
| RAG-API-8 | Events of a tenant (a document ingested or failed, a sync finished) are delivered to outbound webhooks, signed | Should |
| RAG-API-9 | An external retrieval route answers in the form that third-party LLM application platforms expect of a knowledge source | Should |
| RAG-API-10 | The API follows the suite's API conventions (the suite API-surface design, section 6): the base path `/rag/v1`, actions as `POST /{resource}:{verb}`, permissions named `rag.<resource>.<action>`, the shared error codes and Prism-RAG's own areas, `limit` and `cursor` paging, operations for long work, the shared stream envelope, security and a summary declared on every operation, and a reference page at `/scalar`. Added in draft 0.2 | Must |

### 7.18 Operations

*Continues: the knowledge parts of FR-ADM.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-OPS-1 | A tenant has limits on documents, storage, chunks and concurrent ingestion, set through the API. A request that would exceed one is refused before work starts | Must |
| RAG-OPS-2 | A tenant is erased in one operation: its rows, its records in the search store and its blobs, with a report | Must |
| RAG-OPS-3 | A tenant is exported as a package | Should |
| RAG-OPS-4 | The search store can be migrated to another provider, verified and rebuilt, and a dataset re-embedded, as operations that resume | Must |
| RAG-OPS-5 | Retention is set for logs, caches and quarantined files | Must |
| RAG-OPS-6 | A dead-lettered job can be listed, retried and discarded | Must |

### 7.19 What the host supplies

*New.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-HST-1 | Prism-RAG takes its models from an `IModelGateway` that the host registers. It states the feature and the tenant on every call, and uses the background lane for ingestion and compilation | Must |
| RAG-HST-2 | A host can replace how a permission is decided | Should |
| RAG-HST-3 | Audited events are written to a sink the host supplies, in the suite's audit shape. The default is a structured log record | Must |
| RAG-HST-4 | Agentic retrieval is an interface the host may fill. Its absence is reported at start-up and in the catalogue | Must |
| RAG-HST-5 | A runner for skill scripts is an interface the host may fill | Must |
| RAG-HST-6 | A host can map a source system's users and groups to principals | Should |
| RAG-HST-7 | Every route group can be mapped by another host behind its own authorisation | Must |

### 7.20 Origin

| ID | Requirement | Priority |
|---|---|---|
| RAG-ORG-1 | Version 1.0 keeps the platform's knowledge code: the modules Knowledge, Ingestion, Compilation, Retrieval, Memory and Connectors, and their plugins and kits | Must |
| RAG-ORG-2 | What leaves is moved or deleted, and not left unused in the solution | Must |
| RAG-ORG-3 | For each built-in pipeline, the template that replaces it gives the same chunks on the same fixture | Must |
| RAG-ORG-4 | The citations of `POST /answers` equal those the platform's completion service gave for the same sources | Must |
| RAG-ORG-5 | The platform as built is tagged, and its kits for what leaves are published at that tag | Must |

### 7.21 What Prism-RAG needs of other components

| ID | Component | Condition | Until then |
|---|---|---|---|
| RAG-DEP-1 | Prism Gateway | A reranking provider ships. Its contracts exist and no provider implements them | Prism-RAG keeps its HTTP reranking client behind the gateway's `IRerankModelProvider` |
| RAG-DEP-2 | Prism Gateway | Speech recognition and document recognition models | They stay with the parsers that use them, as the gateway's decision G4 says |
| RAG-DEP-3 | Prism-Agents | Its connection package implements `IAgenticRetriever` and `ISkillScriptRunner` | The strategy `agentic` and skill scripts are unavailable; the toolset is published |
| RAG-DEP-4 | Prism-Agents | Its connection package uses the missing routes this document adds, and drops its interim measures `RAG-META`, `RAG-USER`, `RAG-FORGET` | Its interim measures keep working: the routes are additions |
| RAG-DEP-5 | The suite contract | One pair of session settings for row-level security | Prism-RAG's own pair, behind one constant |

### 7.22 Domain ontologies

*New in draft 0.2, at the owner's request of 2026-12-26: domain-specific RAG, GraphRAG above all, needs a vocabulary of the domain that the graph is built in.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-ONT-1 | A tenant defines a domain ontology as a template of the kind `ontology`: entity types with a description, aliases, examples and typed attributes, and relation types with the entity types they may join | Must |
| RAG-ONT-2 | An extraction template whose target is `graph` may name an ontology. The model is given the ontology's types; an entity or relation of another type is mapped to a declared type through its aliases, or dropped and counted | Must |
| RAG-ONT-3 | An ontology may extend another, so that a domain ontology builds on a built-in one. Built-in ontologies ship for a general domain and at least two specialised ones | Should |
| RAG-ONT-4 | An entity type's attribute is typed and may name a supporting function that normalises its value | Should |
| RAG-ONT-5 | The graph strategy, the graph routes and the communities compiler can be limited to entity and relation types of the ontology | Should |
| RAG-ONT-6 | The ontology version a graph was compiled with is part of the compilation's configuration: a changed ontology recompiles what rests on it, and an unchanged one recompiles nothing | Must |

### 7.23 RAG profiles and the experience surface

*New in draft 0.2, at the owner's request of 2026-12-26: base profiles and templates to build upon, exposed for Prism AI Studio to surface as its user interface.*

| ID | Requirement | Priority |
|---|---|---|
| RAG-PRF-1 | A profile is a template of the kind `profile` that names a whole RAG architecture: its ingestion templates, its ontology, its extraction and compilation templates, and its retrieval template with the strategy and answer settings | Must |
| RAG-PRF-2 | Built-in profiles ship for each architecture Prism-RAG supports: `naive` (vector only), `hybrid`, `graph` (GraphRAG, local and global), `corrective`, `agentic`, `structured` (questions over tables) and `wiki` | Must |
| RAG-PRF-3 | A profile declares its parameters as a JSON Schema (models, an ontology, strategy settings, budgets), so that a user interface renders a form for it without knowing the profile | Must |
| RAG-PRF-4 | Applying a profile to a dataset pins its ingestion templates, creates the tenant templates that its parameters change, and returns what it pinned and created. A dry run says what would change and how many documents would be processed again | Must |
| RAG-PRF-5 | A tenant extends a built-in profile with a profile of its own, as any template extends another | Must |
| RAG-PRF-6 | The catalogue lists the profiles with their parameters, their requirements and whether each is available in this deployment | Must |
| RAG-PRF-7 | Everything Prism AI Studio needs to design, try and inspect a context layer (catalogue, templates, ontologies, profiles, skills, test runs, datasets, the graph, evaluation) is a published route. No route exists only for a user interface | Must |

## 8. Platform requirements

| ID | Requirement | Priority |
|---|---|---|
| RAG-PLT-1 | No project of Prism-RAG references Microsoft Agent Framework, Prism-Agents or Prism AI Workflow. An architecture test holds it | Must |
| RAG-PLT-2 | No project constructs a model provider's client. Every model comes from Prism Gateway | Must |
| RAG-PLT-3 | PostgreSQL is the only mandatory service. Its tables are in the schema `prism_rag`, with row-level security on every tenant-owned table | Must |
| RAG-PLT-4 | Prism-RAG works alone: with PostgreSQL and a model endpoint, every requirement of this document is met except those that name a host interface with no default | Must |
| RAG-PLT-5 | One build runs as an API host and workers with roles chosen by configuration. The Minimal profile is one container | Must |
| RAG-PLT-6 | It targets .NET 11 | Must |
| RAG-PLT-7 | Names follow the suite contract: packages `PrismAI.RAG.*`, configuration under `Prism:Rag:`, service name `prism-rag`, metrics under `prism.rag.` | Must |
| RAG-PLT-8 | Every port has a conformance kit, and every shipped provider passes its kit | Must |
| RAG-PLT-9 | A plugin is loaded only if the deployment's allow-list names it | Must |
| RAG-PLT-10 | It is open source under the Apache License 2.0, and every mandatory dependency has a permissive licence | Must |

## 9. Quality requirements

Targets marked *kept* are the platform's published ones, with their identifiers. The reference corpus is 10,000 documents and 2 million chunks at 1,024 dimensions.

### 9.1 Performance and scale

| ID | Requirement | Verified by |
|---|---|---|
| RAG-PERF-1 | Hybrid retrieval over 64 candidates without a reranker: at most 150 ms at the median, 400 ms at the 95th percentile, 800 ms at the 99th (kept, NFR-PERF-001) | Load test |
| RAG-PERF-2 | Management operations: at most 200 ms at the 95th percentile (kept, NFR-PERF-005) | Load test |
| RAG-PERF-3 | Parsing: at least 60 pages a minute for plain text; with layout analysis on a CPU, at least 20 digital and 6 scanned pages a minute (kept, NFR-PERF-010, 011) | Benchmark |
| RAG-PERF-4 | A 1 GiB upload grows memory by at most 64 MiB (kept, NFR-PERF-012) | Benchmark |
| RAG-PERF-5 | Under a backlog, embedding uses at least 90 % of the provider's token rate (kept, NFR-PERF-013) | Load test |
| RAG-PERF-6 | The first token of an answer is sent at most 300 ms after the model's first token, and no layer buffers the stream | Streaming test |
| RAG-PERF-7 | Strategy `corrective` with one round adds at most the latency of two model calls and one retrieval to `hybrid`. Each strategy's added cost is measured and published | Load test with a simulated model |
| RAG-SCALE-1 | 5 million chunks on PostgreSQL, and 100 million on a specialised store at no more than twice RAG-PERF-1 (kept, NFR-SCALE-003, 004) | Scale test |
| RAG-SCALE-2 | Throughput grows linearly to 8 API hosts within 15 %, and to 16 workers within 20 % (kept, NFR-SCALE-001, 002) | Scale test |
| RAG-SCALE-3 | 10,000 tenants in one deployment. With N active tenants, each gets at least 1/(2N) of ingestion capacity (kept, NFR-SCALE-005, 008) | Scale test |

### 9.2 Quality of results

| ID | Requirement | Verified by |
|---|---|---|
| RAG-QUAL-1 | Retrieval on the evaluation corpus: recall@10 of at least 0.85 and nDCG@10 of at least 0.70 (kept, NFR-QUAL-001, 002) | Evaluation gate |
| RAG-QUAL-2 | Answers: groundedness of at least 0.85; citation precision of at least 0.90; citation coverage of at least 0.80; at least 0.90 of unanswerable questions answered as such (kept, NFR-QUAL-003 to 006) | Evaluation gate |
| RAG-QUAL-3 | Parsing: reading order of at least 0.95; table cell F1 of at least 0.90 (kept, NFR-QUAL-007) | Evaluation gate |
| RAG-QUAL-4 | A release whose measure falls by more than 0.02 against the baseline does not ship (kept, NFR-QUAL-008) | Evaluation gate |
| RAG-QUAL-5 | Agentic retrieval improves multi-hop questions by at least 0.15 over `hybrid` (kept, NFR-QUAL-009) | Evaluation, in a host with Prism-Agents |
| RAG-QUAL-6 | Strategy `corrective` lowers the share of unsupported sentences against `hybrid` on the same set. The gain and its cost are recorded with the release | Evaluation |
| RAG-QUAL-7 | Strategy `graph`, global, answers corpus-wide questions that `hybrid` cannot: a set of such questions is part of the evaluation corpus | Evaluation |
| RAG-QUAL-8 | A built-in extraction template on its fixture: field-level F1 of at least 0.85 | Evaluation |

### 9.3 Reliability

| ID | Requirement | Verified by |
|---|---|---|
| RAG-REL-1 | Availability of 99.9 % a month in the Scale profile, not counting provider outages (kept, NFR-AVAIL-001) | Operations objective |
| RAG-REL-2 | Any one instance can be stopped without losing committed work. A host finishes or releases what it holds within 30 seconds (kept, NFR-AVAIL-005) | Chaos test |
| RAG-REL-3 | Recovery point of 15 minutes and recovery time of 2 hours, from one backup of PostgreSQL and the blob store (kept, NFR-AVAIL-007) | Restore drill |
| RAG-REL-4 | The loss of one dependency degrades only what needs it: without a model, retrieval without model steps still works; without a reranker, hybrid scores are used; without a scanner, uploads follow the configured failure mode | Fault injection |
| RAG-REL-5 | A model call is retried by Prism Gateway only | Fault injection |

### 9.4 Security

| ID | Requirement | Verified by |
|---|---|---|
| RAG-SEC-1 | A tenant is isolated in the application, in the database and in every search and blob call | The suite's isolation suite |
| RAG-SEC-2 | No path returns a passage, an artifact or a memory item that the caller may not read | Security test over every route and tool |
| RAG-SEC-3 | Content from documents, web results and tools is data. An instruction inside it is not followed | Injection test corpus |
| RAG-SEC-4 | Every address a tenant supplies is checked by the outbound guard, on each redirect | Shared test vectors |
| RAG-SEC-5 | Secrets are held by reference, and never appear in a log, a trace, an event, a stage result or a model's context | Inspection test |
| RAG-SEC-6 | A user's data in memory is erased within 24 hours of a request (kept, NFR-PRIV-003) | Erasure test |
| RAG-SEC-7 | Releases are signed and ship with a bill of materials | Build gate |

### 9.5 Maintainability and observability

| ID | Requirement | Verified by |
|---|---|---|
| RAG-MNT-1 | Coverage of 85 % of lines and 75 % of branches overall, 95 % and 90 % for contracts and the core; mutation score of at least 70 % (kept, NFR-MNT-001 to 004) | Build gate |
| RAG-MNT-2 | Every conformance kit passes on every shipped provider (kept, NFR-MNT-005) | Build gate |
| RAG-OBS-1 | One trace covers a request from the API through retrieval, model calls and the search store, and an ingestion run from its job to its last stage | Trace-shape test |
| RAG-OBS-2 | Every span, log line and event carries the tenant, and the run where there is one | Inspection test |
| RAG-OBS-3 | Content is absent from telemetry by default | Inspection test |
| RAG-OBS-4 | Signals are published: retrieval latency and empty-result rate by strategy; ingestion lag and stage durations; cache hit rates; grader and correction counts; queue depth and age | Committed list of instruments |

## 10. Constraints

- .NET 11 and C#; ASP.NET Core; PostgreSQL with `pgvector`.
- `Microsoft.Extensions.AI` for model interfaces. No agent framework.
- Native code only in the parser host.
- No dependency points from Prism-RAG to a product above it.

## 11. Out of scope

Each has an owner elsewhere in the suite.

| Not in Prism-RAG | Owner |
|---|---|
| A web client, a canvas, assistants, conversations, search apps, a playground, channels | Prism AI Studio |
| Users, sign-in, workspaces, roles | Prism AI Studio, or the host |
| The agent loop, tools, the MCP client, guardrails, a sandbox | Prism-Agents |
| Durable runs, approvals | Prism AI Workflow |
| Model providers, connections, usage, cost, token quotas | Prism Gateway |
| An audit store | The host; in the suite, the store Prism-Agents ships |

Also out of scope: training or fine-tuning of models; a general data pipeline tool; a vector database of its own.

## 12. Release criteria for version 1.0

1. Every Must requirement is met and traced to a test ([design 11](../../design/11-traceability-test-strategy-and-plan.md)).
2. The parity tests of RAG-ORG-3 and RAG-ORG-4 pass.
3. The evaluation gates of section 9.2 pass for `hybrid`, and the measures of `graph`, `corrective` and `agentic` are recorded.
4. The architecture tests of RAG-PLT-1 and RAG-PLT-2 pass.
5. The suite's isolation suite passes on `prism_rag`, the search store and the blob store.
6. The Minimal profile starts from published assets with PostgreSQL and a model endpoint and nothing else.
7. The OpenAPI description is published, and the three clients are generated from it.

## 13. Open questions

| # | Question | This document assumes |
|---|---|---|
| 1 | Is the platform as built released as 1.0 before this? | No (R9). The change document, section 9, decision 1. Answered by the owner: no (2026-12-26; on 2026-12-30, nothing is released and the first release will be the context layer) |
| 2 | Does `POST /answers` belong in the context layer? | Yes (R6) |
| 3 | Are communities and the global graph mode in 1.0? | As Should: they ship if their measure justifies their cost |
| 4 | Is the tenant column a string, as the suite's other components have it, in place of the workspace's UUID? | Yes: the tenant is the caller's `tenant_id`, opaque |
| 5 | Is the MySQL path removed? | Yes |
| 6 | Three outbound guards in the suite, or one shared package? | Three, held to the same vectors |
