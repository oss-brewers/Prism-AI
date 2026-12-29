# Administration

**Level:** Intermediate → Advanced · **Status:** Built: runtime settings, system status, plugins, dead-lettered jobs and the secret store's rotation (the platform's, kept); tenants, their limits, retention, erasure as a resumable operation, export and the deletion check (C6.5); outbound webhooks. Component tests that need PostgreSQL wait for Docker

## In short

Administering Prism-RAG means looking after a running deployment through its API: the **tenants** whose knowledge it holds, their **limits**, how long records are kept, **exporting** or **erasing** a tenant, the **runtime settings**, the health of dependencies, hosts and queues, the **plugins**, the jobs the workers gave up on, and the **webhooks** that tell other systems what happened. There is no admin console here: Prism AI Studio offers the screens, and the `prism-rag admin` commands cover the same routes.

Users, sign-in, invitations and passwords are not Prism-RAG's: the deployment's identity provider and Prism AI Studio own them. Installing, configuring and monitoring the servers is in [Operating Prism-RAG](../operate/README.md).

## Key ideas

| Idea | What it means |
|---|---|
| **Operator** | Whoever administers the deployment: a token whose `prism_platform_admin` claim is `true`. The system routes (settings, status, plugins, jobs, secrets, tenants, search and storage maintenance) need one |
| **Tenant administrator** | A caller with `rag.admin.manage` in a tenant: the tenant's keys, webhooks and, where the route allows it, its own limits and retention |
| **Tenant** | The boundary of a tenant's knowledge. It exists once a credential names it, unless `Prism:Rag:Access:KnownTenantsOnly` is set; an operator names, suspends and resumes it |
| **Runtime setting** | A typed value stored in the database and changed through the API, seen by every host at once without a restart. Different from start-up configuration (`appsettings.json`, environment variables), which needs a restart |
| **Audit record** | Who did what, to what, in which tenant, and whether it worked. Records go to the host's audit sink (`IKnowledgeAuditSink`): the log by default, or the host's own, such as Prism-Agents' audit writer in the suite's host |
| **Heartbeat** | Every 15 seconds each host records that it is alive, with its roles, version and the queues it serves. A host silent for more than 30 seconds is shown as **missing** |
| **Dead letter** | A job the workers gave up on after its last attempt, kept with its error until an operator re-drives or discards it |

## Tenants

| Task | Route |
|---|---|
| Read a tenant | `GET /rag/v1/admin/tenants/{tenant}`: `tenant`, `displayName`, `state`, `updatedAt`, `ownDomains` |
| Name, suspend or resume it; set its own domains | `PUT /rag/v1/admin/tenants/{tenant}` with `{ "displayName"?, "state"?, "ownDomains"?: ["example.org"] }` (at most 50 host names, which decide whether an item a source shared with a domain counts as the tenant's own) |

A suspended tenant's callers are refused with `access.tenant_suspended`.

### Limits

A tenant has limits on what it may keep: `documents`, `storageBytes`, `chunks`, `datasets`, `memories`, and `concurrentIngestion`. Work that would pass a limit is refused with `409 quota.exceeded`, naming the kind, the limit and the use. Model tokens and cost are not among them: those quotas are Prism Gateway's.

| Task | Route |
|---|---|
| Read a tenant's limits, with what it uses | `GET /rag/v1/admin/tenants/{tenant}/limits` |
| Replace them all | `PUT /rag/v1/admin/tenants/{tenant}/limits` with `{ "documents": 100000, "storageBytes": 107374182400, "chunks": 5000000, "concurrentIngestion": 4, "datasets": 200, "memories": 50 }`; a kind left out takes the defaults |
| Set one | `PUT /rag/v1/admin/tenants/{tenant}/limits/{kind}` |

The defaults are the deployment's, under `Prism:Rag:Limits`. Use is counted again every 10 minutes from each module.

### Retention

Two categories of record have a retention period:

| Category | Setting | Default | What goes |
|---|---|---|---|
| `logs` | `ingestion.log_retention_days` | 30 days | The messages of ingestion runs |
| `temporaryBlobs` | `retention.temporary_blob_hours` | 24 hours | Upload parts, staging copies and stage hand-offs |

`GET /rag/v1/admin/tenants/{tenant}/retention` lists the periods in effect, and `PUT …/retention/{category}` with `{ "value": n }` sets the tenant's own (`null` goes back to the deployment's runtime setting). A pass every hour on the `scheduler` role removes what is older. Conversations, runs and the audit log are no longer kept here, so they have no period.

### Export

`POST /rag/v1/admin/tenants/{tenant}:export` answers `202` with an operation; the export runs on the ingestion workers. `GET …/exports` and `…/exports/{id}` follow it, and `…/exports/{id}/download` answers the archive until it expires. The archive's manifest is `prismrag.tenant-export`, with the tenant; it holds every module's records of the tenant (datasets with their settings, documents and their originals, chunks of the active generations without vectors, templates, skills, memories, sources without their secrets) and no secret. There is no import route.

