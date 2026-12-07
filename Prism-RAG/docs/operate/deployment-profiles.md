# Deployment profiles

**Level:** Beginner → Advanced · **Status:** Available — the Minimal Docker Compose profile (WP-4.12, release R1), the Standard profile (WP-5.14, R2; its remaining service profiles WP-8.11, R4), the container images they run, and the Kubernetes assets of the Scale profile (WP-9.7, R3); the per-profile guides are in [Deploying Prism-RAG](../deploy/README.md)

## In short

Prism-RAG is one build that runs as a few kinds of process: the API host, the worker, a migrator that runs once per upgrade, and a parser child process for native document processing. Which background work a process does is chosen by its *roles*, so the same images run as one container for a small team or as separately scaled services for a larger deployment. Three deployment profiles are designed — Minimal, Standard and Scale. Minimal and Standard are Docker Compose files under [`deploy/compose`](../../deploy/compose); Scale is the Kubernetes deployment of release R3. For development, the Aspire application model starts everything on one machine.

## Fundamentals

### The processes

| Process | Project | Image | What it does |
|---|---|---|---|
| API host | [`PrismRag.Api`](../../src/Hosts/PrismRag.Api) | `prismrag/api` | All inbound HTTP: the management API, authentication, the web client, health endpoints. May also run background roles |
| Worker | [`PrismRag.Worker`](../../src/Hosts/PrismRag.Worker) | `prismrag/worker` | Background roles only; serves no public HTTP (its web server exists for the health endpoints) |
| Migrator | [`PrismRag.Migrator`](../../src/Hosts/PrismRag.Migrator) | `prismrag/migrator` | Applies the database schema, records its version, exits |
| Parser host | [`PrismRag.ParserHost`](../../src/Hosts/PrismRag.ParserHost) | inside `api` and `worker` | A supervised child process of a host with the ingestion role, for PDF rendering, layout models and legacy Office files (WP-5.1) |
| CLI | [`PrismRag.Cli`](../../src/Hosts/PrismRag.Cli) (`prismrag`) | `prismrag/cli` | Administration and scripting against a deployment; one-off jobs such as installing a model pack |
| Application model | [`PrismRag.AppHost`](../../src/Hosts/PrismRag.AppHost) | — | Describes all of the above and their dependencies for .NET Aspire, for development |

The images are built with the SDK's container support on the chiselled ASP.NET runtime, run as the non-root user `app` (uid 1654), and carry the native libraries of their one platform only: `./build.ps1 images` builds all four for `linux-x64` (`PRISMRAG_IMAGE_PLATFORM` names another). A chiselled image has no shell, so the API host and the worker check their own health when run with `--healthcheck`.

PostgreSQL is the only mandatory external dependency: relational store, and by default also the search store, the job queue, the event bus and the leases. See [Database and migrations](database-and-migrations.md).

### Host roles

A role is a family of background work. The setting `PrismRag:Host:Roles` (environment variable `PrismRag__Host__Roles`) lists the roles of a process:

| Role | Work |
|---|---|
| `api` | Public HTTP. The API host always has it; the worker may not |
| `ingestion` | Ingestion runs: parse, chunk, embed, index |
| `compilation` | Knowledge compilation (Phase 7, R4) |
| `sync` | Connector synchronisation (Phase 8, R4) |
| `runs` | Detached and resumed agent runs, and the retention of their checkpoints |
| `channels` | Connections of chat channels (Phase 8, R4) |
| `scheduler` | Schedules and housekeeping that one instance at a time may do, guarded by leases |
| `all` | Every background role (everything except `api`) |

Defaults: without the setting, the API host serves HTTP only and the worker runs every background role. The jobs a host runs are chosen by a second setting: a host runs a job worker for each queue listed under `PrismRag:Jobs:Queues` (`ingestion`, `conversations`), with its concurrency; see [Scaling and resilience](scaling-and-resilience.md). The Compose profiles set both.

