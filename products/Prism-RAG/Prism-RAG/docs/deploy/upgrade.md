# Upgrade

**Level:** Intermediate · **Status:** Available now — the migration step and the version check (WP-1.1), the Compose and Kubernetes procedures (WP-9.7), the compatibility policy, the release notes and the upgrade test (WP-9.12, release R3)

## In short

An upgrade is two steps: the migrator applies the new release's schema, then the hosts move to the new release. The hosts refuse a schema they cannot run against, so they never run on a half-migrated database (FR-ADM-011). Within a major version, schema changes only add (ADR-015), so the old hosts keep working while the migration runs and the new ones roll in without downtime (NFR-AVAIL-004). Read the release notes first: they say which schema the release needs, which runs it resumes and what it deprecates.

## Before you start

1. Read the release notes of every release between yours and the new one. Their **Upgrading** section names the schema version, the canvas versions it imports, the checkpoint envelopes it resumes, the deprecated API operations, and, when needed, a step to take first: **No rolling upgrade** (a new major version of the schema) or **Drain first** (runs suspended by your release cannot be resumed by the new one).
2. Take a base backup and a blob snapshot ([Backup and restore](../operate/backup-and-restore.md)), and check that you have the key-encryption key.
3. See what the migration will apply: `docker compose run --rm migrator --dry-run`.

## On Docker Compose

```bash
# in .env: PRISMRAG_VERSION=<new version>
docker compose pull
docker compose up -d --wait
```

The `migrator` service runs first and the hosts start on the new image only after it succeeded. A failed migration leaves the running containers as they were: `docker compose up -d --wait --no-recreate migrator` tries the migration alone. The Minimal profile has one application container, which is replaced: requests made while it restarts fail. For an upgrade without a gap, put two API containers behind a load balancer and roll them one at a time, as the upgrade test does (below).

## On Kubernetes

```bash
# in the overlay's kustomization.yaml: the new tag of each image
kubectl -n prismrag delete job prismrag-migrator --ignore-not-found
kubectl apply -k deploy/kubernetes/overlays/scale
kubectl -n prismrag wait --for=condition=complete job/prismrag-migrator --timeout=15m
```

The job runs the new migrator; the deployments roll at the same time, and each new pod waits in its `wait-for-schema` init container until the schema is there, while the old pods keep serving. A replica is replaced only once its successor is ready.

## What happens to work in flight

| Work | During the roll | After |
|---|---|---|
| A request | Finished by the host that took it: a stopping host stops taking requests and lets those it has end within 30 seconds | — |
| A streamed answer | Ends with its last event id when its host stops | The client reconnects with `Last-Event-ID` and reads on (NFR-AVAIL-004) |
| A suspended agent run | Stays suspended | Resumes on the new release when answered, if its checkpoint envelope is in the range the release reads (NFR-COMP-003) |
| A run or ingestion job being worked on | Its host checkpoints at the next step and releases its lease | Another host, old or new, takes it over |
| The search index | Unchanged | A release that changes a collection's layout re-indexes in the background and switches when done (NFR-COMP-005) |

## The compatibility policy

| What | Promise | How it is kept |
|---|---|---|
| The relational schema | A host runs against its own schema version or any later minor version of the same major version; the migrator never lowers a newer version, and refuses a newer major version | `SchemaVersionGuard`, the migrator; `SchemaGuardTests` |
| The API (`/api/v1`) | An operation is deprecated before it is removed, and removed no earlier than 12 months after (NFR-COMP-001). A deprecated operation answers with the `Deprecation` header (RFC 9745: when it was deprecated), the `Sunset` header (RFC 8594: the earliest removal) and a `Link` to its successor, and is marked `deprecated` in `/openapi/v1.json` with `x-deprecated-since`, `x-sunset` and `x-successor` | `ApiDeprecation`, `ApiDeprecationTests`, the breaking-change check of `openapi-check` |
| Exported agents and pipelines | Every earlier canvas schema version of the major version imports (NFR-COMP-002) | An export of each version under `tests/fixtures/canvas`; `CanvasImportCompatibilityTests` |
| Suspended runs | Every checkpoint envelope the releases of a major version write is resumed by the later ones; raising the oldest envelope a release reads is a major change, with a drain step in its notes | `CheckpointEnvelopeMigrator.OldestVersion` and `CurrentVersion`; a stored checkpoint of each version under `tests/fixtures/checkpoints`; `CheckpointEnvelopeCompatibilityTests` |
| Configuration | A key keeps its meaning within a major version; every key is documented with its default and values | [Configuration options](../reference/options.md), generated from the code; `OptionsDocumentationTests` |
| Plugins | The host supports the plugin API of its major version and announces deprecations one minor version ahead (design 03) | The conformance kits |

## How an upgrade is tested

`UpgradeTests` (`./build.ps1 test-release`, in the release pipeline) starts the Minimal profile at the previous release (`PRISMRAG_UPGRADE_FROM`) with two API containers behind a load balancer, writes data, suspends a run waiting for a person's input and queues documents behind one worker slot. It then runs the new migrator while the old API serves, starts the new API, stops the old one gracefully, and checks that no request made through the load balancer failed, that the suspended run resumes and ends, that every queued document is indexed, and that retrieval answers as before. `SchemaGuardTests` start the hosts and the migrator of a build against a database that a later release migrated.

## Related

- [Backup and restore](../operate/backup-and-restore.md) · [Database and migrations](../operate/database-and-migrations.md) · [Configuration options](../reference/options.md)
- [Kubernetes](kubernetes.md), [Standard profile](standard.md)
- [Docker Compose specification, section 7](../../../implementation/13-docker-compose.md); design document 07, [section 10.4](../../../design/07-api-security-operations.md)
