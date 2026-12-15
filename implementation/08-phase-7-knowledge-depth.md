# Phase 7 — Knowledge Depth

**Goal.** Deeper answers: an agentic retrieval mode that investigates before answering, knowledge compilation into structured artifacts, memory across conversations, and search apps.

**Milestone.** M8 (with Phase 8) — **R4**. **Effort.** ≈ 32 engineer-weeks.

**Entry criteria.** Phases 5 and 6 complete.

**Exit criteria.**

1. Journey J6 passes end to end; NFR-QUAL-009 (agentic multi-hop gain ≥ 0.15) holds on the evaluation suite.
2. Each compilation template produces structurally valid artifacts on the fixture corpus with groundedness ≥ 0.85, and dataset-level compilation never delays document availability.
3. A fact stated in one session is recalled in another through memory, with per-user isolation when configured.
4. Search apps return grouped results with optional cited summary, related searches and mind map.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 7.1 | Agentic retrieval tools | L | 5.10, 6.8 |
| 7.2 | Agentic retrieval agent and chat integration | L | 7.1 |
| 7.3 | Compilation framework, templates and scheduler | XL | 6.13 |
| 7.4 | Compilers: tree, page index, mind map | L | 7.3 |
| 7.5 | Compilers: graph and timeline | L | 7.3 |
| 7.6 | Compilers: wiki and skills | XL | 7.4, 7.5 |
| 7.7 | Artifact APIs, retrieval integration and UI | L | 7.4–7.6 |
| 7.8 | Memory | XL | 6.6 |
| 7.9 | Search apps | L | 5.10 |
| 7.10 | Tag sets, auto-tagging and SQL question answering | L | 5.8, 5.9 |
| 7.11 | Remaining chat features and phase checks | M | all |

---

### WP-7.1 — Agentic retrieval tools

**Requirements:** FR-RET-018, 050 (tools); design 06 §14.1 · **Size:** L

**Code** — `PrismRag.Plugins.Tools.Retrieval`, `PrismRag.Retrieval`

| Type | Responsibility |
|---|---|
| `IChunkReader` (Retrieval contract) | Regex search (store capability or bounded-scan fallback, cap 30), lexical-only search, vector-only search, ordered chunk listing with neighbours, document chunk totals |
| `GrepChunksTool`, `SearchKeywordChunksTool`, `SearchSemanticChunksTool`, `SearchMetadataTool`, `ListChunksTool` | `AIFunction`s with the parameter shapes of design 06 §14.1; each returned passage carries a `ref` registered in the citation registry; `doc_scope` validated against accessible documents |
| `ThinkTool`, `RunScriptTool` | No-op planner; script-only interpreter with statement, time and memory limits and console capture |
| `ToolOutputFormatter` | Compact, model-readable output with reference handles; never exposes internal identifiers beyond opaque handles: documents as `d1`, `d2`…, which `doc_scope` and `doc_id` take, and passages as their `ref` numbers, which `chunk_ids` takes |
| `AgenticToolsetBuilder` | Offers lexical and semantic tools only when the search store declares the capability; navigation tools only when artifacts exist; web search only when enabled for the turn. Its contract, `IAgenticToolsetBuilder`, and `IAgenticNavigationTools` are in `PrismRag.AI` |
| `AgenticRetrievalToolProvider` | The same tools for Agent nodes, with the datasets in their settings; `TCK-TOOL` runs over it |

