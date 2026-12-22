# Phase 3 — Knowledge and Ingestion

**Goal.** Documents uploaded to a dataset are parsed, chunked, embedded and indexed by a durable, resumable pipeline with live progress, and become searchable atomically.

**Milestone.** M3 — Documents indexed. **Release.** R1 (part). **Effort.** ≈ 23 engineer-weeks.

**Entry criteria.** Phases 1 and 2 complete.

**Exit criteria.**

1. Upload → ingestion → searchable records works for PDF (text), DOCX, XLSX, CSV, TXT, Markdown and HTML with the General and One templates.
2. Killing the worker at any stage and restarting completes the run without repeating finished stages.
3. Re-parse under continuous query load never returns a partial or empty document.
4. `TCK-SEARCH` passes for `search.postgres`; `TCK-PARSER` and `TCK-CHUNKER` pass for the shipped parsers and chunkers.
5. NFR-PERF-010 (≥ 60 pages/min, text PDF) and NFR-PERF-012 (1 GiB upload, bounded memory) are met.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 3.1 | Datasets | M | 2.1 |
| 3.2 | Blobs, upload and documents | L | 3.1, 1.5 |
| 3.3 | PostgreSQL search plugin | XL | 0.7, 1.1 |
| 3.4 | Standard text analyser | M | 0.4 |
| 3.5 | Canvas model, validator and compiler (pipeline subset) | L | 0.6 |
| 3.6 | Workflow run service and checkpoint store | L | 3.5, 1.4, 3.15 |
| 3.7 | Parser and chunker conformance kits; text, web and office parsers | L | 0.7 |
| 3.8 | PDF plain-text parser | M | 3.7 |
| 3.9 | Token chunker and One chunker | M | 3.7, 2.4 |
| 3.10 | Ingestion runs and worker | L | 3.2, 3.6 |
| 3.11 | Pipeline stage executors and built-in pipelines | L | 3.8, 3.9, 3.10 |
| 3.12 | Embedding and index stages with generations | L | 3.3, 3.11 |
| 3.13 | Dataset and document UI, progress stream, CLI | L | 3.12, 1.12 |
| 3.14 | Probe — Prism Workflow as a workflow host | S | 0.6 |
| 3.15 | Workflow host port, in-memory host and conformance kit | M | 0.4, 0.7, 3.5 |

---

### WP-3.1 — Datasets

**Requirements:** FR-DS-001, 002, 006 (built-in), 007, 008, 009 · **Depends on:** 2.1 · **Size:** M

**Code** — module `Knowledge`

| Layer | Type | Responsibility |
|---|---|---|
| Contracts | `DatasetDto`, `ParsingMode`, `ParserSettings`, `ChunkerSettings`, `IndexerSettings`, `KnowledgeErrors`, events `DatasetCreated/Updated/Deleted` | |
| Domain | `Dataset` (aggregate, `IShareable`) | Name ≤ 128, unique per owner (case-insensitive); language; sharing scope; embedding model reference and dimensions (captured at creation from the model descriptor); priority 0–100; `ParsingMode` (template id + settings, or pipeline version id); `Stats`; `ChangeEmbeddingModel` allowed only when chunk count is 0 (compatibility path arrives in Phase 5); soft delete |
| | `ParsingModeDefaults` | Default settings per template: chunk size 512, overlap 0, delimiters, filename weight 0.1, embedded field = processed text |
| Application | `CreateDatasetCommand`, `UpdateDatasetCommand`, `DeleteDatasetCommand` (soft delete + enqueue purge job), `GetDatasetQuery`, `ListDatasetsQuery` (search, sort, cursor), `GetDatasetStatsQuery` | Default embedding model resolved through `IModelResolver.ResolveDefaultAsync` |
| | `DatasetPurgeJobHandler` | Deletes index records by scope, then the row; idempotent; runs on the queue `ingestion`. Documents and blobs (reference-counted) join it with WP-3.2 |
| Infrastructure | `KnowledgeDbContext`, `DatasetConfiguration`, `DatasetRefResolver` (for permissions), `DatasetIsolationSeeder` | |
| Endpoints | `/datasets` (GET, POST), `/datasets/{id}` (GET, PATCH with `If-Match`, DELETE), `/datasets/{id}/stats` | The list takes `search` and the paging of FR-API-003, sorted by `name`, `createdAt` or `updatedAt`, newest first by default. Keys need `datasets:read` or `datasets:write` |

**Tests** — `PrismRag.Knowledge.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DatasetTests` | Unit | name validation · priority range · defaults applied per template · embedding model change blocked when chunks exist · changing parsing mode does not touch stats · sharing scope change raises event |
| `CreateDatasetTests` | Component | uses workspace default embedding model when omitted · records dimensions · duplicate name per owner rejected, same name for another owner allowed · no default model → `model.not_configured` |
| `ListDatasetsTests` | Component | returns own private and workspace-shared · search by name · sort · cursor paging |
| `UpdateDatasetTests` | Component | stale `If-Match` → 412 · editor edits shared dataset · editor cannot change sharing or delete (403) |
| `DatasetPurgeTests` | Integration | removes index records and the row, and another dataset's records stay · re-run is a no-op · a dimension without a collection is purged all the same · a dataset that is not deleted is not purged; documents and blobs join the purge, and its cases (unreferenced blobs removed, a blob shared with another dataset survives), with WP-3.2 |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** datasets CRUD passes the authorization matrix and isolation suite automatically (seeder registered).

---

### WP-3.2 — Blobs, upload and documents

**Requirements:** FR-ING-001 (upload), 002, 003, 007, 009; FR-FILE-002, 004; NFR-PERF-012 · **Depends on:** 3.1, 1.5 · **Size:** L

**Code** — module `Knowledge`

| Layer | Type | Responsibility |
|---|---|---|
| Domain | `Blob` | Content-addressed registry row with reference count; `AddReference`, `Release` |
| | `Document` (aggregate) | Name, media type (sniffed), size, status state machine (Pending → Queued → Running → Succeeded / Failed / Cancelled, with legal transitions only), `Enabled`, `ActiveGeneration`, `IndexingGeneration`, overrides, metadata, stats, source |
| | `DocumentGeneration` | States building → active → retiring → removed; stage-result blob keys; config and content hashes |
| | `MediaTypeSniffer` | Magic-number detection with extension fallback; rejects disallowed types |
| Application | `DocumentUploader` (the `UploadDocumentsCommand` of the first plan) | Streams each part to `IBlobStore` while hashing (`HashingStream`), under the limits of `PrismRag:Knowledge:Uploads` (`MaxFileBytes`, `MaxFilesPerRequest`, `AllowedExtensions`); de-duplicates by (workspace, sha256); creates `Document`s in one change; with `autoParse` the event `DocumentsUploaded` says so, and ingestion (WP-3.10) starts the runs, as Knowledge may not depend on Ingestion |
| | `ResumableUploadService` | Create session, put part (at most 64 MiB, numbered 1 to 10,000, sent again to replace it), complete (the parts read in order into `DocumentUploader`, which verifies the hash given), abort; each part a temporary blob; a session not completed in 24 h is removed with its parts by `BlobCollector` |
| | `UpdateDocumentCommand` (rename, enable or disable), `DocumentBatchCommand` and `DocumentRemover` (index delete by filter, release blob; the event `DocumentsDeleted`, from which ingestion cancels an active run with WP-3.10), `GetDocumentQuery`, `ListDocumentsQuery` (status filter, search, sort) |
| | `GetDocumentContentQuery` | Streamed, one range read from the store itself; the thumbnail route arrives with thumbnails, WP-5.5 |
| | `BlobCollector`, `BlobCollectorService` | Deletes blobs at reference count zero after a grace period (24 h), on the scheduler role, under `PrismRag:Knowledge:Blobs` |
| Endpoints | `/datasets/{id}/documents` (GET, POST multipart), `/datasets/{id}/uploads` (resumable: POST, GET and DELETE `…/{uploadId}`, PUT `…/{uploadId}/parts/{number}`, POST `…/{uploadId}/complete`), `/datasets/{id}/documents/{docId}` (GET, PATCH, DELETE), `…/content`, `…/thumbnail`, bulk `POST /datasets/{id}/documents:batch` (enable, disable, delete) |

