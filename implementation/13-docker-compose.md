# 13 — Docker Compose Specification

Docker Compose is a first-class way to run Prism-RAG: for local development dependencies, for the **Minimal** profile (one application container and PostgreSQL) and for the **Standard** profile (separate API and worker with optional specialised services). This document is the specification for the files under `deploy/compose/`; the YAML listings are normative for service names, dependencies, health checks, volumes, security settings and variable names. They are delivered and tested by the work packages named in section 9.

Kubernetes assets for the Scale profile are generated from the Aspire application model (WP-9.7) and are not covered here.

## 1. Layout

```
deploy/compose/
├─ dev/
│  ├─ compose.yaml            dependencies only, for developers running hosts from the IDE or CLI
│  └─ .env.example
├─ minimal/
│  ├─ compose.yaml            postgres + migrator + prismrag (API with all roles)
│  ├─ .env.example
│  └─ README.md
├─ standard/
│  ├─ compose.yaml            postgres + migrator + api + worker (+ optional profiles)
│  ├─ compose.proxy.yaml      optional TLS reverse proxy overlay
│  ├─ otel-collector.yaml     collector configuration for the observability profile
│  ├─ .env.example
│  └─ README.md
└─ secrets/                   git-ignored; created by `prismrag admin compose init`
   ├─ postgres_password
   ├─ key_encryption_key
   └─ bootstrap_token
```

## 2. Images

| Image | Built from | Notes |
|---|---|---|
| `${PRISMRAG_IMAGE_PREFIX}/api:${PRISMRAG_VERSION}` | `src/Hosts/PrismRag.Api` | Serves HTTP on 8080; includes the web client; can host all roles |
| `${PRISMRAG_IMAGE_PREFIX}/worker:${PRISMRAG_VERSION}` | `src/Hosts/PrismRag.Worker` | Background roles; includes parser-host native assets; health on 8081 |
| `${PRISMRAG_IMAGE_PREFIX}/migrator:${PRISMRAG_VERSION}` | `src/Hosts/PrismRag.Migrator` | Runs to completion |
| `${PRISMRAG_IMAGE_PREFIX}/cli:${PRISMRAG_VERSION}` | `src/Hosts/PrismRag.Cli` | Administration and one-off jobs |
| `${PRISMRAG_IMAGE_PREFIX}/sandbox-executor:${PRISMRAG_VERSION}` | Remote sandbox executor | Used by the `sandbox` profile |

Images are produced by `./build.ps1 images` with the .NET SDK's container support (no Dockerfile): chiselled runtime base pinned by digest, non-root user, linux/amd64 and linux/arm64. Publishing the API first builds the React web client (`npm ci`, then the production build) and embeds its static files, so the build machine needs Node.js but the image does not. Because the base image has no shell or HTTP client, each host implements a `--healthcheck` argument that calls its own health endpoint and exits 0 or 1; Compose health checks use it.

Third-party images are pinned by tag in `.env` and, for releases, by digest.

## 3. Minimal profile

One application container plus PostgreSQL. Search, queue and leases use PostgreSQL; blobs use a named volume. This is what the quick start uses (journey J1).

