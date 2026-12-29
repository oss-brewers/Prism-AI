# Air-gapped deployment

**Level:** Advanced · **Status:** Available — `compose.airgap.yaml` and `AirGappedDeploymentTests`

## In short

Prism-RAG runs without internet access when its model endpoints are local: Prism Gateway, in the same process, reaches a model server on the deployment's own network. On the Standard profile, the overlay `compose.airgap.yaml`, laid over the proxy overlay, makes every network of the deployment internal except the proxy's, which users reach, and installs the layout model pack from an offline bundle instead of downloading it.

## What changes

| | Standard profile | Air-gapped |
|---|---|---|
| Networks | `backend` routes out | `backend`, `egress` and `front` are internal; only the proxy's `edge` network routes out |
| The API | Publishes a port, or sits behind the proxy | Reached through the proxy on `front` only |
| Layout model pack | Downloaded by the `layout` profile's job | Copied from `PRISM_RAG_MODEL_BUNDLE` by the same job, with no network at all |
| Models | Any Prism Gateway connection | A Prism Gateway connection, in `models.env`, to a model server of the site that joins the backend network |

## Make the bundle

On a machine with internet access, with the release's CLI (or its image):

```bash
prism-rag admin models install c-balanced --dir ./model-bundle
# or: docker run --rm -v "$PWD/model-bundle:/bundle" ghcr.io/oss-brewers/prism-rag-cli:<version> admin models install c-balanced --dir /bundle
```

Every file is checked against the SHA-256 in the pack's manifest. Carry `model-bundle/c-balanced` to the site, together with the images `prism-rag`, `prism-rag-parser`, `prism-rag-migrator` and `prism-rag-cli` (`docker image save`, then `docker image load` at the site, under the names `PRISM_RAG_IMAGE_PREFIX` gives) and the repository's `deploy/compose`.

## Run it

```bash
prism-rag admin compose init deploy/compose
# in deploy/compose/standard/.env: PRISM_RAG_MODEL_BUNDLE=/srv/prismrag/model-bundle/c-balanced, COMPOSE_PROFILES=layout,
# PRISM_RAG_PUBLIC_URL=https://<domain>, PRISM_RAG_ALLOW_PLAIN_HTTP=false
docker compose -f deploy/compose/standard/compose.yaml -f deploy/compose/standard/compose.proxy.yaml \
  -f deploy/compose/standard/compose.airgap.yaml up -d --wait
```

The proxy's certificate comes from its own internal authority (`PRISM_RAG_TLS=internal`) unless the site gives it one. Give Prism Gateway the local model server as a connection, in `deploy/compose/standard/models.env` copied from `models.env.example` ([Models through Prism Gateway](../guide/models-through-prism-gateway.md)); its host must be in `Prism:Rag:Http:Outbound:AllowedHosts`, as it is on a private network. The issuer of the access tokens must be reachable from the backend network too, or the deployment accepts API keys alone.

## How it is tested

`AirGappedDeploymentTests` starts the profile with the overlay, checks that no container but the proxy is on a network with a route out and that a container on the backend network cannot reach the internet, checks that the pack was copied from the bundle and is complete, and ingests a document and asks for an answer against a model endpoint on the backend network.

## Related

- [Standard profile](standard.md), [TLS and reverse proxy](tls-and-reverse-proxy.md)
- [Parsing and chunking](../guide/parsing-and-chunking.md) — what the layout model pack does
- Low-level design [L11, section 7 (deployment)](../../../design/low-level-design/L11-hosting-and-operations.md)
