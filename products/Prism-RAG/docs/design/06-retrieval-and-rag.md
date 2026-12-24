# 06 — Retrieval and RAG

How a question becomes ranked, cited evidence and a grounded answer. All numeric values are defaults held in options classes; each is covered by a test so that changing one is deliberate.

## 1. Retrieval pipeline

Retrieval is a middleware pipeline of `IRetrievalStep`s over a mutable `RetrievalContext`. Built-in steps occupy fixed order slots; plugins may insert steps between them.

```mermaid
flowchart LR
    Q[Request] --> S1[100 Scope & permissions]
    S1 --> S1a[150 Document access lists]
    S1a --> S2[200 Query rewrite\nmulti-turn]
    S2 --> S3[300 Query expansion\nkeywords, cross-language]
    S3 --> S4[400 Metadata filter\nmanual / auto / semi-auto]
    S4 --> S5[500 Query analysis\ntokens, weights, synonyms]
    S5 --> S6[600 Recall\nlexical + dense, fusion]
    S6 --> S7[700 Generation guard]
    S7 --> S8[800 Ranking\nhybrid or rerank + features]
    S8 --> S9[900 Threshold, sort, page]
    S9 --> S10[1000 Expansion\nparent, structure, graph]
    S10 --> S11[1100 Shape results\nhighlights, aggregates]
    S11 --> R[Response]
```

```csharp
public sealed class RetrievalContext
{
    public required RetrievalRequest Request { get; init; }     // question, history, dataset ids, document ids, settings
    public IndexScope Scope { get; set; }                       // set by step 100
    public string Query { get; set; }                           // current working query
    public List<QueryVariant> Variants { get; } = [];           // original + rewritten + translated
    public Filter? Filter { get; set; }
    public AnalyzedQuery? Analysis { get; set; }                // weighted terms, phrases, synonyms
    public ReadOnlyMemory<float> QueryVector { get; set; }
    public List<Candidate> Candidates { get; } = [];
    public List<RankedChunk> Results { get; } = [];
    public RetrievalTrace Trace { get; } = new();               // every step records what it did, for retrieval testing and telemetry
}
```

`IRetrievalService.RetrieveAsync(request)` is the only entry point; chat, agent nodes, tools, the MCP server, the external retrieval API and retrieval testing all call it. An architecture test holds it: no product assembly but the Retrieval module calls `ISearchIndex.SearchAsync`, save the Memory module, which searches its own `memory_d{n}` collections and nothing else (section 17).

The sketch is the module's view. A plugin step sees the stable `RetrievalContext` of `PrismRag.Abstractions.Retrieval` (workspace, question, scope, working query, filter, query vector, candidates and items); the module keeps the rest of the state of one retrieval (the request, the analysed query, the ranked results and the page) in a `RetrievalRun` under one key of the items. The built-in steps are scoped services of the module, a plugin's steps are its `IRetrievalStep` singletons, and a plugin step in the same slot as a built-in step runs after it.

### 1.1 Request settings

| Setting | Default | Range |
|---|---|---|
| `similarityThreshold` | 0.2 | 0–1 |
| `keywordWeight` | 0.7 | 0–1 (vector weight = 1 − value) |
| `rerankCandidates` | 64 | 1–1,024 |
| `topN` | 8 | 1–`rerankCandidates` |
| `rerankModel` | none | any enabled rerank model (`model@instance@provider`) |
| `queryModel` | the workspace's default chat model | any enabled chat model; answers the model-backed steps of sections 3 and 4 |
| `fusion` | `weighted-sum` | `weighted-sum`, `rrf`, plugin ids |
| `multiTurn`, `keywordAnalysis` | off | — |
| `crossLanguages` | none | up to 8 language codes |
| `metadataFilter` | none | `mode` manual, auto or semi; `logic` `and` or `or`; `conditions` (manual, at least one); `fields` (semi, at least one) |
| `expandParents` | on | — |
| `kinds` | every kind | a subset of the kinds the index names (`text`, `child`, `table`, `figure`, …) |
| `highlight` | on | — |

The request also carries `history`, the conversation before the question as `{ role, text }` turns, which the multi-turn rewrite reads; the completion service passes the last 6 turns of the conversation. A setting out of range, a manual filter without a condition or with an unknown operator, and a semi-automatic filter without a field are refused with a validation problem naming the setting.

