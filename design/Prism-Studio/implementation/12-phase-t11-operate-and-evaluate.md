# Phase T11 — Operate and Evaluate

**Goal:** a person sees every run on the canvas it ran, decides everything that waits for them in one place, knows what was spent and by what, searches the audit trail, sees whether each component is healthy, measures a design against cases before making it live, and can have their data exported or removed. Studio stores links and reads the rest from the components. Written against [design 09](../design/09-operations-testing-and-observability.md), sections 1, 2 and 4, [L09](../low-level-design/L09-api-contracts.md), section 3, [L10](../low-level-design/L10-web-client.md), section 9, and [L11](../low-level-design/L11-hosting-and-operations.md), sections 3 to 5.

**Work packages:** 6 · **Engineer-weeks:** 7 · **Needs:** `RAG-C3.5` (already received in T4.8)

| WP | Title | Size | Depends on |
|---|---|---|---|
| T11.1 | Runs, the trace and the overlay | M | T7.6, T5.8 |
| T11.2 | The inbox | M | T7.4, T9.3 |
| T11.3 | Usage and cost | M | T8.1, T3.1 |
| T11.4 | Audit, health and the operator's view | M | T4.8, T1.7 |
| T11.5 | Evaluation | L | T6.6, T9.3 |
| T11.6 | Retention and privacy | M | T9.1, T4.5 |

**Exit:** an operator opens a failed run of last week on the canvas of the version it ran, sees the node that failed and why, finds the publication that introduced it in the audit trail, and an evaluation set now stops that version from being made live again.

T11.1 to T11.4 need nothing of T10. Where a context layer exists they show its sources and its health; without one they show nothing of it.

---

### T11.1 — Runs, the trace and the overlay

**Requirements:** STU-RUN-1, STU-RUN-2, STU-RUN-3, STU-RUN-6, STU-TST-2, STU-TST-3, STU-TST-6, STU-ORC-10, STU-AGT-10 · **Design:** design 09, sections 1.1, 1.3 and 2.1; L09, sections 3.3 and 4; L10, section 9 · **Depends on:** T7.6, T5.8 · **Size:** M

| | |
|---|---|
| Starts from | `run_links` of T3.1 and the run routes of T3.5; the moved trace export of Prism-RAG's Platform module (received in T4.8); the moved `RunOverlay` and run list screens |
| Code | `GET /runs` over `run_links`, joined at read time with the state each component reports, with the filters app, design, version, who started it, state, mode, trigger, period and cost, on the indexes of L02, section 10; tests shown apart. `GET /runs/{run}/trace`: for each node its activations with status, port taken, duration, usage and retries, and input and output summaries for a caller who may read content; for an agent node its steps, model calls, tool calls with arguments and results, retrieved passages with scores and guardrail verdicts; assembled at read time from the component's events and records through the agent and run planes, with the tree of child runs for a team. A run's model calls with their cost, from `IModelPlane.QueryUsageAsync` by the run's tag. `POST /runs/{run}/rerun`: a new run with the same input on the same version, or for a workflow from its last checkpoint through `IRunPlane.RerunAsync`. Dry runs: `dryRun` on a start, passed as Prism-Agents' dry-run setting, and honoured by the `http-request`, `tool` and `code` nodes through a declared or recorded result; `node.completed` marks a node that was not really executed. Why a run failed: the failing node, the code, whether a retry can succeed, and for a refusal by policy the rule and where it is set. A link to the telemetry back end by trace identifier, where one is configured. In the client: the run list; a run opened read-only on the canvas of its version (`GET …/versions/{n}`) with `RunOverlay` fed by `applyRunEvent` over `GET /runs/{run}/events?follow=false`; a node's record fetched on demand; the timeline; for a team, who did what in order with each member's cost; the draft locked while its test run is in progress |
| Tests | `RunListTests`: each filter; the query plans use their indexes at a million links; a run whose component no longer has it is listed with what the link holds · `TraceTests`: for an agent, a flow and each team pattern, the trace assembled from recorded component events equals a committed expectation; content is absent for a caller without the permission · `RerunTests`: on the version the run had, not the live one · `DryRunTests`: no request leaves the host from a node with an effect, and the overlay marks each · client: `RunOverlay` over recorded event files, among them a loop with several activations · end to end: the phase's exit, up to the failed node |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-web`, `openapi-check` |
| Done when | Any run, old or in progress, test or live, is read back on the drawing that produced it, from the components' own records |

