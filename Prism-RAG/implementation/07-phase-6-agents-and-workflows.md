# Phase 6 — Agents and Workflows

**Goal.** Builders design agents on a canvas, test them with full traces, publish immutable versions, and run them durably — with tools, MCP, sandboxed code, human input, webhooks and embedding. Custom ingestion pipelines use the same canvas.

**Milestone.** M6 — Agents run. **Release.** R3 (with Phase 9), in release 1.0. **Effort.** ≈ 45 engineer-weeks. Can run in parallel with Phase 5.

**Entry criteria.** R1 released; the canvas validation of WP-0.8 reviewed.

**Exit criteria.**

1. Journey J3 passes end to end: build from a template, test, debug a node, publish, embed.
2. A run killed mid-execution resumes from its last checkpoint and completes without repeating finished nodes; a run suspended for input resumes after a host restart.
3. `TCK-NODE`, `TCK-TOOL` and `TCK-SANDBOX` pass for all shipped nodes, tools and sandbox providers.
4. The SSRF, sandbox-escape and prompt-injection test sets pass.
5. Every shipped agent template runs green in the template regression suite.
6. NFR-PERF-020 is met by the canvas editor.
7. `TCK-WORKFLOWHOST` passes for the built-in host and for `workflowhost.prismworkflow`, and journey J3 passes with either selected (the second half falls away if WP-6.18 is withdrawn or moved; see that work package).

| WP | Title | Size | Depends on |
|---|---|---|---|
| 6.1 | Compiler completion: variables, templates, routing, containers | XL | 3.5 |
| 6.2 | Run service completion: suspend, resume, approvals, child runs | XL | 3.6, 6.1 |
| 6.3 | Agent definitions, versions, publishing and templates | L | 6.1 |
| 6.4 | Sessions and run API | L | 6.2, 6.3 |
| 6.5 | Nodes: flow and data | L | 6.1 |
| 6.6 | Nodes: Agent, Categorize, Retrieval | XL | 6.5, 4.8 |
| 6.7 | Nodes: Iteration, Loop, Parallel | L | 6.2, 6.5 |
| 6.8 | Tool framework and built-in tools | XL | 6.6 |
| 6.9 | MCP client | L | 6.8 |
| 6.10 | Code sandbox | L | 6.8 |
| 6.11 | Webhook triggers, publishing and embed endpoints | L | 6.4 |
| 6.12 | OpenAI-compatible API for agents and raw models | M | 6.4 |
| 6.13 | Custom ingestion pipelines | L | 6.3, 3.11 |
| 6.14 | Chat attachments and assistant publishing | M | 6.11 |
| 6.15 | Canvas editor | XL | 6.3, 0.8 |
| 6.16 | Run, trace and settings UI | L | 6.4, 6.15 |
| 6.17 | Agent templates and phase checks | L | all |
| 6.18 | Prism Workflow host | XL | 3.14, 6.2, 6.4, 1.2, 1.4 |

---

### WP-6.1 — Compiler completion: variables, templates, routing, containers

**Requirements:** FR-AGT-003, 047, 048; design 04 §4–5 · **Size:** XL

**Code** — `PrismRag.AI/Canvas`

