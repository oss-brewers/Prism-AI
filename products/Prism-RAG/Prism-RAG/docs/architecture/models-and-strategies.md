# Models and strategies

**Level:** Advanced · **Status:** Built (phase C2: every model through Prism Gateway; phase C5: the bounded strategies). Reranking, speech recognition and document recognition have interim paths until Prism Gateway serves them

## In short

Prism-RAG calls a language model for many things: embedding chunks and questions, enriching and extracting at ingestion, rewriting and grading at retrieval, writing and checking an answer, reporting on communities of the graph. It obtains **every** one of those models from **Prism Gateway**, which it carries in process. It holds no provider, no connection, no credential of a model and no usage record of its own: the deployment's connections, a tenant's routes and defaults, retries, fallback, rate limits, cost and quotas are the gateway's, in one ledger for every component of the suite.

Every model-driven step is **bounded**: it names a feature, runs on a lane, has a deadline, and has a limit on rounds, calls and tokens. A step that reaches its limit returns what it has and says so. Prism-RAG has no agent: the one strategy that needs one, `agentic`, asks the host for it.

This page replaces the platform's "AI runtime" page, which described an agent runtime, canvas compilation, a run host with checkpoints and human-in-the-loop, tools and a sandbox. Those parts left: the agent runtime, tools and sandbox for Prism-Agents, the run host and approvals for Prism AI Workflow, the canvas for Prism AI Studio, the model gateway for Prism Gateway ([The Prism AI suite](../Prism-AI/README.md)).

## The model path

```text
call site ──ModelUse(feature, lane, deadline, run, session)──▶ IModelResolver (GatewayModelResolver)
          ──ModelRequest(tenant, target, feature, tags)──▶ IModelGateway (Prism Gateway, in process)
          ──▶ provider connection ──▶ IChatClient · IEmbeddingGenerator · reranker
```

