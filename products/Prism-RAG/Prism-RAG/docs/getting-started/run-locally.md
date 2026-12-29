# Run it locally

**Level:** Beginner → Intermediate · **Status:** Works with the hosts run by `dotnet run` against PostgreSQL in a container. The application host that started everything with one command was removed with the web client in C3.6; the low-level design plans a new one for the four hosts, which waits on the owner (its hosting packages are not pinned)

## In short

For development, run PostgreSQL in a container and the Prism-RAG hosts from the source: the migrator once, then the API host, which runs every background role too. Then make the first API key and call the API. For a container deployment and a first cited answer, follow the [quick start](../quickstart.md) instead; for running Prism-RAG inside your own application, see [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md).

## What you need

| Tool | Version | Why |
|---|---|---|
| **.NET SDK** | 11.0.100 or a later feature band (`global.json`, `rollForward: latestFeature`) | Builds and runs everything |
| **A container runtime** | Docker Desktop, Docker Engine or Podman, running | PostgreSQL with `pgvector`; the component tests use containers too |
| **Node.js and npm** | Node.js 22 or later | The TypeScript client and its checks |
| **PowerShell** | 7 or later | `build.ps1`; on Linux and macOS, `build.sh` calls the same targets |
| **A model endpoint** | Ollama, an OpenAI-compatible endpoint or a cloud provider | Embeddings and answers, through Prism Gateway |

The build restores its .NET tools from a local manifest; nothing else needs installing globally. The packages of Prism Gateway come from the suite's own feed (`build/gateway-feed.ps1`; see [Building and testing](../contributing/building-and-testing.md)).

## 1. Get the source and restore

```powershell
git clone https://github.com/oss-brewers/Prism-AI.git
cd Prism-AI/products/Prism-RAG/Prism-RAG
./build.ps1 restore
```

`products/Prism-RAG/Prism-RAG` is the **solution root**; every command on this page runs from there. `restore` restores NuGet packages in locked mode, the local tools, and runs a clean `npm ci` (the slow part). `./build.ps1` with no argument lists every target.

## 2. Start PostgreSQL

```powershell
Copy-Item deploy/compose/dev/.env.example deploy/compose/dev/.env    # then set DEV_POSTGRES_PASSWORD in it
docker compose -f deploy/compose/dev/compose.yaml up -d --wait
```

This starts PostgreSQL 17 with `pgvector` on `127.0.0.1:5432`, database `prismrag`, owner `prism_rag_owner`. Point the hosts at it:

```powershell
$env:ConnectionStrings__prismrag = "Host=localhost;Database=prismrag;Username=prism_rag_owner;Password=<DEV_POSTGRES_PASSWORD>"
```

## 3. Migrate, and make the first key

```powershell
dotnet run --project src/Hosts/PrismRag.Migrator
dotnet run --project src/Hosts/PrismRag.Migrator -- --bootstrap dev
# Bootstrap key: prk_...
```

The migrator applies the schema and exits; with `--bootstrap <tenant>` it also makes that tenant's first API key and prints it once. Keep it: it carries every scope, so it both administers the tenant `dev` and works in it, making datasets and asking for answers.

## 4. Name a model endpoint

Prism-RAG obtains every model from Prism Gateway, which it runs in process. For Ollama on this machine:

```powershell
$env:Prism__Gateway__Connections__ollama__Endpoint = 'http://localhost:11434/'
$env:Prism__Gateway__Connections__ollama__AllowInsecureTransport = 'true'
$env:Prism__Gateway__Defaults__Chat = 'ollama/llama3.2'
$env:Prism__Gateway__Defaults__Embedding = 'ollama/nomic-embed-text'
```

`localhost` is already allowed by the API host's development settings; another private host must be added to `Prism:Rag:Http:Outbound:AllowedHosts`. See [Models through Prism Gateway](../guide/models-through-prism-gateway.md).

## 5. Start the API host

```powershell
dotnet run --project src/Hosts/PrismRag.Api
```

In the `Development` environment the host reads `appsettings.Development.json`, which loads the PostgreSQL search store, queue, event bus and leases, the file-system blob store, the parsers, chunkers, enrichers, compilers and connectors, and keeps blobs under the solution's `artifacts/`. It serves the API under `/rag/v1`, the MCP server at `/mcp`, the description at `/openapi/v1.json` with reference pages at `/scalar`, and health at `/health/live` and `/health/ready`. Its launch settings serve it at `http://localhost:8080` in the `Development` environment. It runs every role (`api`, `ingestion`, `compilation`, `sync`, `scheduler`) unless `Prism:Rag:Host:Roles` names fewer; `PrismRag.Worker` runs the background roles in a process of its own.

## 6. Try it

```powershell
$env:PRISM_RAG_URL = 'http://localhost:8080'
$env:PRISM_RAG_API_KEY = 'prk_...'
curl -s "$env:PRISM_RAG_URL/rag/v1/whoami" -H "Authorization: Bearer $env:PRISM_RAG_API_KEY"
```

Then follow steps 6 to 8 of the [quick start](../quickstart.md): create a dataset, upload a document, retrieve, and ask for an answer. With the command-line tool:

```powershell
$env:PRISM_RAG_API_KEY | dotnet run --project src/Hosts/PrismRag.Cli -- auth login --server $env:PRISM_RAG_URL --api-key-stdin
dotnet run --project src/Hosts/PrismRag.Cli -- dataset create --name Handbook
dotnet run --project src/Hosts/PrismRag.Cli -- document upload Handbook ./handbook.pdf --wait
dotnet run --project src/Hosts/PrismRag.Cli -- retrieve "How long is annual leave?" --dataset Handbook
```

## Run the tests

```powershell
./build.ps1 verify          # format, lint, build with warnings as errors, contract checks
./build.ps1 test-unit       # the unit tests with coverage, then the TypeScript client's tests
./build.ps1 test-unit -Project PrismRag.Retrieval.Tests
```

The component tests (`./build.ps1 test-component`) start PostgreSQL in containers. [Building and testing](../contributing/building-and-testing.md) lists every target.

## When something goes wrong

| Symptom | Cause and fix |
|---|---|
| A host refuses to start: the schema is older than it needs | Run the migrator (step 3) |
| A host refuses to start: "No way to authenticate a caller" | API keys are off and no issuer is configured: allow keys (`Prism:Rag:Access:AllowApiKeys`, on by default) or configure `Prism:Rag:Access:Issuers` |
| A host refuses to start naming a plugin or a port | The plugin is not loaded, or a port names a provider that is not: the message names the key |
| `401 access.unauthenticated` | The `Authorization: Bearer` header is missing, or the key is wrong or revoked |
| `422 model.not_configured` | No default model of the kind: step 4 |
| A document fails at `embed` | The embedding model cannot be reached, or its private address is not allowed |

## Related

- [Quick start](../quickstart.md) · [Core concepts](core-concepts.md) · [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md) · [Configuration](../operate/configuration.md) · [Contributing](../contributing/README.md)
