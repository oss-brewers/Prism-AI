# Phase T5 — The Canvas and Design

**Goal:** a builder draws an agent, a team, a flow and (from T10) a context layer on one canvas, sees every problem of the draft named beside it, and never loses a saved change. The canvas library and the web client are Prism-RAG's, moved, and extended from two kinds of document to four. Written against [L03](../low-level-design/L03-canvas-engine.md), [L10](../low-level-design/L10-web-client.md), [L09](../low-level-design/L09-api-contracts.md), section 2, and [design 03](../design/03-canvas-and-design-documents.md).

**Work packages:** 8 · **Engineer-weeks:** 11 · **Needs:** `RAG-C3.2` for T5.1; `RAG-C3.1` for T5.7

| WP | Title | Size | Depends on |
|---|---|---|---|
| T5.1 | The canvas library arrives; document 2.0 | M | T1.2; `RAG-C3.2` |
| T5.2 | Upgrading a 1.0 document | M | T5.1 |
| T5.3 | Node descriptors and the node catalogue | M | T5.1 |
| T5.4 | References: reach, types, rules and templates | M | T5.3 |
| T5.5 | The validator, passes 1 to 6 | L | T5.4, T4.4 |
| T5.6 | Solutions, designs and drafts | M | T5.5, T1.4 |
| T5.7 | The web client arrives | L | T5.6, T3.5; `RAG-C3.1` |
| T5.8 | The editor for four kinds | L | T5.7 |

**Exit:** a signed-in builder creates a solution, draws an agent with a tool and a guardrail, sees a checklist that is empty, closes the browser in mid-edit and finds the change again. Nothing can be published yet: that is T6.

T5.1 to T5.5 are a library with no I/O and need only the move of the canvas. They can be done while T4 is in progress; T5.5 then needs only the policy types of T4.4.

---

### T5.1 — The canvas library arrives; document 2.0

**Requirements:** STU-CNV-2, STU-ORG-1 · **Design:** L01, section 2; design 03, sections 1 and 2 · **Depends on:** T1.2; `RAG-C3.2` · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.2 into `src/Canvas`: `PrismRag.AI/Canvas/*` (19 files, 5,050 lines) with the canvas tests of `PrismRag.AI.Tests`: `CanvasDocument`, `CanvasValidator`, `CanvasCompiler`, `CanvasSchema`, `ReferenceParser`, `ReferenceResolver`, `ReferenceValidator`, `TemplateRenderer`, `ConditionEvaluator`, `VariableStore`, `NodeExecutor`, `NodeCatalogue`. `Canonical` of T1.2 is already in the project |
| Code | Received by document 00, section 6. The moved `CanvasCompiler`, which built an Agent Framework workflow straight from a canvas, is set aside in a folder `Legacy/` that nothing references: T6 writes the compilers to plans, and T7.2 takes the builder half of it into the runtime. `NodeExecutor` and `VariableStore` move on to `Prism.Studio.Nodes` in T7.1 and are excluded from this project's build until then. `CanvasDocument` in schema 2.0: `kind` one of `agent`, `team`, `flow`, `context`; `settings`; `variables` with `key`; nodes with `config` (which holds `onError`), `body` and the port name `default`; `layout`; extension data kept and written back. The JSON Schemas of 2.0, one for the document and one for each kind's `settings`, embedded. `CanvasReader.Read(json)`, which answers a document, or the reason it is unreadable, and never throws. `Canonical` given the three sorted arrays and the exclusions of L03, section 1, for a document. `tests/fixtures/canvases/`: golden documents, at least three for each kind, each with its canonical bytes and hash committed |
| Tests | The moved canvas tests that concern the document and its parsing, green; those of the compiler and executors are moved to wait for T6 and T7 and listed in the deviations log · `CanvasDocumentTests`: a document read and written back is equal in canonical form, unknown properties included · `DocumentHashTests`: the hash ignores `layout`, `x-ui*` and array order of nodes, edges and variables; it changes with a node's `name` and with any `config` value · `CanvasReaderTests`: a table of malformed inputs, each answered with a reason |
| Verify | `test-unit`, `arch`, `mutation` |
| Done when | A document of each of the four kinds is read, written and hashed, and the library references no Agent Framework package |

