# 07 — Retrieval, Strategies and Answers

How a question becomes ranked, cited evidence and, where asked, an answer. The pipeline, ranking and citation logic are the platform's, specified in its retrieval design (`docs/design/06-retrieval-and-rag.md` of the platform, at the tag `prism-rag-platform-fixed-point`), sections 1 to 11 and 13. What is new is the layer above the pipeline: strategies, a stateless answer, and a published toolset.

## 1. The shape

![Retrieval strategies over one pipeline](images/retrieval-shape.svg)

| Layer | Responsibility | State |
|---|---|---|
| `IRetrievalService` | The one entry point. Resolves the template and the strategy, applies the request's narrowing, and calls the strategy | Changed: it called the pipeline directly |
| `IRetrievalStrategy` | Decides how many times and with what queries the pipeline runs, and what else joins the result | New |
| The pipeline | Steps 100 to 1100: scope, access, rewrite, expansion, filter, analysis, recall, generation guard, ranking, threshold, expansion, shaping | Stays |
| `IAnswerService` | Budget, source formatting, generation, citation | New as a service; its logic is the completion service's |
| `ICitationService` | Marker validation and similarity attribution | Stays |

## 2. The request

```json
{
  "question": "What is the notice period for termination?",
  "template": "contracts-kb@5",
  "datasets": ["supplier-contracts"],
  "documents": [],
  "history": [ { "role": "user", "text": "…" } ],
  "settings": { "topN": 6 },
  "strategy": null,
  "includeTrace": false
}
```

