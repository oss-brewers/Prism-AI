# Deploying Prism-RAG

**Level:** Beginner → Advanced · **Status:** Available — the images, the Docker Compose profiles and the Kubernetes assets, built from the source; the images are `prism-rag`, `prism-rag-parser`, `prism-rag-migrator` and `prism-rag-cli` (C7.3); publishing them to a registry arrives with release 1.0, which is not made yet

## In short

Prism-RAG, the context layer of the Prism AI suite, ships its deployments in the repository: container images built from the source, Docker Compose files for one machine (the **Minimal** and **Standard** profiles) and Kubernetes manifests for a cluster (the **Scale** profile). Pick the profile by the size of what you run, follow its guide, and keep the guides on TLS, sizing and upgrades at hand. Every asset is checked by the build against the settings the code actually reads, so a variable that does nothing, a credential with a default or a container without its hardening fails the build.

## Which profile

| | Minimal | Standard | Scale |
|---|---|---|---|
| Runs on | One machine, Docker Compose | One machine, Docker Compose | A Kubernetes cluster |
| Application | One container with every role | An API container and a worker container | The API and each group of worker roles scaled on their own |
| Needs | Docker | Docker; optional services by profile | Kubernetes 1.30 or later, KEDA, an ingress controller, PostgreSQL 17 with pgvector, an S3-compatible store |
| For | Evaluation, small teams | Departments, most production use | Large corpora, many tenants |
| Guide | [Minimal](minimal.md) | [Standard](standard.md) | [Kubernetes](kubernetes.md) |

A site without internet access runs the Standard profile with the [air-gapped overlay](air-gapped.md).

## Pages

| Page | What it covers |
|---|---|
| [Images](images.md) | The four images, how they are built for x64 and arm64, their bills of materials and the vulnerability scan |
| [Minimal profile](minimal.md) | One container and PostgreSQL |
| [Standard profile](standard.md) | API and worker, with the optional services |
| [Kubernetes (Scale profile)](kubernetes.md) | The manifests, their overlays, autoscaling and the migration job |
| [Air-gapped](air-gapped.md) | No route out: the overlay, the offline model bundle, a local model server behind Prism Gateway |
| [TLS and reverse proxy](tls-and-reverse-proxy.md) | The proxy overlay, an ingress, forwarded headers |
| [Sizing](sizing.md) | Processor, memory and disk for each profile |
| [Upgrade](upgrade.md) | Moving to a new release without losing data or availability |

## How the assets are checked

`./build.ps1 deploy-assets` runs the checks a release depends on:

| Check | What it proves |
|---|---|
| `ComposeFilesTests` | `docker compose config` accepts every file and profile combination; every variable given to a Prism-RAG container is a key a host reads; every interpolated variable is documented in `.env.example`; no credential has a default; every long-running service has a health check; Prism-RAG containers are read-only, without capabilities or new privileges; only the API or the proxy publishes a port |
| `KubernetesManifestTests` | The same for the manifests, and every deployment probed, waiting for the migration, covered by a disruption budget; the ingestion workers scaled on queue depth; secrets as references only |
| `kubeconform` | Each overlay, rendered, is valid against the Kubernetes API's schemas and KEDA's |
| The options catalogue | `artifacts/deploy/options-catalogue.json`: every key the hosts read, built from their code |
| Image digests | `artifacts/deploy/images.lock.env`: each third-party image pinned by digest for the release |

The end-to-end tests deploy the assets for real: `ComposeMinimalSmokeTests`, `ComposeStandardSmokeTests`, `ComposeStandardFullSmokeTests`, `AirGappedDeploymentTests`, `ImageTests` and `KubernetesAssetsTests`.

Every deployment needs three things the assets cannot hold for you: a model connection for Prism Gateway
([Models through Prism Gateway](../guide/models-through-prism-gateway.md)), the issuer of your identity provider's access
tokens (`PRISM_RAG_ISSUER_AUTHORITY` and its neighbours in `.env`), and, without such tokens, a tenant's first API key
([Database and migrations](../operate/database-and-migrations.md#make-the-first-api-key)).

## Related

- [Deployment profiles](../operate/deployment-profiles.md) — the processes, the roles and the providers of each profile
- [Configuration](../operate/configuration.md) — how the keys are layered and named
- [Security hardening](../operate/security-hardening.md)
- Low-level design [L11, section 7 (deployment)](../../../design/low-level-design/L11-hosting-and-operations.md)