### T11.2 — The inbox

**Requirements:** STU-RUN-4, STU-RUN-5, STU-FLW-3, STU-GOV-3 · **Design:** design 09, section 2.2; L09, sections 3.4 and 5 · **Depends on:** T7.4, T9.3 · **Size:** M

| | |
|---|---|
| Starts from | The first inbox of T3.5 (agents), its extension in T7.4 (workflow), and Studio's own pending changes of T6.6 and T9.3; the moved notification and mail code of the Identity module |
| Code | One list from three queues, merged by time and not copied: `ag:` from `IAgentPlane.ListApprovalsAsync` and pending inputs, `wf:` from `IRunPlane.ListApprovalsAsync` and requests, `st:` from Studio's pending changes. `InboxAssignments`: which items a person may decide, from the item's assignees (people, groups, roles), the workspace's approval rules, and the rule that a requester does not approve their own change. Each item with what is asked, the run and its app, the node, the policy that asked, who else may decide, how many must, and when and how it expires. `POST /inbox/{id}/decision` and `/answer`, forwarded by prefix, with `studio.inbox.already_decided` and `studio.inbox.not_assigned`. `GET /inbox/events` (`inbox.added`, `inbox.removed`), fed by the followers' and projectors' events, not by polling the components. A builder's own test run is answered in the test pane whatever the assignment says, recorded as such, and forbidden where policy says so. Notifications: a row for each assignee when an item arrives; in Studio as a count and a list; by email through the job `mail` where the person allows it, with a link and no content of the request. The gauge `prism.studio.inbox.waiting` and the histogram of waiting time. The client's inbox, with the forms a question's schema generates |
| Tests | `InboxMergeTests`: items of the three queues in one order; paging across them is stable · `InboxAssignmentTests`: a table of items and people, and who sees and may decide each · `InboxDecisionTests`: each kind is decided once and resumes its run or applies its change; two approvers of a two-approver step · `InboxEventsTests`: an item appears in an open stream within a second of the run parking, and leaves when another person decides · `NotificationTests`: one email for an item and an assignee; none for a person who turned it off; the email holds no request content · `SelfTestDecisionTests` |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-web` |
| Done when | Whatever waits for a person, in whichever component, is in one list for exactly the people who may answer it |

### T11.3 — Usage and cost

**Requirements:** STU-OPS-1, STU-OPS-2, STU-OPS-5, STU-RUN-6 · **Design:** design 09, section 2.3; L01, section 7 · **Depends on:** T8.1, T3.1 · **Size:** M

| | |
|---|---|
| Starts from | The moved usage API of Prism-RAG's Platform module (received in T4.8), which read Prism-RAG's own token ledger; the moved usage screens. Prism Gateway's ledger through `IModelPlane.SumUsageAsync` and `QueryUsageAsync` |
| Code | `GET /usage`, grouped by day, model, feature, user, session, run and agent, read from the gateway's ledger through the model plane and nothing else: the moved API's own ledger tables are not created. Two groupings of Studio's own, by joining the run tag with `run_links`: by app, and by design and version; done in pages over the ledger's sums by run, never by copying the ledger. Tests apart from live runs. A cost the price table does not cover is `null` and is drawn as "unknown", and a total that includes one says so. Quotas of T8.1 beside what was used, with the period's remainder. For an operator: `GET /admin/usage` across workspaces, and `GET /admin/workspaces` with members, usage, state and the suspend action of T4.5. Export as CSV. The client's usage screens, with charts by the moved chart components |
| Tests | The moved usage tests, adapted to the plane · `UsageGroupingTests`: against a seeded ledger, each grouping's sums equal the ledger's total; by app and by design they do so too, with runs that have no link counted under "other" · `UnknownCostTests`: a model without a price gives `null` in every grouping, and never zero · `UsageIsolationTests`: a workspace administrator sees one workspace; an operator sees all, and only an operator · `UsageScaleTests`: a month of a million ledger rows is grouped by app within two seconds |
| Verify | `test-unit`, `test-component`, `test-contract`, `test-security`, `test-web` |
| Done when | What a workspace spent is shown by what it built, from the one ledger, with nothing counted twice and nothing unknown shown as free |

### T11.4 — Audit, health and the operator's view

**Requirements:** STU-OPS-3, STU-OPS-4, STU-OPS-5, STU-OBS-2, STU-OBS-3, STU-OBS-4 · **Design:** design 09, sections 2.4, 2.5 and 4; L11, sections 4 and 5; L06, section 8 · **Depends on:** T4.8, T1.7 · **Size:** M

| | |
|---|---|
| Starts from | The moved audit views and export (received in T4.8); the audit records written since T4.8; `IPlane.CheckAsync` of T1.7; the moved system status screen |
| Code | `GET /audit` over `IAgentPlane.QueryAuditAsync`: by actor, action, target, run and period, for the workspace; `POST /audit:export` and `:verify` as the audit store's own operations, followed as operations; an operator's view of the system chain. `GET /system/health`: each plane's `PlaneHealth` with reachability, version and whether the version is in the range this build was tested against; the breakers' states; provisioning rows not applied; the scheduler's lag; each runtime host's last artefact read; the audit outbox's depth; each context binding's state. `/health/ready` by role, as L11, section 4, has it. Telemetry, completed: the activity sources and the spans of L11, section 5, with their attributes; the instruments of design 09, section 4; `telemetry.json` as the committed list. Logs with the scope of tenant, run and trace. Content absent from spans and logs by default, and present only where the workspace turned it on and the deployment allows it. Dashboards for the instruments, a view for one workspace and a drill-down for one run, as files under `deploy/dashboards` |
| Tests | `AuditRoutesTests`: each filter; a workspace sees only its records; export and verification complete and report · `HealthRouteTests`: a plane that is down makes the roles that need it unready and leaves the others ready; the context plane never affects readiness; an unsupported version is a warning · `TelemetryNamesTests`: what the host registers equals `telemetry.json` · `TelemetryScopeTests`: over the end-to-end suite, every span, log line and audit record of Studio carries the tenant, and the run where there is one · `LogContentTests`: the end-to-end suite with marker strings in every prompt, answer, document, tool argument and secret, and none in the captured logs and spans |
| Verify | `test-unit`, `test-component`, `test-e2e`, `test-security`, `test-web` |
| Done when | One page says whether the product is well, one search says who did what, and neither telemetry nor logs hold what a person wrote |

### T11.5 — Evaluation

**Requirements:** STU-TST-5, STU-TST-7, STU-CTX-7 · **Design:** design 09, section 1.4; L02, section 7; L11, section 3 · **Depends on:** T6.6, T9.3 · **Size:** L

| | |
|---|---|
| Starts from | New. `PrismAI.Agents.Evaluation`'s `EvaluationSet` form (status, end reason, tools that must or must not be called, output, citations, limits on cost, steps and tokens) and its JSON Lines; the gate's empty list of T9.3 |
| Code | Migration `0015_evaluation.sql`: `evaluation_sets`, `evaluation_cases`, `evaluation_runs`, `evaluation_results`. In `Prism.Studio.Operate`: a set with cases, each an input and what is expected; import and export in the component's JSON Lines. A run of a set against a version or a draft: the job `evaluation-run`, each case a test run through the app runner, at most four at a time for a workspace, cancellable, resumable after a restart without repeating finished cases. Grading: rules where a rule decides (an exact value, a pattern, a structure's field, a tool called or not, a source cited, a limit on cost, steps and tokens, the end reason); a model grader for the rest, through the model plane with the feature `studio.evaluation.grade`, with its verdict and reason kept, and a fixed prompt whose version is recorded with the result. Results case by case: passed or failed, why, cost, duration, the run. A comparison of two runs of one set, case by case. "Save as a case" on any run, with the builder's correction of what was expected. The gate of T9.3, now real: an app names sets, and its live version cannot be set to a version whose latest run of a named set failed or is missing. A context layer's retrieval is evaluated by Prism-RAG's own evaluation through the forwarded routes; Studio's sets may assert citations. The client: sets, a run's progress, results, the comparison |
| Tests | `EvaluationSetTests`: the component's own example sets import and export unchanged · `GraderTests`: each rule on a table of results; the model grader with a scripted model, and a grader failure is "not graded", never "passed" · `EvaluationRunTests`: forty cases run four at a time; a restart in mid-run repeats no finished case; a cancellation stops the rest · `ComparisonTests`: a case that passed and now fails is shown first · `GateTests`: a version with a failed named set cannot be made live (`studio.app.gate_failed` with the set and its result); it can after a passing run; a version never run against the set cannot · end to end: the phase's exit, from the gate |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-e2e`, `test-web` |
| Done when | A design is measured against cases, two versions are compared case by case, and a failing set stands between a version and its users |

