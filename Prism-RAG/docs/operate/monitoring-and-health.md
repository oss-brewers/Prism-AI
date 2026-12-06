# Monitoring and health

**Level:** Beginner → Advanced · **Status:** Partly available — the health endpoints, OpenTelemetry logs, metrics and traces with OTLP export, the Aspire dashboard, the job metrics, the audit log, host heartbeats and the admin console's system status exist; dashboards and alert rules, the telemetry content policy and per-workspace trace export arrive with WP-9.8 (release R3)

## In short

Every Prism-RAG host answers two health probes: `/health/live` (the process is up) and `/health/ready` (it can take work). Every host emits logs, metrics and traces through OpenTelemetry, and sends them over OTLP to whatever collector `OTEL_EXPORTER_OTLP_ENDPOINT` names; in local development that is the Aspire dashboard. Security-relevant actions — sign-in, key creation, membership and settings changes — are written to an append-only audit log whose hash chain an administrator can verify.

## Fundamentals

### Three kinds of signal

| Signal | Answers | Where it comes from |
|---|---|---|
| **Logs** | What happened, in words | `ILogger` with source-generated messages, exported through OpenTelemetry with formatted messages and scopes |
| **Metrics** | How much, how fast, how many waiting | ASP.NET Core, HttpClient and .NET runtime instrumentation, plus every meter whose name starts with `PrismRag.` |
| **Traces** | Which steps one request or job went through, and how long each took | ASP.NET Core and HttpClient instrumentation, plus every activity source whose name starts with `PrismRag.` |

All three are set up once for every host by [`PrismRag.ServiceDefaults`](../../src/BuildingBlocks/PrismRag.ServiceDefaults/ServiceDefaultsExtensions.cs). Requests to `/health/*` are left out of the traces, because a probe every few seconds would bury the traces that matter.

A trace follows work across process boundaries: a scheduled job carries the trace of the change that scheduled it, so an API request and the job it caused appear as one trace.

### Liveness and readiness

| Endpoint | Checks | Use it for |
|---|---|---|
| `/health/live` | Only the checks tagged `live`: today the check `self`, which always passes while the process runs | A liveness probe: restart the process when it stops answering |
| `/health/ready` | Every registered check, including `plugins` (the health of every enabled plugin) and `model-providers` (the circuits of the model provider instances) | A readiness probe: send traffic or work only when it passes |

Both endpoints use the framework's health-check responses: the body is `Healthy`, `Degraded` or `Unhealthy`; `Unhealthy` is answered with status 503, the other two with 200. The `model-providers` check is `Degraded` while any instance's circuit is open or half-open, and names them; it is never `Unhealthy`, since one provider being down does not stop a host from taking work. Platform administrators see each instance at `GET /api/v1/system/providers`. The `plugins` check reports:

- **Unhealthy** when a plugin that serves a selected infrastructure port (the queue, the blob store, the secret store and so on) is unhealthy;
- **Degraded** when some other plugin has trouble: this is reported but does not take the host out of service;
- **Healthy** otherwise.

Both the API host and the worker serve these endpoints; the worker's web server exists for them alone.

**Designed:** readiness that also checks the database, search store and blob store according to the host's roles (design document 07, section 7.4). Today the database is checked at start-up by the schema version guard, and the stores through their plugins' health checks.

## Tasks

### Watch everything locally: the Aspire dashboard

Start the application model (`dotnet run --project src/Hosts/PrismRag.AppHost`; see [Run it locally](../getting-started/run-locally.md)). The console prints the dashboard address. The dashboard shows:

- **Resources:** `postgres`, `migrator`, `api`, `worker` and `web`, with their state and health. The API host and the worker are health-checked on `/health/ready`.
- **Console logs** and **structured logs** of each resource.
- **Traces** across the API host and the worker (incoming requests, outgoing HTTP calls, dispatching, jobs and event consumers).
- **Metrics**, including the job metrics below.

The application model sets `OTEL_EXPORTER_OTLP_ENDPOINT` for every project it starts, so nothing needs configuring.

> **Not yet confirmed by a person.** WP-0.10 and WP-1.4 each wait for one manual look at the dashboard: that traces, metrics and logs of both hosts are shown, and that `prismrag.jobs.queue.depth` and `prismrag.jobs.queue.age` of the queue `ingestion` appear. The automated tests pass; the visual check is what remains (see [Current status](../current-status.md)).

### Send telemetry to your own collector

