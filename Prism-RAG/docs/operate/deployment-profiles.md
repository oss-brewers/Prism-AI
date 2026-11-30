# Deployment profiles

**Level:** Beginner → Advanced · **Status:** Partly available — host roles and the Aspire application model for local development exist; the Docker Compose profiles arrive with WP-4.12 (release R1), WP-5.14 (R2) and WP-8.11 (R4), and container images and the Kubernetes assets with WP-4.12 and WP-9.7 (R3)

## In short

Prism-RAG is one build that runs as a few kinds of process: the API host, the worker, a migrator that runs once per upgrade, and (later) a parser child process. Which background work a process does is chosen by its *roles*, so the same images can run as one container for a small team or as many independently scaled services for a large deployment. Three deployment profiles are designed — Minimal, Standard and Scale — but today the only way to run the system is the Aspire application model on a development machine. There is no production deployment yet: the first one, the Minimal Docker Compose profile, arrives with release R1.

## Fundamentals

### The processes

| Process | Project | What it does | Exists today |
|---|---|---|---|
| API host | [`PrismRag.Api`](../../src/Hosts/PrismRag.Api) | All inbound HTTP: the management API, authentication, the web client (in a published build), health endpoints. May also run background roles | Yes |
| Worker | [`PrismRag.Worker`](../../src/Hosts/PrismRag.Worker) | Background roles only; serves no public HTTP (its web server exists for the health endpoints) | Yes, with the job worker framework; the role services arrive with their work packages |
| Migrator | [`PrismRag.Migrator`](../../src/Hosts/PrismRag.Migrator) | Applies the database schema, records its version, exits | Yes |
| Parser host | [`PrismRag.ParserHost`](../../src/Hosts/PrismRag.ParserHost) | A supervised child process of the worker for native document processing | Placeholder: it exits with code 64 (not implemented). Its protocol arrives with WP-5.1 (R2) |
| CLI | [`PrismRag.Cli`](../../src/Hosts/PrismRag.Cli) (`prismrag`) | Administration and scripting against a deployment | Yes: `auth`, `workspace`, `key`, `admin` |
| Application model | [`PrismRag.AppHost`](../../src/Hosts/PrismRag.AppHost) | Describes all of the above and their dependencies for .NET Aspire | Yes, for local development |

PostgreSQL is the only mandatory external dependency: relational store, and by default also the search store, the job queue, the event bus and the leases. See [Database and migrations](database-and-migrations.md).

### Host roles

A role is a family of background work. The setting `PrismRag:Host:Roles` (environment variable `PrismRag__Host__Roles`) lists the roles of a process:

| Role | Work | Arrives with |
|---|---|---|
| `api` | Public HTTP. The API host always has it; the worker may not | Available |
| `ingestion` | Ingestion runs: parse, chunk, embed, index | Phase 3 (R1) |
| `compilation` | Knowledge compilation | Phase 7 (R4) |
| `sync` | Connector synchronisation | Phase 8 (R4) |
| `runs` | Detached and resumed agent runs | Phase 6 (R3) |
| `channels` | Connections of chat channels | Phase 8 (R4) |
| `scheduler` | Schedules and housekeeping that one instance at a time may do, guarded by leases | Later phases |
| `all` | Every background role (everything except `api`) | Available as a value |

Defaults: without the setting, the API host serves HTTP only and the worker runs every background role.

```mermaid
flowchart LR
    subgraph Minimal["Minimal: one container"]
        A1["PrismRag.Api<br/>roles: all"]
    end
    subgraph Standard["Standard: API and worker apart"]
        A2["PrismRag.Api ×2<br/>roles: api"]
        W2["PrismRag.Worker ×2<br/>background roles"]
    end
    subgraph Scale["Scale: one deployment per role"]
        A3["PrismRag.Api ×n"]
        W3["worker: ingestion ×n"]
        W4["worker: runs, channels ×n"]
        W5["worker: scheduler ×2"]
    end
```

