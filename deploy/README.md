# Deploying the Prism AI suite

`deploy.ps1` deploys every product of the suite on one machine with Docker Compose, from one command. It runs each product's own deployment
as that product documents it, so each product's deploy README stays the reference for its settings. It needs PowerShell 7 and Docker
with Compose v2. Commands run from the repository's root.

Nothing of the suite is released yet: neither the suite nor any of its products. Version 1.0.0 in the sources, and the tag `1.0.0` on the
images built here, name the version being prepared. No image has been published, so build the images from the sources with `images`, as
below.

```powershell
./deploy/deploy.ps1 init      # deploy/suite.env, the database's secrets, and each product's secrets and settings (kept if they exist)
./deploy/deploy.ps1 images    # every product's images from the source at this commit, tagged 1.0.0
./deploy/deploy.ps1 up        # starts the database and the suite, and waits until each product is ready
./deploy/deploy.ps1 status
./deploy/deploy.ps1 down      # keeps the data; add -Volumes -Force to delete it
```

## What runs

| Product | How it runs | Address (deploy/suite.env) |
|---|---|---|
| Prism AI Studio | `products/Prism-Studio/deploy`, the minimal profile (or `-StudioProfile standard`) | `http://localhost:8080` |
| Prism-RAG | Beside a minimal Studio, through Studio's context overlay and on Studio's database. On its own, `products/Prism-RAG/Prism-RAG/deploy/compose/minimal` | Through Studio, or `http://localhost:8081` |
| Prism Gateway | The Compose files of `products/Prism-Gateway/deploy`, with the settings its `deploy.ps1 init` wrote | `http://127.0.0.1:8082` |
| Prism-Agents | The Compose files of `products/Prism-Agents/deploy`, with the settings its `deploy.ps1 init` wrote | `http://127.0.0.1:8083` |
| Prism AI Workflow | `deploy/workflow/compose.yaml`: the schema's migration, then the service host | `http://localhost:8084` |

Studio's image carries Prism Gateway, Prism AI Workflow and Prism-Agents as libraries, so Studio needs none of the other stacks. The
standalone Gateway, Agents and Workflow are the products' own hosts, for use apart from Studio. Every product keeps its data on the suite's
one PostgreSQL server (below).

Studio is reached over plain HTTP at `http://localhost:8080`, so the script sets `PRISM_STUDIO_ALLOW_PLAIN_HTTP=true`
(`Prism:Studio:Security:AllowPlainHttp`). Without it, Studio refuses sign-in outside development with `studio.auth.https_required`. Do not
reach this deployment over a network without TLS in front of it.

## One group of containers

Every product runs in one Compose project, `prism-suite`, so that the suite's containers stand together in one group (in Docker Desktop, one
entry that opens to all of them). The script names the project on every call of `docker compose`, whatever a product's own file calls it.

| Container | What it is |
|---|---|
| `prism-postgresql` | The suite's PostgreSQL server |
| `prism-studio` | Prism AI Studio (the minimal profile; the standard profile runs several instances, which Compose numbers) |
| `prism-rag` | Prism-RAG, beside Studio or on its own |
| `prism-gateway` | Prism Gateway |
| `prism-agents` | Prism-Agents |
| `prism-workflow` | Prism AI Workflow's service host |
| `prism-studio-migrate`, `prism-rag-migrate`, `prism-gateway-migrate`, `prism-agents-migrate`, `prism-workflow-migrate` | Each product's schema migration: it runs before its product on every `up` and exits |

Within one project a name belongs to one thing, and the products were written as projects of their own, so the files in `deploy/overlays/`
keep them apart:

- **Migrations.** Every product calls its migration `migrate`. The overlays take that service out and put it back under the product's name
  (`gateway-migrate` and so on), made from the product's own definition.
- **Networks.** Compose knows a network by its key in the file, and several products have a `backend` and a `frontend`. The overlays give each
  product's networks keys and names of their own (`prism-suite-gateway-backend` and so on), with the isolation the product's file gave them.
