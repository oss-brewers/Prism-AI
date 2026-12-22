# TLS and reverse proxy

**Level:** Intermediate → Advanced · **Status:** Available now — the Compose proxy overlay (WP-8.11, release R4) and the Kubernetes Ingress (WP-9.7, R3)

## In short

Prism-RAG serves plain HTTP on port 8080 and expects TLS in front of it. Outside its own machine, sign-in over plain HTTP is refused (`PrismRag:Security:AllowPlainHttp` is false). The proxy in front must pass streamed answers on as they come, accept uploads up to 1 GiB, and set the `X-Forwarded-*` headers, which the API trusts only from the networks it is told. The API's cookies carry the `__Host-` prefix, so the proxy must pass them on as they are: it must not add a `Domain` or change their path, or browsers drop them.

## On Docker Compose

`deploy/compose/standard/compose.proxy.yaml` adds Caddy in front of the API:

| Setting | Default | Meaning |
|---|---|---|
| `PRISMRAG_DOMAIN` | `localhost` | The name the proxy serves |
| `PRISMRAG_TLS` | `internal` | `internal` for a certificate of Caddy's own authority, or an e-mail address for an ACME account (a public certificate) |
| `PRISMRAG_HTTPS_PORT`, `PRISMRAG_PROXY_HTTP_PORT` | `443`, `80` | The ports published |
| `PRISMRAG_EDGE_SUBNET` | `172.31.250.0/24` | The proxy's network, whose forwarded headers the API trusts |

The API publishes no port behind it. Set `PRISMRAG_PUBLIC_URL=https://<domain>` and `PRISMRAG_ALLOW_PLAIN_HTTP=false`. Its configuration is `deploy/compose/standard/Caddyfile`.

## On Kubernetes

The base's Ingress `prismrag-api` takes its certificate from the secret `prismrag-tls` (made by cert-manager or by hand). The `scale` overlay adds ingress-nginx's annotations:

| Annotation | Why |
|---|---|
| `nginx.ingress.kubernetes.io/proxy-body-size: 1g` | Uploads up to 1 GiB |
| `nginx.ingress.kubernetes.io/proxy-buffering: 'off'` | Streamed answers (`text/event-stream`) are not held back |
| `nginx.ingress.kubernetes.io/proxy-read-timeout: '3600'` | Long streams and runs are not cut |

Set `PrismRag__ForwardedHeaders__KnownNetworks__0` in the overlay's `settings.yaml` to the ingress controller's pod network.

## Another proxy

Any proxy works that does the same: TLS, no response buffering for `text/event-stream`, a 1 GiB body limit, `X-Forwarded-For`, `-Proto` and `-Host`, and its address or network in `PrismRag:ForwardedHeaders:KnownProxies` or `KnownNetworks`.

## Related

- [Security hardening](../operate/security-hardening.md)
- [Standard profile](standard.md), [Kubernetes](kubernetes.md)
- [Docker Compose specification, section 4.3](../../../implementation/13-docker-compose.md)
