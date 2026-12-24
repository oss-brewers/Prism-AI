# Minimal profile

**Level:** Beginner · **Status:** Available now — WP-4.12 (release R1), hardened and checked by WP-9.7

## In short

One application container, which runs the API and every background role, and PostgreSQL, which is the database, the search store, the queue and the lease provider. Uploaded files are kept on a named volume. This is what the [quick start](../quickstart.md) runs, and it suits evaluation and small teams (NFR-PORT-002).

## Run it

```bash
prismrag admin compose init deploy/compose        # the secret files with random values, and .env from .env.example
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
cat deploy/compose/secrets/bootstrap_token         # then open http://localhost:8080/bootstrap
```

Without the CLI, create `deploy/compose/secrets/postgres_password`, `key_encryption_key` (32 random bytes, base64) and `bootstrap_token` from any random source, and copy `.env.example` to `.env`.

`up --wait` returns once PostgreSQL is healthy, the migrator has applied the schema and exited, and the application reports ready. The application starts only after the migration succeeded.

## What it runs

| Service | Image | Notes |
|---|---|---|
| `postgres` | `pgvector/pgvector:pg17` | Its password is the file `secrets/postgres_password` |
| `volumes-init` | `busybox` | Gives the application's user its volumes, once, with no network |
| `migrator` | `prismrag/migrator` | Runs to completion before the application starts |
| `prismrag` | `prismrag/api` | Every role; HTTP on `PRISMRAG_HTTP_PORT` (8080) |

The settings are in `.env` (see `deploy/compose/minimal/.env.example`, which documents each); the full listing is section 3 of the [Docker Compose specification](../../../implementation/13-docker-compose.md).

## Before it faces a network

The `.env.example` of this profile allows sign-in over plain HTTP, for a deployment reached on its own machine. Before others reach it, set `PRISMRAG_ALLOW_PLAIN_HTTP=false` and put TLS in front ([TLS and reverse proxy](tls-and-reverse-proxy.md)), or move to the [Standard profile](standard.md) with its proxy overlay.

## Related

- [Standard profile](standard.md) — when one container is no longer enough
- [Upgrade](upgrade.md), [Sizing](sizing.md)
- [Deployment profiles](../operate/deployment-profiles.md)