```yaml
# deploy/compose/minimal/compose.yaml
name: prismrag

services:
  postgres:
    image: ${POSTGRES_IMAGE:-pgvector/pgvector:pg17}
    restart: unless-stopped
    environment:
      POSTGRES_DB: prismrag
      POSTGRES_USER: prismrag_owner
      POSTGRES_PASSWORD_FILE: /run/secrets/postgres_password
    secrets: [postgres_password]
    volumes:
      - pgdata:/var/lib/postgresql/data
    healthcheck:
      test: ['CMD-SHELL', 'pg_isready -U prismrag_owner -d prismrag']
      interval: 5s
      timeout: 3s
      retries: 20
    networks: [backend]

  # The application runs as the non-root user of its image (uid 1654), which a new named volume does not let write.
  # This step gives that user the volumes, once, and exits; it has no network.
  volumes-init:
    image: ${BUSYBOX_IMAGE:-busybox:1.37}
    restart: 'no'
    command: ['chown', '-R', '1654:1654', '/var/lib/prismrag/blobs', '/var/lib/prismrag/models']
    volumes:
      - blobs:/var/lib/prismrag/blobs
      - models:/var/lib/prismrag/models
    network_mode: none

  migrator:
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/migrator:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    restart: 'no'
    depends_on:
      postgres: { condition: service_healthy }
    environment: &prismrag-db
      PrismRag__Database__Host: postgres
      PrismRag__Database__Name: prismrag
      PrismRag__Database__OwnerUser: prismrag_owner
      PrismRag__Database__PasswordFile: /run/secrets/postgres_password
      PrismRag__Plugins__SearchIndex__Provider: postgres
    secrets: [postgres_password]
    read_only: true
    cap_drop: [ALL]
    security_opt: ['no-new-privileges:true']
    networks: [backend]

  prismrag:
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/api:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    restart: unless-stopped
    depends_on:
      postgres: { condition: service_healthy }
      migrator: { condition: service_completed_successfully }
      volumes-init: { condition: service_completed_successfully }
    environment:
      <<: *prismrag-db
      ASPNETCORE_HTTP_PORTS: '8080'
      PrismRag__Host__Roles: all
      # The job queues the host serves: none unless named.
      PrismRag__Jobs__Queues__ingestion__Concurrency: ${PRISMRAG_INGESTION_CONCURRENCY:-1}
      PrismRag__Jobs__Queues__conversations__Concurrency: '2'
      PrismRag__PublicUrl: ${PRISMRAG_PUBLIC_URL:-http://localhost:8080}
      # The plugins of the profile; a production host loads only those it is told to.
      PrismRag__Plugins__Load__Enabled__0: queue.postgres
      PrismRag__Plugins__Load__Enabled__1: search.postgres
      PrismRag__Plugins__Load__Enabled__2: storage.filesystem
      PrismRag__Plugins__Load__Enabled__3: secrets.dataprotection
      PrismRag__Plugins__Load__Enabled__4: analysis.standard
      PrismRag__Plugins__Load__Enabled__5: parsing.text
      PrismRag__Plugins__Load__Enabled__6: parsing.web
      PrismRag__Plugins__Load__Enabled__7: parsing.office
      PrismRag__Plugins__Load__Enabled__8: parsing.pdf
      PrismRag__Plugins__Load__Enabled__9: chunking.builtin
      PrismRag__Plugins__Load__Enabled__10: models.openai
      PrismRag__Plugins__Load__Enabled__11: models.openai-compatible
      PrismRag__Plugins__Load__Enabled__12: models.ollama
      PrismRag__Plugins__Load__Enabled__13: workflowhost.inprocess
      PrismRag__Plugins__JobQueue__Provider: postgres
      PrismRag__Plugins__EventBus__Provider: postgres
      PrismRag__Plugins__Leases__Provider: postgres
      PrismRag__Plugins__BlobStore__Provider: filesystem
      PrismRag__Plugins__BlobStore__Options__Root: /var/lib/prismrag/blobs
      PrismRag__Plugins__SecretStore__Provider: dataprotection
      PrismRag__Plugins__WorkflowHost__Provider: inprocess
      PrismRag__Security__KeyEncryptionKeyFile: /run/secrets/key_encryption_key
      PrismRag__Security__BootstrapTokenFile: /run/secrets/bootstrap_token
      # Sign-in over plain HTTP, for a deployment reached on this machine only; .env.example sets it for the quick start.
      PrismRag__Security__AllowPlainHttp: ${PRISMRAG_ALLOW_PLAIN_HTTP:-false}
      PrismRag__Identity__Registration: ${PRISMRAG_REGISTRATION:-closed}
      PrismRag__Telemetry__OtlpEndpoint: ${OTEL_EXPORTER_OTLP_ENDPOINT:-}
    secrets: [postgres_password, key_encryption_key, bootstrap_token]
    volumes:
      - blobs:/var/lib/prismrag/blobs
      - models:/var/lib/prismrag/models
    ports:
      - '${PRISMRAG_HTTP_PORT:-8080}:8080'
    healthcheck:
      test: ['CMD', 'dotnet', 'PrismRag.Api.dll', '--healthcheck']
      interval: 10s
      timeout: 5s
      retries: 12
      start_period: 30s
    read_only: true
    tmpfs: [/tmp]
    cap_drop: [ALL]
    security_opt: ['no-new-privileges:true']
    networks: [backend]

volumes:
  pgdata:
  blobs:
  models:

networks:
  backend:

secrets:
  postgres_password: { file: ../secrets/postgres_password }
  key_encryption_key: { file: ../secrets/key_encryption_key }
  bootstrap_token: { file: ../secrets/bootstrap_token }
```

