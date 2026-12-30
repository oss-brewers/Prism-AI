# Quick start: Prism-RAG as a backend

**Level:** Beginner · **Status:** Available — the Minimal profile and every call below; the end-to-end run of this page is part of the release check; nothing is released yet, so the images are built from the source · **Time:** about 20 minutes

## In short

This page takes you from nothing to a first cited answer from your own document, with Prism-RAG as the backend of your application:

1. PostgreSQL and one Prism-RAG container on your machine (the **Minimal** profile).
2. A model endpoint, reached through **Prism Gateway**, which runs inside Prism-RAG.
3. The first API key of a tenant.
4. A dataset, a document uploaded to it, ranked passages for a question, and a cited answer, with `curl`, the .NET client and the TypeScript client `@prismrag/client`.

Prism-RAG has no screen. Everything here is an HTTP call, and the same calls are what Prism AI Studio, Prism-Agents, Prism AI Workflow or your own application make. For a deployment that others reach over a network, read [Deployment profiles](operate/deployment-profiles.md) and [Security hardening](operate/security-hardening.md) first.

## What you need

| Tool | Why |
|---|---|
| Docker Desktop or Docker Engine with Compose v2, running | The containers |
| The source of Prism-RAG and the .NET 11 SDK | To build the images, until a release publishes them, and to run the command-line tool `prism-rag` |
| A model endpoint with a chat model and an embedding model | Ollama on your machine is the simplest; any OpenAI-compatible endpoint (vLLM, LM Studio) or a cloud provider works through Prism Gateway |

## 1. Build the images

From the `products/Prism-RAG/Prism-RAG` folder of the source:

```powershell
./build.ps1 images
```

This builds the four images into your local Docker, tagged with the version of the source, both under their own names and as `ghcr.io/oss-brewers/<image>:<version>`, the names the Compose files run ([Images](deploy/images.md)). The Minimal profile runs two of them: `prism-rag`, which runs the API and every background role, and `prism-rag-migrator`, which applies the schema.

## 2. Create the secrets and the settings

```powershell
dotnet run --project src/Hosts/PrismRag.Cli -- admin compose init deploy/compose
```

This creates the secret files under `deploy/compose/secrets/` with random values (the database password and `key_encryption_key`, which encrypts the secrets Prism-RAG stores), and `deploy/compose/minimal/.env` from `.env.example`. It never replaces a file that exists. Keep `key_encryption_key` safe and backed up: without it, the stored secrets cannot be read.

`.env` accepts credentials over plain HTTP (`PRISM_RAG_ALLOW_PLAIN_HTTP=true`), which is right for `http://localhost:8080` on your own machine and wrong anywhere else. If port 8080 is taken, change `PRISM_RAG_HTTP_PORT` and `PRISM_RAG_PUBLIC_URL`.

## 3. Name a model endpoint

Prism-RAG obtains every model, chat, embedding and rerank, from Prism Gateway, which it runs in process. The gateway reads its connections and default models from configuration under `Prism:Gateway` ([Models through Prism Gateway](guide/models-through-prism-gateway.md)). The Minimal profile gives them to the container from `models.env` beside its Compose file, when that file exists; copy the example, which documents every setting:

```powershell
Copy-Item deploy/compose/minimal/models.env.example deploy/compose/minimal/models.env
```

Then uncomment and set a connection and the two default models. For an Ollama server on your machine:

```sh
# deploy/compose/minimal/models.env
Prism__Gateway__Connections__ollama__Provider=ollama
Prism__Gateway__Connections__ollama__Endpoint=http://host.docker.internal:11434/
Prism__Gateway__Connections__ollama__AllowInsecureTransport=true
Prism__Gateway__Defaults__Chat=ollama/llama3.2
Prism__Gateway__Defaults__Embedding=ollama/nomic-embed-text
# The endpoint is on a private address, which Prism-RAG's outbound guard refuses unless it is allowed by name.
Prism__Rag__Http__Outbound__AllowedHosts__0=host.docker.internal
```

A connection is named by the middle part of its keys (`ollama` here), and a default model is `<connection>/<model>`. Pull the two models into Ollama first (`ollama pull llama3.2`, `ollama pull nomic-embed-text`). Docker Desktop resolves `host.docker.internal` to your machine; on Linux with Docker Engine, use the machine's address on the Docker bridge instead, in `Endpoint` and in `AllowedHosts`.

