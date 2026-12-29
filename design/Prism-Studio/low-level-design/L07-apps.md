# L07 — Apps

The apps part: how a run is started for any kind of app, how a session and its transcript are kept, how a component's events become the events a client sees, and the mechanics of streams, schedules, webhooks, the OpenAI form and channels. It is the package `Prism.Studio.Apps`.

## 1. Starting a run

```csharp
public interface IAppRunner
{
    Task<Result<StartedRun>> StartAsync(AppRunRequest request, CancellationToken ct);
}

public sealed record AppRunRequest
{
    public required AppRef App { get; init; }                     // by id or slug; or a draft, for a test run
    public required Caller Caller { get; init; }                  // who asks, and how they were authenticated
    public required AppInput Input { get; init; }                 // text, fields, attachments
    public SessionId? Session { get; init; }
    public int? Version { get; init; }                            // only a builder may name one
    public RunMode Mode { get; init; } = RunMode.Live;            // Live, Test, Evaluation
    public RunTrigger Trigger { get; init; }
    public bool DryRun { get; init; }
    public bool Detached { get; init; }                           // a schedule, a webhook that does not wait, a channel
    public string? IdempotencyKey { get; init; }
    public bool Stateless { get; init; }                          // no session: the input's history is the conversation (section 9)
}

public sealed record StartedRun(RunId Run, Guid? Session, RunComponent Component)
{
    public bool Duplicate { get; init; }                          // a repeated request under the same key
    public Principal Principal { get; init; }
}
```

`StartedRun` carries no events: a caller that wants them reads the projection of the run's component events (section 4) through the stream (section 6), and the follower (section 5) attaches its own.

```
StartAsync:
 1. app = load the app (or, for a test, the draft's design). Refuse: disabled; workspace not active; not live and no version named.
 2. principal = Authorise(caller, app)                                      // section 8
 3. Admit:
      rate limit for (app) and (app, caller)                                // L08, section 6
      idempotency: a seen key with the same body returns the run it started (Duplicate);
                   with a different body, studio.idempotency.mismatch (409)
 4. version = request.Version ?? app.live_version
    entry = the entry artefact of that design version                       // design_versions.artefacts[0]; for a test, the result of a test publication
 5. run = new RunId()                                                       // made here, so that the link exists before the run does
 6. IRunLinkStore.BeginAsync(link, the user's message, a new session or none), in one transaction:
      INSERT INTO sessions (…) when the session is new
      take the session for a conversational run:
        UPDATE sessions SET busy_run = $run WHERE id = $session AND busy_run IS NULL
        no row updated -> nothing is written; studio.session.busy (409), unless the app queues turns
      INSERT INTO messages (the user's message); INSERT INTO run_links (…)
 7. Start in the component:
      agent:    IAgentPlane.StartRunAsync(principal, { Agent = entry.Name, Version = entry.Version, Input, Session = session.component_session,
                                                      Run = run, IdempotencyKey = run, User, UserTokens, Detached, DryRun, Metadata })
      workflow: IRunPlane.StartAsync(principal, { Name = entry.Name, Version = entry.Version, Context = FlowContext(input, session, app),
                                                  IdempotencyKey = run, InitiatorId = principal.Subject, MaxLifetime = limits.maxActiveTime })
    on failure: mark the link 'failed_to_start', release the session, return the component's error
 8. Return StartedRun (run, session, component, principal)
```

