# Enrichment and knowledge compilation

**Level:** Intermediate → Advanced · **Status:** Built — keyword, question, summary and metadata enrichment and the embedded-field choice (WP-5.9, release R2), through the API; the Extractor tab arrives with WP-5.12. Built — the framework of knowledge compilation (template groups, the Compiler stage, the dataset scheduler and the status) through the API (WP-7.3), the tree, page index and mind map compilers (WP-7.4), the graph and timeline compilers (WP-7.5), the wiki and skills compilers (WP-7.6), and the artifact pages, the compilation templates page, the navigation tools and the expansions of retrieval (WP-7.7). Built — auto-tags (WP-7.10, R4), through the API.

## In short

After a document is cut into chunks, Prism-RAG can ask a language model to **add to each chunk** things that make it easier to find: keywords, the questions it answers, a short summary that situates it in its document, tags, and document metadata. This is **enrichment**. It can also go further and **compile** a whole dataset into structured knowledge: a tree of summaries, a map of the people and things it mentions and how they relate, a timeline, a mind map, or a small wiki. Compiled knowledge is browsable and is used to answer questions that no single passage answers.

Both are optional, cost model calls, and are switched on per dataset.

## Key ideas

| Idea | What it means |
|---|---|
| **Enrichment** | Optional model-driven steps after chunking, in the pipeline's **Transformer** stage. Each one is switched on separately and uses a chat model you choose. |
| **Keywords, questions** | Extra text stored on a chunk and searched with it. A question like "How do I reset my password?" helps a chunk that never uses those words. |
| **Contextual summary** | A short summary of where a chunk sits in its document, so a chunk that says "it" or "this clause" can still be found. |
| **Tag set** | A dataset whose tagged chunks serve as examples for tagging other datasets. |
| **Knowledge compilation** | A language model builds structured **artifacts** from chunks, per document and per dataset. |
| **Artifact** | One compiled structure: a tree, page index, mind map, graph, timeline, wiki page or skills directory. Artifacts keep references to their source chunks. |
| **Template, template group** | A compilation template defines one artifact type and its rules; a template group bundles templates and is what a pipeline's **Compiler** stage references, with the model to use. |
| **Claim** | An atomic statement extracted with a verbatim quote and its source chunk. |

## Enrichment

*Built — WP-5.9 (R2), set in a dataset's `enrichment` settings; auto-tags WP-7.10 (R4).*

### The enrichers

| Enricher | What it adds | Setting | Requirement |
|---|---|---|---|
| **Auto-keywords** | Up to *N* keywords or phrases per chunk, in the chunk's language | *N*: 0–30, default 0 (off); editable prompt | FR-ENR-001 |
| **Auto-questions** | Up to *N* questions each chunk answers; stored and searchable | *N*: 0–10, default 0 (off); editable prompt | FR-ENR-002 |
| **Contextual summary** | A concise, source-faithful summary situating the chunk in its document | On or off; editable prompt | FR-ENR-004 |
| **Metadata extraction** | Fills the dataset's generated metadata fields for each document, respecting their type and allowed values | Fields configured in the dataset | FR-ENR-005 |
| **Auto-tags** | Up to *N* tags per chunk from a referenced tag set | `autoTags`: the tag-set dataset and *N* (1–10, default 3); editable fallback prompt (`prompts.tags`) | FR-ENR-003 (R4) |

### Turning enrichment on