**Tests** — `PrismRag.Knowledge.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DocumentStateMachineTests` | Unit | every legal transition · every illegal transition rejected · property test: random transition sequences never reach an undefined state |
| `MediaTypeSnifferTests` | Unit | each supported format detected from fixture bytes · extension mismatch resolved by content · executable disguised as PDF rejected |
| `BlobReferenceTests` | Unit | add and release · release below zero rejected |
| `UploadDocumentsTests` | Component | single file creates document Pending · same bytes twice share one blob · oversize rejected with 413 before full read · more than 32 files rejected · disallowed type rejected; auto-parse starting a run moves to `StartIngestionTests`, WP-3.10 |
| `StreamingUploadMemoryTests` | Integration | 1 GiB synthetic upload completes with managed heap growth ≤ 64 MiB |
| `ResumableUploadTests` | Component | parts in any order compose correctly · wrong final hash rejected · abandoned session expires and parts are removed · a gap, a bad part number, a disallowed type or size refused · abort removes the parts |
| `DeleteDocumentTests` (in `DocumentLifecycleTests`) | Component | removes records by filter · releases blob · foreign-workspace id → 404; cancelling an active run moves to WP-3.10 |
| `DocumentBatchRaceTests` | Component | a delete that loses a race with a change of the document (as ingestion makes) reads it again and deletes it · a connector's removal through `IDocumentSink` that loses a race with a change of the dataset does the same (D-R1-55) · a batch that loses every race answers `persistence.stale` (412), never a server error |
| `DownloadTests` | Component | bytes identical · range request · attachment disposition and `nosniff` headers |
| `BlobGarbageCollectorTests` | Component (fake time) | zero-reference blob removed after grace · referenced blob kept |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** exit criterion 5's upload target is met in the integration test.

---

### WP-3.3 — PostgreSQL search plugin

**Requirements:** FR-IDX-001, 005, 007; FR-EXT-003; NFR-PERF-001 (at MVP scale); design 02 §5 · **Depends on:** 0.7, 1.1 · **Size:** XL

**Code** — `PrismRag.Plugins.Search.Postgres`

