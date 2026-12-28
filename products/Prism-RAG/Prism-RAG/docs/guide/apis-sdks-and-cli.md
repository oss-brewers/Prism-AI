# APIs, clients and the CLI

**Level:** Beginner → Advanced · **Status:** Built: the REST API under `/rag/v1` (C6.6), its OpenAPI description (188 paths), the .NET and TypeScript clients generated from it, the Python client's generator, the MCP server and the `prism-rag` command-line tool. The Python client is built by `./build.ps1 python-client`, which needs Docker; the client contract tests against a host need PostgreSQL

## In short

Prism-RAG is a backend: everything it does is an HTTP call to one API under `/rag/v1`, described by an OpenAPI document from which the clients are generated. Call it directly, through the .NET client `PrismAI.RAG.Client`, the TypeScript client `@prismrag/client` or the Python client `prismrag-client`, from an MCP client at `/mcp`, or from a terminal with `prism-rag`. A host can also carry Prism-RAG in process and call its contracts without HTTP ([Embedding Prism-RAG in a host](embedding-in-a-host.md)).

## The surfaces

| Surface | Base | For | Credential |
|---|---|---|---|
| REST API | `/rag/v1` | Everything: knowledge, ingestion, templates, skills, retrieval, answers, tools, memory, sources, access, administration | Bearer token of a trusted issuer, or a `prk_` API key |
| Older root | `/api/v1` | Callers of the platform's releases; the reference API host only, rewritten to `/rag/v1` | The same |
| OpenAPI description and reference pages | `/openapi/v1.json`, `/scalar` | Developers and generators | None |
| MCP server | `/mcp` | MCP clients | The same, with the key scope `datasets:read` |
| External retrieval | `/rag/v1/external/retrieval` | Third-party AI application platforms that query an external knowledge base | The same |
| Health | `/health/live`, `/health/ready` | Orchestrators | None |

Every route is listed in the [API and MCP reference](../reference/api.md), generated from the description.

## Conventions

### Authentication

Send `Authorization: Bearer <token or key>`. A token of the deployment's identity provider names the tenant, the subject, the groups and the permissions; an API key acts as the subject that made it, in its tenant. HTTPS is required for every credential outside a development environment, unless the deployment allows plain HTTP for a machine-local quick start. See [Access and API keys](access-and-api-keys.md).

### Errors

Every error is an RFC 9457 problem document (`application/problem+json`):

```json
{ "type": "https://prism.example/errors/retrieval.template_widened", "title": "The request widens its template.", "status": 422,
  "code": "retrieval.template_widened", "detail": "'topN' may be at most 8 under the template 'contracts-kb'.",
  "retryable": false, "traceId": "4bf9…", "errors": [ { "field": "settings.topN", "code": "max", "message": "…" } ] }
```

