# Retrieval pipeline

**Level:** Intermediate → Advanced · **Status:** Built (phases C1 and C5: the pipeline as a service, the strategies, the answer operation, the toolset, evaluation by strategy); each strategy's record under real models is made at the milestone *Four forms of RAG*

## In short

Every question leaves Prism-RAG through **one pipeline**: work out which datasets the caller may search, optionally rewrite and expand the question, search the index by keywords and by meaning, fuse and rank the candidates, and return the best passages with their exact positions. A **strategy** decides how the pipeline is used: once (`hybrid`), through the knowledge graph (`graph`), with graded correction rounds (`corrective`), by a host's agent (`agentic`), or as a read-only query over table rows (`sql`). Whatever the strategy, scope, access lists and generations are applied by the same steps, so no strategy can return what the caller may not read.

Three operations serve everything: `POST /rag/v1/retrieval` returns passages; `POST /rag/v1/answers` retrieves, generates and cites, and stores nothing of the conversation; `POST /rag/v1/citations:attribute` attributes a text the caller generated itself. The same passages are offered piecemeal as a **toolset** of routes and MCP tools.

## Resolving a request

A request names a **retrieval template** (`name`, `name@version` or `builtin/name`), or a strategy and settings of its own. A template gives the strategy, the datasets, the pipeline settings, the strategy's own section, the answer's settings and post-processing functions. A request that names a template may only **narrow** it: lower `topN` and `rerankCandidates`, raise `similarityThreshold`, pick a subset of kinds or datasets, add metadata conditions, turn query steps off, lower a strategy's bounds. Anything else is refused as `retrieval.template_widened`, naming the setting. Without a template the strategy is `hybrid`, the datasets are required, and the settings are the request's or the defaults. Seven built-in retrieval templates ship (`builtin/naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki`).

A strategy that is not registered is `strategy.unknown`; one whose requirements the host does not meet is `strategy.unavailable` (409) with the reason. `GET /rag/v1/catalog/strategies` lists each strategy with whether it is available here, and its settings schema.

## The pipeline

Retrieval is a chain of `IRetrievalStep`s over a mutable `RetrievalContext`, in fixed order slots; a plugin step slots in by its `Order` ([Port reference](../extending/port-reference.md)). Each step records what it did in a trace, returned on request (`includeTrace`).

![The pipeline](images/pipeline.svg)

**100 — Scope.** Resolve dataset ids to those the caller may read (`IKnowledgeAuthorizer.ReadableDatasetsAsync`); a dataset that does not exist and one the caller may not read are both "not found". Require one embedding model across them; build `IndexScope(tenant, datasets)` and the base filter.

**150 — Document access lists.** Add the access filter: records without `acl_principals`, records one of whose principals is among the caller's (`user:<subject>`, `group:<group>`), and every record of a dataset the caller sees whole. A store without filter push-down has it applied to the candidates.

**200–300 — Rewrite and expansion** (optional, model-backed, cached 10 minutes). The multi-turn rewrite turns a follow-up into a question that stands alone, from the history the caller sent. Keyword analysis adds up to 8 terms to the lexical query; cross-language translation adds a variant for each language. A failing step is skipped and noted in the trace.

**400 — Metadata filter.** Conditions with the operators `=`, `≠`, `contains`, `not contains`, `starts with`, `ends with`, `in`, `not in`, `>`, `≥`, `<`, `≤`, `is empty`, `is not empty`, translated to the portable filter tree; evaluated by the store where it can, in memory otherwise.

**500 — Query analysis.** Normalise, tokenise with the dataset language's analyser, weight each term (`w(t) = (0.3 × idf_general + 0.7 × idf_corpus) × typeFactor`, normalised), keep the 32 strongest, add synonyms and proximity phrases, build the lexical query, and embed the question (cached).

**600 — Recall.** One search with a lexical leg (top 1,024) and a dense leg (k = 1,024), the filter and the fusion spec. With server-side fusion the store fuses; otherwise both legs run in parallel and an `IFusionStrategy` fuses. If nothing comes back, a relaxed pass runs. A dimension nothing has been indexed in yet gives an empty result, not an error.

**700 — Generation guard.** Drop candidates of a document in the transition set that are not of its active generation.

**800 — Ranking.** Below.

**900 — Threshold, order, page.** Drop results under `similarityThreshold`; sort by relevance, then dataset priority, then document and ordinal; apply `offset` and `topN`.

