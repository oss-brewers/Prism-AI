# APIs, SDKs and the CLI

**Level:** Beginner → Advanced · **Status:** Partly available — the REST API conventions, the API description, the .NET and TypeScript client libraries and the `prismrag` CLI (`auth`, `workspace`, `key`, `admin`) are available now (WP-1.11 and WP-1.12, awaiting review). The OpenAI-compatible API arrives with WP-4.9 (release R1) and WP-6.12 (R3); embed widgets with WP-6.11 and WP-6.14 (R3); the full CLI and client helpers with WP-9.4 (R3); the MCP server, the external retrieval API and outbound webhooks are available (WP-8.8 and WP-8.9)

## In short

Everything Prism-RAG does is reachable through one web API, the same one its own web client uses. You can call it directly over HTTP, through ready-made client libraries for .NET and TypeScript, or from the terminal with the `prismrag` command-line tool. Later releases add an API that existing OpenAI client libraries can talk to unchanged, an MCP server for AI tools, and small widgets that put an assistant on any web page.

## Key ideas

| Idea | What it means |
|---|---|
| **REST API** | The main interface, under `/api/v1`. "REST" means you act on resources (workspaces, keys, later datasets and assistants) with the HTTP verbs `GET`, `POST`, `PATCH`, `PUT` and `DELETE`. |
| **OpenAPI description** | A machine-readable description of every route, its inputs and outputs. The client libraries are generated from it. It is served at `/openapi/v1.json` and committed as [`openapi/v1.json`](../../openapi/v1.json). |
| **Problem details** | The single shape every error takes (RFC 9457), with a stable `code` you can test for in your program. |
| **Credential** | How a request proves who sent it: a browser **session** cookie, an **API key**, or (for public pages, later) an **embed token**. See [Workspaces and accounts](workspaces-and-accounts.md). |
| **Workspace header** | `X-Workspace-Id` names the workspace a request acts in; API keys carry their own. |
| **Server-sent events (SSE)** | A way for the server to push a stream of events over one HTTP response, used for live progress and streamed answers. |
| **Long-running operation** | Work that outlives a request answers `202 Accepted`; you follow it at `/api/v1/operations/{id}`. |
| **OpenAI-compatible API** | A second API, under `/openai/v1`, shaped like OpenAI's, so that software written for OpenAI can use Prism-RAG assistants (designed). |
| **MCP** | The Model Context Protocol, an open standard by which AI applications discover and call tools. Prism-RAG exposes its datasets and retrieval as MCP tools at `/mcp`. |

## The surfaces