**First run**

```bash
prismrag admin compose init deploy/compose        # creates the secrets files with random values and .env from .env.example
docker compose -f deploy/compose/minimal/compose.yaml up -d --wait
cat deploy/compose/secrets/bootstrap_token     # use at http://localhost:8080/bootstrap
```

`prismrag admin compose init` is part of the CLI (WP-4.12); without the CLI the three secret files can be created by hand from any random source.

## 4. Standard profile

API and worker are separate containers. Optional Compose **profiles** add services; each requires the matching settings in `.env`.

The listing is the profile once WP-8.11 has added its remaining services. WP-5.14 delivered the first version: `postgres`, `volumes-init` (as in the Minimal profile), `migrator`, `api`, `worker`, the `layout` profile's `model-pack` job and the `qdrant` profile, with the API and worker settings of the Minimal profile (the plugins they load listed under `PrismRag__Plugins__Load__Enabled__n`) rather than the provider variables of the later services. The delivered file is the reference for the keys it uses.

```yaml
# deploy/compose/standard/compose.yaml
name: prismrag

x-prismrag-common: &prismrag-common
  restart: unless-stopped
  read_only: true
  tmpfs: [/tmp]
  cap_drop: [ALL]
  security_opt: ["no-new-privileges:true"]
  networks: [backend]
  secrets: [postgres_password, key_encryption_key, bootstrap_token]
  depends_on:
    postgres: { condition: service_healthy }
    migrator: { condition: service_completed_successfully }

x-prismrag-env: &prismrag-env
  PrismRag__Database__Host: postgres
  PrismRag__Database__Name: prismrag
  PrismRag__Database__OwnerUser: prismrag_owner
  PrismRag__Database__PasswordFile: /run/secrets/postgres_password
  PrismRag__PublicUrl: ${PRISMRAG_PUBLIC_URL:?set PRISMRAG_PUBLIC_URL}
  PrismRag__Plugins__SearchIndex__Provider: ${PRISMRAG_SEARCH_PROVIDER:-postgres}
  PrismRag__Plugins__SearchIndex__Options__Endpoint: ${PRISMRAG_SEARCH_ENDPOINT:-}
  PrismRag__Plugins__JobQueue__Provider: ${PRISMRAG_QUEUE_PROVIDER:-postgres}
  PrismRag__Plugins__EventBus__Provider: ${PRISMRAG_QUEUE_PROVIDER:-postgres}
  PrismRag__Plugins__JobQueue__Options__Url: ${PRISMRAG_QUEUE_URL:-}
  PrismRag__Plugins__Leases__Provider: ${PRISMRAG_LEASE_PROVIDER:-postgres}
  PrismRag__Plugins__Cache__Provider: ${PRISMRAG_CACHE_PROVIDER:-memory}
  PrismRag__Plugins__Cache__Options__ConnectionString: ${PRISMRAG_CACHE_CONNECTION:-}
  PrismRag__Plugins__BlobStore__Provider: ${PRISMRAG_BLOB_PROVIDER:-filesystem}
  PrismRag__Plugins__BlobStore__Options__Root: /var/lib/prismrag/blobs
  PrismRag__Plugins__BlobStore__Options__Endpoint: ${PRISMRAG_S3_ENDPOINT:-}
  PrismRag__Plugins__BlobStore__Options__Bucket: ${PRISMRAG_S3_BUCKET:-}
  PrismRag__Plugins__BlobStore__Options__AccessKeyFile: ${PRISMRAG_S3_ACCESS_KEY_FILE:-}
  PrismRag__Plugins__BlobStore__Options__SecretKeyFile: ${PRISMRAG_S3_SECRET_KEY_FILE:-}
  PrismRag__Plugins__Sandbox__Provider: ${PRISMRAG_SANDBOX_PROVIDER:-none}
  PrismRag__Plugins__Sandbox__Options__Endpoint: ${PRISMRAG_SANDBOX_ENDPOINT:-}
  PrismRag__Plugins__SecretStore__Provider: dataprotection
  PrismRag__Security__KeyEncryptionKeyFile: /run/secrets/key_encryption_key
  PrismRag__Security__BootstrapTokenFile: /run/secrets/bootstrap_token
  PrismRag__Identity__Registration: ${PRISMRAG_REGISTRATION:-closed}
  PrismRag__Telemetry__OtlpEndpoint: ${OTEL_EXPORTER_OTLP_ENDPOINT:-}

services:
  postgres:
    image: ${POSTGRES_IMAGE:-pgvector/pgvector:pg17}
    restart: unless-stopped
    environment:
      POSTGRES_DB: prismrag
      POSTGRES_USER: prismrag_owner
      POSTGRES_PASSWORD_FILE: /run/secrets/postgres_password
    command: ["postgres", "-c", "shared_buffers=${POSTGRES_SHARED_BUFFERS:-1GB}", "-c", "max_connections=${POSTGRES_MAX_CONNECTIONS:-200}"]
    secrets: [postgres_password]
    volumes: [pgdata:/var/lib/postgresql/data]
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U prismrag_owner -d prismrag"]
      interval: 5s
      timeout: 3s
      retries: 20
    networks: [backend]

  migrator:
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/migrator:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    restart: "no"
    depends_on:
      postgres: { condition: service_healthy }
    environment: *prismrag-env
    secrets: [postgres_password]
    networks: [backend]

  api:
    <<: *prismrag-common
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/api:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    environment:
      <<: *prismrag-env
      ASPNETCORE_HTTP_PORTS: "8080"
      PrismRag__Host__Roles: api
    volumes:
      - blobs:/var/lib/prismrag/blobs
    ports:
      - "${PRISMRAG_HTTP_PORT:-8080}:8080"
    healthcheck:
      test: ["CMD", "dotnet", "PrismRag.Api.dll", "--healthcheck"]
      interval: 10s
      timeout: 5s
      retries: 12
      start_period: 30s
    deploy:
      replicas: ${PRISMRAG_API_REPLICAS:-1}

  worker:
    <<: *prismrag-common
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/worker:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    environment:
      <<: *prismrag-env
      PrismRag__Host__Roles: ${PRISMRAG_WORKER_ROLES:-ingestion,compilation,sync,runs,channels,scheduler}
      PrismRag__Jobs__Queues__ingestion__Concurrency: ${PRISMRAG_INGESTION_CONCURRENCY:-1}
      PrismRag__Jobs__Queues__conversations__Concurrency: "2"
      PrismRag__ParserHost__PoolSize: ${PRISMRAG_PARSER_PROCESSES:-2}
      PrismRag__ParserHost__MemoryLimitMegabytes: ${PRISMRAG_PARSER_MEMORY_MB:-2048}
      PrismRag__Plugins__Catalogue__layout.onnx__ModelsDirectory: /var/lib/prismrag/models
      PrismRag__Plugins__Catalogue__layout.onnx__Pack: ${PRISMRAG_MODEL_PACK:-c-balanced}
    volumes:
      - blobs:/var/lib/prismrag/blobs
      - models:/var/lib/prismrag/models:ro
    healthcheck:
      test: ["CMD", "dotnet", "PrismRag.Worker.dll", "--healthcheck"]
      interval: 10s
      timeout: 5s
      retries: 12
      start_period: 30s
    deploy:
      replicas: ${PRISMRAG_WORKER_REPLICAS:-1}
      resources:
        limits:
          memory: ${PRISMRAG_WORKER_MEMORY:-8g}

  # ---- one-off job: install the layout model pack into the models volume -------------
  model-pack:
    profiles: [layout]
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/cli:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    restart: "no"
    command: ["admin", "models", "install", "${PRISMRAG_MODEL_PACK:-c-balanced}", "--dir", "/var/lib/prismrag/models"]
    volumes: [models:/var/lib/prismrag/models]
    networks: [egress]

  # ---- optional services ------------------------------------------------------------
  qdrant:
    profiles: [qdrant]
    image: ${QDRANT_IMAGE:-qdrant/qdrant:v1.20.0}
    restart: unless-stopped
    volumes: [qdrant:/qdrant/storage]
    healthcheck:
      test: ["CMD-SHELL", "bash -c ':> /dev/tcp/127.0.0.1/6333' || exit 1"]
      interval: 5s
      timeout: 3s
      retries: 20
    networks: [backend]

  objectstore:
    profiles: [s3]
    image: ${S3_IMAGE:?set S3_IMAGE to an S3-compatible server image}
    restart: unless-stopped
    command: ${S3_COMMAND:-}
    env_file: [./objectstore.env]
    volumes: [objects:/data]
    networks: [backend]

  valkey:
    profiles: [valkey]
    image: ${VALKEY_IMAGE:-valkey/valkey:8}
    restart: unless-stopped
    command: ["valkey-server", "--save", "", "--appendonly", "no", "--maxmemory", "${VALKEY_MAXMEMORY:-512mb}", "--maxmemory-policy", "allkeys-lru"]
    healthcheck:
      test: ["CMD", "valkey-cli", "ping"]
      interval: 5s
      timeout: 3s
      retries: 20
    networks: [backend]

  nats:
    profiles: [nats]
    image: ${NATS_IMAGE:-nats:2}
    restart: unless-stopped
    command: ["--jetstream", "--store_dir", "/data", "--http_port", "8222"]
    volumes: [nats:/data]
    healthcheck:
      test: ["CMD", "wget", "-qO-", "http://127.0.0.1:8222/healthz"]
      interval: 5s
      timeout: 3s
      retries: 20
    networks: [backend]

  sandbox-executor:
    profiles: [sandbox]
    image: ${PRISMRAG_IMAGE_PREFIX:-prismrag}/sandbox-executor:${PRISMRAG_VERSION:?set PRISMRAG_VERSION}
    restart: unless-stopped
    environment:
      Sandbox__MaxConcurrent: ${SANDBOX_MAX_CONCURRENT:-4}
      Sandbox__DefaultTimeoutSeconds: "30"
      Sandbox__MemoryLimitMb: "512"
    read_only: true
    tmpfs: ["/tmp", "/work:size=512m,noexec"]
    cap_drop: [ALL]
    security_opt: ["no-new-privileges:true"]
    pids_limit: 256
    networks: [sandbox]          # no route to backend services or the internet

  otel-collector:
    profiles: [observability]
    image: ${OTEL_COLLECTOR_IMAGE:-otel/opentelemetry-collector-contrib:latest}
    restart: unless-stopped
    command: ["--config=/etc/otelcol/config.yaml"]
    volumes: ["./otel-collector.yaml:/etc/otelcol/config.yaml:ro"]
    networks: [backend]

  dashboard:
    profiles: [observability]
    image: ${ASPIRE_DASHBOARD_IMAGE:-mcr.microsoft.com/dotnet/aspire-dashboard:latest}
    restart: unless-stopped
    environment:
      DOTNET_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS: "false"
    ports:
      - "127.0.0.1:${DASHBOARD_PORT:-18888}:18888"
    networks: [backend]

  ollama:
    profiles: [ollama]
    image: ${OLLAMA_IMAGE:-ollama/ollama:latest}
    restart: unless-stopped
    volumes: [ollama:/root/.ollama]
    networks: [backend]

volumes:
  pgdata:
  blobs:
  models:
  qdrant:
  objects:
  nats:
  ollama:

networks:
  backend:
  egress:
  sandbox:
    internal: true

secrets:
  postgres_password: { file: ../secrets/postgres_password }
  key_encryption_key: { file: ../secrets/key_encryption_key }
  bootstrap_token: { file: ../secrets/bootstrap_token }
```

