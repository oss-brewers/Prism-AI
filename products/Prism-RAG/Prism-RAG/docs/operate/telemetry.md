# Telemetry: signals, attributes and content policy

**Level:** Intermediate → Advanced · **Status:** Available — the traces, metrics and logs below, the content policy, and the dashboards and alert rules under `deploy/observability/`. Open: the spans the low-level design names (`rag.retrieve`, `rag.answer`, `rag.strategy.round` and the others of L11, section 5) are not all emitted yet, and there are no dashboard panels for extraction units or communities, which have no instruments

## In short

Every Prism-RAG host emits traces, metrics and logs through OpenTelemetry and exports them over OTLP when
`OTEL_EXPORTER_OTLP_ENDPOINT` is set ([Monitoring and health](monitoring-and-health.md#send-telemetry-to-your-own-collector)).
One trace follows a piece of work end to end: the request, the retrieval, the model calls, and the job it queued, on
whichever host each runs. By default no question, passage, answer, document text or secret is recorded. Model calls are
Prism Gateway's spans and metrics, made in the same process under whichever Prism-RAG span made the call. Six dashboards
and eight alert rules ship with the deployment assets.

## Fundamentals

### What one trace covers

| Step | Span | Source |
|---|---|---|
| The API request | `POST /rag/v1/…` (server) | `Microsoft.AspNetCore` |
| A command or query | its type's name | `Prism.Rag.Dispatching` |
| An integration event handled | `consume <event>` (consumer), continuing the trace of the change that raised it | `Prism.Rag.Messaging` |
| A job | `job <type>` (consumer), continuing the trace of what queued it | `Prism.Rag.Jobs` |
| A stage of an ingestion run | `ingestion.stage <stage>`, on whichever replica executes it | `Prism.Rag.Runs` |
| A retrieval | `retrieve` | `Prism.Rag.Retrieval` |
| A model call | `prism.gateway.call`, after the OpenTelemetry generative-AI conventions: operation, model, connection, feature and lane | `Prism.Gateway` |
| An outbound call | `GET`, `POST` … (client) | `System.Net.Http` |
| A plugin's own work | as the plugin names it | `Prism.Rag.Plugin.<plugin id>` |

The trace context crosses the outbox and the job queue as a W3C `traceparent`: an upload, the ingestion job it queued,
each stage of the run and the embedding calls of the run form one trace. A caller's run and session, sent as
`X-Prism-Run-Id` and `X-Prism-Session-Id`, are put on Prism-RAG's spans and passed to Prism Gateway as tags.

### Attributes Prism-RAG adds

| Attribute | On | Meaning |
|---|---|---|
| `prism.tenant.id` | Every span and log record made inside a tenant's scope | The tenant the work belongs to |
| `prism.rag.job.id`, `.queue`, `.attempt`, `.outcome` | Job spans | The job, its queue, its attempt and how it ended |
| `prism.rag.stage` | Stage spans | The ingestion stage |
| `prism.rag.retrieval.datasets`, `prism.rag.retrieval.results`, `prism.rag.retrieval.strategy` | Retrieval spans | How many datasets were searched, how many results returned, and the strategy that answered |
| `prism.rag.request.kind`, `prism.rag.error.code` | Dispatch and retrieval spans | Command or query; the stable code of a failure |
| `gen_ai.operation.name`, `gen_ai.request.model`, `prism.gateway.connection`, `prism.gateway.feature`, `prism.gateway.lane` | Model spans | The generative-AI conventions and the gateway's own: operation, model, connection, the Prism-RAG feature that called (such as `answers.generate`, `retrieval.grade`, `ingestion.extract`) and its lane |

Logs are structured (`ILogger` with source-generated messages) and carry the trace and span ids of the work that wrote
them and, inside a tenant's scope, `prism.tenant.id`.

### Content policy

By default the telemetry records sizes, counts, identifiers and timings only: no question, passage, answer, document
text, prompt or secret. A question appears only as its length and hash.

- **Model content** is recorded on a model span only when **both** the deployment's `Prism:Gateway:Telemetry:CaptureContent`
  and the tenant's own setting in Prism Gateway allow it, and, when Prism-RAG's redactor is on, after it ran. Neither
  switch alone records anything. See Prism Gateway's documentation for the tenant's setting.
- **Secrets** never reach a log record or a span: every value the secret store revealed or stored in the process is
  masked (`***`) wherever it appears, and log properties whose names look like a secret's (`password`, `token`,
  `apiKey`…) are masked whatever their value.
- **Addresses** of outbound calls are recorded without the values of their query and without a credential in the path.

`TelemetryContentTests` checks the default: an ingested document and an answer leave neither content nor a credential in
any span, log record or metric.

The platform's per-workspace trace export (a workspace's own OTLP endpoint) left with the re-scope; model spans by tenant
are Prism Gateway's to export.