**What roles control today.** The role gate is in place, and an unknown role stops the host. No role registers background services of its own yet, because the work packages that bring ingestion, runs, sync and the rest have not started. The job worker that exists is switched on by a different setting: a host runs a job worker for each queue listed under `PrismRag:Jobs:Queues` (see [Scaling and resilience](scaling-and-resilience.md)). The design ties concurrency to roles with `PrismRag:Host:Concurrency:<role>`; that key does not exist in code.

### The three profiles (as designed)

The profiles come from design document 01, section 9.

| | **Minimal** | **Standard** | **Scale** |
|---|---|---|---|
| Purpose | Evaluation, small teams, edge | Departments, most production use | Large corpora, many workspaces |
| Application | 1 container (`PrismRag.Api`, roles = all) | `PrismRag.Api` ×2, `PrismRag.Worker` ×2 | API and each worker role scaled independently on Kubernetes |
| Relational store | PostgreSQL | PostgreSQL (managed or HA) | PostgreSQL HA with read replica |
| Search store | PostgreSQL (pgvector + full text) | PostgreSQL, or Qdrant / Elasticsearch | Qdrant, Elasticsearch, OpenSearch or Azure AI Search cluster |
| Blob store | Local volume | S3-compatible or Azure Blob | Same |
| Queue | PostgreSQL | PostgreSQL | NATS JetStream, RabbitMQ or Azure Service Bus |
| Cache and leases | In-process + PostgreSQL | Redis/Valkey | Redis/Valkey cluster |
| Sandbox | Optional | Container sandbox | Remote executor pool |
| Upper bound | ~1 M chunks | ~5 M chunks on PostgreSQL; more with a specialised store | 100 M chunks |
| Delivered as | Docker Compose, `deploy/compose/minimal` | Docker Compose, `deploy/compose/standard` with optional service profiles | Kubernetes manifests generated from `PrismRag.AppHost` |
| Arrives with | WP-4.12 (R1) | WP-5.14 (R2); the remaining service profiles WP-8.11 (R4) | WP-9.7 (R3) |

Of the plugins those columns name, only three exist today: the PostgreSQL queue, bus and leases (`queue.postgres`), the file-system blob store (`storage.filesystem`) and the Data Protection secret store (`secrets.dataprotection`). The PostgreSQL search plugin arrives with WP-3.3 (R1); the Qdrant search plugin (`search.qdrant`) is available (WP-5.13, R2), with the Compose profile that runs Qdrant in WP-5.14; object storage, cache and broker plugins with WP-9.6 (R3).

## What you can run today: the Aspire application model

The application model in [`AppHost.cs`](../../src/Hosts/PrismRag.AppHost/AppHost.cs) starts, in order:

1. **`postgres`** — a PostgreSQL container from the image `pgvector/pgvector:pg17`, with a database `prismrag`.
2. **`migrator`** — waits for the database, applies every migration and exits.
3. **`api`** and **`worker`** — wait for the migrator to *complete*, then start; each is health-checked on `/health/ready`. Both get the connection string, the PostgreSQL queue and secret-store connection strings, and one shared blob directory under the solution's git-ignored `artifacts/dev/blobs`.
4. **`web`** — the web client's Vite development server, which proxies API paths to the API host. `PrismRag:AppHost:Web=false` leaves it out.

The hosts run in the `Development` environment with the plugins of their `appsettings.Development.json`: `queue.postgres`, `storage.filesystem`, `secrets.dataprotection`, and the in-memory test plugin for the search index and the sandbox. The secret store's key ring is not encrypted in development.

To start it you need the .NET SDK and a running Docker-compatible container runtime; the details are in [Run it locally](../getting-started/run-locally.md). From the solution root:

```powershell
dotnet run --project src/Hosts/PrismRag.AppHost
```

The command prints the address of the Aspire dashboard, which shows every resource, its logs, traces and metrics; see [Monitoring and health](monitoring-and-health.md).

**This is not a production deployment.** It uses an in-memory search index, an unencrypted key ring, plain HTTP and a development container.

## Why there is no production deployment yet

