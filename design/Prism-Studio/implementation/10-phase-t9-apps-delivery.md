# Phase T9 — Apps: Delivery

**Goal:** what was published reaches people: a chat page, an embedded chat, a schedule, a webhook, an interface in OpenAI's form, and messaging platforms. All of them are callers of the one app runner of T3. The Conversations and Channels modules and the session, schedule and webhook parts of the Agents module are Prism-RAG's, moved, with their far end replaced. Written against [L07](../low-level-design/L07-apps.md), sections 2, 3 and 7 to 10, and [design 06](../design/06-apps-and-delivery.md). This phase ends the third milestone.

**Work packages:** 6 · **Engineer-weeks:** 7 · **Needs:** `RAG-C3.3`

| WP | Title | Size | Depends on |
|---|---|---|---|
| T9.1 | The chat app's back end | L | T7.6, T6.5; `RAG-C3.3` |
| T9.2 | The chat page and the embedded chat | M | T9.1, T5.8, T4.7 |
| T9.3 | The live version | M | T6.5, T3.1 |
| T9.4 | Schedules, webhooks and events | M | T9.3; `RAG-C3.3` |
| T9.5 | The OpenAI form | M | T9.1 |
| T9.6 | Channels | M | T9.1; `RAG-C3.3` |

**Exit:** milestone *A solution without a context layer*: an agent and a flow with a team are designed, published and used in a chat app, with an approval decided in the inbox, on a deployment where Prism-RAG is not installed.

---

### T9.1 — The chat app's back end

**Requirements:** STU-PUB-4, STU-PUB-12, STU-ORG-1, STU-ORG-3, STU-OPS-6 · **Design:** L07, sections 2, 3 and 8; L09, section 3.1; L02, section 6 · **Depends on:** T7.6, T6.5; `RAG-C3.3` · **Size:** L

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3 into `src/Modules/Apps`: its Conversations module (assistants, conversations, messages, feedback, attachments, title generation, the 5 tables) and the session part of its Agents module (`agent_sessions`), with their tests; `PrismRag.AI/Conversations`. The `sessions` and `messages` tables of T3.1, which were made in the shape the two merge into |
| Code | Received by document 00, section 6. The moved conversation service's own answer loop (retrieval, the model call, citation insertion) is deleted: a turn is `IAppRunner.StartAsync`, and the answer is the run's. What stays of the moved code is what is about the conversation: sessions listed, renamed, pinned and deleted; the transcript's paging; feedback on a message; attachments uploaded as blobs with type and size limits and handed to the run as files; a title made after the first turn by one model call through the model plane (feature `studio.chat.title`); suggested follow-up questions where the app's settings ask for them. An assistant of the moved module becomes an app of kind `chat` over an agent design; a script in `tools/` maps exported assistants for anyone who ran the pre-release. The app's settings: greeting, suggested prompts, fields asked before the first turn (from `begin` for a flow), whether reasoning and tool calls are shown, attachment rules, `cancelOnLeave`. `POST …/apps/{app}/sessions/{session}/messages` with the stream of L09, section 4, or `202`. Access by L07, section 8: `members`, `named` with grants on the app, `link`. A session of a `named` or `members` app belongs to its user; deleting a session calls `IAgentPlane.DeleteSessionAsync` for the component's session. Retention of sessions by the workspace's setting, as a leased job |
| Tests | The moved conversation tests that concern sessions, the transcript, feedback and attachments, adapted; those of the deleted answer loop removed, each with a row in the deviations log naming where the behaviour is tested now · `ChatTurnTests`: a turn against an agent, a team and a flow; a question raised by the run is answered in the same session; `studio.session.busy` and `studio.session.waiting` · `AttachmentTests`: type and size limits; a file reaches the run and no other session · `AccessTests`: the table of L07, section 8, row by row · `SessionDeletionTests`: the transcript, the blobs and the component's session are gone · `TitleTests`: made once; its cost recorded under its feature |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-security`, `openapi-check` |
| Done when | A conversation is a session of an app whose every turn is a governed run, and nothing of Prism-RAG's own answer loop remains |

### T9.2 — The chat page and the embedded chat

**Requirements:** STU-PUB-4, STU-PUB-5, STU-SEC-4, STU-SEC-6, STU-TST-3, STU-UX-1 · **Design:** L10, sections 8, 9 and 11; design 06, section 2 · **Depends on:** T9.1, T5.8, T4.7 · **Size:** M

