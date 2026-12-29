# Deployment profiles

**Level:** Beginner → Advanced · **Status:** Available — the Minimal and Standard Docker Compose profiles and the Kubernetes assets of the Scale profile, under [`deploy/`](../../deploy); the per-profile guides are in [Deploying Prism-RAG](../deploy/README.md)

## In short

Prism-RAG is one build that runs as a few kinds of process: the API host, the worker, a migrator that runs once per
upgrade, and a parser child process for native document processing. Which background work a process does is chosen by
its *roles*, so the same images run as one container for a small team or as separately scaled services for a larger
deployment. Three deployment profiles exist — Minimal, Standard and Scale. Minimal and Standard are Docker Compose files
under [`deploy/compose`](../../deploy/compose); Scale is the Kubernetes deployment under
[`deploy/kubernetes`](../../deploy/kubernetes). Prism-RAG can also run inside another .NET host, beside the other
components of the suite ([Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)).

PostgreSQL is the only mandatory dependency: the relational store, and by default the search store (`pgvector` and full
text), the job queue, the event bus and the leases. Models come from Prism Gateway, which Prism-RAG carries in process; a
deployment gives it the connections to the model providers ([Models through Prism Gateway](../guide/models-through-prism-gateway.md)).

## Fundamentals

### The processes

| Process | Project | Image | What it does |
|---|---|---|---|
| API host | [`PrismRag.Api`](../../src/Hosts/PrismRag.Api) | `prism-rag` | All inbound HTTP: the REST API under `/rag/v1`, the MCP server at `/mcp`, event streams, uploads, the API description at `/openapi/v1.json` and its reference at `/scalar`, the health endpoints. May also run background roles |
| Worker | [`PrismRag.Worker`](../../src/Hosts/PrismRag.Worker) | `prism-rag-parser` | Background roles only; its web server exists for the health endpoints |
| Migrator | [`PrismRag.Migrator`](../../src/Hosts/PrismRag.Migrator) | `prism-rag-migrator` | Applies the schema, records its version, upserts the built-in templates and skills, and exits; with `--bootstrap <tenant>`, makes the tenant's first API key |
| Parser host | [`PrismRag.ParserHost`](../../src/Hosts/PrismRag.ParserHost) | inside `prism-rag` and `prism-rag-parser` | A supervised child process of a host with the ingestion role, for PDF rendering, layout models and legacy Office files |
| CLI | [`PrismRag.Cli`](../../src/Hosts/PrismRag.Cli) (`prism-rag`) | `prism-rag-cli` | Administration and scripting against a deployment; one-off jobs such as installing a model pack |

The images are built with the SDK's container support on the chiselled ASP.NET runtime, run as the non-root user `app`
(uid 1654), and carry the native libraries of their one platform only: `./build.ps1 images` builds the four for
`linux-x64` (`PRISM_RAG_IMAGE_PLATFORMS` names others). The deployment files take them as
`${PRISM_RAG_IMAGE_PREFIX:-ghcr.io/oss-brewers}/<image>:${PRISM_RAG_VERSION}` ([Images](../deploy/images.md)). A chiselled image has no shell, so the API host and the worker
check their own health when run with `--healthcheck`. The API image serves no web client: the experience is Prism AI
Studio's.

### Host roles

A role is a family of background work. The setting `Prism:Rag:Host:Roles` (environment variable
`Prism__Rag__Host__Roles`) lists the roles of a process:

| Role | Work |
|---|---|
| `api` | Public HTTP: the routes, the MCP server, the event relay that feeds open streams, the outbox dispatcher. The API host always has it; the worker may not |
| `ingestion` | Job workers for the queues `ingestion` and `memory`, and the parser host pool |
| `compilation` | The compilation scheduler: trees, page indexes, the graph, communities and their reports |
| `sync` | Job workers for the queue `connectors`: data-source synchronisation and pruning |
| `scheduler` | Housekeeping that one instance at a time does, guarded by leases: the sync scheduler, the blob collector, cache eviction, retention, partitions, quarantine expiry, template maintenance, the quota measure |
| `all` | Every role a host may have |

Without the setting, the API host serves HTTP only and the worker runs every background role. The jobs a host runs are
chosen by a second setting: a host runs a job worker for each queue listed under `Prism:Rag:Jobs:Queues` (`ingestion`,
`memory`, `connectors`, `webhooks`), with its concurrency; see [Scaling and resilience](scaling-and-resilience.md). The
Compose files and the Kubernetes manifests set both. The roles `runs` and `channels` of the platform are gone.

### The three profiles