| Type | Responsibility |
|---|---|
| `PostgresSearchIndexProvider : ISearchIndexProvider` | Capabilities: Lexical, Dense, ServerSideFusion, RankFeatures, Regex, FilterPushdown, Highlight, Facets, OrderedScan, PartialUpdate, ServerSideAnalysis. `EnsureCollectionAsync` calls `prismrag_search_ensure_collection`, a `SECURITY DEFINER` function of `SearchPostgresSchema`, which creates table `chunks_d{n}` (hash-partitioned on `workspace_id`), HNSW index per partition (by the vector's metric), a `tsvector` column with a GIN index per text field, GIN on the `jsonb` document of the other fields (which holds `metadata`), b-tree on scope columns, row-level security on the table and every partition; additive field changes via `ALTER TABLE`; the register `search_collections` holds each collection's fields |
| `PostgresSearchIndex : ISearchIndex` | Upsert (binary COPY into a staging table then merge); delete, patch, get; `SearchAsync`; `ScanAsync` (keyset pagination by ordered fields); `FacetAsync` |
| `SqlFilterTranslator` | `Filter` tree → parameterised SQL (typed JSONB access for metadata keys; never string concatenation of values) |
| `LexicalQueryTranslator` | Weighted terms and phrases → `tsquery` per field with per-field weights; computes the lexical score as the boosted sum of `ts_rank_cd` over fields; minimum-should-match evaluated by matched-term count |
| `HybridSqlBuilder` | Two CTEs (lexical top-K, dense top-K with `<=>` and iterative index scan), min-max normalisation, weighted-sum or RRF fusion, rank-feature addition, final ordering and paging in one statement |
| `TextSearchConfigResolver` | Language code → PostgreSQL text-search configuration, with a `simple` fallback; installed as `prismrag_search_config`, which the generated `tsvector` columns call. Pre-analysed token columns for languages without a configuration wait for an analyser that serves them (WP-3.4 covers Latin scripts; CJK with WP-7.x) |
| `PostgresSearchOptions` | Connection string, application role, HNSW `m`, `ef_construction`, `ef_search`, partitions, statement timeout; validated |
| `PostgresSearchCollections` | The ensure operation on a connection the caller holds, which the migrator's step `SearchCollectionsSeed` ("ensure search collections") calls for the chunk collection (`ChunkCollection.Spec`) of every dimension the datasets use |
| `SearchPostgresPlugin` | Manifest (`search.postgres`), registration, health check |

**Tests** — `PrismRag.Plugins.Search.Postgres.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `PostgresSearchIndexConformance` | Conformance | derives `SearchIndexConformanceTests` (all capability cases) |
| `SqlFilterTranslatorTests` | Unit | each operator → expected SQL and parameters (snapshot) · nested And/Or/Not · metadata number, date, boolean and text comparisons · `In` with many values · injection attempt in a value stays a parameter |
| `LexicalQueryTranslatorTests` | Unit | weights and boosts mapped · phrase with slop · special characters escaped · empty query → no lexical leg |
| `HybridSqlBuilderTests` | Unit | weighted-sum statement snapshot · RRF statement snapshot · lexical-only and dense-only variants · rank features included when requested |
| `CollectionLifecycleTests` | Integration | ensure is idempotent · second dimension creates a second table · additive field migration preserves data · row-level security present on created tables · a field with another definition, a table that is not a collection and a missing collection refused · drop removes only a registered collection |
| `ScopeEnforcementTests` | Integration | a query for workspace A never returns B's rows even with a filter that matches them · unscoped raw SQL as the application role returns nothing · the application role cannot write another workspace's row or change the schema |
| `PostgresFallbackTests` | Integration | with each capability masked, every scenario of the kit ranks as the store with the capability ranks it |
| `SearchPerformanceTests` | Perf | 100,000 records of 384 dimensions: hybrid query p95 ≤ 400 ms on the CI reference runner (baseline recorded); the tier runs with `bench` (WP-9.9) |
| `BulkUpsertTests` | Integration | 10,000 records upserted in ≤ 10 s · upsert is idempotent · concurrent upserts for different documents do not deadlock |

**Coverage:** ≥ 80 % line, ≥ 70 % branch; translators ≥ 95 % line · **Verify:** `test-conformance -Project PrismRag.Plugins.Search.Postgres.Tests`, `bench`

**Done when:** the conformance kit passes including the masked-capability runs, and the migrator's "ensure search collections" step calls the provider.

---

### WP-3.4 — Standard text analyser

**Requirements:** FR-IDX-006 (Latin scripts); ADR-023 · **Depends on:** 0.4 · **Size:** M

**Code** — `PrismRag.Plugins.Analysis.Standard`

| Type | Responsibility |
|---|---|
| `StandardTextAnalyzer : ITextAnalyzer` | NFKC normalisation per grapheme, case and accent folding (`ß` as `ss`), Unicode word segmentation (an ideograph or kana a token of its own), number and identifier preservation (`AB-123`, `v2.1`), French elision, per-language stop words (English, German, French, Spanish), light stemming for those languages applied until it changes nothing, so a stem stems to itself; modes Index, Query (stop words removed), Fine (identifiers also split at joiners and alphanumeric boundaries); offsets preserved; `ForLanguage` binds it to a language, `auto` detects per text |
| `LanguageDetector` | Script-based detection, then for Latin text stop words, their character trigrams and distinctive letters, for routing when the dataset language is "auto"; short or unclear text gets the fallback |
| `StopWords`, `Stemmers` | Embedded resources and per-language stemmers |
| `TermStatistics` | Bundled general-language frequency table (common English words and every list's stop words, ranked) for `idf_general` |
| `AnalyzerRegistry` (in `PrismRag.Infrastructure/Text`) | Chooses an analyser by language from registered plugins, standard as fallback, bound to the language with `ITextAnalyzer.ForLanguage`; registered by the plugin runtime |
| `TCK-ANALYZER` kit | `TextAnalyzerConformanceTests<TFixture>` in `PrismRag.Conformance` |

**Tests** — `PrismRag.Plugins.Analysis.Standard.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `StandardAnalyzerConformance` | Conformance | derives the kit: offsets map back to the source · idempotent on its own output · empty and whitespace input · very long token · deterministic and in text order · a query holds no more tokens than the index |
| `StandardTextAnalyzerTests` | Unit | fixtures per language (English, German, French, Spanish): tokens, stems, stop-word removal in Query mode but retention in Index mode · identifiers kept whole and also split in Fine mode · full-width characters folded · accents folded consistently |
| `LanguageDetectorTests` | Unit | detects the fixture languages · short text falls back to dataset language |
| `TermStatisticsTests` | Unit | common words have lower idf than rare words · unknown term gets the default |
| `AnalyzerRegistryTests` | Unit | an analyser naming the language is chosen · otherwise the standard one bound to it · none for every language refused · the plugin registers what the registry finds |

**Coverage:** core thresholds (≥ 95 % line) · **Verify:** `test-unit`, `test-conformance`

**Done when:** the analyser is the single tokenisation path for query analysis and ranking (architecture test: no other project tokenises text with regular expressions).

---

### WP-3.5 — Canvas model, validator and compiler (pipeline subset)

**Requirements:** FR-ING-020; design 04 §4–5 · **Depends on:** 0.6 · **Size:** L

**Code** — `PrismRag.AI/Canvas`

| Type | Responsibility |
|---|---|
| `CanvasDocument`, `CanvasNode`, `CanvasEdge`, `CanvasVariables`, `CanvasKind` | Immutable model with JSON converters; `schemaVersion` |
| `CanvasSerializer` | Strict deserialisation (unknown properties rejected), canonical serialisation, `DefinitionHash` (hash of canonical JSON without `layout`) |
| `CanvasUpgrader` | Chain of version upgraders (identity for 1.0; structure in place for later versions) |
| `NodeCatalog` | Registry of `IWorkflowNodeFactory` by type id and category; `PipelineNodeTypes` names the pipeline catalogue's type ids (`begin`, `parser`, `chunker.token`, `chunker.title`, `transformer`, `compiler`, `indexer`) |
| `JsonSchemaChecker` | The subset of JSON Schema node configurations use (type, properties, required, additionalProperties, enum, const, numeric and length bounds, items), each fault with its JSON pointer |
| `BuiltInPipelines` | The shipped pipeline documents, embedded: `general` (parse, token chunks, index) and `enriched` (parse, title chunks, transform, compile, index) |
| `CanvasValidator` | Checklist rules: single Begin; reachability; ports exist; config matches JSON Schema; factory `Validate`; pipeline cardinality (one Parser, one chunker, one Indexer, ≤ 1 Transformer, ≤ 1 Compiler; chunker follows Parser; Indexer last); cycle detection (allowed only within Loop bodies) |
| `ValidationIssue` | `NodeId`, `Severity`, `Code`, `Message` |
| `CanvasCompiler` | Validated document → `Workflow` via `WorkflowBuilder`; deterministic executor ids (`<type>:<nodeId>`); default-port edges; `CompiledWorkflow` record (workflow, definition hash, node map) |
| `CompiledWorkflowCache` | Size-bounded cache by definition hash |
| `NodeActivation` | Edge message record |
| `NodeExecutor` (abstract) | Base executor with the six-step protocol of design 04 §5.2 (limits, input resolution hook, events, error policy, output write, activation) — error policy and variable store are completed in Phase 6; here: events, the step limit (counted along the activations; time and token limits with WP-3.6), activation; it derives from the framework's `Executor<NodeActivation>` and declares that it sends `NodeActivation` and the output types its node yields |

**Tests** — `PrismRag.AI.Tests/Canvas`

| Test class | Tier | Cases |
|---|---|---|
| `CanvasSerializerTests` | Unit | round-trip · unknown property rejected · canonical form stable under property reordering · hash ignores layout · hash changes with any config change |
| `CanvasValidatorTests` | Unit | one case per rule (valid and violating documents from fixtures): no Begin, two Begins, unreachable node, dangling port, schema violation, two Parsers, no Indexer, chunker before Parser, cycle outside a loop |
| `CanvasCompilerTests` | Unit | linear pipeline compiles to executors and edges in order · same document compiles to structurally identical workflows (determinism) · unknown node type fails naming the type · compiled workflow runs in lockstep with stub node factories and emits node events in order · a node with several ports activates only the edges of the port it chose · a factory naming its executor otherwise is refused |
| `JsonSchemaCheckerTests` | Unit | each keyword reports a value that breaks it · a value that meets the schema has no faults |
| `CompiledWorkflowCacheTests` | Unit | hit by hash · eviction at capacity |
| `NodeExecutorTests` | Unit | emits started and completed events with duration · step limit exceeded fails run with `run.step_limit` · exception in `ExecuteAsync` emits failed event |
| `CanvasGoldenTests` | Unit | each built-in pipeline document compiles; graph description (Mermaid from the framework's visualiser) matches the golden file |

**Coverage:** core thresholds (≥ 95 % line, ≥ 90 % branch) · **Verify:** `test-unit -Project PrismRag.AI.Tests`

**Done when:** the compiler has no dependency on any module and is fully exercised with stub factories.

---

### WP-3.6 — Workflow run service and checkpoint store

**Requirements:** FR-ING-006; FR-EXT-009; NFR-AVAIL-003; design 04 §6 · **Depends on:** 3.5, 1.4, 3.15 · **Size:** L

**Code** — `PrismRag.AI/Runs` (tables owned through an `AiRuntimeDbContext` in `PrismRag.AI`)

The service and the built-in workflow host are built as two things from the start (ADR-028; design 04 §6.7). `WorkflowRunService` reaches execution only through `IWorkflowHost`. The types marked *host* below are the provider `workflowhost.inprocess`, in `PrismRag.AI/Runs/InProcess`; nothing outside that folder may use them, which an architecture test checks.

| Type | Responsibility |
|---|---|
| `Run` (entity), `RunStatus`, `RunKind` | Rows of table `runs`; state machine of design 04 §6.1. The service writes the row as a projection, from `IHostRunObserver`; the lease columns, `host_state` and `cancel_requested` are the host's. `RunKind` is in the agent contracts (WP-3.15) |
| `AiRuntimeDbContext` | The four run tables, migrations recorded as `ai`; `run_events` partitioned by month; every table under the workspace policy |
| `RunRequest`, `RunEvent`, `RunEventTypes`, `ExternalReply`, `IRunDefinitionSource`, `RunCompleted` | The service's contract: what starts a run, the public events, where a definition version's canvas comes from for each kind of run, and the integration event `ai.run_completed` published through the outbox |
| `CanvasCompiler.CompileForRun`, `RunInputExecutor` | A canvas compiled for a run takes the run's input as JSON, keeps it in the workflow state and activates Begin |
| `RunEventRow` (entity) + `RunEventStore`, `RunSignals`, `RunChannel`, `RunNotificationListener` (*host*) | Append with gap-free `seq` per run (advisory lock per run id), only while the appending replica holds the run; read after sequence; live wake-ups: in-process signals, and PostgreSQL notifications on `prismrag_runs` for observers on other replicas |
| `PostgresCheckpointStore : ICheckpointStore<JsonElement>` | `CreateCheckpointAsync`, `RetrieveCheckpointAsync`, `RetrieveIndexAsync` over `workflow_checkpoints`; envelope (format, framework version, definition hash); compression; size cap |
| `CheckpointRetentionJob` | Keeps the latest checkpoint for finished runs; deletes the rest |
| `RunEventProjector` | Host events → public `RunEvent`s (pipeline subset now; agent events in Phase 6). Framework events become host events through `HostEventMapping` in the agent contracts, which every host uses |
| `WorkflowRunService : IWorkflowRunService` | `StartAsync`, `StartDetachedAsync`, `ObserveAsync`, `CancelAsync` (resume and suspension paths completed in Phase 6), each through `IWorkflowHost`; implements `IWorkflowSource` (definition version → compiled workflow) and `IHostRunObserver` (the `runs` row, the outbox) |
| `InProcessWorkflowHost : IWorkflowHost`, `InProcessWorkflowHostOptions`, `InProcessWorkflowHostPlugin` (*host*) | Executes with `InProcessExecution`; run lease with heartbeat; persistence of events before delivery; pending requests and replies; a time limit per execution segment; the plugin `workflowhost.inprocess` registers it under the provider key `inprocess`, with its settings under `PrismRag:Plugins:WorkflowHost:Options` |
| `RunRecoveryService` (*host*; `BackgroundService`, role-gated) | Finds `Running` runs with expired leases, re-acquires and resumes from the latest checkpoint |
| `RunLimits` | Step limit (WP-3.5) and the codes of the limits; the time limit per segment is the host's; the token limit comes with the usage of agent nodes in Phase 6 |

**Tests** — `PrismRag.AI.Tests/Runs`

| Test class | Tier | Cases |
|---|---|---|
| `RunEventStoreTests` | Component | sequences are gap-free under concurrent appends · read after sequence returns only later events · live subscriber receives events appended by another host instance |
| `PostgresCheckpointStoreTests` | Integration | create and retrieve round-trip · index lists by run and parent · envelope fields stored · payload above cap rejected with guidance · workspace isolation |
| `PostgresCheckpointStoreFrameworkTests` | Integration | a real workflow run with `CheckpointManager.CreateJson(store)` checkpoints each superstep and `ResumeStreamingAsync` continues from the stored checkpoint |
| `WorkflowRunServiceTests` | Component (lockstep, stub nodes) | start persists run and events in order · observer joining late replays then follows · cancel stops execution and marks Cancelled · failure marks Failed with problem · events persisted before delivery (delivery failure does not lose events) |
| `RunRecoveryTests` | Integration | run abandoned mid-way (lease expired) is resumed and completes · completed nodes are not re-executed (stub node counters) · two recovery services do not both resume the same run |
| `CheckpointRetentionTests` | Component (fake time) | finished run keeps only the latest checkpoint |
| `InProcessWorkflowHostConformance` | Conformance | derives `TCK-WORKFLOWHOST` on a PostgreSQL container, with no case skipped: the built-in host keeps pending requests from the start |
| `RunServiceHostBoundaryTests` | Architecture | no type outside `PrismRag.AI/Runs/InProcess` references a host type; `WorkflowRunService` has no reference to `InProcessExecution`; each rule finds its seeded violation |
| `RunTests`, `RunEventProjectorTests`, `CompileForRunTests`, `InProcessWorkflowHostPluginTests`, `HostEventMappingTests` | Unit | the run's states and its single end · host events to public events · a canvas compiled for a run takes JSON input · the plugin's manifest and notifications · framework events to host events, failures without stacks |
| `RunLimitTests` | Component (fake time) | a segment past its time limit fails the run with `run.time_limit` |
| `RunServiceResumeTests`, `InProcessWorkflowHostEdgeTests`, `CheckpointMaintenanceTests` | Component | a reply resumes a suspended run to its outputs · a start the host refuses fails the run · a cancel after the claim ends the run before it executes · a replica that loses its lease stores nothing more · health · the retention pass on its interval · a checkpoint format this version cannot read |
| `IsolationSuiteTests` (security suite) | Security | the four run tables have isolation seeders |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration -Project PrismRag.AI.Tests`

**Done when:** exit criterion 2 is demonstrated with stub nodes (real stages in WP-3.11). The API and the worker register the run services and the built-in host with the Ingestion module (WP-3.10), the first module to start runs; until then their development settings select the in-memory host.

---

### WP-3.7 — Parser and chunker conformance kits; text, web and office parsers

**Requirements:** FR-PARSE-001 (P0 formats), 002, 020, 021, 023, 024 · **Depends on:** 0.7 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `DocumentParserConformanceTests<TFixture>` (`TCK-PARSER`), `ChunkerConformanceTests<TFixture>` (`TCK-CHUNKER`) | Kits per design 03 §10; golden `ParsedDocument` comparison as canonical JSON with the volatile fields scrubbed (`ParsedDocumentGolden`), a golden file `<fixture>.parsed.json` beside each fixture in the source tree, rewritten with `PRISMRAG_UPDATE_GOLDEN=1` |
| `PrismRag.Plugins.Parsing.Text` | `PlainTextParser`, `MarkdownParser`, `JsonParser`, `XmlParser`, `CsvParser`, `TextDecoder` | Charset detection (byte order mark, then valid UTF-8, then detection, Windows-1252 last); Markdown AST → blocks (headings, lists, tables, code, front matter); CSV/TSV with delimiter sniffing, header detection → `TableBlock` or `RecordBlock`s by option; JSON arrays of objects → records; XML without DTDs or external entities, repeated simple elements → records |
| `PrismRag.Plugins.Parsing.Web` | `HtmlParser` | AngleSharp DOM; main-content scoring; boilerplate removal option; headings, lists, tables, code, links as text; script/style stripped |
| `PrismRag.Plugins.Parsing.Office` | `DocxParser`, `XlsxParser` | OpenXML: paragraph styles and outline levels → heading levels; numbering (and the number of a `List … n` style) → list depth and kind; tables → HTML with merged cells; images stored under `DocumentImage` keys and placed as figures; headers/footers optional; footnotes not yet read. Sheets → tables or records; merged-cell expansion; cached formula values; streaming reader |
| `PrismRag.Infrastructure/Documents` | `ParserRegistry`, `ParserSelector` | Selection rules of design 05 §5.1; `GET /catalog/parsers` data |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Plugins.Parsing.Text.Tests` | `…Conformance` (one per parser) | Conformance | golden output per fixture · monotonic order · progress reported · cancellation · malformed input → `PermanentPortException` |
| | `CharsetTests` | Unit | UTF-8 with and without BOM, UTF-16, Windows-1252, Shift-JIS fixtures decode correctly |
| | `MarkdownParserTests` | Unit | nested lists · fenced code kept whole with language · table → `TableBlock` · front matter → metadata |
| | `CsvParserTests` | Unit | delimiter sniffing · quoted newlines · header detection · record mode maps columns |
| `PrismRag.Plugins.Parsing.Web.Tests` | `HtmlParserConformance`, `HtmlParserTests` | Conformance, Unit | navigation and footer removed when option on, kept when off · script content never emitted · relative links resolved · table with `colspan` preserved · malformed HTML tolerated |
| `PrismRag.Plugins.Parsing.Office.Tests` | `DocxParserConformance`, `XlsxParserConformance`, `DocxParserTests`, `XlsxParserTests` | Conformance, Unit | heading hierarchy from styles · numbered and bulleted lists with depth · merged table cells · images extracted with ids · header/footer removal · merged header cells repeated · multiple sheets · formula cached values · 100,000-row sheet streamed within memory bound |
| `PrismRag.Infrastructure.Tests` | `ParserSelectorTests` | Unit | override wins · template preference next · media-type default last · unavailable parser not selected |

**Coverage:** plugins ≥ 80 % line; kits self-tested against a trivial in-memory parser and chunker in `PrismRag.Conformance.Tests` · **Verify:** `test-conformance`

**Done when:** every P0 format has at least three fixtures with reviewed golden files.

---

### WP-3.8 — PDF plain-text parser

**Requirements:** FR-PARSE-011, 012 (page ranges, outline); NFR-PERF-010 · **Depends on:** 3.7 · **Size:** M

**Code** — `PrismRag.Plugins.Parsing.Pdf`

| Type | Responsibility |
|---|---|
| `PdfTextParser : IDocumentParser` (`IsolationMode.InProcess`) | PdfPig: words with glyph boxes → lines (baseline grouping) → paragraphs (gap, indentation, font size); heading detection from font-size ranking and outline; page ranges; emits blocks with page index and bounding boxes in page points |
| `PdfOutlineReader` | Bookmarks → `OutlineEntry` list with page targets |
| `PdfPageRange` | Parse and validate range lists (`1-5,8,10-`) |
| `PdfParserOptions` | Mode (text now; layout in Phase 5), page ranges, outline-as-headings |

**Tests** — `PrismRag.Plugins.Parsing.Pdf.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `PdfTextParserConformance` | Conformance | golden output for three digital PDFs |
| `PdfTextParserTests` | Unit | paragraphs merged across lines · hyphenated line break rejoined · bounding boxes within page bounds · page range limits output · encrypted PDF → permanent error with clear message · scanned PDF yields a warning "no text layer" |
| `PdfPageRangeTests` | Unit | single, ranges, open-ended, overlapping normalised · invalid input rejected |
| `PdfOutlineReaderTests` | Unit | nested bookmarks mapped with levels and pages |
| `PdfTextThroughputBench` | Perf | ≥ 60 pages/min on the reference runner (baseline recorded) |

**Coverage:** ≥ 80 % line · **Verify:** `test-conformance`, `bench`

**Done when:** NFR-PERF-010 is met for parsing alone and positions are visible in the parsed JSON.

---

### WP-3.9 — Token chunker and One chunker

**Requirements:** FR-CHUNK-001…004, 010 (General, One), 020, 021 · **Depends on:** 3.7, 2.4 · **Size:** M

**Code** — `PrismRag.Plugins.Chunking`

| Type | Responsibility |
|---|---|
| `TokenChunker : IChunker` | Algorithm of design 05 §8.1 steps 1–6 and 8 (children in Phase 5) |
| `SegmentLinearizer` | Blocks → splittable and atomic segments with positions |
| `DelimiterSplitter` | Ordered delimiters; back-quoted literals; delimiter stays with the preceding piece |
| `ChunkAssembler` | Merge to target size; overlap by whole trailing pieces; atomic segments with context windows into `IndexText` |
| `OversizeSplitter` | Sentence-boundary then token-boundary hard split above the embedding input limit |
| `ChunkIdFactory` | Deterministic id formula |
| `OneChunker : IChunker` | Whole document as one chunk with a truncation warning when over the embedding limit |
| `TokenChunkerOptions` | Chunk size 512 (64–8,192), overlap % 0 (0–50), delimiters, table and image context windows (0–2,048); validated |
| `ChunkingPlugin` | Manifest (`chunking.builtin`) and registrations |

**Tests** — `PrismRag.Plugins.Chunking.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TokenChunkerConformance`, `OneChunkerConformance` | Conformance | derive `TCK-CHUNKER` |
| `DelimiterSplitterTests` | Unit | single-character delimiters · back-quoted multi-character delimiter · delimiter retained on the left piece · consecutive delimiters · no delimiter present |
| `ChunkAssemblerTests` | Unit | merges up to target · never exceeds target unless one piece is larger · overlap 20 % shares about 20 % of tokens using whole pieces · overlap 0 shares nothing · table emitted alone · context window adds to `IndexText` only · positions unioned and pages recorded |
| `OversizeSplitterTests` | Unit | piece above the embedding limit split at sentence boundaries · no sentence boundary → token split · warning recorded |
| `ChunkIdFactoryTests` | Unit | deterministic · changes with ordinal, text or document |
| `TokenChunkerProperties` (CsCheck) | Unit | concatenating chunk texts (minus overlaps) reproduces the linearised text · every chunk ≤ target or is a single piece · ordinals are consecutive · same input → same ids |
| `TokenChunkerGoldenTests` | Unit | three fixture documents with default options match golden chunk files |
| `OneChunkerTests` | Unit | single chunk contains all text · warning when over limit |

**Coverage:** core thresholds (≥ 95 % line, ≥ 90 % branch); mutation target ≥ 80 % · **Verify:** `test-unit`, `test-conformance`, `mutation -Project PrismRag.Plugins.Chunking`

**Done when:** property tests run 1,000 iterations green in CI.

---

### WP-3.10 — Ingestion runs and worker

**Requirements:** FR-ING-002…006, 010, 011, 014; FR-DS-014 · **Depends on:** 3.2, 3.6 · **Size:** L

**Code** — module `Ingestion`

| Layer | Type | Responsibility |
|---|---|---|
| Contracts | `IIngestionService` (`StartAsync`, `CancelAsync`, `RetryAsync`), `IngestionDocumentsRequest`, `IngestionRunDto`, `IngestionRunDetailDto`, `IngestionStageDto`, `IngestionMessageDto`, `IngestionCancelResponse`, `IngestionErrorCodes`, `IngestionTriggers`, events `DocumentIngested`, `DocumentIngestionFailed`, `IngestionProgress` | |
| Knowledge contracts | `IDocumentLifecycle`, `IngestibleDocument`, `DocumentIngestionStatus`, `KnowledgeResources` | What ingestion reads of a document, the mirror of its run's state on it, and the datasets a caller may read; implemented by `DocumentLifecycle` in Knowledge |
| Domain | `IngestionRun` (aggregate) → `StageRun` | State machine of design 05 §2.2; attempt counter; counters; error; one non-terminal run per document (unique index + domain check) |
| | `EffectiveConfiguration` | Dataset parsing mode merged with document overrides; `ConfigHash` |
| Application | `IngestionService : IIngestionService` | Start: validates documents, creates runs and enqueues their jobs through the outbox in one transaction, sets documents Queued. Cancel: a queued run ends at once, a running one is stopped through its workflow run and flagged for its worker. Retry: the failed or cancelled run itself goes back to the queue |
| | `IngestionRecorder`, `IngestionQueries` | Saves a run's change with its version, mirrors its state on the document and publishes its progress; the log and the task list, of readable datasets only |
| | `IPipelineCatalog`, `BuiltInPipelineCatalog`, `PipelineDefinitionSource` | The pipeline of a configuration (`builtin:<template>`), given to the run service as the definition source of pipeline runs |
| | `AutoParseOnUpload`, `CancelOnDelete` | Start the runs of documents uploaded with automatic parsing; cancel those of deleted documents |
| | `IngestionJobHandler : IJobHandler<IngestionJob>` | Steps of design 05 §2.3: scope, load, resolve pipeline, compile, run through `IWorkflowRunService`, project events, renew lease, map outcome |
| | `IngestionEventProjector` | Workflow events → stage rows, progress, counters, `ingestion_messages`; publishes `IngestionProgress` on the bus |
| | `IngestionLogRetentionJob` | Removes messages past their workspace's retention (setting `ingestion.log_retention_days`, default 30), on the `scheduler` role |
| | `IngestionProgressHub`, `IngestionProgressRelay` | The progress streams open in this host, fed from the bus under a subscription of the host's own |
| Infrastructure | `IngestionDbContext` (migrations recorded as `ingestion`; `ingestion_messages` partitioned by month); `CancellationRegistry` (looks at a running run's cancel flag every 5 s); `IngestionEventMapper` | |
| Endpoints | `POST /datasets/{id}/documents:parse`, `POST …:cancel`, `POST …:retry`, `GET /datasets/{id}/ingestion-runs` (status, from, to), `GET /ingestion-runs/{id}` (stages, messages), `GET /ingestion-runs` (workspace task list: queued and running), `GET /datasets/{id}/events` (SSE progress stream, resumes after `Last-Event-ID`) |

**Tests** — `PrismRag.Ingestion.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `IngestionRunTests` | Unit | legal and illegal transitions · stage progression · retry increments attempt and returns to Queued at the failed stage |
| `EffectiveConfigurationTests` | Unit | override precedence · hash stable under property order · hash changes with any effective value |
| `StartIngestionTests` | Component | creates one run per document · document with a non-terminal run rejected (`document.run_in_progress`) · run row and job enqueue commit atomically · bulk start of 100 documents |
| `IngestionJobHandlerTests` | Component (stub stage nodes, in-memory queue) | success marks run and document Succeeded and emits `DocumentIngested` · transient failure retried per policy · permanent failure marks Failed with stage and message · cancel within 10 s leaves previous generation active · lease renewed during long stage |
| `IngestionEventProjectorTests` | Unit | node events → stage rows with timings · progress percentage monotonic · warnings collected · no document content in messages |
| `ProgressStreamTests` | Component | SSE delivers progress within 2 s of the change (from the run's creation, on the host's clock, to the event's arrival) · reconnect with `Last-Event-ID` resumes |
| `FairnessTests` | Integration | two workspaces submitting together both progress (uses the PostgreSQL queue) |
| `IngestionLogTests` | Component | list filters by status and date · failed run shows failing stage and error text · retention removes messages past the workspace's retention |
| `IngestionResumeTests` | Component | a run whose worker was lost follows its workflow run to its end · a retry is the run itself, with its attempt counted and its stages kept. That a retry repeats no finished stage is shown with the stage results of WP-3.11 |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** the run lifecycle is fully testable with stub stages, ahead of real stage executors. The API and the worker register the module, the run services and the built-in workflow host (`workflowhost.inprocess`, selected in the development settings); until WP-3.11 delivers the pipeline nodes, a run of a built-in pipeline fails at compilation.

---

### WP-3.11 — Pipeline stage executors and built-in pipelines

**Requirements:** FR-ING-020, 021; FR-CHUNK-010 (General, One) · **Depends on:** 3.8, 3.9, 3.10 · **Size:** L

**Code** — module `Ingestion`, folder `Pipeline`. The nodes live in the module, not in `PrismRag.Plugins.Nodes`: they select parsers through the infrastructure's `ParserSelector`, derive from `NodeExecutor` in `PrismRag.AI`, and call `IDocumentLifecycle` in `Knowledge.Contracts`, and a plugin references none of these (see the deviations log).

| Type | Responsibility |
|---|---|
| `StageHandoff` | Message between stages (design 05 §3), kept in the workflow state (`run/handoff`) so that it is in every checkpoint: handles to the source and to the stage results, their hashes, counters and warnings |
| `BeginNodeFactory` + executor | Reads the run's input (`run/input`), creates the target generation (`building`) through `IDocumentLifecycle.BeginGenerationAsync`, and leaves the source blob reference in the hand-off |
| `ParserNodeFactory` + executor | Selects the parser; idempotency key (content hash, parser id + version, settings) → reuses `parsed.json` when present; copies the source to a temporary file; runs the parser (in-process now); stores the result; one progress event per report of the parser; removes the temporary file on success and failure. Images stay where the parser put them: each `ImageAsset` already names its blob |
| `ChunkerNodeFactory` + executor | Writes the chunks as JSON lines to `chunks.jsonl`; idempotency key (parsed hash, chunker id + version, settings); the chunker comes from the `chunker` setting (`token`, `one`) |
| `IndexerNodeFactory` | Checks that the stages before it left chunks; its executor is delivered by WP-3.12 |
| `StageResultStore` | Read and write of Brotli-compressed stage results under `artifact/stages/<stage>/<key>/`, each with the SHA-256 of its content, checked on read; existence checks |
| `BuiltInPipelineResolver` | Fills the node settings of the built-in canvas documents `general.json` and `one.json` (in `PrismRag.AI`, `BuiltInPipelines`) from the dataset's `ParsingMode`; a template without a pipeline has none |
| `PipelineDefinitionSource` | Names a pipeline run's definition by its ingestion run (`ingestion:{runId}`), so that any replica resolves it again from the database |
| `PipelineNodeSchemas` | JSON Schemas for each node's settings with UI hints |
| `NodeFactoryConformanceTests<TFixture>` (`PrismRag.Conformance`) | The kit `TCK-NODE` of design 03 §10, which the nodes of Phase 6 derive too |

**Tests** — `PrismRag.Ingestion.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ParserStageExecutorTests` | Component | parses and stores the result, with its counts and the target generation begun · second run with the same key skips parsing (parser not invoked) · parser failure classified transient (retried) vs permanent (run failed at `parse`) · a format no parser reads fails the run · progress events emitted per report · temporary files removed on success and failure |
| `ChunkerStageExecutorTests` | Component | writes chunk file with counts · idempotent on re-run · warnings propagated in the hand-off · the `one` template uses the chunker `one` |
| `StageResultStoreTests` | Unit | round-trip compressed · hash verified on read · a tampered result refused · missing result reported |
| `BuiltInPipelineResolverTests` | Unit | dataset settings mapped into node config (chunk size, overlap, delimiters, page ranges, indexer settings) · unknown template rejected |
| `BeginNodeConformance`, `ParserNodeConformance`, `ChunkerNodeConformance`, `IndexerNodeConformance` | Conformance | each node factory passes `TCK-NODE` (schema valid, validation messages, executor id, runs in a checkpointed workflow and a resume does not run it again) |
| `BuiltInPipelinesGoldenTests` | Unit | each built-in document validates and compiles with the module's nodes; graph matches golden |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-conformance`

**Done when:** a document flows Begin → Parser → Chunker on the real run service with durable stage results.

---

### WP-3.12 — Embedding and index stages with generations

**Requirements:** FR-IDX-001…005; FR-ING-005, 012; ADR-011, ADR-021; design 02 §5.3, 05 §10–11 · **Depends on:** 3.3, 3.11 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Ingestion` (`Indexing`) | `IEmbeddingCache`, `EmbeddingCache`, `EmbeddingCacheEvictionJob` | Table `embedding_cache` of the workspace, keyed by (model and width, text hash), vectors as `bytea`; batch get and put, a put of a stored vector keeping it; age eviction on the `scheduler` role |
| | `ChunkEmbedder`, `EmbeddingSession` | Design 05 §10: embedded text from the indexer settings (`text`, `questions`, `summary`), cache lookup, misses requested in order in batches through the gateway's generator (feature `ingestion.embed`, background lane), the title vector blended with the file-name weight, text over the model's context window truncated with a warning |
| | `IndexRecordMapper` | `Chunk` + vector + `DocumentIndexContext` → `IndexRecord` (fields of design 02 §5.2); the record id hashes the chunk id and the generation, so that a generation being built never replaces a record of the active one |
| | `GenerationSwitcher` | The protocol of design 02 §5.3 around the upsert: guard delay, activation through `IDocumentLifecycle`, guard delay, removal of the other generations' records, guard delay, completion with removal of the stage results no generation uses; on a failure or a cancel before the activation, removal of the partial generation |
| `PrismRag.Ingestion` (`Pipeline`) | `IndexerNodeFactory` executor | Reads the chunk file, embeds and upserts in batches (500) as generation *n*, then the switch; run again after its activation it changes nothing |
| `PrismRag.Knowledge.Contracts` | `IDocumentLifecycle.IndexContextAsync`, `ActivateGenerationAsync`, `CompleteGenerationAsync`, `AbandonGenerationAsync`; `DocumentIndexContext`; `ITransitionSetProvider`, `TransitionSet`; `IChunkStore`, `ChunkView` | The generation switch on the documents' side, the transition set retrieval applies, and the chunks of active generations |
| `PrismRag.Knowledge` | `DocumentLifecycle` (generations), `TransitionSetProvider`, `ChunkStore` | Activation of a generation with the document's and the dataset's counts in one save; a removed generation built again by a retry; each change read afresh and made again on a concurrency conflict; the transition set cached (2 s) per workspace and datasets; chunks of the active generation read through the search index, in order |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Ingestion.Tests` | `ChunkEmbedderTests` | Unit | cache hit makes no model call · misses requested in order and stored · blend formula with weights 0, 0.1 and 1 · result is unit length · over-length text truncated with warning · embedded field selection · a model that cannot be used, or answers the wrong width, fails for good |
| | `EmbeddingCacheTests` | Component | batch get returns hits and misses · put is idempotent, also for concurrent writers · eviction by age |
| | `IndexRecordMapperTests` | Unit | every field mapped · positions and pages preserved · availability reflects document enabled flag · priority from dataset · ids differ between generations |
| | `IndexerStageTests` | Component | a document indexed as its generation and activated with its counts · a re-ingest retires the old records · unchanged content and configuration make zero embedding calls · a failure before activation removes the partial generation and leaves the old one active |
| | `IngestionResumeAfterStageTests` | Component | a run stopped in the chunker, then in the indexer, is tried again: it completes, parser and chunker are not run again, no duplicate records |
| | `BeginNodeConformance` … `IndexerNodeConformance` | Conformance | `TCK-NODE` for each node, the Indexer included |
| | `ReparseUnderLoadTests` | Integration | 20 query loops run while a document is re-parsed 10 times: every response that applies the transition set contains exactly one complete generation of the document, never zero and never a mix |
| | `IngestionEndToEndTests` | Integration | upload fixture set (PDF, DOCX, XLSX, CSV, TXT, MD, HTML) → all Succeeded → record counts equal chunk counts → lexical and vector queries find known passages |
| `PrismRag.Knowledge.Tests` | `GenerationTests` | Component | activation, counts and retirement in one save · completion releases only the stage results no generation uses · an abandoned generation is removed and can be built again · the index context · the transition set and its cache · the chunk store reads the active generation in order, by page and by id |
| `PrismRag.Security.Tests` | isolation suite | Security | the embedding cache is the workspace's |

The throughput benchmark of NFR-PERF-010 (`IngestionThroughputBench`, ≥ 60 pages/min for a text PDF excluding simulated embedding latency) is a `Perf` test of `PrismRag.LoadTests`, which the `bench` target of WP-9.9 runs; its figures are in the record of WP-9.9.

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** exit criteria 1–3 of this phase hold; the throughput half of criterion 5 waits for WP-9.9 as said above.

---

### WP-3.13 — Dataset and document UI, progress stream, CLI

**Requirements:** FR-DS-001, 008, 014; FR-ING-001…004, 010; FR-CHK-001 (list) · **Depends on:** 3.12, 1.12 · **Size:** L

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `prismrag-web/src/features/datasets` | `DatasetListPage`, `CreateDatasetDialog` | Cards with stats; create with name, language, embedding model, template |
| | `DocumentsPage` | Grid with status, progress bar, stage, counts; upload (drag-and-drop, multi-file, resumable for large files); bulk parse, cancel, enable/disable, delete; live updates from `/datasets/{id}/events` |
| | `DatasetSettingsPage` (basic) | Name, description, language, sharing, embedding model (locked when chunks exist), priority, template and General settings (chunk size, overlap, delimiters) |
| | `IngestionLogPage` | Runs with status filter; run detail with stages and messages |
| | `ChunkListPage` (basic) | Chunks of a document in order with search and paging (viewer and editing in Phase 5) |
| `prismrag-web/src/components` | `UploadDropZone`, `ProgressCell`, `EventStreamSubscription` (`components/ingestion.tsx`) | Shared pieces; the API calls and the stream are in `src/api/datasets.ts` |
| `PrismRag.Cli` | `dataset list|create|get|update|delete|stats`, `document list|upload|parse|cancel|status|delete|download`, `chunk list` (`DatasetCommands`) | A dataset is named by id or name; `document upload --wait` follows each document's state until it finishes |
| Endpoints | `GET /datasets/{id}/documents/{docId}/chunks` (list in order, search, paging with an opaque cursor) | Uses `IChunkStore`; 404 for a document the dataset does not have |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Knowledge.Tests` | `ListChunksTests` | Component | reading order · paging · search · only active generation returned |
| `prismrag-web` (Vitest) | `DocumentsPageTests` | Unit (Vitest) | renders statuses · progress updates from a fake event stream · bulk actions call API with selected ids · upload shows per-file progress and errors · cancel asks confirmation |
| | `ChunkListPageTests` | Unit | paging forward and back · search |
| | `DatasetSettingsPageTests` | Unit | embedding model disabled with explanation when chunks exist · validation ranges for chunk size and overlap · stale save shows conflict message |
| | `IngestionLogPageTests` | Unit | failed run shows stage and error · filter by status |
| `PrismRag.Cli.Tests` | `DocumentCommandsTests` | Component | `dataset create` → `document upload --wait` → `chunk list` returns chunks; get, update, stats, status, download, parse and delete |
| `PrismRag.UI.E2E` | `IngestJourneyTests` | UI | journey J1 steps 4–5: create dataset, add five files, watch progress to completion, open chunk list; accessibility audit |

**Coverage:** web group thresholds · **Verify:** `ci-pr`, `test-ui`

**Done when:** milestone M3 is demonstrable in the browser on the minimal profile.

---

### WP-3.14 — Probe: Prism Workflow as a workflow host

**Requirements:** ADR-028, the conditions of its third point (enabling; it proves no requirement by itself) · **Depends on:** 0.6 · **Size:** S · *Time-boxed: 1 week*

**Precondition outside this repository.** Prism Workflow targets .NET 10 and the Agent Framework version pinned in `Directory.Packages.props` (met at Prism Workflow `d315645`, on 2026-11-25). Until then this work package cannot start, and it does not hold up the phase: WP-3.15 is then built from design 04 §6.7 as it stands, and whatever the probe later finds is brought in as an addition to the port.

**Code** — `spikes/prism-workflow` (throw-away; a test project outside the solution that takes its package versions from the central list and references the Prism Workflow library by project path or by a locally packed package)

| Item | Content |
|---|---|
| Harness | Prism Workflow's runtime registered without its HTTP interface, on its in-memory stores, beside a `WorkflowBuilder` graph made the way the canvas compiler makes one: framework executors with message handlers, a conditional edge, a fan-out with a barrier, a request port, and an executor that emits a custom event and agent updates from a scripted chat client |
| Nine questions | The questions of design 04 §6.7, each answered by a test that passes, fails, or cannot be written, with the reason |
| Two replicas | Two service providers on shared in-memory stores, to try a reply and a take-over on another replica |

**Acceptance**

| Question | Pass |
|---|---|
| 1. One copy of the framework | The harness loads Prism Workflow and the pinned framework; no assembly of the framework is loaded twice |
| 2. Workflows not known at start-up | A workflow first named after the host has started runs, resumes and recovers; or the report shows the change Prism Workflow needs |
| 3. Raw framework executors | Their custom events are stored and delivered in order; the report states whether a gate can be placed on them |
| 4. Agent updates | Every update of the scripted agent arrives as an event, in order |
| 5. Request ports | The instance suspends with no task running; a reply given on the second replica resumes it; a second reply changes nothing |
| 6. First event of an interactive start | Median of 20 starts at most 150 ms on the developer machine; the report gives the distribution |
| 7. Child runs | A start repeated with the same key returns the first instance |
| 8. Runtime without its interface | Nothing listens on HTTP; background services start only where they are asked to |
| 9. Package and licences | The library and its dependencies restore from a feed without a credential; every licence is on the permitted list |

**Deliverable:** `spikes/prism-workflow/REPORT.md` with the nine answers, the changes Prism Workflow would need, the changes to `IWorkflowHost` the answers call for, and a recommendation on the third point of ADR-028.

**Done when:** the report is reviewed, and either the conditions of ADR-028, third point, are confirmed and WP-6.18 can be planned in detail, or a new decision record withdraws the provider and keeps the port.

**Re-run on 2026-12-12** against Flowline 1.1.0 from a local folder feed (Prism Workflow branch `host-platform-changes`, not yet published), which carries the changes of the report's section 3. The questions that asserted a limit of 1.0.0 now assert what 1.1.0 does, and all ten tests pass: a reply on the second replica resumes the instance from the checkpoint that holds the request and a second reply changes nothing (5); the node before a gate runs once across the approval (2b); agent updates are stored with sequences (4); a start with `ClaimImmediately` has its first event within 2 ms (6); background services are chosen one by one (8). The conditions of ADR-028 hold, the fourth once 1.1.0 is on nuget.org (report, section 6).

---

### WP-3.15 — Workflow host port, in-memory host and conformance kit

**Requirements:** FR-EXT-001, FR-EXT-009; NFR-MNT-008; ADR-028; design 03 §7.7, §10; design 04 §6.7 · **Depends on:** 0.4, 0.7, 3.5 · **Size:** M

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Abstractions` | `PortId.WorkflowHost` | The twenty-fourth port id, an infrastructure port; public API baseline updated |
| `PrismRag.Abstractions.Agents` | `IWorkflowHost`, `WorkflowHostDescriptor`, `WorkflowHostCapabilities` | The port and what a host says of itself |
| | `HostStartRequest`, `HostStartMode`, `WorkflowRef`, `RunKind`, `HostReply`, `HostEvent`, `HostEventKinds`, `HostRunState`, `HostRunStatus`, `HostPendingRequest`, `HostEventSerializer` | The records of the contract. `HostEvent` serialises through a source-generated context behind `HostEventSerializer`; `HostEventKinds` holds the kinds of design 04 §6.7 |
| | `IWorkflowSource`, `IHostRunObserver` | What a host calls back into |
| | `PluginBuilderAgentExtensions.AddWorkflowHost` | Registration under a provider key, through `IPluginBuilder.AddProvider<TPort, TImplementation>`, which registers a provider of an infrastructure port whose interface lives in another contract assembly |
| `PrismRag.Infrastructure` | `PortSelectionOptions.RequiredPorts`, resolver | `PrismRag:Plugins:WorkflowHost:Provider`; required; start-up fails naming the setting when it is unset or unknown. A registration records the port interface it is registered as, so that the resolver and the start-up check serve the workflow host without the infrastructure referencing the agent contracts |
| `PrismRag.Testing` | `InMemoryWorkflowHost` (provider key `memory`, in the plugin `testing.memory`) | A complete host in memory with a fake clock: leases, take-over, pending requests, sequenced events. Two instances can share one state, to stand for two replicas |
| | `KitWorkflows` | The kit's workflows as an `IWorkflowSource`: linear, branch, fan-out with barrier, request port, failing executor, slow executor; each executor counts its invocations |
| `PrismRag.Conformance` | `WorkflowHostConformanceTests<TFixture>`, `WorkflowHostFixture` | `TCK-WORKFLOWHOST`: every case of design 03 §10. The fixture gives two host instances on shared storage, a way to kill one, and the observer the kit inspects. Cases that need a capability carry `RequiresCapability` |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `WorkflowHostContractTests` (`PrismRag.Abstractions.Tests`) | Unit | `HostEvent` round-trips through JSON for every kind · an unknown kind is kept, not dropped · `WorkflowRef` equality · `HostStartRequest` rejects an empty run id, workspace or reference |
| `PublicApiTests` | Unit | the baselines of both contract projects hold the new members; the contract version stays 1.0, since nothing has shipped |
| `PortResolverTests` (additions) | Unit | host without a workflow host provider fails naming `PrismRag:Plugins:WorkflowHost:Provider` · unknown provider key fails naming it · the selected provider resolves |
| `InMemoryWorkflowHostConformance` (`PrismRag.Conformance.Tests`) | Conformance | derives the kit on `InMemoryWorkflowHost`; no case skipped |
| `KitWorkflowsTests` (`PrismRag.Testing.Tests`) | Unit | each kit workflow builds twice to the same graph · a build in a second service provider resumes a checkpoint of the first |
| `InMemoryHostTests` (addition) | Unit | a host with the in-memory plugin selects `memory` for the workflow host and starts |

**Coverage:** contracts group (95 % line, 90 % branch) for the new contract types; toolkit threshold for `InMemoryWorkflowHost` · **Verify:** `verify`, `test-unit`, `test-conformance`

**Done when:** the kit passes on the in-memory host with no case skipped, the baselines are committed, and design 03 and 04 agree with the code. If the report of WP-3.14 exists, its changes to the port are in.
