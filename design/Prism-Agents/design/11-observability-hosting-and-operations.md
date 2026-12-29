# 11 — Observability, Hosting and Operations

This document specifies what an operator sees and does: the telemetry that Prism-Agents emits, its health checks, its configuration, the optional server package and command-line tool, and how a deployment is upgraded, backed up and sized. It satisfies sections 7.14, 7.17 and 8.1 to 8.3 of the requirements, and Prism-Agents' part of the suite's operating model.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. Names

Prism-Agents uses the names of the Prism AI suite contract (PLT-10, decision D13).

| What | Name |
|---|---|
| Activity source and meter | `Prism.Agents`. One source and one meter carry everything, the framework's own instrumentation included |
| Service name | `prism-agents`, in the service namespace `prism`. A library does not name a process: `AddPrismAgentsTelemetry` sets these on the OpenTelemetry resource when the host has chosen no service name. Inside Prism-RAG the process stays `prism-rag`, and the source name tells the spans apart |
| Attributes on every span, log record and event | `prism.tenant.id`, `prism.run.id`, `prism.session.id` |
| Further attributes | `prism.agent.name`, `prism.agent.version`, `prism.run.root_id`, `prism.step`, `prism.error.code` |
| Model and tool spans | The OpenTelemetry generative-AI conventions (`gen_ai.*`), as the framework emits them |
| Metrics | Names that start with `prism.agents.` |
| Configuration | Keys under `Prism:Agents:` |

The framework's instrumentation would otherwise use source names of its own, which are internal constants and carry the word "Experimental". Prism-Agents passes `Prism.Agents` to `UseOpenTelemetry` on the chat client and on the agent, so a host subscribes to one name:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource("Prism.Agents"))
    .WithMetrics(metrics => metrics.AddMeter("Prism.Agents"));