| | **Minimal** | **Standard** | **Scale** |
|---|---|---|---|
| Purpose | Evaluation, small teams, edge | Departments, most production use | Large corpora, many tenants |
| Application | 1 container (`PrismRag.Api`, roles = all) | `PrismRag.Api` (role `api`), and `PrismRag.Worker` ×n | API and each group of worker roles scaled on their own on Kubernetes |
| Relational store | PostgreSQL | PostgreSQL | PostgreSQL, managed or highly available |
| Search store | PostgreSQL (`pgvector` and full text) | PostgreSQL, or Qdrant (`qdrant` profile) | Qdrant, Elasticsearch, OpenSearch or Azure AI Search cluster |
| Layout models | — | Installed by the `layout` profile's job | Installed by the `layout` component |
| Blob store | Local volume | Shared volume, or S3-compatible storage (`s3` profile) | S3-compatible, Azure Blob or Google Cloud Storage |
| Queue, leases, cache | PostgreSQL | PostgreSQL; NATS JetStream (`nats` profile) and Valkey (`valkey` profile) | NATS JetStream, RabbitMQ or Azure Service Bus; Redis or Valkey |
| Models | Prism Gateway, in process | The same | The same |
| Upper bound | ~1 M chunks | ~5 M chunks on PostgreSQL; more with Qdrant | 100 M chunks (designed; see [Large-scale validation](scale-validation.md)) |
| Delivered as | [`deploy/compose/minimal`](../../deploy/compose/minimal) | [`deploy/compose/standard`](../../deploy/compose/standard) | [`deploy/kubernetes`](../../deploy/kubernetes) ([guide](../deploy/kubernetes.md)) |

## Tasks

### Run the Minimal profile

The [quick start](../quickstart.md) runs it, and the [Minimal profile](../deploy/minimal.md) guide describes its
services. In short:

```powershell
./build.ps1 images                                                                  # the images, from the source
dotnet run --project src/Hosts/PrismRag.Cli -- admin compose init deploy/compose    # the secrets, and each profile's .env
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
```

Then give Prism Gateway a model connection, in `deploy/compose/minimal/models.env` copied from `models.env.example`
([Models through Prism Gateway](../guide/models-through-prism-gateway.md)), and make the tenant's first API key ([Database and migrations](database-and-migrations.md#make-the-first-api-key)).

### Run the Standard profile

```powershell
docker compose -f deploy/compose/standard/compose.yaml up -d --wait
```

| Service | Image | Does |
|---|---|---|
| `postgres` | `pgvector/pgvector:pg17` | The database |
| `volumes-init` | `busybox` | Gives the application's user the `blobs` and `models` volumes, then exits |
| `migrator` | `prism-rag-migrator` | Applies the schema, then exits; the hosts start only after it succeeded |
| `api` | `prism-rag` | The API and the MCP server on port 8080; role `api` only, so it parses nothing |
| `worker` | `prism-rag-parser` | The roles `ingestion`, `compilation`, `sync` and `scheduler` (`PRISM_RAG_WORKER_ROLES`) and the `ingestion`, `memory`, `connectors` and `webhooks` queues, with its parser host processes; `PRISM_RAG_WORKER_REPLICAS` copies |
| `model-pack` (profile `layout`) | `prism-rag-cli` | `prism-rag admin models install` into the `models` volume, before the worker starts |
| `qdrant` (profile `qdrant`) | `qdrant/qdrant` | The Qdrant search store |
| `objectstore` (profile `s3`) | `rustfs/rustfs` (`S3_IMAGE`) | An S3-compatible object store for the blobs; its own settings in `objectstore.env` |
| `valkey` (profile `valkey`) | `valkey/valkey` | The distributed cache, and the leases if asked |
| `nats` (profile `nats`) | `nats` (Alpine) | NATS JetStream: the job queue's transport (the jobs' rows stay in PostgreSQL) and the event bus |
| `otel-collector`, `dashboard` (profile `observability`) | OpenTelemetry collector, Aspire dashboard | Receive the hosts' traces, metrics and logs; the dashboard on this machine's port 18888 only |

`COMPOSE_PROFILES` in `.env` names the optional services: `layout` (the default of `.env.example`), `qdrant`, `s3`,
`valkey`, `nats` and `observability`. A profile adds its service; a setting selects it:

