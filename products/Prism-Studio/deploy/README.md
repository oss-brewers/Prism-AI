# Deploying Prism AI Studio

The deployment assets of Prism AI Studio (T12.4; L11, sections 6 and 7). Two images, three profiles, an upgrade script and the secrets they share.
Commands run from `products/Prism-Studio`.

| Folder or file | What it is |
|---|---|
| `../images/prism-studio` | The image `prism-studio`: the host with every role, the built web client under `/app/web`, and Prism Gateway, Prism AI Workflow and Prism-Agents as libraries |
| `../images/prism-studio-migrator` | The image `prism-studio-migrator`: `migrate --all` |
| `secrets.ps1` | Makes `deploy/secrets/` (the database's passwords, the password file and the key ring's key) and each profile's `.env` |
| `minimal/` | One container and PostgreSQL (Compose); `compose.context.yaml` adds Prism-RAG beside it |
| `standard/` | Two studio instances behind a load balancer and two runtime instances (Compose) |
| `scale/` | Each role its own deployment, with its scaling signal (Kustomize) |
| `upgrade.ps1` | The upgrade's order and its rollback, for the Compose profiles |
| `test/` | The parts as separate containers, for the deployment tests |
| `dashboards/`, `telemetry.json`, `secret-scanning/` | Grafana dashboards, the committed list of instruments and spans, the secret scanner's rules |

## The images

