# Minimal profile

**Level:** Beginner · **Status:** Available — the Compose file and the checks of `ComposeFilesTests`, `ComposeMinimalSmokeTests` and `MinimalProfileTests`: the profile of L11, section 7

## In short

One application container, which runs the API, the MCP server and every background role, and PostgreSQL, which is the database, the search store, the queue and the lease provider. Uploaded files are kept on a named volume, and models are reached through Prism Gateway, in the same container. This is what the [quick start](../quickstart.md) runs, and it suits evaluation and small teams.

## Run it

```bash
prism-rag admin compose init deploy/compose        # the secret files with random values, and .env from .env.example
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
docker compose -f deploy/compose/minimal/compose.yaml run --rm migrator --bootstrap <tenant>   # the tenant's first API key, printed once
```

Without the CLI, create `deploy/compose/secrets/postgres_password` and `key_encryption_key` (32 random bytes, base64)
from any random source, and copy `.env.example` to `.env`.

`up --wait` returns once PostgreSQL is healthy, the migrator has applied the schema and exited, and the application
reports ready. The application starts only after the migration succeeded.

Two things are yours to add:

- **A model connection** for Prism Gateway, with a chat and an embedding model: copy `models.env.example` to
  `models.env` beside the Compose file and uncomment the `Prism__Gateway__Connections__<name>__…` settings and the
  defaults `Prism__Gateway__Defaults__Chat` and `Prism__Gateway__Defaults__Embedding`. The `prismrag` service reads
  the file when it exists ([Models through Prism Gateway](../guide/models-through-prism-gateway.md)). Without it, each
  tenant configures its own connections through the gateway's management API.
- **The issuer** of your identity provider's tokens: `PRISM_RAG_ISSUER_AUTHORITY`, `PRISM_RAG_ISSUER` and
  `PRISM_RAG_ISSUER_AUDIENCE` in `.env`. Without one, the API accepts API keys alone.

## What it runs

| Service | Image | Notes |
|---|---|---|
| `postgres` | `pgvector/pgvector:pg17` | Its password is the file `secrets/postgres_password` |
| `volumes-init` | `busybox` | Gives the application's user its volumes, once, with no network |
| `migrator` | `prism-rag-migrator` | Runs to completion before the application starts |
| `prismrag` | `prism-rag` | Every role; HTTP on `PRISM_RAG_HTTP_PORT` (8080): the API under `/rag/v1`, the MCP server at `/mcp` |

Both Prism-RAG images come from `${PRISM_RAG_IMAGE_PREFIX:-ghcr.io/oss-brewers}`, tagged with `PRISM_RAG_VERSION` ([Images](images.md)). The settings are in `.env` (see `deploy/compose/minimal/.env.example`, which documents each) and the models in `models.env`; [L11, section 7](../../../design/low-level-design/L11-hosting-and-operations.md) gives the profile's design.

## Before it faces a network

The `.env.example` of this profile accepts credentials over plain HTTP, for a deployment reached on its own machine. Before others reach it, set `PRISM_RAG_ALLOW_PLAIN_HTTP=false` and put TLS in front ([TLS and reverse proxy](tls-and-reverse-proxy.md)), or move to the [Standard profile](standard.md) with its proxy overlay.

## Related

- [Standard profile](standard.md) — when one container is no longer enough
- [Upgrade](upgrade.md), [Sizing](sizing.md)
- [Deployment profiles](../operate/deployment-profiles.md)