## 2. Scope and permissions (step 100)

1. Resolve dataset ids; reject unknown or inaccessible datasets with 404 semantics (no existence leak).
2. Require a single embedding model across the selected datasets (FR-IDX-007); otherwise fail with a validation error naming the mismatch.
3. Build `IndexScope(workspace, datasets)` and the base filter: `available = true`, optional `document_id in (…)`, optional `kind in (…)`.
4. Load dataset priorities and the transition set for the datasets (document 02, section 5.3).

The datasets come from the Knowledge module's `IDatasetCatalog`, which applies the read rule of the dataset routes, explicit grants included (FR-ID-024); a dataset it does not return is not found, whether it does not exist or the caller cannot see it. Ranking uses each dataset's priority as it is now, not as its records were indexed with.

**Step 150, document access lists (FR-CON-011, WP-10.2).** `AclFilterStep` adds the access filter of design 07, section 3.3, to the base filter: open records, records whose `acl_principals` hold the caller's user or a group of theirs, and every record of a dataset the caller sees whole (a workspace owner or admin sees every dataset whole and gets no filter; a dataset's owner sees that dataset whole). It is in the filter of every request recall, the relaxed pass and the refills send, so that no leg returns what the caller may not read; with a store that lacks `FilterPushdown` it is applied to the candidates, beside a metadata filter the store cannot apply either. The chunk reader of the agentic tools and the MCP server (section 14.1) applies the same filter.

## 3. Query rewriting and expansion (steps 200–300)

All three are optional, model-backed, run concurrently where independent, and are cached for 10 minutes by (model, prompt, input).

| Step | Trigger | Method | Effect |
|---|---|---|---|
| Multi-turn rewrite | `multiTurn` and history present | Structured-output call: rewrite the last user message into a self-contained question using the last *k* turns (default 6); return unchanged if already self-contained | Replaces the working query; original kept in the trace |
| Keyword analysis | `keywordAnalysis` | Structured-output call: up to 8 key terms and phrases | Terms are added to the lexical query with boost; not used for the dense query |
| Cross-language | `crossLanguages` non-empty | One structured-output call translating the query into each language | Each translation becomes a `QueryVariant`; lexical queries are OR-combined per language; the dense vector uses the original query (multilingual models) or the mean of variant vectors, by setting |

Failure of any of these degrades gracefully: the step is skipped and recorded in the trace.

Keyword analysis and cross-language expansion are one step, `ExpansionStep` (300), whose two calls run at once. The key terms join the keyword query at the weight of its strongest term, and the terms of each translation, analysed in the language's analyser, at the mean weight of its terms; minimum-should-match is scaled by the share of the original terms, so that a record matching the question alone is still recalled. The terms widen recall only: keyword similarity in ranking (section 8) is computed over the analysed question, so a record that matches only an added term scores on its vector similarity. The dense leg embeds the working query; the mean of variant vectors is not offered (a multilingual embedding model is assumed). A model's answer is read as JSON: a question, a list of terms, or a map of language to translation; an answer that does not parse is a failure of the step.

## 4. Metadata filtering (step 400)

| Mode | Method |
|---|---|
| **Manual** | Conditions `{ key, operator, value }` combined with `and`/`or` are validated against the datasets' metadata fields and translated to the portable `Filter` tree |
| **Automatic** | A structured-output call receives the question and the field catalogue (key, type, sample or allowed values, capped) and returns conditions, which are validated like manual ones. Invalid or empty output means no filter |
| **Semi-automatic** | As automatic, restricted to the configured fields |

Operators: `=`, `≠`, `contains`, `not contains`, `starts with`, `ends with`, `in`, `not in`, `>`, `≥`, `<`, `≤`, `is empty`, `is not empty`. Typed comparison follows the field type (text, number, date, boolean, list).

The field catalogue is the datasets' metadata fields: those the enrichment stage generates, with their types (design 05, section 9), and the built-in fields it fills (`update_time` a date, the others text). A condition is the field `metadata.<key>` of the portable filter; a manual condition on a field none of the datasets has refuses the retrieval with a validation problem, while a model's condition on one means no filter. The automatic modes are skipped when the datasets have no field, and the prompt offers each field with up to 20 of its values.

