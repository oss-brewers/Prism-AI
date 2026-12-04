# Retrieval and search

**Level:** Beginner → Advanced · **Status:** Built — hybrid retrieval, ranking, reciprocal rank fusion, dataset priority, the retrieval API and the retrieval-test page (WP-4.1 to WP-4.4, release R1); rerank, metadata filters, cross-language, keyword analysis, multi-turn rewriting and parent expansion (WP-5.10, R2), in the API, the retrieval-test page and the assistant settings. Designed — web search as a tool with WP-6.8 (R3); agentic retrieval, structure and graph expansion, regex search, SQL question answering, saved tests, evaluation sets and search apps with Phase 7 (R4).

## In short

**Retrieval** is how Prism-RAG finds the passages that answer a question. It looks for them in two ways at once: by the **words** they contain, and by their **meaning**. It combines both scores, keeps the best passages, and hands them to a chat model that writes an answer and cites them. You can tune how it does this, try queries on a test page and see every score, and build search pages for people who just want to find documents.

## Key ideas

| Idea | What it means |
|---|---|
| **RAG** | Retrieval-augmented generation: find relevant passages first, then let a model answer from them, so answers are grounded in your documents and can cite them. |
| **Keyword (full-text) search** | Finds chunks that contain the query's words, giving more weight to rare, telling words than to common ones. Good for names, codes and exact terms. |
| **Vector (semantic) search** | Turns the query into a vector with the dataset's embedding model and finds chunks whose vectors are close, so "car" finds "automobile". Good for paraphrases. |
| **Hybrid retrieval** | Both at once, combined into one score. |
| **Similarity** | A score from 0 to 1 of how well a chunk matches; there is a keyword similarity, a vector similarity, and the final **relevance** that combines them. |
| **Rerank** | A second, more careful scoring of the best candidates by a rerank model. |
| **Top N** | How many passages are returned or handed to the model. |
| **Citation** | A link from a sentence of the answer to the chunk that supports it. |
| **Agentic retrieval** | A retrieval agent that searches and reads in several steps before answering, for questions one search cannot answer. |

## How a question is answered

```mermaid
flowchart LR
    Q[Question] --> S[Scope<br/>datasets you can read]
    S --> RW[Rewrite and expand<br/>optional]
    RW --> F[Metadata filter<br/>optional]
    F --> A[Analyse query<br/>terms and weights]
    A --> R[Recall<br/>keyword + vector]
    R --> K[Rank<br/>hybrid or rerank]
    K --> T[Threshold, Top N]
    T --> E[Expand<br/>parents, sections]
    E --> O[Results with scores<br/>and highlights]
```

1. **Scope.** Only datasets you can read are searched, and they must share one embedding model; a mixed selection is refused with a clear message (FR-IDX-007). Disabled documents and chunks are left out.
2. **Rewrite and expand** (optional, R2): rewrite a follow-up like "and the second one?" into a self-contained question, add model-extracted key terms, translate into other languages.
3. **Filter** by metadata (optional, R2).
4. **Analyse** the query: normalise it, split it into terms, weight each term, add synonyms and phrases.
5. **Recall** candidates from the keyword index and the vector index. If nothing at all is found, a relaxed second pass runs with lower floors (FR-RET-008).
6. **Rank** each candidate: `relevance = keyword weight × keyword similarity + (1 − keyword weight) × vector similarity + features`. With a rerank model, its score replaces vector similarity.
7. **Threshold and Top N**: drop results below the similarity threshold, sort, return the Top N.
8. **Expand**: replace child chunks by their parents, and optionally widen to sections or follow a knowledge graph.

The same pipeline serves chat, agent nodes, tools, the MCP server, the external retrieval API and the test page.

## The knobs

