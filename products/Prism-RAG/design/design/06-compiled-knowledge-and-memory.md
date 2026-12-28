# 06 — Compiled Knowledge and Memory

Two kinds of derived knowledge: what the corpus says as a whole, compiled into artifacts, and what conversations established, kept as memory. Both are the platform's, with the graph completed and their model-driven steps moved onto templates.

## 1. Compilation

### 1.1 Scopes and kinds

| Scope | Runs | Kinds | State |
|---|---|---|---|
| Document | In the ingestion run, at the `compile` stage | `tree`, `page_index`, `mind_map`, `timeline` | Stays |
| Dataset | In the background, role `compilation` | `graph`, `wiki`, `skills` (the navigation directory) | Stays |
| Dataset | The same | `communities` | New |

Each kind is an `IKnowledgeCompiler` with the identifier `compilation.<kind>`. A compilation template names which run and with what options ([document 04](04-templates-skills-and-functions.md), section 5).

### 1.2 What a compiler produces

| Output | Stored | Searchable |
|---|---|---|
| `CompiledArtifact`: a key, a title, a body, the chunk identifiers it was made from, fields, whether it was edited by hand | `artifacts` | Where its kind says so: `summary`, `tree_node`, `claim`, and newly `wiki`, `entity`, `community` |
| `CompiledEdge`: from, to, a relation, a weight, source chunk identifiers | `artifact_edges` | No: read through navigation |

Every extraction a compiler makes keeps the identifiers of its source chunks. A compiler never cites a chunk of a removed document: the kit `TCK-COMPILER` holds it.

### 1.3 The dataset scheduler

Unchanged. The system of record is `compile_backlog`.

| Step | Does |
|---|---|
| Enqueue | The `compile` stage inserts one item for each dataset-scope kind of the document's compilation template; the handler of `documents_deleted` one for each removed document; a regeneration one for each kind. An item already waiting is brought up to date, not doubled |
| Wait | A quiet period of 60 seconds since the last change, to batch a burst |
| Claim | Under a lease for each dataset and kind, the scheduler claims the items and builds a plan: documents added, changed and removed; the template; the model |
| Run | A compile run, with its lease renewed. At most two for a worker and one for a tenant |
| Finish | Claimed items are deleted, save those that changed meanwhile. On failure they are released with a backoff that doubles from 30 seconds |

A compile run is not durable in itself: one that loses its worker gives its items back when its lease runs out, and the next run starts again, which the content-keyed cache makes cheap.

### 1.4 Compilers

The algorithms of tree, page index, mind map, timeline, wiki and the navigation directory are the platform's (its design 05, section 13.2). Two things change, and one compiler is new.

| Compiler | Change |
|---|---|
| All that extract | The map step that asks a model for structure runs an extraction template. `graph` uses one with the target `graph`, whose schema is the entity and relation specification; `tree` uses one with the target `claims`; `timeline` one whose `map` applies `dates.normalise`. The prompts they had are the built-in skills' instructions |
| `wiki` | Its pages are written to the index as records of kind `wiki`. The platform specifies this and its code does not do it |
| `communities` | New, below |

## 2. The graph

### 2.1 From text to entities

| Step | Design | State |
|---|---|---|
| Extract | For each document, an extraction template with the target `graph` returns entities (name, type, description) and relations (source, target, type, description, strength), each with its source chunks | Changed: was the compiler's own prompt |
| Resolve | `entities.resolve`: an entity is matched to an existing one by normalised name and type, then by the similarity of its description. A match merges descriptions and unions sources | Stays; now a function |
| Store | Entities as `artifacts` of kind `graph` with a stable key; relations as `artifact_edges` | Stays |
| Merge | The dataset's graph is the merge of its documents' contributions. A changed document replaces its contribution; a removed one subtracts it. An entity with no remaining source is removed | Stays |
| Index | Each entity is a record of kind `entity`: its name as the title, its type, its merged description as the text, embedded. It carries the union of the access of its source documents (section 2.4) | New |