**Tests** — `PrismRag.Plugins.Tools.Tests`, `PrismRag.Retrieval.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ChunkReaderTests` | Component (over the in-memory store with each capability masked; the stores' legs are proven by `TCK-SEARCH`) | regex results in reading order capped at 30 · scan fallback respects the budget · lexical-only ignores vectors · vector-only ignores terms · neighbours returned in order and de-duplicated · scope and generation guard applied |
| `AgenticToolTests` | Unit | argument validation (1–5 queries, 1–20 chunk ids) · invalid regex → explanatory tool result, not an exception · `doc_scope` outside access rejected · references registered |
| `RunScriptToolTests` | Unit, Security | arithmetic and JSON processing work · no host object or network reachable · infinite loop stopped · memory cap · output captured and truncated |
| `AgenticToolsetBuilderTests` | Unit | capability-driven tool presence · navigation tools only with artifacts · web search only when enabled |
| `ToolsConformance` | Conformance | `TCK-TOOL` |

**Coverage:** core thresholds for Retrieval types; plugin ≥ 80 % · **Verify:** `test-unit`, `test-conformance`, `test-security`

---

### WP-7.2 — Agentic retrieval agent and chat integration

**Requirements:** FR-RET-050…054; FR-CHAT-011 (Agentic); ADR-025; design 04 §11, 06 §14 · **Size:** L

**Code** — `PrismRag.Conversations`, `PrismRag.AI`

| Type | Responsibility |
|---|---|
| `AgenticRetrievalAgentBuilder` | Explicit composition: `ChatClientAgent` + agentic template instructions + toolset + `TodoProvider` + `CompactionProvider` (automatic strategy) |
| `EffortLevel`, `EffortBudgets` | Low/Medium/High/Ultra limits (iterations, tool calls, input tokens, wall time) of design 06 §14.2 |
| `BudgetEnforcer` | Counts iterations, tool calls and tokens; on reaching a limit injects the "answer now" final turn |
| `AgenticProgressProjector` | Tool activity → neutral `progress` events (searching, reading *document name*) without internal identifiers |
| `AgenticTemplate` | Default template resource; per-assistant override; reset |
| `CompletionService` update | Mode selection per message; agentic path with marker validation only (stage A) |
| `Assistant` update | `AgenticSettings` (decision model, effort) in the assistant's request; the template kept on its own: `GET`, `PUT` and `DELETE /assistants/{id}/agentic-template` |
| `prismrag-web/src/features/chat` | The thinking mode and effort beside the question, the steps of an agentic answer, and the agentic effort and instructions in the settings |

**Tests** — `PrismRag.Conversations.Tests`, `PrismRag.Evaluation`

| Test class | Tier | Cases |
|---|---|---|
| `AgenticRetrievalAgentTests` | Component (scripted model) | plans, calls tools, reads, answers with markers resolved to citations · marker for an unregistered reference dropped · tool names never appear in progress or answer |
| `BudgetEnforcerTests` | Unit (fake time) | each limit per effort level triggers the final turn · final answer still produced |
| `AgenticProgressProjectorTests` | Unit | search and read events projected with neutral text · no ids leaked |
| `AgenticTemplateTests` | Component | custom template used · reset restores default |
| `AgenticCassetteTests` | Component (replay) | two-hop fixture question answered with citations from both source documents (owed: needs a recorded real model, see the deviations of WP-7.2) |
| `AgenticEvaluation` | Eval | multi-hop subset: agentic accuracy − naive accuracy ≥ 0.15; unanswerable handling ≥ 0.90 (owed: needs an operator's model, see the deviations of WP-7.2) |
| `JourneyJ6Tests` | E2E | journey J6 through the API, with the contracts ingested and a scripted model |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-eval -Suite multihop`

**Done when:** exit criterion 1 holds.

---

### WP-7.3 — Compilation framework, templates and scheduler

**Requirements:** FR-KC-001…003, 020, 021, 023…025; design 05 §13.1 · **Size:** XL

**Code** — module `Compilation`; the Compiler stage in the `Ingestion` module; `IDocumentCompilation` in `PrismRag.Abstractions`

| Type | Responsibility |
|---|---|
| `TemplateGroup` (aggregate) → `Template` | Kind, global rules, per-kind settings validated against the compiler's schema; at most one template of a kind; sharing scope; replaced whole |
| `Artifact`, `ArtifactEdge` (entities) + `ArtifactStore` | Identity (dataset, kind, slug); body inline (`jsonb`); sources; content hash; manual flag; a document's set replaced at once, with its generation |
| `CompileBacklogItem` + `BacklogStore` | One item per (dataset, kind, document), queued by the Compiler stage, by `DocumentsDeleted` and by a regeneration; claim with lease and renewal; release with a doubling backoff; a change during a run waits for the next |
| `CompilationScheduler` (`BackgroundService`, role `compilation`) | Quiet period (60 s), claim per (dataset, kind) under a lease, build `CompilationPlan`, run the compilation, bounded pool (2 per worker, 1 per workspace); settings under `PrismRag:Compilation:Scheduler` |
| `CompileRun` + status query | A run of each compilation, a document's in the stage included; idle, pending, running or failed, last success, last error, backlog size |
| `CompileContext` + `CompilationCache` | What a compiler is handed: the scope, the settings with the global rules, the chat model under the feature `compilation.{kind}`, the chunks, the content-hash cache (`compilation_cache`), a writer that stages its artifacts and removals |
| `IDocumentCompilation` (`PrismRag.Abstractions.Documents`) + `DocumentCompilation` | The stage's request of the module: compiles the group's document-scope kinds, stores their artifacts, returns their records (`summary`, `tree_node`, `claim`), queues the dataset-scope kinds |
| `CompilerNodeFactory` + `CompilerStageExecutor` (`Ingestion`, `Pipeline/Compiling.cs`) | Pipeline stage (`compiler`: `templateGroup`, `chatModel`): asks for the document's compilation and adds its records to the chunks of the same generation; a test run passes it by |
| `CompilerConformanceTests` (`TCK-COMPILER` in `PrismRag.Conformance`) | Structural validity, source references present, idempotent re-run, removal handling |
| Endpoints | `/compilation-template-groups…`, `/compilation-templates/builtins`, `/datasets/{id}/compilation/status`, `POST /datasets/{id}/artifacts:regenerate` |

**Tests** — `PrismRag.Compilation.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TemplateGroupTests` | Unit | settings validated per kind · duplicate kind in a group rejected |
| `BacklogStoreTests` | Component | one item per (dataset, kind, document) · claim is exclusive · release makes it claimable after backoff |
| `CompilationSchedulerTests` | Component (fake time, stub compiler) | waits the quiet period · batches a burst into one run · pool limits respected · failure releases items · two schedulers never run the same (dataset, kind) |
| `DocumentAvailabilityTests` | Integration | document reaches Succeeded while dataset compilation is still Running |
| `ArtifactStoreTests` | Component | atomic replace · manual flag preserved unless regenerate requested · delete by document contribution |
| `CompilerStageExecutorTests` | Component | document-scope artifacts and extra records written with the generation · dataset backlog enqueued |
| `CompilerStageTests` (`PrismRag.Ingestion.Tests`) | Component | the records reach the indexer with the chunks · a failure fails the run at the stage |
| `StubDocumentCompilerConformance`, `StubDatasetCompilerConformance` | Conformance | `TCK-COMPILER` on a stub compiler of each scope |
| `CompilationStatusTests` | Component | status reflects backlog and runs |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

---

### WP-7.4 — Compilers: tree, page index, mind map

**Requirements:** FR-KC-010…012 · **Size:** L

**Code** — `PrismRag.Plugins.Compilation`

| Type | Responsibility |
|---|---|
| `TreeCompiler` | Chunk vectors from the dataset's embedding model (`CompilationContext.EmbeddingModel`); `ThresholdClusterer` (similarity threshold, target ratio); recursive summarisation within the token limit; optional claims (statement, verbatim quote, chunk id), a claim whose quote is not in its passage dropped with a warning; optional re-chunk by leaves |
| `PageIndexCompiler` | Section tree from the chunks' heading paths; bottom-up summaries; page ranges and chunk ids per node |
| `MindMapCompiler` | Map topics per section; reduce to a single-root hierarchy with label and embedding de-duplication; one artifact, the hierarchy as JSON |
| `SummaryPrompts`, `ClaimPrompts`, `MindMapPrompts`, `CompilerCalls` | Default prompts with the global-rules placeholder `{{ rules }}`; the settings, the cached model calls with one repair of malformed JSON, the embeddings |

**Tests** — `PrismRag.Plugins.Compilation.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ThresholdClustererTests` | Unit | similar vectors grouped · threshold boundary · target ratio bounds group count · singleton handling · deterministic for a fixed input |
| `TreeCompilerTests` | Unit (scripted model, hash embeddings) | builds levels until one root or max depth · summaries within token limit · claims carry quote and chunk id · re-chunk option emits leaf records |
| `PageIndexCompilerTests` | Unit | nodes follow headings · page ranges cover children · summaries bottom-up |
| `MindMapCompilerTests` | Unit | single root · duplicate topics merged · depth limit |
| `…CompilerConformance` | Conformance | `TCK-COMPILER` for each |
| `CompilerGroundednessEval` | Eval | node summaries supported by their children ≥ 0.85 on the fixture corpus (replayed judge) |

**Coverage:** plugin ≥ 80 %; clusterer ≥ 95 % · **Verify:** `test-unit`, `test-conformance`, `test-eval -Suite compilation`

---

### WP-7.5 — Compilers: graph and timeline

**Requirements:** FR-KC-013, 014 · **Size:** L

**Code** — `PrismRag.Plugins.Compilation`

| Type | Responsibility |
|---|---|
| `GraphCompiler` (dataset scope) | Map: entities and relations per chunk batch under the entity and relation specifications, kept as each document's contribution (artifact `contribution/{document}`); `EntityResolver` (normalised name + type + embedding similarity; description merge); the dataset graph merged from every contribution, so that a new document is merged in and a removed one subtracts its contribution; entities as artifacts, relations as edges |
| `TimelineCompiler` (document scope) | Event extraction; `DateNormalizer` (formats, partial dates, ranges → ISO with granularity); ordering and duplicate merge; one artifact per event |
| `CompilationContext.ReadArtifactsAsync`, `WriteEdgeAsync`, `CompiledEdge` | A compiler reads its kind's stored artifacts and writes edges between artifacts by key; the module replaces the kind's edges (`ArtifactStore.ReplaceEdgesAsync`) |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `EntityResolverTests` | Unit | case and punctuation variants merge · same name different type stay separate · similarity threshold boundary · descriptions merged without duplication |
| `GraphCompilerTests` | Unit (scripted model) | entities and relations carry sources · dataset merge adds new document · removing a document subtracts only its contributions · relation to an unresolved entity dropped with warning |
| `DateNormalizerTests` | Unit | full dates in several formats · month-year · year only · relative expressions ignored · ranges · ordering across granularities |
| `TimelineCompilerTests` | Unit | events sorted · duplicates merged · sources kept |
| `…CompilerConformance` | Conformance | `TCK-COMPILER` |

**Coverage:** plugin ≥ 80 %; resolver and normaliser ≥ 95 % · **Verify:** `test-unit`, `test-conformance`

---

### WP-7.6 — Compilers: wiki and skills

**Requirements:** FR-KC-015, 016 · **Size:** XL

**Code** — `PrismRag.Plugins.Compilation`, `PrismRag.Compilation`

| Type | Responsibility |
|---|---|
| `WikiContributionExtractor` | Per document: concepts, entities, claims (cached by content and prompt); kept as the document's contribution (artifact `wiki-contribution/{document}`) |
| `WikiBlueprintPlanner` | Propose or update page hierarchy from all contributions; stable slugs from titles; existing pages kept; a topic the model leaves out gets a page of its own; depth limit |
| `WikiDirtyTracker` | Marks pages whose contributions changed: the hash of a page's claims, kept in the page's fields, against the hash of its claims now |
| `WikiPageWriter` | Rewrites dirty pages from contributions with citations and cross-links; unresolved links as plain text |
| `WikiCompiler` | Orchestrates the five steps of design 05 §13.2; skips manual pages (`CompiledArtifact.Manual`) unless regeneration requested; removes pages with no contributions; the links as edges |
| `SkillsCompiler` | Directory tree over documents (topic clusters of the documents' summaries; in order without an embedding model); summary per directory; leaves reference documents and page indexes |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `WikiDirtyTrackerTests` | Unit | new document marks affected pages only · unchanged document marks none · removed document marks its pages |
| `WikiBlueprintPlannerTests` | Unit (scripted model) | stable slugs across runs · new topic adds a page · hierarchy depth limit |
| `WikiPageWriterTests` | Unit | citations to source chunks present · links resolve to existing pages · manual page untouched · regenerate overrides manual |
| `WikiCompilerIncrementalTests` | Component | adding a document rewrites only dirty pages (model call count asserted) · removing a document removes orphan pages and updates others |
| `SkillsCompilerTests` | Unit | every document reachable from the root · summaries at every level · rebuild is idempotent |
| `…CompilerConformance` | Conformance | `TCK-COMPILER` |
| `WikiGroundednessEval` | Eval | page statements supported by cited chunks ≥ 0.85 |

**Coverage:** plugin ≥ 80 %; tracker ≥ 95 % · **Verify:** `test-unit`, `test-component`, `test-eval -Suite compilation`

---

### WP-7.7 — Artifact APIs, retrieval integration and UI

**Requirements:** FR-KC-022, 030; FR-RET-015 · **Size:** L

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `PrismRag.Compilation` | Endpoints `/datasets/{id}/artifacts` (list by kind and document, get, update manual, delete), `…/artifacts/graph`, `…/navigation`, `…/navigation/{nodeId}/children`, `…/documents/{docId}/structure`, `…/documents/{docId}/claims`, `…/skills` | Artifact browsing and editing |
| `PrismRag.Abstractions` | `INavigationService` (contract; `NavigationService` in `PrismRag.Compilation`) | Tree routing and structure/claim drill-down for the agentic tools; the section around a chunk and the graph's neighbours for retrieval |
| `PrismRag.Plugins.Tools.Retrieval` | `NavigateTreeTool`, `NavigateStructureTool` | Design 06 §14.1 |
| `PrismRag.Retrieval` | `StructureExpansionStep`, `GraphExpansionStep` (1000); `expandStructure`, `structureBudget`, `expandGraph`; `RankedChunk.Via` | Section widening within budget; neighbour source chunks capped at 25 % of top-N |
| `prismrag-web/src/features/datasets` | `ArtifactsPage` | Tabs per kind: tree and page index (collapsible), mind map and graph (the shared `GraphView` component), timeline, wiki reader and editor, skills browser; compilation status and regenerate actions |
| `prismrag-web/src/features/pipelines` | `CompilationTemplatesPage` | Group and template editor with per-kind settings forms |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ArtifactEndpointsTests` | Component | list and get per kind · manual edit flagged and persisted · regenerate replaces atomically · foreign dataset 404 |
| `NavigationServiceTests` | Component | tree routing returns matching documents with outlines · structure drill-down returns matching claim lines with references |
| `NavigateToolsTests` | Unit | references registered · no artifacts → tool absent |
| `ExpansionStepsTests` | Unit | structure expansion within budget · graph expansion cap and `via: graph` marking · options off → no change |
| `SummaryRetrievalTests` (a step of `DocumentAvailabilityTests`) | Integration | a question answered only by a summary retrieves the summary record |
| `ArtifactsPageTests`, `CompilationTemplatesPageTests` | Unit (Vitest) | per-kind views render fixtures · wiki edit saves · status and regenerate actions |

**Coverage:** core thresholds; web group · **Verify:** `ci-pr`

**Done when:** exit criterion 2 holds.

---

### WP-7.8 — Memory

**Requirements:** FR-MEM-001…009; FR-AGT-029; design 06 §17 · **Size:** XL

**Code** — module `Memory`, `PrismRag.AI`, `PrismRag.Plugins.Nodes`

| Type | Responsibility |
|---|---|
| `Memory` (aggregate, `IShareable`) | Types (raw mandatory), embedding model and types locked once messages exist, size limit ≤ 5 MiB default cap, FIFO forgetting, extraction settings (temperature, prompts), isolation (shared, per user). No avatar yet (deviation of WP-7.8) |
| `MemoryMessage`, `MemoryItem` | Raw messages and extracted items with sources, end user, validity, forgotten flag, size |
| `IMemoryService` (contract) | `WriteAsync` (returns immediately; enqueues extraction), `SearchAsync` (hybrid, filters by type, agent, session, user, time) |
| `MemoryExtractionJobHandler` | Per enabled type: structured-output extraction from new messages with type-specific default prompts; de-duplication against existing items by similarity; index records in `memory_d{n}` (`MemoryCollection` and the memory fields of `IndexFields` in `PrismRag.Abstractions`); a memory deleted while its job runs ends the job |
| `ForgettingPolicy` (FIFO) | Evicts oldest items and raw messages when over the size limit |
| `MemoryContextProvider` (`PrismRag.AI`, which references `PrismRag.Memory.Contracts`) | Design 04 §3.2 |
| Nodes | `memory-read`, `memory-write`; Message node *save to memory*; Retrieval node source = memory; the Agent node's `memory`; Begin writes `sys.session_id` |
| Endpoints | `/memories` CRUD, `/memories/{id}/messages`, `/memories/{id}/items` (list, `search`, patch, `forget`, delete), `/memories/{id}/items/{itemId}/source` |
| UI | `MemoryListPage`, `MemoryDetailPage` (messages, items, configuration), in `features/agents/MemoryPages.tsx` |

**Tests** — `PrismRag.Memory.Tests`; `MemoryContextProviderTests` in `PrismRag.AI.Tests` and the node tests in `PrismRag.Plugins.Nodes.Tests`, beside the code they test

| Test class | Tier | Cases |
|---|---|---|
| `MemoryTests` | Unit | raw type cannot be removed · embedding model and types locked after first message · size limit bounds · chat model changeable anytime |
| `MemoryExtractionTests` | Component (scripted model) | semantic, episodic and procedural items extracted from a fixture conversation · near-duplicate fact not stored twice · failure leaves raw messages and retries |
| `ForgettingPolicyTests` | Unit | oldest evicted first · stops when under limit · sizes accounted |
| `MemorySearchTests` | Component | fact from session 1 recalled in session 2 · forgotten item excluded · per-user isolation · filters by type and time |
| `MemoryContextProviderTests` | Unit | matching items supplied · exchange queued for storage after the run |
| `MemoryNodesConformance` | Conformance | `TCK-NODE` (with `MemoryWriteNodeConformance`) |
| `MemoryNodeTests` | Unit | memory read and write · save to memory · Retrieval over memories · the Agent node's memory |
| `MemoryEndpointsTests` | Component | CRUD, forget, edit · team member permissions per the sharing table |
| `MemoryCrossSessionE2E` | E2E | agent learns a preference and uses it in a later session |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-e2e`

**Done when:** exit criterion 3 holds.

---

### WP-7.9 — Search apps

**Requirements:** FR-SRCH-001…004; design 06 §16 · **Size:** L

**Code** — module `Conversations`

| Type | Responsibility |
|---|---|
| `SearchApp` (aggregate, `IShareable`) | Datasets, retrieval settings, model and generation settings (a temperature), feature switches (summary, related, mind map), publish settings; `SearchApps` manages them, their publishing and embed tokens |
| `SearchService` | Retrieval → grouped results with highlights; optional streamed sections: summary with citations, related searches (5), query mind map; a section that fails is reported and the next goes on |
| Endpoints | `/search-apps` CRUD, `POST /search-apps/{id}/search` (SSE sections), public endpoints with embed tokens |
| UI | `SearchAppListPage`, `SearchPage` (results, document filter, source preview, summary, related, mind map), `SearchSettingsPanel`, `PublicSearchPage`, in `features/search/SearchPages.tsx` |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `SearchAppTests` | Unit | settings validation; features require a model |
| `SearchServiceTests` | Component (scripted model) | results grouped by document · each feature toggled independently · summary citations validated · related searches count |
| `SearchEndpointsTests` | Component | sections streamed as typed events · embed token scope · document filter |
| `SearchPageTests` | Unit (Vitest) | sections render progressively · selecting a document filters · preview opens at match |

**Coverage:** core thresholds; web group · **Verify:** `ci-pr`

**Done when:** exit criterion 4 holds.

---

### WP-7.10 — Tag sets, auto-tagging and SQL question answering

**Requirements:** FR-DS-010; FR-ENR-003; FR-RET-009 (tags), 040; design 06 §15 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Knowledge` | `TagSetService` | Designate a tag-source dataset (`datasets.is_tag_source`); list, rename, merge, delete tags with counts across the tag source and the datasets whose `autoTags` name it (propagated by `PatchAsync`, and to the chunks' manual changes) |
| | `DatasetRowQueries` (`IDatasetRowQueries`) | The columns of a Table dataset's active rows typed by their values; a checked statement run over the relation `rows` (a common table expression) in a read-only transaction with a timeout and a row cap |
| `PrismRag.Abstractions` | `ITagExamples`, `TaggedExample`, `TagVote` | The tag set as auto-tagging and query tagging read it; the weighted vote they share |
| `PrismRag.Plugins.Enrichment` | `TagEnricher` | Nearest tagged examples → weighted vote → `tags` and `tag_features`; model fallback restricted to the tag list |
| `PrismRag.Retrieval` | `TagExamples`, `QueryTagInference` | Query tag weights from nearest tagged examples; feeds `RankFeatureScorer` through the ranking step |
| | `SqlAnswerService` (`ISqlAnswerService`) | Schema description of the relation `rows`; structured-output translation to one `SELECT`, with an evidence statement for an aggregate; `SqlStatementValidator` (single select, `rows` only, no forbidden functions, injected limit); read-only transaction, 5 s timeout, 200-row cap; row citations; fallback to hybrid retrieval |
| `PrismRag.AI` | `KnowledgeContextProvider.Sql` | Asks SQL answering before retrieval; the result and its rows become the knowledge, or the fallback's reason its note |
| `PrismRag.Conversations` | `CompletionService` update | Routes Table-template datasets through `SqlAnswerService` first; `retrieval.completed` carries `table` and `note` |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `TagSetServiceTests` (`PrismRag.Knowledge.Tests`) | Component | rename updates all chunks · merge sums counts · delete removes from chunks |
| `TagEnricherTests` (`PrismRag.Plugins.Enrichment.Tests`) | Unit | assigned tags are members of the tag set · at most N · fallback used when no neighbours |
| `QueryTagInferenceTests`, `TagExamplesTests` (`PrismRag.Retrieval.Tests`) | Unit | weights from neighbours · no tag set → empty · a matching chunk ranks higher |
| `SqlStatementValidatorTests` (Unit), `SqlStatementInjectionTests` (Security), in `PrismRag.Retrieval.Tests` | Unit, Security | plain select passes · two statements rejected · data-modifying statement rejected · other table or schema rejected · forbidden function rejected · comment and string tricks rejected · limit injected |
| `SqlAnswerUnitTests` (`PrismRag.Retrieval.Tests`), `SqlKnowledgeTests` (`PrismRag.AI.Tests`) | Unit | each fallback reason · evidence rows cited · the result as knowledge |
| `SqlAnswerServiceTests` (`PrismRag.Conversations.Tests`, through the completion service) | Integration | "how many orders in 2025" returns the correct count from fixture rows with row citations · invalid translation falls back to retrieval with a trace note · row-level security prevents another workspace's rows |

**Coverage:** core thresholds; validator 100 % branch · **Verify:** `test-unit`, `test-integration`, `test-security`

---

### WP-7.11 — Remaining chat features and phase checks

**Requirements:** FR-CHAT-012, 016…018; FR-RET-021, 022 · **Size:** M

**Code**

| Item | Content |
|---|---|
| Web search in chat | Provider selection and key on the assistant; per-message toggle; web sources numbered after corpus sources with kind `web` |
| Speech | `/speech/transcriptions`, `/speech/synthesis` (streamed) endpoints over the gateway; voice input and playback controls |
| Related questions | Structured-output follow-ups after an answer |
| Multi-model comparison | Up to three configurations side by side (UI orchestrates parallel completions, each with `chatModel` and `store: false`) |
| Evaluation sets | `EvaluationSet`, `EvaluationRun` and `SavedQuery` in the Retrieval module's own context (`RetrievalDbContext`, migration `Initial`); runs and comparison; UI on the dataset testing page; saved queries and `POST /retrieval/comparison` |
| Phase checks | Journey J6; compilation quality gates; memory end-to-end; isolation and authorization suites over new endpoints |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `WebSearchChatTests` (`PrismRag.Conversations.Tests`) | Component | toggle hidden without provider · web citations labelled and separate |
| `SpeechEndpointsTests` (`PrismRag.Conversations.Tests`) | Component (scripted speech models) | transcription returns text · synthesis streams audio chunks before completion |
| `RelatedQuestionsTests`, `ModelChoiceTests` (`PrismRag.Conversations.Tests`) | Component | three suggestions · failure hides the section · a message names its chat model |
| `EvaluationSetTests`, `EvaluationScoringTests` (`PrismRag.Retrieval.Tests`) | Component, Unit | run computes recall@k, MRR, nDCG reproducibly · comparison shows rank deltas · history kept |
| `ComparisonViewTests`, `EvaluationPanelTests`, `ChatPageFeatureTests` | Unit (Vitest) | three columns stream independently · sets run and compared · the web toggle and related questions |

**Verify:** `./build.ps1 ci-pr`, `./build.ps1 ci-nightly`

**Done when:** all exit criteria of this phase hold.
