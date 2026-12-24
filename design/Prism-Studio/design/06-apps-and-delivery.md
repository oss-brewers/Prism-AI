# 06 — Apps and Delivery

How a published design is used. An app is the only way a run starts in production: it names a design, the version that is live, who may use it, and how they reach it.

## 1. Kinds of app

| Kind | Serves | A user reaches it by | Origin |
|---|---|---|---|
| `chat` | An agent, a team or a conversational flow | A page of Studio, or the same page embedded in another site | Moved: assistants of module Conversations; published agents of module Agents |
| `api` | Any design | HTTP with a key, in Studio's form or in OpenAI's | Moved: the run endpoints and `OpenAICompat` |
| `schedule` | A flow or an agent in task mode | A cron expression with a time zone | Moved: `agent_schedules` |
| `webhook` | A flow or an agent | An HTTP call from another system | Moved: `agent_webhooks` |
| `channel` | An agent or a conversational flow | A messaging platform | Moved: module Channels |
| `search` | A context layer | A search page with a generated summary | Moved: search apps |

A design can have several apps, and each has its own live version. That is how a new version is tried by a few before all: a second chat app on the newer version, for named people.

## 2. The live version

| Topic | Design |
|---|---|
| Setting it | `PUT /apps/{id}/live` with a version number. The app's row is updated and a row of `app_live_history` is added, in one transaction, with an audit record |
| The evaluation gate | An app may name evaluation sets. Setting a live version is refused while the latest run of a named set against that version failed or is missing (STU-TST-7) |
| A second approver | Where the workspace requires it (STU-GOV-3), the change becomes a pending change that another person with the publishing permission confirms. The requester cannot confirm their own |
| Effect | The next run starts on the new version. A run in progress, and a session's later turns of a durable flow that is waiting, finish on the version they started with: a run names its version, and the artefact is still there |
| A conversation that continues | A chat session's next turn uses the app's live version at that moment. The history travels, since it is the session's and not the version's. A conversation variable that the new version does not declare is kept and ignored |
| Rolling back | Setting the live version to an earlier number. Nothing is rebuilt |

## 3. Starting a run

Every kind of app ends in the same call.

```csharp
internal sealed class AppRunner(IAgentPlane agents, IRunPlane runs, IAppStore apps)
{
    public Task<RunHandle> StartAsync(App app, AppInput input, Caller caller, RunMode mode, CancellationToken ct);
}
```

| Step | Does |
|---|---|
| 1 | Authorises the caller for the app (section 8) |
| 2 | Reads the live version, or the version the request names when the caller may choose one, and from it the artefact to run: an agent by name and version, or a workflow by name and version |
| 3 | Admits the run: the workspace's concurrent runs and the app's rate limit. Token and cost quotas are Prism Gateway's and are met there |
| 4 | Opens or continues the session, and stores the user's message and attachments |
| 5 | Starts it. An agent: `IAgentPlane.StartRunAsync(agent, version, session, input, user, metadata)`. A workflow: `IRunPlane.StartAsync(name, version, input, idempotencyKey)` |
| 6 | Inserts the `run_links` row: the app, the design version, the session, the run's identifier, the component, test or live, who started it |
| 7 | Returns a handle whose event stream is the projection of section 4 |

The run identifier is the suite's one identifier for a run: it is the key of the Prism AI Workflow instance, the tag on every model call in Prism Gateway's ledger, and the key of the `run_links` row. From it, the operate area reaches everything ([document 09](09-operations-testing-and-observability.md)).

## 4. Events

A client of an app sees one event vocabulary, whichever component runs the design. The apps part projects the component's events onto it.