### T11.6 — Retention and privacy

**Requirements:** STU-OPS-6, STU-OPS-7, STU-WSP-7, STU-WSP-8 · **Design:** L11, section 3; L02, section 8; L06, sections 6 and 7.1; design 07, section 6 · **Depends on:** T9.1, T4.5 · **Size:** M

| | |
|---|---|
| Starts from | The moved retention code and the workspace export of Prism-RAG's Platform module (received in T4.8, joined to the saga in T4.5); the partition maintenance of T3.4 |
| Code | The leased work `retention`, hourly: sessions and their transcripts, run links, uploads, draft history, webhook calls, rate counters and delivered audit rows, each by the workspace's setting within the deployment's bounds; old partitions dropped, the next two months' created; published versions that no app, no kept run and no pin refers to, removed with their artefacts after the workspace's period. The workspace's retention settings, projected to Prism-Agents (`Retention`, `CaptureContent`) through the projection of T4.6, so that the components keep runs as long as Studio keeps their links. A person's data: `POST /privacy/requests` with a subject and `export` or `delete`, as an operation across Studio and every component: Studio's sessions, messages, uploads, grants and memberships; `IAgentPlane.DeleteUserDataAsync`; the run plane's instances started by the subject; `IContextPlane.ForgetUserAsync` for each binding; the report of what each removed or exported. Audit records stay for their period, with the subject's identifier kept and nothing of their content. The workspace's export as a package (its solutions, catalogue items without secrets, policy and settings) and its import, for moving a workspace between deployments |
| Tests | `RetentionTests`: each kind is removed at its age and not before; a version that an app or a kept run names is kept · `PartitionTests`: two months ahead always exist; a dropped partition takes no row younger than the setting · `PrivacyDeleteTests`: after a delete, a scan of every Studio table and of each component through its plane finds nothing of the subject but audit identifiers; another subject of the same workspace is untouched; an interrupted operation resumes · `PrivacyExportTests`: the export holds what the delete would remove · `WorkspaceExportTests`: an exported workspace imports into an empty deployment and its designs validate; the package holds no secret value |
| Verify | `test-unit`, `test-component`, `test-security`, `test-e2e`, `test-without-context` |
| Done when | Data is kept as long as the workspace says and no longer, and a person's data leaves every component in one operation that reports what it did |