- **The server.** Its service is `postgresql`, since the products' own servers, which are left out, are services named `postgres`.

Two things follow for how the script works:

- It never passes `--remove-orphans`. To one product's files every other product's container is an orphan, and that flag would remove them.
  For the same reason it does not start or stop Prism Gateway and Prism-Agents through their own `deploy.ps1`, which pass it: it calls
  `docker compose` with their files itself. Their `init` and `token` still go through their own scripts.
- `status` shows the whole group as one table. `down -Products <some>` removes those products' containers and networks and leaves the rest.

**Coming from a deployment made before this.** The server and each product were projects of their own (`prism-suite-database`,
`prism-studio`, `prism-gateway`, `prism-agents`, `prism-workflow`). The next `up` or `down` stops and removes what is left of them, the
products first and the server last, and keeps every volume: the server's data stays in the volume `prism-suite-database_pgdata`, which keeps
that name. Only containers this folder's files started are removed; a product deployed with its own script is left alone. `up` refuses to
start the server while any other container has that volume, since two servers on one data directory destroy it.

## One PostgreSQL server

`deploy/database/compose.yaml` runs one PostgreSQL 17 with pgvector (`pgvector/pgvector:pg17`). It is not published on a port: the products'
containers reach it as `prism-postgres` on the Docker network `prism-suite-database`. Every product has its own database on it:

| Product | Database | Logins |
|---|---|---|
| Studio, and Prism-RAG beside a minimal Studio | `prism`, with `vector` | `prism_owner` (migrations), `prism_app`, `prism_mgmt`; Prism-RAG as `prism_owner` |
| Prism-RAG on its own | `prismrag`, with `vector` | `prism_rag_owner` |
| Prism Gateway | `prism_gateway` | `gateway_owner`, `gateway_app` |
| Prism-Agents | `prism_agents` | `agents_owner`, `agents_app`, `agents_management` |
| Prism AI Workflow | `prism_workflow` | `prism_workflow` |

One database for every product is not possible. Studio carries Gateway, Agents and Workflow as libraries, in schemas named like the
standalone products' own. Roles belong to the server, so each database refuses `PUBLIC`, and only its product's logins may connect to it.

- **Creating the databases.** On every `up`, before any product starts, the script makes each selected product's logins and database. It
  reads the passwords from the product's own secrets and runs the same statements as that product's bundled server or init script. It
  runs again safely, and a changed password follows.
- **Superusers.** Studio's, Prism-RAG's and Workflow's owner logins are superusers, as they were on their own servers, because their
  migrators make roles and extensions. Gateway's and Agents' logins are not.
- **TLS.** The server has TLS, with a certificate from `deploy/database/certs`. Gateway and Agents connect with `SSL Mode=VerifyFull`
  against that CA. Studio, Prism-RAG and Workflow keep their own connection settings: they use TLS when the server offers it, but they do
  not check the certificate.
- **How each product uses it.** The files in `deploy/overlays/shared-database-*.yaml` do it: they leave out the product's own server
  (the profile `own-database`, which nothing turns on). The script adds Gateway's and Agents' after their own files. Workflow's compose file
  uses the server directly.
- **Switching from the products' own servers.** `up` removes each product's old PostgreSQL container and keeps its volume, unused. Data
  is not copied: the suite starts with empty databases, and Studio prints a new one-time code for the first operator.

`down` stops the server only with the whole suite. `down -Volumes -Force` for some products drops their databases and keeps the others'.
`down -Volumes -Force` for the whole suite also removes the server's volume. For the server's own log, run `docker logs prism-postgresql`.

`-Products` picks some of them, for example `-Products studio,rag` or `-Products gateway`. `up` starts Gateway, Agents and Workflow first,
then a standalone Prism-RAG, then Studio. `down` goes in the reverse order.

## Studio with Prism-RAG

- **Minimal (the default).** Prism-RAG runs from Studio's own files, through `compose.context.yaml`. A workspace binds a context layer
  to `http://prism-rag:8080`.
