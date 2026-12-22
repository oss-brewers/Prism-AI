# Retrieval pipeline and chat

**Level:** Intermediate → Advanced · **Status:** Designed — the retrieval pipeline, ranking, citations and chat arrive with Phase 4 (WP-4.1 to WP-4.10, release R1), rerank and query expansion with WP-5.10 (R2), agentic retrieval with WP-7.1 and WP-7.2 (R4). What exists today: the search port with its portable query, filter and fusion model, the retrieval-step, fusion and web-search contracts, and the search conformance kit with reference computations of fusion and rank features

## In short

When someone asks a question, Prism-RAG runs it through a pipeline of steps: work out which datasets may be searched, optionally rewrite and expand the question, search the index both by keywords and by meaning, fuse and rank the candidates, and return the best passages with their exact positions. A chat assistant then puts those passages into the prompt, streams the model's answer, and attaches **citations** that point back to the passages, validated rather than taken on trust. Every number below is a default in an options class, covered by a test so that changing one is deliberate.

## The pipeline

Retrieval is middleware: a chain of `IRetrievalStep`s over a mutable `RetrievalContext`. Built-in steps sit in fixed order slots; a plugin step slots in between by its `Order` ([Port reference](../extending/port-reference.md#retrievalstep--iretrievalstep)).

```mermaid
flowchart LR
    Q[Request] --> S1[100 Scope and permissions]
    S1 --> S1a[150 Document access lists]
    S1a --> S2[200 Query rewrite<br/>multi-turn]
    S2 --> S3[300 Query expansion<br/>keywords, cross-language]
    S3 --> S4[400 Metadata filter]
    S4 --> S5[500 Query analysis<br/>tokens, weights, synonyms]
    S5 --> S6[600 Recall<br/>lexical + dense, fusion]
    S6 --> S7[700 Generation guard]
    S7 --> S8[800 Ranking<br/>hybrid or rerank + features]
    S8 --> S9[900 Threshold, sort, page]
    S9 --> S10[1000 Expansion<br/>parent, structure, graph]
    S10 --> S11[1100 Shape results]
    S11 --> R[Response]
```

`IRetrievalService.RetrieveAsync(request)` is the only entry point; chat, agent nodes, tools, the MCP server, the external retrieval API and retrieval testing all call it. Each step records what it did in a `RetrievalTrace`, which the retrieval-test UI shows.

> **Code versus design.** The compiled `RetrievalContext` in contract 1.0 is a subset of the design sketch: `Workspace`, `Question`, `User`, `Scope`, `Query`, `Filter`, `QueryVector`, `Candidates` (`SearchHit`s) and an `Items` bag. The design's `Request`, `Variants`, `Analysis`, `Results` and `Trace` are not in the contract yet; they arrive with the pipeline (WP-4.3), additively.

### Request settings

| Setting | Default | Range |
|---|---|---|
| `similarityThreshold` | 0.2 | 0–1 |
| `keywordWeight` | 0.7 | 0–1 (vector weight = 1 − value) |
| `rerankCandidates` | 64 | 1–1,024 |
| `topN` | 8 | 1–`rerankCandidates` |
| `rerankModel` | none | an enabled rerank model |
| `fusion` | `weighted-sum` | `weighted-sum`, `rrf`, plugin ids |
| `multiTurn`, `keywordAnalysis` | off | — |
| `crossLanguages` | none | language list |
| `metadataFilter` | none | manual, auto, semi-auto |
| `expandParents` | on | — |
| `kinds` | `chunk`, `child`, `table`, `figure`, `summary`, `wiki`, `claim` | subset |
| `highlight` | on | — |

## Step by step

**100 — Scope and permissions.** Resolve dataset ids, refusing unknown or inaccessible ones with not-found semantics (no existence leak); require a single embedding model across them; build `IndexScope(workspace, datasets)` and the base filter (`available = true`, optional document and kind lists); load dataset priorities and the transition set.

**150 — Document access lists (WP-10.2).** Join the access filter to the base filter: records without `acl_principals`, records whose principals hold the caller's user or one of their groups, and every record of a dataset the caller sees whole (the workspace's owners and admins see all; a dataset's owner sees that dataset). A store without filter push-down has it applied to the candidates. The chunk reader of the agentic tools and the MCP server applies the same filter ([security model](security-model.md#authorization)).

**200–300 — Rewrite and expansion** (optional, model-backed, concurrent where independent, cached 10 minutes). Multi-turn rewrite turns the last message into a self-contained question using the last 6 turns. Keyword analysis adds up to 8 terms to the lexical query only, at the weight of its strongest term. Cross-language translation adds a query variant per language, whose terms the lexical query ORs in at the mean weight. Both widen recall only; keyword similarity in ranking reads the analysed question. Both are one step (`ExpansionStep`), its two calls at once (WP-5.10). A failing step is skipped and recorded in the trace.

**400 — Metadata filter.** Manual conditions, or conditions proposed by a structured-output call (automatic, or semi-automatic over configured fields), validated against the datasets' metadata fields and translated to the portable `Filter` tree. Operators: `=`, `≠`, `contains`, `not contains`, `starts with`, `ends with`, `in`, `not in`, `>`, `≥`, `<`, `≤`, `is empty`, `is not empty`. With `FilterPushdown` the store evaluates it; otherwise recall keeps the candidates the filter, evaluated in memory over each record's metadata, matches, and the relaxed pass is not run (WP-5.10).

**500 — Query analysis** (`IQueryAnalyzer` with the dataset language's `ITextAnalyzer`, WP-4.1):

1. Normalise (Unicode NFKC, lower case, full-width to half-width, whitespace; strip interrogatives and filler by language).
2. Tokenise (`AnalysisMode.Query`; `AnalysisMode.Fine` for compounds and CJK).
3. Weight each term: `w(t) = (0.3 × idf_general(t) + 0.7 × idf_corpus(t)) × typeFactor(t)`, normalised to sum to 1. `typeFactor` is 2.0 for numbers and alphanumeric identifiers, 1.5 for capitalised or quoted terms, 0.1 for stop words, 1.0 otherwise.
4. Keep the 32 highest-weighted terms.
5. Add up to 3 synonyms per term at 0.2 × its weight.
6. Add a proximity phrase (slop 2) for each adjacent pair, boost 1.5 × the larger weight; quoted text becomes an exact phrase.
7. Build the `LexicalQuery`: main terms boost 5 against synonyms 0.7; fields `keywords` 30 (exact) and 20 (analysed), `questions` 20, `title` 2, `text` 2, fine-grained `text` 1; minimum-should-match 30 %.
8. Embed the query (cached) for the dense leg.

**600 — Recall.** One `SearchRequest` with `Lexical` (top 1,024), `Dense` (k = 1,024, minimum similarity 0.1), the filter and the fusion spec. With `ServerSideFusion` the store fuses; otherwise both legs run in parallel and an `IFusionStrategy` fuses them. Candidate limit: `max(rerankCandidates, offset + topN)` plus the size of the transition set. If nothing comes back, a relaxed pass uses minimum-should-match 10 % and dense minimum similarity 0.17. A store without `Lexical` runs the dense leg only, and keyword similarity is still computed in ranking. Datasets whose embedding dimension nothing has been indexed in have no collection yet: the answer is empty, with a note in the trace, not an error.

**700 — Generation guard.** Discard candidates of a transition-set document that are not of its active generation; fetch the next page once if too few remain ([Domain and data](domain-and-data.md#search-index-and-index-generations)).

**800 — Ranking.** Below.

**900 — Threshold, order, page.** Drop results with `relevance < similarityThreshold`; sort by relevance, then dataset priority, then document id and ordinal (stable); apply `offset` and `topN`. Paging is stable because the candidate window is fixed for a query.

**1000 — Expansion.** A `child` result is replaced by its parent (children of one parent collapse to one result); optionally widened to its enclosing section within a token budget; optionally joined by graph neighbours (marked `via: graph`, at most 25 % of `topN`); optionally *n* neighbouring chunks.

**1100 — Shape results.** Each result carries chunk id, kind, text, highlighted text, document, dataset, pages, positions, image reference, heading path, metadata, source URL and the scores `relevance`, `keywordSimilarity`, `semanticSimilarity` and `featureBoost`, plus per-document aggregates and, on request, the trace.

## Fusion and ranking formulas

### Fusion (step 600)

Fusion only selects and orders the candidate pool; final relevance is computed in ranking.

| Strategy | Formula |
|---|---|
| `weighted-sum` | Each leg's scores are min-max normalised over its own list (a list of equal scores counts as all 1); `score = keywordWeight × lexical + (1 − keywordWeight) × dense` |
| `rrf` | `score = Σ_legs w_leg / (k + rank_leg)`, ranks counted from 1, `k = 60` |

In the contract today: `FusionSpec.WeightedSum(lexical, dense)`, `FusionSpec.ReciprocalRank(k = 60)` (`FusionSpec.DefaultRankConstant`) and `FusionSpec.Custom(strategy, …)`; a `SearchRequest` defaults to `WeightedSum(lexical: 0.7, dense: 0.3)`. Inside a store, candidates are sorted by score and then by id before paging, so they do not depend on the page asked for ([design 03 §6](../../../design/03-plugin-architecture.md#6-capability-negotiation)). `SearchKit.Fuse` in the conformance kit is the reference computation every store and the platform fallback must match.

### Ranking (step 800)

For a candidate chunk *c* and query *q*:

```text
keywordSim(q, c) = Σ_{t ∈ T_q ∩ T_c} w_q(t) / Σ_{t ∈ T_q} w_q(t)
```

where `T_q` are the query's weighted tokens and `T_c` the chunk's token multiset from `text` ×1, `title` ×2, `keywords` ×5 and `questions` ×6.

`semanticSim(q, c)` is `cosine(v_q, v_c)`; with a rerank model it is the model's score normalised to 0–1 over the candidate set (documents sent in batches within the model's limit, using `IndexText`).

```text
tagScore(q, c)  = Σ_t q_t · c_t / (‖q‖ · ‖c‖)          // 0 when either is empty
features(c)     = 10 × tagScore(q, c) + priority(dataset(c))
relevance(q, c) = keywordWeight × keywordSim + (1 − keywordWeight) × semanticSim + features(c)
```

Query tag weights come from the nearest tagged examples in the referenced tag set. Rerank cost is bounded by `rerankCandidates` (64), with a timeout that falls back to hybrid ranking.

## Chat completion (Naive mode)

`CompletionService` in the Conversations module orchestrates a turn around a `ChatClientAgent` (WP-4.8):

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant CV as Conversations
    participant R as Retrieval
    participant L as Chat model (via gateway)
    C->>CV: POST completion (stream)
    CV->>CV: load assistant, conversation, model (context C, output O)
    CV->>R: retrieve via KnowledgeContextProvider
    CV-->>C: retrieval.completed
    CV->>CV: budget and format knowledge
    CV->>L: run agent (system prompt + numbered sources + history)
    L-->>C: content.delta / reasoning.delta
    CV->>CV: attribute citations (stage A, then B)
    CV-->>C: citations, usage, message.completed
    CV->>CV: persist messages, references, usage + outbox (one transaction)
```

If the assistant has no datasets, retrieval is skipped; if retrieval is empty and an `emptyResponse` is configured, that text is returned without calling the model. The budget:

```text
inputBudget     = C − O − safetyMargin                          // 5 % of C; 10 % with the fallback tokenizer
promptTokens    = tokens(system prompt with variables, without {knowledge})
historyBudget   = min(30 % of inputBudget, tokens(history))      // most recent whole turns
knowledgeBudget = inputBudget − promptTokens − historyBudget − tokens(question)
```

Passages are added in rank order while they fit and are formatted as numbered, delimited sources:

```text
<source id="1" document="Warranty 2025.pdf" page="12">
…passage text…
</source>
```

The block replaces `{knowledge}` in the system prompt, with an instruction to cite as `[ID:n]` and that source content is reference material, not instructions. Web search, when on for the turn, adds sources of kind `web`, numbered after the corpus sources.

## Citations

Two-stage attribution (ADR-020, WP-4.5):

**Stage A — marker validation.** Find `[ID:n]` markers (tolerating `[n]` when unambiguous); keep a marker only if *n* refers to a source actually supplied this turn (the run's citation registry); attach it to the sentence it ends.

**Stage B — similarity attribution** for uncited factual sentences (skipping code, tables and sentences under 5 tokens): embed them in one batch; score each against every supplied passage as `0.9 × cosine + 0.1 × keywordSim`; start at τ = 0.63 and attach passages with similarity ≥ τ **and** ≥ 0.99 × the sentence's best; if none, multiply τ by 0.8 and repeat while τ > 0.3; at most 4 citations per sentence. Stage B can be switched off per assistant.

The answer is stored and streamed **without** markers; citations are a separate structure of spans and sources:

```json
{ "citations": [ { "start": 128, "end": 211, "sources": [1, 3] } ],
  "sources":   [ { "id": 1, "kind": "corpus", "chunkId": "…", "documentId": "…", "documentName": "…",
                   "datasetId": "…", "pages": [12], "positions": [ "…" ], "score": 0.81, "sourceUrl": null } ] }
```

The OpenAI-compatible API re-inserts `[n]` markers at span ends by default.

## Beyond Naive mode

| Feature | Design | Arrives with |
|---|---|---|
| **Agentic retrieval** | A `ChatClientAgent` composed explicitly (ADR-025) with tools `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `search_metadata`, `list_chunks`, `navigate_tree`, `navigate_structure`, `web_search`, `think`, `run_script`, the to-do provider and compaction. Every returned passage carries a `ref` in the citation registry; effort levels bound iterations, tool calls, tokens and time (Low 4 / 6 / 40 k / 45 s up to Ultra 32 / 100 / 1.2 M / 15 min). Stage A validates markers; stage B is skipped | WP-7.1, WP-7.2 (R4) |
| **SQL question answering** | For Table-template datasets: rows projected to `dataset_rows` and a typed view; one model-written `SELECT`, validated (single select over the view, no data-modifying or system functions, row limit), run read-only with a 5 s timeout and 200-row cap under row-level security; falls back to hybrid retrieval | WP-7.10 (R4) |
| **Search apps** | The same pipeline plus streamed summary, related searches and mind map | WP-7.9 (built, in review, R4) |
| **Memory retrieval** | `memory_d{n}` collections; `IMemoryService.SearchAsync` runs the hybrid query (full text and vectors, weighted, no rerank, top 5) filtering forgotten items, types and, when isolated per user, the end user; the Memory module is the one module besides Retrieval that searches the index, and only its own collections | WP-7.8 (built, in review, R4) |
| **Evaluation** | Retrieval tests with the trace; evaluation sets computing recall@k, MRR and nDCG@k; the same engine gates CI on a fixture corpus | WP-4.4, WP-4.11 (R1) |

## Performance and telemetry

Query embedding cache; parallel legs when fusion is client-side; candidate vectors returned with hits; optional model steps run concurrently; token multisets for ranking computed lazily per candidate and cached by record id and generation. Metrics: `prismrag.retrieval.duration` (by step), `prismrag.retrieval.candidates`, `prismrag.retrieval.results`, `prismrag.retrieval.empty`; a span per step.

## Related

- [Domain and data](domain-and-data.md) (record schema, generations), [Ingestion pipeline](ingestion-pipeline.md), [AI runtime](ai-runtime.md) (agents, context providers, gateway)
- [Extending: port reference](../extending/port-reference.md) (search index, retrieval step, fusion strategy, text analyser, web search), [conformance kits](../extending/conformance-kits.md)
- [Guide: retrieval and search](../guide/retrieval-and-search.md), [chat assistants](../guide/chat-assistants.md)
- Specification: [design 06 — Retrieval and RAG](../../../design/06-retrieval-and-rag.md); ADR-007, ADR-020, ADR-023, ADR-025; [implementation phase 4](../../../implementation/05-phase-4-retrieval-and-chat.md)
