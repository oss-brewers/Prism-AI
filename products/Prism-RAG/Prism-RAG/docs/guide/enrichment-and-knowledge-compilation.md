# Enrichment and knowledge compilation

**Level:** Intermediate → Advanced · **Status:** Built: keyword, question, summary, metadata and tag enrichment; the compilers (tree, page index, mind map, graph with communities, timeline, wiki, skills directory), the dataset scheduler, artifacts and navigation; since phase C4 configured by ingestion and compilation templates, with extraction templates and skills in place of fixed prompts. Component tests that need PostgreSQL wait for Docker

## In short

After a document is cut into chunks, Prism-RAG can ask a language model to **add to each chunk** things that make it easier to find: keywords, the questions it answers, a short summary that situates it in its document, tags, and document metadata. This is **enrichment**. It can also go further and **compile** a whole dataset into structured knowledge: a tree of summaries, a map of the people and things it mentions and how they relate, a timeline, a mind map, or a small wiki. Compiled knowledge is browsable and is used to answer questions that no single passage answers.

Both are optional, cost model calls, and are set by the dataset's templates: enrichers in an ingestion template's `stages.enrich`, a compilation template in its `stages.compile` ([Templates and skills](templates-and-skills.md)).

## Key ideas

| Idea | What it means |
|---|---|
| **Enrichment** | Optional model-driven steps after chunking, in the ingestion template's `enrich` stage. Each enricher is listed separately, with its skill and model. |
| **Keywords, questions** | Extra text stored on a chunk and searched with it. A question like "How do I reset my password?" helps a chunk that never uses those words. |
| **Contextual summary** | A short summary of where a chunk sits in its document, so a chunk that says "it" or "this clause" can still be found. |
| **Tag set** | A dataset whose tagged chunks serve as examples for tagging other datasets. |
| **Knowledge compilation** | A language model builds structured **artifacts** from chunks, per document and per dataset. |
| **Artifact** | One compiled structure: a tree, page index, mind map, graph, timeline, wiki page or skills directory. Artifacts keep references to their source chunks. |
| **Compilation template** | A template of kind `compilation`: the compilers it runs, each with its scope (`document` or `dataset`) and settings, and the extraction templates they use. An ingestion template names one in `stages.compile`. |
| **Community** | A group of closely related entities of the graph, at a level of a hierarchy, with a report the model wrote about it; the `graph` strategy's global mode reads the reports. |
| **Claim** | An atomic statement extracted with a verbatim quote and its source chunk. |

## Enrichment


### The enrichers

| Enricher | What it adds | Setting |
|---|---|---|
| **Auto-keywords** | Up to *N* keywords or phrases per chunk, in the chunk's language | *N*: 0–30, default 0 (off); editable prompt |
| **Auto-questions** | Up to *N* questions each chunk answers; stored and searchable | *N*: 0–10, default 0 (off); editable prompt |
| **Contextual summary** | A concise, source-faithful summary situating the chunk in its document | On or off; editable prompt |
| **Metadata extraction** | Fills the dataset's generated metadata fields for each document, respecting their type and allowed values | Fields configured in the dataset |
| **Auto-tags** | Up to *N* tags per chunk from a referenced tag set | `autoTags`: the tag-set dataset and *N* (1–10, default 3); editable fallback prompt (`prompts.tags`) |

### Turning enrichment on

List the enrichers in an ingestion template's `stages.enrich`, each `{ enricher, skill?, model?, required?, … its options }`; `builtin/enriched` is `builtin/general` with keywords, questions and a summary:

```yaml
template: prism.rag/1.0
kind: ingestion
name: builtin/enriched
extends: builtin/general@1
stages:
  enrich:
    - { enricher: keywords, count: 5 }
    - { enricher: questions, count: 3 }
    - { enricher: summary }
```

