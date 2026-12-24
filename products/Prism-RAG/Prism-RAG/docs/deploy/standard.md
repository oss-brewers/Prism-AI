# Standard profile

**Level:** Intermediate · **Status:** Available now — WP-5.14 (release R2) and WP-8.11 (R4), with the air-gapped overlay and the checks of WP-9.7 (R3)

## In short

The API and the worker run in containers of their own, with PostgreSQL. Compose profiles add what a deployment needs: an S3-compatible object store, Valkey as the cache and the leases, NATS as the queue's transport, Qdrant as the search store, the remote code sandbox, an observability stack and a local model server. Two overlays add a TLS proxy and an air-gapped network layout (NFR-PORT-003).

## Run it

```bash
prismrag admin compose init deploy/compose        # secrets, .env from .env.example, objectstore.env
# set PRISMRAG_PUBLIC_URL and COMPOSE_PROFILES in deploy/compose/standard/.env
docker compose -f deploy/compose/standard/compose.yaml up -d --wait
```

With the TLS proxy: add `-f deploy/compose/standard/compose.proxy.yaml` ([TLS and reverse proxy](tls-and-reverse-proxy.md)). Without internet access: add `compose.airgap.yaml` as well ([Air-gapped](air-gapped.md)).

## The optional profiles

| Profile | Adds | Select it with |
|---|---|---|
| `layout` | Installs the layout model pack, once, before the worker starts | `PRISMRAG_MODEL_PACK` (default `c-balanced`) |
| `qdrant` | Qdrant | `PRISMRAG_SEARCH_PROVIDER=qdrant` |
| `s3` | An S3-compatible object store (RustFS) | `PRISMRAG_BLOB_PROVIDER=s3`, the `PRISMRAG_S3_*` settings |
| `valkey` | Cache and, if asked, leases | `PRISMRAG_CACHE_PROVIDER=redis`, `PRISMRAG_LEASE_PROVIDER=redis` |
| `nats` | The queue's transport and the event bus | `PRISMRAG_QUEUE_PROVIDER=nats` |
| `sandbox` | The remote sandbox executor, on a network with no route out | `PRISMRAG_SANDBOX_PROVIDER=remote` |
| `observability` | An OpenTelemetry collector and the dashboard on this machine | `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317` |
| `ollama` | A local model server | An Ollama provider in the UI at `http://ollama:11434` |

Profiles combine: `COMPOSE_PROFILES=layout,s3,valkey,observability`. Every variable is documented, with its default, in `deploy/compose/standard/.env.example`; the full listing is section 4 of the [Docker Compose specification](../../../implementation/13-docker-compose.md).

## Health checks

Every long-running service has a health check, and the hosts wait for the services they need to be healthy. The observability profile's collector and dashboard are the exception: their vendors' images carry no program to check with, and nothing waits on them, as the hosts send telemetry without waiting for it.

## Scaling on one machine

`PRISMRAG_WORKER_REPLICAS` runs more workers. More than one API replica needs the proxy overlay, as the API publishes one port. To split the worker's roles, run the `worker` service under several names in an overlay of your own, each with its `PRISMRAG_WORKER_ROLES`.

## Related

- [Kubernetes (Scale profile)](kubernetes.md) — when one machine is no longer enough
- [Sizing](sizing.md), [Upgrade](upgrade.md)
- [Deployment profiles](../operate/deployment-profiles.md), [Scaling and resilience](../operate/scaling-and-resilience.md)
