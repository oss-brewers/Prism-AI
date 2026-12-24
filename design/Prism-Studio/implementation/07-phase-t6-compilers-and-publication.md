# Phase T6 — Compilers and Publication

**Goal:** a drawing becomes plans in the store, in one transaction or not at all. The compilers are pure functions of the canvas library. The publication is the Publishing module. From here the development command of T3.1 is no longer needed to put an agent in the store. Written against [L04](../low-level-design/L04-compilers-and-publication.md), sections 1 to 5, 7 to 9 and 11.

**Work packages:** 6 · **Engineer-weeks:** 7 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| T6.1 | The agent compiler | M | T5.5, T2.1 |
| T6.2 | The flow compiler and the flow plan | M | T6.1 |
| T6.3 | The team compiler | M | T6.1, T6.2 |
| T6.4 | Resolution | M | T5.6, T6.1 |
| T6.5 | The publication | L | T6.4 |
| T6.6 | Releases and test publications | M | T6.5 |

**Exit:** milestone *A drawn agent*, with T4: the agent of the first milestone is drawn by a signed-in builder, validated, checked against the workspace's policy, published, and run from the canvas as a test.

Flow plans compiled here are stored and not yet run: Prism AI Workflow gets its source in T7.2. Teams in the supervisor and handoff patterns compile to agent plans, and run at once.

---

### T6.1 — The agent compiler

**Requirements:** STU-AGT-1, STU-AGT-4, STU-AGT-9, STU-CAT-7, STU-DEP-6 · **Design:** L04, sections 1 to 3 · **Depends on:** T5.5, T2.1 · **Size:** M

| | |
|---|---|
| Starts from | New. The plan schema and writer of T2.1; the hand-written fixture plans of T2 |
| Code | In `Prism.Studio.Canvas/Compilation`: `IDesignCompiler`, `CompilationInput`, `CompilationResult` (artefacts, the entry, findings), `ResolvedReferences` and its parts, `ArtefactNames` (`For`, `Inline`, `Pinned`) with the length rules of L04, section 2. `AgentCompiler`: the seven steps of section 3: the hub's configuration; a catalogue prompt placed before the node's instructions; each attachment by the table (`tool` with overrides that only lower or tighten, `mcp-server` with the accepted hash, `knowledge`, `memory`, `skill`, `guardrail`, `sandbox`, `delegate`, `handoff`); the workspace's required guardrails appended; every list ordered by its key; the whole-plan checks `CNV-505` and `CNV-507`; the name. For each delegate and handoff, the target's plan emitted again under its pinned name as an artefact of this version. `DelegateRisk.Of(plan)`, memoised by artefact version. A delegate whose target is a team that compiled to a workflow is `CNV-501` with its fix. A reference that the input does not hold is `InvalidOperationException`, never a finding |
| Tests | `AgentCompilerTests`: for each attachment, the plan element it gives; the overrides' limits · `CompilerGoldenTests`: each golden agent canvas of T5.1 compiles to the plan committed beside it, byte for byte · `CompilerDeterminismTests`: property-based: any permutation of a document's nodes and edges gives the same plan and the same version · `DelegateRiskTests`: the table of section 3.1, with nesting · `PinnedCopyTests`: the copy differs from the target's plan only in its name · runtime: the compiled golden plans run, in place of the hand-written fixtures of T2, which stay as readers' tests |
| Verify | `test-unit`, `test-runtime`, `mutation` |
| Done when | The plans that T2 ran from hand-written files are produced from canvases, and equal canvases give equal versions |

### T6.2 — The flow compiler and the flow plan

**Requirements:** STU-FLW-1, STU-FLW-5, STU-FLW-10 · **Design:** L04, section 5; L01, section 5.2 · **Depends on:** T6.1 · **Size:** M

