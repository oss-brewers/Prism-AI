# The Minimal profile

One application container with every role, and PostgreSQL for the relational store, search, the job queue and leases; uploaded files on a Docker volume. It is the profile of the [quick start](../../../docs/quickstart.md), and the specification of these files is [implementation document 13](../../../../implementation/13-docker-compose.md), section 3.

| Service | Image | Does |
|---|---|---|
| `postgres` | `pgvector/pgvector:pg17` | The database, with `pgvector` |
| `volumes-init` | `busybox:1.37` | Gives the application's user the `blobs` and `models` volumes once, then exits |
| `migrator` | `prismrag/migrator` | Applies the schema, then exits; the application starts only after it succeeded |
| `prismrag` | `prismrag/api` | The API, the web client and every background role, on port 8080 |

```powershell
./build.ps1 images                                                            # the images, from the source
dotnet run --project src/Hosts/PrismRag.Cli -- admin compose init deploy/compose   # the secrets, and .env
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
```

The settings are in `.env` (from `.env.example`, which says what each is); the secrets are the files under `../secrets/`, never variables: `postgres_password`, `key_encryption_key` (back it up: the stored secrets cannot be read without it) and `bootstrap_token`, the one-time code of the first administrator.

The application runs as a user other than root on a read-only file system, with every capability dropped. `PRISM_RAG_ALLOW_PLAIN_HTTP=true` in `.env.example` lets people sign in over plain HTTP, for `http://localhost` only; for a deployment reached over a network, set it to `false` and put TLS in front of it.

| To | Run |
|---|---|
| See each service | `docker compose -f deploy/compose/minimal/compose.yaml ps` |
| Read the application's log | `docker compose -f deploy/compose/minimal/compose.yaml logs -f prismrag` |
| Upgrade | Build or pull the new images, set `PRISM_RAG_VERSION`, then `up -d --wait`: the migrator runs first |
| Back up | The database (`pg_dump` in the `postgres` container), the `blobs` volume, and `../secrets/key_encryption_key` |
| Stop, keeping the data | `docker compose -f deploy/compose/minimal/compose.yaml down` |
| Remove everything | `docker compose -f deploy/compose/minimal/compose.yaml down -v` |