- **Standard** (`-StudioProfile standard`). Prism-RAG runs as its own deployment. The script sets these, and adds the two files in
  `deploy/overlays/`, which map `host.docker.internal` on Linux too:
  - Studio's `PRISM_STUDIO_CONTEXT_ENABLED=true` and `PRISM_RAG_URL=http://host.docker.internal:8081`.
  - Prism-RAG's issuer, pointing at Studio (`http://host.docker.internal:8080`, issuer `http://localhost:8080`).

  A workspace binds a context layer to `http://host.docker.internal:8081`.

In both, Prism-RAG reads Studio's keys at the address it reached Studio at. That needs Studio built from a commit after the tag `v1.0.0`:
at that tag, Studio's discovery document names its keys at its public address, which another container cannot reach.

## Images

| `-Images` | The images |
|---|---|
| `local` (default) | Those `images` builds on this machine: `prism-studio/prism-studio`, `ghcr.io/oss-brewers/prism-rag` (Prism-RAG's own build uses that name locally), `prism-gateway`, `prism-agents/host`, `prism-workflow`. `up` refuses to start when one is missing |
| `published` | The names the products' images are to be published under, in the registry `PRISM_REGISTRY`: `prism-studio`, `prism-rag`, `prism-modelgateway`, `prism-agents-host`, `prism-workflow`. Nothing is released, so no registry holds these images yet: the option is for a registry that does, after a release or for your own builds pushed under these names |

Every image is tagged with the suite's version (`PRISM_SUITE_VERSION`, or `-Version`). Prism AI Workflow has no migrator image of its
own, so `images -Products workflow` builds the suite's migrator (`deploy/workflow/migrator`) even with `-Images published`.

When `images` builds Prism-Agents' images, it uses the Gateway and Workflow packages already in Prism-Agents' local feed. It does not run
that product's `gateway-feed` or `workflow-feed`: those remove the packages from the global NuGet cache, which breaks every locked restore
in the repository. Building also updates Prism-Agents' committed image locks, so the script puts back each lock it found unchanged.

## Settings and secrets

Each product keeps its own settings, secrets and certificates in its own deploy folder. `init` writes each one only if it is missing, and
git ignores all of them:

| Product | What `init` writes |
|---|---|
| The database | `deploy/database/secrets/postgres_password` and `deploy/database/certs/` |
| Studio | `deploy/secrets/` and each profile's `.env` |
| Prism-RAG | `deploy/compose/secrets/` and `minimal/.env` |
| Gateway, Agents | `.env`, `secrets.env` and `certs/` |
| Workflow | `deploy/workflow/secrets/` (its login's password, which `up` also writes to the password file) |

Model providers go where each product says:

- Studio: `minimal/models.env`.
- Prism-RAG: `minimal/models.env`.
- Gateway and Agents: their `secrets.env`.

`up` writes the suite's image and port into Gateway's and Agents' `.env`, because their scripts read both from it.

## Prism AI Workflow's host

Prism AI Workflow 1.0.0's service host registers no authentication of its own, and outside Development it starts only with an
authorisation policy or anonymously. The suite runs it anonymously, bound to `127.0.0.1`, where `X-Tenant-Id` chooses the tenant. Keep it
on this machine, or put it behind a host that authenticates and set `Prism__Workflow__Api__AuthorizationPolicy`.

Its database is `prism_workflow` on the suite's server. The host's own migrate-on-start is not used. Its event dispatcher starts before that migration, finds no schema and stops the host. The
suite instead runs the package's `WorkflowMigrator` as a one-off `migrate` step under the database's owner, as the stores' README asks.
The host is a shell: it serves only the workflow definitions compiled into it.

## Logs and first sign-in

```powershell
./deploy/deploy.ps1 logs -Products studio -Service studio   # the first operator's one-time code is here
./deploy/deploy.ps1 logs -Products rag -Follow
./deploy/deploy.ps1 logs -Products gateway -Service gateway
```

Gateway and Agents each print a token for their console: `products/Prism-Gateway/deploy/deploy.ps1 token -Operator`, and the same in
Prism-Agents.
