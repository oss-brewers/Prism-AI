# Operating Prism-RAG

**Level:** Beginner → Advanced · **Status:** Available — see each page for what it covers and what is still open

## In short

This section is for the people who install, configure, run, watch and upgrade Prism-RAG, the context layer of the Prism
AI suite. Prism-RAG is a backend: an API, an MCP server and background workers over PostgreSQL. It has no screen, no user
accounts and no model gateway of its own. Callers are authenticated by the deployment's identity provider or by API keys,
and every model is reached through Prism Gateway, which runs in the same process. The pages below explain how the hosts
read their configuration, which processes make up a deployment, how the database is migrated, how to see what the system
is doing, how to make it safe, how it scales and recovers, and what to do when it will not start.

## Pages

| Page | What it covers |
|---|---|
| [Configuration](configuration.md) | Sources and precedence, `Prism:Rag:` keys and their environment form, start-up validation, secrets, runtime settings |
| [Deployment profiles](deployment-profiles.md) | The processes, host roles, the Minimal, Standard and Scale profiles, and how Prism-RAG runs inside another host |
| [Database and migrations](database-and-migrations.md) | PostgreSQL, the migrator, the first API key, schema versions, moving the search store |
| [Backup and restore](backup-and-restore.md) | Point-in-time recovery of the database, blob snapshots, the key rings, the index rebuilt after a restore, the restore drill |
| [Monitoring and health](monitoring-and-health.md) | Health endpoints, logs, metrics and traces, the system status, the audit sink |
| [Telemetry](telemetry.md) | The spans, attributes and metrics, the content policy, the dashboards and alert rules |
| [Security hardening](security-hardening.md) | A production checklist: TLS, issuers and API keys, the key rings, headers, cross-origin requests, limits, uploads, scanning, the outbound guard, plugins, redaction, supply chain |
| [Data-flow inventory](data-flow-inventory.md) | Where each kind of data is kept and every destination Prism-RAG may send data to, with the setting that names it |
| [Compliance evidence pack](../compliance/evidence-pack.md) | What the evidence pack holds and how it is built; the [controls mapping](../compliance/controls-mapping.md) |
| [Penetration test](penetration-test.md) | The scope, test tenant, rules and fix-and-retest cycle of the independent penetration test (not yet run) |
| [Scaling and resilience](scaling-and-resilience.md) | Scaling API and workers, queues and concurrency, leases, outbox, graceful shutdown, retries |
| [Performance, load, soak and chaos](performance.md) | The load scenarios, benchmarks, soak and chaos suites |
| [Large-scale validation](scale-validation.md) | The scale suite and the results measured so far |
| [Search store tuning](search-tuning.md) | Shards, replicas, index parameters and tenant placement for each search store |
| [Troubleshooting](troubleshooting.md) | Start-up failures with their exact messages, and how to diagnose |
| [Importing from the reference implementation](migration.md) | The import tool and where it stands after the re-scope |

The per-profile deployment guides, with TLS, sizing and upgrades, are in [Deploying Prism-RAG](../deploy/README.md).

## The operator's guide

From installing to recovering, in the order an operator meets each task:

| Task | Read |
|---|---|
| Install | [Deploying Prism-RAG](../deploy/README.md): [images](../deploy/images.md), the [Minimal](../deploy/minimal.md) and [Standard](../deploy/standard.md) profiles, [Kubernetes](../deploy/kubernetes.md), [air-gapped sites](../deploy/air-gapped.md), [TLS](../deploy/tls-and-reverse-proxy.md) |
| Connect models | [Models through Prism Gateway](../guide/models-through-prism-gateway.md) |
| Let callers in | [Access and API keys](../guide/access-and-api-keys.md): the issuer of the access tokens, and the first API key ([Database and migrations](database-and-migrations.md#make-the-first-api-key)) |
| Configure | [Configuration](configuration.md), and every key with its default and values in [Configuration options](../reference/options.md) |
| Upgrade | [Upgrade](../deploy/upgrade.md): the procedure, what happens to work in flight, and the compatibility policy |
| Back up and restore | [Backup and restore](backup-and-restore.md) |
| Scale | [Scaling and resilience](scaling-and-resilience.md), [Sizing](../deploy/sizing.md), [Search store tuning](search-tuning.md) |
| Administer tenants | [Administration](../guide/administration.md): limits, retention, erasure and export |
| Troubleshoot | [Troubleshooting](troubleshooting.md), [Monitoring and health](monitoring-and-health.md) |

## What is not here

Sign-in, users, workspaces and invitations, mail, model provider instances, chat channels, agents, workflows and the code
sandbox left Prism-RAG with the re-scope. Their operation is described by the component that owns each now: Prism AI
Studio (the experience and the users), Prism-Agents (agents, the sandbox, the suite's audit trail), Prism Gateway (models)
and Prism Workflow (workflows). See [The Prism AI suite](../Prism-AI/README.md).

## Related

- [Getting started](../getting-started/what-is-prism-rag.md) · [Administration guide](../guide/administration.md)
- [Architecture](../architecture/README.md) · [Extending](../extending/README.md) · [Contributing](../contributing/README.md)
- [Glossary](../reference/glossary.md)
- Low-level design [L11, hosting and operations](../../../design/low-level-design/L11-hosting-and-operations.md); design document [09, API, hosting and operations](../../../design/design/09-api-hosting-and-operations.md)
