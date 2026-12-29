# Monitoring and health

**Level:** Beginner → Advanced · **Status:** Available — the health endpoints, OpenTelemetry logs, metrics and traces with OTLP export, the system status of the administration API and the audit sink; the spans, metrics, content policy, dashboards and alert rules are described in [Telemetry](telemetry.md)

## In short

Every Prism-RAG host answers two health probes: `/health/live` (the process is up) and `/health/ready` (it can take
work). Every host emits logs, metrics and traces through OpenTelemetry, and sends them over OTLP to whatever collector
`OTEL_EXPORTER_OTLP_ENDPOINT` names. Security-relevant actions — keys made and revoked, grants, templates published,
tenants erased — are written to the deployment's audit sink: the log by default, or the host's own audit trail when
Prism-RAG runs inside another host. An administrator of the deployment reads the state of the stores, queues and plugins
from `GET /rag/v1/admin/status`.

## Fundamentals

### Three kinds of signal

| Signal | Answers | Where it comes from |
|---|---|---|
| **Logs** | What happened, in words | `ILogger` with source-generated messages, exported through OpenTelemetry with formatted messages and scopes |
| **Metrics** | How much, how fast, how many waiting | ASP.NET Core, HttpClient and .NET runtime instrumentation, plus the meters `Prism.Rag.*` and Prism Gateway's `Prism.Gateway` |
| **Traces** | Which steps one request or job went through, and how long each took | ASP.NET Core and HttpClient instrumentation, plus the activity sources `Prism.Rag.*` and Prism Gateway's |

All three are set up once for every host by
[`PrismRag.ServiceDefaults`](../../src/BuildingBlocks/PrismRag.ServiceDefaults/ServiceDefaultsExtensions.cs). Requests
to `/health/*` are left out of the traces, because a probe every few seconds would bury the traces that matter.

A trace follows work across process boundaries: a job carries the trace of the change that queued it, so an upload, the
ingestion job it queued and each stage of the run appear as one trace. A caller that sends `X-Prism-Run-Id` (and
`X-Prism-Session-Id`) has the value on Prism-RAG's spans and passed to Prism Gateway, so that an agent's run shows the
retrievals and model calls made for it. The spans, attributes, metrics and content policy in full are in
[Telemetry](telemetry.md).

### Liveness and readiness

| Endpoint | Checks | Use it for |
|---|---|---|
| `/health/live` | Only the checks tagged `live`: the check `self`, which passes while the process runs | A liveness probe: restart the process when it stops answering |
| `/health/ready` | Every registered check: the relational store (a query that must answer within two seconds), the plugins that serve the selected infrastructure ports (the search store, the blob store, the queue, the secret store), and, on a host with the ingestion role, the parser host pool | A readiness probe: send traffic or work only when it passes |

Both endpoints use the framework's health-check responses: the body is `Healthy`, `Degraded` or `Unhealthy`;
`Unhealthy` is answered with status 503, the other two with 200.

- **The database** check is `Unhealthy` when the database refuses the connection, fails the query or does not answer
  within two seconds. It is not part of liveness: a lost database takes a host out of service, it does not restart it.
  The API host also asks the database every second and, once it has not answered twice in a row, answers requests that
  need it `503 database.unavailable` with `Retry-After: 5` at once, until it answers again.
- **The plugins** check is `Unhealthy` when a plugin that serves a selected infrastructure port is unhealthy, and
  `Degraded` when another plugin has trouble.
- **The parser host** check is `Degraded` while no child process can be started.
- **Prism Gateway's providers** are not part of readiness (L11, section 4): one model provider being down does not stop
  a host from taking work, and retrieval without model steps still answers. Prism-RAG's API does not report
  their state; Prism Gateway's own operations do ([Prism Gateway operations](../../../../Prism-Gateway/docs/operations.md)).

Both the API host and the worker serve these endpoints; the worker's web server exists for them alone. A host is ready
within 30 seconds of start.

## Tasks

### Send telemetry to your own collector

Set the standard OpenTelemetry variables on each host, or `Prism:Rag:Telemetry:OtlpEndpoint`, which the deployment files
use:

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://otel-collector:4317'
$env:OTEL_SERVICE_NAME = 'prism-rag-api'
```

With an endpoint set, the host adds the OTLP exporter for logs, metrics and traces; without it, nothing is exported. The
Standard profile's `observability` profile starts a collector and a dashboard on this machine
([Deployment profiles](deployment-profiles.md)). `GET /rag/v1/system/info` reports whether export is configured and
under which service name.

### Check health from a script

```powershell
curl -fsS http://localhost:8080/health/ready
```

`-f` makes `curl` fail on the 503 of an unhealthy host.

### Watch the system status

An administrator of the deployment calls `GET /rag/v1/admin/status`, or runs `prism-rag admin status`. It shows the
health of the database and of every selected provider, checked when asked; every host heard from recently, with its
roles, version and last heartbeat; the depth, age and dead letters of every queue a running host serves; and the work in
flight. `GET /rag/v1/admin/plugins` lists the plugins with their versions and health, and
`GET /rag/v1/admin/jobs/dead-letters` the jobs set aside ([Administration](../guide/administration.md)).

### Read the audit records

Prism-RAG writes an audit record for each security-relevant action, after the change committed, through the outbox:
so a record exists if and only if the change does. The record holds the actor's kind and subject, the tenant, the
action, the target, the outcome and the trace id, and never content: identifiers, hashes, counts and the names of
settings only.

| Where the records go | How |
|---|---|
| The log (the default) | One structured record at level Information, category `PrismRag.Audit`, every field a property. Keep the log where it cannot be changed, for as long as your policy says |
| The host's audit trail | A host that embeds Prism-RAG supplies its own sink with `UseAuditSink<T>()`; in the suite's host the records go to Prism-Agents' audit trail, with the action prefixed `rag.` ([Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)) |

The platform's audit table and its routes (`/admin/audit`, `export`, `verify`) left with the re-scope: the hash chain is
now the audit trail's of the host that keeps the records.

## Reference

### Metrics and activity sources

Every instrument and source, with its attributes and its name in a Prometheus-compatible store, is listed in
[Telemetry](telemetry.md#reference). The queue gauges are refreshed every `Prism:Rag:Jobs:StatisticsInterval` (15 s by
default), and only for the queues the host serves.

### Audited actions

As designed: datasets created, changed, deleted and their template pins changed; documents deleted and their access
changed; grants added and removed; keys made and revoked; templates published and retired; skill versions added; data
sources created, their credentials changed and deleted, and prunes confirmed; a user's memory forgotten; a tenant's
limits changed, the tenant erased or exported; the index migrated or rebuilt and a dataset re-embedded; a refused action
(`access.denied`); and each use of the system scope. Settings changes (`setting.change`) and uploads quarantined are
recorded as well. The list is [design document 08](../../../design/design/08-access-tenancy-and-security.md), section 9;
retrievals are telemetry, not audit records.

## Related

- [Telemetry](telemetry.md) — signals, attributes, content policy, dashboards and alerts
- [Scaling and resilience](scaling-and-resilience.md) — what the queue metrics mean for scaling
- [Troubleshooting](troubleshooting.md)
- [Security hardening](security-hardening.md) — log redaction
- [Administration guide](../guide/administration.md)
- Low-level design [L11, sections 4 and 5](../../../design/low-level-design/L11-hosting-and-operations.md), [L09, section 8 (the audit sink)](../../../design/low-level-design/L09-access-and-security.md)