## Tasks

### Install the dashboards and alert rules

`deploy/observability/` holds:

| File | What |
|---|---|
| `grafana/dashboards/requests.json` | Request rate, errors (5xx share) and latency per route, client errors (4xx) by status; the hosts' memory and temporary disk; secret reveals |
| `grafana/dashboards/queues.json` | Depth, age and dead letters per queue; jobs ended and their duration per type |
| `grafana/dashboards/ingestion.json` | Ingestion runs by status, their duration, each stage's duration and failures, the ingestion queue, embedding tokens; extraction and compile stages by outcome, the extraction stage's duration, extraction and enrichment tokens |
| `grafana/dashboards/retrieval.json` | Retrievals, latency (whole and per step), hits and candidates, empty retrievals, the query vector cache's hit rate; corrective rounds, passages graded by grade and the share found irrelevant, unsupported sentences removed from answers |
| `grafana/dashboards/models.json` | Model calls through Prism Gateway, failures, the gateway's overhead and tokens per connection and model; dropped usage records |
| `grafana/dashboards/sources.json` | Data-source sync and prune jobs by type and outcome, the sync jobs' duration, the `connectors` queue's ready jobs, age and dead letters |
| `prometheus/alerts.yaml` | The alert rules below |

The dashboards are in the JSON model of Grafana (import them, choosing a Prometheus data source; Prism-RAG does not ship
Grafana itself) and the rules are a Prometheus rule file, which Prometheus, Mimir, Thanos and VictoriaMetrics load. Both
read the metrics as an OpenTelemetry collector's Prometheus exporter names them. The collector of the Standard profile's
`observability` profile offers them at `otel-collector:8889` on the backend network: add that target to your Prometheus,
with `honor_labels: true`, and load `alerts.yaml`.

## Reference

### Metrics

| Meter | Instrument | Kind, unit | Attributes | In Prometheus |
|---|---|---|---|---|
| `Microsoft.AspNetCore.Hosting` | `http.server.request.duration` | histogram, s | `http.route`, `http.request.method`, `http.response.status_code`, `error.type` | `http_server_request_duration_seconds_*` |
| `Prism.Rag.Jobs` | `prism.rag.jobs.queue.depth` | gauge, `{job}` | `queue` | `prism_rag_jobs_queue_depth` |
| `Prism.Rag.Jobs` | `prism.rag.jobs.queue.age` | gauge, s | `queue` | `prism_rag_jobs_queue_age_seconds` |
| `Prism.Rag.Jobs` | `prism.rag.jobs.queue.dead` | gauge, `{job}` | `queue` | `prism_rag_jobs_queue_dead` |
| `Prism.Rag.Jobs` | `prism.rag.jobs.duration` | histogram, s | `queue`, `job_type`, `outcome` | `prism_rag_jobs_duration_seconds_*` |
| `Prism.Rag.Jobs` | `prism.rag.jobs.outcomes` | counter, `{job}` | `queue`, `job_type`, `outcome` | `prism_rag_jobs_outcomes_total` |
| `Prism.Rag.Runs` | `prism.rag.runs.node.duration` | histogram, s | `node_type`, `outcome` | `prism_rag_runs_node_duration_seconds_*` |
| `Prism.Rag.Runs` | `prism.rag.runs.ended` | counter, `{run}` | `kind`, `status` | `prism_rag_runs_ended_total` |
| `Prism.Rag.Runs` | `prism.rag.runs.duration` | histogram, s | `kind`, `status` | `prism_rag_runs_duration_seconds_*` |
| `Prism.Gateway` | `prism.gateway.model.tokens` | counter, `{token}` | `gen_ai.operation.name`, `gen_ai.request.model`, `prism.gateway.connection`, `prism.gateway.feature`, `prism.gateway.lane`, `prism.gateway.token.type` | `prism_gateway_model_tokens_total` |
| `Prism.Gateway` | `prism.gateway.call.overhead` | histogram, s | as above, without the token type | `prism_gateway_call_overhead_seconds_*` |
| `Prism.Gateway` | `prism.gateway.model.errors` | counter, `{attempt}` | `error.type` | `prism_gateway_model_errors_total` |
| `Prism.Gateway` | `prism.gateway.usage.dropped` | counter, `{record}` | | `prism_gateway_usage_dropped_total` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.duration` | histogram, ms | | `prism_rag_retrieval_duration_milliseconds_*` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.step.duration` | histogram, ms | `step` | `prism_rag_retrieval_step_duration_milliseconds_*` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.candidates`, `prism.rag.retrieval.results` | histogram, `{chunk}` | | `prism_rag_retrieval_candidates_*`, `prism_rag_retrieval_results_*` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.empty` | counter, `{retrieval}` | | `prism_rag_retrieval_empty_total` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.cache.lookups` | counter, `{lookup}` | `outcome` (`hit`, `shared`, `miss`) | `prism_rag_retrieval_cache_lookups_total` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.corrections` (correction rounds of `corrective`) | counter | | `prism_rag_retrieval_corrections_total` |
| `Prism.Rag.Retrieval` | `prism.rag.retrieval.grades` (passages `corrective` graded) | counter | `grade` | `prism_rag_retrieval_grades_total` |
| `Prism.Rag.Retrieval` | `prism.rag.answers.unsupported` (sentences the answer check removed) | counter | | `prism_rag_answers_unsupported_total` |
| `Prism.Rag.Host` | `prism.rag.host.memory.used`, `prism.rag.host.memory.limit` | gauge, By | | `prism_rag_host_memory_used_bytes`, `…_limit_bytes` |
| `Prism.Rag.Host` | `prism.rag.host.disk.available`, `prism.rag.host.disk.capacity` | gauge, By | `path` (`temp`) | `prism_rag_host_disk_available_bytes`, `…_capacity_bytes` |
| `Prism.Rag.Plugin.secrets.dataprotection` | `prism.rag.secrets.reveals` | counter, `{reveal}` | | `prism_rag_secrets_reveals_total` |