| Setting | Default | Range | What it does | Release |
|---|---|---|---|---|
| **Keyword similarity weight** (`keywordWeight`) | 0.7 | 0–1 | Share of keyword similarity in relevance; vector weight is 1 − this. 1.0 ranks purely by keywords (FR-RET-002) | R1 |
| **Similarity threshold** (`similarityThreshold`) | 0.2 | 0–1 | Results below it are discarded. Raising it never adds results (FR-RET-003) | R1 |
| **Rerank candidates** (`rerankCandidates`) | 64 | 1–1,024 | How many candidates are scored in ranking (FR-RET-004) | R1 |
| **Top N** (`topN`) | 8 | 1 – rerank candidates | How many results are returned or given to the model | R1 |
| **Fusion** (`fusion`) | `weighted-sum` | `weighted-sum`, `rrf`, plugin ids | How the two candidate lists are merged (FR-RET-006) | R1 |
| **Rerank model** (`rerankModel`) | none | an enabled rerank model | Its score replaces vector similarity (FR-RET-005) | R2 |
| **Metadata filter** (`metadataFilter`) | none | manual, automatic, semi-automatic | See [Metadata filters](#metadata-filters) (FR-RET-010) | R2 |
| **Multi-turn optimisation** (`multiTurn`) | off | — | Rewrites the latest question using the conversation (FR-CHAT-006) | R2 |
| **Keyword analysis** (`keywordAnalysis`) | off | — | A model extracts up to 8 key terms to strengthen the keyword query (FR-RET-013) | R2 |
| **Cross-language** (`crossLanguages`) | none | list of languages | The query is translated and every variant searched (FR-RET-012) | R2 |
| **Parent expansion** (`expandParents`) | on | — | Child hits are replaced by their parent, de-duplicated (FR-RET-014) | R2 |
| **Structure expansion** (`expandStructure`, `structureBudget`) | off, 1,024 tokens | 64–8,192 tokens | A hit in a document with a compiled page index is widened to its enclosing section, nearest neighbours first, never beyond the budget; the result says `via: structure` (FR-RET-015) | R4 |
| **Graph expansion** (`expandGraph`) | off | — | The entities of the compiled graph the question names bring in their neighbours' source chunks, at most a quarter of Top N, each marked `via: graph` | R4 |
| **Kinds** (`kinds`) | `chunk`, `child`, `table`, `figure`, `summary`, `wiki`, `claim` | subset | Which kinds of record are searched | R1 (R4 for compiled kinds) |
| **Highlight** (`highlight`) | on | — | Marks the matched words in results | R1 |
| **Documents** | all | list of document ids | Restrict retrieval to given documents (FR-RET-011) | R1 |
| **Dataset retrieval priority** | 0 | 0–100, per dataset | Added to relevance, so a preferred dataset wins ties (FR-DS-005) | R1 |

### Choosing values

- **Too many irrelevant passages?** Raise the similarity threshold, lower Top N, or add a rerank model.
- **Missing exact codes, names or error numbers?** Raise the keyword weight.
- **Missing paraphrased content?** Lower the keyword weight, or turn on auto-questions in [enrichment](enrichment-and-knowledge-compilation.md).
- **Follow-up questions fail in chat?** Turn on multi-turn optimisation.
- **Documents in several languages?** Use cross-language retrieval.
- **Long documents where the matching sentence lacks context?** Use [parent-child chunks](parsing-and-chunking.md#parent-child-chunks).

Measure the effect of each change on the [retrieval test page](#testing-retrieval) rather than guessing.

## Languages and keyword matching

The keyword leg matches the *terms* of the question against the terms of each chunk. A dataset's `language` (an ISO code such as `en`, `de` or `zh`) chooses how text becomes terms: words are folded (case and accents), stop words dropped and words stemmed for the languages the search store knows. Each chunk records the language it was analysed in, so a query is analysed the same way.

**Chinese, Japanese and Korean** have no spaces between words, so terms must be found another way (FR-IDX-006). *Available — WP-5.14 (R2):* the plugin `analysis.cjk` serves `zh`, `ja` and `ko`:

| Language | Terms |
|---|---|
| Chinese (`zh`, `zh-TW`, …) | Words of a dictionary of about 350,000 entries, chosen by the most probable segmentation; traditional characters are folded to simplified ones first, so `門鎖` and `门锁` match. Fine-grained analysis (the query side's keyword analysis) adds the shorter words inside each long one |
| Japanese, Korean | Overlapping pairs of characters (`東京都` → `東京`, `京都`), so a query matches any text that contains it |
| Mixed text | Latin words, digits and codes in the same text are folded and kept as words (`远山 App 2.3`) |

A Compose profile enables it ([Deployment profiles](../operate/deployment-profiles.md)); a dataset in Chinese is created with `"language": "zh"`. The PostgreSQL search store, which has no Chinese analysis of its own, indexes the terms the analyser made; Qdrant's keyword vectors are made from them too. Words the dictionary does not know (new product names, for example) are cut into shorter known words or single characters, which still match the same words in a question but rank lower; adding auto-keywords in [enrichment](enrichment-and-knowledge-compilation.md) helps there.

## Metadata filters

*Built — WP-5.10 (R2).*

| Mode | How it works |
|---|---|
| **Manual** | You give conditions `{ key, operator, value }` combined with AND or OR, checked against the dataset's metadata fields |
| **Automatic** | A model reads the question and the available fields (with their types and sample or allowed values) and derives conditions; invalid or empty output means no filter |
| **Semi-automatic** | Automatic, restricted to the fields you choose |

Operators: equals, not equals, contains, not contains, starts with, ends with, in, not in, greater than, greater than or equal, less than, less than or equal, is empty, is not empty. Comparison follows the field's type (text, number, date, boolean, list). Example: a manual filter `year ≥ 2024` excludes older documents, and an automatic filter extracts the same condition from "reports since 2024".

The fields are those the dataset's [metadata enrichment](enrichment-and-knowledge-compilation.md) generates, with their types, and the built-in fields it fills (`update_time` is a date). On the retrieval-test page and in an assistant's settings, write one condition a line as *key operator value*: `year ≥ 2024`, `department in ["Finance","Legal"]`, `topics is not empty`. A value that reads as JSON (a number, `true`, a list in brackets) is taken as one; anything else is text. A manual condition on a field the datasets do not have is refused; a model's condition on one means no filter, and the trace says why. When the search store cannot filter by metadata in its query, the filter is applied to the candidates instead, with the same results.

## Testing retrieval

*Built — WP-4.4 (R1), with the settings of WP-5.10 (R2); saved tests, comparison and evaluation sets WP-7.11 (R4).*

Each dataset has a **Retrieval testing** page (FR-RET-020): type a query, adjust every setting, and see the ranked chunks with their three scores, highlights, document and page. A trace panel shows what each step did: the rewritten query, the filters, the analysed terms, the candidate counts per leg and the timing per step. Changing a setting re-runs the query. From the terminal: `prismrag retrieve`, with every setting as an option.

Below the results:

- **Saved queries** (FR-RET-021): a test query is saved with the page's settings (`POST /datasets/{id}/saved-queries`) and loaded again. `POST /retrieval/comparison` retrieves one question with two settings and gives each chunk's rank with each and the places it moved.
- **Evaluation sets** (FR-RET-022): a set holds up to 200 questions, each with the documents or passages retrieval should find (on the page, one a line: the question, a bar, the passage). A run, with the page's settings and a depth *k* (10 unless given), retrieves every question and computes recall@k, MRR and nDCG@k; a result matches a case by document id, or by holding at least half of an expected passage's words. Each run is kept as the set's history, with each case's rank and results; unchanged data and settings measure the same. Two runs are compared case by case, with the places each case's first relevant result rose. Journey J2 uses five saved questions to raise recall@10 from 0.6 to 0.9.

Whoever reads the dataset reads its sets, runs and saved queries; running or changing them is editing it, as a run is kept.

## What a result contains

Per chunk (FR-RET-016): chunk id, kind, text, highlighted text, document id and name, dataset id, pages and positions, image reference, heading path, metadata, source URL, and the scores `relevance`, `keywordSimilarity`, `semanticSimilarity` and `featureBoost`. The response also carries per-document aggregates (document, hit count, best score) and, on request, the full trace. Paging over results is stable within the candidate window: page 2 never repeats page 1 (FR-RET-017).

## Citations

*Designed — WP-4.5 (R1).* When a chat assistant answers, the passages it was given are numbered; the model is told to cite them with markers, and Prism-RAG then:

1. **Validates** every marker: one pointing at a passage that was not supplied is dropped.
2. **Attributes** factual sentences left without a citation by similarity to the supplied passages, when above a confidence floor.
3. Allows at most **4 citations per sentence**.

The answer text is stored without markers, with citations as a separate structure of sentence spans and sources (chunk, document, page, positions, score, source URL). Hovering a citation shows the passage; clicking opens the source at the right page. See [Chat assistants](chat-assistants.md#citations) for the settings and the exact procedure.

## Structured and web retrieval

| Feature | Behaviour as designed | Arrives with |
|---|---|---|
| **SQL question answering** (FR-RET-040) | For Table-template datasets, the question is translated into one read-only `SELECT` over the dataset's rows, validated, run with a 5-second timeout and a 200-row cap, and answered as a table with row citations; any failure falls back to hybrid retrieval | Built — WP-7.10 (R4), in chat; see below |
| **Web search augmentation** (FR-RET-041) | Results from a configurable web-search plugin (at least two providers, one needing no key) become sources of kind `web`, numbered after corpus sources and cited separately | WP-6.8 (tool, R3), WP-7.11 (in chat, R4) |
| **Regular-expression search** (FR-RET-018) | A pattern over chunk text within a scope, in document and reading order, capped (default 30 hits) | WP-7.1 (R4) |

### SQL question answering

*Built — WP-7.10 (R4), for chat assistants.*

When an assistant's datasets include Table-template ones, a question is first tried as a query over their rows:

1. **Describe.** The rows of the documents' active versions are a relation called `rows`, with a column for each field typed by its values (`numeric`, `boolean`, `timestamptz`, or `text`) and two more, `_document` and `_row`, that say where a row comes from. The query model (the assistant's `queryModel`, or the workspace's default chat model) is shown each dataset's columns with up to three sample values, and the question.
2. **Translate.** It answers with the dataset, one `SELECT`, and, when the result does not keep `_document` and `_row` (a count or a sum), an *evidence* statement that selects the rows the result is computed from.
3. **Check.** The statement must be one `SELECT` that reads only `rows` (or a subquery of it): no comment, dollar quoting or escape string, no second statement, no data-modifying or locking clause, no function of the system's (such as `pg_…`, `current_setting`, `set_config`, `dblink`, `nextval`) and no schema-qualified name. A row limit is put around it.
4. **Run.** In a read-only transaction that stops after 5 seconds, at most 200 rows, under the workspace's row-level security.
5. **Answer.** The model is given the result as a table and the rows it was read from (at most 20) as numbered sources, so its answer cites rows of the documents. The `retrieval.completed` event carries the result as `table` (`statement`, `columns`, `rows`).
6. **Fall back.** A translation the model does not give, a statement the check refuses, or a run that fails or times out falls back to hybrid retrieval; `retrieval.completed` then carries the reason as `note`.

## Agentic retrieval

*Available — WP-7.1 and WP-7.2, and the navigation tools of WP-7.7 (`navigate_tree`, `navigate_structure`, offered when the assistant's datasets have compiled artifacts); web search in chat arrives with WP-7.11.*

For questions that need investigation — "How did the warranty terms change between the 2023 and 2025 contracts?" — choose **Agentic** mode in chat (FR-CHAT-011). A retrieval agent plans, searches, reads and only then answers (FR-RET-050). Progress lines appear as it works ("searching", "reading the 2023 contract"), without internal identifiers (FR-RET-053). Every corpus- or web-backed statement is cited; when evidence is missing, the answer says so and reports what was searched (FR-RET-054).

**Effort levels** bound the work (FR-RET-051):

| Level | Model iterations | Tool calls | Input tokens | Wall time |
|---|---|---|---|---|
| Low | 4 | 6 | 40 k | 45 s |
| Medium | 8 | 16 | 120 k | 2 min |
| High | 16 | 40 | 400 k | 6 min |
| Ultra | 32 | 100 | 1.2 M | 15 min |

Reaching a limit makes the agent answer from what it has rather than fail: its last call goes without tools and with the instruction to answer now. An assistant has a default effort level (its settings, **Agentic mode**), and a question may name another.

The agent's instructions are editable per assistant and can be reset to the shipped template (FR-RET-052): in the assistant's settings, or through `GET`, `PUT` and `DELETE /api/v1/assistants/{id}/agentic-template`. An assistant may also name its own model for the agentic mode (`agentic.model`); its chat model is used otherwise.

The answer arrives once the investigation is over, after the progress lines; text the model writes between its searches is not part of it. Its citations are the markers it wrote, checked against the passages its tools returned: a marker of anything else is dropped. The agentic mode needs an assistant with datasets.

Its tools: pattern search over chunks, keyword-only search, semantic-only search, metadata search, deep read of chunks with their neighbours, navigation over compiled trees and document structure with claims, optional web search, a planning scratchpad, a to-do list, and a sandboxed script tool with no corpus or network access.

## Search apps

*Built — WP-7.9 (in review, release R4).*

A **search app** is a search page over chosen datasets for people who want documents rather than a chat (FR-SRCH-001…004). From **Search apps** in the navigation, or `/api/v1/search-apps`:

- **Configure**: datasets (1 to 32), and every retrieval setting: metadata filter, similarity threshold, keyword weight, rerank candidates and rerank model, results per page (`topN`) and the rest; a sharing scope (private or workspace, as for memories and datasets).
- **Results** are grouped by document, the document of the best result first, each result with its matches highlighted; a filter of the documents (every document that matched, with its number of matches), a preview of a result with its pages and a link to the document's chunks, and pages of results.
- Optional generated features, each switched separately, with the app's chat model (required when any is on) and temperature (0.2 by default): an **AI summary** of the top eight results, streamed as it is written and cited through the same pipeline as chat answers (a marker that names no result given is dropped); **related searches**, five at most, none the query itself; and a **mind map** of the query and the headings of the results, three levels deep at most. They are written for the first page only, one after another; a feature that fails is reported (`section.failed`) and the next goes on. A search may ask for fewer features than the app has, never more.
- **Public**: an app opened to the public gets embed tokens (`POST /search-apps/{id}/embed-tokens`), which open `/public/search-apps/{id}?token=…` and `POST /api/v1/public/search-apps/{id}/search`, from the token's origins only, for that one app.

A search answers with server-sent events, one section after another: `results` (the page's documents with their results, every matching document for the filter, the total and the page), `summary.delta` and `summary.completed` (the text with `[n]` markers, its cited spans and its sources), `related`, `mindmap`, `section.failed` and `done`. A request that is out of range (no query, a page before the first, more than 50 results to a page, a feature the app does not have) is answered `400 search_app.invalid` before the stream begins. Members read and search the apps they can see; editors and above create them; a key needs `chat:use`.

## Reference

### Designed API

| Route | Purpose | Work package |
|---|---|---|
| `POST /retrieval` | Retrieve: question, dataset ids, document ids, settings, `includeTrace`; key scope `datasets:read` | WP-4.4 |
| `/search-apps` (CRUD), `POST /search-apps/{id}/search` (SSE sections), `/search-apps/{id}/publishing`, `…/embed-tokens`; `/public/search-apps/{id}`, `…/search` | Search apps | WP-7.9 (built) |
| `/datasets/{id}/evaluation-sets` | Evaluation sets, runs, results | WP-7.11 |

Designed request (shape from design 06 §1.1; the exact schema arrives with the API description):

```json
{
  "question": "What is the warranty period?",
  "datasetIds": ["…"],
  "settings": { "similarityThreshold": 0.2, "keywordWeight": 0.7, "rerankCandidates": 64, "topN": 8, "fusion": "weighted-sum" },
  "includeTrace": true
}
```

### Formulas

**Keyword similarity** of a chunk *c* for a query *q* with weighted terms `T_q`, where the chunk's tokens count text ×1, title ×2, keywords ×5 and questions ×6:

```
keywordSim(q, c) = Σ_{t ∈ T_q ∩ T_c} w_q(t) / Σ_{t ∈ T_q} w_q(t)
```

**Term weight**: `w(t) = (0.3 × idf_general(t) + 0.7 × idf_corpus(t)) × typeFactor(t)`, normalised to sum to 1; `typeFactor` is 2.0 for numbers and identifiers, 1.5 for capitalised or quoted terms, 0.1 for stop words, 1.0 otherwise. The 32 highest-weighted terms are kept; up to 3 synonyms per term are added at 0.2 × its weight; adjacent terms add proximity phrases; quoted text is an exact phrase.

**Field boosts** in the keyword query: `keywords` 30 (exact) and 20 (analysed), `questions` 20, `title` 2, `text` 2, fine-grained `text` 1; minimum-should-match 30 %.

**Semantic similarity**: cosine of the query and chunk vectors; with a reranker, the rerank score normalised to 0–1 over the candidate set.

**Features**: `features(c) = 10 × tagScore(q, c) + priority(dataset(c))`, with `tagScore` the cosine of the query's inferred tag weights and the chunk's tag features (0 without a tag set).

**Relevance**: `keywordWeight × keywordSim + (1 − keywordWeight) × semanticSim + features(c)`.

**Fusion** (candidate selection only): `weighted-sum` min-max normalises each leg and combines them with the keyword weight; `rrf` is `Σ 1 / (k + rank)` with `k = 60`.

**Recall**: keyword top 1,024 and vector k = 1,024 with a minimum similarity of 0.1; the relaxed pass uses minimum-should-match 10 % and minimum similarity 0.17.

**Ordering**: relevance descending; ties by dataset priority, then document and position.

**Graph expansion** adds at most 25 % of Top N. Query rewriting and expansion results are cached for 10 minutes; multi-turn rewriting looks at the last 6 turns.

### Designed metrics

`prismrag.retrieval.duration` (by step), `prismrag.retrieval.candidates`, `prismrag.retrieval.results`, `prismrag.retrieval.empty`.

## Related

- [Chat assistants](chat-assistants.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) · [Parsing and chunking](parsing-and-chunking.md) · [Retrieval pipeline](../architecture/retrieval-pipeline.md) · [APIs, SDKs and the CLI](apis-sdks-and-cli.md)
- Requirements: [FR-RET](../../../product/02-functional-requirements.md#12-retrieval-fr-ret), [FR-SRCH](../../../product/02-functional-requirements.md#14-search-apps-fr-srch), [FR-IDX](../../../product/02-functional-requirements.md#9-indexing-fr-idx)
- Design: [retrieval and RAG](../../../design/06-retrieval-and-rag.md)
- Work packages: WP-4.1 to 4.5 in [Phase 4](../../../implementation/05-phase-4-retrieval-and-chat.md); WP-5.10 in [Phase 5](../../../implementation/06-phase-5-document-intelligence.md); WP-7.1, 7.2, 7.9 to 7.11 in [Phase 7](../../../implementation/08-phase-7-knowledge-depth.md)
