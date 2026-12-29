# Retrieval and search

**Level:** Beginner → Advanced · **Status:** Built: the hybrid pipeline, ranking, fusion, dataset priority, rerank, metadata filters, cross-language search, keyword analysis, multi-turn rewriting, parent, structure and graph expansion, saved queries and evaluation sets; template-driven retrieval and the strategies since phase C5. Component tests that need PostgreSQL wait for Docker

## In short

**Retrieval** is how Prism-RAG finds the passages that answer a question. It looks for them in two ways at once: by the **words** they contain, and by their **meaning**. It combines both scores and returns the best passages, each with its document, pages, positions, scores and a handle to cite it by. `POST /rag/v1/retrieval` returns those passages; `POST /rag/v1/answers` hands them to a chat model that writes an answer and cites them ([Answers and citations](answers-and-citations.md)). Every setting can be tuned, every step traced, and the effect of a change measured on an evaluation set.

This page describes the pipeline and its settings, which is what the `hybrid` strategy is. The other strategies (`corrective`, `graph`, `agentic`, `sql`) use the same pipeline: see [Retrieval strategies](retrieval-strategies.md).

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
| **Strategy** | How the pipeline is used for one question: `hybrid` (this page), `corrective`, `graph`, `agentic` or `sql`. |
| **Retrieval template** | A versioned document that fixes the strategy, the datasets and the settings; a request that names it may only narrow it. |

## How a question is answered

![How a question is answered](images/how-question-answered.svg)

1. **Scope and access.** Only datasets the caller can read are searched, and they must share one embedding model; a mixed selection is refused with `retrieval.mixed_embedding_models`. Disabled documents and chunks are left out, and so is every document whose access list does not name the caller. This step, and the guard that reads only active index generations, run whatever the strategy.
2. **Rewrite and expand** (optional): rewrite a follow-up like "and the second one?" into a self-contained question, add model-extracted key terms, translate into other languages.
3. **Filter** by metadata (optional).
4. **Analyse** the query: normalise it, split it into terms, weight each term, add synonyms and phrases.
5. **Recall** candidates from the keyword index and the vector index. If nothing at all is found, a relaxed second pass runs with lower floors.
6. **Rank** each candidate: `relevance = keyword weight × keyword similarity + (1 − keyword weight) × vector similarity + features`. With a rerank model, its score replaces vector similarity.
7. **Threshold and Top N**: drop results below the similarity threshold, sort, return the Top N.
8. **Expand**: replace child chunks by their parents, and optionally widen to sections or follow a knowledge graph.

The same pipeline serves retrieval, answers, every strategy, the tools, the MCP server, the external retrieval route and evaluation runs.

## The knobs

