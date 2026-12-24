# Telemetry reference

Prism-Agents reports traces, metrics and logs through .NET's own `ActivitySource`, `Meter` and `ILogger`, so any OpenTelemetry exporter
can send them on. Nothing is exported unless your host adds an exporter, and a failing exporter never fails a run.

## Turning it on

With the package `PrismAI.Agents.OpenTelemetry`, add Prism-Agents to your OpenTelemetry setup. It adds the source and the meter, and names
the service `prism-agents` unless your host has named it; it adds no exporter.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Telemetry.cs#with-package -->
```csharp
builder.Services.AddOpenTelemetry()
    .AddPrismAgentsTelemetry();
// Then your exporter, for example .UseOtlpExporter() from OpenTelemetry.Exporter.OpenTelemetryProtocol.
```

Without the package, add them by name: the activity source and the meter are both `Prism.Agents`. The PostgreSQL stores have their own meter,
`Prism.Agents.Stores.PostgreSql`, and the sandbox executor service `Prism.Agents.Sandbox.Executor`. Model calls are traced and metered by
Prism Gateway under its own names.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Telemetry.cs#by-name -->
```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(PrismAgentsTelemetry.Name))
    .WithMetrics(m => m.AddMeter(PrismAgentsTelemetry.Name, "Prism.Agents.Stores.PostgreSql"));
```

| Setting | Effect |
|---|---|
| `Prism:Agents:Telemetry:CaptureContent` | Off by default. When on, prompts, tool arguments and results, and outputs are added to spans, after redaction. Leave it off in production unless you need it: content in telemetry leaves the stores' access control |
| `Prism:Agents:Telemetry:MetricsByTenant` | Off by default. When on, metrics carry the tenant as a dimension. With many tenants this multiplies the number of series |
| `Prism:Agents:Telemetry:ResumeMode` | Whether a resumed run continues its trace or starts a linked one |

Every span, log record and event of a run carries `prism.tenant.id`, `prism.run.id` and `prism.session.id`, the names the whole Prism suite
uses, so a dashboard can join Prism-Agents, Prism Gateway and Prism AI Workflow on them. To see a step's request as the model received it, use
`prism-agents trace` ([the command-line tool](cli.md)), which rebuilds it from the stores rather than from telemetry.

The tables below are generated from the code and checked by the documentation build. The alerts worth setting on these metrics, and what to
do when one fires, are in [the runbook](runbook.md).

## Spans

`invoke_agent` and `execute_tool` are prefixes, followed by the agent's or the tool's name, as the generative-AI conventions of OpenTelemetry
name them.

<!-- BEGIN GENERATED: spans -->
| Span | Meaning |
|---|---|
| `prism.agents.run` | One segment of a run, from a claim to a rest. |
| `prism.agents.step` | One step. |
| `prism.agents.context` | One call of a context provider. |
| `prism.agents.step.commit` | The step commit. |
| `prism.agents.sandbox.execute` | One execution in a sandbox. |
| `prism.agents.retrieval` | One retrieval from Prism-RAG. |
| `invoke_agent` | The prefix of the framework's span of one call of the inner agent, followed by the agent's name. |
| `execute_tool` | The prefix of the function-invoking client's span of one tool call, followed by the tool's name. |
<!-- END GENERATED: spans -->

## Attributes

On spans, log scopes and metric dimensions.

<!-- BEGIN GENERATED: attributes -->
| Attribute | Meaning |
|---|---|
| `prism.tenant.id` | The tenant: on every span, log record and event (suite contract). |
| `prism.run.id` | The run: on every span, log record and event of a run (suite contract). |
| `prism.session.id` | The session: on every span, log record and event of a run (suite contract). |
| `prism.agent.name` | The agent's name. |
| `prism.agent.version` | The agent's version. |
| `prism.run.root_id` | The root of the run's tree. |
| `prism.step` | The step's index. |
| `prism.error.code` | The stable code of an error, of the error catalogue (`AgentErrorCodes`). |
| `prism.host.instance` | The instance of the host that runs a segment. |
| `prism.run.resumed` | Whether a segment resumed a run that had rested. |
| `prism.run.rest` | Why a segment rested: `wait`, `suspend`, `end`, `superseded` or `failed`. |
| `prism.run.status` | A run's status. |
| `prism.run.end_reason` | Why a run ended. |
| `prism.step.replayed` | Whether a step was replayed from its journal and reached no model. |
| `prism.context.provider` | A context provider's key. |
| `prism.context.items` | The number of items a context provider supplied. |
| `prism.context.tokens` | The tokens of what a context provider supplied. |
| `gen_ai.tool.name` | The name of a tool (the generative-AI conventions). |
| `gen_ai.tool.call.id` | The id of a tool call (the generative-AI conventions). |
| `prism.tool.risk` | A tool's risk class. |
| `prism.tool.verdict` | Screening's verdict on a tool call. |
| `prism.tool.attempt` | The attempt of a tool call. |
| `prism.tool.outcome` | The outcome of a tool call: `succeeded`, `failed`, `denied`, `rejected` or `skipped`. |
| `prism.store.kind` | The kind of the store, such as `postgresql` or `in-memory`. |
| `prism.quota` | The quota that refused. |
| `prism.sandbox.provider` | A sandbox provider. |
| `prism.sandbox.isolation` | The isolation level a sandbox was established at. |
| `prism.sandbox.outcome` | The outcome of a sandbox execution: `succeeded`, `failed` or `timed_out`. |
| `prism.sandbox.exit_code` | The exit status of a sandbox execution. |
| `prism.guardrail.name` | A guardrail's identifier. |
| `prism.guardrail.stage` | The stage of a guardrail. |
| `prism.guardrail.verdict` | A guardrail's verdict. |
| `prism.approval.decision` | The decision on an approval. |
| `prism.approval.request_id` | The request id of an approval. |
| `gen_ai.tool.call.arguments` | The arguments of a tool call, captured only when content capture is on, after redaction (the generative-AI conventions). |
| `gen_ai.tool.call.result` | The result of a tool call, captured only when content capture is on, after redaction (the generative-AI conventions). |
| `prism.content.output` | The text of a step's response, captured only when content capture is on, after redaction. |
| `prism.content.context` | What a context provider supplied, captured only when content capture is on, after redaction. |
| `prism.retrieval.origin` | What retrieved: `provider`, `memory` or a tool's name. |
| `prism.retrieval.datasets` | The datasets searched. |
| `prism.retrieval.identity` | The identity of the call: `user`, `tenant_key` or `none`. |
| `prism.retrieval.passages` | The number of passages that reached the model. |
| `prism.retrieval.outcome` | The outcome: `succeeded`, `timeout`, `refused` or `unavailable`. |
| `prism.content.query` | The query, only when content capture is on, after the redactor. |
| `prism.content.passages` | The passages, only when content capture is on, after the redactor. |
<!-- END GENERATED: attributes -->

