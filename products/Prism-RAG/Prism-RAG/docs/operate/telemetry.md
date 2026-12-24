# Telemetry: signals, attributes and content policy

**Level:** Intermediate → Advanced · **Status:** Available — the traces, metrics and logs below, the content policy, the per-workspace trace export, and the dashboards and alert rules under `deploy/observability/` (WP-9.8, release R3)

## In short

Every Prism-RAG host emits traces, metrics and logs through OpenTelemetry and exports them over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set ([Monitoring and health](monitoring-and-health.md#send-telemetry-to-your-own-collector)). One trace follows a user action end to end: the request, the retrieval, the model calls, the job it queued and the workflow run that job started, on whichever host each runs. By default no prompt, completion, document text or secret is recorded. A workspace may also send its own model spans to its own OTLP endpoint, such as an LLM-observability product. Six dashboards and nine alert rules ship with the deployment assets.

## Fundamentals

### What one trace covers

| Step | Span | Source |
|---|---|---|
| The API request | `POST /api/v1/…` (server) | `Microsoft.AspNetCore` |
| A command or query | its type's name, such as `CreateWorkspaceCommand` | `PrismRag.Dispatching` |
| An integration event handled | `consume <event>` (consumer), continuing the trace of the change that raised it | `PrismRag.Messaging` |
| A job | `job <type>` (consumer), continuing the trace of what queued it | `PrismRag.Jobs` |
| A workflow run (ingestion pipeline, agent, canvas workflow) | `run <kind>`, continuing the trace of what started the run, then the framework's `workflow.session`, `invoke_workflow` and one `executor.process <type>:<node>` per node | `PrismRag.Runs` |
| A retrieval | `retrieve` | `PrismRag.Retrieval` |
| A chat turn | `chat.completion`, and `invoke_agent <assistant>` | `PrismRag.Conversations`, `PrismRag.Agents` |
| A model call | `chat <model>`, `embeddings <model>` (client), after the OpenTelemetry generative-AI conventions | `PrismRag.Models` |
| An outbound call | `GET`, `POST` … (client) | `System.Net.Http` |
| A plugin's own work | as the plugin names it | `PrismRag.Plugin.<plugin id>` |

The trace context crosses the outbox, the job queue and the run store as a W3C `traceparent`: an upload, the ingestion job it queued, the pipeline run, each stage and the embedding calls of the run form one trace. A run executed on another replica, or resumed after a host died, continues the same trace (`runs.trace_parent`).

### Attributes Prism-RAG adds

| Attribute | On | Meaning |
|---|---|---|
| `prismrag.workspace.id` | Every span and log record made inside a workspace's scope | The workspace the work belongs to |
| `prismrag.job.id`, `.queue`, `.attempt`, `.outcome` | Job spans | The job, its queue, its attempt and how it ended |
| `prismrag.run.id`, `prismrag.run.resumed` | Run spans | The workflow run, and whether this segment resumed it |
| `prismrag.retrieval.datasets`, `prismrag.retrieval.results` | Retrieval spans | How many datasets were searched and results returned |
| `prismrag.request.kind`, `prismrag.error.code` | Dispatch and retrieval spans | Command or query; the stable code of a failure |
| `prismrag.assistant`, `prismrag.conversation` | Chat turns | The assistant and the conversation |
| `gen_ai.operation.name`, `gen_ai.provider.name`, `gen_ai.request.model`, `gen_ai.response.model`, `gen_ai.usage.input_tokens`, `gen_ai.usage.output_tokens`, `gen_ai.request.*` | Model and agent spans | The generative-AI conventions: operation, provider, model, token usage and the request's parameters |

Logs are structured (`ILogger` with source-generated messages) and carry the trace and span ids of the work that wrote them and, inside a workspace's scope, `prismrag.workspace.id`.

### Content policy

By default the telemetry records sizes, counts, ids and timings only: no prompt, completion, document text, tool payload or secret (design document 07, section 7.2).

- **Model content** is recorded on a model span (`gen_ai.input.messages`, `gen_ai.output.messages`) only when **both** switches are on: the deployment's `PrismRag:Models:Gateway:CaptureContent` and the workspace's runtime setting `telemetry.capture_model_content`. What is recorded is what was sent, after the redaction hook (`IRedactor`) ran. Neither switch alone records anything.
- **Secrets** never reach a log record or a span: every value the secret store revealed or stored in the process is masked (`***`) wherever it appears, in a log's message, properties and exception, and in a span's attributes and status. Log properties whose names look like a secret's (`password`, `token`, `apiKey`…) are masked whatever their value.
- **Addresses** of outbound calls are recorded without the values of their query and without a credential in the path.
- The Agent Framework's workflow spans record no payloads.

`TelemetryContentTests` checks the default (an ingested document and a chat turn leave neither content nor the provider's key in any span, log record or metric) and both switches with a redactor.

### Per-workspace trace export

A workspace's owners and admins can register the workspace's own OTLP endpoint (FR-ADM-009). Every generative-AI span of the workspace (a span with `gen_ai.operation.name`: model calls, agent invocations, workflow invocations) is then sent there as well, with the headers the workspace gave; no other workspace's span and no other kind of span is sent. The export runs in a batch of its own, apart from the request: an endpoint that is slow or down never holds up a model call, and its spans are dropped when its queue is full.

| Request | Does |
|---|---|
| `GET /api/v1/workspaces/{workspaceId}/trace-export` | The endpoint, the address the spans are posted to, and the headers' names with their values masked (`********`) |
| `PUT /api/v1/workspaces/{workspaceId}/trace-export` | Sets `{ "endpoint": "https://…", "headers": { "Authorization": "Basic …" } }`. Leave `headers` out to keep the stored ones; give a header the value `********` to keep its stored value |
| `DELETE /api/v1/workspaces/{workspaceId}/trace-export` | Removes it; spans already queued are still sent |
| `POST /api/v1/workspaces/{workspaceId}/trace-export/test` | Posts an empty export with the headers and answers `{ "reachable", "status", "error" }` |

- The protocol is OTLP over HTTP with protobuf. The endpoint is an OTLP base address, to which `/v1/traces` is added, or the full address of its traces.
- The address must be `https`, and may not be on a private network, unless the deployment allows private networks or the host (`PrismRag:Http:Outbound:AllowPrivateNetworks`, `AllowedHosts`); every request goes through the guarded HTTP client.
- The headers are stored in the secret store as a secret of the workspace, deleted with it; they are never returned, logged or recorded. The deployment's own `OTEL_EXPORTER_OTLP_HEADERS` are never sent to a workspace's endpoint.
- The request must act in the workspace the path names (the `X-Workspace-Id` header, or the credential's workspace). Each change and test is audited (`trace_export.set`, `trace_export.delete`, `trace_export.test`).
- A change is in force on the host that made it at once and on every other host when the settings' change notification arrives. Each host reads every workspace's endpoint at start-up in an audited system scope.
- The spans carry the content of the model calls only under the content policy above.

## Tasks

### Install the dashboards and alert rules

`deploy/observability/` holds:

| File | What |
|---|---|
| `grafana/dashboards/requests.json` | Request rate, errors (5xx share) and latency per route; the hosts' memory and temporary disk; secret reveals |
| `grafana/dashboards/queues.json` | Depth, age and dead letters per queue; jobs ended and their duration per type |
| `grafana/dashboards/ingestion.json` | Ingestion runs by status, their duration, each stage's duration and failures, the ingestion queue, embedding tokens |
| `grafana/dashboards/retrieval.json` | Retrievals, latency (whole and per step), hits and candidates, empty retrievals, the query vector cache's hit rate |
| `grafana/dashboards/models.json` | Model calls, errors, latency and tokens per provider and model; open provider circuits; dropped usage records |
| `grafana/dashboards/runs.json` | Runs by kind and status, their duration, node durations and failures |
| `prometheus/alerts.yaml` | The alert rules below |

The dashboards are in the JSON model of Grafana (import them, choosing a Prometheus data source; Prism-RAG does not ship Grafana itself) and the rules are a Prometheus rule file, which Prometheus, Mimir, Thanos and VictoriaMetrics load. Both read the metrics as an OpenTelemetry collector's Prometheus exporter names them. The collector of the Standard profile's `observability` profile offers them at `otel-collector:8889` on the backend network: add that target to your Prometheus, with `honor_labels: true`, and load `alerts.yaml`.

### Opt a workspace into content capture

Set the deployment's `PrismRag:Models:Gateway:CaptureContent=true` and the workspace's runtime setting `telemetry.capture_model_content` to `true`. No route sets the workspace's value yet: the platform's settings service does, as the tests do. Turn it off again once the debugging is done.

## Reference

### Metrics

| Meter | Instrument | Kind, unit | Attributes | In Prometheus |
|---|---|---|---|---|
| `Microsoft.AspNetCore.Hosting` | `http.server.request.duration` | histogram, s | `http.route`, `http.request.method`, `http.response.status_code`, `error.type` | `http_server_request_duration_seconds_*` |
| `PrismRag.Jobs` | `prismrag.jobs.queue.depth` | gauge, `{job}` | `queue` | `prismrag_jobs_queue_depth` |
| `PrismRag.Jobs` | `prismrag.jobs.queue.age` | gauge, s | `queue` | `prismrag_jobs_queue_age_seconds` |
| `PrismRag.Jobs` | `prismrag.jobs.queue.dead` | gauge, `{job}` | `queue` | `prismrag_jobs_queue_dead` |
| `PrismRag.Jobs` | `prismrag.jobs.duration` | histogram, s | `queue`, `job_type`, `outcome` | `prismrag_jobs_duration_seconds_*` |
| `PrismRag.Jobs` | `prismrag.jobs.outcomes` | counter, `{job}` | `queue`, `job_type`, `outcome` | `prismrag_jobs_outcomes_total` |
| `PrismRag.Runs` | `prismrag.runs.node.duration` | histogram, s | `node_type`, `outcome` | `prismrag_runs_node_duration_seconds_*` |
| `PrismRag.Runs` | `prismrag.runs.ended` | counter, `{run}` | `kind`, `status` | `prismrag_runs_ended_total` |
| `PrismRag.Runs` | `prismrag.runs.duration` | histogram, s | `kind`, `status` | `prismrag_runs_duration_seconds_*` |
| `PrismRag.Models` | `gen_ai.client.operation.duration` | histogram, s | `gen_ai.operation.name`, `gen_ai.provider.name`, `gen_ai.request.model`, `error.type` | `gen_ai_client_operation_duration_seconds_*` |
| `PrismRag.Models` | `gen_ai.client.token.usage` | histogram, `{token}` | as above, and `gen_ai.token.type` | `gen_ai_client_token_usage_*` |
| `PrismRag.Models` | `prismrag.models.usage.dropped` | counter, `{record}` | | `prismrag_models_usage_dropped_total` |
| `PrismRag.Resilience` | `prismrag.provider.circuit.open` | gauge, `{circuit}` | `provider_instance`, `state` | `prismrag_provider_circuit_open` |
| `PrismRag.Retrieval` | `prismrag.retrieval.duration` | histogram, ms | | `prismrag_retrieval_duration_milliseconds_*` |
| `PrismRag.Retrieval` | `prismrag.retrieval.step.duration` | histogram, ms | `step` | `prismrag_retrieval_step_duration_milliseconds_*` |
| `PrismRag.Retrieval` | `prismrag.retrieval.candidates`, `prismrag.retrieval.results` | histogram, `{chunk}` | | `prismrag_retrieval_candidates_*`, `prismrag_retrieval_results_*` |
| `PrismRag.Retrieval` | `prismrag.retrieval.empty` | counter, `{retrieval}` | | `prismrag_retrieval_empty_total` |
| `PrismRag.Retrieval` | `prismrag.retrieval.cache.lookups` | counter, `{lookup}` | `outcome` (`hit`, `shared`, `miss`) | `prismrag_retrieval_cache_lookups_total` |
| `PrismRag.Host` | `prismrag.host.memory.used`, `prismrag.host.memory.limit` | gauge, By | | `prismrag_host_memory_used_bytes`, `…_limit_bytes` |
| `PrismRag.Host` | `prismrag.host.disk.available`, `prismrag.host.disk.capacity` | gauge, By | `path` (`temp`) | `prismrag_host_disk_available_bytes`, `…_capacity_bytes` |
| `PrismRag.Plugin.secrets.dataprotection` | `prismrag.secrets.reveals` | counter, `{reveal}` | | `prismrag_secrets_reveals_total` |

The catalogue is [`TelemetryCatalog`](../../src/BuildingBlocks/PrismRag.Infrastructure/Telemetry/TelemetryCatalog.cs). `MetricsInventoryTests` checks that the end-to-end path of the product emits each instrument, but three that only a condition it does not create emits (a dropped usage record, a provider circuit, the Data Protection store); `ObservabilityAssetsTests` checks that the dashboards and rules read only these, and that each is on a dashboard. Each series also carries `job` (the host's service name) and `instance` (its `service.instance.id`, the machine's name unless `OTEL_RESOURCE_ATTRIBUTES` sets it).

### Alert rules

| Alert | Fires when | Severity |
|---|---|---|
| `PrismRagQueueAgeHigh`, `PrismRagQueueAgeCritical` | The oldest ready job of a queue has waited more than 5 or 30 minutes, for 5 minutes | warning, critical |
| `PrismRagApiErrorRateHigh` | More than 5% of a host's requests answer 5xx, for 10 minutes | critical |
| `PrismRagProviderCircuitOpen` | A model provider instance's circuit has been open for 2 minutes | warning |
| `PrismRagModelErrorRateHigh` | More than 20% of a provider's calls fail, for 10 minutes | warning |
| `PrismRagDeadLetters` | A queue holds dead-lettered jobs, for 5 minutes | warning |
| `PrismRagUsageRecordsDropped` | A host dropped usage records in the last 15 minutes | warning |
| `PrismRagDiskSpaceLow` | Less than 10% of a host's temporary disk is free, for 10 minutes | warning |
| `PrismRagMemoryHigh` | A host's working set is above 90% of the memory it may use, for 10 minutes | warning |

The volumes of PostgreSQL and the object store are watched by the platform that hosts them (the kubelet's volume metrics or a node exporter).

### Configuration

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:Models:Gateway:CaptureContent` | `false` | The deployment's switch for recording model content, with the workspace's opt-in |
| `PrismRag:Telemetry:TraceExport:ExportInterval` | `00:00:05` | How long a span waits for its batch before the batch is sent to a workspace's endpoint |
| `PrismRag:Telemetry:TraceExport:MaxQueueSize` | `2048` | The spans of one workspace waiting to be sent; more are dropped |
| `PrismRag:Telemetry:TraceExport:Timeout` | `00:00:10` | How long one send, or the test of an endpoint, may take |
| `PrismRag:Telemetry:OtlpEndpoint` | *(none)* | Sets `OTEL_EXPORTER_OTLP_ENDPOINT` |

## Related

- [Monitoring and health](monitoring-and-health.md)
- [Security hardening](security-hardening.md) — log redaction
- [Administration guide](../guide/administration.md)
- Design document 07, [section 7 (observability)](../../../design/07-api-security-operations.md)
- [Phase 9, WP-9.8](../../../implementation/10-phase-9-general-availability.md)
