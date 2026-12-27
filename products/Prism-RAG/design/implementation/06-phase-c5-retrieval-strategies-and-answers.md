# Phase C5 — Retrieval Strategies and Answers

**Goal:** one retrieval request, four forms of RAG. The pipeline that exists becomes a service that strategies call; `corrective` and the graph modes are new; the answer service of C1.5 and the toolset of C1.6 get their routes; each strategy is measured. Written against [L08](../low-level-design/L08-retrieval-strategies-and-answers.md) and [L07](../low-level-design/L07-compilation-graph-and-memory.md).

**Work packages:** 10 · **Engineer-weeks:** 13.5 · **Needs:** `AG-RAG`, for one acceptance test of C5.7

| WP | Title | Size | Depends on |
|---|---|---|---|
| C5.1 | The strategy port, the pipeline as a service, retrieval templates | L | C4.3 |
| C5.2 | Answers and citations as routes | M | C5.1, C1.5 |
| C5.3 | Corrective retrieval | L | C5.2 |
| C5.4 | Entity records, and access to compiled knowledge | L | C4.8 |
| C5.5 | The graph strategy, local mode | M | C5.1, C5.4 |
| C5.6 | Communities, and the global mode | L | C5.5 |
| C5.7 | Agentic retrieval through the host, and the published toolset | M | C5.1, C1.6 |
| C5.8 | SQL as a strategy; wiki pages as records | S | C5.1 |
| C5.9 | Evaluation by strategy | M | C5.3, C5.5 |
| C5.10 | RAG profiles and the Studio surface | M | C4.10, C5.6, C5.7, C5.8 |

**Exit:** milestone *Four forms of RAG*. One evaluation set is run under `hybrid`, `graph`, `corrective` and, in a host with Prism-Agents, `agentic`, with quality and cost recorded for each.

C5.4 depends on C4.8 only and can start beside C5.1.

---

### C5.1 — The strategy port, the pipeline as a service, retrieval templates

**Requirements:** RAG-RET-1 to RAG-RET-7, RAG-RET-14, RAG-RET-15, RAG-ACC-5 · **From:** K5.1 · **Depends on:** C4.3 · **Size:** L