**1000 — Expansion.** A `child` result is replaced by its parent; optionally widened to its section within a token budget, joined by graph neighbours (`via: graph`) or by neighbouring chunks.

**1100 — Shape.** Each result carries a passage handle `ref`, the chunk id, kind, text, highlighted text, document, dataset, pages, positions, heading path, metadata, source URL and the scores `relevance`, `keywordSimilarity`, `semanticSimilarity` and `featureBoost`; the response adds per-document aggregates, the strategy that answered, its `completeness`, and the `identity` the retrieval ran under.

Steps 100, 150 and 700 always run: scope, access and the generation guard are not a strategy's choice. A strategy may run the pipeline several times, but only over a subset of the resolved datasets, and an extra filter it adds is combined by `and`.

### Fusion and ranking

| Fusion | Formula |
|---|---|
| `weighted-sum` (default) | Each leg's scores min-max normalised over its own list; `score = keywordWeight × lexical + (1 − keywordWeight) × dense` |
| `rrf` | `score = Σ_legs w_leg / (k + rank_leg)`, `k = 60` |

```text
keywordSim(q, c) = Σ_{t ∈ T_q ∩ T_c} w_q(t) / Σ_{t ∈ T_q} w_q(t)       // text ×1, title ×2, keywords ×5, questions ×6
semanticSim(q, c) = cosine(v_q, v_c), or the rerank model's score normalised over the candidates
features(c)     = 10 × tagScore(q, c) + priority(dataset(c))
relevance(q, c) = keywordWeight × keywordSim + (1 − keywordWeight) × semanticSim + features(c)
```

| Setting | Default |
|---|---|
| `similarityThreshold` | 0.2 |
| `keywordWeight` | 0.7 |
| `rerankCandidates` | 64 |
| `topN` | 8 |
| `fusion` | `weighted-sum` |
| `rerankModel` | none; a reranker is obtained from Prism Gateway, or the `rerank.http` plugin |

`SearchKit.Fuse` in the conformance kit is the reference computation every store and the fallback must match.

## Strategies

A strategy is a port (`IRetrievalStrategy`) given the pipeline as a service. `hybrid` and `sql` are built into the Retrieval module; `graph`, `corrective` and `agentic` are the plugin `strategies.builtin`. Each declares its requirements and a settings schema, and is held by the kit `TCK-STRATEGY`. The guide is [Retrieval strategies](../guide/retrieval-strategies.md); the algorithms are in [L08](../../../design/low-level-design/L08-retrieval-strategies-and-answers.md).

| Strategy | Does | Needs | Bounds |
|---|---|---|---|
| `hybrid` | Runs the pipeline once | Nothing beyond the store | The pipeline's |
| `graph` | `local`: finds entity records for the question, reads their relations, weights their source chunks and interleaves them with ordinary passages (`share` 0.4). `global`: rates community reports in batches and returns the points that bear on the question. `mixed`: local, and global when few entities match | A compiled graph; communities for `global`. Unmet at run time: `hybrid`, partial at `requirements` | `entities` 8, `depth` 1–2, `communities` 20, `maxTokens` 8,000 |
| `corrective` | Grades each passage against the question (relevant, partial, irrelevant), computes a confidence, and while it is neither sufficient (0.7) nor out of rounds rewrites the query and retrieves again, optionally from fallback datasets or the web; keeps the relevant and the helpful sentences of the partial | A grader model; a web search provider for `web` | `rounds` 1 (at most 3), `maxGraderCalls` 16, `timeoutSeconds` 20 |
| `agentic` | Hands the question, the readable datasets and an effort level to the host's `IAgenticRetriever`, which searches with the toolset and may answer as well | A host that supplies `IAgenticRetriever` (in the suite, Prism-Agents); otherwise `strategy.unavailable` | `effort`: `low`, `medium`, `high`, `ultra`, enforced by the retriever |
| `sql` | Translates the question to one `SELECT` over a table dataset's rows, validates it, runs it read-only (5 s, 200 rows), and returns the result as a `table` passage with its source rows | A table dataset's row projection; otherwise `hybrid`, partial | One statement, validated |

A strategy never fails because a bound was reached: it returns what it has, with `completeness` saying where it stopped (`confidence`, `rounds`, `budget`, `deadline`, `requirements`).

## Answers

