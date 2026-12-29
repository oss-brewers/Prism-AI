# Retrieval strategies

**Level:** Intermediate → Advanced · **Status:** Built (phase C5): `hybrid`, `graph`, `corrective`, `agentic` and `sql`. The measures of each strategy against `hybrid` under real models are recorded by C7.4; component tests that need PostgreSQL wait for Docker

## In short

Every question leaves Prism-RAG through one retrieval pipeline: the same scope, the same access checks, the same index generations, the same ranking. A **strategy** decides how that pipeline is used for one question:

| Strategy | Use it for | What it needs | Model calls beyond `hybrid` |
|---|---|---|---|
| `hybrid` | Plain RAG: most questions | Nothing beyond the search store | None (optional model steps: rewriting, keyword analysis, reranking) |
| `graph` | Questions about entities and how they relate, and, in global mode, about a whole corpus | A compiled graph; community reports for global mode | Local: none. Global: one call for each batch of community reports |
| `corrective` | Questions where a wrong passage costs more than a slower answer | A grader model; optionally a web search provider | A grading call for each batch of passages, and a rewrite for each correction round |
| `agentic` | Questions that need several searches and reading | A host that supplies an agentic retriever (`IAgenticRetriever`), such as Prism-Agents | The agent's run, within the limits of its effort level |
| `sql` | Questions over a table dataset | The rows of a table dataset | One translation of the question into a query |