```

The core emits through `System.Diagnostics` only. It references no OpenTelemetry SDK and no exporter.

## 2. Traces

![The spans of a run: a run span for each segment, an agent span, a step span with its context, model and tool spans, and the step commit; a run that parks continues the same trace when it resumes](images/trace-shape.svg)

*Figure 1. The spans of one run, across a park.*

| Span | Emitted by | For | Key attributes |
|---|---|---|---|
| `prism.agents.run` | The stepper | One segment of a run: from a claim to a rest | The three suite attributes, the agent and its version, the host instance, whether the segment resumed |
| `invoke_agent <agent>` | Agent Framework's `OpenTelemetryAgent` | One call of the inner agent | The framework's generative-AI attributes |
| `prism.agents.step` | The stepper | One step (OBS-1) | The step index, and whether it was replayed |
| `prism.agents.context` | The context wrapper | One call of a context provider | The provider, the number of items, their tokens |
| `chat <model>` | `OpenTelemetryChatClient` of `Microsoft.Extensions.AI` | One attempt of a model call | Model, tokens, finish reason; the error on a failed attempt |
| `execute_tool <tool>` | The function-invoking client; the tool pipeline adds to it | One tool call | Call id, risk class, verdict, attempt, outcome |
| `prism.agents.sandbox.execute` | The sandbox provider | One execution | Provider, isolation level, exit status |
| `prism.agents.retrieval` | The Prism-RAG connection | One retrieval | Identity used, datasets, passages |
| `prism.agents.step.commit` | The store | The step commit | The store kind |

| Rule | Design |
|---|---|
| One trace per user action (SUITE-OBS-1) | The first segment is a child of the caller's span. The run record keeps that trace context (`runs.trace_parent`) |
| Across a park | A segment that resumes hours or days later starts its run span as a child of the stored context, so the trace id is the same. It also carries a link to that context, for a backend that does not attach late spans. `Prism:Agents:Telemetry:ResumeMode` set to `Link` starts a new trace with the link alone |
| Across products | `traceparent` travels on every HTTP and MCP call that Prism-Agents makes: to Prism-RAG, to an MCP server, to a sandbox executor |
| A replayed step | Has a step span marked as replayed, and no model span, because no model was called |
| Errors | A failed span carries `prism.error.code`, the stable code of [01](01-solution-structure-and-conventions.md), section 8 |

*Revised 2026-12-24 (WP-8.1):* as built, the stepper opens a segment's run span at the segment's first step and closes it at its rest (`prism.run.rest`: `wait`, `suspend`, `end`, `superseded`, `failed`, `cancelled`), keyed by the host's `IRunSegment`, so that the in-process host and Prism AI Workflow's host share it; a segment whose step throws closes its span with `failed`, and the next attempt opens a resumed one. A run's first segment is a child of `runs.trace_parent`, which admission now writes from the caller's activity; a run whose caller has no activity is a trace of its own and is never a child of an unrelated current activity. A segment that rests on approvals carries one `prism.agents.approval.requested` event per request; the wait itself, which can last days, is the gap between two segments and its duration a metric (section 3), not a span. The framework's agent span is `invoke_agent <agent>`, made by `OpenTelemetryAgent` under `Prism.Agents` and disposed with the step, beneath the step span; the gateway's `prism.gateway.call` and `chat <model>` and the function-invoking client's `execute_tool <tool>` are beneath it. Each span of the source carries the three suite attributes, the framework's included. A context span carries `prism.agents.context.supplied`, with the item's step, hash and tokens and whether it was read back from the journal. The sandbox span is emitted around each provider's sandbox by the policy that hands it out; `prism.agents.retrieval` joins with WP-5.5. Names are the constants of `PrismAgentsTelemetryNames`.

## 3. Metrics

*Revised 2026-12-24 (WP-8.1):* the table is the committed list of Prism-Agents' instruments (`tests/Prism.Agents.Tests/Snapshots/telemetry-instruments.txt`, compared by `MetricNamesTests`). Token, cost, model error, retry and fallback metrics are Prism Gateway's (`prism.gateway.model.tokens`, `.cost`, `.errors`, `.retries`, `.fallbacks`, with the caller's tags `agent` and `step`) and the generative-AI conventions' (`gen_ai.client.token.usage`, `gen_ai.client.operation.duration`), and are not duplicated here; the rows `prism.agents.model.*`, `prism.agents.stream.delay`, `prism.agents.audit.append.duration` and `prism.agents.usage.dropped` of the first edition are not built (STATUS, section 4). The tenant, `prism.tenant.id`, is a dimension of every row besides when `MetricsByTenant` is set. The instruments of `Prism.Agents` are one set per container, on the host's `IMeterFactory` where it has one; they are not a registered extension point.

| Instrument | Kind, unit | Dimensions |
|---|---|---|
| `prism.agents.run.started` | counter, {run} | agent |
| `prism.agents.run.ended` | counter, {run} | agent, status, end reason |
| `prism.agents.run.active_time` | histogram, s | agent, status |
| `prism.agents.run.active` | up-down counter, {segment} | agent: segments of runs in flight in this process |
| `prism.agents.step.duration` | histogram, s | agent |
| `prism.agents.step.overhead` | histogram, ms | store kind |
| `prism.agents.step.commit.duration` | histogram, ms | store kind: the journal's commit time |
| `prism.agents.tool.calls` | counter, {call} | agent, tool, outcome (`succeeded`, `failed`, `denied`, `rejected`) |
| `prism.agents.tool.duration` | histogram, s | tool |
| `prism.agents.approval.requests` | counter, {request} | agent, tool |
| `prism.agents.approval.wait` | histogram, s | agent, tool, decision |
| `prism.agents.quota.refusals` | counter, {run} | quota |
| `prism.agents.quota.warnings` | counter | quota (the meter of the quota on concurrent runs, WP-3.4) |
| `prism.agents.budget.stops` | counter, {run} | agent, end reason |
| `prism.agents.sandbox.executions` | counter, {execution} | provider, isolation level, outcome |
| `prism.agents.sandbox.duration` | histogram, s | provider |
| `prism.agents.context.duration` | histogram, s | provider |
| `prism.agents.context.strategy_rejected` | counter | — (the meter of the context strategy, WP-5.2) |
| `prism.agents.guardrail.verdicts` | counter, {verdict} | guardrail, stage, verdict |
| `prism.agents.store.round_trips` | counter, {round_trip} | store, operation (the PostgreSQL stores' meter, WP-3.2) |
| `prism.agents.store.duration` | histogram, ms | store, operation (the PostgreSQL stores' meter, WP-3.2) |

| Rule | Design |
|---|---|
| OBS-2 | Token usage, cost, latency and errors are broken down by agent, model and tool: tokens and cost by Prism Gateway's metrics, whose caller tags name the agent and the step (WP-1.4), latency and errors of tools and steps by the rows above |
| Names (PLT-10) | Every instrument of Prism-Agents' own starts with `prism.agents.`. The two `gen_ai.client.*` instruments are emitted by the instrumentation of `Microsoft.Extensions.AI` under the generative-AI conventions, which the suite contract adopts for model calls. They keep the convention's names and have no agent dimension; the agent is a dimension of Prism Gateway's `prism.gateway.model.tokens` and `.cost` through the caller's tags, so Prism-Agents adds no token or cost instrument of its own (*revised 2026-12-24, WP-8.1*) |
| By tenant (TEN-10) | `prism.tenant.id` is a dimension only when `Prism:Agents:Telemetry:MetricsByTenant` is true. A deployment with thousands of tenants would otherwise multiply every series by that number |
| The suite's signals | The suite architecture assigns three signals to Prism-Agents: model tokens, cost and errors; tool and sandbox failures; budget and quota refusals. Each is a row above. Run success rate and approval wait are Prism AI Workflow's |
| `step.overhead` | The step's duration less the time spent in the model and in tools. It is the number that NFR-PERF-1 and NFR-PERF-4 limit, measured in production as it is in the tests |

## 4. Logs

| Rule (OBS-3) | Design |
|---|---|
| Through `ILogger` | Source-generated log methods, under categories that start with `Prism.Agents.` (PLT-6) |
| Correlation | .NET attaches the trace id and the span id of the current activity. A logging scope adds the three suite attributes and the agent |
| Stable event ids | Each message has an event id in a range reserved for its area, so that an alert can match on it |
| No content | A message carries identifiers, counts, durations and codes. Prompt text, tool arguments and tool results are never formatted into a message |
| Secrets | Masked by the logger that sits in front of every provider ([09](09-tenancy-security-and-audit.md), section 7) |

*Revised 2026-12-24 (WP-8.1):* the run's messages are those of `AgentLog`, category `Prism.Agents.Runs`, event ids 1001 to 1005 (the stepper and the end of a run), 1101 (a tool call), 1201 (a context provider), 1301 (a reconstruction), committed in `Snapshots/log-events.txt`; the scope (`RunLogScope`) is opened by each step and by the end of a run. The ad-hoc messages that other areas wrote before WP-8.1 keep their text, which carries identifiers and codes only, and move to source-generated messages as their areas are next changed (STATUS, section 4).

## 5. Content in telemetry

| Requirement | Design |
|---|---|
| OBS-4: content is left out unless the operator turns it on | Prompt and response content reaches a span only when `Prism:Agents:Telemetry:CaptureContent` is true **and** the tenant's settings allow it. Without both, spans carry sizes, counts and identifiers |
| Set explicitly | The framework's instrumentation has a switch of its own, `EnableSensitiveData`, which an environment variable can turn on. Prism-Agents sets that property itself on every chat client and agent it builds, from the policy above, so the environment cannot override a tenant |
| Redaction first | Content that is captured passes the registered redactor, with the purpose `Telemetry`, before it is put on a span (SEC-8) |
| Events | A run event carries identifiers and hashes, not tool arguments or results ([04](04-agent-runtime.md), section 7.1). Text deltas are content, and they are delivered to the caller and never stored |
| OBS-5: nothing is sent to anyone | The framework sends no data to its authors or to any third party. It has no exporter, makes no update check and reports no usage. Telemetry leaves a process only through an exporter that the operator configured. A test runs an agent with every outbound connection refused, apart from the scripted model, and asserts that none was attempted |

*Revised 2026-12-24 (WP-8.1):* the framework puts content on its agent span without passing a redactor, so its `EnableSensitiveData` is on only when content is captured and no redactor is registered; Prism-Agents puts content on its own spans after the redactor: the arguments and result of a tool call (`gen_ai.tool.call.arguments`, `gen_ai.tool.call.result`, on the `execute_tool` span), a step's answer (`prism.content.output`) and a provider's block (`prism.content.context`). Logs and metrics never carry content, whatever the setting.

## 6. Reconstructing a step

The stored history of a run is enough to reconstruct what the model was sent at each step (OBS-6). Each step's request manifest lists, in order, the instructions by hash and agent version, the tool declarations, the range of history, the context items and the parameters ([07](07-context-memory-and-knowledge.md), section 1). `IRunReader.ReconstructStepAsync` assembles the request from the manifest and the stores, and `prism-agents trace` prints it.

The reconstruction is exact unless a redactor is registered. With one, the stores hold redacted content, so a reconstructed step shows what was stored, with the redacted spans marked, and not every byte that the model saw.

*Revised 2026-12-24 (WP-8.3):* as built, `ReconstructStepAsync(caller, run, stepIndex)` returns a `StepReconstruction` (null for a step with no recorded response): the instructions, the messages as the model was sent them (the session's history before the step, each tool result in its data block, reduced as the context strategy reduced it, then each provider's block), the tools offered with their declarations, the parameters as Prism-Agents set them, the response, the manifest, and `Gaps`, one per part that is not exact, with the reason. The manifest gains `agent` (name, version, configuration hash, hash of the instructions) and `parameters`, and the history part gains `kept_ranges` and `written_detail`; the instructions are kept by hash and rebuilt from the version in the catalogue, else from the record of versions. A registered redactor flags the history, the context and the response rather than marking spans, which the stores do not record; content deleted by retention, a version that is gone, a part an earlier release did not record and a request a model-call hook changed are flagged. It needs `runs.read_content`, and each use is audited as `run.reconstruct` ([09](09-tenancy-security-and-audit.md), section 8.1).

## 7. Health checks

`AddPrismAgentsHealthChecks` contributes .NET health checks for each store and each external service that the deployment is configured to use (OBS-7).

| Check | Reports unhealthy when | Tag |
|---|---|---|
| Stores | The database does not answer a query within two seconds, or its schema version is one this build does not support | `ready` |
| Run host | The host's stores cannot be reached, or the dispatcher of a worker role is not running | `ready` |
| Sandbox provider | Degraded when the engine or the executors cannot be reached, or the probed isolation level is below the minimum. Code tools are then unavailable, and nothing else is | `optional` |
| Model connections | Degraded when a connection's check fails. Never unhealthy: one provider's outage must not take an instance out of rotation | `optional` |
| Prism-RAG, MCP servers | Degraded, as above | `optional` |
| Partitions | Degraded when fewer than two months of partitions remain ([02](02-domain-and-data-design.md), section 8) |  `optional` |

The suite contract gives every host `/health/live` and `/health/ready`, where readiness reflects required dependencies only. The server package maps both, and `ready` selects the checks with that tag.

*Revised 2026-12-24 (WP-8.2):* as built, `AddPrismAgentsHealthChecks` is an extension of the host's `IHealthChecksBuilder` (`Prism.Agents.Diagnostics`). It adds `prism-agents-live`, tagged `live`, which depends on nothing; `prism-agents-stores` and `prism-agents-run-host`, tagged `ready`; `prism-agents-sandbox`, tagged `optional`; and every `IComponentHealthCheck` a component registers (the PostgreSQL stores register the stores' check, a bounded query of `prism_agents.schema_info` and its version), a component's check replacing the engine's of the same name. Each has a time limit, two seconds unless the host gives another; an optional check is never worse than degraded; a failed or late check reports its kind, never an exception's message or data. Prism Gateway's checks of its store and connections are the gateway's own extensions (`AddPrismGatewayStore`, `AddPrismGatewayConnection`), which a host adds beside these. The checks of Prism-RAG, MCP servers and partitions join with their work packages as optional component checks. *Revised 2026-12-24 (WP-8.4):* the MCP client's check is `prism-agents-mcp`, optional, registered by `AddMcpTools`: degraded while the pool's last connection to a server failed, naming the server and never its address. A tenant deletion past its deadline makes `prism-agents-tenant-deletions` (tagged `ready`) degraded, never unhealthy, from what the last retention pass of the process found (design 02, section 10); it reads no store.

## 8. Configuration

Prism-Agents binds its settings from .NET configuration, under one root, and validates them as options when the host starts (PLT-6, EXT-3).

| Section under `Prism:Agents` | Holds | Specified in |
|---|---|---|
| `Tenancy` | Single-tenant or the resolver; the deletion grace period and deadline; the expiry of cached tenant settings (`SettingsCacheExpiry`, *added 2026-12-23 by WP-3.3*) | [09](09-tenancy-security-and-audit.md), sections 1 and 5 |
| `Limits`, `Limits:Ceiling` | Default run limits, and their ceilings | [04](04-agent-runtime.md), section 6 |
| `Quotas` | Default quotas | [09](09-tenancy-security-and-audit.md), section 3 |
| `Models` | Connections, the catalogue, prices, retry, rate limits | [05](05-model-gateway.md), section 12 |
| `Tools`, `Mcp` | Default timeout; the tools the deployment permits and the highest risk class (`Allowed`, `MaxRisk`, *added 2026-12-23 by WP-3.3*); MCP servers, stdio commands | [06](06-tools-and-guardrails.md), sections 4 and 7 |
| `Http:Outbound` | The outbound guard | [06](06-tools-and-guardrails.md), section 8 |
| `Approvals` | The deployment's rules and whether authors' rules are locked; default expiry; approval on expiry; decisions by a caller | [08](08-run-hosting-and-human-in-the-loop.md), section 4 |
| `RunHost` | The in-process host; the Prism AI Workflow host, its role, and how long a version that another build holds is waited for | [08](08-run-hosting-and-human-in-the-loop.md), sections 2 and 3 |
| `Stores` | The connection, the application role, in-memory capacities | [02](02-domain-and-data-design.md) |
| `Sandbox` | The provider, the runtime, the minimum isolation level, limits, executors | [10](10-sandbox-and-files.md) |
| `Files` | Size limits | [10](10-sandbox-and-files.md), section 15 |
| `Redaction` | Whether a redactor may run without a key provider under a durable host | [02](02-domain-and-data-design.md), section 9 |
| `Secrets` | The maximum age of a fetched secret | [09](09-tenancy-security-and-audit.md), section 7 |
| `Retention` | Retention periods and their bounds | [02](02-domain-and-data-design.md), section 10 |
| `Telemetry` | Content capture, metrics by tenant, the resume mode | Sections 2, 3 and 5 |
| `Agents:<name>` | What a declarative definition does not carry | [04](04-agent-runtime.md), section 2.3 |

| Rule | Design |
|---|---|
| Validation | Every options class is validated at start-up. An invalid value stops the host, and the message names the key and says what would be valid |
| Layers | A value comes from the deployment's configuration, is narrowed by a tenant's settings, and is narrowed again by an agent or a request where that is allowed. Nothing lower can widen what is above it |
| Explaining | `prism-agents config explain` prints the effective configuration and where each value came from, with every secret reference shown as a reference |
| Documentation | The reference of every key is generated from the options types and their documentation comments, so it cannot drift from the code |
| Changes at run time | A tenant's settings, the price table and the outbound allow-list take effect without a restart. Everything else is read at start-up |

## 9. The server package

`PrismAI.Agents.Server` is optional (DX-4). It exposes runs over HTTP for a host that does not want to write those endpoints. It is the only package of Prism-Agents that references ASP.NET Core, apart from the executor.

```csharp
app.MapPrismAgents("/agents-api")          // the routes below
   .RequireAuthorization();                // the host's own authentication
