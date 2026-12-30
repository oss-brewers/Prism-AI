# Prism-RAG: Design Changes and Implementation Plan

| | |
|---|---|
| Status | Draft 0.3. Rewritten. Draft 0.2 kept Prism-RAG as the knowledge and experience layer and replaced its engine room. This draft makes Prism-RAG the context and knowledge layer only: a backend. Everything else leaves it, to Prism Gateway, Prism-Agents, Prism AI Workflow and the new product Prism AI Studio. A proposal to the owner: section 9 lists what the owner has to decide, and the first decision reverses a rule of the simplification plan. *Revised 2026-12-30:* no longer a proposal. Before anything was released, the owner decided that Prism-RAG is the suite's context layer, that its experience belongs to Prism AI Studio, and that its first release is the context layer (section 9). The change is made in the code: all 58 work packages of Prism-RAG's [plan](../../products/Prism-RAG/design/implementation/README.md) are done ([status](../../products/Prism-RAG/design/implementation/STATUS.md)), and nothing is released. The text is kept as it was proposed on 2026-12-24, with notes dated 2026-12-30 where the state or a decision has changed |
| Date | 2026-12-24; revised 2026-12-30 |
| Parent | [Simplification plan](prism-suite-simplification-plan.md), section 5; [suite architecture](../architecture/prism-suite-architecture.md). On 2026-12-24 both still described draft 0.2 of this document and four components (section 8); the architecture has since been revised for five components and for this document, and the plan carries notes of 2026-12-30 |
| Design | [Prism-RAG as the context layer](../../products/Prism-RAG/design/README.md): its requirements, architecture, design and low-level technical design, which specify what this document proposes |
| Companions | [Prism AI Studio: requirements](../Prism-Studio/product/requirements/system-requirements.md), [architecture](../Prism-Studio/architecture/prism-studio-architecture.md) and [design](../Prism-Studio/design/README.md); [changes to Prism AI Workflow](prism-ai-workflow-changes.md) |
| Affects | The component in the folder `products/Prism-RAG` |

## 1. Purpose

Prism-RAG becomes one thing: the context and knowledge layer of the suite. It turns an organisation's content into governed, searchable knowledge, and serves that knowledge to whatever asks, as passages, as a graph, as memory, or as a cited answer. It is the backend on which retrieval-augmented generation is built in four forms: plain RAG, GraphRAG, agentic RAG and corrective RAG.

It stops being a platform. It has no web client, no canvas, no assistants, no agents, no channels, no user accounts, no model gateway, no run host and no sandbox. Each of those has an owner elsewhere in the suite, and the product experience as a whole goes to a new product above all the others, Prism AI Studio.

Two things are added, because a knowledge backend needs them and the platform hid them inside a canvas:

- **Templates.** Ingestion, extraction, compilation and retrieval are each driven by a versioned, declarative template, which names its **skills** and its **supporting functions** (section 5).
- **Retrieval strategies.** Hybrid, graph, corrective and agentic retrieval are named strategies over one pipeline, with one stateless operation that returns a cited answer (section 6).

This document says what leaves, what stays, what is added, how each change is designed, and in what work packages it is made.

**What this document rests on.** Prism-RAG's source was read on 2026-12-24: every module, the building blocks, the hosts, the plugins and the web client, with the project references between them. Nothing was built or run for this document. Counts are of C# source lines at that reading, without generated migrations; type, table and route names are those of the code.

## 2. Where Prism-RAG stands

*Revised 2026-12-30:* this section describes the platform as it stood on 2026-12-24, which is what this document changes. That platform was never released: it is kept under the tag `prism-rag-platform-fixed-point`. On 2026-12-30 Prism-RAG is the context layer of section 3, on .NET 11, with all 58 work packages of its plan done, and nothing is released.

On 2026-12-24 Prism-RAG was built as a platform: 131 work packages, 19 done and 112 in review, on .NET 10 and Microsoft Agent Framework (MAF) 1.28. Nothing was released. It was a modular monolith of twelve modules, a web client, 60 plugin projects and seven hosts.

| Part | Lines | What it is |
|---|---|---|
| Knowledge modules: Knowledge, Ingestion, Compilation, Retrieval, Memory, Connectors | 31,000 | Datasets, files, documents, chunks, pipelines, artifacts, the retrieval pipeline, citations, evaluation, memory, data sources |
| Knowledge plugins: parsing, chunking, enrichment, compilation, analysis, search stores, blob stores, scanning, connectors, web search, retrieval tools | 35,500 | The swappable steps and stores of the knowledge side |
| Queue, cache and secret plugins | 5,400 | Infrastructure behind ports |
| Building blocks: abstractions, infrastructure, shared kernel, plugin SDK | 22,300 | Ports, tenancy, jobs, outbox, the parser host protocol |
| Experience modules: Agents, Conversations, Channels with its plugins, Identity | 28,200 | Agent canvases and runs, assistants and chat, messaging channels, accounts and workspaces |
| The canvas and its nodes (`PrismRag.AI/Canvas`, `PrismRag.Plugins.Nodes`) | 8,600 | The definition language, its compiler, and 22 node types |
| Models module and nine model plugins | 8,100 | The model gateway |
| Agent runtime parts, sandbox, non-retrieval tools, protocol adapters | 6,900 | Already extracted into Prism-Agents |
| Run host (`PrismRag.AI/Runs`) and the Prism AI Workflow host plugin | 6,600 | Durable runs, checkpoints, the workflow host port |
| Context providers, the skills source and session helpers in `PrismRag.AI` | 1,100 | What connects an agent to knowledge, memory and skills |
| Platform module | 5,700 | Settings, audit, usage, quotas, webhooks, administration |
| Hosts | 9,300 | API, worker, migrator, parser host, sandbox executor, command line |
| **Total** | **168,700** | |
| Web client (TypeScript) | 42,100 | 202 files: twelve feature areas and the canvas editor |

Three findings of the reading decide the shape of the change.

1. **The cut is clean in one direction.** No knowledge module references the Agents or the Conversations module. The experience depends on knowledge, and knowledge does not depend on the experience.
2. **One project ties them together.** `PrismRag.AI` holds three unrelated things: the canvas, its compiler and the run engine; agentic retrieval and the citation registry; and agent sessions, sub-agents, the MCP connector and skills. The Ingestion module references it, because an ingestion pipeline is a canvas document of kind `pipeline`, compiled by the same compiler and run by the same run service as an agent. That is the only reason the knowledge side depends on MAF's workflow engine, and the only reason agents and ingestion share the tables `runs`, `run_events`, `pending_requests`, `workflow_checkpoints` and `run_effects`.
3. **Identity, the platform and the model gateway reach every module through the infrastructure.** `PrismRag.Infrastructure` references the contracts of the Identity, Platform and Models modules, so every knowledge module carries users, workspaces, quotas and model resolution with it.

Two capabilities that the target names are thinner than their names suggest.

| Capability | What exists | What is missing |
|---|---|---|
| GraphRAG | A graph compiler (entities, relations, resolution, incremental merge), and a retrieval step that adds the source chunks of a query entity's neighbours, capped at a quarter of the results | Entities as searchable records, entity-centred retrieval, communities and their reports, retrieval over the whole graph |
| Corrective RAG | A second recall pass when the first returns nothing; a fallback from SQL answering to hybrid retrieval | A grader of passages, a rewrite driven by poor results, a web fallback on low confidence |
| Agentic RAG | A retrieval agent with eleven tools and four effort levels | An entry point of its own: it is reachable only through the Conversations module, which leaves |

## 3. The target

### 3.1 What Prism-RAG is

| Concern | In Prism-RAG |
|---|---|
| Content | Datasets, the file store, documents, document generations, chunks, metadata, tags, access lists |
| Getting content in | Connectors and their synchronisation; uploads; URL import |
| Understanding content | Parsing and layout analysis, chunking, enrichment, extraction |
| Compiled knowledge | Trees, page indexes, mind maps, graphs, communities, timelines, wikis, navigation directories, claims |
| Retrieval | One pipeline; the strategies hybrid, graph, corrective, agentic and SQL; citations; evaluation |
| Memory | Messages, extracted items, forgetting |
| Procedure | Templates, the skill library, the function catalogue |
| Interfaces | A REST API, an MCP server, a .NET client generated from the API, a command-line tool, and context providers for an agent in the same process |

A caller is Prism AI Studio, an agent of Prism-Agents, a workflow of Prism AI Workflow, or any application. Prism-RAG does not know which.