| Setting | Default | Range | What it does |
|---|---|---|---|
| **Keyword similarity weight** (`keywordWeight`) | 0.7 | 0–1 | Share of keyword similarity in relevance; vector weight is 1 − this. 1.0 ranks purely by keywords |
| **Similarity threshold** (`similarityThreshold`) | 0.2 | 0–1 | Results below it are discarded. Raising it never adds results |
| **Rerank candidates** (`rerankCandidates`) | 64 | 1–1,024 | How many candidates are scored in ranking |
| **Top N** (`topN`) | 8 | 1 – rerank candidates | How many results are returned or given to the model |
| **Fusion** (`fusion`) | `weighted-sum` | `weighted-sum`, `rrf`, plugin ids | How the two candidate lists are merged |
| **Rerank model** (`rerankModel`) | none | a rerank model target | Its score replaces vector similarity |
| **Metadata filter** (`metadataFilter`) | none | manual, automatic, semi-automatic | See [Metadata filters](#metadata-filters) |
| **Multi-turn optimisation** (`multiTurn`) | off | — | Rewrites the latest question using the `history` the request sends |
| **Keyword analysis** (`keywordAnalysis`) | off | — | A model extracts up to 8 key terms to strengthen the keyword query |
| **Cross-language** (`crossLanguages`) | none | list of languages | The query is translated and every variant searched |
| **Parent expansion** (`expandParents`) | on | — | Child hits are replaced by their parent, de-duplicated |
| **Structure expansion** (`expandStructure`, `structureBudget`) | off, 1,024 tokens | 64–8,192 tokens | A hit in a document with a compiled page index is widened to its enclosing section, nearest neighbours first, never beyond the budget; the result says `via: structure` |
| **Graph expansion** (`expandGraph`) | off | — | The entities of the compiled graph the question names bring in their neighbours' source chunks, at most a quarter of Top N, each marked `via: graph` |
| **Kinds** (`kinds`) | `chunk`, `child`, `table`, `figure`, `summary`, `wiki`, `claim` | subset | Which kinds of record are searched |
| **Highlight** (`highlight`) | on | — | Marks the matched words in results |
| **Documents** | all | list of document ids | Restrict retrieval to given documents |
| **Dataset retrieval priority** | 0 | 0–100, per dataset | Added to relevance, so a preferred dataset wins ties |

### Choosing values

- **Too many irrelevant passages?** Raise the similarity threshold, lower Top N, or add a rerank model.
- **Missing exact codes, names or error numbers?** Raise the keyword weight.
- **Missing paraphrased content?** Lower the keyword weight, or turn on auto-questions in [enrichment](enrichment-and-knowledge-compilation.md).
- **Follow-up questions fail?** Send the turns before as `history` and turn on multi-turn optimisation.
- **Documents in several languages?** Use cross-language retrieval.
- **Long documents where the matching sentence lacks context?** Use [parent-child chunks](parsing-and-chunking.md#parent-child-chunks).

Measure the effect of each change with an [evaluation set](#evaluation) rather than guessing.

## Languages and keyword matching

The keyword leg matches the *terms* of the question against the terms of each chunk. A dataset's `language` (an ISO code such as `en`, `de` or `zh`) chooses how text becomes terms: words are folded (case and accents), stop words dropped and words stemmed for the languages the search store knows. Each chunk records the language it was analysed in, so a query is analysed the same way.

**Chinese, Japanese and Korean** have no spaces between words, so terms must be found another way. The plugin `analysis.cjk` serves `zh`, `ja` and `ko`:

| Language | Terms |
|---|---|
| Chinese (`zh`, `zh-TW`, …) | Words of a dictionary of about 350,000 entries, chosen by the most probable segmentation; traditional characters are folded to simplified ones first, so `門鎖` and `门锁` match. Fine-grained analysis (the query side's keyword analysis) adds the shorter words inside each long one |
| Japanese, Korean | Overlapping pairs of characters (`東京都` → `東京`, `京都`), so a query matches any text that contains it |
| Mixed text | Latin words, digits and codes in the same text are folded and kept as words (`远山 App 2.3`) |

A Compose profile enables it ([Deployment profiles](../operate/deployment-profiles.md)); a dataset in Chinese is created with `"language": "zh"`. The PostgreSQL search store, which has no Chinese analysis of its own, indexes the terms the analyser made; Qdrant's keyword vectors are made from them too. Words the dictionary does not know (new product names, for example) are cut into shorter known words or single characters, which still match the same words in a question but rank lower; adding auto-keywords in [enrichment](enrichment-and-knowledge-compilation.md) helps there.

## Metadata filters


| Mode | How it works |
|---|---|
| **Manual** | You give conditions `{ key, operator, value }` combined with AND or OR, checked against the dataset's metadata fields |
| **Automatic** | A model reads the question and the available fields (with their types and sample or allowed values) and derives conditions; invalid or empty output means no filter |
| **Semi-automatic** | Automatic, restricted to the fields you choose |

Operators: equals, not equals, contains, not contains, starts with, ends with, in, not in, greater than, greater than or equal, less than, less than or equal, is empty, is not empty. Comparison follows the field's type (text, number, date, boolean, list). Example: a manual filter `year ≥ 2024` excludes older documents, and an automatic filter extracts the same condition from "reports since 2024".

The fields are those the dataset's [metadata enrichment](enrichment-and-knowledge-compilation.md) generates, with their types, and the built-in fields it fills (`update_time` is a date). In a request, the filter is `settings.metadataFilter` with its mode, its conditions and their logic; the MCP tools take `metadataConditions` and `metadataLogic`. A manual condition on a field the datasets do not have is refused; a model's condition on one means no filter, and the trace says why. When the search store cannot filter by metadata in its query, the filter is applied to the candidates instead, with the same results.

## Testing and evaluation

`POST /rag/v1/retrieval` with `"includeTrace": true` answers what each step did: the rewritten query, the filters, the analysed terms, the candidate counts of each leg, the strategy's rounds and the time of each step. From a terminal, `prism-rag retrieve` searches with every setting as an option and shows the ranked chunks with their scores. A retrieval template is tried on a question before it is published with `POST /rag/v1/templates:test` ([Templates and skills](templates-and-skills.md#the-life-cycle)).

- **Saved queries**: a query is saved with its settings (`POST /rag/v1/datasets/{id}/saved-queries`) and loaded again. `POST /rag/v1/retrieval/comparison` retrieves one question with two settings and gives each chunk's rank with each and the places it moved.

### Evaluation

An **evaluation set** (`/rag/v1/datasets/{id}/evaluation-sets`) holds up to 200 questions, each with the documents or passages retrieval should find, and optionally the expected answer or statements. A run, with a template or a strategy and settings and a depth *k* (10 unless given), retrieves every question and computes recall@k, MRR and nDCG@k; a result matches a case by document id, or by holding at least half of an expected passage's words. With `answers: true` every case is also answered, and the run measures groundedness, citation precision and citation coverage, with a grader model (feature `evaluation.grade`) or a lexical grader. Each run keeps the strategy and template it used and its cost (tokens and time), so two strategies are compared on quality and cost together; `…/comparison` sets two runs side by side, case by case.

Whoever reads the dataset reads its sets, runs and saved queries; running or changing them is editing it, as a run is kept.

## What a result contains

Per chunk: chunk id, kind, text, highlighted text, document id and name, dataset id, pages and positions, image reference, heading path, metadata, source URL, and the scores `relevance`, `keywordSimilarity`, `semanticSimilarity` and `featureBoost`. The response also carries per-document aggregates (document, hit count, best score) and, on request, the full trace. Paging over results is stable within the candidate window: page 2 never repeats page 1.

## Citations

A passage carries `ref`, a signed handle valid for an hour. An answer cites its passages by number, as spans of its text ([Answers and citations](answers-and-citations.md)); a caller that writes its own answer attributes it with `POST /rag/v1/citations:attribute` and the handles.

## Beyond `hybrid`

| Need | Use |
|---|---|
| Grade what was found and search again when it is not enough; optionally search the web | The `corrective` strategy |
| Questions about entities and their relations, or about a whole corpus | The `graph` strategy, over a compiled graph and its communities |
| A question that needs a plan and several searches | The `agentic` strategy, in a host that supplies an agentic retriever |
| Questions over tables | The `sql` strategy, over a table dataset |
| Precise operations for an agent: grep, keyword-only or meaning-only search, reading chunks in order, metadata search, navigation, graph neighbours | The [toolset and the MCP server](tools-and-mcp.md) |

See [Retrieval strategies](retrieval-strategies.md).

## Reference

### API

| Route | Purpose |
|---|---|
| `POST /rag/v1/retrieval` | Retrieve: `question`, `datasets`, `documents`, `template` or `strategy` and `strategySettings`, `settings`, `history`, `offset`, `includeTrace`, `deadline`; key scope `datasets:read` |
| `/rag/v1/datasets/{id}/evaluation-sets`, `…/runs`, `…/comparison` | Evaluation sets, runs, comparisons |
| `/rag/v1/datasets/{id}/saved-queries`; `POST /rag/v1/retrieval/comparison` | Saved queries; comparing two settings |

```json
{
  "question": "What is the warranty period?",
  "datasets": ["0195…"],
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

### Telemetry

Each retrieval is a span `rag.retrieve`, with one `rag.pipeline` for each run of the pipeline and `rag.pipeline.step` for each step; the question appears only as a hash. See [Telemetry](../operate/telemetry.md).

## Related

- [Retrieval strategies](retrieval-strategies.md) · [Answers and citations](answers-and-citations.md) · [Tools and the MCP server](tools-and-mcp.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md) · [Parsing and chunking](parsing-and-chunking.md) · [Retrieval pipeline](../architecture/retrieval-pipeline.md)
- Low-level design: [L08](../../../design/low-level-design/L08-retrieval-strategies-and-answers.md). The pipeline's steps, ranking and citation stages are the platform's: its design document `docs/design/06-retrieval-and-rag.md`, at the tag `prism-rag-platform-fixed-point`