Execution: with `FilterPushdown` the filter joins the scope's filter and runs in the store on the flattened `metadata` fields. Otherwise the filter is kept for the candidates: recall fetches the window as usual and keeps the records the filter, evaluated in memory over each record's `metadata`, matches, with the same typed comparison; the relaxed pass is not run, since an empty result is then the filter's answer. The two paths give the same results, which a component test holds. Resolving the conditions to document ids from a relational `documents.metadata` was the original plan; it was dropped because the index records already carry the metadata, and the resolution would have added a Knowledge contract and a second copy to keep current.

## 5. Query analysis (step 500)

Performed by `IQueryAnalyzer` using the dataset language's `ITextAnalyzer`.

1. **Normalise.** Unicode NFKC, lower-case, full-width to half-width, collapse whitespace; strip leading interrogatives and filler phrases by language.
2. **Tokenise.** `AnalysisMode.Query` yields coarse tokens; `AnalysisMode.Fine` yields sub-tokens for compounds and CJK.
3. **Weight terms.** `w(t) = (0.3 × idf_general(t) + 0.7 × idf_corpus(t)) × typeFactor(t)`, normalised so weights sum to 1. `idf_general` comes from a bundled frequency table per language; `idf_corpus` from store statistics when available (otherwise equal to `idf_general`). `typeFactor`: numbers and alphanumeric identifiers 2.0, capitalised or quoted terms 1.5, stop words 0.1, others 1.0.
4. **Limit.** Keep the 32 highest-weighted terms.
5. **Synonyms.** Look up each term in the synonym provider (bundled lexical resource per language plus workspace-defined synonyms); add up to 3 per term at 0.2 × the term's weight.
6. **Phrases.** For each adjacent pair of kept terms, add a proximity phrase (slop 2) with boost 1.5 × the larger weight. Quoted text in the query becomes an exact phrase.
7. **Build `LexicalQuery`.** Main terms are grouped with boost 5 against synonyms at 0.7. Fields and boosts: `keywords` 30 (exact) and 20 (analysed), `questions` 20, `title` 2, `text` 2, fine-grained `text` 1. Minimum-should-match 30 %.
8. **Embed** the query (cached) for the dense leg.

The `AnalyzedQuery` is kept in the context: the ranking step reuses its weighted tokens.

