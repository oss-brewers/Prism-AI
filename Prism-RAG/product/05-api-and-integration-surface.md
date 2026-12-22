# 05 — API and Integration Surface

This document defines the product-level contract developers and integrators see. Wire-level detail (schemas, status codes per operation) lives in the generated OpenAPI description, which is the single source of truth once implemented; design rules for it are in `design/07-api-security-operations.md`.

## 1. Surfaces

| Surface | Base | Purpose | Auth |
|---|---|---|---|
| Management and inference REST API | `/api/v1` | Everything the product does | Session cookie (UI), API key, OAuth access token |
| OpenAI-compatible API | `/openai/v1` | Drop-in chat, models and embeddings for existing OpenAI client libraries | API key |
| Public embed API | `/api/v1/public` | Shared assistants, agents and search apps | Embed token |
| Agent webhooks | `/api/v1/hooks/agents/{agentId}/{path}` | External systems trigger agents | Per-webhook security |
| Channel webhooks | `/api/v1/hooks/channels/{channelId}` | Messaging platforms deliver events | Platform signature |
| MCP server | `/mcp` | Retrieval tools for MCP clients | API key |
| External retrieval API | `/api/v1/external/retrieval` | Knowledge retrieval for third-party LLM application platforms | API key |
| Health | `/health/live`, `/health/ready` | Orchestrators | None |
| OpenAPI | `/openapi/v1.json`, interactive reference at `/docs` | Developers | None (configurable) |

## 2. Resource model

Collections are plural nouns; identifiers are opaque strings. Nested paths are used only for ownership.

| Resource | Path | Operations beyond CRUD |
|---|---|---|
| Session | `/auth/*` | sign-in, sign-out, refresh, external provider callback, password reset |
| User (self) | `/me` | profile, preferences, workspaces |
| Workspace | `/workspaces` | switch, members, invitations, roles, usage |
| API key | `/api-keys` | create (returns secret once), revoke |
| Model provider | `/model-providers` (catalogue), `/provider-instances` in the workspace the request acts in | check connection (saved or unsaved), list models, enable/disable model, add/remove manual model, balance |
| Default models | `/default-models` in the workspace the request acts in; `/models?capability=` for the models a feature may choose | get, set and reset per capability; the playground: `POST /models/chat` (a test prompt, its answer streamed as chat events), `POST /models/embed` and `POST /models/rerank` |
| Model group | `/model-groups` | add/remove member (`POST …/members`, `DELETE …/members/{model}`); a group is named `name@workspace@group` wherever a model is |
| Dataset | `/datasets` | stats, apply configuration to documents, embedding compatibility check, re-embed |
| Document | `/datasets/{id}/documents` | upload (multipart or resumable), from URL, parse, cancel, retry, enable/disable, download, preview, thumbnail, parsed view |
| Chunk | `/datasets/{id}/documents/{docId}/chunks` | enable/disable (bulk), image |
| Metadata | `/datasets/{id}/metadata` | field summary, bulk update, configuration |
| Tag | `/datasets/{id}/tags` | rename, merge |
| Ingestion run | `/datasets/{id}/ingestion-runs`, `/ingestion-runs` | stages, messages, cancel |
| File | `/files` | folders, move, link to datasets, versions |
| Pipeline | `/pipelines` | validate, publish, versions, test run, export, import |
| Compilation template group | `/compilation-template-groups` | built-in templates |
| Artifact | `/datasets/{id}/artifacts` | by kind, regenerate, navigation, structure, claims, graph |
| Retrieval | `/retrieval` (POST) | test with parameters, regex search |
| Evaluation set | `/datasets/{id}/evaluation-sets` | run, results |
| Chat assistant | `/assistants` | duplicate, publish, embed tokens |
| Conversation | `/assistants/{id}/conversations` | messages, regenerate, feedback |
| Completion | `/assistants/{id}/completions` (POST, stream) | cancel |
| Search app | `/search-apps` | search, summary, related, mind map |
| Agent | `/agents` | validate, publish, versions, export, import, templates, tags |
| Agent run | `/agents/{id}/runs` | start (stream), events, respond to input request, approve tool call, cancel, trace |
| Agent session | `/agents/{id}/sessions` | messages, variables |
| Agent trigger | `/agents/{id}/webhook`, `/agents/{id}/schedules` | rotate credential, logs |
| Node catalogue | `/catalog/nodes`, `/catalog/tools` | — |
| MCP server registration | `/mcp-servers` | test, list tools, import, export |
| Tool credential | `/tool-credentials` | — |
| Memory | `/memories` | items, messages, search, forget |
| Data source | `/data-sources` | test, authorise (OAuth), links, sync now, resume, rebuild, logs |
| Channel | `/channels` | enable/disable, runtime status |
| Speech | `/speech/transcriptions`, `/speech/synthesis` | — |
| Webhook subscription | `/webhook-subscriptions` | deliveries, redeliver |
| Operation | `/operations/{id}` | status of long-running work |
| Workspace data | `/workspaces/{id}/usage`, `/quotas`, `/retention`, `/exports` | usage report and CSV export, quota use, retention periods, workspace export and its time-limited download |
| Admin | `/admin/*` | users, workspaces, status, settings, plugins, sandbox, quotas, audit, deletion check, dead-lettered jobs, rotation of the secret store's keys |

