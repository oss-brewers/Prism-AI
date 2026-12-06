# Administration

**Level:** Intermediate → Advanced · **Status:** Partly available — the admin console (users, workspaces, runtime settings, system status, plugins, the code sandbox, dead-lettered jobs and the audit log viewer) is available (WP-9.2, awaiting review), with the runtime settings, the audit log and the `admin` CLI commands of WP-1.11 and WP-1.12; usage, quotas and retention arrive with WP-2.7 (R1) and WP-9.3 (R3); per-workspace trace export with WP-9.8 (R3); the remaining `admin` CLI commands with WP-9.4 (R3)

## In short

A **platform administrator** looks after the whole installation, across all workspaces, from the **admin console**: they manage every account and workspace, change runtime settings (the log level and the registration mode among them) without restarting anything, watch the health of the dependencies, the hosts and the queues, see every plugin with its health and the state of its settings, choose the code sandbox, re-drive or discard the jobs the workers gave up on, and read and export the tamper-evident audit log. Usage and quotas arrive with WP-9.3 (R3).

This page is about administering a *running* installation from inside the product. Installing, configuring and monitoring the servers is covered in [Operating Prism-RAG](../operate/README.md).

## Key ideas

| Idea | What it means |
|---|---|
| **Platform administrator** | A user with the platform-administration flag (`isPlatformAdmin` in the profile). The first one is created at [bootstrap](workspaces-and-accounts.md#getting-started-on-a-new-installation). This is separate from being Owner or Admin of a workspace. |
| **Workspace admin** | The Owner and Admin roles inside one workspace. They manage that workspace's members, model providers, connectors and usage, not the platform. |
| **Runtime setting** | A typed value (a limit, a flag) stored in the database and changed through the API, taking effect on every host at once, without restart. Different from start-up configuration (`appsettings.json`, environment variables), which needs a restart. |
| **Audit log** | An append-only record of security-relevant actions: who did what, to what, in which workspace, from where, and whether it worked. Each record carries a hash of the one before, so a changed or removed record shows. |
| **Host and role** | One build runs as different hosts (API, worker) depending on their configured **roles**. See [System overview](../architecture/system-overview.md). |
| **Plugin inventory** | Every plugin present in a host, loaded or not, with its version, kind, the ports it implements, its providers, its health and whether its settings are valid. |
| **Heartbeat** | Every 15 seconds each host records that it is alive, with its roles, version and the queues it serves (table `host_heartbeats`). A host silent for more than 30 seconds is shown as **missing**. |
| **Dead letter** | A job the workers gave up on after its last attempt, kept with its error until an administrator re-drives or discards it. |

## The admin console

*Available (WP-9.2).* A platform administrator sees **Administration** and **System status** in the web client's navigation; every page of the console links to the others. Anyone else who opens an admin address is sent to the home page, and a visitor without a session to the sign-in page. Every change asks for a confirmation first and is audited.

| Page | Address | What it does |
|---|---|---|
| Settings | `/admin/settings` (also `/admin`) | The runtime settings catalogue: each setting with its value or default and what it governs; **Change** opens a dialog fitted to its type (a choice, a number, a switch, text or JSON) with **Reset to default** |
| Users | `/admin/users` | Search by address or name and filter by status; create an account; activate or deactivate; set a password; make or remove a platform administrator; delete |
| Workspaces | `/admin/workspaces` | Every workspace with its owner and member count; delete one that is not personal |
| System status | `/admin/status` | Dependencies, hosts, queues, work in flight and the model providers' circuits |
| Plugins | `/admin/plugins` | The plugin inventory, with the validation error of a misconfigured plugin |
| Sandbox | `/admin/sandbox` | The code sandbox provider and its settings, and a test with a trivial script (FR-ADM-004) |
| Dead-lettered jobs | `/admin/jobs` | Jobs given up on, with their error and payload summary; re-drive or discard |
| Audit log | `/admin/audit` | Records filtered by action, workspace and time, and the export of the range as JSON lines |

## Users and workspaces

*Available (WP-9.2).*

| Task | API | Rule |
|---|---|---|
| List and search | `GET /api/v1/admin/users?search=&status=&cursor=&limit=` | `status` is `active`, `deactivated` or `deleted`; without it every account not deleted |
| Create | `POST /api/v1/admin/users` with `{ email, displayName, password, isPlatformAdmin }`; `201` | The address counts as confirmed; a taken address is `user.email_taken` (409); the user gets a personal workspace |
| Deactivate, activate | `POST /api/v1/admin/users/{userId}/deactivate`, `…/activate` | A deactivated user cannot sign in, and their sessions end at once |
| Set a password | `POST /api/v1/admin/users/{userId}/password` with `{ newPassword }`; `204` | Every session of the user ends |
| Make or remove a platform administrator | `PUT`, `DELETE /api/v1/admin/users/{userId}/platform-admin` | A grant applies from the user's next sign-in; a removal ends their sessions at once |
| Delete | `DELETE /api/v1/admin/users/{userId}`; `202` | As the user's own deletion: workspaces they own must be transferred or deleted first (`account.owns_workspaces`); a job removes their personal data |
| List workspaces | `GET /api/v1/admin/workspaces?search=&cursor=&limit=` | Searches names and owners' addresses |
| Delete a workspace | `DELETE /api/v1/admin/workspaces/{workspaceId}`; `202` | Not a personal one (`workspace.personal_fixed`), which goes with its account; a job removes its data |

The platform always keeps an active platform administrator: removing the role from, deactivating or deleting the last one is refused with `user.last_platform_admin` (409). Make another administrator first.

## Runtime settings

*Available now.*

| Task | API | CLI |
|---|---|---|
| List every setting with its description, scope, default and platform value | `GET /api/v1/admin/settings` | Designed: `prismrag admin settings get` (WP-9.4) |
| Change one | `PUT /api/v1/admin/settings/{name}` with `{ "value": <json> }`; `204` | Designed: `prismrag admin settings set` |
| Return one to its default | `DELETE /api/v1/admin/settings/{name}`; `204` | — |

The administration routes need a platform administrator's **session**: an API key does not carry the platform-administrator flag, so it is refused even when its owner is one. From a script, sign in with a cookie jar as shown in [Signing in from a script](workspaces-and-accounts.md#signing-in-from-a-script), then:

```bash
curl -s -c jar -b jar -X PUT -H "X-CSRF-TOKEN: $TOKEN" -H "Content-Type: application/json" \
     -d '{"value": 1200}' https://rag.example.com/api/v1/admin/settings/ratelimit.management_per_minute
```

A change is validated (type and range), written, and seen by every host at once: each host caches settings and evicts the cache when any host changes one. Every change is audited as `setting.change`, and a reset as `setting.reset`. The list gives each setting its `group` (the part of its name before the first dot), its `type` (`integer`, `boolean`, `string` or `json`) and, for a setting of a few values, its `choices`.

Each setting has a **scope**: `platform` (one value for the installation), `workspace` (per workspace), or `both` (a workspace value wins over the platform's). The value read is the workspace's if set, else the platform's, else the default.

### Settings available now

| Name | Type | Default | Scope | Allowed | Governs |
|---|---|---|---|---|---|
| `logging.level` | string | empty | platform | empty, `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None` | The least severe level every host writes. Applied on every host within seconds (FR-ADM-003: within 10). Empty keeps the levels each host was configured with; a level configured for a category (such as `Logging:LogLevel:Microsoft.AspNetCore`) still applies to it |
| `identity.registration` | string | empty | platform | empty, `closed`, `open`, `invitation-only` | Who may register an account themselves. Empty keeps the start-up value, `PrismRag:Identity:Registration` (see [Workspaces and accounts](workspaces-and-accounts.md#configuration)) |
| `jobs.concurrency` | JSON | `{}` | platform | each queue by name, 1 to 256 | How many jobs of each queue every host that serves it runs at once, such as `{"ingestion": 4}`; a queue not named keeps its configured `PrismRag:Jobs:Queues:{queue}:Concurrency`. A host applies a change to the jobs it leases next |
| `ratelimit.authentication_per_minute` | integer | `10` | platform | 1 to 1,000,000 | Requests a minute per client address on the authentication routes |
| `ratelimit.management_per_minute` | integer | `600` | platform | 1 to 1,000,000 | Requests a minute per credential on the management API |
| `ratelimit.public_embed_per_minute` | integer | `30` | platform | 1 to 1,000,000 | Requests a minute per embed token and client address on the public embed routes |
| `ratelimit.webhook_per_minute` | integer | `120` | platform | 1 to 1,000,000 | Requests a minute per client address and webhook on the agent webhooks |
| `requests.management_body_bytes` | integer | `1048576` (1 MiB) | platform | 1 KiB to 100 MiB | Largest request body of the management API |

Modules add settings of their own (the sandbox provider, the retention of ingestion logs, the telemetry content opt-in, synonyms); the console lists every one. Default quotas join the catalogue with the quotas themselves (WP-9.3). Feature flags are not in it yet: no feature can be switched on or off at run time so far.

## Audit log

*Available now.* Only platform administrators can read it today; workspace Owners and Admins will see their workspace's part (role matrix: "View usage and audit log").

### What is recorded

Each record holds: `sequence` (its place in the log), `at`, `action`, `outcome` (`success` or `failure`), `workspace`, `actor`, `targetKind`, `targetId`, `sourceAddress`, `details` (never a secret) and `hash`.

Actions recorded today:

| Area | Actions |
|---|---|
| Authentication | `auth.sign_in`, `auth.sign_out`, `auth.password_reset`, `auth.password_change`, `auth.bootstrap` |
| Workspaces | `workspace.create`, `workspace.rename`, `workspace.delete`, `workspace.transfer`, `workspace.member_leave`, `workspace.member_role_change`, `workspace.member_remove`, `workspace.member_invite`, `workspace.invitation_revoke`, `workspace.invitation_accept`, `workspace.invitation_decline` |
| API keys | `api_key.create`, `api_key.revoke` |
| Settings | `setting.change` |

Every later feature marks its security-relevant routes as audited (FR-ID-040 names sharing changes and deletions among them).

### Reading, exporting and verifying

| Task | API |
|---|---|
| List, newest first | `GET /api/v1/admin/audit?action=&workspace=&from=&to=&before=&limit=` |
| Export as JSON lines (`application/x-ndjson`) | `GET /api/v1/admin/audit/export?action=&workspace=&from=&to=` |
| Verify the hash chain | `GET /api/v1/admin/audit/verify` |

- Filters: `action` (exact name), `workspace` (id), `from` and `to` (RFC 3339 times).
- Paging: `limit` (default 50, at most 200) and `before`, the `sequence` of the last record you have; the next page holds older records.
- The export streams every matching record, so it suits large ranges.
- Verification walks the chain from the start and answers `{ "checked", "intact", "firstBroken" }`. `intact: false` means a record was changed or removed; `firstBroken` is the first sequence whose hash does not hold.

```bash
curl -s -c jar -b jar \
  "https://rag.example.com/api/v1/admin/audit/export?from=2026-11-01T00:00:00Z" > audit.ndjson
```

The console's **Audit log** page lists the records with these filters and links to the export of the filtered range (FR-ADM-008). Actions of the console are audited as `admin.user_create`, `admin.user_activate`, `admin.user_deactivate`, `admin.user_password_reset`, `admin.platform_admin_grant`, `admin.platform_admin_revoke`, `admin.user_delete`, `admin.workspace_delete`, `setting.reset`, `job.redrive` and `job.discard`.

## System information and plugins

*Available now.* `GET /api/v1/system/info` (no sign-in needed; the web client reads it before sign-in) and `prismrag admin status` report:

| Field | Meaning |
|---|---|
| `product`, `version` | `Prism-RAG` and the build version |
| `environment` | Such as `Development` or `Production` |
| `roles` | The roles this host runs |
| `plugins` | Each plugin: `id`, `displayName`, `version`, `status` (`enabled` or `disabled`), `implements` (the ports), `health` (`healthy`, `degraded`, `unhealthy`, or absent) |
| `telemetry` | `exporting` (true when an OTLP endpoint is configured) and the `serviceName` the host's telemetry appears under |

This is the summary of the host that answered.

## System status

*Available (WP-9.2).* `GET /api/v1/admin/status` (the console's **System status** page) answers:

| Part | What it holds |
|---|---|
| `state` | The worst of what follows: `healthy`; `degraded` when a dependency is degraded, a host is missing, a queue cannot be read or a provider's circuit is not closed; `unhealthy` when a dependency is unhealthy |
| `dependencies` | The database (a query), and the provider of every infrastructure port the deployment selected (search store, object storage, queue, event bus, leases, secret store, sandbox, workflow host, cache…) with the plugin that serves it and what its health checks say now, each within five seconds; `unknown` for a provider without a health check |
| `hosts` | Every host heard from in the last day: its id (machine and process), kind, roles, version, start, last heartbeat and the queues it serves with their concurrency; `missing` once it has been silent for more than 30 seconds. A stopped worker shows as missing within 30 seconds (FR-ADM-002) |
| `queues` | Every queue a running host serves: ready (its depth), running, delayed, dead-lettered, and how long the oldest ready job has waited (its age) |
| `active` | The jobs workers hold, and the runs that have not ended, by kind and state (`queued`, `running`, `suspended`) |
| `providers` | The model provider instances whose circuit changed state on the answering host |

## Plugin inventory

*Available (WP-9.2).* `GET /api/v1/admin/plugins` lists every plugin present in the answering host, loaded or not: `id`, `displayName`, `version`, `contractVersion`, `kind` (`infrastructure` or `catalogue`), `origin`, `stability`, `license`, `status`, `implements` (its capabilities), `providers` (each infrastructure provider it registered, and whether the deployment selected it), its last `health` with `healthDescription` and `healthCheckedAt`, and `configuration`: `valid`, `invalid` or `none` for a plugin without settings. An invalid one lists its `configurationErrors`, each naming the setting, as the host's start would report them, so that a plugin present but misconfigured shows why before anyone enables it (FR-ADM-005).

## Dead-lettered jobs

*Available (WP-9.2).* A job that failed its last attempt is set aside with its error (NFR-AVAIL-009).

| Task | API |
|---|---|
| List, newest first | `GET /api/v1/admin/jobs/dead-letters?queue=&after=&limit=`: `{ supported, items, nextCursor }`; each item has its `queue`, `jobType`, `jobId`, `workspace`, `attempts`, `error` and `payloadSummary` (its routing values without the trace context, shortened to 500 characters) |
| Re-drive | `POST /api/v1/admin/jobs/dead-letters/{deadLetterId}/redrive`; `204`. The job goes back on its queue with its attempts reset and leaves the dead letters in one step, so a second re-drive answers `job.dead_letter_not_found` (404) |
| Discard | `DELETE /api/v1/admin/jobs/dead-letters/{deadLetterId}`; `204` |

`supported` is false for a queue provider that keeps no dead letters the console can reach; `queue.postgres` and the broker plugins, which keep their jobs in its tables, keep them. Fix the cause before re-driving: a job that fails again is set aside again.

## Health

*Available now.* Every host serves:

| Path | Answers |
|---|---|
| `/health/live` | Whether the process runs |
| `/health/ready` | `200` only when every health check of the host passes, the plugin registry's included. As designed (design 07 §7.4), it aggregates the required dependencies of the host's roles (database, search store, blob store, queue), and a degraded optional dependency, such as a model provider, is reported without failing readiness |

These are for orchestrators and load balancers; see [Monitoring and health](../operate/monitoring-and-health.md).

## Configuration and migrations from the CLI

*Available now.* Run on the machine where a host runs:

- `prismrag admin config explain [--directory <folder>] [--environment <name>]` prints every setting a host started in that folder would read, layered from its `appsettings` files and environment, where each comes from, with secrets masked.
- `prismrag admin migrate [--dry-run]` runs the migrator and reports each module's schema. Schema migration is a separate, explicit step: hosts refuse to start against a schema newer than they understand. See [Database and migrations](../operate/database-and-migrations.md).

## Designed, not yet built

| Feature | Behaviour as designed | Arrives with |
|---|---|---|
| **Usage reporting** (FR-ADM-006, FR-MOD-014) | Tokens (input, output, cached, reasoning), calls, documents, pages and storage per workspace, user, feature and model, daily, with CSV export | WP-2.7 (R1) for model usage; WP-9.3 (R3) for the rest |
| **Quotas** (FR-ADM-007) | Per workspace: storage, documents, pages per month, tokens per month, concurrent runs; a soft-warning and a hard-stop threshold; checked when an upload, ingestion, run or completion starts; a hard stop answers `quota.exceeded` | WP-9.3 (R3) |
| **Data retention** (FR-ADM-012) | Retention periods for conversations, run history, logs, audit records, temporary files and soft-deleted resources, with per-workspace overrides and scheduled purging | WP-9.3 (R3) |
| **Workspace export** (NFR-PRIV-004) | Owners and admins export a workspace's configuration and content as a documented archive, without secrets, through a time-limited download | WP-9.3 (R3) |
| **Per-workspace trace export** (FR-ADM-009) | A workspace registers its own OTLP endpoint; only its generative-AI spans are forwarded, for teams using an LLM-observability product | WP-9.8 (R3) |
| **Search store maintenance** (design 03 §13.1) | Available (WP-5.13): `prismrag admin search migrate --target qdrant`, `verify --target qdrant [--samples n]` and `rebuild [--dataset id]`, each with `--wait` to follow its operation; see [Database and migrations](../operate/database-and-migrations.md#move-the-search-store-to-qdrant) | WP-5.13 (R2) |
| **Other operations commands** | `prismrag admin users …`, `settings get\|set`, `plugins list`, `jobs`, `models install`, `secrets rotate`, `diagnostics` (masked configuration, versions and recent errors); `prismrag admin status` shows the system status | WP-9.4 (R3) |
| **Backup, restore and upgrades** (FR-ADM-010, 011) | Documented and exercised procedures; zero-downtime upgrade within a minor version | WP-9.12 (R3); see [Operating](../operate/README.md) |
| **Interface languages** (FR-ADM-013) | English now (with a pseudo-locale for testing); a localisation framework and at least four more languages, with right-to-left layout, by GA | WP-9.11 (R3) |

## Reference

### Administration routes available now

Every route under `/api/v1/admin` (the users and workspaces, the status, plugins and dead letters above, and the sandbox of [Tools, MCP and sandbox](tools-mcp-and-sandbox.md)) requires a platform administrator's session. Of the routes below, all but the last two require a platform administrator's session; anyone else, and any API key, is refused.

| Route | Answers |
|---|---|
| `GET /api/v1/admin/settings` | `[{ name, description, scope, default, value, group, type, choices }]`; `default` and `value` are JSON text, `value` only when set for the platform |
| `DELETE /api/v1/admin/settings/{name}` | `204`; `setting.unknown` (404) |
| `PUT /api/v1/admin/settings/{name}` | `204`; `setting.unknown` (404), `setting.invalid` (400, with a field message), `setting.wrong_scope` (400) |
| `GET /api/v1/admin/audit` | `[AuditEventResponse]` |
| `GET /api/v1/admin/audit/export` | JSON lines |
| `GET /api/v1/admin/audit/verify` | `{ checked, intact, firstBroken }` |
| `GET /api/v1/system/info` | System information (anonymous) |
| `GET /api/v1/system/providers` | `[{ instance, state, since }]`: each model provider instance whose circuit has changed state in this host, with `closed`, `open` or `half-open` |
| `GET /api/v1/operations/{operationId}` | An operation of the current workspace (any member); `operation.not_found` (404) |

### Where the audit log and settings live

Tables `audit_events` (append-only, hash-chained; the hash is taken of the time cut to the microsecond, as PostgreSQL stores it), `platform_settings`, `workspace_settings` and `host_heartbeats`, in the Platform module's schema; the dead letters in `job_dead_letters` of the `queue.postgres` plugin. See [Domain and data](../architecture/domain-and-data.md).

## Related

- [Workspaces and accounts](workspaces-and-accounts.md) · [APIs, SDKs and the CLI](apis-sdks-and-cli.md) · [Operating Prism-RAG](../operate/README.md) · [Configuration](../operate/configuration.md) · [Monitoring and health](../operate/monitoring-and-health.md)
- Requirements: [FR-ADM](../../../product/02-functional-requirements.md#21-administration-and-operations-fr-adm), [FR-ID-040](../../../product/02-functional-requirements.md#1-identity-and-workspaces-fr-id)
- Design: [operations interface](../../../design/07-api-security-operations.md#11-operations-interface), [configuration](../../../design/07-api-security-operations.md#8-configuration), [health](../../../design/07-api-security-operations.md#74-health)
- Work packages: WP-1.11 in [Phase 1](../../../implementation/02-phase-1-platform-core.md); WP-9.2, 9.3, 9.8 in [Phase 9](../../../implementation/10-phase-9-general-availability.md)
- Code: [Platform module](../../src/Modules/Platform/), the users' administration in the [Identity module](../../src/Modules/Identity/), the [admin console](../../src/Web/prismrag-web/src/features/admin/)