### 2.1.1 Under a domain ontology

*Added in draft 0.2 (RAG-ONT-1 to RAG-ONT-6).* An extraction with the target `graph` may name an ontology, and the graph and communities compilers take it as their `ontology` option. The model is given the ontology's types and its output schema allows only their names; a type it gives anyway is mapped to a declared type by name or alias, ignoring case and separators, and otherwise dropped and counted (or kept as `Other`, or failed, by the ontology's rules). A relation is kept only between entity types its relation type allows, both ways for a symmetric one. An attribute that names a supporting function is normalised through it. The ontology's identity is part of the compilation template's resolved form, so a new version recompiles exactly the documents and communities that rest on it.

### 2.2 Communities

A compiler of dataset scope, `compilation.communities`, that runs after `graph`.

| Step | Design |
|---|---|
| Detect | A hierarchical clustering of the entity graph, weighted by relation strength, by the Leiden method, to the number of levels the template asks for (3 by default). Level 0 is the finest. The result is deterministic for a graph: the algorithm is seeded from the dataset's identifier |
| Identify | A community's key is a hash of its level and its sorted member entity keys. A community whose members did not change keeps its key and its report |
| Report | For each new or changed community, one model call writes a report from its entities, their relations and their strongest claims, within a token limit: a title, a summary, findings with the entities they rest on, and a rating of importance. A parent's report is written from its children's reports |
| Store | An artifact of kind `community`, with edges to its members and its parent. A record of kind `community`, with its level in `metadata.level`, its report as text, embedded |
| Incremental | A changed document changes some entities. Only the communities that hold them, and their ancestors, are detected again and reported again. A full detection runs when more than a fifth of the entities changed |
| Cost | One call for each changed community. The template may bound the number of communities reported at each level; the rest keep a report built from their members' descriptions without a model |

Communities are a Should (RAG-GRF-3): they ship if the evaluation shows that the global mode answers corpus-wide questions that `hybrid` cannot, at a cost that is recorded.

### 2.3 Reading the graph

`INavigationService`, declared in the abstractions, implemented by Compilation and used by Retrieval, stays: `HasArtifactsAsync`, `RouteAsync`, `StructureAsync`, `SectionOfAsync`, `NeighboursAsync`. It gains three members.

| Member | Returns |
|---|---|
| `EntitiesAsync(scope, names or ids)` | Entities with their descriptions |
| `NeighboursAsync(scope, entity, depth, limit)` | Related entities with the relation, its strength and its source chunks. Exists; gains `depth` |
| `CommunitiesAsync(scope, level, entity?)` | Communities of a level, or those that hold an entity |
| `CommunityAsync(scope, key)` | One community's report and members |

Each is also a route under `datasets/{id}/graph`, and `graph_neighbours` is a tool of the published toolset.

### 2.4 Access to compiled knowledge

The platform's design lists a known gap: a dataset-level artifact carries no access list, so a reader of the dataset sees knowledge compiled from documents they may not read. It is closed.

| Rule | Design |
|---|---|
| What an artifact carries | `access`: `open` when every source document is open; otherwise the set of principals that may read all of its source documents, or `restricted` with the list of source documents when that set would be too large to store |
| At retrieval | A record of a compiled kind is filtered as a chunk is, on `acl_principals`. Where it is `restricted` by documents, the caller must be able to read each |
| At navigation | The same check, on the artifact |
| The cost of being exact | An entity that rests on one open and one restricted document is visible to all, with only the open document's contribution shown: its description and sources are filtered to what the caller may read. A community report is visible only to a caller who may read every document it rests on, since a summary cannot be filtered |
| When access changes | A document's access change marks the artifacts that rest on it, and their records are patched in place, as a chunk's are |

## 3. Use at retrieval time