- `code` is stable: decide by it, and by `retryable`, never by the text. `title` is in the request's language; `code` is the same in every language.
- `retryable` is on every problem: `true` for 408, 429, 502, 503 and 504, unless the error states its own (Prism Gateway's codes do).
- `traceId` is what an operator searches for. An unexpected failure says nothing more than `internal` and the trace id.
- A body with a property the request does not have is refused, not silently ignored.

| Status | Meaning |
|---|---|
| 400, 422 | Not valid (`request.invalid` for a body with a property the request does not have, or a value of the wrong type), or understood but not possible (also a reused idempotency key) |
| 401 | No credential, or one that is not valid (`access.unauthenticated`, `access.tenant_missing`) |
| 403 | Authenticated, but not allowed (`access.forbidden`, `access.tenant_suspended`) |
| 404 | Not found, **or** not readable by the caller: Prism-RAG prefers `404` to `403` so that ids reveal nothing |
| 409 | Conflict with the current state (`template.draft_changed`, `document.run_in_progress`, `strategy.unavailable`, `quota.exceeded`) |
| 410 | The tenant is being erased |
| 412 / 428 | `If-Match` stale / missing |
| 413 | Body too large |
| 429 | Rate limit; wait for `Retry-After` |
| 503 | A dependency (`dependency.unavailable`, `database.unavailable`) |

The full catalogue of codes is in the low-level design, [L10, section 7](../../../design/low-level-design/L10-api-contracts.md).

### Paging, writes and long work

| Topic | Rule |
|---|---|
| Lists | `?cursor=&limit=`; the answer is `{ "items": […], "nextCursor": "…" }`. Many lists also take `sort` (`-` for descending) and `includeTotal` |
| Creation | An `Idempotency-Key` header (up to 200 characters) makes a retry safe for 24 hours: the same request answers what the first did; a different request with the key answers `422 idempotency.key_reused`; one still running `409 idempotency.in_progress` |
| Updates | Configuration resources carry an `ETag`; an update sends it in `If-Match` (`428` without it, `412` when stale) |
| Actions | A verb that is not a standard method is `POST /{resource}:{verb}` (`:publish`, `:apply-profile`, `:reapply`, `:erase`) |
| Long work | `202 Accepted` with `Location: /rag/v1/operations/{id}`; the operation has a `status`, a `progress` and, when done, a `result` or an error |
| JSON | Camel case; enumerations as strings; RFC 3339 times in UTC; ISO 8601 durations |
| YAML | A template may be sent and read as `application/yaml` |
| Tracing | `traceparent` is continued and every answer carries `X-Trace-Id`. A caller with a run of its own sends `X-Prism-Run-Id` and `X-Prism-Session-Id`, which Prism-RAG puts on its spans and passes to Prism Gateway |
| Deprecation | A deprecated route answers with `Deprecation` and `Sunset` headers and a `Link` to its successor for at least 12 months ([the compatibility policy](../deploy/upgrade.md)) |

### Streams

Ingestion progress (`GET /rag/v1/datasets/{id}/events`) and answers (`POST /rag/v1/answers` with `"stream": true`) are server-sent events: an `id`, an `event` name and JSON `data`, with a comment heartbeat every 15 seconds. Ingestion's stream is resumed with `Last-Event-ID`; an answer's is not, since nothing of it is stored: ask again. The events of an answer are in [Answers and citations](answers-and-citations.md#streaming).

### Rate and size limits

| Class | Limit | Partition | Setting |
|---|---|---|---|
| Management routes | 600 a minute | Credential | `ratelimit.management_per_minute` |
| Inference routes (retrieval, answers, tools, MCP) | 60 a minute | Credential and tenant | `ratelimit.inference_per_minute` |
| Inference in flight | 20 | Tenant | `ratelimit.inference_concurrency_per_workspace` |
| Uploads in flight | 8 | Tenant | `ratelimit.upload_concurrency_per_workspace` |
| Request body of a management route | 1 MiB | — | `requests.management_body_bytes` |

A refused request answers `429` with `Retry-After`, or `413`. The settings are runtime settings ([Administration](administration.md#runtime-settings)). **Open defect:** the rate and body limits still select requests by the platform's prefixes (`/api`, `/mcp`), so since the routes moved to `/rag/v1` in C6.6 they apply only to `/mcp`; the fix is to key them on `/rag/v1` (reported for the phase's end, and noted in [Security hardening](../operate/security-hardening.md)).

## Client libraries

The release pipeline publishes them for each release tag: `PrismAI.RAG.Client` to NuGet, `@prismrag/client` to npm and `prismrag-client` to PyPI. Until the first release, `./build.ps1 pack` builds the .NET and npm packages into `artifacts/packages`, and `./build.ps1 python-client` the Python wheel. The [quick-start samples](../samples/README.md) show each in under 30 lines.

### .NET: `PrismAI.RAG.Client`

A client generated with Kiota from `openapi/v1.json` (`client.V1`, one request builder for each route), wrapped by `PrismRagClient`, which adds the credential, retries and a few helpers. The `prism-rag` tool is built on it.

```csharp
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

using var client = PrismRagClient.Create(new PrismRagClientOptions
{
    BaseAddress = new Uri("https://rag.example.org"),
    ApiKey = Environment.GetEnvironmentVariable("PRISM_RAG_API_KEY"),
});

var datasets = new UntypedArray([new UntypedString(datasetId)]);
var found = await client.V1.Retrieval.PostAsync(new RetrievalRequest { Question = "How long is annual leave?", Datasets = datasets });
var answer = await client.V1.Answers.PostAsync(new AnswerHttpRequest { Question = "How long is annual leave?", Datasets = datasets });
Console.WriteLine(answer?.Text);
```

| Option | Default | Meaning |
|---|---|---|
| `BaseAddress` | required | The deployment |
| `ApiKey` | — | A key or a token, sent as a bearer token |
| `MaxRetries` | 3 | Retries of a request refused with 429, 503 or 504, after the time the server asks for |
| `Transport`, `Timeout` | — | A handler of your own; the request timeout |

| Member | Does |
|---|---|
| `client.V1` | The generated API. A refusal surfaces as the generated `Problem`, whose `Describe()` gives its detail, code and trace id |
| `client.Datasets.UploadAsync(dataset, stream, fileName, options)`, `UploadFileAsync(dataset, path, options)` | Sends a file in parts through a resumable upload session (8 MiB parts by default); a part that fails is sent again after the session says whether it arrived; `UploadInterruptedException` names the session to resume with `UploadOptions.UploadId`; `AutoParse` parses at once |
| `client.Documents.WaitForIngestionAsync(dataset, document, options)` | Polls until the ingestion ends: the document on success; `IngestionFailedException` with the failed run's stage and error otherwise; `TimeoutException` after `Timeout` |
| `client.PostEventsAsync(path, body)` | Posts a request whose answer is an event stream, such as `/rag/v1/answers` with `Stream = true`, and yields its `ServerEvent`s (`Event`, `Data` as JSON text). Not retried or resumed |
| `client.StreamEventsAsync(path, lastEventId)` | Follows a stream such as a dataset's progress, reconnecting with `Last-Event-ID` |
| `client.Http` | The `HttpClient` underneath, with the same credential and retries |

```csharp
var ask = new AnswerHttpRequest { Question = "How long is annual leave?", Datasets = datasets, Stream = true };
await foreach (var item in client.PostEventsAsync("/rag/v1/answers", ask))
{
    if (item.Event == "content.delta") Console.Write(JsonDocument.Parse(item.Data).RootElement.GetProperty("text").GetString());
}
```

`datasets` and `documents` are JSON arrays without an item type in the description, which Kiota gives as `UntypedNode`: build them as `UntypedArray` of `UntypedString`.

### TypeScript: `@prismrag/client`

For browsers and Node.js 22 or later: the generated types (`paths`, `components`, `operations`), a typed fetch client, a reader of server-sent events, and helpers.

```ts
import { ApiError, createPrismRag } from '@prismrag/client';

const prism = createPrismRag({ baseUrl: 'https://rag.example.org', apiKey: process.env.PRISM_RAG_API_KEY });
try {
  const { data } = await prism.api.POST('/rag/v1/retrieval', { body: { question: 'How long is annual leave?', datasets: [datasetId] } });
  console.log(data?.chunks.map((chunk) => chunk.documentName));
} catch (error) {
  if (error instanceof ApiError) console.error(error.code, error.traceId);
}
```

| Member | Does |
|---|---|
| `prism.api` | The typed client of every route (`openapi-fetch`); a problem throws an `ApiError` with `status`, `code`, `errors` and `traceId` (`network.failed` with status 0 when no answer came). `createPrismRagClient` makes it alone |
| `prism.datasets.upload(dataset, blob, fileName, options)` | The resumable upload in parts; `UploadInterruptedError` names the session to resume with `uploadId` |
| `prism.documents.waitForIngestion(dataset, document, options)` | Resolves with the document on success; rejects with `IngestionFailedError` on failure and a `TimeoutError` after `timeout` |
| `prism.answers.ask(question \| request, signal?)` | Asks `POST /rag/v1/answers` with `stream: true` and yields the answer's events; comparing `event.event` narrows `event.data` (`AnswerEventDataMap`) |
| `streamEvents(request, options)` | Reads any other stream, such as a dataset's progress, reconnecting with `Last-Event-ID` |

```ts
for await (const event of prism.answers.ask({ question: 'How long is annual leave?', datasets: [datasetId] })) {
  if (event.event === 'content.delta') process.stdout.write(event.data.text);
  else if (event.event === 'answer.completed') console.log(event.data.citations, event.data.sources);
}
```

### Python: `prismrag-client`

Generated from the description with OpenAPI Generator, for Python 3.9 or later. Every route is a method of an API class named after its area (`KnowledgeApi`, `RetrievalApi`, `AnswersApi`, `TemplatesApi`, …); a stream is read with the `*_without_preload_content` method and `prismrag_client.events.stream_events`:

```python
import os
import prismrag_client as prism
from prismrag_client.events import stream_events

configuration = prism.Configuration(host=os.environ["PRISM_RAG_URL"], access_token=os.environ["PRISM_RAG_API_KEY"])
with prism.ApiClient(configuration) as client:
    found = prism.RetrievalApi(client).retrieve(prism.RetrievalRequest(question="How long is annual leave?", datasets=[dataset_id]))
    request = prism.AnswerHttpRequest(question="How long is annual leave?", datasets=[dataset_id], stream=True)
    for event in stream_events(prism.AnswersApi(client).answer_without_preload_content(request)):
        if event.event == "content.delta":
            print(event.data.get("text") or "", end="")
```

## The `prism-rag` command-line tool

Install it as a .NET tool (`dotnet tool install -g PrismAI.RAG.Cli`), or take a self-contained binary from a release; `./build.ps1 pack` makes both into `artifacts/packages`, and `dotnet run --project src/Hosts/PrismRag.Cli --` runs it from the source.

Sign in once with a key or a token read from standard input; the connection is kept as a **profile**:

```sh
echo "$PRISM_RAG_API_KEY" | prism-rag auth login --server https://rag.example.org --api-key-stdin
prism-rag dataset list
```

| Area | Commands |
|---|---|
| `auth` | `login --server <url> [--api-key-stdin \| --token-stdin]`, `logout`, `status` |
| `key` | `list`, `create --name <n> [--scope <s>]… [--expires <date>]` (the secret is shown once), `revoke <id> [--yes]` |
| `dataset` | `list`, `create`, `get`, `update`, `delete`, `stats`, `reembed <dataset> --model <target> [--wait]`, `templates show\|set\|reapply` (a dataset's ingestion templates) |
| `retrieve` | `<question> --dataset <d>… [--top-n] [--threshold] [--keyword-weight] [--candidates] [--fusion] [--offset] [--trace]`: the ranked chunks with their scores |
| `document` | `list`, `upload <dataset> <file>… [--parse \| --wait]`, `parse`, `cancel`, `status`, `delete`, `download` |
| `chunk` | `list`, `get`, `update`, `delete` (a change by hand survives a new parse) |
| `template` | `list`, `validate <file>`, `test <file or reference> --sample <file> [--stop-after] [--include]`, `publish <file> [--notes]`, `retire`, `diff`, `export`, `import` |
| `skill` | `list`, `push <folder> [--label]`, `show <name> [--version]`, `pull <name> [--version] --out <folder>` |
| `source` | `list`, `add`, `test`, `remove`, `link add\|sync\|logs` ([Data sources](data-sources.md)) |
| `admin` | `bootstrap --tenant <t>`, `migrate`, `status`, `config explain`, `compose init`, `settings`, `plugins`, `jobs`, `secrets rotate`, `diagnostics`, `models install\|list\|verify` (the layout model pack), `search migrate\|verify\|rebuild`, `storage migrate` ([Administration](administration.md#the-command-line-tool)) |
| `completion` | `bash`, `zsh`, `fish` or `pwsh`: the shell's completion script |

Every command takes `--output json` (`-o json`) and `--profile <name>`. Results go to standard output; guidance and progress to standard error. Deleting, revoking, removing, discarding and rotating ask first; `--yes` is required when nobody is at the terminal.

| Variable | Meaning |
|---|---|
| `PRISM_RAG_CONFIG_DIR` | The folder of `profiles.json` (the user configuration folder by default; readable by its owner only) |
| `PRISM_RAG_PROFILE` | The profile to use when `--profile` is not given; otherwise the one signed in last, else `default` |
| `PRISM_RAG_MIGRATOR` | The migrator executable for `admin migrate` and `admin bootstrap` |
| `PRISM_RAG_MODELS_DIR` | Where `admin models` installs the layout model pack |

| Exit code | Meaning |
|---|---|
| 0 | Success |
| 1 | The deployment refused the request or could not be reached, or a wait ended in failure |
| 2 | The command line was wrong |
| 3 | No profile, or not signed in |

## How the description is kept honest

`openapi/v1.json` is generated from the host and committed. `./build.ps1 openapi-check` regenerates it and fails on a difference or a breaking change, and regenerates the .NET client and fails when it drifts; `./build.ps1 web-client-check` does the same for the TypeScript types; `./build.ps1 api-reference -Check` fails when [the reference page](../reference/api.md) is stale. A minor release may only add routes, optional request fields, response fields and tolerated enumeration values; the MCP tool list may grow, and a tool's name and required parameters do not change.

## Related

- [Quick start](../quickstart.md) · [API and MCP reference](../reference/api.md) · [Access and API keys](access-and-api-keys.md) · [Answers and citations](answers-and-citations.md) · [Tools and the MCP server](tools-and-mcp.md) · [Embedding Prism-RAG in a host](embedding-in-a-host.md)
- Low-level design: [L10, API contracts](../../../design/low-level-design/L10-api-contracts.md)
- Code: [.NET client](../../src/Clients/PrismRag.Client/), [TypeScript client](../../src/Clients/prismrag-client-ts/), [CLI](../../src/Hosts/PrismRag.Cli/), [server](../../src/Server/PrismRag.Server/)
