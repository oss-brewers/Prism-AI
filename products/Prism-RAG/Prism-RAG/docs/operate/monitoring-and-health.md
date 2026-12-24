# Monitoring and health

**Level:** Beginner → Advanced · **Status:** Available — the health endpoints, OpenTelemetry logs, metrics and traces with OTLP export, the Aspire dashboard, the audit log, host heartbeats and the admin console's system status; the dashboards and alert rules, the telemetry content policy and the per-workspace trace export (WP-9.8, release R3) are described in [Telemetry](telemetry.md)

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

A trace follows work across process boundaries: a scheduled job carries the trace of the change that scheduled it, and a workflow run the trace of what started it, so an API request, the job it caused and the run that job started appear as one trace. The spans, attributes, metrics and content policy in full are in [Telemetry](telemetry.md).

### Liveness and readiness

| Endpoint | Checks | Use it for |
|---|---|---|
| `/health/live` | Only the checks tagged `live`: today the check `self`, which always passes while the process runs | A liveness probe: restart the process when it stops answering |
| `/health/ready` | Every registered check, including `database` (a query to the platform database, which must answer within two seconds), `plugins` (the health of every enabled plugin) and `model-providers` (the circuits of the model provider instances) | A readiness probe: send traffic or work only when it passes |

Both endpoints use the framework's health-check responses: the body is `Healthy`, `Degraded` or `Unhealthy`; `Unhealthy` is answered with status 503, the other two with 200. The `database` check is `Unhealthy` when the database refuses the connection, fails the query or does not answer within two seconds, as a paused or overloaded server does; the bound is shorter than the four seconds a container's health check waits for the answer, so the probe says "not ready" rather than nothing. It is not part of liveness: a lost database takes a host out of service, it does not restart it. The API host also asks the database every second with the same bound, and once it has not answered twice in a row, until it answers again, answers API requests `503 database.unavailable` with `Retry-After: 5` at once, a request already waiting on it included, instead of after the driver's timeouts; a host opens a connection within 5 seconds unless its connection string sets `Timeout`. The `model-providers` check is `Degraded` while any instance's circuit is open or half-open, and names them; it is never `Unhealthy`, since one provider being down does not stop a host from taking work. Platform administrators see each instance at `GET /api/v1/system/providers`. The `plugins` check reports:

- **Unhealthy** when a plugin that serves a selected infrastructure port (the queue, the blob store, the secret store and so on) is unhealthy;
- **Degraded** when some other plugin has trouble: this is reported but does not take the host out of service;
- **Healthy** otherwise.

Both the API host and the worker serve these endpoints; the worker's web server exists for them alone.

The database is checked by readiness and, at start-up, by the schema version guard; the search store, the blob store and the queue through their plugins' health checks (design document 07, section 7.4).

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

### Metrics and activity sources

Every instrument and source, with its attributes and its name in a Prometheus-compatible store, is listed in [Telemetry](telemetry.md#reference). The queue gauges are refreshed every `PrismRag:Jobs:StatisticsInterval` (15 s by default), and only for the queues the host serves.

### Audited actions

`auth.sign_in`, `auth.sign_out`, `auth.bootstrap`, `auth.password_change`, `auth.password_reset`, `api_key.create`, `api_key.revoke`, `workspace.create`, `workspace.rename`, `workspace.delete`, `workspace.transfer`, `workspace.member_invite`, `workspace.member_remove`, `workspace.member_leave`, `workspace.member_role_change`, `workspace.invitation_accept`, `workspace.invitation_decline`, `workspace.invitation_revoke`, `setting.change`, `setting.reset`, the admin console's `admin.*` actions, `job.redrive` and `job.discard` (see [Administration](../guide/administration.md#reading-exporting-and-verifying)).

### Designed, not yet built

| Item | Arrives with |
|---|---|
| Npgsql/EF Core instrumentation in traces (design document 07, section 7.1); the model, agent and workflow spans exist ([Telemetry](telemetry.md)) | Not yet planned in a work package: database instrumentation is not registered |
| A route for a workspace's opt-in to model content capture (`telemetry.capture_model_content`) | Not yet planned; the settings service sets it ([Telemetry](telemetry.md#opt-a-workspace-into-content-capture)) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` set through a Compose `observability` profile with a collector and dashboard | WP-8.11 (R4) |

## Related

- [Telemetry](telemetry.md) — signals, attributes, content policy, trace export, dashboards and alerts
- [Scaling and resilience](scaling-and-resilience.md) — what the queue metrics mean for scaling
- [Troubleshooting](troubleshooting.md)
- [Security hardening](security-hardening.md) — log redaction
- [Administration guide](../guide/administration.md)
- Design document 07, [section 7 (observability)](../../../design/07-api-security-operations.md)
- [Phase 9, WP-9.2 and WP-9.8](../../../implementation/10-phase-9-general-availability.md)