| Profile | Settings in `.env` |
|---|---|
| `qdrant` | `PRISM_RAG_SEARCH_PROVIDER=qdrant`; the PostgreSQL store stays as the source of a [migration](database-and-migrations.md#move-the-search-store-to-qdrant) between stores |
| `s3` | `PRISM_RAG_BLOB_PROVIDER=s3`, and `PRISM_RAG_S3_*` for another server; the secret key is `secrets/s3_secret_key`, which `admin compose init` makes and the server reads too. Blobs already on the volume move with `prism-rag admin storage migrate --target s3 --wait` |
| `valkey` | `PRISM_RAG_CACHE_PROVIDER=redis`, and `PRISM_RAG_LEASE_PROVIDER=redis` for the leases |
| `nats` | `PRISM_RAG_QUEUE_PROVIDER=nats` |
| `observability` | `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317`; the dashboard asks for the sign-in token it prints in its log |

A broker or a cache is enabled only when it is selected, so leave `PRISM_RAG_QUEUE_PROVIDER` and
`PRISM_RAG_CACHE_PROVIDER` empty for PostgreSQL and the in-process caches. The other settings — worker roles, replicas
and memory, ingestion concurrency, parser processes and their memory, the model pack, the issuer of the access tokens —
are described in [`.env.example`](../../deploy/compose/standard/.env.example). Prism Gateway's connections and default
models go in `models.env`, copied from [`models.env.example`](../../deploy/compose/standard/models.env.example), which the
API and the worker both read; a model server of your own, such as Ollama, is one of those connections (a plain-HTTP
endpoint needs `AllowInsecureTransport=true`).

The layout job downloads each file of the pack from its fixed source and checks it against its SHA-256; running it again
downloads nothing. For a machine without internet access, see [Air-gapped deployment](../deploy/air-gapped.md).

### Put TLS in front

`compose.proxy.yaml` adds Caddy in front of the API: it terminates TLS for `PRISM_RAG_DOMAIN`, passes streamed answers on
unbuffered, takes uploads up to 1 GiB and sets the `X-Forwarded-*` headers. See
[TLS and reverse proxy](../deploy/tls-and-reverse-proxy.md).

### Run the hosts for development

`deploy/compose/dev` starts PostgreSQL (and, by profile, Qdrant, Valkey and NATS) on loopback ports for hosts run from
an IDE or with `dotnet run`; see [Run it locally](../getting-started/run-locally.md). The platform's Aspire application
model was removed with the re-scope. The low-level design plans a new one for the four hosts; C7.3 did not build it,
because the hosting packages it needs are not pinned, and it waits on the owner.

### Split the worker by role

Run several workers with different roles, for example `PRISM_RAG_WORKER_ROLES=ingestion` on one and
`compilation,sync,scheduler` on another, as the Kubernetes base does. Giving the worker `api` stops it with a
`HostConfigurationException`. `GET /rag/v1/system/info` lists a host's roles.

### Choose providers for a deployment

Outside `Development` nothing is preselected. Each required port needs a plugin listed in
`Prism:Rag:Plugins:Load:Enabled` and a provider key in `Prism:Rag:Plugins:<Port>:Provider`; the Compose files list
theirs. See [Configuration](configuration.md).

### Run Prism-RAG inside another host

A .NET host of the suite registers Prism-RAG with `AddPrismRag`, adds its pipeline with `UsePrismRag` and maps the route
groups it wants with `MapPrismRag`; the background roles then run in that host as they would in the API host. The host
supplies what it has (its own authentication, an audit sink, an agentic retriever, a skill script runner). See
[Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md).

## Reference

| Item | Value |
|---|---|
| Role setting | `Prism:Rag:Host:Roles` — `api`, `ingestion`, `compilation`, `sync`, `scheduler`, `all` |
| Job queues | `Prism:Rag:Jobs:Queues:<queue>:Concurrency` — `ingestion`, `memory`, `connectors`, `webhooks` |
| Parser host | `Prism:Rag:ParserHost:PoolSize`, `MemoryLimitMegabytes`, `TimeLimit` |
| Layout models | `Prism:Rag:Plugins:Catalogue:layout.onnx:ModelsDirectory`, `Pack` |
| Images | `prism-rag`, `prism-rag-parser`, `prism-rag-migrator` and `prism-rag-cli` under `${PRISM_RAG_IMAGE_PREFIX}` (`ghcr.io/oss-brewers`), tagged `${PRISM_RAG_VERSION}`, built by `./build.ps1 images` |
| Compose folders | `deploy/compose/dev`, `minimal`, `standard`, `secrets` |
| Health check | `dotnet PrismRag.Api.dll --healthcheck`, `dotnet PrismRag.Worker.dll --healthcheck` |
| Build targets | `images` (`-Project` and an image's name, such as `prism-rag-migrator`; `PRISM_RAG_IMAGE_PLATFORMS` for both architectures), `deploy-assets` |

## Related

- [Run it locally](../getting-started/run-locally.md) · [Quick start](../quickstart.md)
- [Configuration](configuration.md) · [Database and migrations](database-and-migrations.md) · [Scaling and resilience](scaling-and-resilience.md)
- [Architecture](../architecture/README.md)
- Low-level design [L11, sections 3 and 7](../../../design/low-level-design/L11-hosting-and-operations.md); [the architecture's deployment view](../../../design/architecture/prism-rag-architecture.md)