The `api` and `worker` services also join the `sandbox` network when the `sandbox` profile is used; this is done in an overlay generated by `prismrag admin compose init --with sandbox` so that the base file stays valid without the profile.

### 4.1 Profiles and their settings

| Profile | Adds | Required `.env` settings |
|---|---|---|
| *(none)* | `postgres`, `migrator`, `api`, `worker` | `PRISMRAG_VERSION`, `PRISMRAG_PUBLIC_URL` |
| `layout` | One-off `model-pack` job | `PRISMRAG_MODEL_PACK` (optional); run once: `docker compose --profile layout run --rm model-pack` |
| `qdrant` | Qdrant | `PRISMRAG_SEARCH_PROVIDER=qdrant`, `PRISMRAG_SEARCH_ENDPOINT=http://qdrant:6334`; then `prismrag admin search migrate --target qdrant` if data exists |
| `s3` | S3-compatible object store | `S3_IMAGE`, `PRISMRAG_BLOB_PROVIDER=s3`, `PRISMRAG_S3_ENDPOINT`, `PRISMRAG_S3_BUCKET`, key files; `objectstore.env` for the server's own settings |
| `valkey` | Cache and leases | `PRISMRAG_CACHE_PROVIDER=redis`, `PRISMRAG_CACHE_CONNECTION=valkey:6379`, optionally `PRISMRAG_LEASE_PROVIDER=redis` |
| `nats` | Message broker | `PRISMRAG_QUEUE_PROVIDER=nats`, `PRISMRAG_QUEUE_URL=nats://nats:4222` |
| `sandbox` | Remote sandbox executor on an internal network | `PRISMRAG_SANDBOX_PROVIDER=remote`, `PRISMRAG_SANDBOX_ENDPOINT=http://sandbox-executor:8080` |
| `observability` | OpenTelemetry collector and dashboard | `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317` |
| `ollama` | Local model server | Add an Ollama provider instance in the UI with base URL `http://ollama:11434` |