| Surface | Base | Purpose | Credential | Status |
|---|---|---|---|---|
| Management and inference REST API | `/api/v1` | Everything the product does | Session cookie, API key; OAuth access token (designed) | Available now for identity, workspaces, keys, operations and administration; each later feature adds its routes |
| API description | `/openapi/v1.json` | Developers and generators | None | Available now; the interactive reference at `/docs` is designed |
| Health | `/health/live`, `/health/ready` | Orchestrators | None | Available now (see [Administration](administration.md#health)) |
| OpenAI-compatible API | `/openai/v1` | Existing OpenAI client libraries | API key | Designed — WP-4.9 (R1), WP-6.12 (R3) |
| Public embed API | `/api/v1/public` | Shared assistants, agents and search apps | Embed token | Designed — WP-6.11, WP-6.14 (R3), WP-7.9 (R4) |
| Agent webhooks | `/api/v1/hooks/agents/{agentId}/{path}` | External systems start agents | Per webhook | Designed — WP-6.11 (R3); see [Agents and workflows](agents-and-workflows.md) |
| Channel webhooks | `/api/v1/hooks/channels/{channelId}` | Messaging platforms | Platform signature | Designed — WP-8.6 (R4); see [Data sources and channels](data-sources-and-channels.md) |
| MCP server | `/mcp` | MCP clients | API key with `datasets:read` | Available — WP-8.8 |
| External retrieval API | `/api/v1/external/retrieval` | Third-party LLM application platforms | API key with `datasets:read` | Available — WP-8.9 |

## REST API conventions

*Available now.* These rules hold for every route; the routes of later features follow them as they arrive.

### Authentication and workspace

- **Programs** send `Authorization: Bearer prismrag_<prefix>_<secret>`. A key belongs to one workspace; no other header is needed.
- **Browsers and session scripts** send the `prismrag_session` cookie, and on every state-changing request (anything but `GET` and `HEAD`) the anti-forgery token from `GET /api/v1/auth/antiforgery` in the `X-CSRF-TOKEN` header. See [Signing in from a script](workspaces-and-accounts.md#signing-in-from-a-script).
- **Workspace**: a session caller names the workspace with `X-Workspace-Id`; without it, the personal workspace is used.
- **HTTPS** is required for every credential outside a development environment.

### Errors

Every error is `application/problem+json`:

```json
{
  "type": "…",
  "title": "…",
  "status": 400,
  "detail": "…",
  "code": "validation.failed",
  "errors": { "name": ["Enter a name of 1 to 100 characters."] },
  "traceId": "…"
}
```

(Abridged: `type`, `title` and `detail` are the standard RFC 9457 members.)

- `code` is stable: test for it, not for the text. Every code is listed in the API description.
- `errors` (validation only) holds the messages by field.
- `traceId` is what an operator searches for in the logs. An unexpected failure says nothing more than `internal.error` and the trace id.

| Status | Meaning |
|---|---|
| 400 | Validation failed, or a malformed header |
| 401 | Not authenticated, or the credential is invalid, revoked or expired |
| 403 | Authenticated, but the role or the key's scope does not allow it |
| 404 | Not found, **or** you may not know it exists (Prism-RAG prefers 404 to 403 so that ids reveal nothing) |
| 409 | Conflict with the current state |
| 412 / 428 | `If-Match` stale / missing |
| 413 | Body too large |
| 422 | Understood but cannot be processed (also a reused idempotency key) |
| 429 | Rate limit; wait for `Retry-After` seconds |
| 501 | Not implemented |
| 503 / 504 | A dependency failed / timed out |

### Lists and paging

List routes take `limit` (1 to 200), `cursor` (opaque, from the previous page's `nextCursor`), `sort` (comma-separated fields, `-` for descending, such as `sort=name,-createdAt`), `filter[field]=value`, and `includeTotal=true` when you want a total count. A malformed value answers 400.

The default page size differs between the documents: the product specification and design 07 say **30**, while the code (`PageRequest.DefaultLimit`) uses **50**. Pass `limit` explicitly if it matters to you. The lists available today (workspaces, members, invitations, keys, settings) return short arrays without paging; the audit log pages with `before` and `limit` (see [Administration](administration.md#audit-log)).

### Idempotency

Send an `Idempotency-Key` header (up to 200 characters) on a `POST` to make a retry safe:

| Situation | Answer |
|---|---|
| First request with the key | Runs; the answer is kept for **24 hours** |
| Same key, same request | The kept answer, without running again |
| Same key, different request | `422`, `idempotency.key_reused` |
| Same key while the first is still running | `409`, `idempotency.in_progress` |
| The first request failed | The key is given back; retry freely |

Today `POST /api/v1/workspaces` accepts it; creation routes of later features declare it as they arrive.

### Concurrency with entity tags

Single resources carry an `ETag`. Updates of configuration resources must send it back in `If-Match`; a missing tag answers `428` (`precondition.required`), a stale one `412` (`precondition.failed`). The mechanism is built; no route available today requires it yet.

### Streaming

Streaming routes answer `text/event-stream`. Each event has an `id` (increasing within the stream), an `event` name and JSON `data` carrying `schemaVersion`. A comment heartbeat arrives every **15 seconds**. A client that reconnects with `Last-Event-ID` receives only later events. The client libraries implement reconnection. The first streaming routes arrive with ingestion progress (WP-3.13) and chat (WP-4.8); the event contracts are in [product 05 §4](../../../product/05-api-and-integration-surface.md#4-streaming-event-contract).

### Long-running operations

Work that outlives a request answers `202 Accepted` with `Location: /operations/{id}`. `GET /api/v1/operations/{operationId}` (any member of the workspace) returns:

| Field | Meaning |
|---|---|
| `id`, `kind` | The operation and what it does |
| `status` | `running`, `succeeded` or `failed` |
| `progress` | 0 to 100, with an optional `message` |
| `resource` | What it is about |
| `result` | JSON text, when it succeeded |
| `errorCode`, `errorMessage` | When it failed |
| `createdAt`, `updatedAt` | Times |

The tracker is built; the first features that start operations arrive in later phases (workspace deletion answers `202` today without an operation).

### Rate and size limits

| Route class | Limit | Partition | Setting |
|---|---|---|---|
| Authentication (`/api/v1/auth/*`) | 10 a minute | Client address | `ratelimit.authentication_per_minute` |
| Management API (everything else under `/api`) | 600 a minute | Credential | `ratelimit.management_per_minute` |
| Public embed (`/api/v1/public/*`) | 30 a minute | Embed token and address | `ratelimit.public_embed_per_minute` |
| Request body, management API | 1 MiB | — | `requests.management_body_bytes` (1 KiB to 100 MiB) |
| Request body, authentication routes | 64 KiB | — | Fixed |

A refused request gets `429` with `Retry-After`, or `413` for a body too large. Designed limits for inference (60 a minute per credential, 20 concurrent per workspace), uploads (8 concurrent per workspace) and webhooks (120 a minute) arrive with those features (design 07 §6). The `RateLimit-*` headers of product 05 §3 are not sent yet.

### Other conventions

- JSON is camelCase; enums are strings; timestamps are RFC 3339 in UTC; ids are time-ordered opaque strings.
- The major version is in the path; additive changes do not raise it. A deprecated operation stays for at least 12 months: it answers with the `Deprecation` and `Sunset` headers and a `Link` to its successor, and is marked `deprecated` in the API description (WP-9.12; [the compatibility policy](../deploy/upgrade.md)).
- Uploads (designed, WP-3.2): multipart for small files, a resumable chunked protocol for large ones.

## Client libraries

*Available now* in the repository (not yet published to NuGet or npm: publication arrives with WP-9.4, R3).

### .NET: `PrismRag.Client`

A client generated with Kiota from `openapi/v1.json`, wrapped by `PrismRagClient`, which adds authentication, the workspace header, the anti-forgery token for sessions, and retries. The `prismrag` CLI is built on it.

```csharp
using PrismRag.Client;

using var client = PrismRagClient.Create(new PrismRagClientOptions
{
    BaseAddress = new Uri("https://rag.example.com"),
    ApiKey = Environment.GetEnvironmentVariable("MY_APP_API_KEY"),
});

var me = await client.V1.Me.GetAsync();
Console.WriteLine($"{me?.DisplayName} <{me?.Email}>");
```

| Option | Default | Meaning |
|---|---|---|
| `BaseAddress` | required | The deployment |
| `ApiKey` | — | Sent as a bearer token; without it the client acts as a session through `Cookies` |
| `Cookies` | new container | Session cookies; keep it to resume the session |
| `Workspace` | personal | Sent as `X-Workspace-Id` (also settable on the client) |
| `MaxRetries` | `3` | Retries of a request refused with 429, 503 or 504, after the time the server asks for |
| `Transport`, `Timeout` | — | Custom handler; request timeout |

Errors surface as the generated `Problem` exception with the stable code; `Problems.Describe` formats one for people. `StreamEventsAsync` follows an event stream with reconnection; `PostEventsAsync` posts a request whose answer is an event stream, such as the playground's, without retrying or resuming it; `client.Http` is the underlying `HttpClient` with the same credential, for anything the generated API does not cover.

### TypeScript: `@prismrag/client`

The web client itself is built on it. It exports the generated types (`paths`, `components`, `operations`), `createPrismRagClient` (a typed fetch client) and `streamEvents`.

```ts
import { createPrismRagClient, ApiError } from '@prismrag/client';

const api = createPrismRagClient({ baseUrl: 'https://rag.example.com', apiKey: process.env.MY_APP_API_KEY });
try {
  const { data } = await api.GET('/api/v1/workspaces');
  console.log(data);
} catch (e) {
  if (e instanceof ApiError) console.error(e.code, e.traceId);
}
```

| Option | Meaning |
|---|---|
| `baseUrl` | The API's origin; the page's own origin when empty |
| `apiKey` | Sent as a bearer token; without it the session cookie is sent |
| `workspace` | A function returning the workspace id for `X-Workspace-Id` |
| `antiforgeryToken` | A function returning the session's token; fetched when first needed |
| `fetch` | A custom fetch |

Every problem document becomes an `ApiError` with `status`, `code`, `errors` and `traceId` (`network.failed` with status 0 when no answer came). `streamEvents` yields typed events, skips heartbeats and reconnects with `Last-Event-ID` (3 retries by default).

### Designed additions (WP-9.4, R3)

- .NET convenience layer: `Datasets.UploadAsync` (resumable), `Documents.WaitForIngestionAsync`, `Assistants.AskAsync` and `Agents.RunAsync` returning `IAsyncEnumerable` of typed events; NuGet package with README and samples.
- The same helpers in TypeScript, published to npm.
- A Python client generated from the description (FR-API-031, P2).
- A quick-start sample of at most 30 lines that uploads a document and asks a question (`docs/samples`, planned).

## The `prismrag` CLI

*Available now:* `auth`, `workspace`, `key` and `admin`. Run from the source tree with `dotnet run --project src/Hosts/PrismRag.Cli --`, or build it. Packaging as a .NET tool and a self-contained binary arrives with WP-9.4.

### Commands available now

| Command | What it does |
|---|---|
| `prismrag auth login --server <url> [--email <e>] [--password-stdin \| --api-key-stdin]` | Sign in with a password (a session) or an API key; keeps the credential in the profile and makes the profile current |
| `prismrag auth logout` | End the session and forget the credential; the profile keeps its server and workspace |
| `prismrag auth status` | Show the profile, server, user, workspace and credential |
| `prismrag workspace list` | Your workspaces; the current one is marked |
| `prismrag workspace use <id-or-name \| personal>` | Make later commands act in a workspace |
| `prismrag key list` | Your keys in the current workspace |
| `prismrag key create --name <n> --scope <s> [--scope <s>…] [--expires <date>]` | Create a key; its secret is shown once (needs a session, not a key) |
| `prismrag key revoke <id> [--yes]` | Revoke a key; `--yes` is required when nobody is at the terminal |
| `prismrag provider catalog`, `provider instance list|add|check|remove`, `provider models list|enable|disable|add|remove`, `provider default get|set|reset` | The workspace's model providers, their models and its default models; see [Model providers](model-providers.md#the-cli-available-wp-29) |
| `prismrag model chat [--model <ref>] [prompt…]`, `prismrag model embed [--model <ref>] [text…]` | The playground: try a model; the answer of `chat` is printed as it arrives |
| `prismrag admin bootstrap --server <url> [--code] [--email] [--display-name] [--password-stdin]` | Create the first platform administrator with the code from the API host's log; the profile then names the server, so `auth login` needs no `--server` |
| `prismrag admin migrate [--dry-run] [--connection-string] [--migrator]` | Run the migrator on this machine, then report each module; `--dry-run` lists pending migrations |
| `prismrag admin status` | The deployment's version, environment, host roles and plugins (from `GET /api/v1/system/info`) |
| `prismrag admin config explain [--directory] [--environment]` | Every setting a host started in that folder would read, where it comes from, secrets masked |

Global options on every command: `--profile <name>` and `--output table|json` (`-o`). Results go to standard output, guidance to standard error.

### Profiles

A **profile** is a stored connection: server, workspace and credential (API key or session cookies). Profiles live in `profiles.json` in the user configuration folder (`%APPDATA%\prismrag` on Windows, the equivalent on Linux and macOS), readable by its owner only. The profile used is `--profile`, else `PRISMRAG_PROFILE`, else the one signed in last, else `default`.

| Variable | Meaning |
|---|---|
| `PRISMRAG_CONFIG_DIR` | Folder of `profiles.json` |
| `PRISMRAG_PROFILE` | Profile to use when `--profile` is not given |
| `PRISMRAG_MIGRATOR` | The migrator executable for `admin migrate` |

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | The deployment refused the request or could not be reached |
| 2 | The command line was wrong |
| 3 | No profile, or not signed in (the message says how to sign in) |

### Non-interactive use

```powershell
# CI: sign in with a key from a secret store, then act.
$env:CI_API_KEY | prismrag auth login --server https://rag.example.com --api-key-stdin --profile ci
prismrag workspace list --profile ci --output json
```

### Designed commands (WP-9.4 and the feature work packages)

The full command set of [product 05 §9](../../../product/05-api-and-integration-surface.md#9-command-line-client): `workspace members list|invite|remove`; `dataset`, `document`, `chunk` (from WP-3.13); `retrieve`; `assistant` (`ask` streams); `agent` (`run` streams, `runs list|get|cancel`); `pipeline`; `model` (a terminal playground); `admin status|users|settings get|set|plugins list|jobs|search …|models install|secrets rotate|diagnostics`; shell completion. Product 05 §9 also names a global `--workspace` option, which the current CLI does not have; use `workspace use` or the profile instead.

## OpenAI-compatible API

*Designed — arrives with WP-4.9 (release R1) for assistants and the model list, and WP-6.12 (R3) for agents, raw models and embeddings.*

Point an official OpenAI client library at `https://rag.example.com/openai/v1` with a Prism-RAG API key, and it works unchanged.

| Endpoint | Behaviour as designed |
|---|---|
| `GET /openai/v1/models` | Configured chat and embedding models, plus `assistant/{id}` and `agent/{id}` entries the key can use |
| `POST /openai/v1/chat/completions` | `model` selects an assistant (`assistant/{id}`), a published agent (`agent/{id}`) or a configured model (`model@instance@provider`). Supports `stream`, `messages`, `temperature`, `top_p`, `max_tokens`, `presence_penalty`, `frequency_penalty`, `response_format`, and `tools` (raw models only) |
| `POST /openai/v1/embeddings` | Embeds with a configured embedding model |

The last user message is the question; earlier messages are ad-hoc history unless `conversation_id` is given. Streams end with `[DONE]`; reasoning arrives in `delta.reasoning_content`. Errors use OpenAI's error object with the HTTP status preserved. An agent run that pauses for input returns a final message describing the pending input, with `finish_reason: "stop"` and an extension field carrying the request id.

Extension fields (request, under `extra_body` in OpenAI clients):

| Field | Meaning |
|---|---|
| `conversation_id` | Continue a stored conversation instead of sending history |
| `reference` | `true` to return citations |
| `reference_metadata` | `{ include: true, fields: [...] }` to attach document metadata to citations |
| `metadata_condition` | `{ logic: "and" \| "or", conditions: [{ key, operator, value }] }`; accepted from R1, applied from Phase 5 |
| `mode`, `effort` | `naive` or `agentic`; effort level |
| `variables` | Values for the assistant's prompt variables |

Unknown extension fields are rejected with a list of valid ones. The response carries `reference` on the final message or final stream chunk, with the citation structure of [product 05 §4.1](../../../product/05-api-and-integration-surface.md#41-chat-completion-events).

Designed shape, with the official OpenAI Python library:

```python
from openai import OpenAI
client = OpenAI(base_url="https://rag.example.com/openai/v1", api_key="prismrag_…")
stream = client.chat.completions.create(
    model="assistant/<assistant-id>",
    messages=[{"role": "user", "content": "What is our refund policy?"}],
    stream=True,
    extra_body={"reference": True},
)
```

A **Responses-style** endpoint for agents (FR-API-011) and the Agent-to-Agent protocol (FR-API-021) are P3, planned for WP-10.6 (R5).

## Embedding widgets

*Designed — arrives with WP-6.14 for assistants and WP-6.11 for agents (release R3); search apps with WP-7.9 (R4, its public page and routes built).*

A widget is a script tag plus a container element, or an iframe. The loader script is designed to be served at `/embed/v1.js`; it mounts an iframe to a public page and reads its token, theme, locale and initial values from data attributes. It supports theme tokens (colours, radius, font), locale, initial input values, a welcome message, attachment upload where the assistant allows it, citations with source preview, and an allowed-origin list. It authenticates only with an [embed token](workspaces-and-accounts.md#embed-tokens), which works only from the origins listed on it. Public conversations are keyed by an anonymous visitor id, so visitors do not see each other's conversations.

Public routes as designed: `/api/v1/public/assistants/{id}` (information), `…/completions` (SSE), `…/conversations`; `/api/v1/public/agents/{id}`, `…/runs` (SSE), `…/runs/{id}/responses`, `…/attachments`; `/api/v1/public/search-apps/{id}` (information), `…/search` (SSE).

## MCP server, external retrieval and outbound webhooks

*Available — WP-8.8 and WP-8.9.*

### MCP server

`/mcp` speaks Streamable HTTP. Each request stands alone, so any MCP client that sends an API key works; the key needs the scope `datasets:read`, and a tool reads only what the key's user may read in the key's workspace. A dataset or document the caller may not read is answered as one that does not exist.

| Tool | Input | Output |
|---|---|---|
| `list_datasets` | `name` (part of it), `cursor`, `limit` (1–100) | The datasets, newest first, with their counts, and the next page's cursor |
| `list_documents` | `datasetId`, `name`, `status`, `cursor`, `limit` | The documents with their status and chunk count |
| `retrieve` | `question`, `datasetIds`, `documentIds`, `topN` (1–50), `similarityThreshold`, `keywordWeight`, `rerankModel`, `metadataConditions` (`key`, `operator`, `value`), `metadataLogic`, `crossLanguages` | Passages, best first, each with its document, dataset, pages, headings, source address and score |
| `read_chunks` | `documentId`, and `chunkIds` or a range (`offset`, `count`), `neighbours` (0–5) | The chunks in reading order with their positions, and the document's total |
| `search_metadata` | `datasetIds`, `conditions`, `logic` | The documents whose metadata matches, with how many of their chunks do |

A connection from an MCP client configuration:

```json
{
  "servers": {
    "prismrag": {
      "type": "http",
      "url": "https://rag.example.com/mcp",
      "headers": { "Authorization": "Bearer prismrag_…" }
    }
  }
}
```

The server can be turned off with `PrismRag:Mcp:Enabled=false`. Its tools' input schemas are published in `tests/PrismRag.Api.Tests/Mcp/tools.snapshot.json`.

### External retrieval API

`POST /api/v1/external/retrieval` takes the request third-party LLM application platforms send to an external knowledge base, with an API key with `datasets:read` as a bearer token:

```json
{
  "knowledge_id": "ds_…",
  "query": "How many days of annual leave?",
  "retrieval_setting": { "top_k": 5, "score_threshold": 0.5 },
  "metadata_condition": {
    "logical_operator": "and",
    "conditions": [ { "name": ["department"], "comparison_operator": "is", "value": "HR" } ]
  }
}
```

It answers `{ "records": [ { "content", "score", "title", "metadata" } ] }`, best first: the passage, its score from 0 to 1, its document's name, and its document, dataset, chunk, pages and source address with the document's own metadata. `knowledge_id` is a dataset's id. The comparison operators are `contains`, `not contains`, `start with`, `end with`, `is`, `is not`, `empty`, `not empty`, `=`, `≠`, `>`, `<`, `≥`, `≤`, `before`, `after`, `in` and `not in`. Errors are `{ "error_code", "error_msg" }`: `1002` for a key that may not retrieve (403), `2001` for a knowledge id that does not exist or that the key may not read (404), `1003` for a request that is not valid (400). A request without a key is refused with `401` before it reaches the route. `GET /api/v1/external/retrieval/health` answers a key that may retrieve.

### Outbound webhooks

Owners and admins subscribe an address to events at `/api/v1/webhook-subscriptions`: a name, an `https` address, and the events. The answer to the creation carries the signing secret, shown that once.

| Event | When |
|---|---|
| `document.ingested`, `document.failed` | A document's ingestion succeeded or failed (with the stage and error) |
| `dataset.deleted` | A dataset was deleted |
| `sync.completed`, `sync.failed` | A sync or rebuild of a data source's link succeeded or failed (with its counters) |
| `run.completed`, `run.failed`, `run.suspended` | A run of an agent or pipeline succeeded, failed, or waits for input or an approval |
| `message.feedback` | Feedback was given on an assistant's answer (rating and comment) |

A delivery is a `POST` of `{ "id", "type", "timestamp", "workspaceId", "data" }`. The headers carry `X-PrismRag-Event`, `X-PrismRag-Event-Id` (the same for every attempt) and `X-PrismRag-Delivery`, and the signature, `X-PrismRag-Signature: t=<seconds>,v1=<hex>`, where `v1` is the HMAC-SHA256 of `<seconds>.<body>` under the secret. To verify one: recompute the HMAC from the header's `t` and the body as received, compare in constant time, and refuse a `t` more than a few minutes old.

An answer of 2xx delivers it. 5xx, 408, 429 or no answer is tried again after 1, 2, 4… minutes, at most an hour apart, for 24 hours; any other answer fails it at once. `GET …/{id}/deliveries` lists a subscription's deliveries with their attempts, last status and error; `POST …/{id}/deliveries/{deliveryId}:redeliver` delivers one again, for another 24 hours. The address must not be on a private network; deliveries go through the same guard as every outbound call.

## Reference

### Routes available now

| Tag | Routes |
|---|---|
| System | `GET /api/v1/system/info` (anonymous); `GET /api/v1/system/providers` (platform administrators) |
| Authentication | `GET /api/v1/auth/antiforgery`; `POST /api/v1/auth/sign-in`, `sign-out`, `register`, `password/reset-request`, `password/reset`, `email/confirm`, `bootstrap` |
| Profile | `GET`, `PATCH /api/v1/me`; `POST /api/v1/me/password` |
| Workspaces | `/api/v1/workspaces` and its members, invitations, transfer and leave; `/api/v1/invitations/{token}/accept`, `/decline` |
| API keys | `GET`, `POST /api/v1/api-keys`; `DELETE /api/v1/api-keys/{keyId}` |
| Operations | `GET /api/v1/operations/{operationId}` |
| Administration | `GET /api/v1/admin/settings`; `PUT /api/v1/admin/settings/{name}`; `GET /api/v1/admin/audit`, `/export`, `/verify` |
| Webhooks | `/api/v1/webhook-subscriptions` (CRUD); `GET …/{id}/deliveries`; `POST …/{id}/deliveries/{deliveryId}:redeliver` |
| MCP and external retrieval | `/mcp`; `POST /api/v1/external/retrieval`, `GET /api/v1/external/retrieval/health` |

Details: [Workspaces and accounts](workspaces-and-accounts.md#endpoints-available-now), [Administration](administration.md#reference).

### Convention error codes

| Code | Status |
|---|---|
| `validation.failed` | 400 |
| `precondition.required` | 428 |
| `precondition.failed` | 412 |
| `idempotency.key_invalid` | 400 |
| `idempotency.key_reused` | 422 |
| `idempotency.in_progress` | 409 |
| `rate_limit.exceeded` | 429 |
| `request.too_large` | 413 |
| `internal.error` | 500 |

Design 07 §1.3 gives some example codes in another form (`rate.limited`, `concurrency.stale`); the codes the code answers with are the ones above and in `openapi/v1.json`.

### How the description is kept honest

`openapi/v1.json` is generated from the running host and committed. `./build.ps1 verify` regenerates it and fails on a difference or on a breaking change, and regenerates both clients and fails when they drift from it. See [Quality gates](../contributing/quality-gates.md).

## Related

- [Workspaces and accounts](workspaces-and-accounts.md) · [Administration](administration.md) · [Chat assistants](chat-assistants.md) · [Retrieval and search](retrieval-and-search.md) · [Run it locally](../getting-started/run-locally.md)
- Requirements: [FR-API](../../../product/02-functional-requirements.md#20-apis-and-developer-surface-fr-api); [API and integration surface](../../../product/05-api-and-integration-surface.md)
- Design: [API design](../../../design/07-api-security-operations.md#1-api-design), [rate limiting](../../../design/07-api-security-operations.md#6-rate-limiting-and-quotas)
- Work packages: WP-1.11 and WP-1.12 in [Phase 1](../../../implementation/02-phase-1-platform-core.md); WP-4.9 in [Phase 4](../../../implementation/05-phase-4-retrieval-and-chat.md); WP-6.11, 6.12, 6.14 in [Phase 6](../../../implementation/07-phase-6-agents-and-workflows.md); WP-8.8, 8.9 in [Phase 8](../../../implementation/09-phase-8-reach.md); WP-9.4 in [Phase 9](../../../implementation/10-phase-9-general-availability.md)
- Code: [API conventions](../../src/BuildingBlocks/PrismRag.Infrastructure/Api/), [.NET client](../../src/Clients/PrismRag.Client/), [TypeScript client](../../src/Clients/prismrag-client-ts/), [CLI](../../src/Hosts/PrismRag.Cli/)