| | |
|---|---|
| Starts from | The moved chat screens and `lib/runState.ts`; the moved embedded page; the moved browser journeys |
| Code | `applyRunEvent` as the pure reducer over the events of L09, section 4, in place of the moved reducer over Prism-RAG's events. The chat view from it: streamed text flushed once a frame, reasoning collapsed, tool calls with arguments and results for those who may see content, guardrail verdicts, attachments, usage; an approval or a question raised by the run as a card in the conversation with its form, and a link to the inbox. Citations render as chips whose source opens in T10.5; without a context layer no citation arrives and none is drawn. The test pane on the canvas is the same view over a test run, with the timeline of events. The embedded pages as a second bundle that imports nothing of the shell and talks only to `/public/apps/{token}`: the page itself, and a script that places a launcher on a host site. The public routes under the embed scheme of T4.7, with the origin check and the app's own rate limits. The target `test-browser`: a browser driver against the end-to-end host |
| Tests | `applyRunEvent.test.ts`: tables of event sequences and expected states, among them a reconnection in mid-answer and a run that parks · component tests for the chat view and the request cards · `EmbedIsolationTests`: the embedded bundle's requests go nowhere but its token's routes; a token for one app opens no other app, no session of another visitor and no route of the workspace · `HostileContentTests`, extended to tool results and attachment names in the chat · browser: `FirstAgentJourney`: from an empty workspace with a model connection, a scripted builder publishes a chat app over an agent with one tool and gets an answer; the script's own steps are the baseline for the timed study of STU-UX-1 |
| Verify | `test-web`, `web-build`, `test-browser`, `test-security` |
| Done when | A person talks to a published design in a page, on Studio's site or on another, and sees everything the run did that they are allowed to see |

### T9.3 — The live version

**Requirements:** STU-PUB-2, STU-PUB-3, STU-GOV-3, STU-GOV-4, STU-TST-7 · **Design:** L09, section 3.5; L07, section 1; L02, section 6 · **Depends on:** T6.5, T3.1 · **Size:** M

| | |
|---|---|
| Starts from | `apps.live_version` and `app_live_history` of T3.1; the pending changes of T6.6 |
| Code | `PUT /apps/{app}/live` with a version and a reason: a compare-and-set on the app, a row of `app_live_history`, the audit record `studio.app.live_changed` with the old and new versions, the event `studio.app.live_changed`. The runner reads the live version once, when a run starts, and the link records it: a run in progress finishes on the version it started with, and a session's next turn takes the new one. Roll-back is the same call with an earlier version, offered as one step from the history. Where the workspace asks for a second approver, the answer is `202` with a pending change under `st:` in the inbox. An evaluation gate: an app may name evaluation sets, and the change is `studio.app.gate_failed` while the latest run of a named set against that version failed or is missing; the sets themselves arrive in T11.5, and until then the gate's list is empty. `studio.app.version_unknown`. Apps listed with their live version, the latest version of their design, and whether they differ. Disabling an app |
| Tests | `LiveVersionTests`: the next run takes the new version; a run that started before the change completes on the old one, also across a restart; a session's later turn takes the new one · `RollbackTests`: one call; the history shows both changes · `LiveApprovalTests`: with a second approver required the change waits, and the requester cannot approve it · `LiveConcurrencyTests`: two changes at once, one wins and the other is told the current state · `AuditTests` |
| Verify | `test-unit`, `test-component`, `test-runtime` |
| Done when | Which version an app serves is one recorded fact, changed and reverted in one step, without disturbing a run |

### T9.4 — Schedules, webhooks and events

**Requirements:** STU-PUB-7, STU-PUB-8, STU-FLW-4, STU-SEC-5, STU-DEP-2, STU-API-5 · **Design:** L07, section 7; L02, section 6 · **Depends on:** T9.3; `RAG-C3.3` · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3: the schedule and webhook parts of its Agents module (`schedules`, `webhooks`, `webhook_calls`, the dispatcher, the signature checks) with their tests; its Platform module's outbound webhooks arrive with `RAG-C3.5` |
| Code | Migration `0013_triggers.sql`: `schedules`, `webhooks`, `webhook_calls`. Schedules: the dispatch every 15 seconds under the lease `schedule-dispatch` with the query and the loop of L07, section 7.1: the next occurrence by the cron library in the schedule's time zone, `on_missed`, a job that starts the run with the key `schedule:<id>:<due>`, five consecutive failures disable the schedule and tell its owner. Webhooks: `POST /hooks/apps/{token}` with the seven steps of section 7.2: the token by prefix and constant-time hash, method and source address, the four kinds of security, the replay window with the unique index on the signature's hash, the body limit, the start as the app's principal, `accepted` or `result`. The HMAC header `X-Prism-Signature` with several `v1` values during a rotation. Events: an app of a flow may name a topic; Studio subscribes through the run plane and starts the run with the key `event:<id>`, marked with STU-DEP-2. Outbound webhooks of a workspace for `studio.design.published`, `studio.run.failed`, `studio.approval.waiting` and `studio.app.live_changed`: signed the same way, delivered from the outbox with retries and a delivery log |
| Tests | The moved schedule and webhook tests, adapted to the runner · `ScheduleDispatchTests`: two instances dispatch and each due time starts one run; a daylight-saving gap and overlap; a missed time by each `on_missed`; a run within 60 seconds of its time · `WebhookSecurityTests`: each kind; a wrong signature is `401`; a replayed call is `409`; a stale timestamp is refused; an unknown token and a wrong token answer alike; a rotated secret is accepted during its overlap · `WebhookResultTests`: `result` waits and answers, or `202` after the timeout · `EventTriggerTests`: an event delivered twice starts one run · `OutboundWebhookTests`: signed; retried; the log shows each attempt |
| Verify | `test-unit`, `test-component`, `test-security`, `test-runtime` |
| Done when | A run starts by the clock, by another system's call and by an event, each once, and other systems hear what Studio did |

