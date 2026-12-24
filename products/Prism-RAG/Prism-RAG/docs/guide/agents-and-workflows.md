# Agents and workflows

**Level:** Beginner → Advanced · **Status:** Partly available — the canvas, nodes, runs, checkpoints, human-in-the-loop, publishing, webhooks, templates and custom ingestion pipelines are built (Phase 6, WP-6.1 to WP-6.17, in review, release R3); Prism Workflow as the workflow host waits for WP-6.18; Execute SQL, data and list operations, document generator, scheduled triggers and multi-agent presets arrive with WP-8.10 (R4); the memory nodes are built (WP-7.8, in review, R4).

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
| **Workflow host** | The engine that executes runs. The built-in host needs only PostgreSQL; Prism Workflow can be selected instead (WP-6.18). |

## Building an agent

*Available — WP-6.3, WP-6.15, WP-6.16, WP-6.17 (in review).*

1. **Create** from blank or from a **template** (FR-AGT-002). At least 12 templates ship: knowledge Q&A, customer support with routing, research with web search, SQL assistant, document summariser, report generator, multi-agent supervisor, translation, form-filling with await-response, webhook-triggered classifier, iteration over files, reflection loop.
2. **Edit on the canvas** (FR-AGT-001): add, connect, configure, group, duplicate and delete nodes; pan, zoom, auto-layout, undo and redo, copy and paste, keyboard shortcuts, a minimap. A 100-node graph stays interactive.
3. **Use variables** (FR-AGT-003): a variable picker inserts references such as `{{sys.query}}` or `{{kb.formalized_content}}`. Prompts and messages accept a sandboxed, Liquid-compatible template language (filters and conditionals, no code execution).
4. **Check** the draft (auto-saved). A **checklist** lists every problem with its node: exactly one Begin, every node reachable, no dangling ports, references that resolve with matching types, cycles only inside Loop bodies, and every referenced model, dataset, tool and credential present and accessible (FR-AGT-004).
5. **Test** it (below), then **publish** with notes. Versions can be listed, viewed, renamed, restored into the draft and deleted (not the published one).

Example, from journey J3: pick *Customer support*; edit the Begin greeting; point the Retrieval node at the product-manual dataset; add a Categorize node routing *product question*, *order status* and *other*; for *order status* add an HTTP request node calling the order API with a stored credential and an Agent node that phrases the result; test; debug the failing branch alone; publish version 1; embed it in the help centre and connect a Teams channel. A week later, edits to the draft do not touch production until version 2 is published.

### On the canvas

Open an agent from **Agents**, or make one from the **template gallery** (Agents → Start from a template). The editor has three columns: the **palette** of node types, the **canvas**, and the panels **Configure**, **Checklist**, **Versions**, **Run** and **Trace**.

| To | Do |
|---|---|
| Add a node | Choose it in the palette. With *Connect a new node from the selected one* ticked, it is connected after the node in focus. Or drag a connection from an output port onto empty canvas: the menu offers only the types that may follow that port |
| Connect | Drag from an output port (on the right of a card) to a node's input (on the left). A connection that would close a cycle, enter Begin, join two containers' bodies or mix kinds of value is refused, and the status line says why |
| Configure | Double-click a node, or press **Enter** on it. Text fields take references: type `{{` or `/` for the variable picker, which offers only what the node may read |
| Arrange | **Arrange** lays the graph out from left to right; **Zoom to fit** shows it whole |

| Keys (on the canvas) | Action |
|---|---|
| Arrow keys | Move the focus to the nearest node in that direction |
| Alt + arrow (with Shift, four times as far) | Move the node in focus |
| C, arrows, Enter | Connect from the node in focus to the node chosen; Escape cancels |
| Enter | Configure the node in focus |
| Delete | Delete the selection, with its edges |
| Ctrl + D, Ctrl + C, Ctrl + V | Duplicate, copy, paste (references among the copies follow their new ids) |
| Ctrl + Z, Ctrl + Shift + Z | Undo, redo |