`POST /rag/v1/answers` (`IAnswerService`) retrieves through `IRetrievalService`, budgets the sources into the model's context window, and generates with the answer settings of the retrieval template (`answer.model`, `instructions`, `maxOutputTokens`, `citations`, `emptyResponse`, `historyTurns`) and the request's allowed overrides. Sources reach the model in delimited `<source>` blocks, after an instruction that they are reference material; the model has no tools. The caller sends the `history`; nothing is stored. With `stream: true` the answer is a stream of server-sent events: `retrieval.completed`, `reasoning.delta`, `content.delta`, `citations`, `answer.revised`, `usage`, `answer.completed`, `error`. Citation markers are held back from the stream, so a client never renders `[ID:3]`. A stream is not resumable: ask again. With an agentic retriever that answered, its answer is kept and only its markers are attributed.

**Citations.** Stage A validates the model's `[ID:n]` markers against the supplied sources and attaches each to the sentence it ends. Stage B, where asked, embeds the uncited factual sentences and attaches sources by `0.9 × cosine + 0.1 × keyword similarity`, from a threshold of 0.63 downwards, at most four for a sentence. Where the template asks for the **answer check**, each factual sentence is graded against the sources it cites; unsupported sentences trigger one regeneration, and what is still unsupported is removed and listed in `unsupported`, with an `answer.revised` event.

**Attribution of a caller's text.** `POST /rag/v1/citations:attribute` takes a text and the sources it rests on, as passage handles or as supplied text, and returns the citation spans. A handle (`ref`) is an opaque token of the dataset, document, chunk and generation, signed with a key of the deployment and valid for an hour; it is resolved under the caller's access, so a caller cannot attribute an answer to text it was never given.

## The toolset

The same reads, piecemeal, for an agent or an application that drives its own search. Each is a route `POST /rag/v1/tools/<name>` and an MCP tool, takes a scope of datasets and optionally documents, and runs under the caller's principal with the access filter applied.

| Tool | Returns |
|---|---|
| `grep_chunks` | Chunks whose text matches a regular expression (compiled with a timeout), in reading order, with a snippet |
| `search_keyword_chunks`, `search_semantic_chunks` | 1 to 5 queries by keyword or by meaning, merged by best relevance; listed only where the store can serve them |
| `read_chunks` | Named chunks of one document with up to 5 neighbours each side, and the document's chunk count |
| `search_metadata` | Documents whose metadata meets conditions, without content |
| `navigate_tree`, `navigate_structure` | Documents whose compiled outline matches; one document's outline and matching claims |
| `graph_neighbours` | The entities a query names, with their relations to depth 1 or 2 and the source chunks of each |

The MCP server at `/mcp` adds `list_datasets`, `list_documents`, `retrieve`, `answer`, `search_memory`, `write_memory`, `list_skills` and `read_skill`. A tool the store cannot serve answers `tool.unavailable` as a route and is left out of the MCP list. See [Tools and MCP](../guide/tools-and-mcp.md).

## Memory

The Memory module keeps messages an application writes and the items extracted from them (by the extraction template `builtin/memory-items` or the memory's own), in the collections `memory_d{n}`. Memory search and writes are routes and MCP tools; an end user's memory data is erased in one call. Memory is searched by the Memory module itself, the one exception to the rule that only Retrieval calls the search index. See [Memory](../guide/memory.md).

## Evaluation

Evaluation sets and runs stay in the Retrieval module: recall, MRR and nDCG at k, and with `answers: true` groundedness, citation precision and citation coverage. A run names a template and a strategy, so that two strategies are compared on quality and cost together; the fixture gate in `tests/eval` keeps a baseline for each strategy.

## Telemetry

Spans `rag.retrieve`, `rag.pipeline`, `rag.pipeline.step`, `rag.strategy.round` and `rag.answer`, with the tenant, the strategy, the template identity and the query's hash, never its text. Instruments include `prism.rag.retrieval.corrections`, `prism.rag.retrieval.grades` and `prism.rag.answers.unsupported`. Model calls are Prism Gateway's spans, under the span that made them, with the feature as an attribute.

## Related

- [Models and strategies](models-and-strategies.md) · [Security model](security-model.md) · [Domain and data](domain-and-data.md)
- Guides: [Retrieval and search](../guide/retrieval-and-search.md) · [Retrieval strategies](../guide/retrieval-strategies.md) · [Answers and citations](../guide/answers-and-citations.md)
- Design: [design 07](../../../design/design/07-retrieval-strategies-and-answers.md), [L08](../../../design/low-level-design/L08-retrieval-strategies-and-answers.md), [L10](../../../design/low-level-design/L10-api-contracts.md)