### T9.5 — The OpenAI form

**Requirements:** STU-PUB-6 · **Design:** L07, section 9 · **Depends on:** T9.1 · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3: `Hosts/PrismRag.Api/OpenAICompat/*` for assistants and agents, with its tests |
| Code | `POST /openai/v1/chat/completions` and `/openai/v1/responses`, and `GET /openai/v1/models`, on the app runner: `model` as `app/<slug>` and `404 model_not_found` otherwise; the last user message as the input, image and file parts as attachments; earlier messages as the turn's history with no session, or the extension field `session`; `user` as the visitor; sampling fields ignored with a response header that says so; `tools` and `tool_choice` refused. The mapping of Studio's events to chunks and to response items by the table of section 9, with `prism.citations` and `prism.pending` as extension fields. Errors in OpenAI's error object with Studio's code. A validation warning on a design whose app is of kind `api` and which can ask a person. The Agent-to-Agent and AG-UI protocols are not built in version 1.0 (the README lists them): the app kinds `a2a` and `agui` are reserved in the schema and refused |
| Tests | The moved compatibility tests, adapted · `OpenAiFormTests`: a request made with OpenAI's own client library, pinned in the test project, streams and completes against an app; `usage` is the run's; an unknown model; a refused field · `OpenAiPendingTests`: a run that parks ends the response with `prism.pending` and can be answered through the run's routes · `OpenAiModelsTests`: a key sees only the apps its scope names |
| Verify | `test-unit`, `test-component`, `openapi-check` |
| Done when | A program written for OpenAI's interface talks to a published app by changing an address, a key and a model name |

### T9.6 — Channels

**Requirements:** STU-PUB-9, STU-EXT-2, STU-ORG-1 · **Design:** L07, section 10; L01, section 8 · **Depends on:** T9.1; `RAG-C3.3` · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.3 into `src/Modules/Channels` and `src/Plugins/Channels.*`: its Channels module (2 tables) and the five plugins (Slack, Microsoft Teams, Telegram, Discord, WhatsApp) with their tests; the channel port `IChatChannel` |
| Code | Received by document 00, section 6. Migration `0014_channels.sql`: `channels`, `channel_conversations`. The inbound path of L07, section 10: `Verify`, `Parse`, de-duplication on the platform's message identifier through the inbox table, the session by channel and platform conversation, a job, `200` at once. The job: `IAppRunner.StartAsync` detached with the trigger `Channel`, then the run's events followed: an edited message at most once a second where the platform can edit; the final text split at the platform's limit, citations as a numbered list of links; a request as the plugin's buttons or form where it has them, and always a link to the inbox; a failure as a short apology with the code. The role `channels`, which holds the sockets of platforms that need one. A platform user is a visitor of the app, or a member where the workspace linked the platform's directory. A channel's credentials through `ISecretWriter`. `IChatChannel` registered through `StudioPluginBuilder.AddChannel`, with the moved conformance kit as `TCK-CHANNEL` |
| Tests | The moved module and plugin tests, adapted to the runner · `ChannelInboundTests`: a platform's retry of one message starts one run; a request that fails verification is `401` · `ChannelOutboundTests`, with a scripted platform: an answer is edited in place and then finalised; a long answer is split; an approval shows buttons and a link · `ChannelIdentityTests`: a visitor has no access to a member's documents; a linked member runs as themselves · `TCK-CHANNEL` over the five plugins |
| Verify | `test-unit`, `test-component`, `test-runtime`, `test-security`, `test-e2e` |
| Done when | The third milestone holds: `SolutionWithoutContextTests` passes end to end with the three context packages not loaded |