| Compiled knowledge | Used by |
|---|---|
| `summary`, `wiki`, `claim` records | Any strategy: they are candidates beside chunks, and can be excluded by `kinds` |
| Trees, page indexes | Structure expansion; the tools `navigate_tree` and `navigate_structure` |
| Entities and relations | The strategy `graph`, local mode; `graph_neighbours` |
| Communities | The strategy `graph`, global mode |
| The navigation directory | The tool `navigate_tree`, for an agent to descend from a summary to a source |

## 4. Memory

### 4.1 The model

Unchanged.

| Topic | Design |
|---|---|
| A memory | Has an embedding model, an extraction template (`builtin/memory-items` unless it names one, in place of its per-type prompts and temperature since C7.1), a chat model for a host without the extraction service, the types it keeps, a size limit (5 MiB by default and at most), a forgetting policy, and its isolation: shared, or separate for each end user |
| Types | `raw` (the messages themselves, always kept), `semantic` (facts), `episodic` (what happened), `procedural` (how something is done) |
| A message | A role, content, and who it belongs to: an end user, an agent, a session. A sequence number in its memory |
| An item | A type, content of at most 4,000 characters, the messages it came from, the same ownership, a time, a validity range, and whether it was forgotten |
| The index | `memory_d{n}`: `kind`, `text`, `end_user`, `agent_id`, `session_id`, `at`, `valid_from`, `valid_to`, `forgotten`, `available`, `lang`, `vector`. The memory's identifier stands where a dataset's does |
| The lock | The embedding model and the types cannot change once a memory holds messages |

### 4.2 Writing and extraction

| Step | Design | State |
|---|---|---|
| Write | `IMemoryService.WriteAsync(memory, messages)` stores the messages and enqueues `memory.extract` | Stays |
| Index | The job indexes the raw messages | Stays |
| Extract | For batches of 40 messages (at most 10 batches a job), grouped by end user, agent and session, one structured call for each type the memory keeps | Changed: the call runs the memory's extraction template, `builtin/memory-items` by default, with the scope `message` and the target `memory` |
| Deduplicate | An item equal to an existing one after normalisation, or with a cosine similarity of 0.9 or more, is merged into it, with its sources added | Stays |
| Forget | Under the size limit, by the policy: oldest first, over messages and items, keeping messages not yet extracted | Stays |

A memory that names its own extraction template can decide what counts as worth remembering: a schema for a customer's preferences, a skill that says what to ignore.

### 4.3 Reading

`IMemoryService.SearchAsync(query)` runs the hybrid pipeline over the memory's collection, without reranking and with five results by default, filtered to items that are not forgotten, to the types asked for, and, where the memory is isolated for each user, to the end user. Raw messages are searchable as a type of their own.

### 4.4 Forgetting a user

New (RAG-MEM-5, and the gap `RAG-FORGET` of Prism-Agents' status).

`DELETE /memories/users/{subject}` removes, in every memory of the tenant, the messages and items whose end user is the subject, and their records, and answers with counts for each memory. An item extracted from messages of several users keeps existing with the remaining sources. It is one call, idempotent, and audited (`memory.user_forgotten`), made by the user themselves or by a tenant administrator. It runs in the request whatever the size; making it an operation resource for a user with more than 10,000 rows is open, for phase C7. Indexes on the tenant and the end user of messages and items serve it.

## 5. Telemetry

| Signal | Meaning |
|---|---|
| `prism.rag.compilation.backlog` | Items waiting, by kind; age of the oldest |
| `prism.rag.compilation.runs` | By kind and outcome; duration |
| `prism.rag.graph.entities`, `.relations`, `.communities` | Sizes, by dataset |
| `prism.rag.communities.reports` | Reports written, by whether a model wrote them |
| `prism.rag.memory.extraction.lag` | Age of the oldest message not yet extracted |
| `prism.rag.memory.items` | Written, merged, forgotten |