The draft is **saved as you work**, with the draft's version tag: if someone else saved it meanwhile, the editor asks whether to reload theirs or overwrite it with yours. Publishing a version or opening the agent to the public does not count as someone else's change. Every node type, with its ports, outputs and settings, is listed in the [node reference](../reference/nodes.md), which is generated from the catalogue.

Agents can be **exported and imported** as versioned JSON; import maps or reports missing models, datasets, tools and credentials, and an export never contains a secret (FR-AGT-005). Agents have tags and categories for filtering (FR-AGT-006, P2) and a [sharing scope](workspaces-and-accounts.md#key-ideas); a shared agent uses its owner's model configuration, so members can run it without configuring providers (FR-AGT-007).

## Node catalogue

The exact ports, outputs and settings of each type are in the [node reference](../reference/nodes.md).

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
| **Execute SQL** | The **Tool** node with the tool `execute_sql` (plugin `tools.sql`): one read-only query against the PostgreSQL or MySQL database of a `database` credential, with a row cap and a timeout; answers with the rows as JSON and as a Markdown table. A credential's connection is tested with `POST /api/v1/tool-credentials/{id}:test`. SQL Server is not shipped: its driver's native network library is not under a permissive licence (FR-AGT-022) | R4 (built, WP-8.10) |
| **Data operations** (`data-operations`) | On an object or an array of objects: select, remove, rename, append (a field set from a template), filter by a condition (FR-AGT-024) | R4 (built, WP-8.10) |
| **List operations** (`list-operations`) | Filter, sort by a field, take the first or last N, deduplicate by a field (FR-AGT-025) | R4 (built, WP-8.10) |
| **Document generator** (`document-generator`) | PDF, DOCX, XLSX, HTML, Markdown or TXT from Markdown content written with variables, rows becoming a table in DOCX and a sheet in XLSX, and the PDF the text on plain A4 pages; in a run the file is the run's attachment, downloadable like any other (FR-AGT-028) | R4 (built, WP-8.10) |
| **Memory read / write** | Search memories; save a message to memories (FR-AGT-029); see [Memory](memory.md) | R4 (built, WP-7.8) |

**Multi-agent** (FR-AGT-055): an Agent node calls sub-agents as tools, which is the supervisor arrangement (WP-6.6). The **Multi-agent** node (`multi-agent`, WP-8.10) arranges published agents three more ways, each agent a child run of this one: *sequential*, each agent given the question and the answer before it, answering with the last; *concurrent*, every agent asked at once, answering with all their answers; and *hand-off*, a model choosing the one agent best suited by the agents' names and descriptions, which gets the question with the conversation so far. Sub-agents nest at most 3 deep.

**Error handling per node** (FR-AGT-047): a retry count and delay, then *fail the run*, *continue with a default output*, or *go to the error branch*.

**Long conversations** (FR-AGT-056): history is compacted automatically within the model's context window — tool results reduced, the oldest turns summarised, a sliding window, then truncation, starting at 80 % of the window. A message window size keeps only the last *N* turns instead.

## Testing and debugging

*Available — WP-6.4, WP-6.16 (in review).*

- **Test run** from the editor (FR-AGT-040): the executing node is highlighted live, and each node shows its inputs, outputs, duration, token usage and errors. Test runs use the draft.
- **Debug a single node** with inputs you supply, in isolation (FR-AGT-041).
- **Run history** per agent (FR-AGT-050): status, duration, usage, inputs, outputs and the full node trace; a past run can be replayed in the trace viewer. Retention is configurable.

In the editor, the **Run** panel runs the draft: type a message, or fill in Begin's form, and the answer streams in while each card shows *Running*, *Done*, *Failed* or *Waiting* with its duration and tokens. When the run asks a question it shows the question, as text or a form; when a tool needs approval it shows the call, to approve or reject. **Stop** cancels the run. The **Trace** panel lists the nodes in the order they ran, with their inputs, outputs, tool calls and errors; select a node and choose *Debug … alone* to run it with values you give as JSON. **Runs** (from the editor's toolbar or the agent list) lists past runs and opens each one's trace.

## Runs

*Available — WP-6.2, WP-6.4 (in review).*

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