| Studio event | From Prism-Agents | From Prism AI Workflow |
|---|---|---|
| `run.started`, `run.completed`, `run.failed`, `run.cancelled` | `run.started`, `run.completed`, `run.failed`, `run.cancelled` | The instance's lifecycle events |
| `run.suspended`, `run.resumed` | `run.suspended`, `run.resumed` | The same |
| `node.started`, `node.completed` | `step.started`, `step.completed` (for a single agent, the agent is the one node) | The node pack's events |
| `content.delta`, `reasoning.delta` | The same | The agent node's updates, and a `message` node's stream |
| `tool.started`, `tool.completed` | The same | The same, through the agent node |
| `retrieval.completed` | The context provider's record of passages | The `retrieval` node's output |
| `approval.requested`, `approval.decided` | The same | A gate that opened and was decided |
| `input.requested`, `input.received` | The same | A request that an `await-response` node raised |
| `agent.delegated`, `agent.handoff` | `delegation.started`, `delegation.completed`, `handoff` | The same, through the agent node |
| `guardrail.verdict` | The same | The same, through the agent node |
| `citations` | — | — (produced by the apps part, section 5) |
| `usage` | `model.completed`, summed | The same, summed |
| `message.completed` | After `run.completed` | After the instance completes or parks for input |
| `error` | The same | The same |

| Topic | Design |
|---|---|
| Transport | Server-sent events. Each event has a sequence as its id. A client reconnects with `Last-Event-ID` and gets what followed |
| Where the sequence comes from | The component's own sequence, which both components keep with the run, so that a reconnection to any instance of the apps part resumes correctly. Deltas that a component marks as transient have no id and are not replayed |
| Detachment | A run does not belong to the request that started it. A client that leaves does not cancel it, unless the app is set to cancel after a grace period, as the moved completion service does for chat |
| What is hidden | Internal tool names, prompts and identifiers of an agentic search are replaced by neutral progress text, as the moved projector does. What a person may see of a run's content follows their permission (`runs.read_content`) |

## 5. Citations

When an agent has knowledge, its run ends with the sources it was given. The apps part then:

