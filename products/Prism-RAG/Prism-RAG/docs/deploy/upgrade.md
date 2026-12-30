# Upgrade

**Level:** Intermediate · **Status:** Available — the migration step and the version check, the Compose and Kubernetes procedures, the compatibility policy, the release notes and the upgrade test, which passes rolling 0.1.0 onto itself as a first release does (C7.4). Open: nothing is released yet, and the first release (1.0) records the API description the compatibility check compares with

## In short

An upgrade is two steps: the migrator applies the new release's schema, then the hosts move to the new release. The hosts refuse a schema they cannot run against, so they never run on a half-migrated database. Within a major version, schema changes only add, so the old hosts keep working while the migration runs and the new ones roll in without downtime. Read the release notes first: they say which schema the release needs and what it deprecates.

## Before you start

1. Read the release notes of every release between yours and the new one. Their **Upgrading** section names the schema version, the deprecated API operations, the built-in templates and skills that changed (a changed built-in is a new version number; the old ones keep resolving), and, when needed, a step to take first: **No rolling upgrade** (a new major version of the schema) or an index migration (`prism-rag admin search migrate --schema`).
2. Take a base backup and a blob snapshot ([Backup and restore](../operate/backup-and-restore.md)), and check that you have the key-encryption key.
3. See what the migration will apply: `docker compose run --rm migrator --dry-run`.

## On Docker Compose

```bash
# in .env: PRISM_RAG_VERSION=<new version>   (the tag of prism-rag, prism-rag-parser, prism-rag-migrator and prism-rag-cli)
docker compose pull
docker compose up -d --wait
```

The `migrator` service runs first and the hosts start on the new image only after it succeeded. A failed migration leaves the running containers as they were: `docker compose up -d --wait --no-recreate migrator` tries the migration alone. The Minimal profile has one application container, which is replaced: requests made while it restarts fail. For an upgrade without a gap, put two API containers behind a load balancer and roll them one at a time, as the upgrade test does (below).

## On Kubernetes

```bash
# in the overlay's kustomization.yaml: the new tag of each image (ghcr.io/oss-brewers/prism-rag, -parser, -migrator, -cli)
kubectl -n prismrag delete job prismrag-migrator --ignore-not-found
kubectl apply -k deploy/kubernetes/overlays/scale
kubectl -n prismrag wait --for=condition=complete job/prismrag-migrator --timeout=15m
```

The job runs the new migrator; the deployments roll at the same time, and each new pod waits in its `wait-for-schema` init container until the schema is there, while the old pods keep serving. A replica is replaced only once its successor is ready.

## What happens to work in flight

| Work | During the roll | After |
|---|---|---|
| A request | Finished by the host that took it: a stopping host stops taking requests and lets those it has end within 30 seconds | — |
| A streamed answer | Ends when its host stops; nothing of an answer is stored | The client asks again |
| An ingestion progress stream | Ends with its last event id when its host stops | The client reconnects with `Last-Event-ID` and reads on |
| An ingestion job being worked on | Its host lets it run for the drain window, then cancels it and releases its lease without counting an attempt | Another host, old or new, takes it over and continues at the first stage without a result: stage results are addressed by content, so an old and a new worker read each other's |
| The search index | Unchanged | A release that changes a collection's record schema migrates it by command, adding fields in place or rebuilding from stage results under a new name and switching |

## The compatibility policy

| What | Promise | How it is kept |
|---|---|---|
| The relational schema | A host runs against its own schema version or any later minor version of the same major version; the migrator never lowers a newer version, and refuses a newer major version | `SchemaVersionGuard`, the migrator; `SchemaGuardTests` |
| The API (`/rag/v1`) | An operation is deprecated before it is removed, and removed no earlier than 12 months after. The old root `/api/v1` is answered as `/rag/v1` by the reference API host for one major version. A deprecated operation answers with the `Deprecation` header (RFC 9745: when it was deprecated), the `Sunset` header (RFC 8594: the earliest removal) and a `Link` to its successor, and is marked `deprecated` in `/openapi/v1.json` with `x-deprecated-since`, `x-sunset` and `x-successor` | `ApiDeprecation`, `ApiDeprecationTests`, the breaking-change check of `openapi-check` |
| Templates | The format `prism.rag/1.0` accepts new optional properties in a minor release, and a host never rewrites a published version; every published built-in template of an earlier release still validates and keeps its identity | `BuiltInTemplateTests` and the fixtures of earlier releases' built-ins |
| The MCP tool list | It may grow; a tool's name and its required parameters do not change | The same comparison as the API's, over the generated tool list |
| Configuration | A key keeps its meaning within a major version; every key is documented with its default and values | [Configuration options](../reference/options.md), generated from the code; `OptionsDocumentationTests` |
| Plugins | The host supports the plugin API of its major version and announces deprecations one minor version ahead (design 03) | The conformance kits |

## How an upgrade is tested

`UpgradeTests` (`./build.ps1 test-release`, in the release pipeline) starts the Minimal profile at the previous release (`PRISM_RAG_UPGRADE_FROM`) with two API containers behind a load balancer, writes data, publishes a template that a dataset pins, and queues documents behind one worker slot. It then runs the new migrator while the old API serves, starts the new API, stops the old one gracefully, and checks that no request made through the load balancer failed, that every queued document is indexed, that retrieval answers as before and an answer cites the same passage, and that the pinned template stays pinned and ingests a document uploaded after the upgrade. Without `PRISM_RAG_UPGRADE_FROM` it rolls the release under test onto itself, which is what a first release can do. `SchemaGuardTests` start the hosts and the migrator of a build against a database that a later release migrated.

## Related

- [Backup and restore](../operate/backup-and-restore.md) · [Database and migrations](../operate/database-and-migrations.md) · [Configuration options](../reference/options.md)
- [Kubernetes](kubernetes.md), [Standard profile](standard.md)
- Low-level design [L11, sections 6 and 8](../../../design/low-level-design/L11-hosting-and-operations.md), [L10, section 8 (compatibility)](../../../design/low-level-design/L10-api-contracts.md)