| Topic | Rule |
|---|---|
| The run identifier | Made by Studio and given to the component: as `RunRequest.Run` to Prism-Agents, and as the idempotency key of the Prism AI Workflow instance, from which the flow's definition reads it. So one identifier names the run everywhere, and a repeated start finds the first |
| `Metadata` | `prism.studio.app`, `prism.studio.design`, `prism.studio.version`, `prism.studio.mode`, `prism.studio.trigger`. The components record it with the run, and Prism Gateway's tags carry the run, so usage can be grouped by app |
| Who knowledge retrieves as | No token travels in the start: `UserTokens` stays empty. The run's knowledge and memory ask for the run's identity from its link, and the context transport mints a token for the audience `prism-rag` at each call (L06, section 7.3): a signed-in member as themselves with Prism-RAG's `reader` permission only; a visitor, a key, a schedule or a channel as the app's principal, narrowed to `app_principal_scope` (section 8). Never a service identity |
| Detached | A chat turn is interactive. A schedule, a webhook that does not wait, and a channel are detached: no caller holds a stream |
| A flow's start context | `{ query, fields, files, user, session, app, conversation: <the session's variables> }`. `begin` writes it into `sys` and `conv` |

## 2. Sessions

![The states of a session](images/session-states.svg)

| Topic | Design |
|---|---|
| One turn at a time | The compare-and-set on `busy_run`. It is released by the projector when it sees the run end, and by a sweeper for a session whose run the component reports as terminal while `busy_run` is still set (a projector that died) |
| Waiting | A session whose run is parked stays taken. A new message from the user while it waits is the answer to the pending question when there is exactly one, and is refused with `studio.session.waiting` otherwise |
| `component_session` | The `SessionId` that Prism-Agents was given for this session's agent runs. Made on the first turn. A flow whose `agent` nodes share the flow's session use the same one |
| Conversation variables | Read from `sessions.variables` into the flow's start context, and written back from the instance's `conv` scope when the run ends or parks. An agent app has none |
| Titles | After the first completed turn, a job asks a model for a title of at most 8 words, through the model plane with the feature `studio.session.title`, on the background lane. A failure leaves the first 60 characters of the first message |
| Visitors | A visitor is identified by a random identifier in a cookie scoped to the embed origin, or by the embedding site's signed assertion. A visitor's sessions are theirs only while they hold it |
| Deletion | A person deletes their own session: its attachments, its messages and its row, in one transaction, refused with `studio.session.busy` while a run holds it. Deleting an app (`DELETE …/apps/{app}`) takes, in the transaction that deletes its row, its attachments through the attachment store (so that the blobs they counted are released) and the messages of every session it had, which `messages`, partitioned by month, cannot cascade from; its sessions, schedules, webhook, channels, embed tokens and live history go by their foreign keys. The records of its runs (`run_links`) stay, for the audit of what ran |

## 3. The transcript

`messages` is written from the run's events by the projector, never from the request thread, so that a turn is recorded even if the client left.

| Event | Write |
|---|---|
| The start of a turn | The user's row, in step 6 above |
| `message.completed` | One assistant row: the final text without citation markers, `citations`, `attachments`, `run_id`, `usage`. `message_count` and `last_activity_at` on the session, in the same transaction |
| `input.requested`, `approval.requested` | A `notice` row that says what is asked, so that the transcript reads correctly later |
| A run that fails or is cancelled | A `notice` row with the reason's code. Text streamed before the failure is not stored as an answer |

A turn's rows are written once: each row's identifier is derived from the run and the component's event that produced it, and `AppendOnceAsync` does not write an identifier that is there already, so a repeated projection, or a follower that takes over from another, is harmless.

## 4. The event projection

```csharp
internal interface IEventProjector
{
    IAsyncEnumerable<StudioEvent> Project(IAsyncEnumerable<ComponentEvent> source, ProjectionContext context, CancellationToken ct);
}