| Type | Responsibility |
|---|---|
| `VariableStore` | Over `IWorkflowContext` state scopes `sys`, `conv`, `env`, `nodes`, `loop:<id>`, `item:<id>`; typed get/set; every value in an envelope, inline up to 64 KiB and otherwise in the blob store under the run (`ws/{workspace}/run/{run}/variables/{sha256}.json`), checked by its hash when read |
| `ReferenceParser`, `ReferenceResolver` | `{{scope.path}}` parsing in plain text and in Liquid outputs and tags; dot and index access; names a template binds (`for`, `assign`, `capture`) and filter names are not references; `{% raw %}` escapes braces; a whole reference keeps its value's type; type information from node descriptors (`NodeDescriptor.OutputValues`, and `BodyScope` with `BodyValues` for containers) |
| `ReferenceValidator` | Compile-time checks: reference exists, is upstream-reachable, and type-compatible with the consuming field; `loop` and `item` only inside their container's body; a history reference only when Begin's mode has a conversation |
| `TemplateRenderer` | Sandboxed Liquid-compatible rendering on `Fluid.Core` 3.0.0: allow-listed filters, the file tags (`include`, `render`) refused, no host access (the model is plain JSON), output size, step, list size and time limits |
| `ConditionEvaluator` | Operators of FR-AGT-015 over typed values with AND/OR groups, read from JSON as `ConditionNode` (`condition` or `group`) |
| `ErrorPolicy`, `ErrorPolicyExecutor` | `onError` in the node's configuration; retry count and delay; then fail, default output, or `error` port |
| `NodeExecutor` completion | Input resolution, error policy, output write, port selection; the work method is `ExecuteAsync(NodeExecution, CancellationToken)`, `NodeExecution` carrying the activation, the context, the variables, the resolved inputs and the attempt; `NodeResult.Outputs` |
| `RunStepCounter`, step limit | The step limit (`RunLimits.MaximumSteps`, FR-AGT-048) counts every node the run starts, not the length of an activation path (D-R1-29, owner decision D19 of 2026-12-12): each node executor keeps its starts in the run's state (scope `steps`, one key per executor id, as two executors may not write one key in a superstep), so the count is checkpointed and holds across resumes and replicas; the compiler gives the executors of each workflow it compiles one `RunStepCounter`, which adds the starts of the superstep under way to what the state held, so that nodes starting together never pass the limit. A start past the limit fails the run with `run.step_limit`; a node that takes up its work after a reply does not start again |
| `CanvasCompiler` completion | Named-port conditional edges (`AddEdge<NodeActivation>` with port predicate); container compilation hooks (`IContainerNodeCompiler`, registered with the `NodeCatalog`) for loop, iteration and parallel, which bind the body into the graph (`BindBody`) or compile it as a workflow of its own (`CompileBody`); sub-workflow binding with `BindAsExecutor` is the container compiler's, from WP-6.6 and WP-6.7 |
| `CanvasValidator` completion | Agent-kind rules: Begin mode consistency, reference checks, container body rules (single entry), error policy and `error` port rules, variable declarations, node ids unique in the document and not a scope's name; credential and model existence through `ICanvasResourceChecker` (implemented by the Agents module), asked by `ValidateAsync` |
| `EnvironmentVariables` | Resolution of `env` entries to tool credentials at run start, through `IEnvironmentVariableSource` (implemented by the Agents module); secrets never written to state (kept in the run's in-memory activation context, `RunActivationContext`), and redacted from what nodes write and from failure messages |
| `IWorkflowSource` change | `BuildAsync` names the run the graph is built for, so that the nodes know their run (design 03 §7.7) |

**Tests** — `PrismRag.AI.Tests/Canvas`

| Test class | Tier | Cases |
|---|---|---|
| `VariableStoreTests` | Unit (lockstep harness) | set then get next superstep · scopes isolated · large value stored as blob reference and read back transparently · missing key → typed default or error by policy |
| `ReferenceParserTests` | Unit | simple, nested, indexed paths · escaped braces · malformed reference reported with position |
| `ReferenceValidatorTests` | Unit | missing node · missing output · downstream reference rejected · type mismatch reported · loop variables visible only inside the loop |
| `TemplateRendererTests` | Unit | substitution · conditionals and loops · allow-listed filters · disallowed tag rejected · output cap · time limit · template injection through a variable value is inert |
| `ConditionEvaluatorTests` | Unit | every operator for string, number, boolean, null, array · AND/OR grouping · type coercion rules · empty and not-empty semantics |
| `ErrorPolicyExecutorTests` | Unit (fake time) | retries then succeeds · retries exhausted → fail · default output written · error port taken |
| `CanvasCompilerRoutingTests` | Unit | switch routes by case order with default · two edges from one port fan out · error port edge compiled · graph determinism |
| `CanvasValidatorAgentTests` | Unit | one case per added rule |
| `SecretHandlingTests` | Unit | secret environment values never appear in workflow state, checkpoints or events (asserted by scanning serialised state) |
| `CompilerProperties` (CsCheck) | Unit | random valid linear and branching graphs, with random step limits, compile and run under lockstep with stub nodes: each node once per path when the paths are within the limit, otherwise exactly as many starts as the limit and a `run.step_limit` failure · the 40-node graph of seed `cIovQH0D9eE9` (588 paths) stops at 500 starts under the default limit and runs its 588 paths under a limit of 588 |
| `StepLimitTests` | Unit | a node reached by two paths counts once per start · nodes starting in one superstep never pass the limit together · a run resumed from a checkpoint by a workflow compiled anew (another replica) counts the starts made before it · a workflow restored to an earlier checkpoint counts from that checkpoint's starts · a compiled workflow run again counts from nothing · `RunStepCounter` semantics |

**Coverage:** core thresholds; mutation target ≥ 80 % for evaluator, resolver and renderer · **Verify:** `test-unit`, `mutation -Project PrismRag.AI`

**Done when:** all agent-kind validation rules produce checklist items with node ids and stable codes.

---

### WP-6.2 — Run service completion: suspend, resume, approvals, child runs

**Requirements:** FR-AGT-042…046, 048; FR-EXT-009; NFR-AVAIL-003; NFR-SCALE-007; design 04 §6–7 · **Size:** XL

**Code** — `PrismRag.AI/Runs`

Pending requests, suspension and resumption are completed in the built-in workflow host (`PrismRag.AI/Runs/InProcess`); the service validates replies and reaches the host through `IWorkflowHost.ReplyAsync` (ADR-028; design 04 §6.7).

| Type | Responsibility |
|---|---|
| `PendingRequest` (entity) + store | Run, request id, port id, kind (input, approval), payload, answer; idempotent answer by request id. The built-in host's `pending_requests` table of WP-3.6 is the store; a node asks through a request port the compiler binds per kind its type declares (`NodeDescriptor.RequestPorts`), with `NodeExecution.AskAsync` and `NodeExecutor.ResumeAsync` |
| `WorkflowRunService` completion | Handling of `RequestInfoEvent`: persist, mark `Suspended`, emit events, end execution; `ResumeAsync`: validate reply (`ReplyRules`, `RunReplyRejectedException`), recompile, `GetLatestCheckpointAsync`, `ResumeStreamingAsync`, `SendResponseAsync`; admission before a run is created; the run's depth and token usage on its row |
| `RunEventProjector` completion | Agent update events → content, reasoning and tool events; input and approval requests; attachments; mapping table of design 04 §7 |
| `ChildRunCoordinator` | Deterministic child run ids (parent id + node id + index); start, await, re-attach on resume; bounded concurrency; cancellation propagation |
| `RunAdmission` | Quota and concurrent-run checks before start: the concurrent-run limit of `RunOptions`, and every `IRunQuota`, which the Agents module implements with `IQuotaService` (WP-9.3) |
| `IdempotencyKeys` | (run id, node id, step, call index) keys for effects; the guard of a non-repeatable effect (`NodeDescriptor.Repeatable` false): `NodeExecution.BeginEffectAsync` records the key in `run_effects` through `IRunEffectLedger` before the effect, and a node that finds it there after a recovery asks for confirmation through its approval port instead of repeating |
| `RunLimits` enforcement | Steps, wall time per segment, tokens, sub-agent depth |
| `SuspensionExpiryJob` | Optional time limit on suspended runs → `Expired`, through `IWorkflowHost.ExpireAsync` (a new member of the port, with its case in `TCK-WORKFLOWHOST`) |
| `CheckpointEnvelopeMigrator` | Reads older envelope formats; refuses unsupported ones with a specific error |

**Tests** — `PrismRag.AI.Tests/Runs`, `PrismRag.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `SuspendResumeTests` | Component (lockstep, scripted nodes) | request port suspends the run and closes the stream · pending request persisted · reply resumes and completes · duplicate reply ignored · reply with wrong shape rejected · cancel while suspended → Cancelled |
| `ResumeAcrossRestartTests` | Integration | suspend, dispose the host, start a new host, reply → completes with correct state |
| `RecoveryIdempotencyTests` | Integration | kill mid-run after a checkpoint: completed nodes not re-executed · idempotent tool receives the same idempotency key on repeat · non-repeatable tool causes a confirmation suspension instead of a repeat |
| `ChildRunCoordinatorTests` | Component | children run with bounded concurrency · results collected in input order · parent resumed after restart re-attaches to finished children · child failure policy (fail parent or collect error) · cancellation cascades |
| `RunEventProjectorAgentTests` | Unit | every row of the mapping table · internal framework events not exposed · payload schema versions |
| `RunLimitTests`, `RunLimitCompletionTests` | Component | step limit, time limit and token limit each fail the run with their specific code · model nodes that end in the same superstep each count their tokens, and the next node sees the sum (D-R1-60) · depth limit blocks deeper sub-agents (in `ChildRunCoordinatorTests`) |
| `RunAdmissionTests` | Component | concurrent-run limit refuses a run but not a child run · a quota refuses with its reason |
| `SuspendedRunScaleTests` | Perf | 100,000 suspended runs consume storage only (no timers, no memory growth in hosts) |
| `CheckpointEnvelopeTests` | Unit | current format round-trip · older supported format migrated · unsupported format → specific error |
| `InProcessWorkflowHostConformance` (completion) | Conformance | the request-port cases of `TCK-WORKFLOWHOST` no longer skipped: the whole kit passes on the built-in host |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

**Done when:** exit criterion 2 holds with scripted nodes.

---

### WP-6.3 — Agent definitions, versions, publishing and templates

**Requirements:** FR-AGT-002, 004…007 · **Size:** L

**Code** — module `Agents`

| Layer | Type | Responsibility |
|---|---|---|
| Domain | `Agent` (aggregate, `IShareable`) → `AgentVersion` | Draft document and hash; `SaveDraft`; `Publish(notes)` creates the next immutable version only when the checklist has no errors; `Restore(version)` copies into the draft; tags; kind derived from Begin mode |
| | `AgentTemplate` | Seeded global rows: `AgentTemplates` reads the templates embedded under `Templates/` (one JSON file per slug and locale) and the migrator's seed `agent-templates` adds and refreshes them on every run; this package ships `knowledge-qa`, and WP-6.17 the gallery |
| Application | `CreateAgentCommand` (blank or from template), `SaveDraftCommand` (`If-Match`), `ValidateDraftQuery` (checklist), `PublishAgentCommand`, `ListVersionsQuery`, `GetVersionQuery`, `RenameVersionCommand`, `RestoreVersionCommand`, `DeleteVersionCommand` (not the published one), `DeleteAgentCommand`, `SetTagsCommand`, `ListAgentsQuery` (tags, search) | |
| | `ExportAgentQuery`, `ImportAgentCommand` | Versioned JSON (`prismrag.agent/1`); an export names its datasets by name and lists the models, datasets, tools and credentials it needs; an import maps datasets by name through `IDatasetDirectory` (Retrieval contracts, over `IDatasetCatalog.ReadableByNameAsync`), upgrades the canvas, and reports the models, datasets and tools the workspace lacks; never exports secrets |
| | `CanvasResourceChecker : ICanvasResourceChecker` | Existence and access checks for the resources a canvas names, found through the `x-prismrag-resource` annotations of the node types' schemas (design 04 section 4): models through `IModelResolver`, datasets the caller may read through `IDatasetDirectory`, tools in the catalogue; credentials from WP-6.8 |
| | `NodeCatalogQuery`, `ToolCatalogQuery` | `/catalog/nodes`, `/catalog/tools` |
| Endpoints | `/agents` CRUD, `/agents/{id}/tags`, `/agents/{id}/draft`, `/agents/{id}:validate`, `/agents/{id}:publish`, `/agents/{id}/versions…`, `/agents/{id}:export`, `/agents:import`, `/agents/templates`, `/catalog/nodes`, `/catalog/tools` | A key reads with `agents:run` and authors with `admin` |

**Tests** — `PrismRag.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentTests` | Unit | publish blocked with checklist errors · version numbers increase · published version immutable · restore copies into draft · cannot delete the published version |
| `DraftTests` | Component | autosave with entity tag · stale save → 412 · invalid JSON rejected · draft with warnings saves |
| `PublishTests` | Component | publish creates version and sets pointer · runs use the published version while the draft changes · notes stored |
| `AgentCommandsTests` | Component | created from a template · unknown template → 404 · list filtered by tag and by name · deleted agent gone · stale change → 412 |
| `ImportExportTests` | Component | round-trip equivalence (definition hash equal) · missing model, dataset and tool reported, not failed · export contains no secret values · another format, or a canvas version no upgrader reaches, refused |
| `AgentTemplatesSeedTests` (`PrismRag.Migrator.Tests`) | Integration | templates seeded · a changed one refreshed · a second run changes nothing |
| `SharingTests` | Component | workspace-scoped agent runnable by a viewer · editor edits but cannot delete or change scope |
| `CatalogTests` | Component | catalogue lists installed node and tool plugins with schemas |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** agents pass the authorization matrix and isolation suite.

---

### WP-6.4 — Sessions and run API

**Requirements:** FR-AGT-040…042, 046, 049, 050, 054 · **Size:** L

**Code** — module `Agents`

| Type | Responsibility |
|---|---|
| `AgentSession` (aggregate) → `SessionMessage` | Conversation variables, serialized framework session state, messages; offered to agent nodes as `IAgentSessionStore` (`PrismRag.AI`: history and session state, by session) |
| `AgentRuns.StartAsync` | Resolves definition (published, or draft for test runs with `mode=test`), validates Begin inputs (`BeginInputForm`), creates or continues the session, writes the user's message, admission, starts through `IWorkflowRunService` with an `AgentRunInput` |
| `AgentRuns.ReplyAsync`, `CancelAsync`, `RecordAsync`; `RunCompletedRecorder` | Suspension replies and cancellation; a run that ends writes its content and conversation variables to its session, when its stream ends or from `RunCompleted`. When another replica recorded the run between the check and the insert, the failed insert and the session's changes leave the change tracker, so that a later save of the same context (the inbox record of `agents.run_completed`) does not repeat them; a failure that is not such a duplicate is thrown (D-R1-27, owned by WP-6.3) |
| `AgentRuns.DebugAsync` | Runs one node of the draft after `debug.seed` (`PrismRag.AI`), which writes the supplied node outputs and `sys` and `conv` values |
| `IRunQueries` (`PrismRag.AI`) | List runs (status, date, session), get run (its status from the host while the row lags), get trace and transcript from the host's events, delete finished runs |
| `Attachments` | Run and session file uploads (the body is the file, its name in the query); on-demand parsing through `ParserSelector`; removed with the session, or when it expires untaken |
| `RunHistoryRetentionJob` | Retention of runs, events and attachments (`PrismRag:Agents`), on hosts with the `runs` role |
| Endpoints | `POST /agents/{id}/runs` (SSE), `GET /agents/{id}/runs`, `GET …/runs/{runId}`, `GET …/runs/{runId}/events` (SSE resume), `GET …/runs/{runId}/trace`, `POST …/runs/{runId}/responses`, `POST …/runs/{runId}/approvals`, `POST …/runs/{runId}:cancel`, `POST /agents/{id}/nodes/{nodeId}:debug`, `/agents/{id}/sessions…`, `/agents/{id}/attachments…` (with `…/{attachmentId}/text`) |

**Tests** — `PrismRag.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `StartRunTests` | Component (scripted nodes) | published version used by default · test mode uses draft · missing required Begin input → 400 with field · quota exceeded → 429 · events stream in contract order |
| `SessionTests` | Component | second message continues session state and variables · history budget applied · rename and delete |
| `RespondTests` | Component | reply resumes · reply to an answered request ignored · reply by another user rejected |
| `CancelTests` | Component | cancel within 2 s · partial outputs kept · cancelling a finished run is a no-op |
| `DebugNodeTests` | Component | node runs alone with supplied inputs and returns outputs and events |
| `TraceTests` | Component | trace tree reconstructs node order, timings, inputs and outputs summaries from events |
| `AttachmentTests` | Component | file available as `sys.files` · parsed on demand · not added to any dataset · removed with the session |
| `RunObserveTests` | Component | observer reconnect with last event id receives only later events · observer detaching does not cancel the run · runs listed by status, a member sees their own |
| `RunGuardTests` | Component | a run another replica records between the check and the insert is not written again by a later save of the same context, in the transaction a consumer opens (D-R1-27) |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** an API client can start, observe, answer and cancel runs for any published agent.

---

### WP-6.5 — Nodes: flow and data

**Requirements:** FR-AGT-010, 013…015, 023, 026, 027 · **Size:** L

**Code** — `PrismRag.Plugins.Nodes` (plugin `nodes.builtin`: one factory + executor + JSON Schema per node; enabled in the hosts' settings and the Compose profiles)

| Node | Key behaviour |
|---|---|
| `begin` | Modes conversational, task, webhook (the `modes` UI hint); input form field types (text, paragraph, dropdown, number, boolean, file, JSON) checked and coerced by `BeginInputForm`; seeds `sys` and `conv`; writes the form's values, `query`, `files`, `mode` and `greeting`. Of the Agent category: the catalogue takes a factory per type and canvas kind, and the Ingestion module's Begin is of the Ingestion category |
| `message` | Template render; streams as content events in pieces of at most 64 characters; attachments as `attachment` events; `saveToMemory` (no-op until Phase 7) |
| `await-response` | Builds `InputRequest` (free text or form schema); `RequestPort` binding; writes reply to outputs |
| `switch` | Ordered cases through `ConditionEvaluator`; one port per case plus `default` (`NodeDescriptor.ConfiguredOutputs`) |
| `text` | Split by delimiter(s) → `items`; merge: the template rendered → `text` |
| `variable-assigner` | Set, append, add, subtract, clear on `conv.<name>` and `loop.<name>` variables with type checks |
| `variable-aggregator` | First non-empty of its `sources` (references to alternative branch outputs) → `value` |

**Tests** — `PrismRag.Plugins.Nodes.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `<Node>NodeConformance` (each but Await response, which suspends where the kit's workflow expects it to go on) | Conformance | derives `TCK-NODE` |
| `BeginNodeTests` | Unit | each field type validated and coerced · optional fields · unknown input rejected · mode metadata exposed |
| `MessageNodeTests` | Unit | renders references · streams deltas · attachment event emitted |
| `AwaitResponseNodeTests` | Unit (lockstep) | suspends with request payload · form reply validated against schema · reply written to outputs |
| `SwitchNodeTests` | Unit | first matching case wins · default when none match · AND/OR groups |
| `TextNodeTests` | Unit | split with multiple delimiters · merge with template · empty input |
| `VariableAssignerNodeTests` | Unit | each operation · type mismatch error · loop scope only inside loop |
| `VariableAggregatorNodeTests` | Unit | picks the branch that ran · all empty → null |
| `FlowIntegrationTests` | Component | Begin → Switch → Message graphs run on the real run service with expected events |

**Coverage:** core thresholds for `PrismRag.Plugins.Nodes` · **Verify:** `test-unit`, `test-conformance`, `test-component`

---

### WP-6.6 — Nodes: Agent, Categorize, Retrieval

**Requirements:** FR-AGT-011, 012, 016, 056; design 04 §3, §5.3 · **Size:** XL

**Code** — `PrismRag.Plugins.Nodes` (plugin `nodes.builtin`), `PrismRag.AI`, `PrismRag.Agents` (`SubAgentDirectory`)

| Type | Responsibility |
|---|---|
| `AgentNodeFactory` + `AgentNodeExecutor` | Builds `AgentSpec` from config (model, parameters, system and user prompt templates, tools, MCP tools, sub-agents, datasets, memory, window size, max reflection rounds, retries and delay, tool timeout, citations, structured output schema); calls `AgentFactory`; `RunStreamingAsync`; forwards updates as events; outputs `content`, `structured`, `usage`, `references`. Tools come from `IAgentToolSource` (`PrismRag.AI`), which WP-6.8's tool framework implements; a node that names a tool where none is registered fails with `agent.unavailable` |
| `CompactionSelector` + `ContextWindowGuard` | Design 04 §3.4: sliding window for an explicit window size; automatic pipeline strategy at 80 % of the input budget (the window less the answer's tokens); off, where `ContextWindowGuard` refuses a request over the window with `agent.context_exceeded`. Nodes reach it through `CompactionSelector.ProviderFor` only (design 04 §14) |
| `StructuredOutputHandler` | JSON Schema response format; one repair retry on invalid JSON; error on second failure |
| `AgentCitationHandler` + `CitationRegistry` | Applies `ICitationService` to the final content when citations are on: against the node's own datasets' passages, or else the run's citation registry, kept in the run's state, where Retrieval nodes number their sources across the run |
| `CategorizeNodeFactory` + executor | Chat model: structured output choosing one category name from the list with descriptions and examples; decision model: probability per category in batches of ≤ 16 with a 30 s overall limit, highest score wins, ties by order, all-zero → default; output `category_name` and scores |
| `RetrievalNodeFactory` + executor | Query reference; datasets (memories in Phase 7); all retrieval settings; outputs `formalized_content` (source blocks) and `results`; registers sources for citations |
| `SubAgentBinder` + `ChildRunSubAgentInvoker` | Other agents' published versions (`ISubAgentDirectory`) as `AIFunction`s, each call a child run through `IChildRunCoordinator`, its answer the child's content; none bound at the depth limit, at most 10 calls per activation, the child's tokens added to the node's |

**Tests** — `PrismRag.Plugins.Nodes.Tests`, `PrismRag.AI.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `AgentNodeConformance`, `CategorizeNodeConformance`, `RetrievalNodeConformance` | Conformance | derive `TCK-NODE` |
| `AgentPartsTests` | Unit | structured output parsed with or without a fence, problems listed · a tool over its time limit cancelled and the model told · the registry numbers sources across the run |
| `AgentNodeExecutorTests` | Unit (scripted chat client) | prompts rendered with references · content streamed as events · tool call round trip produces tool events · max reflection rounds stops the loop with a final answer · retry on transient model error with delay · structured output parsed into `structured` · invalid JSON repaired once · citations attached from registry · usage aggregated |
| `CompactionSelectorTests` | Unit | window size N → sliding window · automatic triggers at threshold · off → error when over window |
| `LongSessionCompactionTests` | Component | 200 scripted turns never exceed the model window (asserted on received token counts) |
| `CategorizeNodeTests` | Unit | chat model picks category → matching port · unknown category from model → default · decision model: highest score, tie by order, all zero → default, more than 16 categories batched, timeout → node error |
| `RetrievalNodeTests` | Unit | settings passed to `IRetrievalService` · formatted content matches the knowledge format · empty result → empty outputs, not an error |
| `SubAgentBinderTests` | Component | sub-agent invoked as a tool and its answer returned · depth limit blocks recursion · sub-agent usage attributed to the parent run |
| `AgentNodeCassetteTests` | Component (replay) | sessions for three canonical flows (tool use, structured output, retrieval-grounded answer), written by hand in the shape a model answers in until a model account records them (see the deviations) |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-conformance`, `test-component`

---

### WP-6.7 — Nodes: Iteration, Loop, Parallel

**Requirements:** FR-AGT-017…019 · **Size:** L

**Code** — `PrismRag.Plugins.Nodes` (plugin `nodes.builtin`), `PrismRag.AI` (`ItemBodies`, `ItemInputExecutor`, `ItemOutputExecutor`, `CanvasCompiler.CompileItemBody`, `IContainerNodeCompiler.HasBranches` and `BodySettings`)

| Type | Responsibility |
|---|---|
| `LoopNodeFactory` (head) + `LoopContainerCompiler` (tail) | Loop variables and `index` initialised at the head; termination condition `until` and maximum count `maxCount` (required, 1–100, 10 in the editor) at the tail; conditional back-edge on `loop:next`; outputs the variables and `count` |
| `IterationNodeFactory` + `IterationContainerCompiler` | Body compiled to a separate workflow by the run service for each child run (`<hash>:<containerId>`); one child run per item through `ChildRunCoordinator`; maximum concurrency (0 or 1 sequential, at most 16); named `outputs` collected into arrays in input order; `onItemFailure` fail or collect (`errors`); the item as `{{item}}`; the parent's `sys`, `conv` and node outputs passed to each child |
| `ParallelNodeFactory` + `ParallelContainerCompiler` + join executor | An edge to each branch entry; a join that counts branches; the node's `outputs` resolved over the branches' nodes; a branch ending on its error port applies the node's error policy |

**Tests** — `PrismRag.Plugins.Nodes.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `LoopNodeTests` | Unit (lockstep) | exits when condition met · stops at maximum count · count 0 or missing rejected at validation · loop variables updated across iterations · nested loop |
| `IterationNodeTests` | Component | sequential preserves order · concurrency 4 preserves output order · empty array → empty outputs · item failure policy (resume: `IterationExecutorTests`) |
| `ParallelNodeTests` | Unit (lockstep) | all branches run · join waits for all · one branch failing triggers the node's error policy |
| `LoopNodeConformance`, `IterationNodeConformance`, `ParallelNodeConformance` | Conformance | `TCK-NODE` for each |
| `IterationExecutorTests` | Unit | a resumed parent asks for the same children (the coordinator re-attaches, WP-6.2) · outputs collected in order with null for a failed item · body versions |
| `ContainerGoldenGraphs` | Unit | compiled graph descriptions match golden files |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-conformance`

---

### WP-6.8 — Tool framework and built-in tools

**Requirements:** FR-TOOL-001, 002, 004, 005; FR-AGT-021, 030, 045; FR-RET-041; NFR-SEC-009, 010 · **Size:** XL

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `AgentToolConformanceTests<TFixture>` (`TCK-TOOL`), `WebSearchConformanceTests<TFixture>` (`TCK-WEBSEARCH`) | Schema validity, argument validation, SSRF guard use, no credential in results |
| `PrismRag.Agents` | `ToolCatalog`, `ToolActivator` | Descriptor registry; `ToolActivator` is the `IAgentToolSource` of WP-6.6: builds `ToolActivationContext` (workspace, run, user, node config, revealed credentials, guarded `HttpClient`, sandbox handle, the node's source collector and the scope's services through `GetService`) |
| | `ToolCredential` aggregate + endpoints `/tool-credentials` | Named credentials per workspace (table `tool_credentials`, row-level security, migration `ToolCredentials`); the value in the secret store by `SecretRef`, never returned; listed with `Read`, changed with `ManageIntegrations`; a tool's settings name them as `credential` or `credentials: { kind: name }` |
| | `ApprovalToolWrapper` | Wraps `AIFunction`s that require approval as `ApprovalRequiredAIFunction`; the Agent node suspends on `ToolApprovalRequestContent` with an approval request, keeps its conversation in the run's state, and resumes with the reply as `ToolApprovalResponseContent` |
| | `ToolLoopGuard` | Detects repeated identical calls; returns an explanatory result after the limit |
| | `ToolResultPolicy` | Size cap, delimiting as data, redaction of credential values |
| `PrismRag.Infrastructure/Http` | `IGuardedHttpClientFactory`, `GuardedHttpClientFactory`, `OutboundHttpOptions` (`PrismRag:Http:Outbound`), `CappedContent` | SSRF-guarded clients for all tool, node and connector outbound calls (extends WP-2.8): every connection, a redirect's included, checked at connection time; timeout, redirect limit, size cap |
| `PrismRag.Plugins.Tools.Retrieval` | `RetrievalToolProvider` (`search_datasets`) | Dataset search as an `AIFunction`; registers sources with the node's `RunSourceCollector`, which the node adds to the citation registry |
| `PrismRag.Plugins.Tools.Http` | `HttpRequestNodeFactory` + executor | Method, URL, headers, query, body templates; timeout; retries; response parsing (JSON, text); size cap |
| `PrismRag.Plugins.Tools.Web` | `WebSearchToolProvider`, `WebFetchToolProvider` | Search through `IWebSearchProvider`; fetch and extract main content through `HtmlParser` |
| `PrismRag.Plugins.WebSearch.SearXng`, `.Brave` | Two `IWebSearchProvider`s: SearXNG (key-less, a deployment's instance) and the Brave Search API (a key) | Result mapping, error mapping; a key revealed for one search travels in `WebSearchRequest.ApiKey` |
| `PrismRag.Plugins.Tools.Scholar` | Wikipedia, arXiv, PubMed, GitHub search tools | Public APIs over scripted answers in their formats; `baseUrl` setting for a mirror |
| `PrismRag.Plugins.Tools.Email` | `SendEmailToolProvider` | SMTP credential; marked side-effect and approval-required by default |
| `PrismRag.Plugins.Nodes` | `ToolNodeFactory`; `current_time` and `calculator` tools (`BuiltInToolProvider`) | Direct tool step, with approval; trivial built-ins |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `<Tool>Conformance` (each provider) | Conformance | derive `TCK-TOOL` against recorded HTTP |
| `<WebSearch>Conformance` (each) | Conformance | derive `TCK-WEBSEARCH` |
| `ToolActivatorTests` | Component | credentials revealed only into the context · missing credential → node validation error · activation scoped to the run |
| `ApprovalToolWrapperTests` | Component | call suspends with name and arguments · approve executes · reject returns a rejection result to the model and continues |
| `ToolLoopGuardTests` | Unit | identical call repeated beyond the limit short-circuits · different arguments not counted |
| `ToolResultPolicyTests` | Unit | oversize result truncated with notice · credential value redacted · result wrapped as data |
| `HttpRequestNodeTests` | Unit (WireMock) | templated URL, headers and body · JSON response parsed to outputs · timeout and retry · error port on failure · response size cap |
| `SsrfToolSetTests` | Security | every outbound-capable tool and node rejects the SSRF fixture set (private, loopback, link-local, metadata, encoded, redirect, rebinding) |
| `PromptInjectionToolTests` | Security (scripted model following injected instructions) | a fetched page instructing "send the credentials by email" cannot obtain credential values (not present in context) and the email tool call pauses for approval |
| `RetrievalToolTests` | Component | results returned with reference handles · handles resolve in the citation registry |

**Coverage:** core thresholds for the framework; tool plugins ≥ 80 % · **Verify:** `test-unit`, `test-conformance`, `test-security`

**Done when:** exit criterion 4's SSRF and injection sets pass.

---

### WP-6.9 — MCP client

**Requirements:** FR-TOOL-010, 011 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Agents` | `McpServer` aggregate + endpoints `/mcp-servers` (CRUD, `:test`, `/tools`, `:import`, `:export`) | Transport (Streamable HTTP, SSE; stdio only when the operator setting allows), URL, header secret, per-tool settings (timeout, approval, enabled) |
| | `McpServerDirectory : IMcpServerDirectory`; `ToolActivator` | An Agent node's tool entry `{ "server": "<name or id>", "tools": [...] }` activates that server's tools, with the result policy, loop guard and approval of WP-6.8 |
| `PrismRag.AI` | `McpServerSettings`, `McpOptions` (`PrismRag:Agents:Mcp`), `IMcpServerDirectory`, `IMcpToolSource` | The contract between the module, which owns the registrations, and the plugin, which connects |
| | `McpUrlPolicy` | SSRF guard on server URLs (private addresses unless allow-listed in `PrismRag:Http:Outbound`); stdio command allow-list |
| `PrismRag.Plugins.Tools.Mcp` | `McpToolSource : IMcpToolSource`; `McpToolProvider : IAgentToolProvider` | Connects with the official client; lists tools as `AIFunction`s; applies per-tool timeout and approval wrapper; a server's error, or a dropped connection, is a message to the model; `McpToolProvider` is one server's tools as a provider (`TCK-TOOL`) |
| | `McpConnectionPool` | Pool per (workspace, server, version); idle expiry; reconnect with backoff; a call on a dropped connection made once more on a new one; tool-list cache cleared on the server's change notification and listed again after `ToolListRefresh` |
| `PrismRag.Testing.ApiHost` | `McpTestServer` | An MCP server with sessions on loopback, in the test process |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `McpServerTests` | Component | create, test (lists tools), update, delete · header secret masked · stdio rejected when not enabled · private URL rejected unless allow-listed · a server that does not answer fails its test · only a member who manages integrations changes servers · an Agent node's MCP tools activated by server name |
| `McpToolProviderTests` | Component (in-process MCP test server) | tools appear with schemas · call returns result, sent with the server's headers · per-tool timeout enforced · approval-required tool wrapped for approval (the Agent node's suspension is WP-6.8's) · disabled tool left out · server error mapped · unreachable, private and stdio servers refused |
| `McpConnectionPoolTests` | Component (fake time) | connection reused · idle connection closed · reconnect after drop · tool list refreshed on change notification |
| `McpImportExportTests` | Component | import of a standard server-list document creates registrations; export omits secrets |
| `McpToolConformance` | Conformance | `TCK-TOOL` for the provider |

**Coverage:** core thresholds for Agents types; plugin ≥ 80 % · **Verify:** `test-component`, `test-conformance`

---

### WP-6.10 — Code sandbox

**Requirements:** FR-TOOL-020…022; FR-AGT-020; FR-ADM-004; NFR-SEC-011 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Abstractions` | `ISandboxAccess`; `SandboxDescriptor.SettingsSchema`; `SandboxRequest.Settings` | The operator's sandbox with its saved settings; a provider's settings as a schema |
| `PrismRag.Abstractions.Agents` | `NodeDescriptor.RequiresSandbox`, `ConfiguredValues`; `ToolDescriptor.RequiresSandbox` | What runs code; the outputs a node declares in its configuration |
| `PrismRag.Infrastructure` | `SandboxAccess : ISandboxAccess`; settings `sandbox.provider`, `sandbox.settings` | The selection (the runtime setting, else the deployment's configuration) with the settings, secrets revealed, applied to each request |
| `PrismRag.Agents` | `CanvasResourceChecker`; `ToolActivator` | `canvas.sandbox_missing` on a node or tool that runs code when no sandbox is configured; only a tool that runs code is handed the sandbox |
| `PrismRag.Conformance` | `CodeSandboxConformanceTests<TFixture>` (`TCK-SANDBOX`) | Result capture, limits, isolation, file exchange |
| `PrismRag.Plugins.Sandbox.Container` | `ContainerSandbox : ICodeSandbox` | Short-lived containers from digest-pinned language images; no network by default; read-only root; non-root; CPU, memory, process and time limits; input and output files through a temporary volume; warm pool |
| `PrismRag.Plugins.Sandbox.Remote` | `RemoteSandbox : ICodeSandbox` + **remote sandbox protocol** | `POST /execute` (code, language, limits, file references) → result |
| `PrismRag.Plugins.Tools.Code` | `CodeNodeFactory` + executor; `CodeExecutionToolProvider` | Declared inputs and outputs; result mapping; attachments for produced files |
| `PrismRag.Platform` | `SandboxAdministration`; endpoints `GET /admin/sandbox/providers` (each with its schema), `GET` and `PUT /admin/sandbox`, `POST /admin/sandbox:test` | Provider selection and configuration from plugin schemas; `writeOnly` settings in the secret store |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ContainerSandboxConformance`, `RemoteSandboxConformance` | Conformance | derive `TCK-SANDBOX` (remote against a fake executor) |
| `SandboxEscapeTests` | Security (container provider) | reading host files fails · outbound network fails · internal service address fails · fork bomb contained by process limit · memory bomb killed · infinite loop killed at time limit · output flood truncated · runs as non-root |
| `CodeNodeTests` | Component (fake sandbox) | inputs passed · outputs mapped by name · error output → error policy · produced file becomes an attachment · input files read from the workspace only · no sandbox configured → failure with guidance · the code tool |
| `SandboxRequirementTests` | Component | no sandbox configured → checklist issue with guidance on a node and a tool that run code · only a tool that runs code is handed the sandbox |
| `SandboxAdminTests` | Component | provider list and schema · save configuration · test runs a trivial script · only platform admin |

**Coverage:** plugins ≥ 80 % line · **Verify:** `test-conformance`, `test-security`

**Done when:** exit criterion 3 holds for sandbox providers and the escape set passes.

---

### WP-6.11 — Webhook triggers, publishing and embed endpoints

**Requirements:** FR-AGT-051, 053; FR-ID-031 · **Size:** L

**Code** — module `Agents`

| Type | Responsibility |
|---|---|
| `AgentWebhook` (entity) | Path token, allowed methods, security (none, token header, basic, HMAC-SHA256 with timestamp tolerance, JWT), secret reference, IP allow-list, request schema, response mode, body limit |
| `WebhookSecurityValidator` | Constant-time comparisons; timestamp window; client address only through trusted proxies |
| `WebhookEndpoint` | `/api/v1/hooks/agents/{agentId}/{pathToken}` for allowed methods; schema validation (`application/json`); multipart → 501; accepted mode → 202 with run id (detached run); final mode → waits up to the limit then returns outputs or 202 |
| `WebhookCallLog` | Partitioned log with outcome and latency |
| `Webhooks`; routes `/agents/{agentId}/webhooks` (list, create), `/{webhookId}` (get, update, revoke), `:rotate`, `/calls` | Settings, rotation and revocation; the secret shown once |
| `WebhookReceiver`, `RunActor` | The checks in order; the run as the agent's owner in a session of the webhook's; accepted and final modes; the call logged |
| `Publishing`; routes `/agents/{agentId}/publishing`, `/embed-tokens` | Public flag and input-form exposure (`agents.is_public`, `expose_inputs`); tokens issued through `IEmbedTokens` (Identity contracts), their origins the token's own |
| Public endpoints | `/api/v1/public/agents/{id}` (metadata, inputs), `…/runs` (SSE), `…/runs/{id}/responses`, `…/attachments` — embed-token authenticated, runs in a session of the token's |
| `ApiSettings.WebhookPerMinute` | The route class `Webhook`: calls a minute per client address and webhook |

**Tests** — `PrismRag.Agents.Tests`, `PrismRag.Security.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `WebhookSecurityValidatorTests` | Unit | each scheme: valid passes, invalid fails · HMAC with stale timestamp rejected · replay inside the window with the same signature rejected by nonce cache · IP allow-list uses the forwarded address only from trusted proxies |
| `WebhookEndpointTests` | Component | method not allowed → 405 · schema violation → 400 with fields · multipart → 501 · accepted mode returns 202 and runs detached · final mode returns outputs · final mode timeout → 202 · body over limit → 413 · call logged |
| `WebhookRotationTests` | Component | rotated secret takes effect; old secret rejected · revoked webhook → 404 |
| `PublicAgentEndpointsTests` | Component | embed token runs its agent, in a session of its own, and answers its requests · token for another agent rejected · origin not allowed rejected · management endpoints reject embed tokens · revoked token rejected · publishing needs a published version, a token a public agent · rate limit per token |
| `WebhookAbuseTests` | Security | signature brute-force rate-limited · error responses do not reveal which check failed |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-security`

---

### WP-6.12 — OpenAI-compatible API for agents and raw models

**Requirements:** FR-API-010 (agents, raw models, embeddings) · **Size:** M

**Code** — `PrismRag.Api/OpenAICompat`

| Type | Responsibility |
|---|---|
| `ModelTargetResolver` | `assistant/{id}`, `agent/{id}`, or a configured `model@instance@provider` |
| `AgentCompletionAdapter`, `AgentCompletionWriter` | Maps a chat-completions call to a run of the published agent (last user message → `sys.query`; `conversation_id` → session); run events → chunks; suspension → a final assistant message describing the pending input with `finish_reason: "stop"` and the extension field `pending_request` carrying the run and the request id; `run_id` on every answer |
| `IAgentCompletions` (Agents contracts), `AgentCompletions` (Agents) | The published agents the caller may run (scope `agents:run`), and runs of them as the run routes start them |
| `RawModelCompletionAdapter`, `RawChatRequest`, `RawChatResponses` | Direct pass-through to the gateway client including `tools`, `tool_choice` and `response_format`; tool calls back to the caller; feature `openai.chat` |
| `EmbeddingsEndpoint` | `POST /openai/v1/embeddings` through the gateway generator, floats or base64; feature `openai.embeddings`; scope `chat:use` |
| `IModelDirectory` (Models contracts), `ModelDirectory` (Models); `ModelsEndpoint` | `/models` lists the workspace's chat and embedding models and the runnable agents beside the assistants |

**Tests** — `PrismRag.Api.Tests/OpenAICompat`

| Test class | Tier | Cases |
|---|---|---|
| `AgentCompletionAdapterTests` (`PrismRag.Agents.Tests`) | Component | agent run streamed as chunks · session continued by `conversation_id` · suspended run surfaced with request id · unpublished agent → 404 · key without `agents:run` → 403 · `/models` lists runnable agents |
| `RawModelCompletionTests` | Component | tools round trip passes through · options and response format reach the model · usage metered under the caller · model not enabled → 404 |
| `EmbeddingsEndpointTests` | Component | shape, order, usage · base64 · key scope required |
| `OpenAIClientAgentCompatibilityTests` | E2E | official client streams an agent answer |

**Coverage:** default thresholds · **Verify:** `test-component`, `test-e2e`

---

### WP-6.13 — Custom ingestion pipelines

**Requirements:** FR-ING-030…033; FR-DS-006 (custom) · **Size:** L

**Code** — module `Ingestion`

| Type | Responsibility |
|---|---|
| `IngestionPipeline` (aggregate, `IShareable`) → `IngestionPipelineVersion`; tables `pipelines`, `pipeline_versions` with row-level security | Draft, checklist, publish immutable numbered versions, sharing scope; a deleted pipeline keeps its versions for the datasets that pin them |
| `Pipelines` (service), `PipelineCanvas`, `PipelineRefResolver` | Create, save draft, validate, publish, list versions, export, import (same shapes as agents); the checklist adds every model the nodes name that the workspace cannot use |
| `PipelineTestRuns`, `PipelineTestCanvases`, `PipelineTestSample` | Runs a draft or version on an uploaded sample with Begin given the sample and a sink Indexer; returns per-stage outputs (parsed blocks, chunks, enrichment) read from the run's stage results; removes the sample, the results and the hand-off when the run ends; no dataset writes |
| `TitleChunkerNodeFactory` | The node type `chunker.title`: the chunker stage with the title chunker |
| `IPipelineVersionDirectory` (Knowledge contracts), `PipelineVersionDirectory` (Ingestion); `Dataset` update (Knowledge) | Parsing mode may reference a `PipelineVersionId` (`pipelineVersionId` on create and update; the empty id unpins); only a published version of a pipeline the caller may read is selectable; pinned until changed |
| `BuiltInPipelineCatalog.RefFor`, `PipelineDefinitionSource`, `BuiltInPipelineResolver.Custom` | A pinned version runs as `pipeline:{versionId}`; its nodes keep their settings, and a node without settings takes the dataset's |
| Endpoints | `/pipelines…` (CRUD, draft, validate, publish, versions, export, import), `POST /pipelines/{id}:test?name=…&version=…` (the sample as the body; SSE with stage events and a final `test.completed`), `GET /pipelines?type=builtin` |

**Tests** — `PrismRag.Ingestion.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `PipelineTests` | Unit | publish requires an empty error checklist · versions immutable |
| `PipelineValidationTests` | Unit | cardinality rules as checklist items · chunker-to-chunker connection rejected · a custom pipeline's node settings kept |
| `PipelineEndpointTests` | Component | create, edit, validate, publish, list, export, import, delete · import reports missing models and node types |
| `PipelineTestRunTests` | Component | stage outputs returned · index unchanged (record count equal before and after) · temporary blobs removed when the run ends · a version tested · a draft with errors refused |
| `DatasetPipelinePinningTests` | Component | dataset keeps using the pinned version after a new publish · only published versions selectable · shared pipeline selectable by members |
| `CustomPipelineEndToEndTests` | Integration | Begin → Parser → Title chunker → Transformer → Indexer on a fixture document |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-integration`

---

### WP-6.14 — Chat attachments and assistant publishing

**Requirements:** FR-CHAT-013, 015, 019 · **Size:** M

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.AI/Context` | `AttachmentContextProvider`, `AttachedText`, `AttachedImage` | Parsed text of conversation attachments within a budget; images passed as image content to vision-capable models, refused for others (`chat.attachment_needs_vision`) |
| `PrismRag.Conversations` | `ChatAttachment` (table `chat_attachments`), `ChatAttachments`; `/assistants/{id}/attachments` (upload, get); `CompletionRequest.attachments` | A document is parsed when it is uploaded and only its text kept; the attached text shares the knowledge budget |
| | `AssistantPublishing`, `AssistantPublishSettingsDto` (`assistants.is_public`); `/assistants/{id}/publishing`, `/embed-tokens`; public endpoints `/api/v1/public/assistants/{id}` (info), `…/completions` (SSE), `…/conversations`, `…/attachments` | Embed-token authenticated; answered as the assistant's owner in conversations keyed by the token and an anonymous visitor id (`X-PrismRag-Visitor`, `conversations.external_user`) |
| | `FeedbackExport`; `GET /assistants/{id}/feedback:export?from=&to=` | CSV export per assistant, cells never read as formulas |
| `PrismRag.Identity`, `PrismRag.Api` | `IEmbedTokens.OriginsAsync`; `StaticClient` | The public page is sent with `frame-ancestors` set to its token's origins; a token admits the platform's own origin, from which its public page calls |
| `prismrag-web/public/embed` | Widget loader `v1.js` | Dependency-free script served at `/embed/v1.js`; mounts an iframe to the public route; reads the assistant, token, theme, locale, title and size from data attributes |
| `prismrag-web/src/features/public` | `PublicChatPage` | Public route `/public/assistants/:id?token=` used by the widget and by share links; embed-token session only |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `AttachmentContextProviderTests` | Unit | text attachment content supplied within budget · image to a vision model as image content · image to a non-vision model rejected with a clear error |
| `ChatAttachmentTests` | Component | attached PDF answerable without touching any dataset · image refused for a model without vision · unknown or unreadable attachments refused |
| `PublicAssistantEndpointsTests` | Component | embed token restricted to its assistant · origin check · visitor conversations isolated from each other and from the owner's · revoked token refused |
| `PublicChatPage` (`prismrag-web`) | Unit | opens with the token, greets, streams answers in the visitor's conversation · unavailable without a usable token · a failed answer said |
| `FeedbackExportTests` | Component | export contains ratings and comments in range |
| `WidgetScriptTests` | UI | widget mounts on an allowed origin and is blocked on another |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-ui`

---

### WP-6.15 — Canvas editor

**Requirements:** FR-AGT-001, 003, 004; NFR-PERF-020; design 08 §4.3 · **Size:** XL

**Code** — `prismrag-web/src/canvas`, `prismrag-web/src/features/agents`, `prismrag-web/src/features/pipelines`

The editor is built on `@xyflow/react`, following the patterns recorded by WP-0.8 in its [report](../Prism-RAG/spikes/canvas/REPORT.md): section 5 for containers, the keyboard model and the editor store, and section 6 for the limitations of the library that this work package designs around (the change-set API of version 13, a header that children must not cover, a drag handle for containers, and the editor owning the keyboard).

| Item | Responsibility |
|---|---|
| `FlowCanvas` | The graph surface: custom node and edge types, typed handles with connection validation, parent nodes for containers with child confinement, selection, pan/zoom, minimap, zoom to fit, automatic layout through `@dagrejs/dagre`, keyboard operation (arrow-key focus, keyboard connect mode, delete, duplicate) |
| `canvasStore` (Zustand) | Canvas document (nodes, edges, variables, layout) as the single source of truth; selection; clipboard; patch-based undo/redo; dirty tracking; narrow selectors so that dragging one node re-renders only that node and its edges |
| `canvasSerializer` | Store ↔ server canvas document (`schemaVersion`, nodes, edges, variables, layout); stable node ids; round-trip without loss |
| `NodePalette` | Catalogue-driven; contextual add menu from an output handle offering only valid node types; pipeline cardinality rules; a node added from the palette follows the node in focus, connected from it, unless the person unticks it |
| `NodeCard` components | Generated from `NodeDescriptor`; custom cards for agent, switch, categorize and container nodes; memoised |
| `NodeConfigPanel` | `SchemaForm` with UI hints; custom panels: prompt editor with variable picker, condition builder, tool selector (catalogue + MCP), structured-output schema editor, heading-rule editor (pipelines) |
| `VariablePicker` | `/` and `{{` triggers; scoped, type-filtered suggestions |
| `ChecklistPanel` | Server validation results; click to focus node |
| `useDraftSync` | Debounced autosave with entity tag; conflict resolution prompt; edits queued while offline. A pipeline's draft has no entity tag (WP-6.13), so the last save wins there |
| `VersionsPanel` | List, view, restore, publish with notes and diff summary |
| `AgentEditorPage`, `PipelineEditorPage` | Compose the above |
| `NodeCatalogItem` (Agents contracts) | Also carries each type's `inputs`, `configuredOutputs` and `configuredValues`, from which the canvas draws the handles of a node and checks a connection |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `prismrag-web` (Vitest, `src/canvas`) | `CanvasStateTests` (`CanvasState.test.ts`) | Unit | add, connect, delete, duplicate · undo and redo restore exact documents · copy/paste remaps ids · container membership maintained · invalid connection (type mismatch, second edge into a single-input handle, cycle outside a loop) rejected |
| | `CanvasSerializerTests` | Unit | store → document → store round-trip is lossless for every fixture canvas · node ids stable · layout kept separate from semantics · unknown node type preserved, not dropped |
| | `FlowCanvasTests` | Unit | custom node renders handles from the descriptor · keyboard connect mode creates an edge · delete key removes the selection · child node cannot leave its parent · dragging one node does not re-render others (render-count probe) |
| | `NodePaletteTests` | Unit | contextual menu offers only valid types · second Parser not offered in a pipeline |
| | `NodeConfigPanelTests` | Unit | form generated from schema · validation messages · custom panels emit config |
| | `VariablePickerTests` | Unit | lists upstream outputs only · filters by expected type · inserts a well-formed reference |
| | `DraftSyncTests` | Unit (fake time) | debounced save · conflict prompts and reloads · offline edits queued |
| | `ChecklistPanelTests`, `VersionsPanelTests` | Unit | issue click focuses node · publish disabled with errors · restore confirms |
| `PrismRag.UI.E2E` | `CanvasEditingTests` | UI | build a five-node agent by mouse and by keyboard only · save, reload, publish |
| | `CanvasPerformanceTests` | UI | 100 nodes / 150 edges: open ≤ 2 s; drag and pan ≥ 30 frames/s (each the median of five after one that warms up) |
| | `CanvasAccessibilityTests` | UI | automated audit; keyboard path for add, connect, configure, delete |

**Coverage:** web group thresholds · **Verify:** `ci-pr`, `test-ui`

**Done when:** exit criterion 6 holds.

---

### WP-6.16 — Run, trace and settings UI

**Requirements:** FR-AGT-040, 041, 050, 051, 053; FR-TOOL-004, 010 · **Size:** L

**Code** — `prismrag-web/src/features/agents`, `prismrag-web/src/features/settings`, `prismrag-web/src/features/public`

| Item | Responsibility |
|---|---|
| `RunPanel` | Begin input form; streamed messages; input and approval prompts; stop |
| `RunOverlay` | Node state badges on the canvas (running, done, failed, waiting), duration and usage: the run panel writes each node's state to the canvas store, and each card draws its own |
| `TracePanel` | Node tree with inputs, outputs, events; tool call details; errors |
| `DebugNodeDialog` | Supply inputs; show outputs and events |
| `RunHistoryPage` | Filterable list; open a past run in the trace viewer |
| `TriggersPage` | Webhook URL, methods, security, schema, response mode, rotate/revoke, call log |
| `EmbedDialog` | Token issue, allowed origins, snippet |
| `AgentListPage`, `TemplateGalleryPage` | Tags, search; create from template |
| `McpServersPage`, `ToolCredentialsPage` | Register and test servers; manage credentials |
| `PublicAgentPage`, `PublicChatPage` | Public shells used by the widget: `/public/agents/:agentId` and `/public/assistants/:assistantId`, opened by the embed token in the address |
| `PipelineTestRunPanel` | Sample upload; per-stage inspectors |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `prismrag-web` (Vitest) | `RunPanelTests` | Unit (fake event source) | form from Begin inputs · streamed content · input request shows a form and posts the reply · approval prompt approve/reject · stop |
| | `TracePanelTests` | Unit | tree built from events · failed node highlighted with error · tool call arguments and result summarised |
| | `TriggersPageTests`, `EmbedDialogTests`, `McpServersPageTests` | Unit | secret shown once · rotate confirms · snippet reflects settings · test server lists tools |
| `PrismRag.UI.E2E` | `JourneyJ3Tests` | UI | journey J3 with scripted models and a fake order API, from the Knowledge Q&A template: the greeting and reply edited, an HTTP request node added, a test run whose order branch fails, the trace, the node debugged alone and fixed, version 1 published and embedded, the draft edited while version 1 stays in production |
| | `PublicPagesTests` | UI | public agent page with an embed token; accessibility audit |

**Coverage:** web group thresholds · **Verify:** `ci-pr`, `test-ui`

**Done when:** exit criterion 1 holds.

---

### WP-6.17 — Agent templates and phase checks

**Requirements:** FR-AGT-002; E3-3, E3-4, E3-9 (agent parts) · **Size:** L

**Code**

| Item | Content |
|---|---|
| `src/Modules/Agents/PrismRag.Agents/Templates/*.json` | At least 12 templates: knowledge Q&A, customer support with routing, research with web search, SQL assistant (placeholder until Phase 8 node), document summariser, report generator, multi-agent supervisor, translation, form-filling with await-response, webhook-triggered classifier, iteration over files, reflection loop |
| Seeding | The migrator's seed `agent-templates` of WP-6.3: idempotent, one row per slug and locale, refreshed on every run |
| `tests/PrismRag.E2E.Tests/Templates` | `TemplateRegressionTests`: every template instantiated, validated (empty error checklist) and run with scripted models and fake tools to its expected final message |
| `tests/PrismRag.E2E.Tests/Chaos` | `DurableRunChaosTests`: kill API host during a streamed run (observer reconnects, run completes on a worker); kill worker during a detached run (a webhook's run, which starts on the API host that took the call: that host is killed first, so that a worker holds the run, then the worker); restart all hosts while runs are suspended. The replicas are API test hosts in process on one database (`ApiTestHostOptions.Database`), and a replica is killed through the built-in workflow host's `Kill`, which stops its executions where they are and releases no lease. The target `test-chaos` runs `Category=Chaos`, in `ci-nightly`; the end-to-end project carries no assembly category, and each class states its tier |
| Documentation | Canvas guide, node reference generated from descriptors (`NodeReference.Render` in `PrismRag.AI`; `docs/reference/nodes.md`, written by `NodeReferenceDocTests` with `PRISMRAG_UPDATE_DOCS=1`), tool reference, webhook guide, sandbox setup |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `TemplateRegressionTests` | E2E | one case per template |
| `DurableRunChaosTests` | Chaos | three scenarios above; no lost runs, no duplicated non-idempotent effects; run once per shipped workflow host |
| `JourneyJ3OnPrismWorkflowTests` | E2E | journey J3 through the API with `workflowhost.prismworkflow` selected, with scripted models and the fake order API; every run of the journey is a Prism Workflow instance (in `tests/PrismRag.E2E.Tests/PrismWorkflow`; skipped with a stated reason if WP-6.18 is withdrawn or moved) |
| `NodeReferenceDocTests` | Unit | generated node reference covers every catalogue entry |
| Security suites | Security | SSRF set, sandbox-escape set and prompt-injection fixtures re-run across all nodes and tools |

**Verify:** `./build.ps1 ci-pr`, `./build.ps1 ci-nightly`

**Done when:** all exit criteria of this phase hold.

---

### WP-6.18 — Prism Workflow host

**Requirements:** FR-EXT-010; NFR-SEC (workspace isolation, as for every store); ADR-006, ADR-015, ADR-022, ADR-028; design 04 §6.7 · **Depends on:** 3.14, 6.2, 6.4, 1.2, 1.4 · **Size:** XL

**Built only if** the report of WP-3.14 shows that the conditions of ADR-028, third point, hold. If one cannot be met, this work package is marked *Withdrawn* with FR-EXT-010 by a new decision record, and exit criterion 7 of the phase falls away. If they can be met but are not yet when the other work packages of the phase are done, the provider should not hold release R3: it then moves to R4 with a row in the deviations log.

**Moved to R4** on 2026-12-11. The probe found the changes Prism Workflow needs (decision D12) not yet made, and release 1.0 (R1, R2 and R3 together) does not wait for them; FR-EXT-010 moves with it, and the second half of exit criterion 7 of the phase falls away for release 1.0.

**Built on 2026-12-12** on Flowline 1.1.0, after the probe's re-run found the four conditions met (WP-3.14, report section 6). 1.1.0 is not yet on nuget.org: `nuget.config` maps `PrismAI.Workflow` and `PrismAI.Workflow.Testing` to a local folder feed (`flowline-local`), so the branch that carries this work package is merged only after the owner publishes it. **Moved to Flowline 1.1.1 on 2026-12-13**, the release published from the same branch with the fixes CI found after 1.1.0 (a dispatcher that can be stopped after it is disposed, thread-safe DSL schema validation, and flaky tests). Both packages restore from nuget.org: the local source and its mapping are gone from `nuget.config`, and the lock files and third-party notices were rewritten.

**Code** — `src/Plugins/WorkflowHost/PrismRag.Plugins.WorkflowHost.PrismWorkflow` (plugin id `workflowhost.prismworkflow`, provider key `prismworkflow`). The pinned version of the `PrismAI.Workflow` package (1.0.0, referenced from source until it is on nuget.org) is in design 01 §10 and in document 00 §4.

| Folder | Type | Responsibility |
|---|---|---|
| `Host` | `PrismWorkflowHost : IWorkflowHost` | The mapping of design 04 §6.7: start through the instance launcher with the run id as idempotency key and the workspace id as tenant, claiming an interactive start at once; reply and cancel through instance control, a reply claimed at once on this replica; expiry as a compare-and-set from `AwaitingInput`; observe from the event store, woken by the replica's notification bus; state from the instance and request stores |
| | `PrismWorkflowRuntime` | One replica of Prism Workflow's runtime in a container of its own (stores, registry source, the platform's checkpoint store, control channel, observer), with its dispatcher and approval sweeper when the process has the `runs` role |
| | `PrismWorkflowEventMapper` | Prism Workflow's event envelopes → host event kinds, one for one with the same sequence; an envelope it does not know becomes `custom`, never nothing |
| | `SourceBackedWorkflowRegistry` | Prism Workflow's registry source over `IWorkflowSource`: a definition is resolved when it is first asked for, named `<kind>/<definition>` at the version of its hash, and held by Prism Workflow's registry per name and version |
| | `RestingRunNotifier` | Calls `IHostRunObserver` when an instance suspends, completes, fails, is cancelled or expires; at least once, from the replica that made the transition, before the resting event is stored |
| | `RunScopeMiddleware`, `RunCheckpointStore` | The platform's workspace scope and the stores' tenant around every execution; the platform's checkpoint store under Prism Workflow's sessions |
| `Stores` | `PostgresInstanceStore`, `PostgresEventStore`, `PostgresLogStore`, `PostgresApprovalStore`, `PostgresGatePolicyStore`, `PostgresAuditStore`, `PostgresExternalRequestStore` | Prism Workflow's seven store contracts on PostgreSQL (the request store is new in Flowline 1.1.0). Claiming uses `FOR UPDATE SKIP LOCKED`; a batch of events is appended under an advisory lock on its instance, and a sequence two replicas took at once is stored after the last; state transitions are compare-and-set. These classes use Npgsql and Prism Workflow's contracts and no type of the platform, so that they can move into a package of Prism Workflow's own later |
| | `PrismWorkflowDatabase`, `PrismWorkflowTenantScope`, `PrismWorkflowSchema` | Each connection takes the application role and says the workspace of the tenant it acts for, or the system scope for the dispatcher and the sweepers; schema `prism_workflow` in the platform's database, every table deriving `workspace_id` from the tenant under the row-level policy of WP-1.2; applied by the platform's migrator (`MigrationTargets`, order 130) |
| `Adapters` | `EventBusControlChannel` | Prism Workflow's cross-replica control signals over the platform's event bus |
| `Composition` | `PrismWorkflowPlugin : IPrismRagPlugin`, `PrismWorkflowHostOptions`, `PrismWorkflowRuntimeService`, `PrismWorkflowSchemaCheck` | Builds the runtime only when the provider is selected, on the platform's database and checkpoint store; starts Prism Workflow's dispatcher and approval sweeper only on hosts with the `runs` role; refuses to start against an older schema; options: connection string and role (the platform's by default), replica, lease duration, concurrency, claim batch, approval sweep and observe intervals, and `InstanceInterface` |
| | `PrismWorkflowInstanceInterface : IEndpointModule` | With `InstanceInterface` on (off by default), Prism Workflow's own instance interface under `/internal/prism-workflow`, served from the runtime's container: for platform administrators, out of the API description, read only (every method but `GET` and `HEAD` is refused with 405, since a run is acted on through the platform's run API), and under the workspace's row-level policy when `X-Tenant-Id` names one. A run is found by its run id as the instance's correlation id. The host then declares `ExternalOperations`; the plugin declares the port `ProtocolAdapter` beside `WorkflowHost` for the module (deviation, 2026-12-14) |

**Tests** — `PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `PrismWorkflowHostConformance` | Conformance (PostgreSQL container) | derives `TCK-WORKFLOWHOST` on two replicas acting as the application role; no case skipped |
| `PostgresInstanceStoreTests`, `PostgresEventStoreTests`, `PostgresApprovalStoreTests`, `PostgresGatePolicyStoreTests`, `PostgresLogStoreTests`, `PostgresAuditStoreTests`, `PostgresExternalRequestStoreTests` | Integration | every case of Prism Workflow's own store contract for the store (`PrismAI.Workflow.Testing`), which covers the cases planned here — the first instance for an idempotency key, a transition only from the expected state, two claimers never taking one instance, a lease renewed by its owner alone, an expired lease claimable; atomic batches and gap-free sequences under concurrent appends; one vote a decider and one closing decision, expired requests claimed; the tenant's policy before the host-wide one and an instance override before both; bounded, ordered log and audit queries — and, for events, a sequence written twice stored after the last |
| `PrismWorkflowStoreIsolationTests` | Security | with the row-level policy on, no store returns, changes or claims a row of another workspace, by any method of its contract |
| `PrismWorkflowEventMapperTests` | Unit | every Prism Workflow event type maps to its host event kind · an unknown type maps to `custom` with its name kept · an executor's own event keeps its type and properties |
| `SourceBackedWorkflowRegistryTests` | Unit | a definition unknown at start-up resolves · two versions of one definition are kept apart · a name the source does not know yields the registry's not-found result · a reference round-trips through its name |
| `PrismWorkflowMigrationTests` | Integration | the migrator's scripts create schema `prism_workflow` on an empty database, every table under the policy · a host refuses to start against an older version of it |
| `PrismWorkflowRoleGateTests` | Component | on a host without the `runs` role no dispatcher or sweeper runs, and starts are still accepted |
| `PrismWorkflowInstanceInterfaceTests` | Unit | switched off, nothing is mapped and the host offers no `ExternalOperations` · switched on, Prism Workflow's routes are mapped under `/internal/prism-workflow`, every one for platform administrators and out of the API description, each bound from the runtime's container, and the host offers `ExternalOperations` · with another host selected, nothing is mapped |
| `EndToEndOnPrismWorkflowTests` | E2E | with `PrismRag:Plugins:WorkflowHost:Provider` set to `prismworkflow`: the ingestion scenario of Phase 3 completes · an agent run through the run API of WP-6.4 streams its content, suspends for input, resumes on the reply and completes; each run is found as a Prism Workflow instance · with `InstanceInterface` on, the completed agent run is found by its run id through `/internal/prism-workflow/instances?correlationId=…` in its workspace and not in another, `POST` is refused with 405 and a caller with no session with 401. In `PrismRag.E2E.Tests` (folder `Prism Workflow`), beside journey J3 on this host, not in this project: both need the API test host, which `ApiTestHostOptions.PluginSchemas` lets install the schema `prism_workflow` as the migrator does (deviation, 2026-12-14) |

**Coverage:** plugin threshold; the seven stores ≥ 90 % line · **Verify:** `test-unit`, `test-conformance`, `test-integration -Project PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests`, `test-security`, `test-e2e`

**Done when:** the conformance half of exit criterion 7 of the phase holds; the package pin is recorded; the documentation has a page on choosing a workflow host and on what Prism Workflow adds (approval policies per workspace, its operations interface) and what it costs (a second set of tables, a shared framework version).