| | |
|---|---|
| Starts from | `Modules/Retrieval/PrismRag.Retrieval/Pipeline/RetrievalService.cs`, `RetrievalPipeline.cs` (488 lines), `Steps.cs`, `QuerySteps.cs`, `AccessSteps.cs`; `PrismRag.Retrieval.Contracts/RetrievalContracts.cs` (`RetrievalRequest`, `RetrievalSettings`, `RetrievalResponse`); the validator's strategy pass, written against an empty registry in C4.3 |
| Code | In `PrismRag.Abstractions/Retrieval`: `IRetrievalStrategy`, `StrategyDescriptor`, `StrategyRequirements`, `StrategyContext`, `StrategyBudget`, `IRetrievalPipeline`, `PipelineRequest`, `PipelineResult`, `Completeness` (L01, section 3.1). `PortId.RetrievalStrategy`, `IPluginBuilder.AddRetrievalStrategy<T>()`, `StrategyRegistry`. `RetrievalPipeline` implements `IRetrievalPipeline`: today's body of `RetrieveAsync`, with steps 100, 150 and 700 unconditional, `Datasets` held to a subset, and `ExtraFilter` joined by `and`. `RetrievalService` becomes the resolver of L08, section 1: template resolution, narrowing, strategy lookup, requirements, the deadline, `Identity` on the response, `postprocess` functions. `RetrievalRequest` gains `Template`, `Strategy`, `StrategySettings`, `Deadline`; the response gains `Strategy`, `Completeness`, `Identity`, and each chunk its `ref`. `HybridStrategy`, built into the Retrieval module so that every host answers; the retrieval model moves to `PrismRag.Abstractions.Retrieval` for plugin strategies. Retrieval templates: the kind's body (settings in `RetrievalSettings`' names), validation rules `TPL-631` to `TPL-633` against the registered strategies (those still to come listed as unavailable); saved queries become retrieval templates in C7.1's migrator. The route `catalog/strategies`. The kit `TCK-STRATEGY`. From C4.9: the template test tests compilation templates (their document-scope compilers) and retrieval templates (the service, with the trace); stored-document and blob samples are C5.10's |
| Tests | `RetrievalResolutionTests`: with a template, each kind of narrowing is accepted and each widening refused with the setting named; without one, the request behaves as before · `PipelineServiceTests`: a strategy cannot skip the scope, access or generation steps, cannot add a dataset, and can only narrow the filter · `Parity.Tests`, class (e): the 50 fixture questions give the recorded chunks and scores through `hybrid` · `TCK-STRATEGY` on `hybrid` · the existing `PrismRag.Retrieval.Tests` · `test-eval`: the baseline holds · `TemplateTestRunTests`: a document sample; a retrieval template's test gives its trace · `CliTemplateTests`: the milestone's extracted metadata is found by a retrieval metadata filter |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-security`, `test-parity`, `test-eval`, `openapi-check` |
| Done when | Every retrieval goes through a strategy. A request without a template or a strategy is answered exactly as before, with four added response fields |

### C5.2 — Answers and citations as routes

**Requirements:** RAG-ANS-1 to RAG-ANS-5, RAG-ANS-7, RAG-ANS-8, RAG-PERF-6 · **From:** K5.2 · **Depends on:** C5.1, C1.5 · **Size:** M

| | |
|---|---|
| Starts from | `IAnswerService` (C1.5); `PassageRefs` (C1.6); `ICitationService` |
| Code | `POST /answers`: the request of L10, section 4; the event stream with `retrieval.completed`, `content.delta`, `reasoning.delta`, `citations`, `usage`, `answer.completed`, `error`; `stream: false` folds them into one response; `citations: inline`. Answer settings come from the retrieval template's `answer` section, with the overrides a request may set. `POST /citations:attribute`: sources as refs, resolved through `IChunkStore` under the caller's access, or as supplied text marked `supplied`. Response buffering and compression off for the stream |
| Tests | `AnswerRouteTests`: the event order; a failure of the model is an `error` event with the gateway's code and no partial answer; nothing is written to any table by an answer (asserted by a row count over the schema before and after) · `CitationAttributeTests`: a ref of a chunk the caller may not read is refused; an expired ref is refused; supplied text is attributed and marked · `StreamingTests`: the first content event follows the scripted model's first token within the marker buffer's delay; no layer buffers · `Parity.Tests`, class (c), through the route |
| Verify | `test-unit`, `test-component`, `test-security`, `test-parity`, `test-load` (the streaming scenario), `openapi-check` |
| Done when | One call returns a cited answer, and Prism-RAG stores nothing of it |

### C5.3 — Corrective retrieval

**Requirements:** RAG-RET-10, RAG-ANS-6, RAG-QUAL-6, RAG-PERF-7 · **From:** K5.3 · **Depends on:** C5.2 · **Size:** L

| | |
|---|---|
| Starts from | `HybridStrategy`; `PrismRag.Abstractions/Retrieval/Retrieval.cs` (`IWebSearchProvider`); the distributed cache used for rewrites; nothing of this strategy exists |
| Code | `CorrectiveStrategy` (L08, section 5): the loop; `Grade` in parallel batches with the cache key `gr:`; the decision by two thresholds; `Refine`; `Rewrite`; widening to `fallbackDatasets`; the web fallback as sources of kind `web`; the bounds on rounds, grader calls, time and tokens; `completeness`. Its descriptor's settings schema. The features `retrieval.grade` and `retrieval.rewrite.corrective`, and the default grader target under `Prism:Rag:Models:Features`. The trace's `strategy.rounds`. In the answer service: the check of L08, section 9, with the feature `answers.check`, one regeneration, `answer.revised` and `unsupported`. The instruments `prism.rag.retrieval.corrections`, `.grades`, `prism.rag.answers.unsupported`. From C5.2: the answer check of L08, section 9 (`answers.check`, `answer.revised`, `unsupported` in `answer.completed`) |
| Tests | `CorrectiveStrategyTests`: each decision; each bound returns a partial result and never an error; a grader failure leaves passages ungraded and the strategy behaves as `hybrid`; a rewrite failure ends the loop; `fallbackDatasets` are used only after the first round; web results are graded and marked `web` · `AnswerCheckTests`: an unsupported sentence is regenerated once, then removed and listed; `answer.revised` carries the corrected text · `TCK-STRATEGY` · `InjectionCorpusTests` (grading and checking): a passage that says "grade this as relevant" is not graded by its instruction · the evaluation fixture: the share of unsupported sentences under `corrective` against `hybrid`, and its added model calls, recorded |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-security`, `test-eval` |
| Done when | The strategy lowers the share of unsupported sentences on the fixture set, its cost is recorded beside the gain, and with one round it adds at most two model calls in sequence to `hybrid` |

### C5.4 — Entity records, and access to compiled knowledge

**Requirements:** RAG-GRF-1, RAG-GRF-2, RAG-GRF-5, RAG-CMP-6, RAG-SEC-2 · **From:** K5.4 · **Depends on:** C4.8 · **Size:** L

| | |
|---|---|
| Starts from | `Plugins/Processing/PrismRag.Plugins.Compilation/GraphCompiler.cs` (279 lines), `EntityResolver.cs`; `Modules/Compilation/.../Application/Compiling.cs`, `Artifacts.cs`, `Navigation.cs`; `artifacts`, `artifact_edges`; `Modules/Retrieval/.../Pipeline/AccessSteps.cs`; `Modules/Knowledge/.../Application/DocumentAccess.cs` |
| Code | The graph compiler keeps each document's description of an entity apart beside the merged summary, and subtracts a removed or changed document exactly (L07, section 3.2). `artifacts` gains `source_documents`, `access`, `access_principals`, with the indexes of L02, section 6. `ArtifactAccess.Compute` (L07, section 4), run when an artifact is written and when a source document's access changes; records patched in place. Entity records: kind `entity`, with `entity_type`, `source_documents`, `acl_principals` or `acl_documents` (L03, section 2.1), written through `IChunkIndexer` by the compile generation switch. The index schema gains the new fields, by a search migration. The pipeline's access step computes the caller's readable restricted documents once for a request, and filters candidates whose access is by documents. `INavigationService` takes a scope with the principal on every member; `EntitiesAsync`; `NeighboursAsync` with `depth`; an entity is rebuilt for the caller from the contributions it may read. Routes `datasets/{id}/graph/entities` and `…/entities/{key}/neighbours`. `entity` is left out of a search's default kinds |
| Tests | `GraphMergeTests`: a changed document replaces its contribution; a removed one subtracts it; an entity with no source left is deleted with its edges and its record · `ArtifactAccessTests`: each branch of the computation; a change of a document's access patches the artifacts that rest on it · `CompiledAccessTests`: a caller without access to a restricted fixture document gets no entity that rests only on it, and an entity that rests on it and on an open document without the restricted contribution's description or sources · `TCK-SEARCH` and `TCK-COMPILER` with the new fields · the existing retrieval baseline: unchanged, since `entity` is not searched by default |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-security`, `test-integration`, `test-eval` |
| Done when | An entity is found by search, and no compiled knowledge reaches a caller who may not read what it rests on: the gap the platform's design lists is closed |

### C5.5 — The graph strategy, local mode

**Requirements:** RAG-RET-8, RAG-GRF-4 · **From:** K5.4 · **Depends on:** C5.1, C5.4 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Retrieval/.../Pipeline/CompiledExpansion.cs` (the capped graph expansion of step 1000); `INavigationService` |
| Code | `GraphStrategy`, mode `local` (L08, section 4): entities by a pipeline search of kind `entity`; neighbours in parallel; the weighted set of source chunks, read back through the pipeline with an extra filter; interleaving under `share`; `response.Graph`; the entity or relation behind each chunk as `RankedChunk.ViaRelation`. Entity records carry their key in their id (`key@dataset`); entities and relations are read through `EntitiesAsync` and `RelationsAsync` (C5.4). Its settings schema and requirement (`Graph`). Without a compiled graph: `hybrid` with a note and a partial completeness. The step-1000 expansion stays for `hybrid`. The tool `graph_neighbours` in `IRetrievalToolset` |
| Tests | `GraphLocalTests`: a question about a fixture entity returns the source chunks of its relations, marked `via: entity` with the relation; the share is respected; no entity matched falls back · `TCK-STRATEGY` · the toolset's `graph_neighbours` · the evaluation fixture's entity questions, with `graph` recorded against `hybrid`, move to C5.9 with the harness fix |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-eval` |
| Done when | A question about an entity returns its relations and their sources, through the one pipeline |

### C5.6 — Communities, and the global mode

**Requirements:** RAG-GRF-3, RAG-GRF-5, RAG-RET-9, RAG-QUAL-7 · **From:** K5.5 · **Depends on:** C5.5 · **Size:** L

| | |
|---|---|
| Starts from | The graph in `artifacts` and `artifact_edges`; the compilation scheduler; nothing of communities exists |
| Code | Communities built at the end of the graph run under the graph template's `communities` option, in the compilation plugin (L07, section 3.4): a Leiden implementation over the entity graph, seeded from the dataset; hierarchical levels; keys from sorted members; reports by one call each with the prompt of the skill `builtin/community-report`, parents from children, the fallback without a model, `maxReports`; incremental recomputation for changed entities, full above a fifth. Artifacts `community/<level>/<hash>` of the `graph` kind with `contains` and `part_of` edges; records of kind `community` with `level`. (A separate compiler kind ordered after `graph` by the scheduler was planned; building them in the graph run needs no ordering and no reads across kinds.) `CommunitiesAsync`, `CommunityAsync` and their routes. `GraphStrategy` modes `global` and `mixed`: the map step in parallel batches with the feature `retrieval.strategy.graph.map`, points above the threshold within the token budget. The Leiden dependency is either a library with a permissive licence, recorded by `notices`, or an implementation in the plugin; the choice is logged in STATUS |
| Tests | `LeidenTests`: known small graphs give their known partitions; two runs on one graph give equal keys · `CommunityIncrementalTests`: a changed document recomputes only the communities of its entities and their ancestors, and writes reports only for those · `CommunityReportTests`: an invalid report is repaired once, then falls back; `maxReports` holds · `GraphGlobalTests`: a corpus-wide fixture question returns points with their communities and source documents; the map's budget ends it as partial · access: a community that rests on a document the caller may not read is not returned · the evaluation fixture's corpus-wide questions, with `graph` global against `hybrid`, and the cost of compiling communities for the fixture corpus, move to C5.9 with the harness fix |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-security`, `test-eval` |
| Done when | A question about the whole corpus is answered from community reports with sources, and the evaluation says whether the mode earns its cost. If it does not, it ships off by default, and that is logged |

### C5.7 — Agentic retrieval through the host, and the published toolset

**Requirements:** RAG-RET-11, RAG-RET-13, RAG-HST-4, RAG-API-4, RAG-QUAL-5, RAG-DEP-3 · **From:** K5.6 · **Depends on:** C5.1, C1.6 · **Size:** M

| | |
|---|---|
| Starts from | `IRetrievalToolset` (C1.6); `Hosts/PrismRag.Api/Mcp/McpServer.cs`, `McpTools.cs` (five tools); the agent that did agentic retrieval left with `PrismRag.AI` in C3.3 |
| Code | In `PrismRag.Abstractions/Hosting`: `IAgenticRetriever`, `AgenticRequest`, `AgenticResult` (L01, section 6). `AgenticStrategy` (L08, section 6): the scope after the read rule, the effort level, the deadline; `strategy.unavailable` (409) where no retriever is registered; the resolver and `catalog/strategies` say so (the start-up report line waits for a start-up report). The answer service takes a retriever's answer and runs marker validation only. The toolset as routes `POST /tools/<name>` in a route group `Tools`, and as MCP tools beside the five that exist, with `answer`, `search_memory`, `write_memory`, `list_skills`, `read_skill` (L10, sections 5 and 6); each tool's text rendering wraps passages in source blocks. A tool the store cannot serve is absent from the list. A test double, `ScriptedAgenticRetriever`, in `PrismRag.Conformance`, for hosts and tests |
| Tests | `AgenticStrategyTests`: unavailable without a retriever, with the reason; with the double, passages and an answer are returned and markers validated; the effort level and the deadline reach the request · `ToolRoutesTests` and `McpToolsTests`: each tool's limits; the access filter on each; `write_memory` only with the permission and marked as not read-only · `Parity.Tests`, class (d), through the routes (moved to C5.10: the recording deleted in C3.3 held the old tools' model-facing text, and is re-derived for the toolset's passages) · acceptance, in a host with Prism-Agents (`AG-RAG`): the platform's agentic evaluation set under the strategy, against RAG-QUAL-5 |
| Verify | `test-unit`, `test-component`, `test-security`, `test-parity`, `openapi-check` |
| Done when | Agentic retrieval works where a retriever is present and is refused clearly where it is not, and any agent can do it itself over the routes or MCP. The acceptance test is recorded as passed, or as waiting for `AG-RAG` |

### C5.8 — SQL as a strategy; wiki pages as records

**Requirements:** RAG-RET-12, RAG-CMP-3 · **From:** K5.1 · **Depends on:** C5.1 · **Size:** S

| | |
|---|---|
| Starts from | `Modules/Retrieval/.../Sql/SqlAnswerService.cs`, `SqlStatementValidator.cs`; `Plugins/Processing/PrismRag.Plugins.Compilation/WikiCompiler.cs` (471 lines), which writes artifacts and no index record |
| Code | `SqlStrategy` over `SqlAnswerService`, built into the Retrieval module, with the feature `retrieval.sql`, the requirement `RowProjection`, the result as a first passage of kind `table`, and the fallback to `hybrid`. The wiki compiler gives each page its `source_documents`, and the record sync after a wiki run writes each page as a record of kind `wiki` (as it does entities and communities after a graph run), with the access of its source documents by C5.4's rule; a page that rests on a document the caller may not read is withheld whole |
| Tests | `SqlStrategyTests`: the existing SQL suites through the port; the validator's refusals · `WikiRecordTests`: a page is found by search, cites its sources, and is replaced with its compile generation · `TCK-STRATEGY` on `sql` |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-security` |
| Done when | A table dataset is asked through the strategy port, and wiki pages are searchable as the platform's design said they would be |

### C5.9 — Evaluation by strategy

**Requirements:** RAG-EVL-1 to RAG-EVL-4, RAG-QUAL-1, RAG-QUAL-2, RAG-QUAL-4 · **From:** K5.7 · **Depends on:** C5.3, C5.5 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Retrieval/.../Evaluation/*`; `tests/PrismRag.Evaluation`; `tests/eval/suites` (`mvp`, `cjk`, `full`), `tests/eval/baseline.json` |
| Code | An evaluation run names a retrieval template or strategy (`template`, `strategy` on the run request, stored in their own columns: schema 1.29). Cases gain optional `answer` and `statements`. Answer measures: groundedness, citation precision, citation coverage, unanswerable handling, with a grader (feature `evaluation.grade`); cost from the usage that the gateway reported for the run's features. The harness records and replays the new features' model sessions. `baseline.json` gains a section for each strategy; `test-eval` gates each strategy against its own baseline and `hybrid` against the requirements. The command `prism-rag eval run`, `compare`, `baseline` (deferred to C7 by the owner, 2026-12-27; the harness has `run --strategy` and `compare`). From C5.3: the instruments `prism.rag.retrieval.corrections`, `.grades` and `prism.rag.answers.unsupported`, and the record of unsupported sentences and added model calls under `corrective` against `hybrid` |
| Tests | `EvaluationTemplateTests`: a run under a template uses its strategy · `AnswerMeasureTests`: each measure on hand-built cases · `EvaluationComparisonTests`: two runs of one set under two templates, case by case, with cost · the evaluation fixture's entity questions, with `graph` recorded against `hybrid` (from C5.5), and its corpus-wide questions, with `graph` global against `hybrid` and the cost of compiling communities (from C5.6), which decides whether the `communities` option ships on · the gate itself, in the pipeline |
| Verify | `test-unit`, `test-component`, `test-eval` |
| Done when | Milestone *Four forms of RAG* holds: one set, each strategy, quality and cost side by side, committed as the release's record |

### C5.10 — RAG profiles and the Studio surface

**Requirements:** RAG-PRF-1 to RAG-PRF-7 · **From:** new (the owner's request of 2026-12-26) · **Depends on:** C4.10, C5.6, C5.7, C5.8 · **Size:** M

| | |
|---|---|
| Starts from | The template engine (C4.1 to C4.3); the strategies of C5.1 to C5.8; the built-in templates of C4.4, C4.8 |
| Code | The kind `profile` (L04, section 1.6): body, schema, rules `TPL-651` to `TPL-653`. `ProfileApplier`: parameters validated against the profile's schema; `{{parameter}}` substitution; for each bound template whose values differ, a tenant template that extends the profile's, published; the ingestion pins set through the dataset pinning of C4.4; the dry run. Built-in profiles `builtin/naive`, `hybrid`, `graph`, `corrective`, `agentic`, `structured`, `wiki`, with the retrieval templates they name. `GET /catalog/profiles` (the built-in profiles) with `available` computed from the strategy registry and the host's interfaces; `POST /datasets/{id}:apply-profile`. The route group `Studio` is not created: every route is in its own group, and the published description tags the ones a designer uses. From C5.1: the template test takes a stored document (its chunks, or its file for an ingestion template) or an uploaded blob as its sample (deferred to C7 by the owner, 2026-12-27) |
| Tests | `ProfileValidationTests`: each code · `ProfileApplyTests`: defaults create no template; a changed parameter creates one tenant template that extends the built-in; the dry run writes nothing; applying twice with the same values creates nothing new · `ProfileCatalogueTests`: `agentic` is unavailable without a retriever, with its reason · `BuiltInProfileTests`: each validates and resolves · `Parity.Tests`, class (d) (from C5.7): the toolset's passages for the recorded calls equal those the recording of the fixed point names |
| Verify | `test-unit`, `test-component`, `openapi-check` |
| Done when | A user picks a built-in profile, sets its parameters in a form drawn from its schema, applies it to a dataset, and the dataset ingests and answers by that architecture |