| | |
|---|---|
| Starts from | The legacy `CanvasCompiler` set aside in T5.1, for what a node's configuration needs resolved |
| Code | `Prism.Studio.Abstractions/Plans`: the JSON Schema of `prism.studio/flow/1`, `FlowPlan`, `FlowPlanNode` (type, type version, configuration, references, body), `FlowPlanEdge`, the variables and the mode; `FlowPlanReader` and `FlowPlanWriter`, as for agents. `FlowCompiler`: the eight steps of L04, section 5: unreachable nodes removed; the mode from `begin`; each node's configuration resolved by the table (`agent` by reference, `team` to an `agent` or a `subflow` node, `subflow`, `tool` to an inline tool plan, `code` to an inline sandbox plan, the context nodes to a binding and a pinned template, model targets and credentials kept as written); inline agents compiled with `AgentCompiler` under `ArtefactNames.Inline`; type versions; `onError` kept inside `config`; bodies by recursion; the version `<number>.0.0` or `0.0.0-test.<hash16>` |
| Tests | `FlowCompilerTests`: each row of the resolution table; an unreachable node is absent from the plan; an inline agent gives a second artefact that the node refers to · `FlowGoldenTests`: the golden flow canvases compile to their committed plans · `FlowPlanReaderTests`: each golden reads; an unknown node type version and an edge to a missing node are refused with their path · `CompilerDeterminismTests`, extended to flows and bodies |
| Verify | `test-unit`, `mutation` |
| Done when | A flow drawn on the canvas is a flow plan in which nothing remains to be looked up at run time but models, credentials and artefacts by name and version |

### T6.3 — The team compiler

**Requirements:** STU-ORC-1, STU-ORC-2, STU-ORC-3, STU-ORC-4, STU-ORC-5, STU-ORC-6, STU-ORC-8, STU-ORC-9 · **Design:** L04, section 4; design 03, section 5 · **Depends on:** T6.1, T6.2 · **Size:** M

| | |
|---|---|
| Starts from | New. The moved `multi-agent` node's configuration, as the source of the settings a team needs |
| Code | `TeamCompiler`, by `settings.pattern`. `supervisor`: a copy of the lead's plan under the team's name with one delegate for each connected member, the team's limits where they are lower, `maxAgents` and `maxDepth` from the team. `handoff`: a copy of each member's plan under `ArtefactNames.Inline(solution, team, member)`, the entry's under the team's name, `handoffs` from the connections, `handoffHistory` from `settings.history`. `sequential`, `concurrent` (with the four ways to combine) and `group` (a manager by rule or by agent, with `maxTurns`): a flow plan built with `FlowPlanBuilder`, a small internal API over the flow plan's records, so that a generated flow and a drawn one are the same data. Members are referred to by artefact in the three workflow patterns. A team as a member of a team: by its entry artefact, when that is an agent. A planning manager is not built in version 1.0 (the README lists it) and has no pattern value |
| Tests | `TeamCompilerTests`: for each pattern, the artefacts and the entry of a three-member team; the limits · `TeamGoldenTests`: one golden team canvas for each pattern, with its plans committed · `NestedTeamTests`: a supervisor team inside a supervisor team; a workflow team as a member is refused with `CNV-501` · runtime: the supervisor and handoff goldens run on Prism-Agents with scripted steps; the three workflow goldens are read back by the flow plan reader, and run in T7.7 |
| Verify | `test-unit`, `test-runtime`, `mutation` |
| Done when | Each pattern a builder can draw has one defined set of plans, and two of the patterns run |

### T6.4 — Resolution

**Requirements:** STU-SOL-6, STU-PUB-1, STU-CAT-4 · **Design:** L04, section 8 · **Depends on:** T5.6, T6.1 · **Size:** M

| | |
|---|---|
| Starts from | New. `SchemaAnnotations` of T5.3; the readers `IDesignReader`, `ICatalogueReader`, `IPolicyReader` |
| Code | In `Prism.Studio.Publishing`: `ReferenceResolver.ResolveAsync(document, scope)`, which walks every field whose schema has `x-accepts` and looks each value up once, by the table of L04, section 8: a design at its latest version, or the release's map, or a test publication of a draft; a tool with its descriptor, source and registration hash; an MCP server with its accepted hash, refused with `studio.mcp.tools_changed` when the server's list has moved on; a skill and a prompt at a version; a guardrail choice, and every required one; a sandbox profile; a model target checked through `IModelPlane.ResolveAsync`; a credential by name. A context layer resolves to nothing until T10.3, and a document that names one is `studio.context.not_installed`. `ResolutionScope` (publish, release, test, test with my other drafts). The `pins` record that a version stores. Catalogue rows that T8 brings are resolved from the minimal catalogue of T2.3 until then: tools and credentials exist; skills, prompts, guardrail choices and sandbox profiles are read through `ICatalogueReader`, whose first implementation serves the built-in guardrail pack and nothing else |
| Tests | `ResolverTests`: each reference kind found, missing, and not permitted to this builder, with `studio.publish.unresolved` naming the kind, the name and the reason · `PinTests`: a design is pinned to the version that was latest at resolution, and a later publication of the target does not change a stored pin · `ModelTargetTests`: a route that the workspace does not have is refused before compilation · `ResolverCostTests`: a value named a hundred times is looked up once |
| Verify | `test-unit`, `test-component` |
| Done when | A compiler is handed everything it needs as values, and what a version was built from is recorded with it |

