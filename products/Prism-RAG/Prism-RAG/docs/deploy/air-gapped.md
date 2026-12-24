# Air-gapped deployment

**Level:** Advanced · **Status:** Available now — `compose.airgap.yaml` and `AirGappedDeploymentTests` of WP-9.7 (release R3)

## In short

Prism-RAG runs without internet access when its model endpoints are local (NFR-PORT-007). On the Standard profile, the overlay `compose.airgap.yaml`, laid over the proxy overlay, makes every network of the deployment internal except the proxy's, which users reach, and installs the layout model pack from an offline bundle instead of downloading it.

## What changes

| | Standard profile | Air-gapped |
|---|---|---|
| Networks | `backend` routes out | `backend`, `egress` and `front` are internal; only the proxy's `edge` network routes out |
| The API | Publishes a port, or sits behind the proxy | Reached through the proxy on `front` only |
| Layout model pack | Downloaded by the `layout` profile's job | Copied from `PRISMRAG_MODEL_BUNDLE` by the same job, with no network at all |
| Models | Any provider | A model server on the backend network: the `ollama` profile with its models copied into its volume, or a server of the site that joins the network |

## Make the bundle

On a machine with internet access, with the release's CLI (or its image):

```bash
prismrag admin models install c-balanced --dir ./model-bundle
# or: docker run --rm -v "$PWD/model-bundle:/bundle" prismrag/cli:<version> admin models install c-balanced --dir /bundle
```

Every file is checked against the SHA-256 in the pack's manifest. Carry `model-bundle/c-balanced` to the site, together with the images (`docker image save`) and the repository's `deploy/compose`.

## Run it

```bash
prismrag admin compose init deploy/compose
# in deploy/compose/standard/.env: PRISMRAG_MODEL_BUNDLE=/srv/prismrag/model-bundle/c-balanced, COMPOSE_PROFILES=layout,
# PRISMRAG_PUBLIC_URL=https://<domain>, PRISMRAG_ALLOW_PLAIN_HTTP=false
docker compose -f deploy/compose/standard/compose.yaml -f deploy/compose/standard/compose.proxy.yaml \
  -f deploy/compose/standard/compose.airgap.yaml up -d --wait
```

The proxy's certificate comes from its own internal authority (`PRISMRAG_TLS=internal`) unless the site gives it one. Then add the local model server as a provider in the UI.

## How it is tested

`AirGappedDeploymentTests` starts the profile with the overlay, checks that no container but the proxy is on a network with a route out and that a container on the backend network cannot reach the internet, checks that the pack was copied from the bundle and is complete, and ingests a document and asks a question against a model endpoint on the backend network.

## Related

- [Standard profile](standard.md), [TLS and reverse proxy](tls-and-reverse-proxy.md)
- [Parsing and chunking](../guide/parsing-and-chunking.md) — what the layout model pack does
- [Docker Compose specification, section 4](../../../implementation/13-docker-compose.md)