public sealed record StudioEvent(string Id, string Type, JsonElement Data);       // Id is empty for a transient event
```

Two projectors, one for each component, write one vocabulary.

### 4.1 From Prism-Agents

| `RunEvent` | Studio event | Data |
|---|---|---|
| `run.started`, `run.resumed` | `run.started`, `run.resumed` | `runId`, `version` |
| `step.started`, `step.completed` | `node.started`, `node.completed` | `nodeId` = the agent's name; `step` |
| `content.delta`, `reasoning.delta` | The same | `text`. Transient: no id |
| `model.completed` | Not mapped: the turn's `usage` comes from `run.completed`'s totals | — |
| `tool.started`, `tool.completed` | The same | `toolCallId`, a display name from the tool's registration, `status`, `durationMs`. Arguments and results only for a caller who may read content |
| `approval.requested`, `approval.decided`, `approval.escalated` | `approval.requested`, `approval.decided` | `requestId`, what is asked, the assignees, `expiresAt` |
| `input.requested`, `input.received` | The same | `requestId`, the form's schema |
| `guardrail.verdict` | The same | `guardrail`, `stage`, `verdict` |
| `delegation.started`, `delegation.completed`, `handoff` | `agent.delegated`, `agent.returned`, `agent.handoff` | The agents' display names |
| `run.suspended` | `run.suspended` | `reason` |
| `run.completed` | `usage`; where the run's knowledge retrieved passages, `retrieval.completed` for each step and origin, then `citations` and a `warning` for each statement no source supports; then `message.completed`, then `run.completed` | Section 5 |
| `run.failed`, `run.cancelled` | The same | `code`, `message`, `retryable` |
| `events.dropped` | `events.dropped` | The client reloads the run's state |

Prism-Agents keeps a run's final text and structured answer on its record, not in its events, and does not store its transient deltas. The projector reads the outcome at `run.completed` through a function of its context (`ProjectionContext.Outcome`), which reads the agent plane's run info (`Output`, `StructuredOutput`, `Cost`); the text of the step in progress, built from the deltas it has read, stands in only when there is no outcome.

What a run's knowledge retrieved is not an event Studio maps: Prism-Agents keeps each step's sources, with the provider or tool that supplied them, in the run's record. The end of the turn reads them there, so `retrieval.completed` comes at the end of the turn, with `step`, `origin`, the number of passages and their numbers, rather than when the retrieval happened.

### 4.2 From Prism AI Workflow

| Envelope | Studio event |
|---|---|
| `workflow.started` (with `resumed`) | `run.started`, `run.resumed` |
| `custom.node.started`, `custom.node.completed`, `custom.node.failed` (the node pack's events) | `node.started`, `node.completed`, `node.failed`, with `nodeId`, `port`, `durationMs`, `usage` |
| `agent.update` | `content.delta`, attributed to the node that produced it. Transient |
| `agent.response` | Kept as the node's final text, for `message.completed` |
| `request.pending` with port `input:<node>` | `input.requested` |
| `request.pending` with port `approval:<node>`, and a gate that opened | `approval.requested` |
| An approval decision | `approval.decided` |
| `workflow.waiting` | `run.suspended`, and `message.completed` for what the turn produced so far, so that a conversational flow that asks a question shows its text |
| `workflow.output` | The flow's result, kept for `message.completed` |
| `workflow.terminated` | By status: `run.completed` after `usage`, `citations` and `message.completed`; or `run.failed`; or `run.cancelled` |
| `custom.node.attachment` | `attachment`, with the file's name, type and a link |
| `superstep.*`, `executor.*` | Not shown. The run overlay reads the node events |

An `agent` node inside a flow produces the events of section 4.1 through the instance's own stream, since Prism-Agents' node forwards them as updates. They are projected with the node's id as their `nodeId`, so the overlay can open that node.

As built (T7.6): Prism AI Workflow names the node pack's events `custom.node-started`, `custom.node-completed`, `custom.node-failed` and `custom.node-attachment` (the event's type, without `Event`, in kebab case), with the event's properties under `properties`; a conversation variable's `custom.conversation-variable-set`. A flow logs its agents' updates (`NotificationPolicy.LogAgentUpdates`), so their `content.delta` events have identifiers and a reconnection resumes after the last one it had; only an update the instance did not store is transient, with `message.snapshot`. Prism-Agents' agent node does not forward its run's events into the instance: the projection gives `agent.delegated` with the node and the child run's identifier when the node's port asks, and a client opens that run's own stream for its deltas and tool calls. The follower also receives `conversation.variables` when the run parks or ends, which no client stream carries, and writes them back over the session's. `RunComponents` reaches a run's component from its link: the stream, the follower and the run routes read and control an agent's run and a flow's alike.

### 4.3 Sequence and resumption

| Rule | Detail |
|---|---|
| A Studio event's id | `<component sequence>.<index>`: the sequence of the component event it came from, and its position among the events that one component event produced. `run.completed`, with the `usage`, `retrieval.completed`, `citations`, `warning` and `message.completed` events before it, gives one id to each, all with one sequence |
| Reconnection | The client sends `Last-Event-ID`. The projector reads the component's events after that sequence, and skips the first `index + 1` events it derives from the next one where the sequence is equal |
| Stateless | The projector holds no state between connections. What it accumulates (usage, the final text, the open tool calls) it rebuilds by reading the run's events from the start, without emitting, up to the resume point. For a long run this is bounded by reading only the event types it accumulates from |
| Which instance | Any. The sequence is the component's, stored with the run |
| Transient events | Deltas have no id and are not replayed. A client that reconnects inside a step that has produced text in the events read gets `message.snapshot` first: that text, built from the deltas the projector read. Prism-Agents' record holds no text of an answer in progress, so a step whose deltas were not read gives no snapshot |

### 4.4 Content and the caller

| The caller | Sees |
|---|---|
| The person the run answers | Content deltas, the final message, citations, their own questions and approvals |
| A member with `runs.read` and not `runs.read_content` | Lifecycle, node and tool events without arguments, results or text |
| A builder or administrator with content permission | Everything, with tool arguments and results, redacted of secrets by the components |

`retrieval.completed` carries numbers only and is shown to every caller who sees the run. `citations`, the citation warnings and the citations of `message.completed` are shown only to a caller who may read content.

## 5. The end of a turn

```
on run.completed (or workflow.terminated with success), with result R:
  1. usage = run.completed's totals (agents) or the instance's usage scope (workflow); cost from the events' own figures, else the run's record
     emit usage
  2. passages = SELECT number, binding, chunk, ref FROM run_passages WHERE run = R.run      // what the run's knowledge gave the model
     if passages is not empty:                                                            // whatever the app's settings: citations are always shown
        sources = the run record's sources (step, origin, number, document, pages, positions, score)
        emit retrieval.completed for each (step, origin) { step, origin, passages, sources: the numbers }
        principal = the run's identity (L06, section 7.3)
        cited = IContextPlane.AttributeCitationsAsync(principal, binding,
                    { text: R.text with each [n] of a passage written [ID:n], sources: the passages' { id: number, ref } })
        text = cited.text; citations = cited.citations; sources = cited.sources, completed from the run's record and given the binding
        warnings = each sentence of at least 12 letters that no citation covers: studio.citations.unattributed
        on failure: the markers that name a passage of the run stand, each over its sentence, and nothing else;
                    one warning studio.citations.unchecked
        emit citations; emit warning for each
     for a flow whose answer came from an `answer` node (T10.6): citations = R.citations   // Prism-RAG made them
  3. text = the answer without its markers
     write the transcript (section 3), with the citations and sources; release the session; UPDATE run_links SET final_status, finished_at, cost
     emit message.completed { messageId, text, citations, attachments }
  4. emit run.completed
```

| Topic | Design |
|---|---|
| What is attributed | Prism-RAG attributes the answer's statements to the passages by their signed handles: the markers the model wrote, and the sentences it left unmarked by similarity. It returns no warnings, so Studio decides what is unattributed: a sentence that no citation covers is a warning, never an invented source |
| `run_passages` | Written by the runtime pack as each retrieval gives passages to the model: the number, the binding, the chunk and Prism-RAG's handle, never the text. Deleted with the run's other records by retention, and with the workspace |
| One attribution for each turn | The result is kept for the run in the process, so that the follower and a client's stream do not ask Prism-RAG twice. A failure to read what the run retrieved leaves the answer without citations, never without its text |
| The run's sources afterwards | `GET /runs/{run}` lists a run's sources, by number, with their step, origin, dataset, document, chunk, pages and score; it does not list model calls. A citation chip opens the Context area's document page at the passage (`?passage=`) and its page; positions are not drawn |
| The app's scope | `app_principal_scope` is replaced at each publication of a design with the datasets of the knowledge entries of the version's agent plans, on every app of the design (section 8) |

Steps 2 and 3 run in the projector that is attached to the run. For a run that no client follows, a background follower is attached instead: every run that an app starts has exactly one follower in the apps part that performs these steps. The follower's hold is a job of the queue `apps.follow` (kind `run.follow`), leased and renewed while it follows, so that a second instance takes the job over if the first dies; a job whose component stream closes before the run ends (a run that waits for an answer or an approval) goes back to the queue and is followed again. A client's stream is a second, read-only projection that emits and writes nothing.

## 6. Streams

| Topic | Rule |
|---|---|
| Format | `text/event-stream`. Each event: `id:` (omitted when empty), `event:` the type, `data:` one line of JSON. A comment line every 15 seconds keeps the connection open |
| Start | `POST …/messages` and `POST …/runs` with `stream: true` answer with the stream directly. `GET /runs/{run}/events` attaches to a run that exists |
| Buffering | Response buffering is off, compression is off for this content type, and each event is flushed |
| Limits | 20 open streams for a user and 2,000 for an instance by default. Beyond: `429` with `Retry-After` |
| Leaving | A chat app with `cancelOnLeave` (an option in the app's settings) cancels the run 10 seconds after its only stream closes, unless one reconnects. Every other run continues. A run's open streams are counted across instances in `run_watch` (L02, section 6); the apps role's maintenance sweeps a run whose last stream was on an instance that stopped within the grace |
| Shutdown | The host sends `event: reconnect` and closes. The client reconnects, to another instance |

## 7. Triggers

### 7.1 Schedules

```sql
-- every 15 seconds, under the lease 'schedule-dispatch'
SELECT id, workspace_id, app_id, cron, time_zone, input, next_due_at, on_missed
  FROM prism_studio.schedules
 WHERE enabled AND next_due_at <= now()
 ORDER BY next_due_at
 LIMIT 100
   FOR UPDATE SKIP LOCKED;
```

```
for each due schedule S (inside the transaction that locked it):
    due = S.next_due_at
    next = the first occurrence of S.cron after max(due, now) in S.time_zone        // the Cronos library; daylight-saving gaps and overlaps by its rules
    if now - due > 60 seconds and S.on_missed == 'skip': record a skipped occurrence
    else: enqueue a job { schedule: S.id, due }                                       // the job starts the run
    UPDATE schedules SET next_due_at = next, last_fired_at = now WHERE id = S.id
the job: IAppRunner.StartAsync(app, input = S.input, trigger = Schedule, idempotencyKey = "schedule:" + S.id + ":" + due)
    on failure: consecutive_failures += 1; after 5, the schedule is disabled and its owner is told
```

A run starts within 60 seconds of its time (FR-AGT-052): the dispatch runs every 15 seconds and the job queue is polled every second. The idempotency key makes a schedule fire once for one due time, whichever instance dispatches.

`runtime_timers` serves the `delay` node the same way: a row with the instance, the node and the due time; the dispatcher publishes `studio.timer.fired` with the instance as the correlation key.

### 7.2 Webhooks

`POST /hooks/apps/{token}`. No session, no workspace in the path.

| Step | Check | Failure |
|---|---|---|
| 1 | The token's first 12 characters find the row; the SHA-256 of the whole token equals `token_hash`, compared in constant time | `404`, the same as for an unknown token |
| 2 | The method is allowed; the source address is in `allowed_addresses` when the list is not empty | `405`, `403` |
| 3 | By `security`: `token`, a header equals the secret; `basic`; `hmac`, below; `jwt`, a token signed by the configured issuer | `401` |
| 4 | Replay: the timestamp is within `replay_window_seconds`, and the signature's hash is not in `webhook_calls` for this app (the unique index refuses a second insert) | `409` |
| 5 | The body is at most 1 MB, and is the run's input: as `fields` when it is a JSON object, otherwise as `query` | `413` |
| 6 | `IAppRunner.StartAsync` with the app's own principal, trigger `Webhook` | The runner's error |
| 7 | `respond = accepted`: `202` with the run id. `respond = result`: waits up to `result_timeout_seconds` for the run's result, then answers `200` with it, or `202` with the run id |

HMAC: the header `X-Prism-Signature: t=<unix seconds>,v1=<hex>`, where `v1` is HMAC-SHA256 with the webhook's secret over `<t>.<raw body>`. Several `v1` values are accepted, for a secret that is being rotated.

### 7.3 Events

An app of a flow may start on a domain event: Studio subscribes to the topic through the run plane and starts the run when it arrives, with the event as the input and `"event:" + the event's id` as the idempotency key. When Prism AI Workflow accepts triggers on definitions from a source (STU-DEP-2), the subscription moves into the flow plan.

## 8. Who may use an app

```
Authorise(caller, app) -> Principal, or refuse:
  caller.Kind == Member:
      require workspace membership
      app.access == 'members'                     -> ok
      app.access == 'named'                       -> require a grant on the app (the user's, or a group's)
      principal = User(subject, groups), permissions by role
  caller.Kind == EmbedToken:
      require app.access == 'link', the token bound to this app, the Origin header on its allow-list
      principal = App(app), visitor = caller.Visitor
  caller.Kind == ApiKey:
      require app.access == 'key' or the key's scope names the app
      principal = App(app) unless the key acts for a user
  caller.Kind == Channel, Webhook, Schedule:
      principal = App(app)
  a builder running a test:
      require edit on the design; principal = User
```

An app principal's subject is `app:<id>`. Its permissions are the least that running needs: in Prism-Agents `runs.start`, `runs.read`, `runs.answer` and `runs.read_content`, the last so that an API app returns to its caller the answer of the run it started (`PermissionMap.ForApp`); and for knowledge the scope stored in `app_principal_scope`: the datasets of the context layers its design uses.

## 9. The OpenAI form

`POST /openai/v1/chat/completions`, with a key.

| Request | Becomes |
|---|---|
| `model` = `app/<slug>` | The app. Any other value is `404 model_not_found`: models themselves are served by Prism Gateway's host |
| The last `user` message | `AppInput.Text`. Image and file parts become attachments |
| Earlier messages | With no `session`: passed as the turn's history, and no session is created. Studio's extension field `session` continues one by its identifier, or with `new` starts one |
| `stream` | A stream of chunks, or one response |
| `user` | The visitor's identifier |
| `temperature`, `max_tokens` and other sampling fields, and system messages | Ignored, and named in the response header `X-Prism-Ignored-Fields`. The app's design decides them |
| `tools`, `tool_choice` | Refused with `400`: an app's tools are its design's |
| Any other field | Refused with `400`, naming the extensions: `session`, `include_reasoning` and `citations` (`inline`, the default, or `none`) |

Every answer, a response or the last chunk, carries the extension fields `prism.run` and, when there is one, `prism.session`, beside `prism.citations` and `prism.pending` when the run gave them. Prism-RAG's embeddings and its raw model, `assistant/` and `agent/` targets are not part of this form: a model that is not an app is `model_not_found`.

| Studio event | Chunk |
|---|---|
| `content.delta` | `choices[0].delta.content` |
| `reasoning.delta` | Left out, unless the request asks for it with the extension field `include_reasoning` |
| `citations` | Inline `[n]` markers are already in the text when `citations: inline`, the default here, and left out with `none`. The structured form is in the extension field `prism.citations` of the last chunk either way |
| `approval.requested`, `input.requested` | `finish_reason: "requires_action"` is not used. The run parks, and the last chunk carries `prism.pending` with the request and where it is answered. A parked run that produced no text answers with its question as the content. A client of this form cannot answer it: the app's design should not ask in an API app, and validation warns when it does |
| `run.completed` | The final chunk with `finish_reason: "stop"` and `usage` |
| `run.failed` | An error object with the code |

`POST /openai/v1/responses` maps the same events to response items, with tool calls and reasoning as items. `GET /openai/v1/models` lists the apps the key may use, each as `app/<slug>`.

## 10. Channels

*Moved*: the Channels module and its five plugins. What changes is the far end.

```
inbound (a webhook of the platform, or a socket the 'channels' role holds):
    plugin.Verify(request)                                          -> 401 if not the platform
    message = plugin.Parse(request)                                 -> the conversation, the sender, the text, files
    dedupe on the platform's message id (inbox_messages)
    session = channel_conversations[channel, message.conversation] or a new one
    enqueue { channel, session, message }                           -> 200 to the platform at once

the job:
    IAppRunner.StartAsync(app = channel.app, input, session, trigger = Channel, detached)
    follow the run's events:
        content.delta       -> if the plugin can edit: update one message at most once a second; else: wait
        message.completed   -> the final text, split at the platform's length limit; citations as a numbered list of links
        approval.requested, input.requested -> the plugin's buttons or form where it has them; a link to the inbox always
        run.failed          -> a short apology with the code
```

A platform user is a visitor of the app, unless the workspace linked the platform's user directory to its members, in which case the run carries the member and their access to documents.

## 11. Search apps

No run. `GET /public/apps/{token}/search?q=` and its member counterpart `GET …/apps/{app}/search?q=` call the context plane, within the layer of the app's live version.

| Section of the page | Call |
|---|---|
| Results | `POST /retrieval` with the app's retrieval template (the layer's first when the settings name none), the query, the page, grouped by document |
| Summary | `POST /answers`, streamed, with the same template; first page only |
| Related searches, mind map | One model call each through the model plane, features `studio.search.related` and `studio.search.mindmap`; first page only |

Retrieval is made as the member, with Prism-RAG's reader permission, or as the app for a visitor or a key; a dataset the person may not read is left out. No search route reads `app_principal_scope`. The model calls run as the app, with the model of the app's settings (`default:chat` when it names none), tagged with the app.

One search is one event stream: `results` first, then on the first page `summary.delta` and `summary.completed`, `related` and `mindmap` for the sections the app has on (or `section.failed` for one that failed, and the next goes on), and `done`. The results thus appear before the summary. The page requires the capability `context`; without it the app kind is not offered.
