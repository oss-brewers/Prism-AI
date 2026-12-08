# Operating Prism-RAG

**Level:** Beginner → Advanced · **Status:** Partly available — see each page

## In short

This section is for the people who install, configure, run, watch and upgrade Prism-RAG. It explains how the hosts read their configuration, which processes make up a deployment, how the database is migrated, how to see what the system is doing, how to make it safe, how it scales and recovers, and what to do when it will not start. Prism-RAG is early in its implementation: today it runs on a development machine under the Aspire application model, and the first supported deployment (Docker Compose, Minimal profile) arrives with release R1. Every page says plainly which parts exist and which are still designed.

## Where things stand

| Available now | Designed, not yet built |
|---|---|
| API host, worker, migrator, CLI and the Aspire application model | Container images and Docker Compose profiles (WP-4.12, R1) |
| PostgreSQL with the schema version guard and row-level security | A search store (WP-3.3, R1): without it there is no production deployment |
| Host roles, the job queue with leases and retries, the outbox and inbox; the admin console with the system status, host heartbeats and dead-lettered jobs (WP-9.2) | Usage, quotas and retention (WP-9.3, R3) |
| Health endpoints, OpenTelemetry with OTLP export, the audit log; the telemetry content policy, per-workspace trace export, dashboards and alert rules (WP-9.8) | Database instrumentation in traces |
| HTTPS enforcement, secure cookies, rate limits, encrypted secret store | Trusted-proxy handling, the SSRF guard, the sandbox, external sign-in |
| `prismrag admin bootstrap`, `migrate`, `status`, `config explain`, `settings`, `jobs`, `plugins`, `users`, `secrets rotate`, `diagnostics` (WP-9.4, awaiting review) | — |

The authoritative record is [`implementation/STATUS.md`](../../../implementation/STATUS.md); a readable summary is [Current status](../current-status.md).

## Pages

| Page | What it covers | Status |
|---|---|---|
| [Configuration](configuration.md) | Sources and precedence, `PrismRag:` keys and environment variables, start-up validation, secrets, runtime settings, and a reference of every key in code | Partly available |
| [Deployment profiles](deployment-profiles.md) | The processes, host roles, the Minimal, Standard and Scale profiles, sizing, and what runs today | Partly available: the Aspire model only |
| [Database and migrations](database-and-migrations.md) | PostgreSQL, the migrator, schema versions, upgrades, backup and restore | Partly available |
| [Backup and restore](backup-and-restore.md) | Point-in-time recovery of the database, blob snapshots, the key ring, the index rebuilt after a restore, the restore drill | Available now (WP-9.12) |
| [Monitoring and health](monitoring-and-health.md) | Health endpoints, logs, metrics and traces, the Aspire dashboard, the audit log | Available |
| [Telemetry](telemetry.md) | The spans, attributes and metrics, the content policy, per-workspace trace export, the dashboards and alert rules | Available (WP-9.8) |
| [Security hardening](security-hardening.md) | A production checklist: TLS and HSTS, secrets and key rings, authentication and cookies, response headers and the content security policy, cross-origin requests, rate limits, upload limits, content scanning, SSRF, plugins, sandbox, redaction, supply chain | Available (WP-9.10) |
| [Data-flow inventory](data-flow-inventory.md) | Where each kind of data is kept and every destination the platform may send data to, by data category, with the setting that names it; generated from the code | Available (WP-9.10, generated since WP-10.7) |
| [Compliance evidence pack](../compliance/evidence-pack.md) | What the evidence pack holds, how to build it from a commit, how to verify the audit sample, and the [controls mapping](../compliance/controls-mapping.md) to ISO/IEC 27001:2022, SOC 2 and the GDPR | Available (WP-10.7); the penetration test is not performed |
| [Penetration test](penetration-test.md) | The scope, test tenant, rules and fix-and-retest cycle of the independent penetration test | Planned: the test is not yet run |
| [Scaling and resilience](scaling-and-resilience.md) | Scaling API and workers, queues and concurrency, leases, outbox, graceful shutdown, retries | Partly available |
| [Performance, load, soak and chaos](performance.md) | The load scenarios, benchmarks, soak and chaos suites: their profiles, gates, variables and pipelines | Available (WP-9.9) |
| [Large-scale validation](scale-validation.md) | The scale suite (100 million chunks, 10,000 workspaces, autoscaled ingestion): how to run it on a workstation and on a dedicated environment, and the results measured so far | Available (WP-10.4); the full-scale run is open |
| [Search store tuning](search-tuning.md) | Shards, replicas, index parameters and tenant placement for PostgreSQL, Qdrant, Elasticsearch, OpenSearch and Azure AI Search, from the scale results | Available (WP-10.4) |
| [Troubleshooting](troubleshooting.md) | Start-up failures with their exact messages, and how to diagnose | Available now |
| [Migrating a deployment of the reference implementation](migration.md) | The migration toolkit: exporting the source, planning, importing through the API, running again after a failure, and what is left to do | Available (WP-10.5) |

The per-profile deployment guides, with TLS, sizing and upgrades, are in [Deploying Prism-RAG](../deploy/README.md) (WP-9.7).

## The operator's guide

From installing to recovering, in the order an operator meets each task:

| Task | Read |
|---|---|
| Install | [Deploying Prism-RAG](../deploy/README.md): [images](../deploy/images.md), the [Minimal](../deploy/minimal.md) and [Standard](../deploy/standard.md) profiles, [Kubernetes](../deploy/kubernetes.md), [air-gapped sites](../deploy/air-gapped.md), [TLS](../deploy/tls-and-reverse-proxy.md) |
| Configure | [Configuration](configuration.md), and every key with its default and values in [Configuration options](../reference/options.md) |
| Upgrade | [Upgrade](../deploy/upgrade.md): the procedure, what happens to work in flight, and the compatibility policy |
| Back up and restore | [Backup and restore](backup-and-restore.md) |
| Scale | [Scaling and resilience](scaling-and-resilience.md), [Sizing](../deploy/sizing.md), [Search store tuning](search-tuning.md) |
| Troubleshoot | [Troubleshooting](troubleshooting.md), [Monitoring and health](monitoring-and-health.md) |

## Where to start

- **Trying it out on your machine:** [Run it locally](../getting-started/run-locally.md), then [Deployment profiles](deployment-profiles.md) to understand what you started.
- **Planning a deployment:** [Deployment profiles](deployment-profiles.md), [Security hardening](security-hardening.md), [Database and migrations](database-and-migrations.md).
- **Something does not start:** [Troubleshooting](troubleshooting.md).
- **Looking up a setting:** the reference tables at the end of [Configuration](configuration.md).

## Related

- [Getting started](../getting-started/what-is-prism-rag.md) · [Administration guide](../guide/administration.md)
- [Architecture](../architecture/README.md) · [Extending](../extending/README.md) · [Contributing](../contributing/README.md)
- [Glossary](../reference/glossary.md)
- Design document 07, [API, security and operations](../../../design/07-api-security-operations.md); [Docker Compose specification](../../../implementation/13-docker-compose.md)
