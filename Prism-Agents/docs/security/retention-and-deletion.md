# Retention, deletion and export

This page explains how long Prism-Agents keeps what it stores, how content is deleted on request — a run, a session, a user's data, a whole
tenant — and the format of a tenant's export. All keys named here are in [the configuration reference](../operations/configuration.md).

## How long things are kept

| What | Kept for | Setting |
|---|---|---|
| A finished run, with its journal, context items and files | 90 days after it ended | `Prism:Agents:Retention:Runs` (empty keeps runs until deleted) |
| A file whose writing never finished | 24 hours | `Prism:Agents:Retention:UnfinishedFiles` |
| A session | Until deleted; with a period, it cannot be continued after it and may be purged (`session.expired`) | `Prism:Agents:Sessions:Retention` |
| Audit records | 24 months, by whole months | `prism-agents audit purge` ([the audit trail](audit-trail.md#purging-old-records)) |
| Usage records, model prices | Prism Gateway's own retention | Prism Gateway |

A tenant may set its own periods in its settings (`Retention`), within `Prism:Agents:Retention:Minimum` (1 day) and `Maximum` (no bound by
default); a value outside the bounds is refused with `settings.exceeds_deployment`.

### Who deletes expired content

Either a host process runs the retention service, or the operator runs a command on a schedule:

- **The retention service.** Set `Prism:Agents:Retention:Interval` (for example `01:00:00`) on the processes that should run it. One process
  at a time runs it, under a database lock, so you may set it on every worker. It deletes in batches of `BatchSize` (200), and it also
  carries out the tenant deletions that are due. It needs a management connection
  (`Prism:Agents:Stores:PostgreSql:ManagementConnectionString`) to find every tenant's work ([the database](../operations/database.md)).
- **The command.** Without an interval, run `prism-agents retention purge` from a scheduler:

  ```text
  prism-agents retention purge --connection "<application connection string>" --management-connection "<management connection string>"
  prism-agents retention purge --connection "<application connection string>" --tenant acme
  ```

  The command deletes Prism-Agents' rows only. It does not carry out tenant deletions, and does not erase what a durable run host keeps of the
  runs it deletes; a host process running the retention service does both. Prefer the service when you use the Prism AI Workflow run host.

## Deleting on request

`ITenantAdministration` deletes a tenant's data on request, for a data-subject request or a user who leaves. Each operation needs
`data.delete` in the tenant and is recorded as `data.delete` in the audit trail; audit records themselves are kept.

| Operation | Deletes | HTTP route of the server package |
|---|---|---|
| `DeleteRunAsync` | A run that has ended, with the runs it started, their journals, context items and files, and what the run host holds of them. A run that has not ended is refused with `run.not_ended` | `DELETE /runs/{runId}` |
| `DeleteSessionAsync` | A session: its messages and state, its runs as above, and the session's tags in Prism Gateway's usage records. A session that a run is advancing is refused with `session.busy` | `DELETE /sessions/{sessionId}` |
| `DeleteUserDataAsync` | Everything Prism-Agents holds of a user: the user's sessions and runs, what every registered `IUserDataEraser` holds for the user (such as long-term memory), and the user's tags in Prism Gateway's usage records | `DELETE /users/{userId}/data` |
| `DeleteUserMemoryAsync` | A user's long-term memory, through the registered erasers | `DELETE /users/{userId}/memory` |

If your application keeps its own data about users, register an `IUserDataEraser` so that the same requests reach it
([extension points](../extending/README.md#erasing-a-users-data)). What Prism-RAG holds is deleted through Prism-RAG.

## Deleting a tenant

A tenant deletion is a long-running operation that survives restarts:

1. An operator requests it (`RequestDeletionAsync`, `POST /admin/tenants/{tenant}/deletion`, or `prism-agents tenants delete`). New runs are
   refused at once with `tenant.deleting`.
2. For `Prism:Agents:Tenancy:DeletionGrace` (7 days) nothing is deleted, and the request can be withdrawn (`WithdrawDeletionAsync`,
   `prism-agents tenants delete --withdraw`).
3. After the grace period, a host process running the retention service deletes every run, session, file, setting and quota of the tenant,
   what the run host holds, and what each `IUserDataEraser` holds for the tenant.
4. It must finish within `Prism:Agents:Tenancy:DeletionDeadline` (30 days from the request). An instance that finds a deletion past its
   deadline reports the health check `prism-agents-tenant-deletions` as degraded ([health](../operations/health.md)).

`GetOperationAsync` (or `GET /admin/tenants/{tenant}/operations/{operationId}`) shows the operation's state, the time before which it will
not start, its deadline and whether it is overdue. The tenant's audit records are kept for their own retention. What Prism Gateway,
Prism-RAG or a memory provider holds for the tenant is deleted through that system.

Before deleting a tenant, export it if the tenant or your contract needs a copy.

## The tenant export

`ExportAsync` (`GET /admin/tenants/{tenant}/export`, `prism-agents tenants export`) writes one zip archive of everything Prism-Agents holds
for a tenant. It needs `tenants.export` and is recorded as `tenant.export`. Content is written decrypted, because the archive is the
tenant's own copy: store and transfer it accordingly.

| Entry | Holds |
|---|---|
| `manifest.json` | `format` (`prism-agents.tenant-export`), `version` (1), `tenant`, `exported_at`, `files` (the number of records in each entry), `content` (`decrypted`) and `not_included` (what the archive leaves out, and why) |
| `tenant.ndjson` | The tenant's record |
| `settings.ndjson` | Its settings, with secret references, never secret values |
| `quotas.ndjson` | Its own quota limits |
| `sessions.ndjson`, `messages.ndjson` | Its sessions and their messages |
| `runs.ndjson`, `steps.ndjson`, `context_items.ndjson`, `events.ndjson` | Its runs, their steps, the context items they used and their events |
| `files.ndjson` | The records of its files: name, media type, origin, size and SHA-256 |
| `files/<id>` | The content of each file |
| `operations.ndjson` | Its operations: deletions, exports, data deletions |
| `audit.ndjson` | Its audit chain, as an audit export that verifies by itself ([the format](audit-trail.md#the-export-format)) |

Each `.ndjson` entry is newline-delimited JSON, one record per line, with member names in snake case. The archive does not include
checkpoints (they hold a cursor and no content), long-term memory and Prism-RAG's data (each system's own export), Prism Gateway's usage
records and settings (Prism Gateway's export), or secret values.

Verify the audit part of an export with `prism-agents audit verify --file audit.ndjson` after extracting it.