## Events

<!-- BEGIN GENERATED: events -->
| Event | Meaning |
|---|---|
| `prism.agents.context.supplied` | On a context span: what a provider supplied was recorded as a context item, or read back from one. |
| `prism.agents.approval.requested` | On a run span: the segment rests on an approval, one event per request. |
<!-- END GENERATED: events -->

## Metrics

<!-- BEGIN GENERATED: metrics -->
| Instrument | Kind | Unit | Meaning | Meter |
|---|---|---|---|---|
| `prism.agents.approval.requests` | counter | `{request}` | Approvals requested. | `Prism.Agents` |
| `prism.agents.approval.wait` | histogram | `s` | The time from an approval's request to its decision. | `Prism.Agents` |
| `prism.agents.budget.stops` | counter | `{run}` | Runs stopped by a limit of their budget. | `Prism.Agents` |
| `prism.agents.context.duration` | histogram | `s` | The duration of a context provider's call. | `Prism.Agents` |
| `prism.agents.context.strategy_rejected` | counter | — | Results of a context strategy that broke the history and were replaced by the window of whole turns. | `Prism.Agents` |
| `prism.agents.guardrail.verdicts` | counter | `{verdict}` | Guardrail verdicts other than an allow. | `Prism.Agents` |
| `prism.agents.quota.refusals` | counter | `{run}` | Starts refused by a quota. | `Prism.Agents` |
| `prism.agents.quota.warnings` | counter | — | Admissions that reached the warning share of a tenant's quota. | `Prism.Agents` |
| `prism.agents.retrieval.calls` | counter | `{retrieval}` | Retrievals from Prism-RAG, by origin and outcome. | `Prism.Agents` |
| `prism.agents.retrieval.duration` | histogram | `s` | The duration of a retrieval from Prism-RAG, in seconds, by origin. | `Prism.Agents` |
| `prism.agents.retrieval.passages` | counter | `{passage}` | Passages retrieved from Prism-RAG that reached the model, by origin. | `Prism.Agents` |
| `prism.agents.run.active` | up-down counter | `{segment}` | Segments of runs in flight in this process. | `Prism.Agents` |
| `prism.agents.run.active_time` | histogram | `s` | The active time of runs that ended. | `Prism.Agents` |
| `prism.agents.run.ended` | counter | `{run}` | Runs ended, by status and end reason. | `Prism.Agents` |
| `prism.agents.run.started` | counter | `{run}` | Runs started. | `Prism.Agents` |
| `prism.agents.sandbox.duration` | histogram | `s` | The duration of a sandbox execution. | `Prism.Agents` |
| `prism.agents.sandbox.executions` | counter | `{execution}` | Sandbox executions, by outcome. | `Prism.Agents` |
| `prism.agents.sandbox.executor.executions` | counter | `{execution}` | Executions, by outcome. | `Prism.Agents.Sandbox.Executor` |
| `prism.agents.sandbox.executor.in_use` | up-down counter | `{sandbox}` | Sandboxes in use. | `Prism.Agents.Sandbox.Executor` |
| `prism.agents.sandbox.executor.queue_time` | histogram | `s` | How long a request waited for a sandbox. | `Prism.Agents.Sandbox.Executor` |
| `prism.agents.step.commit.duration` | histogram | `ms` | The time of the journal's step commit. | `Prism.Agents` |
| `prism.agents.step.duration` | histogram | `s` | The duration of a step. | `Prism.Agents` |
| `prism.agents.step.overhead` | histogram | `ms` | A step's duration less its time in the model and in tools. | `Prism.Agents` |
| `prism.agents.store.duration` | histogram | `ms` | Time spent in a store operation, from opening the connection to the last result. | `Prism.Agents.Stores.PostgreSql` |
| `prism.agents.store.round_trips` | counter | `{round_trip}` | Round trips to the database, by store operation. | `Prism.Agents.Stores.PostgreSql` |
| `prism.agents.tool.calls` | counter | `{call}` | Tool calls, by outcome. | `Prism.Agents` |
| `prism.agents.tool.duration` | histogram | `s` | The duration of a tool call that ran. | `Prism.Agents` |
<!-- END GENERATED: metrics -->