### T5.2 — Upgrading a 1.0 document

**Requirements:** STU-CNV-2, STU-ORG-2 · **Design:** L03, section 5 · **Depends on:** T5.1 · **Size:** M

| | |
|---|---|
| Starts from | New. The canvases of Prism-RAG's tests and its thirteen embedded pipeline documents, as fixtures of schema 1.0 |
| Code | `CanvasUpgrade.ToCurrent(document)` and `UpgradeResult` (the document, the steps applied, the `PendingDesign` list, the points that need the builder's attention). The seven steps of 1.0 to 2.0: kinds renamed; `multi-agent` to a `team` node with a pending team design and a pending agent design for each inline member; inline `agent` nodes kept; the pipeline nodes mapped to `dataset`, `parse`, `chunk`, `enrich`, `compile`, `embed` and `index`; `settings.binding`; `credential` on secret environment entries. Each step pure and idempotent: upgrading an upgraded document changes nothing. `tests/fixtures/canvases/v1/`: one 1.0 canvas for each moved node type, each with its expected 2.0 form |
| Tests | `CanvasUpgradeTests`: each fixture gives its expected form; the upgraded form passes validation pass 1 (from T5.5); a 2.0 document is returned unchanged with no step; an unknown schema version is `CNV-102`, not an exception · `UpgradeAttentionTests`: an unbound dataset and a missing binding are reported as points for the checklist |
| Verify | `test-unit`, `mutation` |
| Done when | Every canvas that Prism-RAG's tests hold opens as a 2.0 document, and what could not be carried over is said |

### T5.3 — Node descriptors and the node catalogue

**Requirements:** STU-CNV-3, STU-EXT-1 · **Design:** L01, section 3; L09, section 2.4; design 03, section 3 · **Depends on:** T5.1 · **Size:** M

| | |
|---|---|
| Starts from | Moved with the canvas: `PrismRag.Abstractions.Agents/WorkflowNodes.cs` (`NodeDescriptor`, `IWorkflowNodeFactory`, `PortDescriptor`), now in `Prism.Studio.Abstractions/Nodes`; the moved `NodeCatalogue` |
| Code | `NodeDescriptor` extended as L01, section 3, has it: `Kinds`, `Role` (`step`, `container`, `attachment`, `stage`, `member`), `TypeVersion`, `Requires` (capabilities), `Repeatable`, `ConfiguredOutputs`, `OutputValues`, `ConfiguredValues`, `BodyScope`, `RequestPorts`, `UiHints`. The schema annotations `x-accepts`, `x-editor`, `x-order`, `x-group`, `x-visible-when`, `x-options-from`, with `SchemaAnnotations.Read(schema)` that the resolver and the validator share. `INodeCatalogueProvider` and `NodeCatalogue.For(kind, capabilities)`. Design-time descriptors for what has no executor: the agent canvas's hub and attachments (`agent`, `tool`, `mcp-server`, `knowledge`, `memory`, `skill`, `guardrail`, `sandbox`, `delegate`, `handoff`) and the team canvas's `member`, each with its configuration schema. The flow nodes' descriptors are the moved ones; they register from T7.1, and until then from a descriptor-only copy in test fixtures and from the pack's descriptor file. `GET /catalog/nodes?kind=` with an entity tag, and `GET /catalog/capabilities`; a node whose requirement the workspace lacks is present and disabled, and one the deployment lacks is absent |
| Tests | `NodeCatalogueTests`: each kind lists only its types; a type that requires `context` is absent without the context plane, and one that requires `sandbox` is disabled with its reason · `DescriptorSchemaTests`: every descriptor's configuration schema is a valid schema, its defaults satisfy it, and every annotation is one the list knows · `CatalogueRouteTests`: the entity tag changes when a plugin adds a type; `304` otherwise · `NodeTypeContractTests`: the conformance cases an extension's node type must pass, run over every descriptor of the solution |
| Verify | `test-unit`, `test-component`, `test-without-context` |
| Done when | What can be drawn is data that the server gives, by kind and by what is installed |

### T5.4 — References: reach, types, rules and templates

**Requirements:** STU-CNV-5, STU-CNV-9, STU-SEC-3 · **Design:** L03, section 2 · **Depends on:** T5.3 · **Size:** M

| | |
|---|---|
| Starts from | The moved `ReferenceParser`, `VariableReference`, `ParsedText`, `ReferenceValidator`, `TemplateRenderer`, `ConditionEvaluator` |
| Code | The grammar of L03, section 2.1, kept; the roots `sys` (with the new `run_id`, `session_id`, `app`, `started_at`), `conv`, `env`, `loop`, `item`. `Dominators.Of(graph, entry)` by the iterative algorithm, and `Reach.Analyse(document, catalogue)` with the cases of section 2.3: containers, loop bodies with the back edge removed, parallel branches. `ValueTypes`: the type of a path by walking output values and known schemas; `Accepts(field, type)`. `Rule` as a structure with `all`, `any` and leaves; `RuleChecker` (the operator table, nesting of 4, 50 leaves, a `matches` pattern compiled with its time limit); `RuleEvaluator`, which replaces the text conditions of the moved `ConditionEvaluator` and keeps its comparison semantics. The moved renderer's limits kept (tags, filters, 10,000 iterations, 256 KB), and a secret entry never given to it |
| Tests | The moved reference and template tests, green · `DominatorTests`: tables of graphs, among them diamonds, nested containers and loops · `ReachTests`: one document for each of `CNV-401` to `CNV-407`, `CNV-411`, and their allowed neighbours · `ValueTypeTests` · `RuleCheckerTests` and `RuleEvaluatorTests`: each operator with each operand type; `ignoreCase`; a catastrophic pattern ends at its time limit · `TemplateSandboxTests`: no forbidden tag renders; the limits hold |
| Verify | `test-unit`, `mutation` |
| Done when | For any field of any node, the library can say what may be referred to there, and whether what is written will have a value |

### T5.5 — The validator, passes 1 to 6

**Requirements:** STU-CNV-4, STU-GOV-2, STU-CAT-10, STU-PERF-2, STU-UX-5 · **Design:** L03, section 3; L01, section 4 · **Depends on:** T5.4, T4.4 · **Size:** L

| | |
|---|---|
| Starts from | The moved `CanvasValidator` (structure and configuration checks for two kinds); `PolicyCheck` of T4.4 |
| Code | `CanvasValidator`, `ICanvasRule`, `RuleInfo`, `RuleContext`, `ValidationContext`, `ValidationReport`, `Finding` (code, severity, node, pointer, message key, fix key, arguments, related node). One class for each rule of L03, section 3.1, passes 1 to 6: `CNV-101` to `-107`, `-201` to `-233`, `-301` to `-306`, `-401` to `-411`, `-501` to `-509`, `-601` to `-608`. The properties of section 3: never throws, deterministic order, early stop. Severity by stage (section 3.2). `SolutionIndex` and `CatalogueIndex` as plain data that the Design module fills. Pass 6 calls `PolicyCheck` on what the document names, so that the rule and the published plan are judged by one function. `RuleCatalogue`: every code with its pass, severity, kinds, whether the client implements it, and its message and fix keys; the resource file of messages and fixes, in the languages of the client; `rules.generated.ts` written from it by a build step. Pointers are into the document as sent |
| Tests | `RuleTests`: for each code, a smallest document that raises exactly it, and a neighbour that does not; a test that fails when a code of the catalogue has no such pair · `ValidatorPropertyTests`: over generated documents, the validator never throws, and its findings are in order · `SeverityByStageTests` · `GoldenDocumentTests`: the golden documents have the findings committed beside them · `MessageCompletenessTests`: every code has a message and a fix in every language · a benchmark: a flow of 200 nodes validates within 300 ms at the 95th percentile, and one of 1,000 within a second, with a recorded baseline |
| Verify | `test-unit`, `mutation`, `coverage-gate` |
| Done when | Every way a draft can be wrong before it meets a component has a code, a place and a fix, and none of them is found first at run time |

### T5.6 — Solutions, designs and drafts

**Requirements:** STU-SOL-1, STU-SOL-3, STU-SOL-4, STU-SOL-5, STU-SOL-9, STU-REL-1 · **Design:** L02, section 4; L09, sections 2.1, 2.2 and 5; design 02, section 3.2 · **Depends on:** T5.5, T1.4 · **Size:** M

| | |
|---|---|
| Starts from | The authoring half of the moved Agents module, when `RAG-C3.3` has brought it: agents with a draft and versions, the draft lock, the autosave route. Where it has not arrived, the module is written new on the same shapes, and the moved code is reconciled with it in T9.1 |
| Code | Migration `0011_design.sql`: `solutions`, `designs`, `drafts`, `draft_history`, `design_versions`, `releases`, `solution_templates`, with their indexes and row-level security. `Prism.Studio.Design`: the aggregates `Solution` and `Design` (kind, slug, `latest_version`, `live_version`); `Draft` with `revision`, `document_hash`, the lock and its holder. `SaveDraftAsync(design, baseHash, document)`: the document read and, if 1.0, upgraded with its pending designs created in the same transaction; the hash computed on the server; a compare-and-set on the stored hash; `409 studio.design.draft_changed` with the current draft; `413` and `422` as L09 has them; a row of `draft_history` at most once a minute, kept for 30 days. The lock: taken, renewed, released, taken over by an administrator. `POST …/draft:validate`, which builds the `ValidationContext` (the solution index, a catalogue index that is nearly empty until T8, the policy, the capabilities) and stores the findings with the hash they are for. `GET …/draft/events`. Versions: listed, read, compared (`CanvasDiff.Between`), restored as the draft, annotated; they hold nothing until T6.5 writes them. Routes for solutions and designs, with slugs under the limits of L04, section 2. The permissions `design.read`, `design.edit` and their grants on a solution and on a design |
| Tests | `DraftSaveTests`: a save with the current base is accepted and the revision rises; one with an old base is refused with the current draft; two concurrent saves, exactly one wins · `DraftDurabilityTests`: a save that was acknowledged is read back after the host is killed · `DraftLockTests`: a second person reads and cannot save; an expired lock is taken; the events stream reports saves and locks · `DraftUpgradeTests`: a stored 1.0 draft is answered as 2.0 with `upgradedFrom`, and written back at the next save · `CanvasDiffTests`: nodes, edges, variables and settings; layout ignored · `SlugTests`: lengths; no double hyphen · row-level security on each table |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | A draft is saved as it is edited, two people cannot silently overwrite each other, and the server's findings for a draft are known by hash |

### T5.7 — The web client arrives

**Requirements:** STU-ORG-1, STU-API-1, STU-GOV-5, STU-SEC-6, STU-UX-4 · **Design:** L10, sections 1, 8, 10 and 11; design 08, sections 3 and 4 · **Depends on:** T5.6, T3.5; `RAG-C3.1` · **Size:** L

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.1 into `src/Web/prism-studio-web`: `prismrag-web` (202 source files) with its tests, its bundle budget and its browser journeys; the build targets `web-lint`, `web-test`, `web-build`, `web-client-check` |
| Code | Received as a workspace of its own: package names, the product's name and its texts renamed; the targets `test-web`, `web-lint`, `web-build` in `build.ps1` and the pipeline. `src/Clients/prism-studio-client-ts` generated from `openapi/v1.json`; `api/generated/` rebuilt from it, and `api/client.ts` as the only caller of `fetch`, with problem parsing and the forgery token. The areas are re-cut to design 08, section 3: Home, Solutions, Catalogue, Apps, Runs, Inbox, Operate, Settings, and Context behind its capability. Screens whose back end left with Prism-RAG's knowledge side (datasets, documents, chunks, the graph, memories, search) are moved into `features/context/`, in a lazy chunk, and switched off until T10.7. Screens whose back end has not arrived yet (chat, channels, models, tools) stay compiled and are hidden behind a feature list that each later package shortens. `app/capabilities.ts`. Sign-in, workspace switch, members and keys, against T4's routes. `api/sse.ts` as L10, section 8, in place of the moved reader. The static files served by `Prism.Studio.Host` under the role `design`, with the content security policy of L10, section 11. The ESLint rule that a feature imports no other feature |
| Tests | The moved client tests, green, less those of screens switched off, which are listed · `WebUsesPublicApi.test.ts`: the client requests only described paths · `sse.test.ts`: a chunk that splits a line and a character; resumption with `Last-Event-ID`; a `POST` is never repeated; the retry delays · `HostileContentTests`: the corpus of injection strings through `MarkdownView` · `capabilities.test.ts`: without `context`, no route of the Context area is registered and its chunk is not requested · `TranslationCompletenessTests`: every key exists in every language the moved client has · a bundle budget, as moved |
| Verify | `test-web`, `web-lint`, `web-build`, `test-without-context` |
| Done when | The moved client builds and signs in against Studio's API, calls nothing that is not described, and shows nothing of Prism-RAG when Prism-RAG is absent |

### T5.8 — The editor for four kinds

**Requirements:** STU-CNV-1, STU-CNV-6, STU-CNV-7, STU-CNV-8, STU-AGT-1, STU-AGT-2, STU-AGT-3, STU-AGT-7, STU-ORC-1, STU-PERF-1, STU-UX-3 · **Design:** L10, sections 2 to 7 and 12; design 03, sections 4 to 6 · **Depends on:** T5.7 · **Size:** L

| | |
|---|---|
| Starts from | The moved `canvas/`: `document.ts`, `canvasSerializer.ts`, `catalogue.ts`, `canvasStore.ts`, `useDraftSync.ts`, `draftSource.ts`, `FlowCanvas`, `NodeCard`, `NodePalette`, `NodeConfigPanel`, `VariablePicker`, `ChecklistPanel`, `VersionsPanel`; `components/SchemaForm` |
| Code | `CanvasKind` of four values; `updateSettings` and `updateVariables` as commands with patches. `catalogue.ts` driven by the descriptor alone: the four pipeline types' special cases become `uiHints`, and `pipelineTypes` is deleted. `connect` with the verdict by kind (L10, section 3.2), and the same function on the keyboard path. Layouts by kind in `canvas/layout/`: free with "Tidy" in a worker for a flow; the hub and its sides for an agent; by pattern for a team; two lanes for a context layer (drawn in T10.2). The panel's widgets by annotation (L10, section 5.1): `TemplateEditor`, `ReferenceInput`, `RuleBuilder`, `ModelPicker` (with a model's price for a typical call, and the workspace's limit ceiling beside a limit's field), the `fields` editor for a structured output, and the editors `cron`, `duration`, `code`, `json`, `secret`. `VariablePicker` with reach from `validation/reach.ts`, marked "always" and "sometimes", and unfitting entries disabled with their reason. `canvas/validation/`: passes 1 to 4 in TypeScript under the codes of `rules.generated.ts`, with the triggers of L10, section 6; `ChecklistPanel` as the union with the server's findings by hash. `useDraftSync` with the states of L10, section 4, the copy in IndexedDB and the conflict panel. Announcements for a screen reader on every command; every pointer action with a keyboard path |
| Tests | `canvasSerializer.test.ts`: the golden documents round-trip · `canvasStore.test.ts`: each command's patch and its inverse; coalescing; the bound of 200; paste rewrites references among pasted nodes · `connect.test.ts`: the verdict table for each kind · `ValidatorParity.test.ts`: over the golden documents and the per-code pairs of T5.5, the client's findings for passes 1 to 4 equal the server's, code for code and pointer for pointer · `useDraftSync.test.ts`: each transition of the state diagram; the local copy offered after a crash; the conflict choices · `WebKnowsNoNodeKindTests`: no node type's identifier in the source outside fixtures, apart from `begin` and `agent` · axe on the canvas and its panels; scripted keyboard journeys: add, connect, configure, undo, delete · browser (from T9.2's tier, recorded here by a script): a 200-node canvas is interactive within 1.5 s and a drag at 500 nodes holds 50 frames a second |
| Verify | `test-web`, `web-lint`, `test-component` |
| Done when | The exit condition of the phase holds, and the client holds no knowledge of any node type |