### 3.2 What Prism-RAG is not

| Not in Prism-RAG | Owner | Item |
|---|---|---|
| A web client or any screen | Prism AI Studio | RG-17 |
| The canvas, its compiler and its nodes | Prism AI Studio | RG-17 |
| Assistants, conversations, search apps, the playground | Prism AI Studio | RG-17 |
| Agent definitions, sessions, schedules, webhooks, publishing, the tool catalogue, credentials for tools | Prism AI Studio | RG-17 |
| Messaging channels | Prism AI Studio | RG-17 |
| Users, sign-in, second factors, provisioning, workspaces, memberships, invitations | Prism AI Studio, or the host | RG-18 |
| The agent loop, tools, the MCP client, guardrails, sub-agents, the sandbox, protocol adapters | Prism-Agents | RG-3, RG-4, RG-8 |
| Durable runs, checkpoints, approvals | Prism AI Workflow | RG-5, RG-6 |
| Providers, connections, routes, retry, rate limits, usage, cost, token and cost quotas | Prism Gateway | RG-10, RG-11 |
| The audit store | The host supplies a sink; in the suite it is the store Prism-Agents ships | RG-7 |

### 3.3 What it depends on

| Dependency | Why | Kind |
|---|---|---|
| PostgreSQL | System of record, the default search store, the default queue | Mandatory |
| Prism Gateway | Every chat, embedding and reranking model | Mandatory, in process |
| `Microsoft.Extensions.AI` | The model interfaces | Mandatory |
| Microsoft Agent Framework | Nothing in the core. Its context-provider types appear only in Prism-Agents' connection package | None |
| Prism AI Workflow | Nothing (section 4.4) | None |
| Prism-Agents | Nothing in the core. A host that has it supplies agentic retrieval and a runner for skill scripts through two host interfaces | Optional, supplied by the host |

This is the position Prism Gateway already has: a component beneath the products, built on `Microsoft.Extensions.AI`, that takes its tenant from the caller and its surroundings from the host. In the layering of the suite, Prism-RAG moves from the top to beside Prism AI Workflow, beneath Prism-Agents, which consumes it over seam S2.

### 3.4 The modules that remain

| Module | State | Owns |
|---|---|---|
| Knowledge | Stays | Datasets, files, documents, generations, chunks, metadata, tags, access lists, uploads, scanning |
| Templates | New, thin | Templates of the four kinds, the skill library, the function catalogue |
| Ingestion | Stays, simplified | Ingestion runs and stages, the stage runner, caches, index maintenance |
| Compilation | Stays | Artifacts and edges, the backlog and scheduler. Its template groups become compilation templates |
| Retrieval | Stays, extended | The pipeline, strategies, answers, citations, evaluation |
| Memory | Stays | Memories, messages, items, forgetting |
| Connectors | Stays | Data sources, links, sync runs |
| Access | New, thin; replaces Identity | The caller's tenant and principal, API keys, grants |
| Platform | Stays, reduced | Settings, a tenant's limits, erasure and export, outbound webhooks, status |

Twelve modules become nine, of which two are thin and new. The modules Agents, Conversations, Channels, Identity and Models are gone. Of the 168,700 lines, about 103,000 remain, 44,000 move to Prism AI Studio with the whole web client, and 21,600 are deleted because Prism Gateway, Prism-Agents and Prism AI Workflow already hold their successors.

## 4. The changes

*Disposition* says what happened to an item of draft 0.2. Identifiers are stable: an item keeps its number, and the number of a withdrawn item is not reused.