```

**Routes of its own.** These are what no other interface offers: they speak of agents, input and agent events.

| Route | Does | Permission |
|---|---|---|
| `POST /agents/{agent}/runs` | Starts a run. With `Accept: text/event-stream` the response is the run's event stream; otherwise 202 with the run's location. `Idempotency-Key` is the idempotency key | `runs.start` |
| `GET /runs/{runId}` | The run record, with its host reference | `runs.read` |
| `GET /runs` | Runs by session, status, agent and time, in pages | `runs.read` |
| `GET /runs/{runId}/events` | The event stream. `Last-Event-ID` resumes after a sequence | `runs.read` |
| `GET /runs/{runId}/result` | The result | `runs.read_content` |
| `GET /runs/{runId}/files/{fileId}` | A file, as a stream | `runs.read_content` |

**Routes that depend on the run host.** Where Prism AI Workflow's HTTP interface already offers an operation, the server package maps that interface and adds no route of its own.

| Operation | With the Prism AI Workflow host | With the in-process host |
|---|---|---|
| List and decide approvals | Prism AI Workflow's `/approvals` routes | `POST /runs/{runId}/approvals/{requestId}` |
| Read an approval request in full; propose an edit of its arguments | `GET` and `PUT /runs/{runId}/approvals/{requestId}`, of this package: Prism AI Workflow's approval routes return no input, and the arguments are not in its stores ([08](08-run-hosting-and-human-in-the-loop.md), section 4.2) | The same routes |
| Answer a question | `POST /runs/{runId}/inputs/{requestId}`, of this package. Prism AI Workflow's request-response route is not offered: it stores what it is given, unvalidated, as the port's response | The same route |
| Cancel, suspend, resume | Prism AI Workflow's instance routes. Its suspend stops a run in flight at once, and the step in flight runs again from its journal when the run resumes. A caller that wants the step to finish first uses this package's `POST /runs/{runId}/suspend` | `POST /runs/{runId}/cancel`, `/suspend`, `/resume` |
| A tenant's approval policy for a tool | Prism AI Workflow's node-configuration routes | The tenant settings route |
| List instances, read their timeline | Prism AI Workflow's instance routes | — |

| Rule | Design |
|---|---|
| Authentication | Every request is authenticated by the host's schemes. The package adds none, and refuses to map its routes on a pipeline with no authentication outside development |
| Tenant | Resolved from the credential, by `ITenantResolver`. A tenant named in a header is honoured only when the caller belongs to it |
| Prism AI Workflow's routes | Are mapped behind a filter, because they check no tenant themselves. The filter sets the tenant from the credential, overriding any tenant header, and for a route that names an instance or an approval it loads the record and answers 404 unless the tenant matches. It then checks the permission. `MapWorkflowApi` maps every route or none, so the filter also holds the list of what is allowed: the approval list and the decision; the read, the timeline, the cancel, the suspend and the resume of an instance; and the configuration of `tool:` and `risk:` subjects. Every other route answers 404, among them start, rerun, retry, the event route, the request-response route, diagnostics and subscriptions (finding N18 of [08](08-run-hosting-and-human-in-the-loop.md), section 5) |
| Errors | Problem details, with the stable `code`, whether a retry can succeed, and the trace id. This is the suite contract's error shape |
| Streams | Server-sent events: the id is the event's sequence, the event name is its type, a comment line every 15 seconds keeps the connection open. A transient event has no id. A client that disconnects detaches; it does not cancel the run |
| Health | `/health/live` and `/health/ready` |
| Lifecycle deliveries | An optional lifecycle handler posts each event to a URL that a tenant registers, signed, through the guarded HTTP client (SEC-11) |

*Revised 2026-12-24 (WP-8.4):* as built, `Prism.Agents.Server` (`PrismAI.Agents.Server`) is `app.MapPrismAgents(prefix, configure)`, which returns the route group for the host's `RequireAuthorization()`, and `app.MapPrismAgentsWorkflowApi(prefix)` for a host on the Prism AI Workflow run host; `services.AddPrismAgentsServer()` adds the host's health checks with `AddPrismAgentsHealthChecks`, and `/health/live` and `/health/ready` are then mapped at the root, open to every caller. Both maps refuse an application with no authentication scheme outside the development environment. Every route resolves the tenant with `ITenantResolver` from the credential and the request's headers (an endpoint filter: 401 with `tenant.unresolved` for a caller who is not authenticated, 403 for one whose credential names no tenant), and calls one operation of `IRunReader`, `IRunControl`, `IApprovalQueue` or `ITenantAdministration`, or demands the permission itself through `IPermissionGate`, the library's gate ([09](09-tenancy-security-and-audit.md), section 6): `runs.start` on the agent for a start, and `runs.read` before a start that streams. The routes, beyond the table above: `GET /approvals` (the core's `IApprovalQueue`, with the approver rules, on any host that keeps a queue; 501 `host.not_supported` on the in-process host); `GET`, `PUT /tenant/settings`, `PUT /tenant/approval-policy`, `GET`, `PUT /tenant/quotas` (the caller's tenant); `DELETE /runs/{runId}`, `/sessions/{sessionId}`, `/users/{userId}/data`, `/users/{userId}/memory`; and for an operator `GET /admin/tenants`, `GET /admin/runs` (the reads across tenants, in the system scope), `POST /admin/tenants/{tenant}` and its `suspend`, `resume`, `deletion` (`POST`, `DELETE`), `operations/{operationId}` and `export`. `GET /runs/{runId}/result` is `IRunReader.GetResultAsync`: `runs.read`, the output and messages only with `runs.read_content` (the table above said `runs.read_content`). A start's body is `input` (a text, or messages of the roles `user` and `assistant` only), `session`, `agentVersion`, `metadata` and `dryRun`; the run acts for the caller (`RunRequest.User`). A request id in a route is escaped (`%2F` for its slashes). The limits are `PrismAgentsServerOptions`: the body (one mebibyte, `request.too_large`), open streams per caller of a tenant (eight, `request.stream_limit`, retryable, with `Retry-After`), the keep-alive (15 seconds, on the host's clock) and the length of an `Idempotency-Key` (200). A failure after a stream has begun is its last frame, `event: error`. Problem details carry `code`, `retryable` and `traceId` (the current activity, else the request's identifier), with the status of the code's kind. Prism AI Workflow's interface is mapped with its groups `Instances`, `Control`, `Approvals` and `NodeConfiguration`, its own policy and tenant header off, behind the filter: the timeline is `GET /instances/{id}/logs`; the bulk `PUT` of nodes is not allowed (only one `tool:` or `risk:` subject at a time); an instance of an agent's run is authorised as that run (its correlation id). The OpenAPI document is generated from the mapped routes by `ServerEndpointsTests` and committed as `products/Prism-Agents/docs/reference/server-openapi.json`, as Prism Gateway's is; the test is the gate. The routes and their permissions are a table of the [authorisation matrix](../implementation/records/wp-3.6-authorization-matrix.md). Lifecycle deliveries are not built.

*Revised 2026-12-24 (WP-8.4's open rows; STATUS.md, section 4):* lifecycle deliveries are built. `services.AddPrismAgentsLifecycleDeliveries(timeout)` adds the handler (`LifecycleDeliveries`), which posts each lifecycle event of a run to the URL of its tenant's `TenantSettings.LifecycleDeliveries` (a URL and the reference of a signing secret, read in the tenant's scope through the host's `ISecretProvider`; checked on write: an absolute http or https URL and a secret reference), through `IGuardedHttpClientFactory.CreateClient("lifecycle-delivery")`: a JSON body (`deliveryId`, `kind`, `tenant`, `run`, `redelivered`, `event`), headers `Prism-Delivery-Id`, `Prism-Timestamp` and `Prism-Signature` (`sha256=` and the HMAC-SHA256 of `<timestamp>.<body>`, `LifecycleDeliveries.Sign`). A receiver that does not answer 2xx within the limit (ten seconds) fails the delivery, which the run host retries as it retries any handler; a destination the guard refuses is audited as `outbound.blocked` in the tenant's chain and not retried. It adds no route, so the authorisation matrix is unchanged. Audit routes over `IAuditReader` are not built: neither this section nor the matrix's table of routes names one; the audit trail is read, exported and verified through `IAuditReader` and `prism-agents audit`.

*Added 2026-12-26 ([API surface report](../../design-changes/prism-suite-api-surface.md), sections 6 and 9; proposed, AA-1 and AA-6).* **API description and reference.** The server package serves its OpenAPI 3.1 description at `/openapi/{document}.json`, in two documents, `v1` for the routes and `admin` for the operator's, generated by `Microsoft.AspNetCore.OpenApi` from the mapped routes rather than only in a test. It is committed as `docs/reference/openapi/{document}.json` and compared with the build. `MapPrismAgentsReference` maps a [Scalar](https://github.com/scalar/scalar) reference (`Scalar.AspNetCore`) over both documents at `/scalar`, on by default in development and off elsewhere (`Prism:Agents:Api:Reference:Enabled`). The reference host calls it. Every operation declares its security scheme and the schema of each answer, so that the reference can try a request with the reader's own credential. Inside Prism AI Studio's host the routes are not mapped, and Studio's reference shows this description instead.

### 9.1 The operator console

*Added 2026-12-24 (WP-8.11; DX-6; the owner's request of 2026-12-24).* `products/Prism-Agents/src/Prism.Agents.WebUI.Operator` is an optional web console for operators and tenant administrators, built as Prism Gateway's console is (React and TypeScript with Vite; its only runtime dependencies are `react` and `react-dom`; its API types generated from the committed `server-openapi.json`, with a gate that they are current). It is not an end-user chat interface or an agent builder (requirements, section 12): it starts no run. It is the "separate operator console" of [08](08-run-hosting-and-human-in-the-loop.md), section 4.2: another process that decides on a run.

| What | How |
|---|---|
| Approvals | The queue (`GET /approvals`); on a run host that keeps none (501 `host.not_supported`, the in-process host), the runs that wait for approval (`GET /runs?status=waitingForApproval`) and what each waits for. A request in full (`GET /runs/{runId}/approvals/{requestId}`: terms, quorum, expiry, arguments with `runs.read_content`); an edit checked against the tool's schema (`PUT`); the decision (`POST`), a rejection always with a reason |
| Questions | The runs that wait for input and their questions; the answer checked against the question's `answer_schema` in the browser before `POST /runs/{runId}/inputs/{requestId}`, which checks it again. The question is shown as the agent's words, as text |
| Runs | Lists of the caller's tenant (`GET /runs`) and, for an operator, of every tenant (`GET /admin/runs`); the record, the live event stream (`GET /runs/{runId}/events`, read with `fetch` because `EventSource` sends no `Authorization` header; a dropped connection resumes with `Last-Event-ID`), the result, the files; cancel, suspend, resume |
| Tenants | The caller's tenant's settings (over the version read; a 412 keeps the edit), approval policy and quotas (`settings.exceeds_deployment`, the ceiling of finding R-3, shown as such); for an operator, `/admin/tenants` and their create, suspend, resume, deletion and its withdrawal, operations and export |
| Routes it adds | Two reads of the server package, which a console cannot do without: `GET /runs/{runId}/pending` (`runs.read`: what a parked run waits for, from `IRunHost.GetStateAsync` — each approval with its terms and no argument, each question with its schema and expiry) and `GET /runs/{runId}/files` (`runs.read_content`: the records of the run's files, from `IFileStore.ListAsync`). Each finds the run in the caller's tenant before it asks the permission; both are rows of the authorisation matrix |
| Serving | `app.MapPrismAgentsOperatorConsole(root, apiPrefix, path = "/console")` in the server package serves the built files under the path: `index.html` with the routes' prefix written into it (`<meta name="prism-agents-api">`), long caching of hashed bundles only, a deep link answered with the index, and the content security policy of Prism Gateway's console (same origin only, no inline script or style, no framing). The console is built with that path as its base. The host decides whether to call it; nothing is served otherwise |
| Authentication | None of its own. The host's sign-in (its cookie, sent to the same origin) or a bearer token the operator pastes, kept in the tab's session storage and sent only as `Authorization`. Every request carries `X-Requested-With: prism-agents-console`, which a host that uses cookies can require. A 401 ends the console's session; `auth.forbidden`, `tenant.unresolved` and the other codes are shown with their trace identifier |
| Build | `build.ps1 webui` (and `webui-test`, `webui-typegen-check`, `webui-licences`); the pipeline's `operator-console` job runs it and keeps `dist/` as an artifact. `dist/` and `node_modules/` are not in git. No package carries the built console |


## 10. The command-line tool

`prism-agents` is a .NET tool (`PrismAI.Agents.Cli`).

| Command | Does | Needed for |
|---|---|---|
| `migrate` | Applies every migration set, for `prism_agents` and for the run host, under the owner role; creates partitions | STO-6. Required |
| `config explain` | Section 8 | EXT-3 |
| `runs versions` | Lists the agent versions that still have runs to resume | STA-16 |
| `audit verify`, `audit export`, `audit purge` | Verifies a tenant's chain; exports a range; drops months past retention and writes anchors | SEC-14, SEC-15 |
| `retention purge` | Drops usage partitions past retention | NFR-SEC-2 |
| `content rekey` | Rewrites content under the current key | NFR-SEC-4 |
| `sandbox probe` | Creates a sandbox and prints the isolation level it finds | SBX-3 |
| `eval` | Runs an agent over a dataset of cases and prints the report; `--fail-under` compares it with a baseline and sets the exit code ([13](13-test-strategy-and-quality-gates.md), section 7) | EVL-3, EVL-4 |
| `run` | Runs an agent from an assembly or a declarative file, in process, and prints its events | DX-5 |
| `trace` | Prints the timeline of a run from the stores: steps, model calls, tool calls, cost, and the reconstructed request of a step | DX-5, OBS-6 |

`run`, `trace` and the baseline comparison of `eval` are a Could. `eval` itself comes with the evaluation package, a Should. The rest ship in 1.0.

*Revised 2026-12-24 (WP-8.5):* a command that needs what only the host knows runs the host's composition: the host puts its composition of Prism-Agents in a public type that implements `IPrismAgentsComposition` and calls it from its own start, and the tool, given the host's built assembly with `--host` (or `PRISM_AGENTS_HOST`), loads it beside its own assemblies and composes a container that it never starts, with the configuration of `--config` files and the environment. `content rekey` uses the host's key provider through it, `sandbox probe` its sandbox providers, `trace` its stores and authoriser, and `tenants create`, `suspend`, `resume`, `delete` and `export` its tenant administration, for the operator named by `--operator`, whom the host's authoriser decides on and the audit trail names. `trace` prints content only with `--content` and `runs.read_content`. `agents list` lists every version the stores have seen with its hash and runs in flight; `runs versions` the ones with runs in flight. `run` is not built.

*Revised 2026-12-24 (WP-8.7):* `eval --set <file or folder> --host <assembly>` runs an agent of the host's composition over the set, live on the composition's container, started, or with `--cassette` replaying its models on the testing package's host; it prints the report, writes it with `--report` (JSON and Markdown) and `--store` (the reporting store of `Microsoft.Extensions.AI.Evaluation`), and exits 1 when the score is under `--fail-under` or falls more than `--tolerance` below `--baseline`, which `--update-baseline` writes when the report is no worse. `--judge` names the judging model of the model-graded evaluators; `--claim type=value` gives the runs' caller, from which the host resolves their tenant.

## 11. Deployment

The architecture document shows three shapes. A process chooses what it does by role.

| Role (`RunHostRole`) | Starts runs | Runs Prism AI Workflow's dispatcher and expiry sweep | Runs the reaper, the retention service and the sweeps |
|---|---|---|---|
| `All` | yes | yes | yes |
| `Starter` | yes, and runs an interactive start itself | no | no |
| `Worker` | no | yes | yes |

| Aspect | Design |
|---|---|
| Services | PostgreSQL is the only service that a durable deployment needs besides a model provider (STO-3). With the Prism AI Workflow host this rests on that product's PostgreSQL store and messaging packages (FLW-1, FLW-3). Redis and RabbitMQ stay optional |
| State in a process | None that another instance needs. Caches are rebuilt from the stores |
| Singleton work | The retention service, the sweeps and the reaper each run under a PostgreSQL advisory lock, so any number of workers may be started |
| Shutdown | A process stops accepting starts, finishes or cancels the step in flight within the grace period, and leaves every run resumable ([08](08-run-hosting-and-human-in-the-loop.md), section 3.8) |
| The database role | A process connects as the application role. Only `migrate` and the purge commands use the owner role |
| Platforms | Windows, Linux and macOS, and a Linux container. The container provider needs a container engine; its supported platforms are stated in its descriptor (NFR-PRT-1) |

### 11.1 The reference host and its deployment

*Added 2026-12-24 (WP-8.12; the owner's request of 2026-12-24, "create the Docker Compose and deploy scripts in Prism-Agents/deploy"; STATUS.md, section 4).* Prism-Agents stays a set of libraries inside a host (the architecture's section on hosting). So that it can be deployed as Prism Gateway is, the repository holds one runnable host and a deployment of it. Neither is a package, and no host is required to look like them.

| What | Design |
|---|---|
| The reference host | `products/Prism-Agents/hosts/Prism.Agents.Host`, an ASP.NET Core application outside `src/`, so that no package rule, API baseline or package content check applies to it. It composes `AddPrismAgents` and a public `IPrismAgentsComposition` (section 10): Prism Gateway in process as the model access layer (decision D14; the Anthropic and OpenAI providers and endpoints that speak OpenAI's protocol, connections from `Prism:Gateway:Connections`, keys from `Prism:Gateway:Secrets:<name>`); the PostgreSQL stores over the runtime role's connection and the management role's (R-25); the Prism AI Workflow run host on PostgreSQL over the runtime role's connection, its schema migrated through the composition; tools registered by name and the agents declared under `Prism:Agents:Agents:<name>` (WP-8.8); the remote sandbox provider when an executor is configured. The program adds what only an ASP.NET Core application has: JWT bearer authentication, `MapPrismAgents` under `/agents-api`, `MapPrismAgentsOperatorConsole` under `/console`, the health routes, OpenTelemetry with no exporter unless `OTEL_EXPORTER_OTLP_ENDPOINT` names one |
| Tenancy and permissions | As Prism Gateway's reference host: the tenant is the token's `prism_tenant` claim (`TenantResolvers.FromClaim`); a permission of the authorisation matrix is granted when the token carries it as a `prism_permission` claim, for its own tenant, or for every tenant and the system scope with `prism_operator` = `true`. An approver's groups are the token's `role` claims. The `prism-agents` tool's principal (its own authentication type, never a token's) is granted everything when the deployment names its operator, since whoever runs the tool in the container holds the database's credentials |
| The image | `products/Prism-Agents/images/host`: the host, the tool and the console, every base pinned by digest (ASP.NET Core's chiseled image on Ubuntu 26.04, as the executor's), built reproducibly by `build.ps1 host-image` and scanned by `host-image-scan`; not part of a release's images. The tool runs with the host's runtime configuration (`dotnet exec --runtimeconfig`), so that the host's composition, which it loads with `--host`, finds ASP.NET Core; the health check is the host's own `probe` verb, since the base has no shell |
| The deployment | `products/Prism-Agents/deploy`, in the shape of Prism Gateway's: PostgreSQL over verified TLS with a certificate authority of the deployment's own, roles made once by an `initdb` script with the attributes the migrations give them (the owner, runtime and management logins of `prism_agents`, the owner and runtime roles of `prism_workflow`); a one-shot `migrate`; the host; the executor and an OpenTelemetry collector in compose profiles; `deploy.ps1` (`init`, `up`, `status`, `logs`, `migrate`, `token`, `update`, `cli`, `down`), `publish-image.ps1` (pushes only with `-Push`) and `smoke-test.ps1` |
| The offline model | For development and smoke tests only: `Prism:Agents:Host:OfflineModel:Enabled` replaces Prism Gateway's providers by a scripted provider of its testing package that answers by rules. Off by default; the host refuses to start with it outside the `Development` environment |
| What it leaves to a deployment | Content encryption at rest (the host registers no key provider; design 09, section 9), a secret provider over a vault, TLS in front of the host, and the deployment's own tools: a deployment with tools of its own builds its own host the same way |

## 12. Upgrade

| Step | What happens |
|---|---|
| 1 | `prism-agents migrate` for the new version. A minor release only adds to the schema |
| 2 | Roll the workers, then the starters. Instances of two consecutive minor versions run against the same database (STO-7). A process with the role `All` is both; while two builds run side by side, a run whose agent version one build does not hold is left for the other ([08](08-run-hosting-and-human-in-the-loop.md), section 3.9) |
| 3 | Each instance checks the schema version at start-up and refuses one it does not support (STO-6) |
| 4 | A run that parked under the old version resumes under the new: journal rows and cursors carry a format version, and a release reads what any earlier release of the same major version wrote (STA-5) |
| 5 | The new build keeps the agent versions that `runs versions` lists, until their runs have ended |

| Policy | |
|---|---|
| Formats (STO-7, STA-5) | A release reads every format that an earlier release of the same major version wrote, and writes only formats that the previous minor release can read. A new format is therefore read by one release before the next one writes it, so two consecutive minor versions can share a database whichever of them claims a run |
| Versions (EXT-5) | Semantic versioning. The public API changes incompatibly only in a major release. Public API baselines are checked into the repository, and an unintended change fails the build |
| Agent Framework | Each release states the range of framework versions it supports, and is tested against the lowest and the highest (PLT-5). A suite release names one framework version for all three products |
| Deprecation | A public interface that is deprecated keeps working for at least twelve months, as the suite requires |

## 13. Backup and restore

All durable state is in PostgreSQL: both schemas, and with the default file store the files too ([02](02-domain-and-data-design.md), section 10). A point-in-time backup of the database is a complete backup (NFR-REL-4). The key provider's keys are backed up by its own means. After a restore, a parked run is still parked with its checkpoint, its request and its journal from the same instant, and it resumes when it is answered. The restore test of the release tier proves that, and the suite's recovery objectives apply.

## 14. Performance, reliability and scalability

| Requirement | Target | How the design meets it | Measured by |
|---|---|---|---|
| NFR-PERF-1 | Step overhead at most 10 ms at the 95th percentile, in-memory stores | The pipelines of a run are built once and reused. Nothing reflects or allocates per call beyond the messages themselves. The in-memory journal is a dictionary | The step-overhead benchmark |
| NFR-PERF-2 | A delta reaches the caller within 5 ms; nothing buffers a response | Every stage forwards an update before it does anything else ([04](04-agent-runtime.md), section 7.2) | The streaming-delay test, and `prism.agents.stream.delay` |
| NFR-PERF-3 | 1,000 concurrent runs waiting on I/O in one process, with no thread per run | Every operation that performs I/O is asynchronous and takes a cancellation token (PLT-7). A parked run holds nothing at all | The concurrency load test |
| NFR-PERF-4 | Step overhead at most 30 ms with PostgreSQL | The time budget of [02](02-domain-and-data-design.md), section 12 | The same benchmark, on the reference deployment |
| NFR-REL-1 | A crash loses no completed step | A step is committed before its checkpoint is taken, and the journal is the authority for progress | The crash tests |
| NFR-REL-2 | An optional component cannot fail a run | Exporters, usage sinks and lifecycle handlers are behind bounded queues or guarded calls. Their failures are counted and logged | The fault-injection tests |
| NFR-REL-3 | Every network call has a timeout | The table below | An architecture test, and a timeout test per call |
| NFR-SCL-1 | Any instance resumes any run | No run state lives in a process between segments | The resume tests, on a second instance |
| NFR-SCL-2 | Two instances cannot advance one run | The run host's lease, and a step commit that is conditional on the step index | The contention test |
| NFR-SCL-3 | A tenant at its quotas adds at most 10% to another tenant's step overhead | Counters, locks and rate buckets are per tenant. An audit append locks its own tenant's row | The fairness load test |

| Call | Default timeout |
|---|---|
| A model call | 120 seconds an attempt, 180 in all |
| A tool call, an MCP call | 60 seconds |
| A Prism-RAG call, a context provider, a guardrail | 10 seconds |
| A sandbox execution | Its wall-clock limit, and a margin |
| A store command | 30 seconds |
| The secret provider, the key provider | 10 seconds |

The numeric targets are proposals to confirm against a prototype, as the requirements say. [13](13-test-strategy-and-quality-gates.md), section 9 defines the reference deployment and the tests.

## 15. Documentation

| Part (DX-2) | Content |
|---|---|
| Quick start | A working agent with one tool, in at most 20 lines of application code (DX-3), which is also a compiled and tested sample |
| A guide for each area | One for each of the eighteen areas of the requirements, section 7 |
| API reference | Generated from the documentation comments. Every public type and member has one, and a missing comment fails the build (NFR-MNT-2) |
| Operations guide | Deployment, sandbox setup, backup and restore, upgrade, and the SOC 2 mapping (release criterion 9) |
| Protocol and format references | The remote sandbox protocol, the audit hash rule and export format, the tenant export format, the error codes |