Set the standard OpenTelemetry variables on each host:

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://otel-collector:4317'
$env:OTEL_SERVICE_NAME = 'prismrag-api'
```

With `OTEL_EXPORTER_OTLP_ENDPOINT` set, the host adds the OTLP exporter for logs, metrics and traces; without it, nothing is exported. The other `OTEL_EXPORTER_OTLP_*` variables of the OpenTelemetry SDK (protocol, headers) apply as usual. `GET /api/v1/system/info` reports whether export is configured and under which service name.

### Check health from a script

```powershell
curl -fsS http://localhost:8080/health/ready
```

`-f` makes `curl` fail on the 503 of an unhealthy host.

### Watch the system status

A platform administrator opens **System status** in the web client, or calls `GET /api/v1/admin/status` with their session. It shows the health of the database and of every selected provider, checked when asked; every host heard from in the last day, with its roles, version and last heartbeat (each host writes one every 15 seconds to `host_heartbeats`, and one silent for more than 30 seconds is **missing**); the depth, age and dead letters of every queue a running host serves; and the jobs and runs in flight. See [Administration](../guide/administration.md#system-status).

### Read and verify the audit log

A platform administrator can:

| Request | Returns |
|---|---|
| `GET /api/v1/admin/audit` | The audit records |
| `GET /api/v1/admin/audit/export` | The audit log as JSON lines (`application/x-ndjson`) |
| `GET /api/v1/admin/audit/verify` | `{"checked": …, "intact": …, "firstBroken": …}`: whether the hash chain is unbroken, and the first record that breaks it |

Each record holds a sequence number, the time, the action, the actor, the workspace, the target and the outcome. Records are appended, never changed, and each one's hash covers the one before.

## Reference

### Metrics that exist today

| Meter | Instrument | Unit | Meaning |
|---|---|---|---|
| `PrismRag.Jobs` | `prismrag.jobs.queue.depth` (gauge, by `queue`) | `{job}` | Jobs ready to be leased |
| `PrismRag.Jobs` | `prismrag.jobs.queue.age` (gauge, by `queue`) | `s` | How long the oldest ready job has waited |
| `PrismRag.Jobs` | `prismrag.jobs.queue.dead` (gauge, by `queue`) | `{job}` | Jobs set aside (dead-lettered) |
| `PrismRag.Jobs` | `prismrag.jobs.duration` (histogram) | `s` | How long a job ran |
| `PrismRag.Jobs` | `prismrag.jobs.outcomes` (counter) | `{job}` | Jobs that ended, by outcome |
| `PrismRag.Plugin.secrets.dataprotection` | `prismrag.secrets.reveals` (counter) | `{reveal}` | Secrets revealed |

The queue gauges are refreshed every `PrismRag:Jobs:StatisticsInterval` (15 s by default), and only for the queues the host serves. Plus the standard ASP.NET Core, HttpClient and .NET runtime metrics.

### Activity sources that exist today

| Source | Covers |
|---|---|
| `PrismRag.Dispatching` | The request dispatcher's handling of commands and queries |
| `PrismRag.Messaging` | Integration-event consumers and the subscription host |
| `PrismRag.Jobs` | Job execution in the worker |
| `PrismRag.Plugin.<plugin id>` | Each plugin's own spans and meter |
| The host's application name | Host-level spans |

### Audited actions

`auth.sign_in`, `auth.sign_out`, `auth.bootstrap`, `auth.password_change`, `auth.password_reset`, `api_key.create`, `api_key.revoke`, `workspace.create`, `workspace.rename`, `workspace.delete`, `workspace.transfer`, `workspace.member_invite`, `workspace.member_remove`, `workspace.member_leave`, `workspace.member_role_change`, `workspace.invitation_accept`, `workspace.invitation_decline`, `workspace.invitation_revoke`, `setting.change`, `setting.reset`, the admin console's `admin.*` actions, `job.redrive` and `job.discard` (see [Administration](../guide/administration.md#reading-exporting-and-verifying)).

### Designed, not yet built

| Item | Arrives with |
|---|---|
| Npgsql/EF Core, `Microsoft.Extensions.AI` and Agent Framework instrumentation in traces (design document 07, section 7.1) | With the work packages that bring model calls (Phase 2) and agents (Phase 6); database instrumentation is not yet registered |
| `prismrag admin jobs`, and the system status from `prismrag admin status` | WP-9.4 (R3); the API and the console have them now ([Administration](../guide/administration.md#system-status)) |
| Telemetry content policy (no prompt, completion or document text recorded by default; opt-in capture through the redactor) | WP-9.8 (R3) |
| Per-workspace trace export to a workspace's own OTLP endpoint | WP-9.8 (R3) |
| Dashboards and alert rules under `deploy/observability/` (queue age, error rate, provider breaker, dead letters, disk and memory) | WP-9.8 (R3) |
| `docs/operate/telemetry.md`: signals, attributes and content policy in full | WP-9.8 (R3) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` set through a Compose `observability` profile with a collector and dashboard | WP-8.11 (R4) |

## Related

- [Scaling and resilience](scaling-and-resilience.md) — what the queue metrics mean for scaling
- [Troubleshooting](troubleshooting.md)
- [Security hardening](security-hardening.md) — log redaction
- [Administration guide](../guide/administration.md)
- Design document 07, [section 7 (observability)](../../../design/07-api-security-operations.md)
- [Phase 9, WP-9.2 and WP-9.8](../../../implementation/10-phase-9-general-availability.md)