| # | Change | Why | Disposition | Size |
|---|---|---|---|---|
| RG-1 | **Decided by the owner** (taken on 2026-12-26, and stated again on 2026-12-30; proposed in this draft). The first release of Prism-RAG is the context layer. The platform as built is tagged, and not released under this name | Nothing is released, so nothing has to be kept compatible. Releasing the platform first would create the two paths, the migrations and the runs in flight that draft 0.2 spent ten work packages on | Revised: reverses rule 1 of the simplification plan (section 9, decision 1), which is withdrawn | None |
| RG-2 | The names of the suite contract: the configuration root `Prism:Rag:`, the metric and source prefixes, the tenant claim, the trace context on outgoing calls, the package names, and the schema `prism_rag` | A rename after release is a breaking change | Kept; the schema name is added | Small |
| RG-3 | The agent runtime parts are deleted: the agent factory, tool wrappers, sub-agents, compaction, the MCP connector. Assistants and canvas agents do not run on Prism-Agents inside Prism-RAG: they leave it (RG-17) | One agent runtime in the suite, and none in the context layer | Revised | Small |
| RG-4 | The sandbox port, both providers, the executor host and the code tool are deleted | One sandbox. A skill's scripts run through a runner the host supplies (RG-20) | Revised | Small |
| RG-5 | Prism-RAG has no workflow host. The built-in host, the port `IWorkflowHost`, its kit and the host plugin for Prism AI Workflow are deleted. Ingestion runs on the job queue (RG-24) | The only user of the run host in the knowledge side was the canvas pipeline | Revised: draft 0.2 made Prism AI Workflow the default host | Medium |
| RG-6 | Withdrawn here. The canvas is Prism AI Studio's, which compiles an approval node to a gate | — | Withdrawn | — |
| RG-7 | The hash-chained audit log is deleted. Prism-RAG writes its events to an audit sink the host supplies | One audit trail for a deployment | Revised | Small |
| RG-8 | The A2A, AG-UI and declarative adapters are deleted | Prism-Agents has them | Revised | Small |
| RG-9 | Prism-RAG's documents are rewritten for what it has become, and the suite pages for five components | They describe a platform | Revised | Medium |
| RG-10 | Every model comes from Prism Gateway, on one path. The Models module and its nine plugins are deleted. A workspace's provider instances, default models and model groups become the gateway's own tenant settings | One model gateway. No connection source and no second path are needed, because no screen of Prism-RAG edits connections any more | Revised and simplified | Medium |
| RG-11 | Prism-RAG keeps no usage records and no token or cost quota. It tags every model call with its feature and its resource. Its own limits are a tenant's documents, storage and concurrent ingestion | One ledger | Revised | Small |
| RG-12 | The whole API is a published contract: a versioned OpenAPI description, the .NET client `PrismAI.RAG.Client`, and a rule for what a minor version may change | It is now the product's only interface | Kept, widened | Medium |
| RG-13 | Every request runs under the identity it is given: an end user's token, or a key. A user's memory can be deleted in one call | Closes `RAG-USER` and `RAG-FORGET` | Kept; becomes part of RG-18 | Small |
| RG-14 | The fixed point is a tag of the platform as built, with the conformance kits and test vectors published at that commit | Prism Gateway and Prism-Agents re-check what they extracted against it | Revised: a tag, not a release | Small |
| RG-15 | Closed. Prism AI Workflow ships its PostgreSQL stores (its FL-1), and the plugin that held copies is deleted with RG-5 | — | Closed | — |
| RG-16 | Withdrawn. There is no released installation, so no run, approval or audit chain is in flight | — | Withdrawn. Decision 1 is taken, and did not go the other way | — |
| RG-17 | The experience moves to Prism AI Studio, as code and not as a rewrite: the web client, the canvas and its nodes, the modules Agents, Conversations and Channels, the playground, the OpenAI-compatible routes for assistants and agents, and the administration screens | A knowledge backend has no experience. A product that designs agents needs one | New | Large |
| RG-18 | An access model in place of an identity module: the tenant and the principal come from the caller, permissions are grants on datasets to principals, and document access lists stay | Prism-RAG has to know who asks. It does not have to know how they signed in | New | Medium |
| RG-19 | Templates. One declarative, versioned document of four kinds (ingestion, extraction, compilation, retrieval) replaces chunking templates, built-in pipelines, canvas pipelines, compilation template groups and saved retrieval settings | One concept where there were five, and no canvas | New | Large |
| RG-20 | A skill library: skills in the Agent Skills form, stored, versioned and indexed, which a template names and a caller can search and read | Extraction that an organisation can teach, without code | New | Medium |
| RG-21 | Supporting functions: named, versioned, deterministic functions behind a port, which a template applies and an extraction may call | The helpers already exist inside chunkers and compilers. A template can only reuse what has a name | New | Medium |
| RG-22 | Retrieval strategies behind one port, and a stateless operation that answers with citations | A backend for RAG has to offer the answer and not only the passages, and agentic retrieval needs an entry point | New | Large |
| RG-23 | GraphRAG completed: entities as records, entity-centred retrieval, a communities compiler, retrieval over the whole graph | Section 2 | New | Large |
| RG-24 | Ingestion as a stage runner on the job queue, with the durable stage results it already writes | A linear pipeline of idempotent stages needs a queue and a lease, and not a workflow engine | New | Medium |
| RG-25 | Corrective retrieval: a grader, a bounded correction, an optional web fallback, and a check of the answer against its sources | Section 2 | New | Medium |
| RG-26 | **Proposed.** PostgreSQL alone: the MySQL migrations and dialect are removed, and the migrations are squashed to one baseline. *2026-12-30:* made in the code (Prism-RAG's work packages C0.8 and C7.1). Prism-RAG's [requirements](../../products/Prism-RAG/design/product/requirements/system-requirements.md), draft 0.2, take the owner's request of 2026-12-26 to build the plan as its acceptance | The owner decided on 2026-12-23 that PostgreSQL is the SQL backend of the suite. 23,800 lines of generated MySQL migrations serve no shipped host | New | Small |

*Revised 2026-12-30:* the items above are made in the code, before any release, by the 58 work packages of Prism-RAG's [implementation plan](../../products/Prism-RAG/design/implementation/README.md), all done; its [status](../../products/Prism-RAG/design/implementation/STATUS.md) says where each stands. Nothing is released.

**Stays as it is:** connectors and synchronisation, parsing and the parser host, the chunkers, the enrichers, the compilers, the search and blob store ports with their plugins and kits, index generations, the retrieval pipeline's steps, ranking, citations, evaluation, memory, the plugin model and its conformance kits.

## 5. Templates, skills and supporting functions

### 5.1 Why

Today the same intent is written in five places: a chunking template names a chunker; a built-in pipeline is an embedded canvas document for that template; a custom pipeline is a canvas a person draws; a compilation template group lists compilers with their prompts; and retrieval settings are saved with an assistant. Three of the five need the canvas, which leaves. The other two are settings without a version.

A template is one document that says how a kind of content is treated. It is data: it can be read, compared, versioned, exported, validated and tested without a user interface, and Prism AI Studio can draw one without Prism-RAG knowing that it was drawn.

### 5.2 The template document

| Property | Rule |
|---|---|
| Form | Canonical JSON in the store, with the header `"template": "prism.rag/1.0"`. The command-line tool and the API also read YAML |
| Kinds | `ingestion`, `extraction`, `compilation`, `retrieval` |
| Identity | A name, unique in its tenant, and a version. A published version never changes; its identity is the SHA-256 of its canonical form |
| Built-in | Shipped with the product under the tenant-less scope `builtin/`, read-only, versioned with the release |
| Inheritance | `extends` names one template of the same kind. The child's values replace the parent's, key by key. One level of nesting is resolved at publication, so a published version is self-contained |
| References | To models by a route or a default of Prism Gateway, never by a connection; to skills by `name@version`; to functions by `id@version`; to other templates by `name@version` |
| Validation | Against a JSON Schema, then semantically: every reference resolves, every stage's settings match the schema its plugin declares, and the output of an extraction matches its target. An error names the path and the fix |
| Life cycle | Draft, published, retired. A dataset pins a published version. A retired version keeps serving the datasets that pin it |
| Stages are fixed | A template configures stages. It does not draw a graph: there are no branches and no loops in it. Routing is by `match`, and anything that needs a graph is a flow in Prism AI Studio that calls the API |

### 5.3 Ingestion templates

An ingestion template configures the seven stages of design 05, in their fixed order. A stage that is left out is skipped.

```yaml
template: prism.rag/1.0
kind: ingestion
name: supplier-contracts
version: 3
extends: builtin/paper@1
match:                         # which documents of a dataset it treats; first match wins
  mediaTypes: [application/pdf, application/vnd.openxmlformats-officedocument.wordprocessingml.document]
  path: "contracts/**"
stages:
  parse:   { parser: auto, layout: accurate, isolation: process }
  chunk:   { chunker: title, mode: hierarchy, level: 2, chunkSize: 512,
             apply: [ text.normalise@1 ] }
  enrich:  [ { enricher: keywords, topN: 6 }, { enricher: summary } ]
  extract: [ contract-terms@2, parties-and-relations@1 ]
  compile: contract-knowledge@1
  embed:   { fields: [indexText, questions], filenameWeight: 0.1 }
  index:   { }
models: { chat: route:extraction, embedding: default }
```

| Topic | Design |
|---|---|
| What a dataset holds | An ordered list of pinned ingestion templates. A document is treated by the first whose `match` accepts it, and the last has no `match`. A document may pin a template of its own |
| The effective configuration | The resolved template with the document's overrides. Its hash is the `config_hash` that stage results are keyed by, as today |
| Built-in templates | Thirteen, converted from the thirteen embedded pipelines: `general`, `one`, `qa`, `table`, `manual`, `paper`, `book`, `laws`, `presentation`, `picture`, `audio`, `email`, `enriched`. Each names the chunker of its name |
| Test run | A template, published or not, is run on a sample file. The stages' results are returned and nothing touches a dataset. This is today's pipeline test, without the canvas |
| What is deleted | `IngestionPipeline` and `IngestionPipelineVersion` as canvas holders, the pipeline node executors, `BuiltInPipelines`, `BuiltInPipelineResolver`, the tables `pipelines` and `pipeline_versions`. Their content becomes templates |

### 5.4 Extraction templates

An extraction template says what to pull out of content as structured knowledge, with what guidance, and where it goes. It generalises four things that exist as separate code: the metadata enricher, the entity and relation step of the graph compiler, claim extraction, and the extraction of memory items.

```yaml
template: prism.rag/1.0
kind: extraction
name: contract-terms
version: 2
scope: document                # chunk | document | dataset | message
skill: contract-review@4       # instructions, examples and reference files
output:
  target: metadata             # metadata | record | graph | claims | memory | artifact:<kind>
  schema:
    type: object
    properties:
      effectiveDate: { type: string, format: date }
      termMonths:    { type: integer, minimum: 0 }
      governingLaw:  { type: string }
      parties:       { type: array, items: { type: string } }
    required: [effectiveDate, parties]
input:    { select: spread, chunks: 8 }          # which chunks the model reads
map:                                             # supporting functions, applied to fields
  effectiveDate: dates.normalise@1
  parties:       entities.resolve@1
tools:    [ dates.normalise@1, lookup.reference@1 ]   # functions the model may call
validate: [ json.validate@1 ]
onInvalid: repair-once         # repair-once | drop | fail
model:    route:extraction
```

| Topic | Design |
|---|---|
| How it runs | One structured-output call for each unit of its scope, through Prism Gateway, on the background lane. The prompt is the skill's instructions, the schema and the selected content. The answer is parsed, mapped, validated, and written to the target with the ids of its source chunks |
| Function calls by the model | Only the functions listed under `tools`, which are deterministic and have no side effect. Calls are served in process with a fixed bound on rounds (three by default). This is function invocation of `Microsoft.Extensions.AI` over pure functions. It is not an agent: a step that needs a tool with an effect, a server, a sandbox or an approval is not an extraction |
| Targets | `metadata` writes typed fields to every chunk of the document. `record` adds searchable records of a declared kind to the generation. `graph` writes entities and relations to `artifacts` and `artifact_edges`, through the existing resolution. `claims` writes statements with a verbatim quote. `memory` writes memory items. `artifact:<kind>` hands the result to a compiler |
| Cache | By content hash, template identity and model, in `enrichment_cache`. Unchanged content with an unchanged template costs no model call |
| Content is data | The selected content is delimited and named as reference material. An instruction found inside a document is not followed. A skill is trusted as its tenant's configuration, and is never taken from ingested content |
| Failure | By `onInvalid`. A dropped extraction is a warning on the run and not a failure, unless the template marks it required |
| Memory | The Memory module's extraction becomes the built-in extraction template `builtin/memory-items`, which a memory may replace |

### 5.5 Compilation and retrieval templates

| Kind | Replaces | Content |
|---|---|---|
| `compilation` | A compilation template group | The compilers to run, each with its scope, its settings and, where it extracts, the extraction template it uses. The graph compiler's entity and relation specifications become an extraction template with the target `graph` |
| `retrieval` | Retrieval settings saved with an assistant; saved queries' settings | A strategy and its settings (section 6): the datasets it may read, the pipeline's settings, the limits of a correction or of an agentic search, the answer's instructions and its model |

A retrieval template is what a caller names instead of sending thirty settings: `POST /retrieval` with `"template": "support-kb@5"` and a question. Settings in the request narrow a template, and never widen what it allows.

### 5.6 The skill library

| Topic | Design |
|---|---|
| What a skill is | A folder in the Agent Skills form: `SKILL.md` with a name and a description in its front matter and instructions in its body, files beside it to read (examples, taxonomies, schemas), and optionally scripts |
| Where it lives | In the file store, under a tenant. The Templates module indexes it: name, description, version, files, scripts, licence. The version is the hash of the folder's content, with a label the author may give. This is today's skill space and its index, moved from the Agents module, with versions added |
| Who uses it | An extraction, an enrichment or a compilation that a template points at it. Any caller, through `GET /skills`, a search and a read: an agent of Prism-Agents can load the same skills as context |
| What reaches the model | The instructions, and the files the instructions name, within a token budget. Loading is decided by the template, not by the model: a template names its skill, so nothing is discovered at run time |
| Scripts | Run only through `ISkillScriptRunner`, a host interface. Prism-RAG ships no implementation. A host that has Prism-Agents registers its sandbox behind it. Without one, a template that needs a script fails validation with a message that says so |
| Built-in skills | A small set that the built-in extraction templates name: metadata fields, entities and relations, claims, timeline events, memory items. Their text is today's stored prompts |
| Not to be confused with | The compiled artifact of kind `skills` (FR-KC-016), which is a navigable directory over a dataset's documents. This document calls it the navigation directory. Its kind keeps its name |

### 5.7 Supporting functions

| Topic | Design |
|---|---|
| The port | `IKnowledgeFunction`: a descriptor (id, version, summary, the JSON Schema of its input and of its output, and the flags deterministic and pure) and one method that maps a JSON value to a JSON value |
| Rules | A function is deterministic and has no effect outside its return value. It calls no model: a step that needs a model is an enricher or an extraction. A function that reads reference data reads it from the tenant's own datasets through the context it is given |
| Where a template uses one | `apply`, on a stage's input or output; `map`, on a field of an extraction; `validate`, on its whole result; `tools`, offered to the extraction's model |
| The first pack | `functions.builtin`, lifted from code that exists inside chunkers, compilers and steps (table below) |
| Third parties | A function is a plugin like any other, with a conformance kit `TCK-FUNCTION`: same input, same output; schema honoured; no network |
| Catalogue | `GET /catalog/functions` lists them with their schemas, for validation and for a designer's palette |

| Function | Lifted from | Does |
|---|---|---|
| `dates.normalise` | `DateNormalizer` of the compilation plugin | A date expression to an ISO range with its granularity |
| `entities.resolve` | `EntityResolver` | A name to its canonical entity, by normalised name, type and similarity |
| `text.normalise` | `QueryNormalizer` | Unicode form, width, case and whitespace |
| `text.split` | `DelimiterSplitter` | Text at delimiters, with the notation of design 05 |
| `headings.detect` | `HeadingDetection` | Heading levels by rule sets |
| `table.infer-types` | The table chunker | Column types from values |
| `cluster.threshold` | `ThresholdClusterer` | Groups by a similarity threshold and ratio |
| `tags.infer` | `TagInference` | Tag weights from tagged examples |
| `json.validate` | `JsonSchemaChecker` | A value against a JSON Schema |
| `text.redact` | `PatternRedaction` | Patterns masked before indexing |
| `lookup.reference` | New | A value looked up in a table dataset of the tenant |
| `ids.hash` | `Chunk.ComputeId` | A stable identifier from parts |

### 5.8 Ingestion without a workflow engine (RG-24)

Ingestion is a line of stages. Each stage is keyed by its inputs and stores its result durably, and a repeated stage finds its result and skips: the code does this today, in `StageResultStore`. A workflow engine under it adds checkpoints of a state that the stage results already hold.

| Topic | Design |
|---|---|
| The runner | `StageRunner` in the Ingestion module: for each stage of the resolved template, compute the key, read the result if it exists, otherwise run the stage's plugin and store the result, then record the stage row and publish progress |
| Durability | The job queue's lease. A lost worker's job is delivered again, and the runner skips to the first stage without a result |
| Cancellation, retry, fairness, limits | As design 05 has them: the run's flag, the retry policy for transient port failures, the fair-share key of the tenant, the concurrency settings |
| What is deleted | The use of `IWorkflowRunService`, the pipeline nodes derived from `NodeExecutor`, the hand-off kept in workflow state, and the reference from Ingestion to `PrismRag.AI` |
| What is lost | Ingestion runs do not appear in Prism AI Workflow's run list. They keep their own records, their event stream and their routes, which exist. A process that needs a person in the loop around ingestion is a workflow that calls the API (seam S5) |

## 6. Retrieval strategies

### 6.1 One port, five strategies

`IRetrievalStrategy` takes a retrieval request and returns passages with their sources and a trace. Every strategy uses the one pipeline of design 06 for recall and ranking, so permissions, access lists, generations and scores are the same in all of them. A strategy is chosen by a retrieval template or by the request.

| Strategy | For | Model calls | State |
|---|---|---|---|
| `hybrid` | Plain RAG | None, or the optional rewrite, expansion, filter and rerank | Built: the pipeline |
| `graph` | Questions about entities and their relations, and questions about a whole corpus | The map step of a global search | Partly built (section 6.3) |
| `corrective` | Questions where a wrong passage costs more than a slow answer | The grader, and a rewrite | New (section 6.4) |
| `agentic` | Questions that need several searches and reading | An agent's, under an effort level | Built as an agent, without an entry point (section 6.5) |
| `sql` | Table datasets | The translation | Built |

A third party adds a strategy as a plugin, with the kit `TCK-STRATEGY`: it returns only what the caller may read, it honours the deadline, and every passage has a source.

### 6.2 The operations

| Operation | Does |
|---|---|
| `POST /retrieval` | Returns passages, their sources and, on request, the trace. With a template, a strategy, or neither (then `hybrid`) |
| `POST /answers` | Retrieves, generates and cites: a streamed answer with structured citations. Stateless: the caller sends the question and, if it has one, the history. Prism-RAG stores no conversation. The instructions, the model and the citation rules come from the retrieval template |
| `POST /citations:attribute` | Attributes a text that the caller generated to the sources it was given. This is the citation service of design 06, section 13, for an agent that wrote its own answer |
| `GET /documents/{id}/chunks`, `POST /documents:search-metadata` | Named chunks with their neighbours, and documents by metadata. They close `RAG-META` |
| The MCP server | The five tools it has, and the search and navigation tools of section 6.5, so that any agent can do agentic retrieval over the protocol |

`POST /answers` is the completion service of the Conversations module, reduced to what is knowledge: the budget, the numbered and delimited sources, the generation, and the two stages of citation. What made it an assistant stays with the assistant: the persona, the conversation, the attachments, the title.

### 6.3 Graph retrieval (RG-23)

| Part | State | Design |
|---|---|---|
| Entities and relations | Built | The graph compiler, driven by an extraction template with the target `graph` |
| Entity records | New | Each entity is also an index record of kind `entity`: its name, type and merged description, embedded. An entity is found by search, and not only by its name in the query |
| Communities | New | A compiler `compilation.communities`, at dataset scope: a hierarchical clustering of the entity graph, and for each community a report of its entities, relations and claims, written as an artifact and as a record of kind `community` with its level. It is incremental: a changed document recomputes the communities its entities are in |
| Mode `local` | New | Entities matched to the question bring their descriptions, their relations and the source chunks of their strongest neighbours, ranked in a token budget beside the hybrid results. It replaces the capped expansion of step 1000 |
| Mode `global` | New | For a question about the whole corpus: the community reports of a level are rated against the question in batches, and the rated points are the context. An answer is reduced from them |
| Access | A gap closed | A compiled artifact carries the access of the documents it was made from. A community or an entity that rests on a document the caller cannot read is left out, or rebuilt without it where that is cheap. Design 07, section 3.3, lists this as a known gap for dataset-level artifacts |

### 6.4 Corrective retrieval (RG-25)

A fixed, bounded graph of steps. It is not an agent, and needs none.

| Step | Design |
|---|---|
| 1. Retrieve | The `hybrid` strategy |
| 2. Grade | One structured-output call for a batch of passages: each is `relevant`, `partial` or `irrelevant`, with a score. The grader's model is a route of its own |
| 3. Decide | From the grades: `sufficient`, `ambiguous` or `insufficient`, by two thresholds of the template |
| 4. Refine | When sufficient or ambiguous: irrelevant passages are dropped, and a partial passage is cut to its relevant sentences where the template asks for it |
| 5. Correct | When ambiguous or insufficient, for at most the template's rounds (one by default, three at most): the question is rewritten from what was missing, and retrieval runs again. Where the template allows it, the scope widens to its other datasets, and a web search adds sources of kind `web` through `IWebSearchProvider` |
| 6. Return | The passages with their grades, and in the trace each correction that was made and why |
| Answer check | On `POST /answers`, where the template asks: each sentence of the answer is checked against its cited sources. An unsupported sentence is regenerated once, then removed and reported |
| Bounds | Rounds, grader calls, a deadline and a token budget. Reaching one returns what there is, marked incomplete. It is never an error |

### 6.5 Agentic retrieval

| Topic | Design |
|---|---|
| The toolset | Stays, and is published: `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `search_metadata`, `list_chunks`, `navigate_tree`, `navigate_structure`, and `graph_neighbours` added. Each is a route and an MCP tool, under the caller's identity, with a citation handle on every passage |
| The agent | Is not Prism-RAG's. `IAgenticRetriever` is a host interface: given a question, a scope, an effort level and a deadline, it returns an answer with citation handles, or passages. Prism-Agents' connection package `PrismAI.Agents.PrismRag` implements it with a governed agent over the toolset |
| Without Prism-Agents | The strategy `agentic` is refused with the code `strategy.unavailable`, and everything else works. The toolset still serves an agent the caller runs |
| What is deleted | `AgenticRetrievalAgentBuilder`, the budget enforcer, the script tool and the to-do provider in `PrismRag.AI`. Effort levels become limits of the run in Prism-Agents |

## 7. Design of the other changes

### 7.1 The move to Prism AI Studio (RG-17)

Code is moved, by `git mv`, into `products/Prism-Studio`, and its history goes with it. The [Studio design](../Prism-Studio/design/README.md) says what each part becomes there.

| Leaves Prism-RAG | Lines | Becomes in Prism AI Studio |
|---|---|---|
| `src/Web/prismrag-web` | 42,100 | The web client. Its knowledge screens stay in it, and call Prism-RAG's API |
| `PrismRag.AI/Canvas`, `PrismRag.Plugins.Nodes` | 8,600 | The canvas language, its compiler and the node pack |
| Module Agents | 8,000 | Agent designs and versions, sessions, schedules, webhooks, publishing, the tool catalogue and credentials, MCP registrations |
| Module Conversations | 5,900 | Assistants and chat as apps, search apps, attachments |
| Module Channels and the channel plugins | 3,100 | Channels as a way to publish an app |
| Module Identity | 11,200 | Accounts, sign-in, second factors, provisioning, workspaces, memberships |
| Platform: usage screens' API, the audit screen, sandbox administration, the plugin inventory, workspace export | 2,800 | The operate area |
| `OpenAICompat` for assistants and agents; the playground; about half of the command-line tool | 4,100 | Published endpoints, the playground, `prism-studio` |

`PrismRag.AI` is split and not moved: the canvas goes to Studio, and so does the skills source that gives an agent its skills; the knowledge and memory context providers go to `PrismAI.Agents.PrismRag`, which has providers of its own over the client and gains an in-process form; the citation registry goes to the Retrieval module; the rest is deleted with RG-3 and RG-5.

One part of the Agents module does not move: skill spaces and their index stay, and become the skill library of section 5.6. Studio keeps skills of its own for agents, so that a solution without a context layer can have them, and publishes to this library the skills that a template names.

### 7.2 Access (RG-18, RG-13)

| Topic | Design |
|---|---|
| Tenant | The workspace identifier, from the claim `tenant_id`, as the suite contract says. A tenant needs no row before its first use |
| Principal | A subject and its groups, as opaque strings, from the caller's token. Prism-RAG keeps no user |
| Callers | An end user's access token from the deployment's identity provider, validated by the host; or an API key of Prism-RAG's own, stored as a hash with a scope |
| Permissions | A grant gives a principal a role on a dataset, a memory or a template: reader, editor or owner. A tenant-wide role comes from a claim. `IKnowledgeAuthorizer` decides, with a default over the grants table, and a host may replace it. Its default denies |
| Document access lists | Stay as they are: source principals mapped to principals, written to the index, and enforced by step 150. The mapping from a source's users to principals is a host interface, `IPrincipalDirectory`, since the directory is no longer here |
| On the response | The identity a request ran under |
| Forgetting | `DELETE /memories/users/{subject}` removes what the memories of a tenant hold of one user, and reports what was removed |
| What is deleted | 17 tables of the Identity module, save `api_keys` and `resource_grants`; sign-in, sessions, cookies, passkeys, second factors, SCIM, invitations, the workspace tables |

### 7.3 Models, usage and limits (RG-10, RG-11)

| Topic | Design |
|---|---|
| The call sites | `IModelResolver` stays as the internal interface, implemented over `IModelGateway`, so that no call site changes. The tenant is an argument at the adapter, and the static scope ends there |
| References | A template names a route or a default. A model reference in a stored setting is `connection/model` |
| Use | Every call states its feature (`ingestion.enrichment.keywords`, `retrieval.rerank`, `retrieval.grade`, `answers.generate`) and tags its resource, its user and its run. Ingestion and compilation use the background lane |
| Connections | Prism-RAG holds none. `provider_instances`, `instance_models`, `default_models` and `model_groups` are deleted. A one-time export writes a development installation's instances as the gateway's `TenantModelSettings` |
| Host interfaces | Prism-RAG's secret store is registered as the gateway's `ISecretProvider`, its outbound guard as `IEndpointGuard`, its redactor as `IRedactor` |
| Speech and document recognition | Stay with the parsers that use them, as Prism Gateway's decision G4 leaves them. Speech synthesis for chat leaves with the chat |
| Usage | `usage_events` and `usage_daily` are deleted. Whoever shows usage reads the gateway's ledger |
| Limits | A tenant's documents, storage, chunks and concurrent ingestion, in `quotas`, set through the administration routes |

### 7.4 What the host supplies

| Interface | Required | Default | In the suite's host |
|---|---|---|---|
| `IModelGateway` | Yes | — | Prism Gateway, registered once for all components |
| The authentication scheme | Yes | Bearer tokens and API keys in the reference host | Prism AI Studio's |
| `IKnowledgeAuthorizer` | No | Grants | Grants, with Studio's roles as claims |
| `IPrincipalDirectory` | No | None: source principals map only where they equal a subject | Studio's directory |
| `IKnowledgeAuditSink` | No | A structured log record | The audit store Prism-Agents ships |
| `IAgenticRetriever` | No | None: the strategy is unavailable | `PrismAI.Agents.PrismRag` |
| `ISkillScriptRunner` | No | None: scripts do not run | Prism-Agents' sandbox |

The outbound guard stays in Prism-RAG, because connectors, URL import, web search and remote parsers fetch addresses that users supply, and a library that fetches must refuse by default. It is held to the suite's test vectors. The suite then has three guards and not two (section 9, decision 7).

### 7.5 Packages and hosts

| Package | Holds |
|---|---|
| `PrismAI.RAG.Abstractions` | The ports, the host interfaces, the template and retrieval contracts |
| `PrismAI.RAG` | The engine: the nine modules |
| `PrismAI.RAG.Server` | The routes and the MCP server, mapped in groups behind the host's authorisation |
| `PrismAI.RAG.Client` | The .NET client, generated from the OpenAPI description, with no other Prism-RAG dependency |
| `PrismAI.RAG.Plugins.Sdk`, `PrismAI.RAG.Conformance` | For plugin authors |
| `PrismAI.RAG.Cli` | The tool `prism-rag`: datasets, sources, templates, skills, search, administration |

The hosts that remain are the API host, the worker, the migrator and the parser host. The sandbox executor host is deleted. The TypeScript and Python clients are generated from the same description and cover the same API.

## 8. What this changes in the suite

This document changes the suite's shape, and the suite documents have not been revised for it. Until they are, they describe draft 0.2.

*Revised 2026-12-30:* the suite architecture was revised for five components on 2026-12-25, in its draft 0.5. On 2026-12-30 it and the simplification plan were revised for the owner's decision, taken before release, that Prism-RAG is the context layer. The simplification plan is still written for four components. The table is kept as the record of what changed.

| In the suite documents | Becomes |
|---|---|
| Four components in four layers, with Prism-RAG on top as "knowledge and experience" | Five: Prism AI Studio on top as the experience; Prism-RAG as the context layer, beside Prism AI Workflow and beneath Prism-Agents |
| Seam S3, Prism-RAG's assistants on Prism-Agents | Withdrawn. In its place, a host interface by which Prism-Agents supplies agentic retrieval |
| Seam S4, Prism-RAG's pipelines on Prism AI Workflow | Withdrawn |
| Seam S10, Prism-RAG to Prism Gateway | Stays, without the connection source |
| Seams S2 and S5 | Stay, and gain the strategies and the answer operation |
| "Prism-RAG is never quite alone", and installing it installs every layer | Prism-RAG alone is a backend with Prism Gateway in it. Installing Prism AI Studio installs every layer |
| Identity: "Prism-RAG when the suite runs as a platform" | Prism AI Studio |
| The Minimal profile: Prism-RAG's API with all roles | Prism AI Studio's host, with the context layer in it when a deployment wants one |
| Open decision SU-7, how the operator screens come together | Answered by Prism AI Studio, which is the one place. Each component keeps its console for use alone |
| The simplification plan's phases D and F, and its rule 1 | One phase for Prism-RAG, after decision 1 |

## 9. Decisions for the owner

| # | Decision | This document assumes |
|---|---|---|
| 1 | Is the platform as built released as Prism-RAG 1.0 before any of this? It is rule 1 of the simplification plan and decision 1 of 2026-12-22 | No. The as-built tree is tagged as the fixed point (RG-14), and the first release is the context layer. If the owner keeps the rule, the changes stand, and what draft 0.2 designed comes back for one release: two model paths, two hosts, runs in flight, the audit handover and upgrade migrations, about ten work packages |
| 2 | Does the experience become a product of its own, Prism AI Studio? | Yes: the request this document answers |
| 3 | Does Prism-RAG drop its workflow host altogether, and not adopt Prism AI Workflow as draft 0.2's RG-5 decided? | Yes (RG-24). The owner's decision 2 of 2026-12-22 was taken when canvases ran in Prism-RAG |
| 4 | Do users, sign-in and workspaces leave Prism-RAG? | Yes. It keeps keys and grants (RG-18) |
| 5 | Is a template a list of fixed stages, with no graph? | Yes. A graph is a flow in Prism AI Studio |
| 6 | Is the MySQL path removed, and are the migrations squashed? | Yes (RG-26) |
| 7 | Three outbound guards, held to the same vectors, or one small package that all components reference? | Three. A package shared by all components is what the suite contract chose not to have |
| 8 | Does `POST /answers` belong in the context layer? | Yes. It holds no conversation, and its citations are knowledge-layer logic. Without it a backend for RAG returns passages only |
| 9 | Is the product still named Prism-RAG? | Yes |

*Revised 2026-12-30:* what is decided.

- **Decision 1 is taken.** The platform as built is not released as Prism-RAG 1.0: it is tagged as the fixed point, `prism-rag-platform-fixed-point`, and the first release of Prism-RAG is the context layer. The owner asked on 2026-12-26 for the plan to be built, which Prism-RAG's records take as this decision ([status](../../products/Prism-RAG/design/implementation/STATUS.md), section 2; [ADR-R13](../../products/Prism-RAG/design/design/10-architecture-decision-records.md)). On 2026-12-30 the owner stated that nothing of the suite is released, and that Prism-RAG's change into the context layer is a decision taken before release. Rule 1 of the simplification plan is withdrawn, and what draft 0.2 designed for a release of the platform does not come back.
- **Decision 2** was the owner's on 2026-12-24: Prism AI Studio's decision S1.
- **Decisions 3 to 9** are made in the code as this document assumed, under the decision that Prism-RAG is the context layer. The repository holds no separate record of the owner's word on each of them. Two records touch them: Prism-RAG's requirements, draft 0.2, take the request of 2026-12-26 as acceptance of decision 6, and Prism AI Studio's decision S6, taken by the owner on 2026-12-28, gives accounts, workspaces and roles to Studio (decision 4).

## 10. Implementation plan

Work packages follow the format of the suite's other plans. Sizes are S (up to 3 days), M (up to 1 week), L (up to 2 weeks), for one engineer who knows the product. Tests are written first. Each package becomes a work package of Prism-RAG's own plan when it is accepted, under its rules.

*Refined since:* the [implementation plan](../../products/Prism-RAG/design/implementation/README.md) carries these packages out against the code as 56 work packages, C0.1 to C7.6, and about 63 engineer-weeks; 58 and 65 since the owner added domain ontologies and RAG profiles on 2026-12-26. On 2026-12-30 all 58 are done. It differs from this section in one matter of order: the stage runner (K3.1) and the other interfaces the knowledge side needs are introduced before the carve-out (K1), because the Ingestion module uses the canvas in nine files. Where the two differ, the implementation plan holds.

| Phase | Content | Work packages | Engineer-weeks | Needs |
|---|---|---|---|---|
| K0 | The fixed point, the platform, the names | 4 | 3 | — |
| K1 | The carve-out to Prism AI Studio | 6 | 8.5 | A `products/Prism-Studio` solution to receive the code |
| K2 | Models through Prism Gateway | 3 | 2.5 | Prism Gateway 1.0.0-alpha.1 or later |
| K3 | Ingestion without a workflow engine | 2 | 2.5 | — |
| K4 | Templates, skills and functions | 7 | 9.5 | K3 |
| K5 | Retrieval strategies | 7 | 9.5 | K4.1 |
| K6 | Access and the contract | 4 | 3 | K1 |
| K7 | Release | 4 | 3 | All |
| **Total** | | **37** | **41.5** | |

K1, K2 and K3 remove, and each makes the next smaller: they are done first and in that order. K4 and K5 add, and can run side by side once K4.1 is done. Draft 0.2 came to 27 packages and 25 weeks and added nothing to the product. Of this plan's 41.5 weeks, 19 are new capability (K4 and K5), and the 22.5 that remove and reshape are fewer than before, because nothing is done on two paths.

### Phase K0 — The fixed point, the platform, the names

#### K0.1 — The fixed point

**Changes:** RG-14 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| A tag of the platform as built. The conformance kits for models, tools and the sandbox, the model gateway's module tests, the escape tests and the outbound guard's vectors, published at that commit as a source archive with a manifest of hashes | A check that the archive's hashes match the tagged tree |

**Done when:** Prism Gateway and Prism-Agents can name one commit as the source of what they extracted.

#### K0.2 — .NET 11 and the suite's package versions

**Changes:** — · **Depends on:** K0.1 · **Size:** M

| Code | Tests |
|---|---|
| The whole tree on `net11.0`, `Microsoft.Extensions.AI` at the version Prism Gateway needs, and MAF 1.29.0 where it is still referenced, so that the code that moves arrives on the suite's versions | The existing suites, unchanged |

**Done when:** the solution builds and passes on the versions of the suite's release train.

#### K0.3 — The suite's names

**Changes:** RG-2 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| Options bound from `Prism:Rag:`. Meters, activity sources and metric names under `Prism.Rag.*` and `prism.rag.*`. The attributes `prism.tenant.id`, `prism.run.id` and `prism.session.id`. The claim `tenant_id`. Trace context on every outgoing call. The package identifiers of section 7.5. The schema `prism_rag` | `TelemetryNamesTests`: the committed list of instruments and attributes · `SuiteContractNamesTests` · `TraceContextTests` |

**Done when:** nothing carries a name that the suite contract will later ask to change.

#### K0.4 — PostgreSQL alone

**Changes:** RG-26 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| The project `PrismRag.Infrastructure.Migrations.MySql` and the MySQL branch of the relational dialect removed | The migration suites, on PostgreSQL |

**Done when:** one database engine is built and tested.

### Phase K1 — The carve-out

Each package moves code with its tests into `products/Prism-Studio` and leaves Prism-RAG building and green. Nothing is rewritten in this phase.

#### K1.1 — `PrismRag.AI` is split

**Changes:** RG-17; RG-3 · **Depends on:** K0.2 · **Size:** L

| Code | Tests |
|---|---|
| The canvas, its compiler, validator, serializer and variables, and the skills source, moved to Studio. The citation registry moved to the Retrieval module. The knowledge and memory context providers handed to `PrismAI.Agents.PrismRag`. The agent factory, sub-agents, compaction, the MCP connector and structured output deleted | The canvas suites, in Studio · the citation suites, in Retrieval · an architecture test: no project of Prism-RAG references a MAF package |

**Done when:** `PrismRag.AI` holds only the run engine, which K3 removes.

#### K1.2 — The experience modules move

**Changes:** RG-17 · **Depends on:** K1.1 · **Size:** L

| Code | Tests |
|---|---|
| The modules Agents (without skill spaces, which K4.4 turns into the skill library), Conversations and Channels, the plugins Nodes and Channels, the tool plugins other than retrieval, and their tables' migrations, moved to Studio. In Studio they call Prism-RAG through `PrismAI.RAG.Client` or its contracts in process | Their suites, in Studio · the architecture test of the module graph, with nine modules |

**Done when:** Prism-RAG builds without them.

#### K1.3 — The web client moves

**Changes:** RG-17 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| `src/Web/prismrag-web`, the TypeScript client's experience parts and the static-client hosting moved to Studio | The web suites, in Studio |

**Done when:** Prism-RAG's API host serves no page.

#### K1.4 — Identity leaves, Access arrives

**Changes:** RG-18 · **Depends on:** K1.2 · **Size:** L

| Code | Tests |
|---|---|
| The Identity module moved to Studio. A module `Access` in Prism-RAG with the principal from the caller, `api_keys` and `resource_grants`, and `IKnowledgeAuthorizer`. `PrismRag.Infrastructure` no longer references the Identity contracts: `IWorkspaceContext` becomes a tenant and a principal | `AccessTests`: a principal sees what its grants allow · a key sees its scope · two tenants never meet · the retrieval suites' permission cases, unchanged in what they assert |

**Done when:** Prism-RAG holds no user and no workspace row, and its permission tests pass.

#### K1.5 — The platform is reduced

**Changes:** RG-7; RG-11; RG-17 · **Depends on:** K1.4 · **Size:** M

| Code | Tests |
|---|---|
| The audit chain, the usage aggregation, sandbox administration and trace export removed or moved. `IKnowledgeAuditSink` with its default. Limits, erasure, export and webhooks kept | `AuditSinkTests`: each audited event reaches the sink once, with the suite's audit shape · `LimitsTests` |

**Done when:** the Platform module holds what section 3.4 gives it.

#### K1.6 — Hosts and tools are trimmed

**Changes:** RG-4; RG-8; RG-17 · **Depends on:** K1.2 · **Size:** S

| Code | Tests |
|---|---|
| The sandbox projects, the executor host and the adapter projects deleted. The OpenAI-compatible routes for assistants and agents moved. The command-line tool reduced to knowledge and renamed `prism-rag` | The deployment tests, for the four hosts that remain |

**Done when:** the solution holds no project that section 3 does not name.

### Phase K2 — Models through Prism Gateway

#### K2.1 — The resolver over the gateway

**Changes:** RG-10 · **Depends on:** K1.4 · **Size:** M

| Code | Tests |
|---|---|
| `GatewayModelResolver` behind `IModelResolver`. Features, lanes and tags on every call. The secret store, the guard and the redactor registered behind the gateway's host interfaces | `GatewayModelResolverTests`: each member · the tenant is an argument · ingestion uses the background lane · the gateway's testing package as the model in every suite that calls one |

**Done when:** every model call of Prism-RAG passes Prism Gateway.

#### K2.2 — The model gateway is deleted

**Changes:** RG-10 · **Depends on:** K2.1 · **Size:** S

| Code | Tests |
|---|---|
| The Models module's pipeline, resolution, rate limiting, failover and metering, and the nine model plugins, deleted. An export of provider instances as `TenantModelSettings` | The architecture rule: no project of Prism-RAG constructs a provider's client |

**Done when:** Prism-RAG holds no code that makes a provider's client.

#### K2.3 — Usage and limits

**Changes:** RG-11 · **Depends on:** K2.1 · **Size:** S

| Code | Tests |
|---|---|
| `usage_events` and `usage_daily` dropped. The quota service reduced to the limits of section 7.3 | `LimitsTests`: an upload over the limit is refused before work starts |

**Done when:** a model call's only record is the gateway's.

### Phase K3 — Ingestion without a workflow engine

#### K3.1 — The stage runner

**Changes:** RG-24 · **Depends on:** K1.1 · **Size:** L

| Code | Tests |
|---|---|
| `StageRunner` over the existing stage plugins and `StageResultStore`. The worker runs it under the job's lease. Progress, cancellation and retry as today | The ingestion suites, unchanged in what they assert · `ResumeTests`: a run stopped after any stage resumes at the next and repeats no model call · `ChaosTests`: a worker killed mid-stage loses nothing |

**Done when:** every ingestion suite passes with no workflow type on the call stack.

#### K3.2 — The run host is deleted

**Changes:** RG-5 · **Depends on:** K3.1 · **Size:** S

| Code | Tests |
|---|---|
| `PrismRag.AI/Runs`, the port `IWorkflowHost` and its kit, the host plugin, `PrismRag.Abstractions.Agents`, and the tables `runs`, `run_events`, `pending_requests`, `workflow_checkpoints` and `run_effects` | The architecture test: no reference to a MAF package anywhere in the solution |

**Done when:** `PrismRag.AI` no longer exists.

### Phase K4 — Templates, skills and functions

#### K4.1 — The template model

**Changes:** RG-19 · **Depends on:** K3.1 · **Size:** L

| Code | Tests |
|---|---|
| The Templates module: the document, its schema, canonical form and hash, `extends`, validation, the life cycle, the store, and the routes to create, publish, retire, export, import and validate | `TemplateDocumentTests`: the canonical form is stable · `TemplateValidationTests`: each error with its path · `TemplateInheritanceTests` · `TemplateTenancyTests` |

**Done when:** a template of any kind can be stored, validated and published.

#### K4.2 — Ingestion templates

**Changes:** RG-19 · **Depends on:** K4.1 · **Size:** L

| Code | Tests |
|---|---|
| The stage runner driven by a resolved ingestion template. Thirteen built-in templates converted from the embedded pipelines. Matching. A dataset's pinned list. The tables `pipelines` and `pipeline_versions` and the canvas pipeline types removed | `BuiltInTemplateParityTests`: for each of the thirteen, the same fixture gives the same chunks as the pipeline it replaces · `TemplateMatchTests` |

**Done when:** every dataset ingests through a template, and the result equals what its pipeline gave.

#### K4.3 — Supporting functions

**Changes:** RG-21 · **Depends on:** K4.1 · **Size:** M

| Code | Tests |
|---|---|
| The port, the catalogue, the plugin `functions.builtin` with the twelve functions of section 5.7, and `apply` in the stages | `TCK-FUNCTION` on each · the tests each function's code had where it was lifted from |

**Done when:** a template can name a function, and the code it was lifted from calls the function.

#### K4.4 — The skill library

**Changes:** RG-20 · **Depends on:** K4.1 · **Size:** M

| Code | Tests |
|---|---|
| Skill spaces and their index, kept back from the Agents module in K1.2, moved into the Templates module, with versions. The routes to list, search and read. The built-in skills. `ISkillScriptRunner` | `SkillIndexTests`: a folder becomes a skill with its files · a changed file is a new version · `SkillAccessTests`: a tenant reads only its own |

**Done when:** a template can name a skill by version, and a caller can read it.

#### K4.5 — Extraction templates

**Changes:** RG-19; RG-20; RG-21 · **Depends on:** K4.3, K4.4 · **Size:** L

| Code | Tests |
|---|---|
| The extract stage: selection, the call, bounded function calls, mapping, validation, the six targets, the cache. The metadata enricher re-expressed as a built-in extraction template | `ExtractionTests`: each target · an invalid answer is repaired once, then dropped · a function call beyond the bound ends the round · `InjectionTests`: an instruction inside a document is not followed · `MetadataParityTests` against the enricher |

**Done when:** an organisation can extract a schema of its own from its documents with a template and a skill, and no code.

#### K4.6 — Compilation templates and memory

**Changes:** RG-19 · **Depends on:** K4.5 · **Size:** M

| Code | Tests |
|---|---|
| Template groups become compilation templates. The graph compiler's extraction, claim extraction and the Memory module's extraction run on extraction templates | The compilation and memory suites, unchanged in what they assert |

**Done when:** every model-driven extraction in the product is a template.

#### K4.7 — Test runs and the catalogue

**Changes:** RG-19 · **Depends on:** K4.2, K4.5 · **Size:** S

| Code | Tests |
|---|---|
| `POST /templates:test` on a sample. `GET /catalog/{parsers,chunkers,enrichers,compilers,functions,strategies}` with the schema of each plugin's settings | `TemplateTestRunTests`: nothing reaches a dataset |

**Done when:** a designer can build a palette and try a template from the API alone.

### Phase K5 — Retrieval strategies

#### K5.1 — The strategy port and retrieval templates

**Changes:** RG-22 · **Depends on:** K4.1 · **Size:** M

| Code | Tests |
|---|---|
| `IRetrievalStrategy`, `hybrid` and `sql` behind it, the kit `TCK-STRATEGY`, retrieval templates, and the rule that a request narrows a template | The retrieval suites through the port · `TemplateNarrowingTests` |

**Done when:** every retrieval names a strategy, and the default behaves as before.

#### K5.2 — Answers and citations

**Changes:** RG-22 · **Depends on:** K5.1 · **Size:** L

| Code | Tests |
|---|---|
| `POST /answers`, from the completion service's budget, source formatting, generation and citation stages. `POST /citations:attribute` | `AnswerTests`: the citations of an answer equal those the Conversations module gave for the same sources · no conversation is stored · `StreamingTests` |

**Done when:** one call returns a cited answer, and Prism-RAG stores nothing of it.

#### K5.3 — Corrective retrieval

**Changes:** RG-25 · **Depends on:** K5.2 · **Size:** L

| Code | Tests |
|---|---|
| The grader, the decision, refinement, the bounded correction, the web fallback, the answer check | `CorrectiveTests`: each decision · each bound · a web source is cited as one · the evaluation fixture: fewer unsupported sentences than `hybrid`, at a recorded cost |

**Done when:** the strategy lowers the rate of unsupported answers on the fixture corpus, and its cost is known.

#### K5.4 — Entity records and local graph retrieval

**Changes:** RG-23 · **Depends on:** K5.1 · **Size:** M

| Code | Tests |
|---|---|
| Records of kind `entity`. The mode `local`. Access on compiled artifacts | `GraphLocalTests` · `ArtifactAccessTests`: an entity that rests only on a document the caller cannot read is not returned |

**Done when:** a question about an entity returns its relations and their sources.

#### K5.5 — Communities and global graph retrieval

**Changes:** RG-23 · **Depends on:** K5.4 · **Size:** L

| Code | Tests |
|---|---|
| The compiler `compilation.communities`, incremental. The mode `global` | `CommunityTests`: a changed document recomputes only its communities · `GraphGlobalTests` · the evaluation fixture for corpus-wide questions |

**Done when:** a question about the whole corpus is answered from community reports, with sources.

#### K5.6 — Agentic retrieval through the host

**Changes:** RG-22 · **Depends on:** K5.1, K1.1 · **Size:** M

| Code | Tests |
|---|---|
| The toolset as routes and MCP tools, with `graph_neighbours`. `IAgenticRetriever`. In Prism-Agents, its implementation in `PrismAI.Agents.PrismRag` | `ToolsetTests`: each tool under the caller's identity · `StrategyUnavailableTests` · in Prism-Agents, the agentic suites that Prism-RAG had |

**Done when:** agentic retrieval works where Prism-Agents is present, and is refused clearly where it is not.

#### K5.7 — Evaluation by strategy

**Changes:** RG-22 · **Depends on:** K5.3, K5.5 · **Size:** S

| Code | Tests |
|---|---|
| An evaluation run names a retrieval template. Answer-level measures beside recall, MRR and nDCG: the share of supported sentences, and cost | The quality gate in the pipeline, for each strategy |

**Done when:** two strategies can be compared on one evaluation set.

### Phase K6 — Access and the contract

#### K6.1 — Callers

**Changes:** RG-13; RG-18 · **Depends on:** K1.4 · **Size:** M

| Code | Tests |
|---|---|
| An end user's token accepted on every route. The identity used, on the response. `IPrincipalDirectory` | `RetrievalIdentityTests` · `DocumentAclTests`, with a directory supplied and without |

**Done when:** `RAG-USER` is closed.

#### K6.2 — The missing routes

**Changes:** RG-12; RG-13 · **Depends on:** — · **Size:** S

| Code | Tests |
|---|---|
| Documents by metadata, named chunks with neighbours, and the deletion of a user's memory | `MetadataSearchTests` · `MemoryDeletionTests` |

**Done when:** `RAG-META` and `RAG-FORGET` are closed, and Prism-Agents' interim measures can go.

#### K6.3 — The published description and its client

**Changes:** RG-12 · **Depends on:** K4.7, K5.6 · **Size:** M

| Code | Tests |
|---|---|
| The OpenAPI description as a release asset. `PrismAI.RAG.Client` and the TypeScript and Python clients generated from it. The stability rule and its check | `ApiDescriptionTests` · `ApiCompatibilityTests` · `ClientContractTests` |

**Done when:** a consumer can pin a version of the contract.

#### K6.4 — Lifecycle for a host

**Changes:** RG-18 · **Depends on:** K1.5 · **Size:** S

| Code | Tests |
|---|---|
| Routes and interfaces to set a tenant's limits, erase a tenant, erase a user's data, and export a tenant, so that a host can run one offboarding across components | `ErasureTests`: nothing of the tenant remains in the database, the index or the blob store |

**Done when:** Prism AI Studio can offboard a workspace through Prism-RAG's interface.

### Phase K7 — Release

#### K7.1 — One baseline

**Changes:** RG-26 · **Depends on:** all · **Size:** S

| Code | Tests |
|---|---|
| The migrations squashed into one baseline for the schema `prism_rag` | A fresh install equals the model · row-level security on every tenant-owned table |

#### K7.2 — Documents

**Changes:** RG-9 · **Depends on:** — · **Size:** M

| Code | Tests |
|---|---|
| Prism-RAG's product, design and implementation documents revised: the requirement areas FR-ID, FR-MOD, FR-CHAT, FR-SRCH, FR-AGT, FR-TOOL, FR-CH and the experience parts of FR-API and FR-ADM marked as moved, with where to; decision records for RG-5, RG-17, RG-18, RG-19 and RG-24; the suite pages | Links resolve · no page describes as Prism-RAG's what another component owns |

#### K7.3 — Deployment

**Changes:** — · **Depends on:** K1.6 · **Size:** S

| Code | Tests |
|---|---|
| Compose files and manifests for the API host, the worker and the parser host | The deployment tests |

#### K7.4 — Release 1.0

**Changes:** RG-1 · **Depends on:** all · **Size:** M

| Code | Tests |
|---|---|
| The release criteria: the conformance kits, the retrieval quality gates for each strategy, the isolation suite, the API compatibility baseline | — |

**Done when:** Prism-RAG 1.0, the context layer, is published. *2026-12-30:* not published. The release is prepared (Prism-RAG's work package C7.6); version 1.0.0 in the source and the repository's tag `v1.0.0` name the version being prepared, and neither is a release.

## 11. Risks

| Risk | Sign that it is happening | Response |
|---|---|---|
| The carve-out breaks what was in review | A suite that passed before K1 fails after it, in either product | K1 moves and does not rewrite. Each package leaves both solutions green, and a failure is fixed before the next package |
| Prism AI Studio is not ready to receive the code | K1 is blocked on a solution that does not exist | The receiving solution is the first work of Studio's plan, and needs only to build |
| Templates are less expressive than the canvas pipelines they replace | A custom pipeline cannot be written as a template | The parity tests of K4.2 cover the thirteen built-in ones. No custom pipeline exists in a released installation. A need for a graph is met by a flow in Studio |
| Function calling inside extraction grows into an agent | A request for a function with an effect, or for more rounds | The port's rules and its kit: deterministic, pure, bounded. Anything else is Prism-Agents' |
| Corrective and global graph retrieval cost more than they return | The evaluation of K5.3 or K5.5 shows no gain | Each is measured against `hybrid` before it ships, and ships off by default |
| Agentic retrieval depends on another component's release | Prism-Agents' package is late | The toolset ships alone, and the strategy is refused clearly until then |
| The suite documents contradict this one | A reader finds four components and seam S4 | Section 8 lists every place. The suite architecture and the simplification plan are revised once the owner has decided section 9. *2026-12-30:* revised: the architecture for five components and for the decision, the simplification plan for the decision only |
| Prism-Agents and Prism Gateway were extracted from code that is now deleted | A parity re-check has nothing to run against | The tag and the published kits of K0.1 |
