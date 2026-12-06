# Upgrade

**Level:** Intermediate · **Status:** Available now — the migration step and the version check (WP-1.1), the Compose and Kubernetes procedures (WP-9.7, release R3); the release notes, backup and restore of the general availability release arrive with WP-9.12

## In short

An upgrade is two steps: the migrator applies the new release's schema, then the hosts move to the new release. The hosts refuse a schema they cannot run against, so they never run on a half-migrated database (FR-ADM-011). Within a minor version, schema changes only add (ADR-015), so the old hosts keep working while the migration runs and the new ones roll in without downtime.

## Before you start

Back up the database and the blobs (the `blobs` volume or the bucket), and keep `key_encryption_key` safe: without it the stored secrets cannot be read. A dry run lists what the migration will apply: `docker compose run --rm migrator --dry-run`.

## On Docker Compose

```bash
# in .env: PRISMRAG_VERSION=<new version>
docker compose pull
docker compose up -d --wait
```

The `migrator` service runs first and the hosts start on the new image only after it succeeded. A failed migration leaves the running containers as they were: `docker compose up -d --wait --no-recreate migrator` tries the migration alone.

## On Kubernetes

```bash
# in the overlay's kustomization.yaml: the new tag of each image
kubectl -n prismrag delete job prismrag-migrator --ignore-not-found
kubectl apply -k deploy/kubernetes/overlays/scale
kubectl -n prismrag wait --for=condition=complete job/prismrag-migrator --timeout=15m
```

The job runs the new migrator; the deployments roll at the same time, and each new pod waits in its `wait-for-schema` init container until the schema is there, while the old pods keep serving. A replica is replaced only once its successor is ready.

## Related

- [Database and migrations](../operate/database-and-migrations.md)
- [Kubernetes](kubernetes.md), [Standard profile](standard.md)
- [Docker Compose specification, section 7](../../../implementation/13-docker-compose.md)
