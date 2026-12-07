# Data-flow inventory

**Level:** Intermediate → Advanced · **Status:** Available now — every store and every outbound destination of the platform, each one configured by the operator; `EgressInventoryTests` checks that nothing else is contacted

## In short

Prism-RAG keeps customer content in stores the operator controls, and sends it only to endpoints the operator or a
workspace's administrator configured (NFR-PRIV-001). It ships no usage beacon and no update check (NFR-PRIV-006). This
page lists where each kind of data is kept, who reaches it, and every destination the platform may send data to, with
the setting that names it. Use it for a data-protection impact assessment and for the network policy of a deployment.

## Where data is kept

| Data | Store | Protected by | Removed |
|---|---|---|---|
| Accounts, memberships, sessions, API key and embed token hashes | PostgreSQL | Hashes only (SHA-256 for keys, tokens and session keys; PBKDF2 for passwords); row-level security by workspace | Account and workspace deletion jobs (FR-ID-042) |
| Workspace content: datasets, documents' metadata, chunks' overrides, assistants, conversations, agents, runs, memories, compiled artifacts | PostgreSQL | Row-level security by workspace, application query filters | With the resource, its workspace, or the retention job (FR-ADM-008) |
| Original files, previews, stage results, document images, run files, quarantined uploads | The blob store (file system, S3, Azure Blob or GCS) under `ws/{workspace}/` | The workspace prefix; quarantined uploads under `ws/{workspace}/quarantine/`, never served | With the workspace (by prefix); unreferenced blobs after the grace period; quarantined uploads after `PrismRag:Security:ContentScanning:QuarantineRetention` |
| Chunks, vectors and their text | The search store (PostgreSQL or Qdrant) | Mandatory workspace filter on every query | With the document, dataset or workspace |
| Secrets: provider keys, connector and tool credentials, webhook secrets, MCP headers, trace-export headers | PostgreSQL (`secrets`), encrypted | Data Protection with a purpose per workspace; the key ring encrypted under the key-encryption key, which is never in the database | With the resource that refers to them |
| Audit records | PostgreSQL (`audit_events`), append-only, hash-chained | Platform administrators read and export | Never by the application |
| Cache entries (embeddings, enrichment, answers) | PostgreSQL or Redis | Keyed by workspace | By expiry, and with the workspace |
| Messages between hosts | PostgreSQL queue, NATS, RabbitMQ or Azure Service Bus | Carry ids, not content, except job payloads of the same deployment | When processed |
| Logs, metrics and traces | The deployment's OTLP collector | No content by default; secrets masked; the redaction hook for patterns | By the collector's retention |

## Where data goes

Every destination below is off until it is configured. A user-supplied address (a model endpoint, a URL to import, an
HTTP node, a tool, an MCP server, a webhook) goes through the SSRF guard: private, loopback, link-local and metadata
addresses are refused unless the operator allows them by name.

| Destination | What is sent | Configured by | Setting or place |
|---|---|---|---|
| PostgreSQL | Everything the platform keeps | Operator | `ConnectionStrings:prismrag`, `PrismRag:Database:*` |
| Search store (Qdrant) | Chunk text and vectors | Operator | `PrismRag:Plugins:SearchIndex:*` |
| Blob store (S3, Azure Blob, GCS) | Files and derived files | Operator | `PrismRag:Plugins:BlobStore:*` |
| Cache (Redis), broker (NATS, RabbitMQ, Azure Service Bus) | Cache entries, messages | Operator | `PrismRag:Plugins:Cache:*`, `PrismRag:Plugins:EventBus:*`, `PrismRag:Plugins:JobQueue:*` |
| Model providers | Prompts, retrieved passages, documents for vision parsing, audio for transcription; after the redaction hook when it is on | Workspace administrators (provider instances), operator (platform models) | Provider instances; `PrismRag:Redaction:*` |
| Remote parsers (Docling, Document Intelligence) | The documents they parse | Operator | `PrismRag:Plugins:Catalogue:parsing.*` |
| Content scanning daemon | Each upload's content, before it is kept | Operator | `PrismRag:Plugins:Catalogue:scanning.clamd` |
| Code sandbox (container runtime or remote executor) | Code and its inputs | Operator | `PrismRag:Plugins:Sandbox:*` |
| Connector sources (storage, web, productivity services) | Requests for the source's files; OAuth tokens | Workspace administrators | Data sources |
| Web search providers | Search queries | Operator and workspace (tool configuration) | `PrismRag:Plugins:Catalogue:websearch.*` |
| HTTP nodes, tools, MCP servers | What the agent or workflow sends | Workspace editors (definitions), operator (allow-list) | Agent definitions; `PrismRag:Http:Outbound:*` |
| URL import | A request for the URL | The user who imports | `PrismRag:Knowledge:UrlImport:*` |
| Outbound webhooks | Event payloads (ids and states, not document text) | Workspace administrators | Webhook subscriptions |
| Channel platforms | Answers to the channel's users | Workspace administrators | Channels |
| Email (SMTP) | Invitations, password reset and confirmation messages | Operator | `PrismRag:Identity:Smtp:*` |
| External sign-in providers | The OIDC flow | Operator | `PrismRag:Identity:ExternalProviders:*` |
| Telemetry (OTLP) | Traces, metrics, logs without content by default | Operator | `OTEL_EXPORTER_OTLP_ENDPOINT` |
| A workspace's own trace export | That workspace's generative-AI spans | Workspace owners and admins | `telemetry.trace_export` |

Nothing else is contacted: no licence server, no usage beacon, no update check, no font or script from a CDN (the web
client is served by the API host with `connect-src 'self'`).

## How it is checked

- `EgressInventoryTests` (`PrismRag.Security.Tests`) records every name the API host resolves and every connection it
  opens while a journey runs through its public surfaces, and fails on any destination that is not configured.
- `SsrfFixtureTests` checks the guard's refusals; `StolenDatabaseTests` that no usable credential is in a dump.
- The Scale profile's network policies (`deploy/kubernetes/base/networkpolicy.yaml`) restrict ingress only; an operator who wants egress enforced adds an egress policy that admits the destinations above (see [Security hardening](security-hardening.md)).

## Related

- [Security hardening](security-hardening.md) · [Telemetry](telemetry.md) · [Backup and restore](backup-and-restore.md)
- [Threat-model review](../architecture/threat-model-review.md) · [Security policy](../../../SECURITY.md)
