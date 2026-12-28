# The Minimal profile

One application container with every role, and PostgreSQL with `pgvector` for the relational store, search, the job queue and leases; uploaded files on a Docker volume. It is the profile of the [quick start](../../../docs/quickstart.md); the specification of these files is section 7 of L11, the low-level design of hosting and operations.

| Service | Image | Does |
|---|---|---|
| `postgres` | `pgvector/pgvector:pg17` | The database, with `pgvector` |
| `volumes-init` | `busybox:1.37` | Gives the application's user the `blobs` and `models` volumes once, then exits |
| `migrator` | `ghcr.io/oss-brewers/prism-rag-migrator` | Applies the schema, then exits; the application starts only after it succeeded |
| `prismrag` | `ghcr.io/oss-brewers/prism-rag` | The API, the MCP endpoint and every background role, on port 8080; it starts the parser host's processes itself |

```powershell
./build.ps1 images                                                            # the images, from the source
dotnet run --project src/Hosts/PrismRag.Cli -- admin compose init deploy/compose   # the secrets, and .env
cp deploy/compose/minimal/models.env.example deploy/compose/minimal/models.env       # then name the model endpoint
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
```

The settings are in `.env` (from `.env.example`, which says what each is); the models in `models.env` (from `models.env.example`: Prism Gateway's connections and default models, which each tenant may also configure for itself); the secrets are the files under `../secrets/`, never variables: `postgres_password` and `key_encryption_key` (back it up: the stored secrets cannot be read without it). `./build.ps1 images` tags the images it builds as `ghcr.io/oss-brewers/<image>:<version>`, so the files run them in place of the published ones.

The application connects as the owner login and takes the database role `prism_rag_app` on every connection, which the migrator creates: it has data privileges only, and row-level security is forced for it.

The application runs as a user other than root on a read-only file system, with every capability dropped. `PRISM_RAG_ALLOW_PLAIN_HTTP=true` in `.env.example` accepts credentials over plain HTTP, for `http://localhost` only; for a deployment reached over a network, set it to `false` and put TLS in front of it. Callers present a token from the issuer that `PRISM_RAG_ISSUER_AUTHORITY`, `PRISM_RAG_ISSUER` and `PRISM_RAG_ISSUER_AUDIENCE` name (Prism AI Studio, or the organisation's identity provider), or an API key made with such a token.

| To | Run |
|---|---|
| See each service | `docker compose -f deploy/compose/minimal/compose.yaml ps` |
| Read the application's log | `docker compose -f deploy/compose/minimal/compose.yaml logs -f prismrag` |
| Upgrade | Build or pull the new images, set `PRISM_RAG_VERSION`, then `up -d --wait`: the migrator runs first |
| Back up | The database (`pg_dump` in the `postgres` container), the `blobs` volume, and `../secrets/key_encryption_key` |
| Stop, keeping the data | `docker compose -f deploy/compose/minimal/compose.yaml down` |
| Remove everything | `docker compose -f deploy/compose/minimal/compose.yaml down -v` |