Profiles combine: `docker compose --profile qdrant --profile valkey --profile observability up -d --wait`.

### 4.2 Scaling on one host

`PRISMRAG_API_REPLICAS` and `PRISMRAG_WORKER_REPLICAS` scale the two services. With more than one API replica, remove the published port from `api` and use the proxy overlay. Worker roles can be split by running the `worker` service under several names in an overlay (for example `worker-ingestion` with `PRISMRAG_WORKER_ROLES=ingestion`, `worker-runs` with `runs,channels`), keeping exactly the `scheduler` role lease-guarded on any number of instances.

### 4.3 TLS reverse proxy overlay

`compose.proxy.yaml` adds a reverse proxy that terminates TLS, forwards to `api:8080`, disables response buffering for `text/event-stream`, sets a 1 GiB body limit for uploads, and passes `X-Forwarded-*` headers. `PrismRag__ForwardedHeaders__KnownProxies` is set to the proxy's network so that client addresses are trusted only from it.

## 5. Development dependencies

For developers who run the hosts from an IDE or with `dotnet run` and do not use the Aspire AppHost.

```yaml
# deploy/compose/dev/compose.yaml
name: prismrag-dev

services:
  postgres:
    image: ${POSTGRES_IMAGE:-pgvector/pgvector:pg17}
    environment:
      POSTGRES_DB: prismrag
      POSTGRES_USER: prismrag_owner
      POSTGRES_PASSWORD: ${DEV_POSTGRES_PASSWORD:?set DEV_POSTGRES_PASSWORD in .env}
    ports: ['127.0.0.1:5432:5432']
    volumes: [pgdata:/var/lib/postgresql/data]
    healthcheck:
      test: ['CMD-SHELL', 'pg_isready -U prismrag_owner -d prismrag']
      interval: 5s
      timeout: 3s
      retries: 20

  # Catches the mail the hosts send (invitations, password resets): SMTP on 1025, the inbox at http://localhost:8025.
  mail:
    image: ${MAILPIT_IMAGE:-axllent/mailpit:v1.27}
    ports: ['127.0.0.1:1025:1025', '127.0.0.1:8025:8025']

  qdrant:
    profiles: [qdrant]
    image: ${QDRANT_IMAGE:-qdrant/qdrant:v1.20.0}
    ports: ['127.0.0.1:6333:6333', '127.0.0.1:6334:6334']

  valkey:
    profiles: [valkey]
    image: ${VALKEY_IMAGE:-valkey/valkey:8}
    ports: ['127.0.0.1:6379:6379']

  nats:
    profiles: [nats]
    image: ${NATS_IMAGE:-nats:2}
    command: ['--jetstream']
    ports: ['127.0.0.1:4222:4222']

volumes:
  pgdata:
```