Each enricher's instructions are a built-in skill (`builtin/keywords`, `builtin/questions`, `builtin/summary`, `builtin/document-summary`, `builtin/metadata-fields`, `builtin/tags`); name a skill of your own to change them. The model is the template's `models.chat`, else the default for the feature `ingestion.enrich.<enricher>`. A dataset's metadata fields (`metadataFields`, `builtInMetadata`) are filled by the extraction `builtin/metadata-fields`. The dataset routes also still take the platform's `enrichment` settings of a dataset (`keywords`, `questions`, `summary`, `metadataFields`, `builtInMetadata`, `autoTags`, `prompts`, `model`, `required`), which apply in the same stage. A change applies to documents ingested afterwards; `POST /rag/v1/datasets/{id}/documents:reapply` ingests again those whose configuration changed. Each enricher adds about one model call per chunk (the metadata extraction one per document); results are cached by content, template and model, so an unchanged chunk is never enriched twice.

### How it runs

- Chunks are processed in batches of 16 (or a token budget), with up to 4 batches at a time per run, within the model's rate limit.
- Keywords and questions take one structured-output call per batch. The summary first computes a document summary once (from its outline and opening chunks), then makes one call per chunk with it as shared context. Metadata takes one call per document over a sample of its chunks, with a JSON Schema built from the configured fields; the built-in fields `file_name` and `update_time` need no model.
- Every call is cached by content, prompt and model: re-running on unchanged chunks makes **no** model calls. Cost is recorded in usage under the feature `ingestion.enrichment.<enricher>`, per document.
- A failed enrichment does not discard the chunk: it is indexed without that field and the run completes with a warning — unless the stage is marked **required**.

### Metadata extraction