### Erasure

`POST /rag/v1/admin/tenants/{tenant}:erase` answers `202` with `Location: /rag/v1/operations/{id}`. The erasure is a resumable operation: it deletes the tenant's rows of every module, its index records in the search store, its blobs and the secrets its sources and webhooks named, then checks that nothing remains, up to three passes. Its result is counts by store and module; an erasure whose check still found remnants after three passes fails with `tenant.erase_incomplete`. While it runs, the tenant's callers are refused with `410 access.tenant_erasing`. An operator cannot erase the tenant of their own credential (`409 tenant.erase_own`).

## Runtime settings


| Task | API | CLI |
|---|---|---|
| List every setting with its description, scope, default and platform value | `GET /rag/v1/admin/settings` | `prism-rag admin settings list`, `settings get <name>` |
| Change one | `PUT /rag/v1/admin/settings/{name}` with `{ "value": <json> }`; `204` | `prism-rag admin settings set <name> <value>` |
| Return one to its default | `DELETE /rag/v1/admin/settings/{name}`; `204` | `prism-rag admin settings reset <name>` |

The settings routes need a deployment operator: a token whose `prism_platform_admin` claim is `true` (the claim's name is `Prism:Rag:Access:Claims:PlatformAdmin`). An API key never carries it.

```bash
curl -s -X PUT -H "Authorization: Bearer $OPERATOR_TOKEN" -H "Content-Type: application/json" \
     -d '{"value": 1200}' https://rag.example.org/rag/v1/admin/settings/ratelimit.management_per_minute
```

A change is validated (type and range), written, and seen by every host at once: each host caches settings and evicts the cache when any host changes one. Every change is audited as `setting.change`, and a reset as `setting.reset`. The list gives each setting its `group` (the part of its name before the first dot), its `type` (`integer`, `boolean`, `string` or `json`) and, for a setting of a few values, its `choices`.

Each setting has a **scope**: `platform` (one value for the deployment), `workspace` (per tenant), or `both` (a tenant's value wins over the deployment's). The value read is the tenant's if set, else the deployment's, else the default.

### Settings

| Name | Type | Default | Scope | Allowed | Governs |
|---|---|---|---|---|---|
| `logging.level` | string | empty | platform | empty, `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None` | The least severe level every host writes. Applied on every host within seconds. Empty keeps the levels each host was configured with; a level configured for a category (such as `Logging:LogLevel:Microsoft.AspNetCore`) still applies to it |
| `jobs.concurrency` | JSON | `{}` | platform | each queue by name, 1 to 256 | How many jobs of each queue every host that serves it runs at once, such as `{"ingestion": 4}`; a queue not named keeps its configured `Prism:Rag:Jobs:Queues:{queue}:Concurrency`. A host applies a change to the jobs it leases next |
| `ratelimit.management_per_minute` | integer | `600` | platform | 1 to 1,000,000 | Requests a minute per credential on the management API |
| `ratelimit.inference_per_minute` | integer | `60` | platform | 1 to 1,000,000 | Requests a minute per credential and tenant on the inference routes: retrieval, answers, tools and MCP |
| `ratelimit.inference_concurrency_per_workspace` | integer | `20` | platform | 1 to 1,000,000 | Inference requests one tenant may have in flight at once; a stream counts until it ends |
| `ratelimit.upload_concurrency_per_workspace` | integer | `8` | platform | 1 to 1,000,000 | Uploads one tenant may have in flight at once |
| `requests.management_body_bytes` | integer | `1048576` (1 MiB) | platform | 1 KiB to 100 MiB | Largest request body of the management API |

Modules add settings of their own (the retention of ingestion logs, the telemetry content opt-in, synonyms); `GET /rag/v1/admin/settings` lists every one. No feature can be switched on or off at run time.

**Open defect:** the rate and body limits still select requests by the platform's prefixes (`/api`, `/mcp`), so since the routes moved to `/rag/v1` they apply only to `/mcp` ([APIs, clients and the CLI](apis-sdks-and-cli.md#rate-and-size-limits)).

## System information and plugins

`GET /rag/v1/system/info` (no credential needed) and `prism-rag admin status` report (the command adds the system status below for an operator):

| Field | Meaning |
|---|---|
| `product`, `version` | `Prism-RAG` and the build version |
| `environment` | Such as `Development` or `Production` |
| `roles` | The roles this host runs |
| `plugins` | Each plugin: `id`, `displayName`, `version`, `status` (`enabled` or `disabled`), `implements` (the ports), `health` (`healthy`, `degraded`, `unhealthy`, or absent) |
| `telemetry` | `exporting` (true when an OTLP endpoint is configured) and the `serviceName` the host's telemetry appears under |

This is the summary of the host that answered.

## System status

`GET /rag/v1/admin/status` (an operator) answers:

| Part | What it holds |
|---|---|
| `state` | The worst of what follows: `healthy`; `degraded` when a dependency is degraded, a host is missing, or a queue cannot be read; `unhealthy` when a dependency is unhealthy |
| `dependencies` | The database (a query), and the provider of every infrastructure port the deployment selected (search store, object storage, queue, event bus, leases, secret store, cache…) with the plugin that serves it and what its health checks say now, each within five seconds; `unknown` for a provider without a health check |
| `hosts` | Every host heard from in the last day: its id (machine and process), kind, roles, version, start, last heartbeat and the queues it serves with their concurrency; `missing` once it has been silent for more than 30 seconds. A stopped worker shows as missing within 30 seconds |
| `queues` | Every queue a host heard from in the last day serves, running or missing, so that the jobs of a queue whose workers have all stopped still show: ready (its depth), running, delayed, dead-lettered, and how long the oldest ready job has waited (its age) |
| `active` | The jobs workers hold, by kind and state |

## Plugin inventory

`GET /rag/v1/admin/plugins` lists every plugin present in the answering host, loaded or not: `id`, `displayName`, `version`, `contractVersion`, `kind` (`infrastructure` or `catalogue`), `origin`, `stability`, `license`, `status`, `implements` (its capabilities), `providers` (each infrastructure provider it registered, and whether the deployment selected it), its last `health` with `healthDescription` and `healthCheckedAt`, and `configuration`: `valid`, `invalid` or `none` for a plugin without settings. An invalid one lists its `configurationErrors`, each naming the setting, as the host's start would report them, so that a plugin present but misconfigured shows why before anyone enables it.

## Dead-lettered jobs

A job that failed its last attempt is set aside with its error.

| Task | API |
|---|---|
| List, newest first | `GET /rag/v1/admin/jobs/dead-letters?queue=&after=&limit=`: `{ supported, items, nextCursor }`; each item has its `queue`, `jobType`, `jobId`, `workspace` (the tenant), `attempts`, `error`, `payloadSummary` (its routing values without the trace context, shortened to 500 characters) and `payloadUnreadable` |
| Re-drive | `POST /rag/v1/admin/jobs/dead-letters/{deadLetterId}/redrive`; `204`. The job goes back on its queue with its attempts reset and leaves the dead letters in one step, so a second re-drive answers `job.dead_letter_not_found` (404) |
| Discard | `DELETE /rag/v1/admin/jobs/dead-letters/{deadLetterId}`; `204` |

`supported` is false for a queue provider that keeps no dead letters the API can reach; `queue.postgres` and the broker plugins, which keep their jobs in its tables, keep them. Fix the cause before re-driving: a job that fails again is set aside again.

A job whose stored payload is not a job envelope (written by hand, or by a release that wrote another form) can never run. The queue sets it aside the first time a worker leases it, with an error that starts "The job's payload is not a job envelope", and the list shows it with `payloadUnreadable: true`, `payloadSummary` `unreadable payload` and the queue, job type, job id and tenant kept beside the payload; it can only be discarded. One such letter never fails the list.

## Health

Every host serves:

| Path | Answers |
|---|---|
| `/health/live` | Whether the process runs |
| `/health/ready` | `200` only when every health check of the host passes, the plugin registry's included. It aggregates the required dependencies of the host's roles: PostgreSQL and its schema version, the search store, the blob store, the queue, the plugins, and, for the role `ingestion`, a ready parser child. Prism Gateway's providers are not part of it |

These are for orchestrators and load balancers; see [Monitoring and health](../operate/monitoring-and-health.md).

## Checking a deletion

Deleting a document, a dataset or a tenant removes what was derived from it: its chunks and their vectors, its parsed form, images and stage results, the vectors and enrichment answers first cached from its text, and, for a tenant, every row, index record, memory and blob. An operator checks that nothing remains with `GET /rag/v1/admin/deletion-check?kind={document|dataset|tenant}&id=&tenant=&dataset=` (a document may name its dataset, where its index records were): the answer lists what was looked in (`database`, `blobs`, and each module's probe) and every **remnant**, with where it is and how many; `complete` is true when there is none. Operations, webhook deliveries and the ingestion log keep a deleted document's id, without its content, for their own retention, and are not counted; so do audit records and the message queues. The content's blob goes once nothing refers to it, after the blob collector's grace period of 24 hours.

## Outbound webhooks

A tenant administrator subscribes an address to events at `/rag/v1/webhook-subscriptions`: a name, an `https` address, and the events. The answer to the creation carries the signing secret, shown that once.

| Event | When |
|---|---|
| `document.ingested`, `document.failed` | A document's ingestion succeeded or failed (with the stage and error) |
| `dataset.deleted` | A dataset was deleted |
| `sync.completed`, `sync.failed` | A sync or rebuild of a data source's link succeeded or failed (with its counters) |

A delivery is a `POST` of `{ "id", "type", "timestamp", "workspaceId", "data" }`, where `workspaceId` is the tenant. The headers carry `X-PrismRag-Event`, `X-PrismRag-Event-Id` (the same for every attempt), `X-PrismRag-Delivery`, and the signature `X-PrismRag-Signature: t=<seconds>,v1=<hex>`, where `v1` is the HMAC-SHA256 of `<seconds>.<body>` under the secret. To verify one: recompute the HMAC from the header's `t` and the body as received, compare in constant time, and refuse a `t` more than a few minutes old.

An answer of 2xx delivers it. 5xx, 408, 429 or no answer is tried again after 1, 2, 4… minutes, at most an hour apart, for 24 hours; any other answer fails it at once. `GET …/{id}/deliveries` lists a subscription's deliveries with their attempts, last status and error; `POST …/{id}/deliveries/{deliveryId}:redeliver` delivers one again. The address must not be on a private network: deliveries pass the same outbound guard as every outbound call.

## The command-line tool

The `prism-rag admin` commands over the routes of this page, for a profile signed in with an operator's token (`prism-rag auth login --token-stdin`). Each takes `--output json`; one that deletes, discards or rotates asks first, and needs `--yes` when nobody is at the terminal.

| Command | Does |
|---|---|
| `prism-rag admin status` | The system information; for an operator also the state, the dependencies, the hosts and the queues of the system status |
| `prism-rag admin settings list`, `get <name>`, `set <name> <value>`, `reset <name>` | The runtime settings; a value that reads as a number or `true`/`false` is sent as one |
| `prism-rag admin plugins list` | The plugin inventory |
| `prism-rag admin jobs list [--queue]`, `redrive <id>`, `discard <id> [--yes]` | The dead-lettered jobs |
| `prism-rag admin secrets rotate [--yes]` | Rotates the keys of the secret store over `POST /rag/v1/admin/secrets/rotate` (`204`, audited as `secrets.rotate`): a new key is active at once, the older ones are retired, and every stored secret is encrypted again with the new one. Back up the key ring afterwards ([Backup and restore](../operate/backup-and-restore.md)) |
| `prism-rag admin diagnostics [--out <zip>] [--directory <host-folder>]` | A bundle for support: the system information, status, plugins, runtime settings and dead letters (the recent errors), the CLI's version, and with `--directory` the configuration a host in that folder reads, secrets masked. A part the profile may not read records why |
| `prism-rag admin search …`, `storage migrate`, `models install\|list\|verify`, `config explain`, `migrate`, `bootstrap`, `compose init` | As described in their sections and in [Database and migrations](../operate/database-and-migrations.md) |

## Configuration and migrations from the CLI

Run on the machine where a host runs:

- `prism-rag admin config explain [--directory <folder>] [--environment <name>]` prints every setting a host started in that folder would read, layered from its `appsettings` files and environment, where each comes from, with secrets masked.
- `prism-rag admin migrate [--dry-run]` runs the migrator and reports each module's schema. Schema migration is a separate, explicit step: hosts refuse to start against a schema newer than they understand. See [Database and migrations](../operate/database-and-migrations.md).

## Reference

| Route | Who |
|---|---|
| `GET /rag/v1/system/info` | Anyone |
| `GET /rag/v1/admin/status`, `/admin/plugins`; `/admin/jobs/dead-letters…`; `POST /admin/secrets/rotate`; `/admin/settings…` | Operator |
| `/rag/v1/admin/tenants/{tenant}…` (read, update, limits, retention, `:export`, exports, `:erase`); `GET /admin/deletion-check` | Operator |
| `POST /rag/v1/admin/search/migrate`, `/verify`, `/rebuild`; `POST /admin/storage/migrate` | Operator |
| `GET /rag/v1/operations/{id}` | The caller who started it, or an operator |
| `/rag/v1/webhook-subscriptions…` | Tenant administrator |
| `/rag/v1/api-keys…`, `/rag/v1/grants` | See [Access and API keys](access-and-api-keys.md) |

## Related

- [Access and API keys](access-and-api-keys.md) · [Operating Prism-RAG](../operate/README.md) · [Configuration](../operate/configuration.md) · [Monitoring and health](../operate/monitoring-and-health.md) · [Database and migrations](../operate/database-and-migrations.md) · [Backup and restore](../operate/backup-and-restore.md)
- Low-level design: [L09, sections 7 to 9](../../../design/low-level-design/L09-access-and-security.md); [L11](../../../design/low-level-design/L11-hosting-and-operations.md)
