# Events of a run

A run's events are server-sent events: on the stream a run of an app answers with, on `GET /api/v1/workspaces/{workspace}/runs/{run}/events`, on a chat turn, and on a test of a draft. Each event has a name (`event`) and JSON data (`data`). An event's `id` is `<sequence>.<index>`; send the last one you received as `Last-Event-ID` to resume after it. An event without an `id` is transient (a delta of text): after a reconnection in mid-answer, `message.snapshot` gives the text so far instead.

The values a run reads and writes (a tool's `arguments` and `result`, a node's `input` and `output`, and the text of content events) are present only for a caller who may read the run's content. A client should ignore an event it does not know: later versions add events, never change one.

## The run

| Event | Data | When |
|---|---|---|
| `run.started` | `runId`, `sessionId` (a chat), `design`, `version`, `mode` | The run began |
| `run.resumed` | `runId` | A parked run went on |
| `run.suspended` | `reason` (`approval`, `input`, `operator`, `event` or `timer`), `waitingFor` | The run waits; it is parked, and costs nothing while it waits |
| `run.completed` | `runId`, `status`, `durationMs` | The run ended well |
| `run.failed` | `runId`, `code`, `message`, `retryable`, `nodeId` | The run ended with an error; `code` is listed in [the error codes](errors.md) or is a component's |
| `run.cancelled` | `runId`, `reason` | Someone cancelled the run |

## Steps

| Event | Data | When |
|---|---|---|
| `node.started` | `nodeId`, `nodeName`, `step`, `parentNodeId`, `input` | A node of a flow began |
| `node.completed` | `nodeId`, `port`, `durationMs`, `usage` (`inputTokens`, `outputTokens`, `cost`, `currency`), `retries`, `output` | It ended, by the port named |
| `node.failed` | `nodeId`, `code`, `message`, `handled`, `durationMs` | It failed; `handled` when its error port or policy took over |
| `tool.started` | `toolCallId`, `name`, `nodeId`, `arguments` | A tool was called |
| `tool.completed` | `toolCallId`, `status` (`ok`, `error` or `denied`), `durationMs`, `result` | The call ended |
| `retrieval.completed` | `nodeId`, `count`, `sources` (`id`, `documentName`, `pages`, `score`) | A context layer was searched |
| `agent.delegated`, `agent.returned` | `from`, `to`, `runId` | An agent asked another, and had its answer |
| `agent.handoff` | `from`, `to` | An agent handed the conversation to another |
| `guardrail.verdict` | `guardrail`, `stage`, `verdict` (`allowed`, `changed`, `blocked` or `escalated`) | A guardrail judged a text |

## People

| Event | Data | When |
|---|---|---|
| `approval.requested` | `requestId`, `inboxId`, `title`, `details`, `assignees`, `expiresAt`, `canDecide` | The run asks for an approval; it is in the assignees' inbox |
| `approval.decided` | `requestId`, `decision`, `decidedBy` | Someone decided |
| `input.requested` | `requestId`, `inboxId`, `prompt`, `schema` | The run asks a question; answer it at `POST …/runs/{run}/inputs/{requestId}` or from the inbox |
| `input.received` | `requestId` | The answer arrived |

## The answer

| Event | Data | When |
|---|---|---|
| `content.delta` | `text`, `nodeId`, `messageId` | A piece of the answer as the model writes it. Transient |
| `reasoning.delta` | `text`, `nodeId` | A piece of the model's reasoning, where the app shows it. Transient |
| `message.snapshot` | `messageId`, `text` | The answer so far, once after a reconnection in mid-answer |
| `message.completed` | `messageId`, `text`, `structured`, `citations`, `attachments` | The whole answer |
| `citations` | `citations` (`start`, `end`, `sources`), `sources` (`id`, `kind`, `documentName`, `pages`, `score`, `link`, …) | Where the answer's passages came from |
| `attachment` | `name`, `mediaType`, `sizeBytes`, `link` | A file the run made |
| `usage` | `inputTokens`, `outputTokens`, `cost`, `currency`, `byModel` | What the run used |

## The stream

| Event | Data | When |
|---|---|---|
| `events.dropped` | `count` | The stream fell behind and dropped events: fetch the run and its trace |
| `reconnect` | — | The server is stopping: reconnect with the last `id` |
| `warning` | `code`, `message` | Something the client may show, such as a citation that could not be attributed |

## Other streams

| Route | Events |
|---|---|
| `GET …/designs/{design}/draft/events` | `draft.saved`, `draft.locked`, `draft.unlocked`, `design.published`: for a second person who has the canvas open |
| `GET …/inbox/events` | `inbox.added`, `inbox.removed` |
| `GET …/operations/{id}/events` | `operation.progress`, `operation.completed`, `operation.failed` |