All ports bind to loopback. The development password comes from the developer's own `.env`; nothing is committed.

## 6. Environment variables

`.env.example` documents every variable with its default. Application settings follow the standard configuration binding: a setting `PrismRag:Plugins:SearchIndex:Provider` is the environment variable `PrismRag__Plugins__SearchIndex__Provider`.

| Variable | Default | Purpose |
|---|---|---|
| `PRISMRAG_VERSION` | *(required)* | Image tag for all Prism-RAG images |
| `PRISMRAG_IMAGE_PREFIX` | `prismrag` | Registry and repository prefix |
| `PRISMRAG_PUBLIC_URL` | `http://localhost:8080` (minimal) / *(required)* (standard) | External base URL used in links, cookies and OAuth callbacks |
| `PRISMRAG_HTTP_PORT` | `8080` | Published port |
| `PRISMRAG_REGISTRATION` | `closed` | `closed`, `open` or `invitation` |
| `PRISMRAG_ALLOW_PLAIN_HTTP` | `false` (`true` in the Minimal `.env.example`) | Sign-in over plain HTTP (`PrismRag:Security:AllowPlainHttp`), for a deployment reached on its own machine only |
| `PRISMRAG_SEARCH_PROVIDER`, `PRISMRAG_SEARCH_ENDPOINT` | `postgres`, empty | Search store plugin and endpoint |
| `PRISMRAG_QUEUE_PROVIDER`, `PRISMRAG_QUEUE_URL` | `postgres`, empty | Job queue and event bus plugin |
| `PRISMRAG_LEASE_PROVIDER` | `postgres` | Lease provider |
| `PRISMRAG_CACHE_PROVIDER`, `PRISMRAG_CACHE_CONNECTION` | `memory`, empty | Distributed cache |
| `PRISMRAG_BLOB_PROVIDER` and `PRISMRAG_S3_*` | `filesystem` | Blob store plugin and settings |
| `PRISMRAG_SANDBOX_PROVIDER`, `PRISMRAG_SANDBOX_ENDPOINT` | `none`, empty | Code sandbox |
| `PRISMRAG_WORKER_ROLES` | all background roles | Roles hosted by the worker service |
| `PRISMRAG_INGESTION_CONCURRENCY` | `1` | Documents the worker parses and indexes at once (`PrismRag:Jobs:Queues:ingestion:Concurrency`) |
| `PRISMRAG_PARSER_PROCESSES`, `PRISMRAG_PARSER_MEMORY_MB` | `2`, `2048` | Parser host processes of the worker, and the memory of each (`PrismRag:ParserHost:PoolSize`, `MemoryLimitMegabytes`) |
| `PRISMRAG_API_REPLICAS`, `PRISMRAG_WORKER_REPLICAS`, `PRISMRAG_WORKER_MEMORY` | `1`, `1`, `8g` | Scaling and limits; API replicas need the proxy overlay of WP-8.11, as the API publishes one port |
| `PRISMRAG_MODEL_PACK` | `c-balanced` | Layout model pack installed by the `layout` job |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | empty | Telemetry destination |
| `POSTGRES_IMAGE`, `BUSYBOX_IMAGE`, `MAILPIT_IMAGE`, `QDRANT_IMAGE`, `VALKEY_IMAGE`, `NATS_IMAGE`, `OLLAMA_IMAGE`, `OTEL_COLLECTOR_IMAGE`, `ASPIRE_DASHBOARD_IMAGE`, `S3_IMAGE` | as listed | Third-party image pins |
| `POSTGRES_SHARED_BUFFERS`, `POSTGRES_MAX_CONNECTIONS` | `1GB`, `200` | Database tuning |