In the dataset's configuration, the **Extractor** tab will hold the switches, counts, prompts and the metadata settings (WP-5.12). Until then they are the dataset's `enrichment` settings in the API: `keywords` and `questions` (the counts), `summary`, `metadataFields` and `builtInMetadata`, `prompts` (by enricher: `keywords`, `questions`, `summary`, `documentSummary`, `metadata`), `model` (the workspace's default chat model when not set) and `required`. Like every parsing change, it affects documents parsed afterwards; use **Apply to existing documents** to re-run them (journey J2 enables auto-questions and contextual summary and applies the change to all documents). The UI states the cost of each switch, such as "adds one model call per chunk".

### How it runs

- Chunks are processed in batches of 16 (or a token budget), with up to 4 batches at a time per run, within the model's rate limit.
- Keywords and questions take one structured-output call per batch. The summary first computes a document summary once (from its outline and opening chunks), then makes one call per chunk with it as shared context. Metadata takes one call per document over a sample of its chunks, with a JSON Schema built from the configured fields; the built-in fields `file_name` and `update_time` need no model.
- Every call is cached by content, prompt and model: re-running on unchanged chunks makes **no** model calls (FR-ENR-006). Cost is recorded in usage under the feature `ingestion.enrichment.<enricher>`, per document.
- A failed enrichment does not discard the chunk: it is indexed without that field and the run completes with a warning — unless the stage is marked **required** (FR-ENR-007).

### Metadata extraction

Configure generated fields per dataset (FR-DS-012): name, description, type and, optionally, allowed values. A field with allowed values never receives another value. Extracted metadata is used by [metadata filters](retrieval-and-search.md#metadata-filters), including the automatic filters a model derives from a question.

### Auto-tags

A tag set is a dataset designated as a tag source (see [Datasets and documents](datasets-and-documents.md#tag-sets)). For each chunk, the eight tagged chunks of the tag set nearest it (by the tag set's own embedding model) vote on its tags, each by its similarity; the *N* heaviest are kept, with their weights, which sum to 1, as the chunk's **tag features**. A chunk that no tagged example is near is tagged by the chat model, which is shown the tag set's tags (up to 200, the most used first) and may choose only among them, all of equal weight; a word that is not a tag of the set is dropped. The tags join those a person gave the chunk. Assigned tags are always members of the tag set.

At query time the same vote tags the question, for each tag set the datasets searched name, and ranking adds the similarity of the question's tags and the chunk's tag features to its relevance (FR-RET-009; see [the formulas](retrieval-and-search.md#formulas)). A tag set that cannot be read weighs nothing, and the retrieval trace says so.

## What gets embedded

The **Indexer** tab of a dataset controls the vector each chunk gets.

| Setting | Default | Effect | Arrives with |
|---|---|---|---|
| **Embedded field** | Processed text | What is embedded: the chunk's indexed text, its generated questions, its contextual summary, or a combination (joined with newlines); a chunk without any of the chosen fields is embedded by its text, with a warning (FR-IDX-002) | WP-5.9 (R2) |
| **Filename embedding weight** | 0.1 (range 0–1) | The document title's vector is blended into each chunk's: `normalize((1 − w) · v_text + w · v_title)`. 0 gives a pure content vector (FR-IDX-003) | WP-3.12 (R1) |

Embedding requests are batched by token budget and retried on transient errors; over-long input is truncated to the model's limit and flagged (FR-IDX-004). Embeddings are cached by model and text, so unchanged chunks are never re-embedded.

## Knowledge compilation

*Built — the framework, through the API (WP-7.3); the tree, page index and mind map (WP-7.4), the graph and timeline (WP-7.5) and the wiki and skills (WP-7.6), in the plugin `compilation.builtin`; the artifact pages and the compilation templates page in the web client (WP-7.7). Release R4.*

### Artifact types

| Type | What it builds | Notable settings | Requirement |
|---|---|---|---|
| **Tree** | Chunks clustered by similarity (with the dataset's embedding model) and summarised recursively into a hierarchy until one root or the maximum depth; the root is a searchable `summary` record and the other nodes `tree_node` records; optional claim extraction, each claim with a verbatim quote and its chunk (a claim whose quote is not in its passage is dropped with a warning); optional re-chunking by the tree's leaves | `threshold` (0.75), `ratio` (0.3), `maxDepth` (4), `maxTokens` per summary (256), `claims`, `rechunk`, `prompt`, `claimPrompt` | FR-KC-010 |
| **Page index** | A hierarchical index following the document's own headings, with a summary per section made bottom-up from its passages and its sub-sections' summaries, its page range and its chunks | `maxDepth` (6), `maxTokens` (200), `prompt` | FR-KC-011 |
| **Mind map** | A central topic and its branches: the topics of each section's passages, merged by label and, with the dataset's embedding model, by meaning, under a single root the model names | `maxDepth` (3, the root included), `similarity` (0.9), `batch` (20 chunks a call), `prompt` | FR-KC-012 |
| **Graph** | Entities and relations extracted under an entity specification and a relation specification (types, descriptions, examples); mentions of one entity across chunks and documents resolved into one node, by name and type and, with the dataset's embedding model, by meaning; every entity and relation keeps its sources. A dataset-level compilation: each document's contribution is kept, so a new document is merged in and a removed one takes away only what it brought; a relation to an entity that was not found is dropped with a warning | `entityTypes` and `relationTypes` (each a `name`, a `description` and `examples`; people, organisations, places, events, products and concepts, and any relation, when not set), `similarity` (0.92), `batch` (10 chunks a call), `prompt` | FR-KC-013 |
| **Timeline** | Dated events with dates normalised to ISO ranges with their precision (day, month, year; ranges and decades; numeric dates read day first), descriptions and sources, in chronological order across mixed date formats; the same event on the same day found twice is one; an event whose date is relative ("last year") or unreadable is left out with a warning | `batch` (20), `prompt` | FR-KC-014 |
| **Wiki** | Interlinked pages for a dataset: each document's topics and claims are kept as its contribution; a **blueprint** (the page hierarchy) keeps its pages and places new topics; only the pages whose claims changed are written again, from their claims, with citations to source chunks and links to other pages (a link to no page is written as plain text); a page a person edited is kept until a regeneration; a page left with no claims is removed | `maxDepth` (3), `batch` (10), `prompt` (the page), `contributionPrompt` | FR-KC-015 |
| **Skills** | A navigable directory of the dataset with a summary at every level, for an agent to descend from summaries to the source documents: each document summarised once, documents grouped by meaning (with the dataset's embedding model; in order without one) up to a single root; each leaf names its document and its page index | `threshold` (0.6), `ratio` (0.3), `maxDepth` (3), `maxTokens` (120), `passages` (8) | FR-KC-016 |

Each type ships with default prompts and rules that can be edited (FR-KC-002). **Global rules** per template are free-text instructions applied to every extraction call, such as the language, the scope or "ignore appendices" (FR-KC-003).

### Setting it up

1. Create a **template group**: `POST /api/v1/compilation-template-groups` with a name and its templates, at most one of each artifact type, each with its global rules and the settings its compiler's schema allows. `GET /api/v1/compilation-templates/builtins` lists the types the installed compilers make, whether each works per document or per dataset, and the schema of its settings. A group is private unless shared with the workspace; `PUT` replaces it whole, so a scope left out makes it private again. The *Compilation templates* page (`/compilation-templates`, linked from a dataset's compiled knowledge) edits groups, their rules and per-type settings as forms.
2. Add a **Compiler** stage to a [custom ingestion pipeline](agents-and-workflows.md#ingestion-pipelines), after the chunker or the transformer and before the indexer, with the group's id as `templateGroup` and, optionally, a `chatModel`; pin the dataset to the published version.
3. Ingest documents.

```json
{ "id": "compile", "type": "compiler", "config": { "templateGroup": "0193…", "chatModel": "chat-model@main@provider" } }
```

A test run of the pipeline passes the Compiler stage by: its sample belongs to no dataset.

### When it runs

| Scope | When | What |
|---|---|---|
| **Document** | Inside the document's ingestion run (the Compiler stage) | Per-document artifacts (tree, page index, mind map, document graph, timeline, claims) and, where configured, extra searchable records |
| **Dataset** | In the background, after documents change | Dataset-level artifacts (the merged graph, wiki, skills) |

Dataset-level work never delays a document: a document shows **Succeeded** while dataset compilation is still **Running** (FR-KC-020). The Compiler stage queues the dataset-level types of its group, and the scheduler, on hosts with the `compilation` role, waits for a quiet period of **60 seconds** after the last change, so bursts of uploads are compiled together in one run. At most **2** compile runs run per worker and **1** per workspace by default (FR-KC-025). A run that fails gives its changes back, and they are tried again after **30 seconds**, then twice as long after each further failure. Deleting a document removes its artifacts at once and queues its removal from dataset-level artifacts; re-parsing it compiles it again (FR-KC-024). The settings are under `PrismRag:Compilation:Scheduler` (`QuietPeriod`, `PollInterval`, `Lease`, `Backoff`, `PerWorker`, `PerWorkspace`).

A language model's answer to the same content, compiler and model is kept in the workspace's compilation cache and not asked for twice.

### Browsing and editing artifacts

The dataset's **Compiled knowledge** page (`/datasets/{id}/artifacts` in the web client) has a tab per type: collapsible trees and page indexes, mind map and graph views, the timeline, a wiki reader and editor, and the skills browser. Artifacts can be listed, viewed, searched and deleted (FR-KC-022, FR-KC-023):

- **Edit** wiki pages and summaries. A manual edit is flagged and kept until that page is regenerated; an unrelated document's ingestion does not overwrite it.
- **Regenerate** one document's artifacts, one type's, or all of a dataset's: `POST /api/v1/datasets/{id}/artifacts:regenerate` with an optional `kind` and `document`, which queues the compilation with the group and model of the type's last run; the replacement is atomic, and manual edits are replaced.
- **Compilation status** per dataset: `GET /api/v1/datasets/{id}/compilation/status` gives each type's state (`idle`, `pending`, `running` or `failed`), its backlog, its last success and its last error (FR-KC-021).

### How artifacts help answers

- Tree summaries, wiki pages and claims are searchable records of their own kind, so a question answered only by a summary can retrieve that summary (FR-KC-030). They can be excluded per request.
- Trees, document structure and claims back the navigation tools of [agentic retrieval](retrieval-and-search.md#agentic-retrieval).
- **Graph expansion** (`expandGraph`): entities matched in a question bring in their neighbours' source chunks as extra results, capped at 25 % of Top N and marked `via: graph`.
- **Structure-aware expansion** (`expandStructure`, `structureBudget`): when a document has a compiled page index, a hit is widened to its enclosing section within a token budget (FR-RET-015).
- The agentic mode's `navigate_tree` finds the documents whose compiled outline matches a question, and `navigate_structure` gives a document's outline with page ranges and its matching claims, each with its quote and a `ref` to cite.

## Reference

### Routes

| Route | Purpose | Work package |
|---|---|---|
| `GET`, `POST /compilation-template-groups`; `GET`, `PUT`, `DELETE /compilation-template-groups/{groupId}`; `GET /compilation-templates/builtins` | Template groups; the built-in templates | WP-7.3, built |
| `GET /datasets/{id}/compilation/status` | Compilation status | WP-7.3, built |
| `POST /datasets/{id}/artifacts:regenerate` | Regenerate | WP-7.3, built |
| `GET /datasets/{id}/artifacts` (`kind`, `document`, paged), `GET`, `PUT` (a person's edit, flagged manual), `DELETE /datasets/{id}/artifacts/{artifactId}`; `GET …/artifacts/graph`, `…/navigation`, `…/navigation/{nodeId}/children`, `…/skills`, `…/documents/{docId}/structure`, `…/documents/{docId}/claims` | Browsing and editing | WP-7.7, built |

### Requirements by release

| Release | Requirements |
|---|---|
| R1 | FR-IDX-001, 003 (filename weight), 004, 005 |
| R2 | FR-ENR-001, 002, 004…007; FR-IDX-002; FR-DS-012 |
| R4 | FR-ENR-003; FR-DS-010; FR-KC-001…030 |

## Related

- [Parsing and chunking](parsing-and-chunking.md) · [Datasets and documents](datasets-and-documents.md) · [Retrieval and search](retrieval-and-search.md) · [Agents and workflows](agents-and-workflows.md) · [Ingestion pipeline](../architecture/ingestion-pipeline.md)
- Requirements: [FR-ENR](../../../product/02-functional-requirements.md#8-enrichment-fr-enr), [FR-IDX](../../../product/02-functional-requirements.md#9-indexing-fr-idx), [FR-KC](../../../product/02-functional-requirements.md#11-knowledge-compilation-fr-kc)
- Design: [enrichment](../../../design/05-ingestion-and-document-intelligence.md#9-enrichment), [embedding](../../../design/05-ingestion-and-document-intelligence.md#10-embedding), [knowledge compilation](../../../design/05-ingestion-and-document-intelligence.md#13-knowledge-compilation)
- Work packages: WP-5.9 in [Phase 5](../../../implementation/06-phase-5-document-intelligence.md); WP-7.3 to 7.7 and 7.10 in [Phase 7](../../../implementation/08-phase-7-knowledge-depth.md)