- **No search store.** `SearchIndex` is a port every host requires. The only provider today is the in-memory one of the test toolkit, which keeps nothing across restarts. The PostgreSQL search plugin is WP-3.3.
- **No images.** `./build.ps1 images` is listed as missing; it arrives with WP-4.12. The `deploy/` folder does not exist yet.
- **No Compose files.** `deploy/compose/dev`, `minimal` and `standard` are specified in [document 13](../../../implementation/13-docker-compose.md) and delivered by WP-4.12, WP-5.14 and WP-8.11.
- **No health-check argument.** The Compose files call `PrismRag.Api.dll --healthcheck`, because the chiselled base image has no shell or HTTP client; that argument arrives with WP-4.12.
- **No shared web key ring.** See [Security hardening](security-hardening.md): the API host's own Data Protection keys are not yet shared between hosts.

You *can* publish and run the hosts yourself (`dotnet publish src/Hosts/PrismRag.Api` builds the web client into `wwwroot/`), but you would be assembling an unsupported deployment from parts.

## Tasks

### Run the API host with every background role

In the Minimal profile the API host does everything:

```powershell
$env:PrismRag__Host__Roles = 'all'
```

The API host always keeps `api` as well. Check the result with `GET /api/v1/system/info`, which lists the host's roles.

### Split the worker by role

Run several worker processes with different roles, for example `PrismRag__Host__Roles=ingestion` on one and `PrismRag__Host__Roles=runs,channels` on another. A list in JSON works too: `"Roles": ["runs", "channels"]`. Giving the worker `api` stops it with a `HostConfigurationException`.

### Choose providers for a deployment

Outside `Development` nothing is preselected. Each required port needs a plugin listed in `PrismRag:Plugins:Load:Enabled` and a provider key in `PrismRag:Plugins:<Port>:Provider`; see [Configuration](configuration.md).

## Sizing

The design states capacity per profile (the "upper bound" row above) and per-container signals for scaling (see [Scaling and resilience](scaling-and-resilience.md)). The Compose specification gives the worker a memory limit of `8g` by default (`PRISMRAG_WORKER_MEMORY`) and PostgreSQL `shared_buffers` of `1GB` with `max_connections` `200`. These are design figures: the performance targets are measured by WP-9.9 (R3), and per-profile sizing guides arrive with WP-9.7 under `docs/deploy/`.

## Reference

| Item | Value |
|---|---|
| Role setting | `PrismRag:Host:Roles` — `api`, `ingestion`, `compilation`, `sync`, `runs`, `channels`, `scheduler`, `all` |
| API host default roles | `api` |
| Worker default roles | every background role |
| Aspire resources | `postgres` (database `prismrag`), `migrator`, `api`, `worker`, `web` |
| PostgreSQL image (development) | `pgvector/pgvector:pg17` |
| API development address | `http://localhost:8080` (launch profile `http`) |
| Designed images | `api`, `worker`, `migrator`, `cli`, `sandbox-executor` under `${PRISMRAG_IMAGE_PREFIX}` — WP-4.12, WP-9.7 |
| Designed Compose folders | `deploy/compose/dev`, `minimal`, `standard`, `secrets` — WP-4.12, WP-5.14, WP-8.11 |
| Designed Kubernetes assets | `deploy/kubernetes/` generated from `PrismRag.AppHost` — WP-9.7 |
| Build targets | `images` (missing, WP-4.12), `deploy-assets` (missing, WP-9.7) |

## Related

- [Run it locally](../getting-started/run-locally.md)
- [Configuration](configuration.md) · [Database and migrations](database-and-migrations.md) · [Scaling and resilience](scaling-and-resilience.md)
- [Architecture: system overview](../architecture/system-overview.md)
- [Current status](../current-status.md)
- Design document 01, [sections 5, 8 and 9](../../../design/01-architecture-overview.md); design document 07, [section 10](../../../design/07-api-security-operations.md)
- [Docker Compose specification](../../../implementation/13-docker-compose.md); [Phase 9, WP-9.7](../../../implementation/10-phase-9-general-availability.md)