A strategy is chosen by a request (`"strategy": "corrective"`) or by a retrieval template (`strategy: corrective`, with the strategy's settings in a section of that name). Without either, retrieval is `hybrid`. Each strategy works for `POST /rag/v1/retrieval` (passages) and for `POST /rag/v1/answers` (a cited answer) alike.

Every strategy is **bounded**: rounds, model calls, tokens and time each have a limit, and reaching one returns what there is, with `completeness` saying so. A strategy that cannot run its full method falls back to `hybrid` and says why in the trace. None of them stores anything about the question.

## Choosing one

A strategy is one part of a RAG architecture; a **profile** is the whole of one (ingestion, ontology, extraction, compilation and the retrieval template with its strategy), with a few parameters. There is a built-in profile for each strategy and for two shapes of content: `builtin/naive` (vector search only, a baseline) and `builtin/wiki` (compiled pages searched beside chunks). `POST /rag/v1/datasets/{id}:apply-profile` sets a dataset up from one and answers the retrieval template to ask with; see [Profiles and RAG architectures](templates-and-skills.md#profiles-and-rag-architectures), including what applying one does not do yet.

1. Start with `hybrid` (the profile `builtin/hybrid`). Measure it on an [evaluation set](retrieval-and-search.md#evaluation) of your own questions; `builtin/naive` gives a vector-only baseline to measure it against.
2. If answers cite the wrong passages, or the datasets often do not hold the answer, try `corrective` (`builtin/corrective`): it grades what it found and searches again when it is not enough.
3. If questions are about people, organisations, products, clauses and how they connect, compile a graph (the `builtin/graph` compilation template, under an [ontology](templates-and-skills.md#ontologies) of your domain) and use `graph` in `local` or `mixed` mode. For "what are the main themes across everything", use `global`.
4. If a question needs a plan and several lookups, and your host runs agents, use `agentic` (`builtin/agentic`).
5. For numbers in tables ("total spend by supplier in 2025"), put the table in a table dataset and use `sql` (`builtin/structured`).
6. If the answers are spread across many documents and a summary page would serve better than any one passage, compile a wiki (`builtin/wiki`) and search its pages beside the chunks.

`GET /rag/v1/catalog/strategies` lists the strategies of this deployment, each with the JSON Schema of its settings, what it requires, and, when it is not available, why. The evaluation run takes a `strategy` and a `template`, so two strategies can be compared on the same questions for quality and cost together.

## Asking with a strategy

Without a template, name the strategy and its settings in the request:

```json
POST /rag/v1/retrieval
{ "question": "What is the notice period for termination?",
  "datasets": ["0195…"],
  "strategy": "corrective",
  "strategySettings": { "rounds": 2, "sufficient": 0.75 },
  "settings": { "topN": 6 },
  "includeTrace": true }
```

With a template, the request names it and may only narrow it:

```yaml
template: prism.rag/1.0
kind: retrieval
name: contracts-kb
strategy: corrective
datasets: [supplier-contracts]
settings: { topN: 8, similarityThreshold: 0.25 }
corrective: { rounds: 1, sufficient: 0.7, insufficient: 0.3, web: false }
answer:
  model: route:answers
  citations: { markers: true, attribute: true, check: true }
  emptyResponse: "The contracts do not say."
```

```json
POST /rag/v1/answers
{ "question": "What is the notice period for termination?", "template": "contracts-kb" }
```

The response says which strategy answered (`strategy`), whether it finished (`completeness`), and who it answered for and whether document access lists were applied (`identity`). With `includeTrace`, `trace.strategy.rounds` lists each round: its query, how many passages were graded, the confidence and the decision.

## The built-in retrieval templates

Seven retrieval templates ship with every deployment, one for each built-in profile. A request names one with its version (`"template": "builtin/graph@1"`); a built-in reference without a version is not found. Each turns citation markers on. A request that names neither a template nor a strategy takes its datasets' retrieval template, which applying a profile records on a dataset ([what applying a profile sets up](templates-and-skills.md#what-applying-a-profile-sets-up)); without one, it runs `hybrid` with its own settings.

| Template | Strategy | What it sets |
|---|---|---|
| `builtin/naive@1` | `hybrid` | `topN` 6, `keywordWeight` 0 |
| `builtin/hybrid@1` | `hybrid` | `topN` 8 |
| `builtin/graph@1` | `graph` | `topN` 8; `graph: { mode: mixed, share: 0.5, depth: 1 }` |
| `builtin/corrective@1` | `corrective` | `topN` 8; `corrective: { maxRounds: 2, relevant: 0.7, irrelevant: 0.3, web: false }`; the answer's citation check on |
| `builtin/agentic@1` | `agentic` | `topN` 10; `agentic: { effort: medium }` |
| `builtin/structured@1` | `sql` | `topN` 8; `sql: { fallback: hybrid }` |
| `builtin/wiki@1` | `hybrid` | `topN` 8 |

**`builtin/naive`** is dense retrieval only. It runs the `hybrid` pipeline with the keyword similarity weight at 0, so relevance is the vector similarity alone, and has no reranker: the simplest RAG, worth keeping as the baseline that every other strategy must beat on your evaluation set.

**`builtin/wiki`** is `hybrid` with nothing of its own. It does its work through what the dataset holds: the `builtin/wiki` compilation template writes topic pages from the documents, each with its sources, and every page is a searchable record of kind `wiki`. Since `wiki` is among the kinds retrieval searches by default, a question finds the compiled pages and the chunks together, ranked as one list; a page cites the chunks it was written from. Without compiled pages it behaves as `builtin/hybrid` with `topN` 8. A dataset gets the pages when its pinned ingestion template names `builtin/wiki@1` in `stages.compile` ([Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md)).

**`builtin/corrective`** writes its settings under the names `maxRounds`, `relevant` and `irrelevant`; the strategy reads them as `rounds`, `sufficient` and `insufficient`. A template of your own may use either set of names.

**`builtin/graph`** sets `mode: mixed`, where the strategy's own default is `local`, and gives half the results to the graph (`share` 0.5, against a default of 0.4).

**`builtin/structured`** uses `sql`, which answers as `hybrid` when no dataset asked is a table dataset or the query fails, whatever `fallback` says.

## `hybrid`

The pipeline as it is: the question is embedded and searched by keywords and by meaning, the two are fused, features (tags, dataset priority) adjust the scores, an optional reranker rescores the best candidates, and the best `topN` are returned with their positions. Its settings are the retrieval settings of [Retrieval and search](retrieval-and-search.md). It has no settings of its own.

## `graph`

Uses the entity graph that the `graph` compiler built from the dataset's documents, in the vocabulary of the dataset's ontology.

| Mode | How it answers |
|---|---|
| `local` (default) | Finds the entities the question names, follows their relations to `depth`, and gathers the chunks those entities and relations came from. Each such chunk is scored half by its relevance to the question and half by the weight of the path that brought it, marked `via: entity` with the entity or relation in words. These are interleaved with ordinary `hybrid` results: `share` of the results come through the graph |
| `global` | Reads the community reports of the graph at `level`, asks the model to rate each batch of `mapBatch` reports against the question and pick the points that bear on it, and returns the best points as passages of kind `community`, within `maxTokens` |
| `mixed` | Runs `local`; when it found fewer than half of `entities`, or their mean relevance is below 0.3, it also runs `global` and returns the local passages followed by the points |

| Setting | Default | Range |
|---|---|---|
| `mode` | `local` | `local`, `global`, `mixed` |
| `entityTypes` | every type | Entity type names of the ontology |
| `entities` | 8 | 1 to 50 |
| `neighbours` | 10 | 1 to 100 relations followed from an entity |
| `depth` | 1 | 1 or 2 |
| `share` | 0.4 | 0 to 1 |
| `level` | 1 | 0 (finest) to 4 |
| `communities` | 20 | 1 to 100 reports read in global mode |
| `mapBatch` | 5 | 1 to 20 reports in one model call |
| `pointThreshold` | 0.3 | 0 to 1 |
| `maxTokens` | 8,000 | 500 to 64,000 |

The response carries `graph`: the entities and relations used, rebuilt from what the caller may read, so a description is never built from a document the caller may not see. Without a graph, or without communities for global mode, the strategy answers as `hybrid` with `completeness` partial at `requirements`. The graph itself is readable at `GET /rag/v1/datasets/{id}/graph/entities`, `…/neighbours`, `…/communities` and `…/community`, and through the tool `graph_neighbours`.

## `corrective`

Retrieves, grades every new passage against the original question with a grader model (`relevant`, `partial` or `irrelevant`, with a score), and computes a confidence: the mean of the best `k` scores. At or above `sufficient` it stops; at or below `insufficient` it may search the web, when allowed; in between, or below, it rewrites the query from what is missing and retrieves again, up to `rounds` correction rounds. The result drops irrelevant passages, highlights in partial ones the sentences the grader named, and orders by grade.

| Setting | Default | Range |
|---|---|---|
| `rounds` | 1 | 0 to 3 correction rounds after the first retrieval |
| `sufficient` | 0.7 | 0 to 1 |
| `insufficient` | 0.3 | 0 to 1 |
| `k` | 5 | 1 to 20 |
| `refine` | `true` | Highlight the helpful sentences of a partial passage |
| `gradeBatch` | 8 | 1 to 20 passages in one grading call |
| `grader` | the target of the feature `retrieval.strategy.corrective.grade` in `Prism:Rag:Models:Features`, else the default chat model | A model target |
| `web` | `false` | Search the web when the passages do not suffice; needs a web search provider |
| `maxGraderCalls` | 16 | 1 to 64 |
| `timeoutSeconds` | 20 | 1 to 120 |

Grades are cached by model, question and passage. A grader failure, a rewrite failure or a bound returns the passages so far: `corrective` never turns into an error because a model step failed. Web results are sources of kind `web` with their URL, graded like any passage. Its counters are `prism.rag.retrieval.corrections` (rounds, by decision) and `prism.rag.retrieval.grades` (passages, by grade).

## `agentic`

Hands the question, the caller and the datasets the caller may read to the host's agentic retriever, which plans, calls the [retrieval tools](tools-and-mcp.md) (each of which applies the caller's access), reads, and returns passages and, when asked, an answer of its own. Prism-RAG runs no agent itself: the strategy is available only in a host that registered `IAgenticRetriever` (`PrismRagBuilder.UseAgenticRetriever<T>()`; in the suite's host, Prism-Agents supplies it). Elsewhere a request for it, and the template validation of a template that names it (`TPL-633`), are refused with `strategy.unavailable` and the reason, and `GET /rag/v1/catalog/strategies` shows it as unavailable.

| Setting | Default | Meaning |
|---|---|---|
| `effort` | `medium` | The run's limits, which the retriever enforces: `low` (4 model calls, 6 tool calls, 40,000 input tokens, 45 s), `medium` (8, 16, 120,000, 2 min), `high` (16, 40, 400,000, 6 min), `ultra` (32, 100, 1,200,000, 15 min). The request's deadline caps the time |
| `webSearch` | `false` | Whether the agent may search the web |
| `answer` | `false` | Whether the agent answers as well; the answer service then keeps that answer and only checks its citation markers |

## `sql`

For a dataset of the Table kind, whose rows are projected into a relational table. The model translates the question into one `SELECT` over the rows; the statement is checked (no comment, no modifying or locking clause, no system function, no schema-qualified name, a row limit added) and run read-only with a 5-second timeout and at most 200 rows. The result is the first passage, of kind `table` with `via: sql`, as a Markdown table with its statement in the metadata, and the rows it was computed from follow as sources (at most 20). On any failure, or when no dataset asked is a table dataset, it answers as `hybrid` and says why.

## Completeness and the trace

`completeness` is `{ "partial": false, "bound": null }` when the strategy finished, and otherwise names the bound it stopped at:

| `completeness` | Meaning |
|---|---|
| Complete | The strategy finished its method |
| Partial, at `confidence` | Corrective rounds ran out before the passages sufficed |
| Partial, at `rounds`, `budget`, `deadline` | A bound stopped it; the passages so far are returned |
| Partial, at `requirements` | What the strategy needs is missing (no graph, no communities, no table dataset); it answered as `hybrid` |
| Partial, at `grader`, `rewrite`, `pipeline` | A step failed and the strategy stopped there |

Every model call a strategy makes states its feature (`retrieval.strategy.corrective.grade`, `retrieval.strategy.corrective.rewrite`, `retrieval.strategy.graph.map`, `retrieval.sql`), which Prism Gateway records in its ledger with the tenant, so the cost of a strategy is visible by feature. Its spans are `rag.retrieve` with one `rag.strategy.round` for each round.

## Related

- [Retrieval and search](retrieval-and-search.md) · [Answers and citations](answers-and-citations.md) · [Tools and the MCP server](tools-and-mcp.md) · [Templates and skills](templates-and-skills.md) · [Enrichment and knowledge compilation](enrichment-and-knowledge-compilation.md)
- Design: [retrieval strategies and answers](../../../design/design/07-retrieval-strategies-and-answers.md); low-level design [L08](../../../design/low-level-design/L08-retrieval-strategies-and-answers.md)