The catalogue is [`TelemetryCatalog`](../../src/BuildingBlocks/PrismRag.Infrastructure/Telemetry/TelemetryCatalog.cs),
which the three strategy and answer counters are not yet in. `MetricsInventoryTests` checks that the end-to-end path of
the product emits each catalogued instrument, but those only a condition it does not create emits; `ObservabilityAssetsTests`
checks that the dashboards and rules read only catalogued instruments, and that each is on a dashboard. Each series also
carries `job` (the host's service name) and `instance` (its `service.instance.id`, the machine's name unless
`OTEL_RESOURCE_ATTRIBUTES` sets it).

### Alert rules

| Alert | Fires when | Severity |
|---|---|---|
| `PrismRagQueueAgeHigh`, `PrismRagQueueAgeCritical` | The oldest ready job of a queue has waited more than 5 or 30 minutes, for 5 minutes | warning, critical |
| `PrismRagApiErrorRateHigh` | More than 5% of a host's requests answer 5xx, for 10 minutes | critical |
| `PrismRagModelErrorRateHigh` | More than 20% of a connection's model calls fail, for 10 minutes | warning |
| `PrismRagDeadLetters` | A queue holds dead-lettered jobs, for 5 minutes | warning |
| `PrismRagUsageRecordsDropped` | Prism Gateway dropped usage records in the last 15 minutes | warning |
| `PrismRagDiskSpaceLow` | Less than 10% of a host's temporary disk is free, for 10 minutes | warning |
| `PrismRagMemoryHigh` | A host's working set is above 90% of the memory it may use, for 10 minutes | warning |

The volumes of PostgreSQL and the object store are watched by the platform that hosts them (the kubelet's volume metrics
or a node exporter).

### Configuration

| Key | Default | Meaning |
|---|---|---|
| `Prism:Rag:Telemetry:OtlpEndpoint` | *(none)* | Sets `OTEL_EXPORTER_OTLP_ENDPOINT` |
| `Prism:Gateway:Telemetry:CaptureContent` | `false` | The deployment's consent to model content on spans; the tenant must consent as well |
| `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES` | *(none)* | The standard OpenTelemetry variables |

## Related

- [Monitoring and health](monitoring-and-health.md)
- [Security hardening](security-hardening.md) — log redaction
- [Administration guide](../guide/administration.md)
- Low-level design [L11, section 5 (telemetry)](../../../design/low-level-design/L11-hosting-and-operations.md)