Exceeding a limit fails the run with a specific error; an infinite loop stops at the step limit (FR-AGT-048). A step is a node the run starts: a node reached by several paths, or run again by a loop, counts once for each start, and the count holds when a run is resumed.

## Publishing and triggers

*Available — WP-6.11, WP-6.12, WP-6.16, the scheduled trigger WP-8.10 and the chat channels WP-8.6 and WP-8.7 (in review).*

| Way in | Behaviour as designed |
|---|---|
| **Chat** in the web client | Conversational agents, with sessions |
| **Public page and widget** (FR-AGT-053) | With an input form for the Begin fields, protected by an [embed token](workspaces-and-accounts.md#embed-tokens) for that agent |
| **Webhook** (FR-AGT-051) | A per-agent URL `/api/v1/hooks/agents/{agentId}/{path}`, see below |
| **Schedule** (FR-AGT-052) | `/api/v1/agents/{agentId}/schedules`: five cron fields read in an IANA time zone (UTC when none is given), the run's query and Begin's fields, and what a run missed while no scheduler ran becomes, `skip` (the default) or `run_once`. A host with the `scheduler` role looks every 15 seconds and starts a run of the published version within the minute, recorded under the agent's owner as a webhook's run is; a run more than 2 minutes late was missed. Times the clocks skip run when they go forward, and times they repeat run once. `PrismRag:Agents:Schedules` sets the interval and the grace |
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

To set one up, open the agent's **Triggers** page, choose the methods, the security scheme and the answer mode, and create it. Copy the address and the secret at once: the secret is shown only then, and again only after **Rotate secret**, which asks first and stops the old secret working. **Show calls** lists the latest calls with their status and outcome.

To embed a published agent, choose **Embed** in the editor's toolbar: open it to the public, list the origins of the pages that will embed it, and issue a token. The snippet it gives loads the widget script with `data-agent` and the token; the token is shown once and can be revoked from the same dialog. The public page itself is `/public/agents/{agentId}?token=…`.

## Ingestion pipelines

*Available — WP-6.13, WP-6.15, WP-6.16 (in review).*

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

API keys need the `agents:run` scope to run agents. The CLI (WP-9.4, awaiting review): `prismrag agent list|get|create|delete|export|import|publish|run|runs list|get|cancel` (`run` streams the run) and `prismrag pipeline list|get|delete|export|import|publish|test`; see [APIs, SDKs and the CLI](apis-sdks-and-cli.md#the-prismrag-cli).

### Choice of workflow host

Runs of agents, ingestion pipelines and compilation all go through one port, the **workflow host** (FR-EXT-009). The built-in host keeps runs, events and checkpoints in PostgreSQL. **Prism Workflow**, another project of the same owner, can be selected by configuration (FR-EXT-010, WP-6.18, R3, after the WP-3.14 probe): its records stay in the platform's database under the same workspace isolation, and a run started in Prism-RAG is visible by its run id through Prism Workflow's own instance interface. Runs behave identically on either host. See [AI runtime](../architecture/ai-runtime.md).

## Related

- [Tools, MCP and sandbox](tools-mcp-and-sandbox.md) · [Memory](memory.md) · [Chat assistants](chat-assistants.md) · [AI runtime](../architecture/ai-runtime.md) · [Agent tools, nodes and context providers](../extending/agent-tools-nodes-and-context-providers.md)
- Requirements: [FR-AGT](../../../product/02-functional-requirements.md#15-agents-and-workflows-fr-agt), [pipelines](../../../product/02-functional-requirements.md#52-pipelines); journey J3 in [user journeys](../../../product/04-user-journeys-and-ux.md#1-journeys); [agent webhooks](../../../product/05-api-and-integration-surface.md#7-agent-webhooks)
- Design: [canvas definition language](../../../design/04-ai-runtime-agent-framework.md#4-canvas-definition-language), [running, suspending and resuming](../../../design/04-ai-runtime-agent-framework.md#6-running-suspending-and-resuming), [run events](../../../design/04-ai-runtime-agent-framework.md#7-run-events)
- Work packages: [Phase 6](../../../implementation/07-phase-6-agents-and-workflows.md); WP-8.10 in [Phase 8](../../../implementation/09-phase-8-reach.md)