For another endpoint, name it as a connection with its `Provider` (`openai`, `openai-compatible`, `ollama`, or another provider Prism Gateway has), its `Endpoint`, and, when the provider needs a key, its `Credential`: the name of a secret, never the value. A plain-HTTP endpoint needs `AllowInsecureTransport=true`. A model the gateway cannot describe, such as one on an OpenAI-compatible endpoint, needs a catalogue entry: see [Models through Prism Gateway](guide/models-through-prism-gateway.md#describing-a-model). These are settings, never secrets.

## 4. Start it

```powershell
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
```

PostgreSQL starts, the migrator applies the schema and stops, and then the application starts; the built-in templates and skills are part of the build. `--wait` returns once it is healthy, usually within a minute. `docker compose … ps` shows each service; `curl -i http://localhost:8080/health/ready` answers `200` once PostgreSQL, the search store, the blob store and the queue answer.

## 5. Make the first API key

Callers authenticate with a bearer token of the deployment's identity provider, or with an API key. A new deployment has neither, so its first key is made against the database by the migrator, for a tenant you name (here `acme`):

```powershell
docker compose -f deploy/compose/minimal/compose.yaml run --rm migrator --bootstrap acme
```

The migrator migrates if it must, then prints `Bootstrap key: prk_…` once. That key carries every scope, so it both administers the tenant (`rag.admin.manage`) and works in it, which is what the steps below need: make every other key with it over the API, and keep it out of code. With the command-line tool and a database it can reach, `prism-rag admin bootstrap --tenant acme` does the same. Keys and tokens are explained in [Access and API keys](guide/access-and-api-keys.md).

```sh
export PRISM_RAG_URL=http://localhost:8080
export PRISM_RAG_API_KEY=prk_...            # the key printed above
```

In PowerShell: `$env:PRISM_RAG_URL = 'http://localhost:8080'` and `$env:PRISM_RAG_API_KEY = 'prk_...'`.

## 6. Create a dataset and upload a document

A **dataset** is a collection of documents ingested the same way and searched together. Its embedding model is the tenant's default unless you name one.

```sh
curl -s -X POST "$PRISM_RAG_URL/rag/v1/datasets" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -H 'Content-Type: application/json' \
  -d '{ "name": "Handbook" }'
# → { "id": "0196…", "name": "Handbook", … }

export DATASET=0196...                       # the id above

curl -s -X POST "$PRISM_RAG_URL/rag/v1/datasets/$DATASET/documents?autoParse=true" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -F "files=@handbook.pdf"
# → [ { "id": "0197…", "name": "handbook.pdf", "status": "queued", … } ]
```

The document is parsed, chunked, embedded and indexed in the background under the dataset's ingestion template (`builtin/general@1` unless you pin others: [Templates and skills](guide/templates-and-skills.md)). Read it until its `status` is `succeeded`:

```sh
curl -s "$PRISM_RAG_URL/rag/v1/datasets/$DATASET/documents/<document-id>" -H "Authorization: Bearer $PRISM_RAG_API_KEY"
```

`GET /rag/v1/datasets/{id}/events` streams the progress as server-sent events instead.

## 7. Retrieve passages

`POST /rag/v1/retrieval` returns the passages that best answer a question, best first, each with its document, pages, positions, scores and a signed handle (`ref`) that cites it later. Nothing is generated.

```sh
curl -s -X POST "$PRISM_RAG_URL/rag/v1/retrieval" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -H 'Content-Type: application/json' \
  -d "{ \"question\": \"How long is annual leave?\", \"datasets\": [\"$DATASET\"] }"
```

Without a template or a strategy, retrieval is `hybrid`: keyword and vector search fused and ranked. [Retrieval and search](guide/retrieval-and-search.md) lists every setting; [Retrieval strategies](guide/retrieval-strategies.md) adds `corrective`, `graph`, `agentic` and `sql`.

## 8. Ask for a cited answer

`POST /rag/v1/answers` retrieves, asks the chat model with the passages as sources, and returns the answer with its citations: which span of the text rests on which source. Nothing of the question or the answer is stored; a caller that holds a conversation sends the turns before as `history`.

```sh
curl -s -X POST "$PRISM_RAG_URL/rag/v1/answers" \
  -H "Authorization: Bearer $PRISM_RAG_API_KEY" -H 'Content-Type: application/json' \
  -d "{ \"question\": \"How long is annual leave?\", \"datasets\": [\"$DATASET\"] }"
# → { "text": "Annual leave is twenty-five days.", "citations": [ { "start": 0, "end": 33, "sources": [1] } ],
#     "sources": [ { "id": 1, "documentName": "handbook.pdf", "pages": [4], … } ], "completeness": { … }, … }
```

With `"stream": true` (and `curl -N`), the answer arrives as server-sent events: `retrieval.completed`, `content.delta`, `citations`, `answer.completed`. [Answers and citations](guide/answers-and-citations.md) describes them.

## 9. The same from code

The [quick-start samples](samples/README.md) do steps 6 to 8 in under 30 lines each. With the .NET client:

```csharp
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

using var client = PrismRagClient.Create(new PrismRagClientOptions
{
    BaseAddress = new Uri(Environment.GetEnvironmentVariable("PRISM_RAG_URL")!),
    ApiKey = Environment.GetEnvironmentVariable("PRISM_RAG_API_KEY"),
});

var uploaded = await client.Datasets.UploadFileAsync(datasetId, "handbook.pdf", new UploadOptions { AutoParse = true });
await client.Documents.WaitForIngestionAsync(datasetId, uploaded.Id!);

var datasets = new UntypedArray([new UntypedString(datasetId)]);
var found = await client.V1.Retrieval.PostAsync(new RetrievalRequest { Question = "How long is annual leave?", Datasets = datasets });
var answer = await client.V1.Answers.PostAsync(new AnswerHttpRequest { Question = "How long is annual leave?", Datasets = datasets });
Console.WriteLine(answer?.Text);
```

With the TypeScript client:

```ts
import { createPrismRag } from '@prismrag/client';

const prism = createPrismRag({ baseUrl: process.env.PRISM_RAG_URL, apiKey: process.env.PRISM_RAG_API_KEY });

const uploaded = await prism.datasets.upload(datasetId, file, 'handbook.pdf', { autoParse: true });
await prism.documents.waitForIngestion(datasetId, uploaded.id);

const { data: found } = await prism.api.POST('/rag/v1/retrieval', { body: { question: 'How long is annual leave?', datasets: [datasetId] } });

for await (const event of prism.answers.ask({ question: 'How long is annual leave?', datasets: [datasetId] })) {
  if (event.event === 'content.delta') process.stdout.write(event.data.text);
  if (event.event === 'answer.completed') console.log(event.data.citations, event.data.sources);
}
```

[APIs, clients and the CLI](guide/apis-sdks-and-cli.md) covers both clients, the Python client and `prism-rag`.

## Stop, start and remove

| To | Run |
|---|---|
| Stop, keeping everything | `docker compose -f deploy/compose/minimal/compose.yaml down` |
| Start again | the `up -d --wait` command of step 4 |
| Remove everything, data included | `docker compose -f deploy/compose/minimal/compose.yaml down -v` |

## When a step fails

| What you see | What to do |
|---|---|
| `port is already allocated` | Change `PRISM_RAG_HTTP_PORT` and `PRISM_RAG_PUBLIC_URL` in `.env` |
| `set PRISM_RAG_VERSION` | `.env` is missing: step 2 creates it |
| The application is not healthy | `docker compose -f deploy/compose/minimal/compose.yaml logs prismrag` says why; a missing secret file or a model connection the gateway cannot use names its setting. After changing `models.env`, run the command of step 4 again: Compose recreates the container with the new settings |
| `401` with `access.unauthenticated` | The `Authorization: Bearer` header is missing or the key is wrong or revoked |
| `422` `model.not_configured` when creating a dataset | No default embedding model: set `Prism__Gateway__Defaults__Embedding` in `models.env` (step 3), then run step 4 again |
| A document ends `failed` | `GET /rag/v1/datasets/{id}/ingestion-runs` names the stage and the error; most often the embedding model cannot be reached, or the outbound guard refused its private address |
| An answer fails with a `model.*` or `gateway.*` code | Prism Gateway's refusal, passed through: the chat model is not configured, unknown to its catalogue, or unreachable |

## Where to go next

- [Core concepts](getting-started/core-concepts.md) · [Templates and skills](guide/templates-and-skills.md) · [Retrieval strategies](guide/retrieval-strategies.md)
- [Embedding Prism-RAG in a host](guide/embedding-in-a-host.md), to run it inside your own ASP.NET Core application instead of a container
- [API and MCP reference](reference/api.md)