Configure generated fields per dataset: name, description, type and, optionally, allowed values. A field with allowed values never receives another value. Extracted metadata is used by [metadata filters](retrieval-and-search.md#metadata-filters), including the automatic filters a model derives from a question.

### Auto-tags

A tag set is a dataset designated as a tag source (see [Datasets and documents](datasets-and-documents.md#tag-sets)). For each chunk, the eight tagged chunks of the tag set nearest it (by the tag set's own embedding model) vote on its tags, each by its similarity; the *N* heaviest are kept, with their weights, which sum to 1, as the chunk's **tag features**. A chunk that no tagged example is near is tagged by the chat model, which is shown the tag set's tags (up to 200, the most used first) and may choose only among them, all of equal weight; a word that is not a tag of the set is dropped. The tags join those a person gave the chunk. Assigned tags are always members of the tag set.

At query time the same vote tags the question, for each tag set the datasets searched name, and ranking adds the similarity of the question's tags and the chunk's tag features to its relevance (see [the formulas](retrieval-and-search.md#formulas)). A tag set that cannot be read weighs nothing, and the retrieval trace says so.

## What gets embedded

An ingestion template's `stages.embed` controls the vector each chunk gets.

| Setting | Default | Effect |
|---|---|---|
| **Embedded fields** (`fields`) | `text` | What is embedded: the chunk's indexed text, its generated questions, its contextual summary, or a combination (joined with newlines); a chunk without any of the chosen fields is embedded by its text, with a warning |
| **Filename weight** (`filenameWeight`) | 0.1 (range 0–1) | The document title's vector is blended into each chunk's: `normalize((1 − w) · v_text + w · v_title)`. 0 gives a pure content vector |

Embedding requests are batched by token budget and retried on transient errors; over-long input is truncated to the model's limit and flagged. Embeddings are cached by model and text, so unchanged chunks are never re-embedded.

## Knowledge compilation


### Artifact types

| Type | What it builds | Notable settings |
|---|---|---|
| **Tree** | Chunks clustered by similarity (with the dataset's embedding model) and summarised recursively into a hierarchy until one root or the maximum depth; the root is a searchable `summary` record and the other nodes `tree_node` records; optional claim extraction, each claim with a verbatim quote and its chunk (a claim whose quote is not in its passage is dropped with a warning); optional re-chunking by the tree's leaves | `threshold` (0.75), `ratio` (0.3), `maxDepth` (4), `maxTokens` per summary (256), `claims`, `rechunk`, `prompt`, `claimPrompt` |
| **Page index** | A hierarchical index following the document's own headings, with a summary per section made bottom-up from its passages and its sub-sections' summaries, its page range and its chunks | `maxDepth` (6), `maxTokens` (200), `prompt` |
| **Mind map** | A central topic and its branches: the topics of each section's passages, merged by label and, with the dataset's embedding model, by meaning, under a single root the model names | `maxDepth` (3, the root included), `similarity` (0.9), `batch` (20 chunks a call), `prompt` |
| **Graph** | Entities and relations extracted under an entity specification and a relation specification (types, descriptions, examples); mentions of one entity across chunks and documents resolved into one node, by name and type and, with the dataset's embedding model, by meaning; every entity and relation keeps its sources. A dataset-level compilation: each document's contribution is kept, so a new document is merged in and a removed one takes away only what it brought; a relation to an entity that was not found is dropped with a warning | `entityTypes` and `relationTypes` (each a `name`, a `description` and `examples`; people, organisations, places, events, products and concepts, and any relation, when not set), `similarity` (0.92), `batch` (10 chunks a call), `prompt` |
| **Timeline** | Dated events with dates normalised to ISO ranges with their precision (day, month, year; ranges and decades; numeric dates read day first), descriptions and sources, in chronological order across mixed date formats; the same event on the same day found twice is one; an event whose date is relative ("last year") or unreadable is left out with a warning | `batch` (20), `prompt` |
| **Wiki** | Interlinked pages for a dataset: each document's topics and claims are kept as its contribution; a **blueprint** (the page hierarchy) keeps its pages and places new topics; only the pages whose claims changed are written again, from their claims, with citations to source chunks and links to other pages (a link to no page is written as plain text); a page a person edited is kept until a regeneration; a page left with no claims is removed | `maxDepth` (3), `batch` (10), `prompt` (the page), `contributionPrompt` |
| **Skills** | A navigable directory of the dataset with a summary at every level, for an agent to descend from summaries to the source documents: each document summarised once, documents grouped by meaning (with the dataset's embedding model; in order without one) up to a single root; each leaf names its document and its page index | `threshold` (0.6), `ratio` (0.3), `maxDepth` (3), `maxTokens` (120), `passages` (8) |

The graph compiler also detects **communities**: groups of closely related entities, in a hierarchy of levels, each with a report the model writes (a title, a summary, a rating and findings), stored as searchable records of kind `community`. The `graph` strategy's global mode reads them; `GET /rag/v1/datasets/{id}/graph/communities` and `…/community` list and read them, only those resting on documents the caller may read. A graph is built in the vocabulary of an **ontology** (`builtin/general` unless the compilation template names another): the extraction is told its entity and relation types, and the compiler keeps only relations the ontology allows.

The prompts are skills, and the extractions the compilers use are extraction templates (`builtin/claims`, `builtin/entities-and-relations`, `builtin/timeline-events`), so each can be replaced by a template of your own.

### Setting it up

Name a compilation template in the dataset's ingestion template:

```yaml
template: prism.rag/1.0
kind: ingestion
name: contracts-with-graph
extends: builtin/general@1
stages:
  compile: builtin/graph@1
```

| Built-in compilation template | Compilers |
|---|---|
| `builtin/standard` | A summary tree of each document with its claims, and its dated events as a timeline |
| `builtin/graph` | The dataset's knowledge graph under an ontology, with communities |
| `builtin/wiki` | Interlinked wiki pages for the dataset |

A compilation template of your own lists its `compilers`, each `{ compiler, scope, … }` with the settings its compiler's schema allows (`GET /rag/v1/catalog/compilers` gives them), `model`, and `quietPeriodSeconds`. The profiles `graph` and `wiki` set this up in one call ([Templates and skills](templates-and-skills.md#compilation-retrieval-ontology-and-profile-templates)).

The platform's compilation template groups (`/rag/v1/compilation-template-groups`) still answer until the one baseline of C7.1 converts each group into a tenant compilation template and removes them; use compilation templates.

### When it runs

| Scope | When | What |
|---|---|---|
| **Document** | Inside the document's ingestion run (the `compile` stage) | Per-document artifacts (tree, page index, mind map, document graph, timeline, claims) and, where configured, extra searchable records |
| **Dataset** | In the background, after documents change | Dataset-level artifacts (the merged graph, wiki, skills) |

Dataset-level work never delays a document: a document shows **Succeeded** while dataset compilation is still **Running**. The `compile` stage queues the dataset-level compilers of its template, and the scheduler, on hosts with the `compilation` role, waits for a quiet period of **60 seconds** after the last change, so bursts of uploads are compiled together in one run. At most **2** compile runs run per worker and **1** per tenant by default. A run that fails gives its changes back, and they are tried again after **30 seconds**, then twice as long after each further failure. Deleting a document removes its artifacts at once and queues its removal from dataset-level artifacts; re-parsing it compiles it again. The settings are under `Prism:Rag:Compilation:Scheduler` (`QuietPeriod`, `PollInterval`, `Lease`, `Backoff`, `PerWorker`, `PerWorkspace`).

A language model's answer to the same content, compiler and model is kept in the tenant's compilation cache and not asked for twice.

### Browsing and editing artifacts

Artifacts are listed, read, searched, edited and deleted through `/rag/v1/datasets/{id}/artifacts`; Prism AI Studio shows them as trees, graphs, timelines and a wiki reader:

- **Edit** wiki pages and summaries. A manual edit is flagged and kept until that page is regenerated; an unrelated document's ingestion does not overwrite it.
- **Regenerate** one document's artifacts, one type's, or all of a dataset's: `POST /rag/v1/datasets/{id}/artifacts:regenerate` with an optional `kind` and `document`, which queues the compilation with the template and model of the type's last run; the replacement is atomic, and manual edits are replaced.
- **Compilation status** per dataset: `GET /rag/v1/datasets/{id}/compilation/status` gives each type's state (`idle`, `pending`, `running` or `failed`), its backlog, its last success and its last error.

### How artifacts help answers

- Tree summaries, wiki pages and claims are searchable records of their own kind, so a question answered only by a summary can retrieve that summary. They can be excluded per request.
- Trees, document structure and claims back the navigation tools `navigate_tree` and `navigate_structure` ([Tools and the MCP server](tools-and-mcp.md)), and the graph backs the `graph` strategy and the tool `graph_neighbours` ([Retrieval strategies](retrieval-strategies.md#graph)).
- **Graph expansion** (`expandGraph`): entities matched in a question bring in their neighbours' source chunks as extra results, capped at 25 % of Top N and marked `via: graph`.
- **Structure-aware expansion** (`expandStructure`, `structureBudget`): when a document has a compiled page index, a hit is widened to its enclosing section within a token budget.
- `navigate_tree` finds the documents whose compiled outline matches a question, and `navigate_structure` gives a document's outline with page ranges and its matching claims, each with its quote and a `ref` to cite.

## Reference

### Routes

| Route | Purpose |
|---|---|
| `/rag/v1/templates/compilation/…` | Compilation templates ([Templates and skills](templates-and-skills.md)) |
| `GET /rag/v1/datasets/{id}/graph/entities`, `…/neighbours`, `…/communities`, `…/community` | The graph and its communities, as the caller may see them |
| `GET /rag/v1/datasets/{id}/compilation/status` | Compilation status |
| `POST /rag/v1/datasets/{id}/artifacts:regenerate` | Regenerate |
| `GET /rag/v1/datasets/{id}/artifacts` (`kind`, `document`, paged), `GET`, `PUT` (a person's edit, flagged manual), `DELETE /rag/v1/datasets/{id}/artifacts/{artifactId}`; `GET …/artifacts/graph`, `…/navigation`, `…/navigation/{nodeId}/children`, `…/skills`, `…/documents/{docId}/structure`, `…/documents/{docId}/claims` | Browsing and editing |

## Related

- [Templates and skills](templates-and-skills.md) · [Parsing and chunking](parsing-and-chunking.md) · [Datasets and documents](datasets-and-documents.md) · [Retrieval and search](retrieval-and-search.md) · [Retrieval strategies](retrieval-strategies.md) · [Ingestion pipeline](../architecture/ingestion-pipeline.md)
- Design: [compiled knowledge and memory](../../../design/design/06-compiled-knowledge-and-memory.md); low-level design [L07, compilation, the graph and memory](../../../design/low-level-design/L07-compilation-graph-and-memory.md)