1. Reads the sources and the answer text from the run's result.
2. Calls `IContextPlane.AttributeCitationsAsync` (Prism-RAG's `POST /citations:attribute`), which validates the answer's markers and attributes unmarked sentences.
3. Emits `citations`, and stores the answer without markers, with the citations as a structure beside it.

Citation logic is Prism-RAG's. Studio shows the result: a citation chip opens the document at the passage, through the forwarded routes of the context plane. An app without a context layer has no citations and makes no call.

A design that uses the `answer` node gets its citations from Prism-RAG with the answer, and step 2 does not run.

## 6. Sessions and transcripts

| Topic | Design |
|---|---|
| A session | One conversation of one user or visitor with one app. It holds the title, the conversation variables that persist, and the session identifier that was given to Prism-Agents |
| Two records | The history a model reads is the session of Prism-Agents. The transcript a person reads is `messages` in Studio: text, citations, attachments, feedback. Both are written from the run's events. Neither is read to build the other |
| Why two | The model's history is compacted, and holds tool calls and results that a person is not shown. The transcript holds citations and feedback that a model is not given |
| A flow without an agent | Has no session in Prism-Agents. Its conversation variables are in the instance's state, and its transcript is in Studio |
| Titles | A short model call after the first exchange, off the critical path, through the model plane with the use `studio.session.title` |
| Attachments | Stored as blobs of Studio. A text attachment is given to the run as content. Another kind is parsed on demand through the context plane when a context layer is present, and is otherwise passed to a model that accepts files, or refused with the reason |
| Deleting | A session's deletion removes Studio's rows, asks Prism-Agents to delete its session, and, where the app wrote memory for the user, asks Prism-RAG to forget it |

## 7. The kinds in detail

### 7.1 Chat

| Topic | Design |
|---|---|
| Route | `POST /api/v1/apps/{app}/sessions/{session}/messages`, which answers with the event stream; `POST …/messages:cancel`; `POST …/inputs/{requestId}` to answer a question; `POST …/feedback` |
| A question from the run | `input.requested` shows a form built from the request's schema, in the conversation. Its answer resumes the run |
| An approval | Shown in the conversation to a user who may decide it, and in the inbox to every approver. Its decision goes to the component that raised it |
| Embedding | A script that opens the chat page in a frame, with an embed token bound to the app, an origin allow-list, and an optional signed assertion of the visitor's identity from the embedding site |
| Comparing | Two versions of an app side by side on one message, for a builder |

### 7.2 API

| Form | Routes |
|---|---|
| Studio's | `POST /api/v1/apps/{app}/runs` (start; `stream` true or false; `session` optional); `GET /api/v1/runs/{id}`; `GET …/events`; `POST …/inputs/{requestId}`; `POST …/cancel` |
| OpenAI's | `POST /openai/v1/chat/completions` and `POST /openai/v1/responses`, where `model` is `app/{slug}`; `GET /openai/v1/models` lists the apps the key may use. Citations are inline markers by default, as the moved endpoint writes them |

A model itself is not served here. A caller that wants a raw model in OpenAI's form uses Prism Gateway's host.

### 7.3 Schedules and webhooks

| Topic | Design |
|---|---|
| The scheduler | One leased job computes each schedule's next due time, starts the run with an idempotency key made of the schedule and the due time, and advances. A missed time is run once, late, or skipped, by the schedule's setting. A run starts within 60 seconds of its time |
| A webhook's security | None (only for a workspace that allows it), a static token header, basic, an HMAC signature over the body with a timestamp, or a signed token; with an address allow-list. A call older than the replay window, or with a seen signature, is refused |
| A webhook's answer | Immediately, with the run's identifier; or after the run, with its result, up to a timeout after which the answer is the identifier |
| Where they will go | To Prism AI Workflow's triggers, when it has schedules and webhooks and accepts triggers on definitions from a source (STU-DEP-1, STU-DEP-2). The tables and the screens stay; the firing moves |

### 7.4 Channels

| Topic | Design |
|---|---|
| The port | `IChannel`, moved from `PrismRag.Abstractions`: a transport (webhook or socket), inbound messages, outbound messages, and the platform's verification |
| Plugins | Slack, Microsoft Teams, Telegram, Discord, WhatsApp, each a package, moved |
| A conversation | A platform conversation maps to a session. The platform's user maps to a visitor of the app, or to a member where the workspace linked identities |
| Streaming | A platform that can edit a message gets the answer as edits at a bounded rate. Another gets the completed answer |
| Approvals and questions | Sent to the conversation where the platform has buttons or forms, and always to the inbox |

### 7.5 Search

A page over one context layer: a query, results grouped by document with highlights, and the optional sections of the moved search service (a summary with citations, related searches, a mind map). Each is a call to Prism-RAG through the context plane: `POST /retrieval` for results and `POST /answers` for the summary. The search app has no agent. It requires the capability `context`.

## 8. Who may use an app

| Access rule | A caller is accepted when |
|---|---|
| `members` | They are signed in and a member of the workspace |
| `named` | They are signed in and hold a grant on the app, themselves or through a group |
| `link` | They hold the app's embed token. They are a visitor, with no account |
| `key` | They present an API key of the workspace whose scope names the app |
| A channel | The platform's verification passed |
| A webhook | Its security check passed |

| Topic | Design |
|---|---|
| The identity a run carries | For a member, the person: the components see their subject and groups, and Prism-RAG applies their access to documents. For a visitor, a key, a channel user or a webhook, the app's own identity: a principal `app:<id>` with the scope the app was published with |
| What an app's identity may read | The datasets its context layers name, and no document whose access list excludes "anyone in the workspace". Publishing an app to visitors over a dataset with restricted documents shows a warning with the count |
| Limits | A rate limit for each app and for each visitor, in PostgreSQL so that it holds across instances |

## 9. Running without the design part

The apps part needs four things, none of which is the design part: the store (apps, sessions, published artefacts), the agent plane, the run plane, and the context plane where an app uses one. An architecture test holds that `Prism.Studio.Apps` references no module but its own contracts and those of Identity for the caller's principal (STU-PUB-13).