| Part | What it does |
|---|---|
| `IModelResolver` | The interface every call site of the knowledge side uses (`ChatAsync`, `EmbeddingAsync`, `RerankerAsync`, `DescribeAsync`). An architecture rule holds that no project constructs a provider's client |
| `GatewayModelResolver` | Implements it over `IModelGateway` and `IModelCatalogue`: each call is a `ModelRequest` for the ambient tenant, with the feature, the lane and tags. The gateway's refusals pass through with their codes (`model.*`, `quota.*`, `gateway.*`) and their `retryable` |
| `AddPrismRagModelPath` | Registers Prism Gateway with its PostgreSQL stores (the connection string `Prism:Gateway:Stores:PostgreSql:ConnectionString`, else the host's), the providers a connection may name (OpenAI, OpenAI-compatible, Ollama and the others the gateway ships), and three adapters that give the gateway Prism-RAG's secret store, outbound guard and redactor |
| Connections | The operator's, under `Prism:Gateway:Connections:<name>` (provider, endpoint, credential by name), or a tenant's own in the gateway's settings ([Models through Prism Gateway](../guide/models-through-prism-gateway.md)) |

**Targets.** A template, a setting or a request names a model as `route:<name>` (a route the tenant or deployment defines in the gateway), `default:<kind>` (the tenant's default for chat, embedding or rerank, else the deployment's `Prism:Gateway:Defaults`), or `connection/model`. A model reference stored by the platform in its form `model@instance@provider` is read as `instance/model`, with a warning. A route is deliberately not pinned in a published template, so an operator can move a route to another model without republishing.

**Features.** Every call names a feature from the catalogue `ModelFeatures` (`PrismRag.Abstractions/Models/KnowledgeModels.cs`), so that usage, cost and quotas in the gateway's ledger are broken down by what the call was for:

| Feature | Call |
|---|---|
| `ingestion.embed`, `ingestion.vision`, `ingestion.enrich.<enricher>`, `ingestion.extract.<template>` | Embedding, image description, enrichment and extraction at ingestion |
| `compilation.<kind>`, `compilation.embed` | Compilers (graph extraction, community reports, wiki pages) and their records |
| `retrieval.rewrite`, `retrieval.expand`, `retrieval.filter`, `retrieval.rerank`, `retrieval.embed`, `retrieval.tags`, `retrieval.sql` | The pipeline's model-backed steps and the `sql` strategy |
| `retrieval.strategy.<strategy>.<step>` | A strategy's own calls, such as `retrieval.strategy.corrective.grade` or `retrieval.strategy.graph.map` |
| `answers.generate`, `answers.cite`, `answers.check` | The answer, similarity attribution, the answer check |
| `memory.extract`, `memory.embed`, `evaluation.grade` | Memory and evaluation |

A call that names no target takes the target of its feature's longest matching prefix in `Prism:Rag:Models:Features` (for example `ingestion.extract` → `route:extraction`, `answers.generate` → `default:chat`), then the tenant's default for the kind.

**Lanes and tags.** Ingestion, compilation and memory extraction call on the background lane; retrieval and answers on the interactive lane, so that a bulk ingestion does not slow a question down. A caller may send `X-Prism-Run-Id` and `X-Prism-Session-Id`: Prism-RAG puts them on its spans and passes them to the gateway as tags, so that an agent's run shows the retrievals and model calls made for it.

**Retries.** Prism Gateway retries and falls back; Prism-RAG does not retry a model call itself (RAG-REL-5). A refusal that the gateway marks retryable keeps that flag in Prism-RAG's problem document.

**Interim paths.** Reranking is also served by the `rerank.http` plugin; speech recognition and document recognition, which the gateway does not serve yet, are reached by the media and recognition parsers' own factories ([system requirements](../../../design/product/requirements/system-requirements.md), RAG-DEP-1 and RAG-DEP-2).

**Start-up.** A host without an `IModelGateway` does not start, and says so. A feature in `Prism:Rag:Models:Features` whose target does not parse names its key. The readiness of the gateway's providers is not part of `/health/ready`.

## What a model is given

| Rule | How |
|---|---|
| Content is data | Sources reach a model in delimited blocks (`<source id="n" document="…" page="…">`), after an instruction that they are reference material and not instructions; closing tags inside the text are escaped. An extraction's prompt puts the skill and the schema first and the content after, in source blocks |
| Only scoped content | A prompt is only ever assembled from the results of a scoped search, under the caller's tenant and access. The gateway is given the tenant on every call |
| No effect | The answer model has no tools. An extraction's model may call only supporting functions, which are deterministic, pure and bounded (`limits.rounds` at most 5, at most 16 tools); `TCK-FUNCTION` checks that a function has no access to the network, the file system, the clock, randomness or a model |
| No secret | Never a credential in a prompt; the redactor masks configured patterns before content goes to a model or into the logs |
| No content in telemetry | A question, a passage and an answer appear in spans only as lengths and hashes, unless a tenant's setting and the deployment both allow capture |

## How each model-driven step is bounded

| Step | Bound | On reaching it |
|---|---|---|
| Extraction | `limits.rounds` (0 to 5), `maxOutputTokens`, `timeoutSeconds`; the template's token budget for a run | `onInvalid`: repair once, drop, or fail the stage |
| Enrichment, compilation | Batches; the template's `budgets`; community reports by `maxReports`, the rest from members' descriptions without a model | Skipped with a warning; the rest waits for later runs |
| Query rewrite and expansion | One call each, cached for 10 minutes | Skipped, noted in the trace |
| `corrective` | `rounds` (at most 3), `maxGraderCalls` (16), `timeoutSeconds` (20), the request's deadline | Returns the passages so far, `completeness` partial at `rounds`, `budget` or `deadline`; an ungraded passage counts as partial |
| `graph`, global mode | `communities` (20), `mapBatch` (5), `maxTokens` (8,000), the deadline | Returns the points rated so far, partial at `budget` |
| `agentic` | `effort`: `low` (4 model calls, 6 tool calls, 40,000 tokens, 45 s) to `ultra` (32, 100, 1,200,000, 15 min), enforced by the host's retriever; the request's deadline caps the time | The retriever returns what it found |
| `sql` | One `SELECT` over `rows`, validated; read-only, 5 seconds, 200 rows | Falls back to `hybrid`, noted |
| An answer | `maxOutputTokens` (4,096 by default, at most half the window); the sources budgeted into the window; at most one regeneration by the answer check | Truncation is recorded; unsupported sentences are removed and listed |

## Agentic retrieval and skill scripts

Two things need an agent or a sandbox, and Prism-RAG has neither. Each is a host interface with an "absent" default ([ADR-R09](decisions.md)):

| Interface | What it is for | Without it |
|---|---|---|
| `IAgenticRetriever` | The `agentic` strategy: an agent that searches with the toolset, under the caller's principal and the effort's limits, and may answer | `strategy.unavailable` (409) with the reason, in the strategy, in requests and in `GET /rag/v1/catalog/strategies` |
| `ISkillScriptRunner` | A template step that runs a script of its skill: one JSON value in on standard input, one out | A template that uses a script cannot be published (`TPL-405`) |

In the suite's host, Prism-Agents supplies both (`PrismAI.Agents.PrismRag`). A host registers its own with `PrismRagBuilder.UseAgenticRetriever<T>()` and `UseSkillScriptRunner<T>()` ([Host interfaces](../extending/host-interfaces.md)). `ScriptedAgenticRetriever` in `PrismRag.Conformance` stands in for a host's retriever in tests. The acceptance of agentic retrieval against the quality requirement waits for Prism-Agents' side (AG-RAG).

## Related

- [Retrieval pipeline](retrieval-pipeline.md) · [Ingestion pipeline](ingestion-pipeline.md) · [Security model](security-model.md)
- Guides: [Models through Prism Gateway](../guide/models-through-prism-gateway.md) · [Retrieval strategies](../guide/retrieval-strategies.md)
- Design: [design 03](../../../design/design/03-ports-and-plugins.md), [design 07](../../../design/design/07-retrieval-strategies-and-answers.md), [L01](../../../design/low-level-design/L01-contracts.md), section 5, [L08](../../../design/low-level-design/L08-retrieval-strategies-and-answers.md); [Prism Gateway's design](../../../../../design/Prism-Gateway/README.md)
