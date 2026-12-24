# Phase T3 — Apps: Runs and Streams

**Goal:** a published agent is served as an app. A caller starts a run over HTTP, reads its events as a stream that can be resumed, answers its questions and decides its approvals. Written against [L07](../low-level-design/L07-apps.md), sections 1 to 6, and [L09](../low-level-design/L09-api-contracts.md), sections 3, 4 and 6. This phase ends the first milestone.

**Work packages:** 6 · **Engineer-weeks:** 6.5 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| T3.1 | Apps, sessions and run links | M | T1.4, T1.3 |
| T3.2 | The app runner, for agents | M | T3.1, T2.2, T1.6 |
| T3.3 | The event projection from Prism-Agents | M | T3.2 |
| T3.4 | Streams, the run follower and the transcript | L | T3.3 |
| T3.5 | The API app, the run routes and a first inbox | M | T3.4 |
| T3.6 | The first milestone, end to end | S | T3.5, T2.7 |

**Exit:** milestone *A hand-published agent*.

---

### T3.1 — Apps, sessions and run links

**Requirements:** STU-PUB-2, STU-RUN-1 · **Design:** L02, section 6; design 02, section 3.4 · **Depends on:** T1.4, T1.3 · **Size:** M

| | |
|---|---|
| Starts from | New. The moved tables that later join these (`agent_sessions`, `conversations`, `messages`) arrive in T9 and are merged into the shape made here |
| Code | Migration `0005_apps.sql`: `apps`, `app_live_history`, `sessions`, `messages` and `run_links` (the last two partitioned by month, with the current and next two partitions), with their indexes and row-level security. `Prism.Studio.Apps`: the aggregates `App` (kind, design reference, live version, access, state), `Session` (the busy run, the component session, variables), `RunLink`; `IAppStore`, `ISessionStore`, `IRunLinkStore`. Until designs exist (T5.6), an app's design reference is a design identifier with no row behind it, and its live version points at an artefact directly: `apps.settings.entry` holds the entry artefact for a hand-published app, a field that T6.5 replaces with the version's own. A command for tests and the milestone: `prism-studio dev publish-plan <file>`, which validates a plan file, writes it to the store and creates an API app for it |
| Tests | `AppTests`: an app's kind allows only designs of fitting kinds; a disabled app starts nothing · `SessionTests`: the compare-and-set on `busy_run`; one of a user or a visitor · `RunLinkStoreTests`: the queries of L02, section 10, use their indexes (asserted on the plans) · row-level security on each table |
| Verify | `test-unit`, `test-component` |
| Done when | An app can name something to run, and a run can be found again by its app, its design and who started it |

### T3.2 — The app runner, for agents

**Requirements:** STU-PUB-2, STU-PUB-6, STU-PUB-12, STU-SEC-2 · **Design:** L07, sections 1, 2 and 8 · **Depends on:** T3.1, T2.2, T1.6 · **Size:** M

| | |
|---|---|
| Starts from | New |
| Code | `IAppRunner`, `AppRunRequest`, `StartedRun`, `Caller`. `AppRunner.StartAsync` for an entry of kind `agent`: the eight steps of L07, section 1: load, authorise, admit (idempotency by key; rate limits arrive in T4.8), choose the version and entry, take the session, make the run identifier and write the link and the user's message in one transaction, start through `IAgentPlane.StartRunAsync` with the metadata `prism.studio.*`, return the projection. On a failed start the link is marked and the session released. `Authorise` for the callers that exist now: a member, an API key (as a development key until T4.7), a builder's test. The session's `component_session` is made on the first turn |
| Tests | `AppRunnerTests`: each refusal (disabled, not live, workspace not active); the run identifier given to the component is the link's; a repeated idempotency key returns the first run; a second turn while one runs is `studio.session.busy`; a failed start leaves no busy session · `PlaneIdentityTests`: a run started for a member carries the member; one started for a key carries the app's principal `app:<id>` |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | One call starts a published agent as a named principal and leaves a link that every later feature finds the run by |

### T3.3 — The event projection from Prism-Agents

**Requirements:** STU-API-4, STU-RUN-6 · **Design:** L07, sections 4.1, 4.3, 4.4 and 5 · **Depends on:** T3.2 · **Size:** M

| | |
|---|---|
| Starts from | New. Prism-Agents' event names: `run.started`, `run.resumed`, `run.suspended`, `run.completed`, `run.failed`, `run.cancelled`, `step.*`, `model.completed`, `content.delta`, `reasoning.delta`, `tool.*`, `approval.*`, `input.*`, `guardrail.verdict`, `delegation.*`, `handoff`, `events.dropped` |
| Code | `StudioEvent`, `IEventProjector`, `AgentsEventProjector`: the mapping of L07, section 4.1; identifiers `<sequence>.<index>`; transient events without an identifier; usage accumulated from `model.completed`; the end of a turn (`usage`, then `message.completed`, then `run.completed`; citations join in T10.5); resumption by reading from a sequence and skipping the derived events already sent; `message.snapshot` after a reconnection in mid-answer; content withheld from a caller who may read the run and not its content. The projector is a pure function of the component's events and the caller: no state between connections |
| Tests | `AgentsProjectorTests`: tables of component events and the Studio events they must give, one for each kind of run: a plain answer, tool calls, an approval and its decision, a question, a delegation, a failure, a cancellation · `ProjectorResumeTests`: for every cut point of each table, the events after a reconnection continue exactly · `ProjectorContentTests`: without the content permission no delta, argument or result is emitted |
| Verify | `test-unit` |
| Done when | A client sees one vocabulary of events, and a reconnection at any point loses and repeats nothing |