### T6.5 — The publication

**Requirements:** STU-PUB-1, STU-SOL-3, STU-GOV-2, STU-GOV-4, STU-REL-2, STU-PERF-3, STU-AGT-10 · **Design:** L04, sections 7 and 11; L09, section 2.3 · **Depends on:** T6.4 · **Size:** L

| | |
|---|---|
| Starts from | New. The artefact store of T1.3; `drafts` and `design_versions` of T5.6; the audit outbox of T4.8 |
| Code | `PublishCommand`, `PublishResult`, `Publisher.PublishAsync`: the nine steps of L04, section 7: authorise; read the draft, compare its hash, and answer `Unchanged` when the hash and the resolved pins equal the latest version's; build the validation context with the policy's version; validate passes 1 to 6 at the mode's stage; resolve; compile; (step 7 is T10.4); the transaction as written there: the lock on the `designs` row, the draft hash checked again, the version, every artefact in one statement with `ON CONFLICT DO NOTHING`, the hash comparison for those that existed and `studio.publish.artefact_collision` for a difference, `latest_version`, the outbox message `studio.design.published`, the audit record; then delivery. Idempotency by key. `POST …/designs/{design}:publish` with the answers of L09, section 2.3, and `liveIn`. `apps.settings.entry` of T3.1 is replaced: an app's live version now names a design version, whose entry artefact the runner reads; the development command stays for tests only. The version panel's routes now have versions to show. A run's link records the design version, so that an old run opens on the canvas it ran |
| Tests | `PublisherTests`: each step's refusal with its code · `PublishAtomicityTests`: a failure injected before, inside and after the transaction leaves either nothing or a whole version; no artefact exists without its version, except a test's · `PublishConcurrencyTests`: two publications of one design give two consecutive numbers or one refusal, never a gap or a duplicate; a save during publication is `draft_changed` · `PublishIdempotencyTests`: a repeated key returns the stored answer; an unchanged draft answers the same version · `PolicyAtPublicationTests`: for each rule of pass 6, a draft that breaks it is refused with the rule and its values, and the same draft is published after the policy allows it · `AuditTests`: who, the version, the pins and the policy version · a load test: publication of a 200-node flow within 5 s at the 95th percentile · end to end: `DrawnAgentTests`, the second milestone |
| Verify | `test-unit`, `test-component`, `test-security`, `test-e2e`, `openapi-check` |
| Done when | Publishing is the one way a design reaches the components, and it is all or nothing |

### T6.6 — Releases and test publications

**Requirements:** STU-SOL-8, STU-TST-1, STU-TST-4, STU-GOV-3 · **Design:** L04, sections 7.1 and 9; L07, section 1 · **Depends on:** T6.5 · **Size:** M

| | |
|---|---|
| Starts from | New |
| Code | `POST /solutions/{solution}/releases`: the reference graph among the listed designs; the order by Kahn's algorithm; steps 1 to 7 for each with an in-memory map of the versions the release is about to give; one transaction that locks the designs in identifier order and writes the `releases` row with every version and artefact; the answer's list of designs that changed and were not listed. Test publications: `Mode = Test` with the four differences of section 9: no comparison with the latest version; the stage `Test`; no version row; artefacts with `test_expires_at` an hour ahead. The job `artefact-sweep` under its lease, with the query that spares a test run that still waits. `POST …/designs/{design}/test-runs` and, for a node alone, `…/nodes/{node}/test-runs` with input given by hand or taken from an earlier run's trace: the app runner starts the test artefact with the mode `test`, which every link, event and component record carries. A second approver: where the workspace's publishing rules ask for one, a publication is stored as a pending change, listed in the inbox under `st:`, and applied by the approver's decision, who may not be the publisher |
| Tests | `ReleaseTests`: three designs that refer to each other are published in order in one transaction; a failure in the third writes nothing; two releases over the same designs do not deadlock; an unlisted changed design is named in the answer · `TestPublicationTests`: no version row; the artefact expires; a test of an unchanged agent reuses the published artefact and is never swept · `SweepTests`: an expired artefact of a waiting run is kept · `TestRunTests`: a draft is run from the canvas; its link, its events and the component's run record say `test`; a node is run alone with input from an earlier run · `SecondApproverTests`: the publisher cannot approve their own; a rejection leaves nothing published |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-e2e` |
| Done when | Several designs are published together or not at all, and a draft is run without being published and without leaving anything behind |