## 3. Conventions

| Topic | Rule |
|---|---|
| Versioning | Major version in the path. Additive changes do not raise the version. Deprecated members are marked in the description and signalled with a `Deprecation` response header, with a `Sunset` header no earlier than 12 months later (NFR-COMP-001) and a `Link` to the successor. |
| Workspace scope | The active workspace is taken from the credential (API keys belong to one workspace) or from an explicit `X-Workspace-Id` header for session and OAuth callers; without the header, a signed-in user acts in their personal workspace. |
| Errors | `application/problem+json` with `type`, `title`, `status`, `detail`, `instance`, plus `code` (stable string), `errors` (field → messages) and `traceId`. |
| Pagination | `?limit=` (default 30, maximum 200) and `?cursor=`; responses carry `nextCursor`. Total counts are returned only when requested with `?includeTotal=true`. |
| Filtering and sorting | `?filter[field]=`, `?sort=field,-other`. |
| Concurrency | `ETag` on single resources; `If-Match` required on updates of configuration resources. |
| Idempotency | `Idempotency-Key` header on POST; results retained 24 hours. |
| Rate limits | `429` with `Retry-After`; current limits in `RateLimit-*` headers. |
| Long-running work | `202 Accepted` with `Location: /operations/{id}`. |
| Time and identifiers | Timestamps are RFC 3339 UTC. Identifiers are time-ordered and opaque. |
| Uploads | Multipart for small files; resumable chunked upload for large files. |

## 4. Streaming event contract

Streaming responses are `text/event-stream`. Each event has an `id` (monotonic within the stream), an `event` name and a JSON `data` payload carrying `schemaVersion`. A client that reconnects with `Last-Event-ID` receives only later events while the run is retained.

### 4.1 Chat completion events

| Event | Payload highlights |
|---|---|
| `message.started` | conversation id, message id, mode (naive/agentic), effort |
| `retrieval.completed` | query used, counts, per-document aggregates |
| `progress` | human-readable step (agentic mode) |
| `reasoning.delta` | text |
| `content.delta` | text |
| `citations` | sentence spans → sources (chunk id, document id, name, page, positions, score, source URL) |
| `usage` | input, output, cached and reasoning tokens |
| `message.completed` | finish reason, full message, references |
| `error` | problem details |

### 4.2 Agent run events

| Event | Payload highlights |
|---|---|
| `run.started` | run id, agent version, session id |
| `node.started` / `node.completed` / `node.failed` | node id, type, inputs summary, outputs summary, duration, usage, error |
| `content.delta` / `reasoning.delta` | node id, text |
| `tool.started` / `tool.completed` | tool name, arguments summary, result summary, duration |
| `input.requested` | request id, prompt or form schema |
| `approval.requested` | request id, tool name, arguments |
| `attachment` | file reference |
| `run.suspended` | reason (awaiting input or approval), checkpoint id |
| `run.completed` | outputs, usage, duration |
| `run.failed` / `run.cancelled` | problem details |

