# Agents and workflows

**Level:** Beginner → Advanced · **Status:** Designed — the canvas, nodes, runs, checkpoints, human-in-the-loop, publishing, webhooks, templates and custom ingestion pipelines arrive with Phase 6, WP-6.1 to WP-6.18 (release R3); Execute SQL, data and list operations, document generator, scheduled triggers and multi-agent presets with WP-8.10 (R4); memory nodes with WP-7.8 (R4). The canvas library was validated by the WP-0.8 prototype (in review). Nothing on this page can be used yet.

## In short

An **agent** in Prism-RAG is a small program you draw instead of write. On a **canvas** you place **nodes** — "ask a model", "search a dataset", "call an API", "branch on the answer", "wait for the user" — and connect them. You test it with a live trace of every step, then **publish** a version that people can chat with, that a web page can embed, or that another system can trigger. Runs are **durable**: a run that waits for a person, or is interrupted by a restart, picks up where it stopped.

The same canvas builds **custom ingestion pipelines**, which control how documents are parsed, chunked, enriched and indexed.

## Key ideas

| Idea | What it means |
|---|---|
| **Canvas** | The visual editor where nodes are placed and connected. |
| **Node** | One step: a model call, a retrieval, a branch, an HTTP request, a piece of code, a pause for input… |
| **Edge, port** | A connection from one node's output to the next. Branching nodes have named ports (one per case or category, plus `default` or `error`). |
| **Variable** | A named value shared by nodes: system values such as `sys.query`, conversation variables, environment variables (which can hold secrets), and node outputs. |
| **Draft, version** | You edit a draft; publishing creates an immutable numbered version. Production always runs a published version. |
| **Run** | One execution of an agent, with its events and trace. |
| **Session** | A conversation with a conversational agent: its message history and conversation variables across runs. |
| **Checkpoint** | A saved snapshot of a run's state at a step boundary, so the run can resume after a pause or a crash. |
| **Human-in-the-loop** | A run that pauses to ask a person for input or approval and resumes when they answer. |
| **Workflow host** | The engine that executes runs. The built-in host needs only PostgreSQL; Prism Flowline can be selected instead (WP-6.18). |

## Building an agent

*Designed — WP-6.3, WP-6.15, WP-6.16 (R3).*

1. **Create** from blank or from a **template** (FR-AGT-002). At least 12 templates ship: knowledge Q&A, customer support with routing, research with web search, SQL assistant, document summariser, report generator, multi-agent supervisor, translation, form-filling with await-response, webhook-triggered classifier, iteration over files, reflection loop.
2. **Edit on the canvas** (FR-AGT-001): add, connect, configure, group, duplicate and delete nodes; pan, zoom, auto-layout, undo and redo, copy and paste, keyboard shortcuts, a minimap. A 100-node graph stays interactive.
3. **Use variables** (FR-AGT-003): a variable picker inserts references such as `{{sys.query}}` or `{{kb.formalized_content}}`. Prompts and messages accept a sandboxed, Liquid-compatible template language (filters and conditionals, no code execution).
4. **Check** the draft (auto-saved). A **checklist** lists every problem with its node: exactly one Begin, every node reachable, no dangling ports, references that resolve with matching types, cycles only inside Loop bodies, and every referenced model, dataset, tool and credential present and accessible (FR-AGT-004).
5. **Test** it (below), then **publish** with notes. Versions can be listed, viewed, renamed, restored into the draft and deleted (not the published one).

Example, from journey J3: pick *Customer support*; edit the Begin greeting; point the Retrieval node at the product-manual dataset; add a Categorize node routing *product question*, *order status* and *other*; for *order status* add an HTTP request node calling the order API with a stored credential and an Agent node that phrases the result; test; debug the failing branch alone; publish version 1; embed it in the help centre and connect a Teams channel. A week later, edits to the draft do not touch production until version 2 is published.

