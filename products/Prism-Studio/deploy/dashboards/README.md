# Dashboards of Prism AI Studio

Grafana dashboards for the instruments, spans and logs of [`../telemetry.json`](../telemetry.json) (design 09, section 4; L11, section 5),
beside the components' own. Import them into a Grafana whose data sources receive the host's OTLP export
(`OTEL_EXPORTER_OTLP_ENDPOINT`): metrics in Prometheus, traces in Tempo, logs in Loki.

| File | What it shows |
|---|---|
| `prism-studio-overview.json` | Every instrument: app requests, first event and overhead, open streams, publications, validation findings, artefact reads, the inbox, the scheduler's lag, provisioning and plane calls |
| `prism-studio-workspace.json` | One workspace, from the spans and log lines that carry `prism.tenant.id`: its runs, its failed plane calls, its log lines |
| `prism-studio-run.json` | One run: the trace `studio.app.run` starts, with the component's run as its child, and the log lines that carry `prism.run.id` |

`TelemetryNamesTests` holds the overview to the list: every instrument of `telemetry.json` has a panel.
