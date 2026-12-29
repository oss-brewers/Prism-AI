# TLS and reverse proxy

**Level:** Intermediate → Advanced · **Status:** Available — the Compose proxy overlay and the Kubernetes Ingress

## In short

Prism-RAG serves plain HTTP on port 8080 and expects TLS in front of it. Outside its own machine, credentials over plain HTTP are refused (`Prism:Rag:Security:AllowPlainHttp` is false). The proxy in front must pass streamed answers and event streams on as they come, accept uploads up to 1 GiB, and set the `X-Forwarded-*` headers, which the API trusts only from the networks it is told. It must pass the `Authorization` header on unchanged.

## On Docker Compose

`deploy/compose/standard/compose.proxy.yaml` adds Caddy in front of the API:

| Setting | Default | Meaning |
|---|---|---|
| `PRISM_RAG_DOMAIN` | `localhost` | The name the proxy serves |
| `PRISM_RAG_TLS` | `internal` | `internal` for a certificate of Caddy's own authority, or an e-mail address for an ACME account (a public certificate) |
| `PRISM_RAG_HTTPS_PORT`, `PRISM_RAG_PROXY_HTTP_PORT` | `443`, `80` | The ports published |
| `PRISM_RAG_EDGE_SUBNET` | `172.31.250.0/24` | The proxy's network, whose forwarded headers the API trusts |

The API publishes no port behind it. Set `PRISM_RAG_PUBLIC_URL=https://<domain>` and `PRISM_RAG_ALLOW_PLAIN_HTTP=false`. Its configuration is `deploy/compose/standard/Caddyfile`.

## On Kubernetes

The base's Ingress `prismrag-api` takes its certificate from the secret `prismrag-tls` (made by cert-manager or by hand). The `scale` overlay adds ingress-nginx's annotations:

| Annotation | Why |
|---|---|
| `nginx.ingress.kubernetes.io/proxy-body-size: 1g` | Uploads up to 1 GiB |
| `nginx.ingress.kubernetes.io/proxy-buffering: 'off'` | Streamed answers (`text/event-stream`) are not held back |
| `nginx.ingress.kubernetes.io/proxy-read-timeout: '3600'` | Long answers, ingestion progress streams and MCP calls are not cut |

Set `Prism__Rag__ForwardedHeaders__KnownNetworks__0` in the overlay's `settings.yaml` to the ingress controller's pod network.

## Another proxy

Any proxy works that does the same: TLS, no response buffering for `text/event-stream`, a 1 GiB body limit, `X-Forwarded-For`, `-Proto` and `-Host`, and its address or network in `Prism:Rag:ForwardedHeaders:KnownProxies` or `KnownNetworks`.

## Related

- [Security hardening](../operate/security-hardening.md)
- [Standard profile](standard.md), [Kubernetes](kubernetes.md)
- Low-level design [L11, section 7 (deployment)](../../../design/low-level-design/L11-hosting-and-operations.md)
