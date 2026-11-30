# Administration

**Level:** Intermediate → Advanced · **Status:** Partly available — runtime settings, the audit log with export and verification, system information with the plugin inventory, health endpoints and the `admin` CLI commands are available now (WP-1.11 and WP-1.12, awaiting review). The admin console (users, workspaces, system status, plugins, dead-lettered jobs) arrives with WP-9.2 (release R3); usage, quotas and retention with WP-2.7 (R1) and WP-9.3 (R3); sandbox configuration with WP-6.10 (R3); per-workspace trace export with WP-9.8 (R3)

## In short

A **platform administrator** looks after the whole installation, across all workspaces. Today they can change runtime settings without restarting anything, read and export the tamper-evident audit log, and see what each host is running. The full admin console, with user management, system status, usage and quotas, comes with general availability (R3).

This page is about administering a *running* installation from inside the product. Installing, configuring and monitoring the servers is covered in [Operating Prism-RAG](../operate/README.md).

## Key ideas

| Idea | What it means |
|---|---|
| **Platform administrator** | A user with the platform-administration flag (`isPlatformAdmin` in the profile). The first one is created at [bootstrap](workspaces-and-accounts.md#getting-started-on-a-new-installation). This is separate from being Owner or Admin of a workspace. |
| **Workspace admin** | The Owner and Admin roles inside one workspace. They manage that workspace's members, model providers, connectors and usage, not the platform. |
| **Runtime setting** | A typed value (a limit, a flag) stored in the database and changed through the API, taking effect on every host at once, without restart. Different from start-up configuration (`appsettings.json`, environment variables), which needs a restart. |
| **Audit log** | An append-only record of security-relevant actions: who did what, to what, in which workspace, from where, and whether it worked. Each record carries a hash of the one before, so a changed or removed record shows. |
| **Host and role** | One build runs as different hosts (API, worker) depending on their configured **roles**. See [System overview](../architecture/system-overview.md). |
| **Plugin inventory** | The list of plugins a host loaded, with their version, the ports they implement and their health. |

## The administration page

*Available now (a first slice).* A platform administrator sees **Administration** in the web client's navigation. Today it lists the runtime settings with their current or default values. Editing settings, and every other admin page, arrives with the admin console (WP-9.2). Users who are not platform administrators are redirected away from the page.

## Runtime settings

*Available now.*

| Task | API | CLI |
|---|---|---|
| List every setting with its description, scope, default and platform value | `GET /api/v1/admin/settings` | Designed: `prismrag admin settings get` (WP-9.4) |
| Change one | `PUT /api/v1/admin/settings/{name}` with `{ "value": <json> }`; `204` | Designed: `prismrag admin settings set` |

The administration routes need a platform administrator's **session**: an API key does not carry the platform-administrator flag, so it is refused even when its owner is one. From a script, sign in with a cookie jar as shown in [Signing in from a script](workspaces-and-accounts.md#signing-in-from-a-script), then:

```bash
curl -s -c jar -b jar -X PUT -H "X-CSRF-TOKEN: $TOKEN" -H "Content-Type: application/json" \
     -d '{"value": 1200}' https://rag.example.com/api/v1/admin/settings/ratelimit.management_per_minute
```

A change is validated (type and range), written, and seen by every host at once: each host caches settings and evicts the cache when any host changes one. Every change is audited as `setting.change`.

Each setting has a **scope**: `platform` (one value for the installation), `workspace` (per workspace), or `both` (a workspace value wins over the platform's). The value read is the workspace's if set, else the platform's, else the default.

### Settings available now

| Name | Type | Default | Scope | Allowed | Governs |
|---|---|---|---|---|---|
| `ratelimit.authentication_per_minute` | integer | `10` | platform | 1 to 1,000,000 | Requests a minute per client address on the authentication routes |
| `ratelimit.management_per_minute` | integer | `600` | platform | 1 to 1,000,000 | Requests a minute per credential on the management API |
| `ratelimit.public_embed_per_minute` | integer | `30` | platform | 1 to 1,000,000 | Requests a minute per embed token and client address on the public embed routes |
| `requests.management_body_bytes` | integer | `1048576` (1 MiB) | platform | 1 KiB to 100 MiB | Largest request body of the management API |

Settings designed to join them (FR-ADM-003, WP-9.2): log level (effective on all hosts within 10 seconds), feature flags, concurrency limits, default limits and quotas, and the registration mode. Until then the registration mode is start-up configuration, `PrismRag:Identity:Registration` (see [Workspaces and accounts](workspaces-and-accounts.md#configuration)).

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

A viewer with filters and export in the admin console arrives with WP-9.2 (FR-ADM-008).

## System information and plugins

*Available now.* `GET /api/v1/system/info` (no sign-in needed; the web client reads it before sign-in) and `prismrag admin status` report:

| Field | Meaning |
|---|---|
| `product`, `version` | `Prism-RAG` and the build version |
| `environment` | Such as `Development` or `Production` |
| `roles` | The roles this host runs |
| `plugins` | Each plugin: `id`, `displayName`, `version`, `status` (`enabled` or `disabled`), `implements` (the ports), `health` (`healthy`, `degraded`, `unhealthy`, or absent) |
| `telemetry` | `exporting` (true when an OTLP endpoint is configured) and the `serviceName` the host's telemetry appears under |

This is the plugin inventory of the host that answered. The cross-host inventory with configuration status (FR-ADM-005) is part of the admin console.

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
| **Users** (FR-ADM-001) | List, create, activate and deactivate (a deactivated user cannot sign in), reset password (ends their sessions), grant and revoke platform administration (the last platform administrator cannot be removed), delete | WP-9.2 (R3) |
| **Workspaces** (FR-ADM-001) | List and manage every workspace; registration settings | WP-9.2 (R3) |
| **System status** (FR-ADM-002) | `GET /api/v1/admin/status`, `prismrag admin status`: health of each dependency (database, search store, object storage, queue, cache), running hosts with roles, version and heartbeat (a stopped worker shows as missing within 30 seconds), queue depth and age, active jobs and runs, provider health | WP-9.2 (R3) |
| **Dead-lettered jobs** | `/admin/jobs`, `prismrag admin jobs`: inspect error and payload summary, re-drive once, discard | WP-9.2 (R3) |
| **Plugin inventory** (FR-ADM-005) | Installed plugins with version, kind, capabilities, health and configuration status; a misconfigured plugin shows its validation error | WP-9.2 (R3) |
| **Sandbox configuration** (FR-ADM-004) | Choose the code-sandbox provider, edit its settings from the provider's schema, test it with a trivial script; see [Tools, MCP and sandbox](tools-mcp-and-sandbox.md) | WP-6.10 (R3) |
| **Usage reporting** (FR-ADM-006, FR-MOD-014) | Tokens (input, output, cached, reasoning), calls, documents, pages and storage per workspace, user, feature and model, daily, with CSV export | WP-2.7 (R1) for model usage; WP-9.3 (R3) for the rest |
| **Quotas** (FR-ADM-007) | Per workspace: storage, documents, pages per month, tokens per month, concurrent runs; a soft-warning and a hard-stop threshold; checked when an upload, ingestion, run or completion starts; a hard stop answers `quota.exceeded` | WP-9.3 (R3) |
| **Data retention** (FR-ADM-012) | Retention periods for conversations, run history, logs, audit records, temporary files and soft-deleted resources, with per-workspace overrides and scheduled purging | WP-9.3 (R3) |
| **Workspace export** (NFR-PRIV-004) | Owners and admins export a workspace's configuration and content as a documented archive, without secrets, through a time-limited download | WP-9.3 (R3) |
| **Per-workspace trace export** (FR-ADM-009) | A workspace registers its own OTLP endpoint; only its generative-AI spans are forwarded, for teams using an LLM-observability product | WP-9.8 (R3) |
| **Search store maintenance** (design 03 §13.1) | Available (WP-5.13): `prismrag admin search migrate --target qdrant`, `verify --target qdrant [--samples n]` and `rebuild [--dataset id]`, each with `--wait` to follow its operation; see [Database and migrations](../operate/database-and-migrations.md#move-the-search-store-to-qdrant) | WP-5.13 (R2) |
| **Other operations commands** | `prismrag admin users …`, `settings get\|set`, `plugins list`, `models install`, `secrets rotate`, `diagnostics` (masked configuration, versions and recent errors) | WP-9.4 (R3) |
| **Backup, restore and upgrades** (FR-ADM-010, 011) | Documented and exercised procedures; zero-downtime upgrade within a minor version | WP-9.12 (R3); see [Operating](../operate/README.md) |
| **Interface languages** (FR-ADM-013) | English now (with a pseudo-locale for testing); a localisation framework and at least four more languages, with right-to-left layout, by GA | WP-9.11 (R3) |

## Reference

### Administration routes available now

All but the last two require a platform administrator's session; anyone else, and any API key, is refused.

| Route | Answers |
|---|---|
| `GET /api/v1/admin/settings` | `[{ name, description, scope, default, value }]`; `default` and `value` are JSON text, `value` only when set for the platform |
| `PUT /api/v1/admin/settings/{name}` | `204`; `setting.unknown` (404), `setting.invalid` (400, with a field message), `setting.wrong_scope` (400) |
| `GET /api/v1/admin/audit` | `[AuditEventResponse]` |
| `GET /api/v1/admin/audit/export` | JSON lines |
| `GET /api/v1/admin/audit/verify` | `{ checked, intact, firstBroken }` |
| `GET /api/v1/system/info` | System information (anonymous) |
| `GET /api/v1/system/providers` | `[{ instance, state, since }]`: each model provider instance whose circuit has changed state in this host, with `closed`, `open` or `half-open` |
| `GET /api/v1/operations/{operationId}` | An operation of the current workspace (any member); `operation.not_found` (404) |

### Where the audit log and settings live

Tables `audit_events` (append-only, hash-chained; the hash is taken of the time cut to the microsecond, as PostgreSQL stores it), `platform_settings` and `workspace_settings`, in the Platform module's schema. See [Domain and data](../architecture/domain-and-data.md).

## Related

- [Workspaces and accounts](workspaces-and-accounts.md) · [APIs, SDKs and the CLI](apis-sdks-and-cli.md) · [Operating Prism-RAG](../operate/README.md) · [Configuration](../operate/configuration.md) · [Monitoring and health](../operate/monitoring-and-health.md)
- Requirements: [FR-ADM](../../../product/02-functional-requirements.md#21-administration-and-operations-fr-adm), [FR-ID-040](../../../product/02-functional-requirements.md#1-identity-and-workspaces-fr-id)
- Design: [operations interface](../../../design/07-api-security-operations.md#11-operations-interface), [configuration](../../../design/07-api-security-operations.md#8-configuration), [health](../../../design/07-api-security-operations.md#74-health)
- Work packages: WP-1.11 in [Phase 1](../../../implementation/02-phase-1-platform-core.md); WP-9.2, 9.3, 9.8 in [Phase 9](../../../implementation/10-phase-9-general-availability.md)
- Code: [Platform module](../../src/Modules/Platform/)
