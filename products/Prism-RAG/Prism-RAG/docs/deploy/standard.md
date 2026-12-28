# Standard profile

**Level:** Intermediate · **Status:** Available — the Compose file, its profiles and overlays, and the checks of `ComposeFilesTests`, `ComposeStandardSmokeTests` and `ComposeStandardFullSmokeTests`

## In short

The API and the worker run in containers of their own, with PostgreSQL. Compose profiles add what a deployment needs: an S3-compatible object store, Valkey as the cache and the leases, NATS as the queue's transport, Qdrant as the search store, an observability stack and a local model server for Prism Gateway to reach. Two overlays add a TLS proxy and an air-gapped network layout.

## Run it

```bash
prism-rag admin compose init deploy/compose        # secrets, .env from .env.example, objectstore.env
# set PRISM_RAG_PUBLIC_URL and COMPOSE_PROFILES in deploy/compose/standard/.env
docker compose -f deploy/compose/standard/compose.yaml up -d --wait
```

With the TLS proxy: add `-f deploy/compose/standard/compose.proxy.yaml` ([TLS and reverse proxy](tls-and-reverse-proxy.md)). Without internet access: add `compose.airgap.yaml` as well ([Air-gapped](air-gapped.md)).

## The optional profiles

| Profile | Adds | Select it with |
|---|---|---|
| `layout` | Installs the layout model pack, once, before the worker starts | `PRISM_RAG_MODEL_PACK` (default `c-balanced`) |
| `qdrant` | Qdrant | `PRISM_RAG_SEARCH_PROVIDER=qdrant` |
| `s3` | An S3-compatible object store (RustFS) | `PRISM_RAG_BLOB_PROVIDER=s3`, the `PRISM_RAG_S3_*` settings |
| `valkey` | Cache and, if asked, leases | `PRISM_RAG_CACHE_PROVIDER=redis`, `PRISM_RAG_LEASE_PROVIDER=redis` |
| `nats` | The queue's transport and the event bus | `PRISM_RAG_QUEUE_PROVIDER=nats` |
| `observability` | An OpenTelemetry collector and the dashboard on this machine | `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317` |
| `ollama` | A local model server | A Prism Gateway connection to `http://ollama:11434` (`Prism__Gateway__Connections__ollama__Provider=ollama`, `…__Endpoint`, `…__AllowInsecureTransport=true`) in a `compose.override.yaml` |

Profiles combine: `COMPOSE_PROFILES=layout,s3,valkey,observability`. Every variable is documented, with its default, in `deploy/compose/standard/.env.example`. As for the Minimal profile, give Prism Gateway a model connection and the API the issuer of your tokens, and make a tenant's first API key with `docker compose run --rm migrator --bootstrap <tenant>` ([Minimal profile](minimal.md#run-it)).

## Health checks

Every long-running service has a health check, and the hosts wait for the services they need to be healthy. The observability profile's collector and dashboard are the exception: their vendors' images carry no program to check with, and nothing waits on them, as the hosts send telemetry without waiting for it.

## Scaling on one machine

`PRISM_RAG_WORKER_REPLICAS` runs more workers. More than one API replica needs the proxy overlay, as the API publishes one port. To split the worker's roles, run the `worker` service under several names in an overlay of your own, each with its `PRISM_RAG_WORKER_ROLES`.

## Related

- [Kubernetes (Scale profile)](kubernetes.md) — when one machine is no longer enough
- [Sizing](sizing.md), [Upgrade](upgrade.md)
- [Deployment profiles](../operate/deployment-profiles.md), [Scaling and resilience](../operate/scaling-and-resilience.md)