```mermaid
flowchart LR
    subgraph Minimal["Minimal: one container"]
        A1["PrismRag.Api<br/>roles: all"]
    end
    subgraph Standard["Standard: API and worker apart"]
        A2["PrismRag.Api<br/>roles: api"]
        W2["PrismRag.Worker ×n<br/>background roles"]
    end
    subgraph Scale["Scale: one deployment per role"]
        A3["PrismRag.Api ×n"]
        W3["worker: ingestion ×n"]
        W4["worker: runs, channels ×n"]
        W5["worker: scheduler ×2"]
    end
```

### The three profiles

The profiles come from design document 01, section 9.

| | **Minimal** | **Standard** | **Scale** |
|---|---|---|---|
| Purpose | Evaluation, small teams, edge | Departments, most production use | Large corpora, many workspaces |
| Application | 1 container (`PrismRag.Api`, roles = all) | `PrismRag.Api`, and `PrismRag.Worker` ×n | API and each worker role scaled independently on Kubernetes |
| Relational store | PostgreSQL | PostgreSQL | PostgreSQL HA with read replica |
| Search store | PostgreSQL (pgvector + full text) | PostgreSQL, or Qdrant (`qdrant` profile) | Qdrant, Elasticsearch, OpenSearch or Azure AI Search cluster |
| Layout models | — | Installed by the `layout` profile's job | Same |
| Blob store | Local volume | Shared volume, or S3-compatible storage (`s3` profile) | S3-compatible, Azure Blob or Google Cloud Storage |
| Queue, leases, cache | PostgreSQL | PostgreSQL; NATS JetStream (`nats` profile) and Valkey (`valkey` profile) | NATS JetStream, RabbitMQ or Azure Service Bus; Redis/Valkey |
| Upper bound | ~1 M chunks | ~5 M chunks on PostgreSQL; more with Qdrant | 100 M chunks |
| Delivered as | [`deploy/compose/minimal`](../../deploy/compose/minimal) | [`deploy/compose/standard`](../../deploy/compose/standard) | [`deploy/kubernetes`](../../deploy/kubernetes): Kustomize manifests (WP-9.7; [guide](../deploy/kubernetes.md)) |

## Tasks

### Run the Minimal profile

The [quick start](../quickstart.md) runs it; [its README](../../deploy/compose/minimal/README.md) lists the services and the everyday commands.

### Run the Standard profile

```powershell
./build.ps1 images                                                                # the images, from the source
dotnet run --project src/Hosts/PrismRag.Cli -- admin compose init deploy/compose  # the secrets, and each profile's .env
docker compose -f deploy/compose/standard/compose.yaml up -d --wait
```

| Service | Image | Does |
|---|---|---|
| `postgres` | `pgvector/pgvector:pg17` | The database |
| `volumes-init` | `busybox` | Gives the application's user the `blobs` and `models` volumes, then exits |
| `migrator` | `prismrag/migrator` | Applies the schema, then exits; the hosts start only after it succeeded |
| `api` | `prismrag/api` | The API and the web client on port 8080; role `api` only, so it parses nothing |
| `worker` | `prismrag/worker` | Every background role and the `ingestion` and `conversations` job queues, with its parser host processes; `PRISMRAG_WORKER_REPLICAS` copies |
| `model-pack` (profile `layout`) | `prismrag/cli` | `prismrag admin models install` into the `models` volume, before the worker starts |
| `qdrant` (profile `qdrant`) | `qdrant/qdrant` | The Qdrant search store |
| `objectstore` (profile `s3`) | `rustfs/rustfs` (`S3_IMAGE`) | An S3-compatible object store for the blobs; its own settings in `objectstore.env` |
| `valkey` (profile `valkey`) | `valkey/valkey` | The distributed cache, and the leases if asked |
| `nats` (profile `nats`) | `nats` (Alpine) | NATS JetStream: the job queue's transport (the jobs' rows stay in PostgreSQL) and the event bus |
| `sandbox-executor` (profile `sandbox`) | `prismrag/sandbox-executor` | Runs the code tools' Python and JavaScript, on the `sandbox` network, which has no route to the backend or the internet |
| `otel-collector`, `dashboard` (profile `observability`) | OpenTelemetry collector, Aspire dashboard | Receive the hosts' traces, metrics and logs; the dashboard on this machine's port 18888 only |
| `ollama` (profile `ollama`) | `ollama/ollama` | A local model server; add an Ollama provider with the base URL `http://ollama:11434` |