## 5. OpenAI-compatible API

| Endpoint | Behaviour |
|---|---|
| `GET /openai/v1/models` | Lists configured chat and embedding models (`model@instance@provider`), plus `assistant/{id}` and `agent/{id}` entries the key can use. A key without `agents:run` sees no agents. |
| `POST /openai/v1/chat/completions` | `model` selects a raw model (`model@instance@provider`), an assistant (`assistant/{id}`) or a published agent (`agent/{id}`). Supports `stream`, `messages`, `temperature`, `top_p`, `max_tokens`, `presence_penalty`, `frequency_penalty`, `seed`, `stop`, `tools`, `tool_choice` and `parallel_tool_calls` (raw models only), `response_format`. An agent takes the last user message as its query and needs the scope `agents:run` as well as `chat:use`. |
| `POST /openai/v1/embeddings` | Embeds one text or an array of texts with a configured embedding model, as floats or with `encoding_format: "base64"`. Scope `chat:use`. |
| `POST /openai/v1/responses` | A Responses-style endpoint for published agents (FR-API-011), when the deployment enables it: `model` is `agent/{id}`, `input` the question or input items whose last is the user's message; the response's `output` holds `reasoning`, `function_call`, `function_call_output` and `message` items, or with `stream` the Responses event stream. Scopes `chat:use` and `agents:run`; `conversation_id` and `run_id` as for chat completions. |

**Extensions** (request, under `extra_body` in OpenAI clients):

| Field | Meaning |
|---|---|
| `conversation_id` | Continue a stored conversation instead of sending history. |
| `reference` | `true` to return citations. |
| `reference_metadata` | `{ include: true, fields: [...] }` to attach document metadata to citations. |
| `metadata_condition` | `{ logic: "and" | "or", conditions: [{ key, operator, value }] }`. |
| `mode`, `effort` | `naive` or `agentic`; effort level. |
| `variables` | Values for the assistant's prompt variables. |

**Extensions** (response): `reference` on the final message or final stream chunk, with the citation structure of section 4.1. From an agent, `conversation_id` (the session, which a later request continues) and `run_id`; and, when the run waits for a person, `pending_request` (`run_id`, `request_id`, `kind` `input` or `approval`, `node_id`, `data`), with a final message that says what it waits for and `finish_reason: "stop"`. The run's own routes answer the request. Unknown request extension fields are rejected with a list of valid ones.

**Protocol adapters** (FR-API-021, optional, enabled by the deployment): every published agent is an Agent-to-Agent agent at `/api/v1/agents/{id}/a2a`, its card at `…/a2a/.well-known/agent-card.json`, each message a task; an AG-UI endpoint at `/api/v1/agents/{id}/ag-ui`; and `POST /api/v1/agents/declarative:import` and `:export` convert between a canvas and the Agent Framework's declarative workflow format, reporting what they leave out. All need the scope `agents:run`.

## 6. MCP server tools

| Tool | Input | Output |
|---|---|---|
| `list_datasets` | optional name filter, paging | datasets visible to the caller |
| `list_documents` | dataset id, optional filter, paging | documents with status |
| `retrieve` | question, dataset ids, optional document ids, top-n, similarity threshold, keyword weight, rerank model, metadata condition, cross-language list | ranked chunks with scores and source references |
| `read_chunks` | document id, chunk ids or range, neighbour count | chunk texts in reading order |
| `search_metadata` | dataset ids, conditions | matching document ids |

Tools act with the caller's identity and permissions and never expose another workspace's data.

## 7. Agent webhooks

| Aspect | Options |
|---|---|
| Methods | Any subset of GET, POST, PUT, PATCH, DELETE, HEAD chosen per agent |
| Security | None; static token in a named header; basic; HMAC-SHA256 signature over the body with timestamp tolerance; JWT with configured issuer and audience. Optional IP allow-list (client address resolved only through configured trusted proxies). |
| Request | `application/json` validated against the Begin node's schema (query, headers and body fields). Multipart is rejected with 501. Maximum body size configurable (default 1 MiB). |
| Response mode | **Accepted**: 202 with run id, run continues in the background. **Final**: waits up to a configurable limit (default 60 s) and returns the workflow's outputs; on timeout returns 202 with the run id. |
| Logging | Every call recorded: time, source, outcome, run id, latency; retained per policy. |