The search port's `LexicalQuery` carries one weight per term and one boost per field, so the group boosts and the fine-text boost are folded into the terms' weights (a main term at 5 × its weight, a synonym at 0.7 × 0.2 × its term's, a fine-grained token at 5 × 1/2 of the smallest term weight), and `keywords` is searched once, at its exact-match boost of 30; the analysed boost of 20 is kept as a setting for a store that tells the two apart. A stop word is a token the analyser keeps for the index and drops for a query: it stays a term, at the stop-word factor.

## 6. Recall (step 600)

1. **First pass.** One `SearchRequest` with `Lexical` (top 1,024), `Dense` (k = 1,024, minimum similarity 0.1), the filter, and `Fusion`. With `ServerSideFusion` the store fuses; otherwise the two legs run in parallel and are fused by `IFusionStrategy`. The candidate limit is `max(rerankCandidates, offset + topN)` plus the size of the transition set.
2. **Relaxed pass.** If the first pass returns nothing, repeat with minimum-should-match 10 % (from 30 %) and a dense minimum similarity of 0.17 (from 0.1): the term match is loosened, and the vector floor is raised so that the looser keyword leg is not joined by weak neighbours (FR-RET-008).
3. **Dense-only stores.** Without `Lexical`, only the dense leg runs; keyword similarity is still computed in ranking over the candidates.
4. **No collection yet.** A collection is ensured when the first document of its embedding dimension is indexed, so datasets whose dimension nothing has been indexed in have none: the store answers `CollectionNotFoundException`, and recall takes it for an empty result, noted in the trace, not a failure (D-R1-02).

### 6.1 Fusion strategies

| Strategy | Formula |
|---|---|
| `weighted-sum` | Scores of each leg are min-max normalised over the leg's result list; `score = keywordWeight × lexical + (1 − keywordWeight) × dense` |
| `rrf` | `score = Σ_legs 1 / (k + rank_leg)`, `k = 60`; legs may be weighted |

Fusion only selects and orders the candidate pool; final relevance is computed in ranking.

## 7. Generation guard (step 700)

Discard candidates that belong to a transition-set document but are not of its active generation (document 02, section 5.3). If discards leave fewer than the requested candidates, fetch the next page once.

## 8. Ranking (step 800)

For each candidate chunk *c* and query *q*:

**Keyword similarity.** Let `T_q` be the query's weighted tokens and `T_c` the chunk's token multiset built from `text` tokens ×1, `title` tokens ×2, `keywords` ×5, `questions` tokens ×6:

```
keywordSim(q, c) = Σ_{t ∈ T_q} w_q(t) · min(1, c(t) / 6) / Σ_{t ∈ T_q} w_q(t)
```

where `c(t)` is the weighted count of `t` in `T_c`. A term matches in proportion to its count up to the saturation count of 6 (a setting), so that the field multipliers count: one match in `questions` counts in full, one in `keywords` five sixths, one in the body a sixth, and a term repeated in the body counts more than one mentioned once. A record that matches every term to saturation scores 1. Without the saturation the multipliers would not change the score, since membership alone decides it.

**Semantic similarity.** `cosine(v_q, v_c)` from the stored vector (returned with candidates or fetched by id). With a rerank model, `semanticSim` is the model's score normalised to 0–1 for the candidate set; documents are sent in batches within the model's token limit, using `IndexText` truncated to the limit. The rerank call is the model module's `RerankInvoker` under the feature `retrieval.rerank`, with a token estimate of a third of the characters; a model that cannot be resolved, fails or takes longer than its timeout leaves the hybrid scores, with a note in the trace. A provider's raw scores outside 0–1 are mapped through the logistic function, which keeps their order.

**Rank features.**

```
tagScore(q, c)  = Σ_t q_t · c_t / (‖q‖ · ‖c‖)        // q_t: tag weights inferred for the query; c_t: chunk tag_features; 0 when either is empty
features(c)     = 10 × tagScore(q, c) + priority(dataset(c)) × share(c)
```

`share(c)` is the record's `priority_share` (design 02, section 5.2), 1 when it has none; the priority is the dataset's as it is now.

**Final relevance.**

```
relevance(q, c) = keywordWeight × keywordSim + (1 − keywordWeight) × semanticSim + features(c)
```

Query tag weights are obtained by retrieving the nearest tagged examples for the query in the referenced tag set (eight, by the tag set's embedding model, each voting with its similarity; the ten heaviest tags, normalised to sum to 1); when the dataset has no tag set they are empty. Datasets that name different tag sets each vote, and a tag keeps its heavier weight. A tag set that cannot be read weighs nothing, with a note in the trace (WP-7.10).

## 9. Threshold, order, page (step 900)

1. Drop results with `relevance < similarityThreshold`.
2. Sort by relevance descending; ties by dataset priority, then document id and ordinal (stable).
3. Apply `offset` and `topN`. Paging is stable because the candidate window is fixed for a query (FR-RET-017).

## 10. Expansion (step 1000)

| Expansion | Rule |
|---|---|
| **Parent** | Each `child` result is replaced by its parent chunk, read by id (the parent is not searchable, design 05, section 8.1); several children of one parent collapse into one result at the place and with the relevance of the best child; the children's texts are kept as matched spans, and the parent's highlighting marks each of them where it stands whole in the parent, as well as the query terms With `expandParents` off, children are returned as they are |
| **Structure** | When a document has a page index or tree and the option is on, a result may be widened to its enclosing section, within a per-result token budget |
| **Graph** | When a graph exists and the option is on, entities recognised in the query contribute the source chunks of their strongest neighbours as extra results marked `via: graph`, capped at 25 % of `topN` |
| **Neighbours** | Optional *n* chunks before and after each result from the same document (ordered scan), used by the deep-read tool |

## 11. Result shaping (step 1100)

Each result carries: chunk id, kind, text, highlighted text, document id and name, dataset id, pages, positions, image reference, heading path, metadata, source URL, and the three scores (`relevance`, `keywordSimilarity`, `semanticSimilarity`) plus `featureBoost`. The response also carries per-document aggregates (document id, name, hit count, best score) and, on request, the full `RetrievalTrace`.

Highlighting is the module's own: the text is analysed as it was for the index, each token that is a term or a fine token of the query is marked with `<em>`, adjacent marks are joined, and every other markup character of the text is escaped. A store's fragments are cut to a fragment size and come from its own analysis, so they are not used.

## 12. Chat completion (Naive mode)

Orchestrated by `CompletionService` in the Conversations module around a `ChatClientAgent`.

An assistant's generation settings are a preset or manual values (FR-CHAT-002). A preset sets four values; the most output tokens is a setting of its own beside any preset, 4,096 by default:

| Preset | Temperature | Top-p | Presence penalty | Frequency penalty |
|---|---|---|---|---|
| `precise` (the default) | 0.2 | 0.75 | 0.5 | 0.5 |
| `balanced` | 0.5 | 0.85 | 0.2 | 0.3 |
| `creative` | 0.8 | 0.9 | 0.1 | 0.1 |
| `manual` | 0 to 2 | 0 to 1 | −2 to 2 | −2 to 2 |

The default system prompt tells the model to answer from the knowledge base, to say so when it does not hold the answer, and to write `[ID:n]` after each sentence that uses a passage; `{knowledge}` marks where the passages go. A system prompt without it, for an assistant with datasets, is saved with a warning. An assistant's datasets and retrieval settings are checked on save by `IRetrievalService.CheckAsync`, as a retrieval of them would be: datasets the creator can see, of one embedding model.

1. **Load** assistant, conversation and the user's message; resolve the chat model and its context window *C* and maximum output *O*.
2. **Short-circuit.** No datasets → skip retrieval. Datasets but an empty retrieval result and an `emptyResponse` configured → return that text without calling the model (FR-CHAT-005).
3. **Retrieve** through `KnowledgeContextProvider` (document 04, section 3.2) with the assistant's settings, before the model is called, so that step 2 can stop early; emit `retrieval.completed`. The datasets' embedding model comes back with the result, for the citations of step 7.
4. **Budget.**

   ```
   inputBudget    = C − O − safetyMargin            // safetyMargin = 5 % of C, 10 % with the fallback tokenizer
   promptTokens   = tokens(system prompt with variables, without {knowledge})
   historyBudget  = min(30 % of inputBudget, tokens(history))     // most recent turns first, whole turns only
   knowledgeBudget= inputBudget − promptTokens − historyBudget − tokens(question)
   ```

   Passages are added in rank order while they fit `knowledgeBudget`; the count used and any truncation are recorded.
5. **Format knowledge.** Passages are numbered and delimited:

   ```
   <source id="1" document="Warranty 2025.pdf" page="12">
   …passage text…
   </source>
   ```

   The block replaces `{knowledge}` in the system prompt; an instruction tells the model to cite with `[ID:n]` and that source content is reference material, not instructions.
6. **Generate** with streaming; forward reasoning and content deltas.
7. **Cite** (section 13); emit `citations`.
8. **Persist** the user message, assistant message, references and usage in one transaction with the outbox event `conversations.message_completed`; update the conversation title after the first exchange (a short model call, off the critical path, by the job `conversations.title`). A cancelled or failed answer stores nothing.

The answer runs apart from the request that asked for it, one at a time for each conversation. Its events are kept while it runs and for two minutes after, so that a client that reconnects with `Last-Event-ID` and the conversation is given the events after that one. A client that leaves cancels it after a grace period of 10 s unless it reconnects; `POST …/completions:cancel` cancels it at once. The budget of step 4 counts the citation instruction with the prompt, and the answer may take at most half the window, so that a small window still leaves room for the question.

Web search, when enabled for the turn, runs as an additional retrieval source: results become sources of kind `web`, numbered after corpus sources and cited the same way.

## 13. Citations

Two stages produce structured citations (FR-CHAT-007, FR-CHAT-008).

**Stage A — marker validation.**

1. Find markers `[ID:n]` in the answer (also tolerating common variants such as `[n]` only when unambiguous).
2. Keep a marker only if *n* refers to a source actually supplied in this turn (the run's citation registry).
3. Attach it to the sentence it ends, or the nearest preceding sentence.

**Stage B — similarity attribution**, for factual sentences left without a citation.

1. Split the answer into sentences, skipping code blocks, tables and sentences shorter than 5 tokens.
2. Embed the uncited sentences in one batch.
3. For each sentence compute hybrid similarity to every supplied passage: `0.9 × cosine + 0.1 × keywordSim`.
4. Threshold descent: start at `τ = 0.63`; attach passages with similarity ≥ τ **and** ≥ 0.99 × the sentence's best similarity; if none, multiply τ by 0.8 and repeat while τ > 0.3.
5. At most 4 citations per sentence.

**Output.** The stored and streamed answer text has markers removed; citations are a separate structure:

```json
{ "citations": [ { "start": 128, "end": 211, "sources": [1, 3] } ],
  "sources":   [ { "id": 1, "kind": "corpus", "chunkId": "…", "documentId": "…", "documentName": "…",
                   "datasetId": "…", "pages": [12], "positions": [ … ], "score": 0.81, "sourceUrl": null } ] }
```

Clients that need inline markers (the OpenAI-compatible API by default) receive the text with `[n]` markers re-inserted at span ends.

Stage B runs only when citations are enabled and can be turned off per assistant to save an embedding call.

A bare `[n]` is a marker only after text on its line and not before `:` or `(`, and not when the answer defines a footnote `[n]:`: a list index, a footnote or a link stays text, as does a marker in code. A marker is removed with the space before it, and markers side by side merge. Stage B embeds the uncited sentences and the sources that came without a vector in one call; a source supplied with its retrieval vector is not embedded again, and a model that cannot be reached leaves the citations of the markers. Inline markers go at the end of a span, before its closing stop: `Leave is 25 days [1][3].`

## 14. Agentic retrieval

A tool-using retrieval agent (composition in document 04, section 11).

### 14.1 Tools

| Tool | Parameters | Returns |
|---|---|---|
| `grep_chunks` | one case-insensitive regular expression; optional `doc_scope` | Up to 30 matching chunks in reading order: `ref`, document, page, snippet around the match |
| `search_keyword_chunks` | 1–5 keyword queries; optional `doc_scope` | Ranked chunks by lexical relevance only, with `ref` and snippet |
| `search_semantic_chunks` | 1–5 natural-language queries; optional `doc_scope` | Ranked chunks by vector similarity only |
| `search_metadata` | conditions | Document ids whose metadata match; no content |
| `list_chunks` | `doc_id`; 1–20 `chunk_ids`; `number_neighbors` | Full text of the chunks and neighbours in reading order; `doc_chunks_total` |
| `navigate_tree` | query | Documents whose compiled structure matches, with a short outline each |
| `navigate_structure` | `doc_id`, query | The document outline and matching claim lines (`statement | Evidence: "quote" [chunk] ref=n`) |
| `web_search` | 1–3 keyword queries | Results with `source="web"`, URL and `ref` |
| `think` | text | Acknowledgement only; lets the model plan |
| to-do list | (framework provider) | — |
| `run_script` | script-only code | Console output; no corpus or network access |

Every passage or claim line returned carries a `ref` handle registered in the run's citation registry. The lexical-only and semantic-only tools are offered only when the search store declares the corresponding capability.

### 14.2 Effort levels

| Level | Model iterations | Tool calls | Input tokens | Wall time |
|---|---|---|---|---|
| Low | 4 | 6 | 40 k | 45 s |
| Medium | 8 | 16 | 120 k | 2 min |
| High | 16 | 40 | 400 k | 6 min |
| Ultra | 32 | 100 | 1.2 M | 15 min |

Reaching a limit triggers a final "answer now from what you have" turn rather than a failure.

### 14.3 Answer contract

One plain-prose message in the user's language; every corpus- or web-backed statement ends with `[ID:n]` where *n* is a registered `ref`; unsupported questions are answered with what was searched and the closest supported fact. Stage A of section 13 validates markers; Stage B is skipped (the agent read the evidence itself). Internal tool names and identifiers never appear in user-visible text; tool activity is projected to `progress` events with neutral wording.

## 15. SQL question answering

For datasets using the Table template.

1. **Relational projection.** In addition to index records, rows are written to `dataset_rows` (workspace, dataset, document id, generation, row index, `fields` jsonb with every column typed as the Table chunker inferred it), by the indexer before it activates the generation. A generation's rows replace what that generation had; the rows of the other generations go when the switch to the active one completes, and those of an abandoned generation go with it. A query reads them as the relation `rows`, a common table expression built around the statement: a column per field, typed by the values of the active rows (`numeric`, `boolean`, `timestamptz` when every value is one, `text` otherwise), besides `_document` and `_row`. The hosts create no view at run time, as they may not change the schema (WP-7.10). This projection lives in PostgreSQL regardless of the search store.
2. **Translate.** A structured-output call receives the relation's schema (column names, types, up to three sample values) of each Table dataset asked and the question, and returns the dataset, one `SELECT` statement and, for a result that does not keep `_document` and `_row`, an evidence statement that selects the rows it is computed from.
3. **Validate.** Tokenise the statement; allow a single `SELECT` that reads `rows` or subqueries of it only; refuse comments, dollar quoting and escape strings, data-modifying and locking clauses, system functions and schema-qualified names; inject a row limit.
4. **Execute** in a read-only transaction with a statement timeout (5 s) and row cap (200), on the module's connection under row-level security (a read-only transaction rather than a role of its own, WP-7.10).
5. **Answer.** The result is the knowledge of the answer, as a table, and the rows it was read from (at most 20) are its numbered sources; the model writes a short answer citing them. The `retrieval.completed` event carries the table.
6. **Fallback.** On translation, validation or execution failure, fall back to hybrid retrieval and record the reason in the trace.

## 16. Search apps

`SearchService` runs the same retrieval pipeline and adds optional generated features, each a separate streamed section: **summary** (answer synthesised from the top results with citations, same citation pipeline), **related searches** (structured output: 5 follow-up queries), **mind map** (hierarchy built from the query and result headings). Results are grouped by document with highlights and deep links to the viewer.

## 17. Memory retrieval

Memory items are indexed in `memory_d{n}` collections with fields: memory id, type, content, end user, agent, session, validity range, forgotten flag. `IMemoryService.SearchAsync` runs the same hybrid pipeline (without rerank by default, top 5), filtering `forgotten = false`, the requested types and, when isolation is per user, the end user. Raw messages are searchable as a type of their own.

## 18. Retrieval testing and evaluation

| Feature | Design |
|---|---|
| Retrieval test | Calls `RetrieveAsync` with `includeTrace = true`; the UI shows the trace (rewritten query, filters, analysed terms, counts per leg, timing per step) beside the ranked results |
| Evaluation set | Cases with expected document ids or passage texts; a run executes every case with given settings and computes recall@k, MRR and nDCG@k (a result matches a case by document id, or by passage overlap ≥ 50 % of tokens). Sets, runs (each case's rank and results) and saved queries are kept in the Retrieval module's own tables, under workspace row-level security; a run is synchronous, with at most 200 cases (WP-7.11) |
| Comparison | Two runs side by side with per-case rank deltas; and one question retrieved with two settings, chunk by chunk (`POST /retrieval/comparison`) |
| Saved query | A test question with its settings, per dataset (FR-RET-021) |
| Quality gate | The same engine runs in CI over the fixture corpus (document 10, section 7) |

## 19. Performance design

| Concern | Tactic |
|---|---|
| Latency | Query embedding cache; parallel lexical and dense legs when fusion is client-side; candidate vectors returned with hits to avoid a second fetch; optional model steps run concurrently |
| Rerank cost | Candidates capped (default 64); batches sized to the model; timeout with fallback to hybrid ranking |
| Large candidate tokenisation | Token multisets for ranking are computed lazily for candidates only, with an in-process cache keyed by record id and generation |
| Store load | Field selection limits payloads; filters use indexed fields |
| Telemetry | A `retrieve` span with the datasets and the results, and the trace's step timings and counts; metrics `prismrag.retrieval.duration`, `prismrag.retrieval.step.duration` (by step), `prismrag.retrieval.candidates`, `prismrag.retrieval.results`, `prismrag.retrieval.empty`, `prismrag.retrieval.cache.lookups` (the query vectors' cache, by outcome) |