Agents can be **exported and imported** as versioned JSON; import maps or reports missing models, datasets, tools and credentials, and an export never contains a secret (FR-AGT-005). Agents have tags and categories for filtering (FR-AGT-006, P2) and a [sharing scope](workspaces-and-accounts.md#key-ideas); a shared agent uses its owner's model configuration, so members can run it without configuring providers (FR-AGT-007).

## Node catalogue

| Node | What it does | Release |
|---|---|---|
| **Begin** | Entry point. Mode *Conversational*, *Task* or *Webhook*; opening greeting; input form fields (single-line text, paragraph, dropdown, number, boolean, file upload, JSON object), each with key, label and optional flag (FR-AGT-010) | R3 |
| **Agent** | A model that reasons and calls tools: model and parameters, system and user prompts, tools, MCP tools, sub-agents, message window size, maximum reflection rounds, retries and delay on error, tool timeout, citations on or off, structured output by JSON Schema. Outputs `content` and `structured` (FR-AGT-011) | R3 |
| **Retrieval** | Searches datasets or memories with every retrieval setting; outputs formatted context and structured results. Also usable as an Agent tool (FR-AGT-012) | R3 |
| **Message** | Emits streamed text from static text and variables; can attach generated files; optional *save to memory* (FR-AGT-013) | R3 |
| **Await response** | Pauses and asks the user for free text or a form; resumes when answered (FR-AGT-014) | R3 |
| **Switch** | Rule-based branching: ordered cases of conditions with AND/OR; operators equals, not equal, greater than (or equal), less than (or equal), contains, not contains, starts with, ends with, is empty, not empty; a default branch (FR-AGT-015) | R3 |
| **Categorize** | A model classifies into named categories with descriptions and examples; one branch per category; a default category. With a decision model, categories are scored (at most 16 per request, 30 s limit) (FR-AGT-016) | R3 |
| **Iteration** | Runs an inner workflow for each item of an array, with a maximum concurrency (0 or 1 = sequential); collects outputs in input order (FR-AGT-017) | R3 |
| **Loop** | Repeats an inner workflow with loop variables, a termination condition and a maximum count (default 10, range 1–100) (FR-AGT-018) | R3 |
| **Parallel** | Runs branches concurrently and joins when all complete (FR-AGT-019, P2) | R3–R4 |
| **Code** | Runs Python or JavaScript in the [sandbox](tools-mcp-and-sandbox.md#code-sandbox) with declared inputs and outputs (FR-AGT-020) | R3 |
| **HTTP request** | Method, URL, headers, query and body with variables; timeout; retries; response parsing; protected against server-side request forgery (FR-AGT-021) | R3 |
| **Text processing** | Split by delimiters; merge by template (FR-AGT-023) | R3 |
| **Variable assigner** | Set, append, add, subtract or clear conversation or loop variables (FR-AGT-026) | R3 |
| **Variable aggregator** | Merges the outputs of alternative branches into one variable (FR-AGT-027) | R3 |
| **Tool** | Any registered [tool](tools-mcp-and-sandbox.md) as a step (FR-AGT-030) | R3 |
| **Execute SQL** | Read-only SQL against a configured external database (PostgreSQL, MySQL, SQL Server, others by plugin), with row and time limits and a connection test (FR-AGT-022) | R4 |
| **Data operations** | Select, filter, rename, append and remove keys on objects and arrays (FR-AGT-024) | R4 |
| **List operations** | Filter, sort, take first or last N, deduplicate (FR-AGT-025) | R4 |
| **Document generator** | PDF, DOCX, XLSX, HTML, Markdown or TXT from content and a template, as a downloadable attachment (FR-AGT-028) | R4 |
| **Memory read / write** | Search a memory; save messages to a memory (FR-AGT-029); see [Memory](memory.md) | R4 |

**Multi-agent** (FR-AGT-055, R4): an Agent node can call sub-agents as tools, hand off control, or run agents in sequence or concurrently; a supervisor delegating to two workers is one of the patterns. Sub-agents nest at most 3 deep.

**Error handling per node** (FR-AGT-047): a retry count and delay, then *fail the run*, *continue with a default output*, or *go to the error branch*.

**Long conversations** (FR-AGT-056): history is compacted automatically within the model's context window — tool results reduced, the oldest turns summarised, a sliding window, then truncation, starting at 80 % of the window. A message window size keeps only the last *N* turns instead.

## Testing and debugging

*Designed — WP-6.4, WP-6.16 (R3).*

- **Test run** from the editor (FR-AGT-040): the executing node is highlighted live, and each node shows its inputs, outputs, duration, token usage and errors. Test runs use the draft.
- **Debug a single node** with inputs you supply, in isolation (FR-AGT-041).
- **Run history** per agent (FR-AGT-050): status, duration, usage, inputs, outputs and the full node trace; a past run can be replayed in the trace viewer. Retention is configurable.

## Runs

*Designed — WP-6.2, WP-6.4 (R3).*

```mermaid
stateDiagram-v2
    [*] --> Queued: started in the background
    [*] --> Running: started interactively
    Queued --> Running
    Running --> Suspended: waiting for input or approval
    Suspended --> Running: answered
    Running --> Succeeded
    Running --> Failed: node failure or limit
    Running --> Cancelled
    Running --> Running: host lost, resumed from checkpoint
    Suspended --> Cancelled
    Suspended --> Expired: optional time limit
```

- **Durable** (FR-AGT-043): state is checkpointed at step boundaries. If the worker dies mid-run, another resumes from the last checkpoint without repeating finished nodes. Tools with side effects receive an idempotency key, or the run asks for confirmation rather than repeat them.
- **Human-in-the-loop** (FR-AGT-044): Await response and tool approvals suspend the run indefinitely at no compute cost — nothing holds it in memory — and it resumes on the reply, even 24 hours and a restart later.
- **Tool approval** (FR-AGT-045, P2): a tool marked as requiring approval pauses the run with the proposed call; the user approves or rejects, and a rejection is reported to the model, which continues.
- **Cancel** (FR-AGT-046): stops model and tool calls within 2 seconds and marks the run *Cancelled*, keeping its events and partial outputs.
- **Sessions** (FR-AGT-049): conversational agents keep history and conversation variables; sessions can be listed, viewed, renamed and deleted.
- **Files** (FR-AGT-054): files uploaded to a run are available as `sys.files`, parsed on demand, deleted with the session, and never added to a dataset.

### Limits

| Limit | Default |
|---|---|
| Steps per run | 500 |
| Wall time per execution segment | 30 minutes |
| Model tokens per run | Unlimited unless set |
| Sub-agent depth | 3 |
| Checkpoint size | 4 MiB (compressed) |
| Concurrent runs per workspace | Quota (see [Administration](administration.md)) |

Exceeding a limit fails the run with a specific error; an infinite loop stops at the step limit (FR-AGT-048).

## Publishing and triggers

*Designed — WP-6.11 (R3); scheduled trigger WP-8.10 (R4).*

| Way in | Behaviour as designed |
|---|---|
| **Chat** in the web client | Conversational agents, with sessions |
| **Public page and widget** (FR-AGT-053) | With an input form for the Begin fields, protected by an [embed token](workspaces-and-accounts.md#embed-tokens) for that agent |
| **Webhook** (FR-AGT-051) | A per-agent URL `/api/v1/hooks/agents/{agentId}/{path}`, see below |
| **Schedule** (FR-AGT-052, R4) | A Task-mode agent on a cron schedule with a time zone; starts within 60 seconds of the scheduled time |
| **OpenAI-compatible API** | `model: "agent/{id}"` (WP-6.12); see [APIs, SDKs and the CLI](apis-sdks-and-cli.md#openai-compatible-api) |
| **Chat channels** | Teams, Slack, Discord and others (R4); see [Data sources and channels](data-sources-and-channels.md#chat-channels) |

### Webhooks

| Aspect | Options |
|---|---|
| Methods | Any subset of GET, POST, PUT, PATCH, DELETE, HEAD |
| Security | None; a static token in a named header; basic; HMAC-SHA256 signature over the body with a timestamp tolerance (replays inside the window are rejected); JWT with configured issuer and audience. Plus an optional IP allow-list, with the client address taken only through configured trusted proxies |
| Request | `application/json`, validated against the Begin node's schema (query, headers and body fields). Multipart is rejected with `501`. Body up to 1 MiB by default |
| Response mode | **Accepted**: `202` with the run id, the run continues in the background. **Final**: waits up to a limit (default 60 s) and returns the outputs, or `202` with the run id on timeout |
| Credentials | Rotated and revoked from the agent's **Triggers** page |
| Logging | Every call recorded with time, source, outcome, run id and latency; a request failing signature validation gets `401` and a log entry |

Webhook calls are limited to 120 a minute per webhook (design 07 §6).

## Ingestion pipelines

*Designed — WP-6.13 (R3).*

A **custom pipeline** is a canvas of kind `pipeline` that replaces a built-in template for a dataset. Its graph must be **Begin → Parser → Chunker → Transformer? → Compiler? → Indexer**: exactly one Parser, one Chunker and one Indexer, and at most one Transformer and one Compiler (FR-ING-020). An invalid graph is refused at save with a checklist.

- Built-in pipelines ship read-only, one per [template](parsing-and-chunking.md#choosing-a-template) (FR-ING-021).
- Custom pipelines are saved as drafts, validated and **published** as immutable numbered versions; only published versions can be selected by datasets, which stay pinned to their version until changed (FR-ING-030, FR-DS-006).
- A **test run** executes a draft or version on a sample file and shows each stage's output (parsed blocks, chunks, enrichments) without writing to any dataset (FR-ING-031).
- Pipelines export and import as versioned JSON; import reports missing models or template groups (FR-ING-032). They have a sharing scope (FR-ING-033).
- The Compiler stage references a [compilation template group](enrichment-and-knowledge-compilation.md#knowledge-compilation) (R4).

## Reference

### Canvas document

Agents and pipelines are stored as versioned JSON (`schemaVersion` major.minor; older documents are upgraded on import). A trimmed example of the designed shape (design 04 §4):

```jsonc
{
  "schemaVersion": "1.0",
  "kind": "agent",
  "variables": {
    "conversation": [ { "key": "tier", "type": "string", "default": "standard" } ],
    "environment":  [ { "key": "ORDER_API_KEY", "secret": true } ]
  },
  "nodes": [
    { "id": "begin",  "type": "begin",     "config": { "mode": "conversational", "greeting": "Hi! How can I help?", "inputs": [] } },
    { "id": "kb",     "type": "retrieval", "config": { "query": "{{sys.query}}", "source": "datasets", "datasets": ["…"], "topN": 8 } },
    { "id": "answer", "type": "agent",     "config": { "model": null, "system": "You are a support assistant.",
        "user": "Question: {{sys.query}}\nReference: {{kb.formalized_content}}", "tools": [], "citations": true } },
    { "id": "reply",  "type": "message",   "config": { "content": "{{answer.content}}" } }
  ],
  "edges": [
    { "from": "begin", "to": "kb" }, { "from": "kb", "to": "answer" }, { "from": "answer", "to": "reply" }
  ]
}
```

| Element | Rule |
|---|---|
| Node `id` | Unique, stable across edits |
| Node `type` | From the node catalogue (`/catalog/nodes`); an unknown type fails validation naming the missing plugin |
| Node `config` | Validated against the node's JSON Schema |
| Edge `port` | A named output port; absent means the default |
| Containers | Loop, Iteration and Parallel hold a nested `{ nodes, edges }` body |
| References | `{{scope.path}}` with scopes `sys`, `conv`, `env`, `loop`, `item`, or a node id; type-checked at validation |
| Secrets | Never in the document: secret `env` entries reference a tool credential by name |

System variables: `sys.query`, `sys.user_id`, `sys.conversation_turns`, `sys.files`, `sys.history`.

### Run events

| Event | Carries |
|---|---|
| `run.started` | Run id, agent version, session id |
| `node.started`, `node.completed`, `node.failed` | Node id, type, input and output summaries, duration, usage, error |
| `content.delta`, `reasoning.delta` | Node id, text |
| `tool.started`, `tool.completed` | Tool name, argument and result summaries, duration |
| `input.requested` | Request id, prompt or form schema |
| `approval.requested` | Request id, tool name, arguments |
| `attachment` | File reference |
| `run.suspended` | Reason (input or approval), checkpoint id |
| `run.completed` | Outputs, usage, duration |
| `run.failed`, `run.cancelled` | Problem details |

Events are persisted before delivery, so a client reconnecting with `Last-Event-ID` gets only later events, and event order is deterministic for a deterministic workflow (FR-AGT-042).

### Designed API

| Route | Purpose |
|---|---|
| `/agents` (CRUD); `/agents/{id}/draft`; `POST /agents/{id}:validate`, `:publish`, `:export`; `/agents/{id}/versions…`; `POST /agents:import`; `/agents/templates` | Definitions (WP-6.3) |
| `/catalog/nodes`, `/catalog/tools` | Catalogues (WP-6.3) |
| `POST /agents/{id}/runs` (SSE); `GET /agents/{id}/runs`, `…/runs/{runId}`, `…/runs/{runId}/events` (SSE resume), `…/runs/{runId}/trace` | Runs (WP-6.4) |
| `POST …/runs/{runId}/responses`, `…/runs/{runId}/approvals`, `…/runs/{runId}:cancel` | Reply, approve, cancel (WP-6.4) |
| `POST /agents/{id}/nodes/{nodeId}:debug`; `/agents/{id}/sessions…`; `/agents/{id}/attachments` | Debug, sessions, files (WP-6.4) |
| `/api/v1/hooks/agents/{agentId}/{path}`; `/api/v1/public/agents/{id}…` | Webhooks; public (WP-6.11) |
| `/pipelines…` (CRUD, draft, validate, publish, versions, export, import); `POST /pipelines/{id}:test` (SSE); `GET /pipelines?type=builtin` | Pipelines (WP-6.13) |

API keys need the `agents:run` scope to run agents. Designed CLI: `prismrag agent list|export|import|publish|run|runs list|get|cancel`, `prismrag pipeline list|export|import|publish|test` (WP-9.4).

### Choice of workflow host

Runs of agents, ingestion pipelines and compilation all go through one port, the **workflow host** (FR-EXT-009). The built-in host keeps runs, events and checkpoints in PostgreSQL. **Prism Flowline**, another project of the same owner, can be selected by configuration (FR-EXT-010, WP-6.18, R3, after the WP-3.14 probe): its records stay in the platform's database under the same workspace isolation, and a run started in Prism-RAG is visible by its run id through Flowline's own instance interface. Runs behave identically on either host. See [AI runtime](../architecture/ai-runtime.md).

## Related

- [Tools, MCP and sandbox](tools-mcp-and-sandbox.md) · [Memory](memory.md) · [Chat assistants](chat-assistants.md) · [AI runtime](../architecture/ai-runtime.md) · [Agent tools, nodes and context providers](../extending/agent-tools-nodes-and-context-providers.md)
- Requirements: [FR-AGT](../../../product/02-functional-requirements.md#15-agents-and-workflows-fr-agt), [pipelines](../../../product/02-functional-requirements.md#52-pipelines); journey J3 in [user journeys](../../../product/04-user-journeys-and-ux.md#1-journeys); [agent webhooks](../../../product/05-api-and-integration-surface.md#7-agent-webhooks)
- Design: [canvas definition language](../../../design/04-ai-runtime-agent-framework.md#4-canvas-definition-language), [running, suspending and resuming](../../../design/04-ai-runtime-agent-framework.md#6-running-suspending-and-resuming), [run events](../../../design/04-ai-runtime-agent-framework.md#7-run-events)
- Work packages: [Phase 6](../../../implementation/07-phase-6-agents-and-workflows.md); WP-8.10 in [Phase 8](../../../implementation/09-phase-8-reach.md)