## 8. Outbound webhooks

Subscriptions choose event types and a target URL. Deliveries are JSON with an id, type, timestamp, workspace id and data; signed with HMAC-SHA256 in a header; retried with exponential backoff for 24 hours; viewable and re-deliverable.

Event types: `document.ingested`, `document.failed`, `dataset.deleted`, `sync.completed`, `sync.failed`, `compilation.completed`, `run.completed`, `run.failed`, `run.suspended`, `message.feedback`. `compilation.completed` is not delivered yet: the Compilation module publishes no event when a compilation completes (WP-8.9).

## 9. Command-line client

`prismrag <area> <verb> [options]`, with `--output table|json` on every command, `--profile` (stored connection), and non-interactive authentication by API key. The workspace a command acts in is the profile's, chosen with `workspace use`. Shell completion for bash, zsh, fish and PowerShell comes from `prismrag completion <shell>`. The CLI ships as a .NET tool (`PrismRag.Cli`) and as a self-contained binary per platform.

| Area | Verbs |
|---|---|
| `auth` | `login`, `logout`, `status` |
| `workspace` | `list`, `use`, `members list|invite|remove` |
| `provider` | `catalog`, `instance list|add|check|remove`, `models list|enable|disable|add|remove`, `default get|set|reset` |
| `source` | `list`, `add`, `test`, `remove`, `link add|sync|logs` |
| `dataset` | `list`, `create`, `get`, `update`, `delete`, `stats`, `reembed` |
| `document` | `list`, `upload`, `parse`, `cancel`, `status`, `delete`, `download` |
| `chunk` | `list`, `get`, `update`, `delete` |
| `retrieve` | query with all retrieval options |
| `assistant` | `list`, `get`, `create`, `ask` (streams), `delete` |
| `agent` | `list`, `get`, `create`, `delete`, `export`, `import`, `publish`, `run` (streams), `runs list|get|cancel` |
| `pipeline` | `list`, `get`, `delete`, `export`, `import`, `publish`, `test` |
| `key` | `list`, `create`, `revoke` |
| `admin` | `status`, `users list|create|activate|deactivate|grant-admin|revoke-admin|delete`, `workspaces list|delete`, `settings list|get|set|reset`, `plugins list`, `jobs list|redrive|discard`, `secrets rotate`, `diagnostics`, `models install|list|verify`, `search migrate|verify|rebuild`, `storage migrate`, `config explain`, `compose init`, `migrate`, `bootstrap` |
| `model` | `chat`, `embed`, `rerank`, `transcribe`, `speak` (playground from the terminal) |
| `completion` | `bash`, `zsh`, `fish`, `pwsh` |

## 10. Client libraries

| Library | Source | Notes |
|---|---|---|
| .NET (`PrismAI.RAG.Client`) | Generated from OpenAPI, with hand-written helpers: a resumable upload in parts, a wait for ingestion, and assistant answers and agent runs streamed as `IAsyncEnumerable` of typed events | Targets .NET 10; published to NuGet per release |
| TypeScript (`@prismrag/client`) | Types generated from OpenAPI, with a typed fetch client, a streaming helper returning an async iterator of typed events, and the same helpers as the .NET client | Runs in browsers and Node.js 22 or later; the web client is built on it; published to npm per release with its provenance |
| Python (`prismrag-client`) | Generated from OpenAPI in the release pipeline, with a hand-written reader of event streams | Python 3.9 or later; published to PyPI per release |

Each library has a quick-start sample of at most 30 lines that uploads a document and asks a question (`docs/samples`).

## 11. Plugin SDK (developer contract)

Packages: `PrismAI.RAG.Abstractions` (contracts), `PrismAI.RAG.Plugins.Sdk` (base classes, registration helpers), `PrismAI.RAG.Conformance` (test kit), and a `dotnet new prismrag-plugin` template. The contract catalogue is specified in `design/03-plugin-architecture.md`.