| Rule | Detail |
|---|---|
| With a template | The template's strategy, datasets and settings apply. The request may narrow: `datasets` must be a subset of the template's; `documents` restricts further; `settings` may lower `topN` and `rerankCandidates`, add a metadata filter (combined with the template's by `and`), restrict `kinds`, and turn optional model steps off. It may not name another strategy, raise a bound or widen the scope: that is `retrieval.template_widened` |
| Without a template | `strategy` (default `hybrid`), `datasets` (required) and `settings` are the request's, within the deployment's limits. This is the platform's request, and existing callers are unaffected |
| The caller | The response carries `identity`: the kind (user, key), the subject, and whether document access lists were applied |
| Validation | A setting out of range, a manual filter with an unknown operator or field, datasets of different embedding models: a validation problem that names the setting. As today |

## 3. The pipeline

Unchanged, and listed for orientation.

| Step | Does |
|---|---|
| 100 `ScopeStep` | Resolves datasets through `IDatasetCatalog`, which applies the read rule and grants. Requires one embedding model. Builds the index scope and base filter |
| 150 `AclFilterStep` | Adds the document access filter for the caller's principals |
| 200 `MultiTurnRewriteStep` | With history: rewrites the question to stand alone |
| 300 `ExpansionStep` | Keywords; translations into other languages |
| 400 `MetadataFilterStep` | A manual filter, or one a model chooses from the datasets' fields |
| 500 `QueryAnalysisStep` | Normalises, tokenises, weights terms, adds synonyms and phrases; embeds the query |
| 600 `RecallStep` | Lexical and dense legs, fused; a relaxed pass when the first finds nothing |
| 700 `GenerationGuardStep` | Drops hits of a document in transition that are not of its active generation |
| 800 `RankingStep` | Keyword similarity, semantic similarity or a reranker's score, tag and priority features |
| 900 `ThresholdAndPageStep` | Threshold, order, page |
| 1000 Expansion | Parent, structure, and graph neighbours |
| 1100 `ShapeResultsStep` | Highlights, aggregates by document |

Model-backed steps take their client from Prism Gateway on the interactive lane, with features `retrieval.rewrite`, `retrieval.expand`, `retrieval.filter`, `retrieval.rerank`. A step whose model fails is skipped and noted in the trace, as today.

Plugins may still insert `IRetrievalStep`s between the built-in slots.

## 4. Strategies

```csharp
public interface IRetrievalStrategy
{
    StrategyDescriptor Descriptor { get; }
    Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken);
}
```

A `StrategyContext` gives a strategy the resolved request, the caller, its own settings, a deadline and budget, and three services: `IRetrievalPipeline` (run the pipeline with a query and settings), `INavigationService`, and a model resolver. A strategy never touches the search index.

Every strategy fills the same response: passages, document aggregates, a total, the trace, and `completeness` (`complete`, or `partial` with the bound that was reached).

### 4.1 `hybrid`

One run of the pipeline. Plain RAG, and the default.

### 4.2 `graph`

| Mode | Steps |
|---|---|
| `local` | 1. Find entities for the question: search records of kind `entity` with the pipeline (`kinds: [entity]`), keep the best `entities` (8 by default). 2. For each, read its description, its strongest relations and neighbours (`NeighboursAsync`, depth 1, bounded). 3. Collect the source chunks of the entities and relations, and read them. 4. Run the pipeline for ordinary chunks. 5. Merge: rank the graph-derived chunks by the strength of the relation that brought them and their own relevance to the question, interleave with the ordinary ones under a share (40 % by default), within `topN`. 6. Return the passages, and beside them `graph`: the entities and relations used, each with its sources |
| `global` | 1. Read the community records of the template's level (`kinds: [community]`, filtered on `metadata.level`), ranked by the pipeline, up to `communities` (20 by default). 2. In batches, ask a model to rate each report's relevance to the question and extract the points that bear on it, with the entities they rest on (the map step; feature `retrieval.graph.map`). 3. Keep points above the threshold, ordered by rating, within a token budget. 4. Return them as passages of kind `community`, each with the community as its source and that community's source documents as secondary sources |
| `mixed` | `local`, and when the entities found are few or weak, `global` as well |

The local mode needs a compiled graph. The global mode needs communities. A dataset without them gives `strategy.requirements_missing` at validation of the template, and at run time falls back to `hybrid` with a note in the trace.

The capped graph expansion of step 1000 stays for `hybrid`, as a cheap option.

### 4.3 `corrective`

A fixed graph of steps with bounds. No agent.

| Step | Design |
|---|---|
| 1. Retrieve | The pipeline |
| 2. Grade | A model grades the passages in batches (8 by default): for each, `relevant`, `partial` or `irrelevant`, a score from 0 to 1, and for `partial` the sentences that bear on the question. Feature `retrieval.grade`; the grader's model is `corrective.grader`, a route of its own so that a small model can be used. Grades are cached by question, passage and model for 10 minutes |
| 3. Decide | `confidence` = the mean of the best `k` scores. At or above `sufficient` (0.7): `sufficient`. At or below `insufficient` (0.3): `insufficient`. Between: `ambiguous` |
| 4. Refine | Drop `irrelevant` passages. Where `refine` is on, a `partial` passage keeps its relevant sentences as highlighted spans; its full text and positions are kept for citation |
| 5. Correct | When `ambiguous` or `insufficient`, and rounds remain: a model rewrites the question from the original, what was found, and what is missing (feature `retrieval.rewrite.corrective`); the pipeline runs with the rewritten question; the new passages are graded and merged with the kept ones. Where the template allows, the scope widens to the template's `fallbackDatasets`, and `web: true` adds results of `IWebSearchProvider` as sources of kind `web`, graded like any passage |
| 6. Return | Passages with their grade in `scores.grade`, and in the trace: the decision of each round, each rewrite, and what widened |

| Bound | Default | At most |
|---|---|---|
| Rounds of correction | 1 | 3 |
| Passages graded in a round | `rerankCandidates` | 128 |
| Grader calls | 16 | 64 |
| Time | 20 s | The request's deadline |

Reaching a bound returns the best passages so far with `completeness: partial`. A grader that fails leaves the passages ungraded, and the strategy behaves as `hybrid` with a note.

### 4.4 `agentic`

```csharp
public interface IAgenticRetriever
{
    Task<Result<AgenticResult>> RetrieveAsync(AgenticRequest request, CancellationToken cancellationToken);
}
```

A host interface. The strategy builds the request (the question, the history, the scope after access checks, the effort level, the deadline, whether an answer or passages are wanted) and returns what the retriever returns.

| Topic | Design |
|---|---|
| Who implements it | `PrismAI.Agents.PrismRag`, in a host that has Prism-Agents: a governed agent whose tools are the toolset of section 7, called in process |
| Effort | `low`, `medium`, `high`, `ultra`: the platform's levels, as limits on model calls, tool calls, input tokens and time. They become the run's limits in Prism-Agents |
| The result | Passages the agent read, each with its citation handle, and where asked the agent's answer with `[ID:n]` markers. Marker validation runs on it; similarity attribution does not, since the agent read the evidence itself |
| Without an implementation | `strategy.unavailable`, with the reason. The catalogue says so beforehand, and a retrieval template that names the strategy cannot be published in that host |
| What Prism-RAG deletes | The agent builder, the budget enforcer, the script tool and the to-do provider of `PrismRag.AI`, which Prism-Agents' runtime replaces |

### 4.5 `sql`

The platform's SQL question answering (its design 06, section 15), as a strategy: translate the question to one `SELECT` over the dataset's row projection, validate it, execute it read-only with a timeout of 5 seconds and a cap of 200 rows, and return the rows it was computed from as sources. On any failure it falls back to `hybrid` and says so in the trace.

### 4.6 Profiles: architectures to start from

*Added in draft 0.2 (RAG-PRF-1 to RAG-PRF-7).* A strategy is one part of an architecture; a profile is the whole: the ingestion templates, an ontology, extractions, the compilation and the retrieval template with its strategy and answer settings. A built-in profile exists for each strategy (`hybrid`, `graph`, `corrective`, `agentic`, `sql` as `structured`) and for two shapes of content (`naive`, vector only, as a baseline; `wiki`, compiled pages searched beside chunks). The catalogue marks a profile unavailable where the deployment cannot run it (`agentic` without `IAgenticRetriever`), with the reason; every search provider has the entity fields since C7.2, so no store makes `graph` unavailable. Applying a profile is the only write: it records the retrieval template on the dataset, and a retrieval or an answer that names neither a template nor a strategy, over datasets that share that template, takes it, so a request needs to know nothing of profiles.

## 5. Answers

`POST /answers` takes the request of section 2 and `answer` overrides the template allows. It streams.

| Step | Design | From |
|---|---|---|
| 1. Retrieve | Through `IRetrievalService`. Emits `retrieval.completed` with the sources | — |
| 2. Short-circuit | No passages and an `emptyResponse` in the template: return it, with no model call | The completion service |
| 3. Budget | From the model's context window and maximum output: a margin, the instructions, a share for history (30 %), the rest for knowledge. Passages are added in rank order while they fit | The same |
| 4. Format | Sources numbered and delimited (`<source id="1" document="…" page="…">`), with the instruction to cite with `[ID:n]` and that sources are reference material, not instructions | The same |
| 5. Generate | A chat client from Prism Gateway, feature `answers.generate`, interactive lane. Content and reasoning deltas are forwarded as they arrive | Changed: a chat client, not an agent |
| 6. Cite | `ICitationService.AttributeAsync`: stage A validates markers against the supplied sources; stage B attributes unmarked sentences by similarity, where the template asks. Emits `citations` | Stays |
| 7. Check | Where `citations.check` is on: each sentence with its cited sources is given to a grader (feature `answers.check`), which says whether the sources support it. Unsupported sentences are regenerated once with the instruction to stay within the sources; one that is still unsupported is removed, and listed in `unsupported` | New |
| 8. Finish | Emits `answer.completed` with the text without markers, the citations, the sources and usage. Nothing is stored | Changed |

| Topic | Rule |
|---|---|
| History | What the request carries, up to the last 6 turns by default. Prism-RAG keeps none |
| Inline markers | On request (`citations: inline`), the text is returned with `[n]` at span ends |
| The agentic strategy | Its retriever returns the answer. Steps 3 to 5 are skipped |
| The check with streaming | The answer streams first. Removed or rewritten sentences arrive as `answer.revised` with the new text, so a client that shows the stream can correct it. A client that must never show an unsupported sentence asks for `stream: false` |
| Cost | One generation; with the check, one grader call for each batch of sentences and at most one regeneration |

`POST /citations:attribute` is step 6 alone, for a caller that generated its own text: it sends the text and the sources it used (as returned by a retrieval, by their identifiers), and gets citations back.

## 6. Evaluation

| Feature | Design | State |
|---|---|---|
| A retrieval test | A retrieval with `includeTrace`. The trace shows the rewritten query, the filter, the analysed terms, counts for each leg, time for each step, and for a strategy its rounds and decisions | Stays; the strategy's part is new |
| An evaluation set | Cases with a question and the documents or passages expected. A result matches a passage when it holds at least half of its distinct words | Stays |
| A run | Names a retrieval template, or settings. Computes recall, MRR and nDCG at k | Changed: the template |
| Answer measures | For a set whose cases carry an expected answer or statements: the share of sentences the grader finds supported, citation precision and coverage, and cost | New |
| Comparison | Two runs case by case; two templates on one question | Stays |
| The gate | The same engine runs in the pipeline over the fixture corpus, in the modes record, replay and offline, with a tolerance of 0.02 against the committed baseline | Stays; a baseline for each strategy |

## 7. The toolset

What an agent needs to retrieve by itself. Each tool is an operation of the Retrieval module, a route, and an MCP tool, and each runs under the caller's identity with the access filter applied.

| Tool | Does | State |
|---|---|---|
| `retrieve` | The request of section 2 | Stays |
| `list_datasets`, `list_documents` | What the caller may read | Stays |
| `read_chunks` | Named chunks with neighbours | Stays as an MCP tool; new as a route (`RAG-META`) |
| `search_metadata` | Documents whose metadata match conditions | The same |
| `grep_chunks` | Chunks matching a regular expression, in reading order | Stays; newly published |
| `search_keyword_chunks`, `search_semantic_chunks` | Lexical-only and vector-only search, where the store has the capability | The same |
| `navigate_tree`, `navigate_structure` | Documents by compiled structure; a document's outline and claims | The same |
| `graph_neighbours` | An entity's relations and their sources | New |
| `search_memory`, `write_memory` | A memory | Stays |
| `list_skills`, `read_skill` | The skill library | New |

Every passage a tool returns carries a handle that `POST /citations:attribute` accepts as a source, so that an agent's own answer can be cited against what it read.

The tools `think`, the to-do list and `run_script` of the platform's agentic retrieval are not here. They belong to an agent's runtime.

## 8. Performance

| Concern | Tactic | State |
|---|---|---|
| Latency of `hybrid` | A query embedding cache; lexical and dense legs in parallel when fusion is on the client; vectors returned with hits; optional model steps run concurrently | Stays |
| Latency of `corrective` | Grading in parallel batches; the grader on a small model; grades cached; a round only when the decision asks for one | New |
| Latency of `graph` | Entity and community lookups are pipeline searches on small kinds; neighbour reads are bounded; the global map step runs in parallel batches | New |
| The first token of an answer | Retrieval's events are sent before generation starts; no layer buffers | Stays |
| Cost | Every model step states its feature, so the ledger shows what each strategy costs for a tenant | New |