`./build.ps1 images` builds both, as `prism-studio/prism-studio:dev` and `prism-studio/prism-studio-migrator:dev`; `-Registry ghcr.io/oss-brewers
-Tag 1.0.0` gives them the names a release has. Nothing is released yet, so a deployment runs the images built here. It builds the web client, publishes the host and the migrator (Release, deterministic, the commit recorded), writes the
licence, the notice and the third-party notices (the .NET packages and the client's npm packages) beside them, sets every file's time to the
commit's, and builds each image from that folder alone. Both are ASP.NET Core's chiseled image, pinned by digest: no shell, the unprivileged user
`app` (uid 1654), every file read-only to it, so the containers run on a read-only file system with a tmpfs at `/tmp`. No secret is in a layer.

## Secrets

`./deploy/secrets.ps1` writes `deploy/secrets/` once (running it again keeps what exists) and copies each profile's `.env.example` to `.env`:

| File | Used by |
|---|---|
| `owner_password` | PostgreSQL's owner, which the migrator connects as and which owns every schema |
| `app_password` | The hosts' login `prism_app`: data rights only, row-level security forced (L11, section 6) |
| `management_password` | Prism-Agents' management login `prism_mgmt`: reads across its tenants, for its retention pass and a workspace's deletion |
| `pgpass` | The three logins in PostgreSQL's password-file form; the connection strings name it (`Passfile=/run/secrets/pgpass`) |
| `key_ring_key` | 32 random bytes that encrypt the host's Data Protection key ring in the database (`Prism:Studio:Host:KeyRing:KeyFile`). It wraps secrets' values, signing keys and content keys: back it up apart from the database and give every instance the same one. A certificate (`KeyRing:CertificateFile`) may stand in for it. Production refuses a host with neither |
| `rag_key_encryption_key` | Prism-RAG's own key-encryption key, where it runs beside Studio |

## Minimal

```
./deploy/secrets.ps1
docker compose -f deploy/minimal/compose.yaml up -d --wait
```

PostgreSQL, the migrator, then one container with every role at `PRISM_STUDIO_PUBLIC_URL` (by default `http://localhost:8080`). The first start writes
a one-time bootstrap code to the log (`docker compose -f deploy/minimal/compose.yaml logs studio`): the first operator creates their account with it
in the web client (the page `/setup`) or at `POST /api/v1/auth/bootstrap`. `.env` sets `PRISM_STUDIO_ALLOW_PLAIN_HTTP=true` for that `http://localhost` address. Without it, Studio refuses sign-in outside
development with `studio.auth.https_required`. Set it to `false` once the deployment is reached over a network with TLS in front. Model providers for the whole deployment go in `minimal/models.env` (from
`models.env.example`); each workspace may add its own.

With context layers, add the overlay: `docker compose -f deploy/minimal/compose.yaml -f deploy/minimal/compose.context.yaml up -d --wait`. It turns
on the context plane and runs Prism-RAG's own images beside the host, on the same database (with pgvector) and reached over HTTP; a workspace binds a
context layer to `http://prism-rag:8080`.

One machine, one workspace, no sign-in: set `PRISM_STUDIO_TENANCY=Single` and `PRISM_STUDIO_SINGLE_WORKSPACE` in `.env`. A container listens on
every interface, so the host refuses the mode until `PRISM_STUDIO_SINGLE_OUTSIDE_LOOPBACK=true` confirms that anyone who reaches the port is the
workspace's owner.

## Standard

```
./deploy/secrets.ps1
docker compose -f deploy/standard/compose.yaml up -d --wait
```

Two `studio` instances (the roles design, apps, scheduler and channels) behind Caddy, two `runtime` instances, PostgreSQL. The studio instances
reach Prism Gateway, Prism-Agents and Prism AI Workflow in the runtime instances over HTTP, with Studio's service tokens; the scheduler's and
channels' work is leased, so it runs once whichever instance holds the lease. The balancer does not buffer event streams and keeps a streaming
connection open; sessions need not be sticky. For context layers, set `PRISM_STUDIO_CONTEXT_ENABLED=true` and `PRISM_RAG_URL` to Prism-RAG's own
deployment. Put TLS in front, or give Caddy the public name.

## Scale

```
./deploy/secrets.ps1 -Path ./secrets -SecretsOnly
kubectl create namespace prism-studio
kubectl -n prism-studio create secret generic prism-studio-secrets --from-file=secrets/pgpass --from-file=secrets/key_ring_key \
  --from-file=secrets/app_password --from-file=secrets/management_password
kubectl -n prism-studio create secret generic prism-studio-keda --from-literal=connection='host=… dbname=prism user=prism_owner password=…'
kubectl apply -k deploy/scale
```

Edit `scale/settings.yaml` first (the public address, PostgreSQL, Prism-RAG, the telemetry collector) and the ingress's names. Each role is a
deployment of its own with a disruption budget and rolling updates that keep every replica until its successor is ready; the migrator is a job
that a host of a new version waits for (it refuses an older schema and restarts until the job has run). Scaling (L11, section 7.3): `apps` on open
streams and request rate (the Prometheus adapter), `runtime` on the age of the oldest pending workflow instance (KEDA), `design` on CPU (the
metrics server); `scheduler` and `channels` keep two replicas each and let leases decide who works.

## Upgrade and rollback

```
./deploy/upgrade.ps1 -Deployment standard -To 1.1.0
./deploy/upgrade.ps1 -Deployment standard -To 1.0.0 -Rollback
```

The order of L11, section 7.4: the migrator of the new version; then the runtime instances, whose runtime pack builds the plans of this version
and the two minor versions before it; then the studio instances, after which publications write the new plan versions. A rollback within a minor
version replaces studio, then runtime, without the migrator: within a minor version a migration only adds, and a host accepts a schema newer than
its own. Runs are in PostgreSQL, so a run in progress continues on the new instances. Afterwards, `prism-studio admin plans --unsupported-in-next`
lists the live versions to republish before the next release. On Kubernetes, run the migrator job of the new version, then update the runtime
deployment, then the others.

## Backup and restore

PostgreSQL and the blob store at one point in time (L11, section 7.5): published artefacts, the effect ledger and the key ring are in PostgreSQL,
so after a restore every version builds again and a parked run resumes without repeating an effect it recorded. Keep `key_ring_key` with the
backup's keys, never in it: without it the key ring, and every secret it wraps, cannot be read.

## Database roles

| Login | Role | Rights |
|---|---|---|
| `prism_owner` | The database's owner | Owns every schema; the migrator's |
| `prism_app` | `prism_studio_app`, `prism_gateway_app`, `prism_workflow_app`, `prism_agents_app` | `SELECT, INSERT, UPDATE, DELETE` on the tables; row-level security forced; cannot alter, create or drop |
| `prism_mgmt` | `prism_agents_management` | Reads Prism-Agents' runs, tenants and quotas across tenants; writes nothing |