Secrets are never environment variables: they are files under `deploy/compose/secrets/` mounted as Compose secrets and read through the `…File` settings.

## 7. Operations

| Task | Command |
|---|---|
| Start | `docker compose -f deploy/compose/<profile>/compose.yaml up -d --wait` |
| Status and health | `docker compose ps`; `prismrag admin status` |
| Logs | `docker compose logs -f api worker` |
| Upgrade | Set the new `PRISMRAG_VERSION`; `docker compose pull`; `docker compose up -d --wait` — the `migrator` service runs first, then `worker`, then `api` restart on the new image |
| Install or update the layout model pack | `docker compose --profile layout run --rm model-pack` |
| Run a CLI command | `docker compose run --rm --entrypoint prismrag cli <args>` (the `cli` image shares the backend network) |
| Back up | Database: `docker compose exec postgres pg_dump …` or physical backup; volumes `blobs` (and `objects`): snapshot or copy; `deploy/compose/secrets/key_encryption_key`: store securely |
| Restore | Restore database and blob volume; start; `prismrag admin search rebuild` when the search store was not restored |
| Stop, keep data | `docker compose down` |
| Remove everything | `docker compose down -v` (destroys volumes) |

**Upgrade ordering.** `depends_on` with `service_completed_successfully` guarantees that hosts start only after migration succeeds. A failed migration leaves the previous containers running (use `docker compose up -d --wait --no-recreate migrator` first to verify).

