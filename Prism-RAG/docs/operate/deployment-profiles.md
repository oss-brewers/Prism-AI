# Deployment profiles

**Level:** Beginner → Advanced · **Status:** Available — the Minimal Docker Compose profile (WP-4.12, release R1) and the first version of the Standard profile (WP-5.14, R2), with the container images they run; the Standard profile's remaining service profiles arrive with WP-8.11 (R4) and the Kubernetes assets with WP-9.7 (R3)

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
| Blob store | Local volume | Shared volume; S3-compatible storage with WP-9.6 and WP-8.11 | S3-compatible or Azure Blob |
| Queue, leases | PostgreSQL | PostgreSQL; NATS and Valkey profiles with WP-8.11 | NATS JetStream, RabbitMQ or Azure Service Bus; Redis/Valkey |
| Upper bound | ~1 M chunks | ~5 M chunks on PostgreSQL; more with Qdrant | 100 M chunks |
| Delivered as | [`deploy/compose/minimal`](../../deploy/compose/minimal) | [`deploy/compose/standard`](../../deploy/compose/standard) | Kubernetes manifests generated from `PrismRag.AppHost` (WP-9.7) |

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

`COMPOSE_PROFILES` in `.env` names the optional services: `layout` (the default of `.env.example`) and `qdrant`. Qdrant also needs `PRISMRAG_SEARCH_PROVIDER=qdrant`; the PostgreSQL store stays as the source of a [migration](database-and-migrations.md#move-the-search-store-to-qdrant) between stores. The other settings — worker roles, replicas and memory, ingestion concurrency, parser processes and their memory, the model pack — are described in [`.env.example`](../../deploy/compose/standard/.env.example).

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

### Run everything for development

The application model in [`AppHost.cs`](../../src/Hosts/PrismRag.AppHost/AppHost.cs) starts PostgreSQL, the migrator, the API host and the worker (each health-checked on `/health/ready`), and the web client's development server; `PrismRag:AppHost:Search=qdrant` adds Qdrant as the search store, and `PrismRag:AppHost:Web=false` leaves the web client out. From the solution root:

```powershell
dotnet run --project src/Hosts/PrismRag.AppHost
```

It runs the hosts in the `Development` environment, with an unencrypted key ring and plain HTTP: it is not a production deployment. See [Run it locally](../getting-started/run-locally.md).

### Split the worker by role

Run several workers with different roles, for example `PRISMRAG_WORKER_ROLES=ingestion` on one and `runs,channels` on another. Giving the worker `api` stops it with a `HostConfigurationException`. `GET /api/v1/system/info` lists a host's roles.

### Choose providers for a deployment

Outside `Development` nothing is preselected. Each required port needs a plugin listed in `PrismRag:Plugins:Load:Enabled` and a provider key in `PrismRag:Plugins:<Port>:Provider`; the Compose files list theirs. See [Configuration](configuration.md).

## Sizing

The Standard profile gives the worker a memory limit of `8g` by default (`PRISMRAG_WORKER_MEMORY`), each parser process 2 GiB (`PRISMRAG_PARSER_MEMORY_MB`), and PostgreSQL `shared_buffers` of `1GB` with `max_connections` `200`. These are starting figures: the performance targets are measured by WP-9.9 (R3), and per-profile sizing guides arrive with WP-9.7.

## Reference

| Item | Value |
|---|---|
| Role setting | `PrismRag:Host:Roles` — `api`, `ingestion`, `compilation`, `sync`, `runs`, `channels`, `scheduler`, `all` |
| Job queues | `PrismRag:Jobs:Queues:<queue>:Concurrency` — `ingestion`, `conversations` |
| Parser host | `PrismRag:ParserHost:PoolSize`, `MemoryLimitMegabytes`, `TimeLimit` |
| Layout models | `PrismRag:Plugins:Catalogue:layout.onnx:ModelsDirectory`, `Pack` |
| Images | `api`, `worker`, `migrator`, `cli` under `${PRISMRAG_IMAGE_PREFIX}` (`prismrag`); `sandbox-executor` with WP-9.7 |
| Compose folders | `deploy/compose/dev`, `minimal`, `standard`, `secrets` |
| Health check | `dotnet PrismRag.Api.dll --healthcheck`, `dotnet PrismRag.Worker.dll --healthcheck` |
| Build targets | `images` (`-Project` api, migrator, worker or cli), `deploy-assets` (WP-9.7) |

## Related

- [Run it locally](../getting-started/run-locally.md) · [Quick start](../quickstart.md)
- [Configuration](configuration.md) · [Database and migrations](database-and-migrations.md) · [Scaling and resilience](scaling-and-resilience.md)
- [Architecture: system overview](../architecture/system-overview.md)
- [Current status](../current-status.md)
- Design document 01, [sections 5, 8 and 9](../../../design/01-architecture-overview.md); design document 07, [section 10](../../../design/07-api-security-operations.md)
- [Docker Compose specification](../../../implementation/13-docker-compose.md)