`COMPOSE_PROFILES` in `.env` names the optional services: `layout` (the default of `.env.example`), `qdrant`, `s3`, `valkey`, `nats`, `sandbox`, `observability` and `ollama`. A profile adds its service; a setting selects it:

| Profile | Settings in `.env` |
|---|---|
| `qdrant` | `PRISMRAG_SEARCH_PROVIDER=qdrant`; the PostgreSQL store stays as the source of a [migration](database-and-migrations.md#move-the-search-store-to-qdrant) between stores |
| `s3` | `PRISMRAG_BLOB_PROVIDER=s3`, and `PRISMRAG_S3_*` for another server; the secret key is `secrets/s3_secret_key`, which `admin compose init` makes and the server reads too. Blobs already on the volume move with `prismrag admin storage migrate --target s3 --wait` |
| `valkey` | `PRISMRAG_CACHE_PROVIDER=redis`, and `PRISMRAG_LEASE_PROVIDER=redis` for the leases |
| `nats` | `PRISMRAG_QUEUE_PROVIDER=nats` |
| `sandbox` | `PRISMRAG_SANDBOX_PROVIDER=remote`; build the image with `./build.ps1 images` |
| `observability` | `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317`; the dashboard asks for the sign-in token it prints in its log |
| `ollama` | none; add the provider in the web client |

A broker or a cache is enabled only when it is selected, so leave `PRISMRAG_QUEUE_PROVIDER` and `PRISMRAG_CACHE_PROVIDER` empty for PostgreSQL and the in-process caches. The other settings — worker roles, replicas and memory, ingestion concurrency, parser processes and their memory, the model pack — are described in [`.env.example`](../../deploy/compose/standard/.env.example).

The layout job downloads each file of the pack from its fixed source and checks it against its SHA-256; running it again downloads nothing. For a machine without internet access, copy the pack's folder there and run the job with `--bundle`:

```yaml
# compose.override.yaml
services:
  model-pack:
    command: ["admin", "models", "install", "c-balanced", "--dir", "/var/lib/prismrag/models", "--bundle", "/bundle"]
    volumes:
      - ./c-balanced:/bundle:ro
```

A dataset then reads PDFs with the layout-aware parser when its parser settings ask for it; see [Parsing and chunking](../guide/parsing-and-chunking.md#layout-aware-pdf).

### Put TLS in front

`compose.proxy.yaml` adds Caddy in front of the API: it terminates TLS for `PRISMRAG_DOMAIN` (with a certificate of its own authority unless `PRISMRAG_TLS` gives an ACME account's address), passes streamed answers on unbuffered, takes uploads up to 1 GiB and sets the `X-Forwarded-*` headers. The API then publishes no port, and trusts forwarded headers only from the proxy's `edge` network (`PRISMRAG_EDGE_SUBNET`, `172.31.250.0/24` by default), through `PrismRag:ForwardedHeaders:KnownNetworks`.

```powershell
docker compose -f deploy/compose/standard/compose.yaml -f deploy/compose/standard/compose.proxy.yaml up -d --wait
```

Set `PRISMRAG_PUBLIC_URL` to `https://<domain>` and `PRISMRAG_ALLOW_PLAIN_HTTP` to `false`.

### Run everything for development

The application model in [`AppHost.cs`](../../src/Hosts/PrismRag.AppHost/AppHost.cs) starts PostgreSQL, the migrator, the API host and the worker (each health-checked on `/health/ready`), and the web client's development server; `PrismRag:AppHost:Search=qdrant` adds Qdrant as the search store, `PrismRag:AppHost:Storage=s3`, `Queue=nats` and `Cache=valkey` add the scale-out providers in containers, and `PrismRag:AppHost:Web=false` leaves the web client out. From the solution root:

```powershell
dotnet run --project src/Hosts/PrismRag.AppHost
```

It runs the hosts in the `Development` environment, with an unencrypted key ring and plain HTTP: it is not a production deployment. See [Run it locally](../getting-started/run-locally.md).

### Split the worker by role

Run several workers with different roles, for example `PRISMRAG_WORKER_ROLES=ingestion` on one and `runs,channels` on another. Giving the worker `api` stops it with a `HostConfigurationException`. `GET /api/v1/system/info` lists a host's roles.

### Choose providers for a deployment

Outside `Development` nothing is preselected. Each required port needs a plugin listed in `PrismRag:Plugins:Load:Enabled` and a provider key in `PrismRag:Plugins:<Port>:Provider`; the Compose files list theirs. See [Configuration](configuration.md).

## Sizing

The Standard profile gives the worker a memory limit of `8g` by default (`PRISMRAG_WORKER_MEMORY`), each parser process 2 GiB (`PRISMRAG_PARSER_MEMORY_MB`), and PostgreSQL `shared_buffers` of `1GB` with `max_connections` `200`. These are starting figures: the load and soak suites measure the performance targets ([Performance, load, soak and chaos](performance.md)), and per-profile sizing guides arrive with WP-9.7.

Webhooks, those of agents and those of chat channels, are limited to `ratelimit.webhook_per_minute` requests a minute per webhook path and client address (120 by default), and a request over the limit is answered `429`. A chat platform sends a channel's messages from a few addresses, so a channel that takes bursts of more than about two messages a second needs the setting raised under `/api/v1/admin/settings`; the R4 fan-in scenario of 1,000 conversations runs with it at 2,000.

## Reference

| Item | Value |
|---|---|
| Role setting | `PrismRag:Host:Roles` — `api`, `ingestion`, `compilation`, `sync`, `runs`, `channels`, `scheduler`, `all` |
| Job queues | `PrismRag:Jobs:Queues:<queue>:Concurrency` — `ingestion`, `conversations` |
| Parser host | `PrismRag:ParserHost:PoolSize`, `MemoryLimitMegabytes`, `TimeLimit` |
| Layout models | `PrismRag:Plugins:Catalogue:layout.onnx:ModelsDirectory`, `Pack` |
| Images | `api`, `worker`, `migrator`, `cli` and `sandbox-executor` under `${PRISMRAG_IMAGE_PREFIX}` (`prismrag`), built by `./build.ps1 images` |
| Compose folders | `deploy/compose/dev`, `minimal`, `standard`, `secrets` |
| Health check | `dotnet PrismRag.Api.dll --healthcheck`, `dotnet PrismRag.Worker.dll --healthcheck` |
| Build targets | `images` (`-Project` api, migrator, worker, cli or sandbox-executor; `PRISMRAG_IMAGE_PLATFORMS` for both architectures), `deploy-assets` (WP-9.7) |

## Related

- [Run it locally](../getting-started/run-locally.md) · [Quick start](../quickstart.md)
- [Configuration](configuration.md) · [Database and migrations](database-and-migrations.md) · [Scaling and resilience](scaling-and-resilience.md)
- [Architecture: system overview](../architecture/system-overview.md)
- [Current status](../current-status.md)
- Design document 01, [sections 5, 8 and 9](../../../design/01-architecture-overview.md); design document 07, [section 10](../../../design/07-api-security-operations.md)
- [Docker Compose specification](../../../implementation/13-docker-compose.md)