### T3.4 — Streams, the run follower and the transcript

**Requirements:** STU-API-4, STU-PERF-4, STU-PERF-5, STU-REL-5 · **Design:** L07, sections 3, 5 and 6 · **Depends on:** T3.3 · **Size:** L

| | |
|---|---|
| Starts from | New. The forked API conventions for server-sent events |
| Code | `SseWriter`: `id`, `event`, one-line `data`, a comment every 15 seconds, no buffering, no compression for the content type, a flush for each event; the `reconnect` event on shutdown. Stream limits for a user and for an instance. `RunFollower`: for each run an app starts, exactly one follower in the apps role, held by a lease on the run identifier and renewed; it reads the run's events from the start and performs the end of a turn: the assistant's row in `messages` (idempotent by session and ordinal), `notice` rows for questions, approvals and failures, the session released, the link's final status and cost. A client's stream is a second, read-only projection. `cancelOnLeave` with its grace period. The job `run-reconcile`, for links without a final status and sessions whose run is terminal. Partition maintenance for `messages` and `run_links` |
| Tests | `SseWriterTests`: framing; nothing is buffered (a slow reader sees each event as it is written) · `RunFollowerTests`: the transcript is written when no client follows; a follower killed in mid-run is replaced and writes each row once; a session is released when its run ends, fails or is cancelled · `StreamLimitTests` · `ReconcileTests`: a link whose follower died gets its final status from the component · an overhead test: Studio's own time before the component is called, on a warm instance, against the 50 ms of STU-PERF-4, as a benchmark with a recorded baseline |
| Verify | `test-unit`, `test-component`, `test-runtime` |
| Done when | A run's turn is recorded whether or not anyone is connected, and any instance can serve any stream |

### T3.5 — The API app, the run routes and a first inbox

**Requirements:** STU-PUB-6, STU-RUN-3, STU-RUN-4, STU-API-1, STU-API-3 · **Design:** L09, sections 1, 3, 4 and 6; L07, section 8 · **Depends on:** T3.4 · **Size:** M

| | |
|---|---|
| Starts from | New, on the forked endpoint conventions (`MapApiGroup`, problem mapping, idempotency) |
| Code | `Prism.Studio.Server`: `POST /apps/{app}/runs` (stream, or wait up to `wait`, or `202`); `GET /runs/{run}`; `GET /runs/{run}/events` with `Last-Event-ID`; `POST /runs/{run}/cancel`, `/suspend`, `/resume`; `POST /runs/{run}/inputs/{requestId}`. A first inbox in `Prism.Studio.Operate`: `GET /inbox` over the agent plane's pending approvals and questions for the caller's workspace, `POST /inbox/{id}/decision` and `/answer`, forwarding to `IAgentPlane.DecideAsync` and `AnswerAsync`, with `studio.inbox.already_decided`. Problem details with the codes of L09, section 6; a component's code passed through. The generated OpenAPI description committed as `openapi/v1.json`, and the target `openapi-check` |
| Tests | `RunRoutesTests`: each route; each problem code; `wait` returns a finished run inline and `202` otherwise · `InboxTests` (agents): a pending tool approval appears for an approver, is decided once, and resumes the run; a second decision is refused · `ApiDescriptionTests`: the committed description equals the generated one |
| Verify | `test-unit`, `test-component`, `openapi-check` |
| Done when | Everything the first milestone needs is reachable over HTTP, by a described API |

### T3.6 — The first milestone, end to end

**Requirements:** STU-PUB-13, STU-REL-3, STU-REL-5 · **Design:** design 09, section 5.2 · **Depends on:** T3.5, T2.7 · **Size:** S

| | |
|---|---|
| Starts from | The fixture plans of T2.1; the host of T0.4 |
| Code | `tests/Prism.Studio.E2E.Tests`: the host in a container with PostgreSQL and a scripted model behind Prism Gateway. The target `test-e2e`. `AppsAloneTests` and `RuntimeAloneTests`, in their first form: a host with the roles `apps` and `runtime` and no `design` serves the app; a host with `runtime` alone resolves the plan. A record, `records/t3.6-milestone.md` |
| Tests | `HandPublishedAgentTests`: a plan file is published with the development command; a run is started over the API; a tool call that the workspace's policy holds raises an approval; the host is stopped and started; the approval is decided through the inbox; the run completes; the transcript and the link are complete; the gateway's ledger shows the run's model calls under the run's tag · the two "alone" tests |
| Verify | `test-e2e`, `test-without-context` |
| Done when | Milestone *A hand-published agent* holds, with Prism-RAG not installed and no moved code in the solution |