## 8. Security requirements for the Compose files

| # | Requirement |
|---|---|
| 1 | No credential has a default value. Required secrets fail fast with a clear message when absent. |
| 2 | Secrets are mounted as files, never passed as environment variables or command arguments. |
| 3 | Prism-RAG containers run as non-root with a read-only root filesystem, all capabilities dropped and `no-new-privileges`. |
| 4 | Only the API (or the proxy) publishes a port. Databases, stores, brokers and the sandbox are reachable only on internal networks. Development files bind to loopback. |
| 5 | The sandbox executor is on an internal network without a route to backend services or the internet. The Docker socket is never mounted into any container. |
| 6 | Third-party images are pinned (tag in `.env`, digest in release assets). |
| 7 | Every long-running service has a health check; application services wait for dependencies with `condition`. |
| 8 | The dashboard and any administrative UI of third-party services are not published beyond loopback. |
| 9 | The application connects to PostgreSQL as a non-owner role created by the migrator; only the migrator uses the owner credentials. |

## 9. Delivery and tests

| Work package | Delivers | Tests |
|---|---|---|
| WP-4.12 | `deploy/compose/dev`, `deploy/compose/minimal`, `.env.example`, `prismrag admin compose init`, host `--healthcheck` argument, quick start | `ComposeMinimalSmokeTests`: healthy within 120 s; migrator exits 0 before the API starts; bootstrap → upload → ask with citation; data survives `down`/`up`; non-root and read-only checks |
| WP-5.14 | `deploy/compose/standard` (API, worker, `layout`, `qdrant`) | `ComposeStandardSmokeTests`: ingestion runs in the worker container; `layout` job installs the pack; Qdrant profile serves search |
| WP-8.11 | Remaining profiles (`s3`, `valkey`, `nats`, `sandbox`, `observability`, `ollama`), proxy overlay | `ComposeStandardFullSmokeTests`: each profile combination reaches healthy and passes a short ingest-and-ask scenario; sandbox has no route to the backend |
| WP-9.7 | Release hardening: digests, multi-architecture images, documentation | `ComposeFilesTests`: `docker compose config` valid for every file and profile; every referenced variable exists in the options catalogue; no default credentials; every service has a health check; security settings of section 8 present |

`ComposeFilesTests` parses the YAML and asserts the rules of section 8 mechanically, so a later edit cannot silently weaken them.

## 10. Acceptance checklist

- [ ] `docker compose config` succeeds for `dev`, `minimal` and `standard` with every profile.
- [ ] Minimal profile: first cited answer following the quick start in ≤ 15 minutes on a clean machine.
- [ ] Standard profile: API and worker separate; killing the worker mid-ingestion and restarting it completes the run.
- [ ] Upgrade from the previous release with `docker compose pull && up -d --wait` preserves data and resumes suspended runs.
- [ ] No secret appears in `docker compose config` output, container environment or logs.
- [ ] All Prism-RAG containers report non-root user and read-only root filesystem.
