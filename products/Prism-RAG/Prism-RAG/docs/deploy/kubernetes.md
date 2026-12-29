# Kubernetes (Scale profile)

**Level:** Advanced · **Status:** Available — the manifests, their overlays and `KubernetesAssetsTests`

## In short

`deploy/kubernetes` holds the Scale profile as Kustomize manifests: a base, a component that installs the layout model pack, and two overlays — `scale` for a production cluster and `local` for a cluster on one machine (kind, k3d, Docker Desktop). The API and two groups of worker roles run as deployments of their own; the schema migration is a job the hosts wait for; the ingestion workers scale on the depth of their queue through KEDA, and the API on its processor.

## What the base holds

| Resource | Role |
|---|---|
| `prismrag-database`, `prismrag-settings` (ConfigMaps) | The settings, as environment variables (`Prism__Rag__…`). Every key is one the hosts read; the issuer of the access tokens and the Prism Gateway connections are yours to add |
| `prismrag-migrator` (Job) | Applies the schema and exits |
| `prismrag-api` (Deployment, Service, PodDisruptionBudget, HorizontalPodAutoscaler) | The API and the MCP server on 8080; two to ten replicas on processor use |
| `prismrag-worker-ingestion` (Deployment, PodDisruptionBudget, ScaledObject, TriggerAuthentication) | The `ingestion` role; one to eight replicas, one for each 20 jobs in the ingestion queue |
| `prismrag-worker-background` (Deployment, PodDisruptionBudget) | `compilation`, `sync` and `scheduler`, with the `memory`, `connectors` and `webhooks` queues, two replicas; the scheduler's work is lease-guarded |
| NetworkPolicies | Nothing reaches a pod unless a policy allows it; the API takes HTTP |
| `prismrag-api` (Ingress) | The API behind the cluster's ingress controller, with TLS |
| `prismrag` (ServiceAccount) | No token mounted, no role bound |

Every Prism-RAG container runs as user 1654 with a read-only root filesystem, no capabilities, no privilege escalation, the runtime's seccomp profile and a memory limit; the secrets are the files of the secret `prismrag-secrets` under `/run/secrets`, never values in the manifests.

## The migration comes first

The job runs the migrator to completion. Each host pod has an init container, `wait-for-schema`, that runs the migrator with `--wait 900`: it changes nothing and waits until the database is at a schema the release runs against — the check the hosts make when they start — so the hosts start once the migration is done instead of failing until it is.

## Deploy to a cluster

The cluster needs KEDA (2.21), a metrics server and an ingress controller; the `scale` overlay sets ingress-nginx's annotations for streamed answers and 1 GiB uploads.

1. Edit `deploy/kubernetes/overlays/scale/settings.yaml`: where PostgreSQL 17 with pgvector is, the S3-compatible store and its bucket, the public address, the issuer of the access tokens (`Prism__Rag__Access__Issuers__0__…`), the Prism Gateway connections (`Prism__Gateway__Connections__…`), and the ingress controller's pod network (whose forwarded headers the API trusts). Set the host of the Ingress, and the image tags and registry in `kustomization.yaml`: the manifests name `ghcr.io/oss-brewers/prism-rag` (the API), `prism-rag-parser` (both groups of workers), `prism-rag-migrator` (the job and the hosts' wait for it) and, with the layout component, `prism-rag-cli`.
2. Create the namespace and the secret, from files made by `prism-rag admin compose init` or by hand:

   ```bash
   kubectl create namespace prismrag
   kubectl -n prismrag create secret generic prismrag-secrets --from-file=postgres_password \
     --from-file=key_encryption_key --from-file=s3_secret_key
   ```

3. Apply: `kubectl apply -k deploy/kubernetes/overlays/scale`, then `kubectl -n prismrag wait --for=condition=complete job/prismrag-migrator`.
4. Without tokens of your identity provider, make a tenant's first API key with the migrator image (`--bootstrap <tenant>`, run as a one-off job with the migrator's settings and secret); it is printed once in the job's log ([Database and migrations](../operate/database-and-migrations.md#make-the-first-api-key)).

`./build.ps1 deploy-assets` renders each overlay into `artifacts/deploy/kubernetes/<overlay>.yaml` and validates it, for a pipeline that applies rendered files.

## Try it on one machine

The `local` overlay brings PostgreSQL and an object store into the namespace (their data is lost with their pods), publishes the API on node port 30080 over plain HTTP, and gives the workers less memory. With a kind cluster whose node maps port 30080 to the machine, KEDA installed, and the images loaded (`kind load docker-image ghcr.io/oss-brewers/prism-rag:<version>`, and the same for `prism-rag-parser` and `prism-rag-migrator`, as `./build.ps1 images` tags them), the steps above with `overlays/local` give a deployment at `http://localhost:30080`. `KubernetesAssetsTests` does exactly this.

## Autoscaling

| Deployment | Signal | Range |
|---|---|---|
| `prismrag-api` | Processor use, 70 % (HorizontalPodAutoscaler; needs the metrics server) | 2–10 |
| `prismrag-worker-ingestion` | Jobs of the `ingestion` queue, waiting or leased, read from PostgreSQL by KEDA's `postgresql` scaler | 1–8, one for each 20 jobs |

KEDA reads the database with the settings of `prismrag-database` and the password of `prismrag-secrets` (a TriggerAuthentication); its own pods must reach PostgreSQL.

## Updates without downtime

Each deployment replaces a replica only once its successor is ready (`maxUnavailable: 0`). A stopping API pod first waits five seconds (a `preStop` pause), so that it has left the service's endpoints, then stops taking requests and drains what it has within its grace period. `KubernetesAssetsTests` restarts the API under continuous requests and counts no failure.

## Related

- [Upgrade](upgrade.md), [Sizing](sizing.md), [TLS and reverse proxy](tls-and-reverse-proxy.md)
- [Images](images.md)
- [Scaling and resilience](../operate/scaling-and-resilience.md)
- Low-level design [L11, section 7 (deployment)](../../../design/low-level-design/L11-hosting-and-operations.md)
