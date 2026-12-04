# Phase 8 — Reach

**Goal.** Knowledge stays current through connectors and synchronisation, assistants and agents are reachable on messaging platforms, and external tools reach the platform through an MCP server, an external retrieval API and outbound webhooks.

**Milestone.** M8 (with Phase 7) — **R4**. **Effort.** ≈ 30 engineer-weeks, plus connector and channel plugins on the parallel track.

**Entry criteria.** Phase 6 complete (Phase 5 for connector ingestion of all formats).

**Exit criteria.**

1. Journey J5 passes end to end: connect, link, initial load, incremental sync, prune, failure and resume, citation link back to the source.
2. `TCK-CONNECTOR` passes for every Tier-1 connector; `TCK-CHANNEL` for every first-party channel.
3. An MCP client lists and calls the platform's tools with an API key, restricted to the caller's permissions.
4. A second sync with no source changes ingests nothing; deleting a source item removes its document after the next prune.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 8.1 | Connector framework and conformance kit | XL | 5.x ingestion, 1.4 |
| 8.2 | Sync scheduler, prune and logs | L | 8.1 |
| 8.3 | Storage and web connectors | L | 8.2 |
| 8.4 | Productivity and collaboration connectors | XL | 8.2 |
| 8.5 | Data-source UI and CLI | L | 8.2 |
| 8.6 | Channel framework and conformance kit | L | 6.4 |
| 8.7 | Channel adapters | XL | 8.6 |
| 8.8 | MCP server | M | 5.10 |
| 8.9 | External retrieval API and outbound webhooks | L | 5.10 |
| 8.10 | Additional nodes: Execute SQL, document generator, data and list operations, scheduled trigger | L | 6.5 |
| 8.11 | R4 release checks and standard-profile completion | M | Phases 7 and 8 |

---

### WP-8.1 — Connector framework and conformance kit

**Requirements:** FR-CON-001, 002, 004, 006, 009; design 05 §14 · **Size:** XL

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `ConnectorConformanceTests<TFixture>` (`TCK-CONNECTOR`), `ConnectorFixture`, `FakeSourceProtocol`, `FakeConnector` | Full load; incremental window; resume from every checkpoint; snapshot completeness; deletions; throttling; credential refresh. The fake source and its connector serve the kit's self-test and the module's tests |
| `PrismRag.Connectors` (Domain) | `DataSource` (aggregate) → `Link` | Connector id, config validated against the plugin schema, secret reference, OAuth state; link scope, schedule (interval or cron), prune schedule, auto-parse, cursor |
| | `SyncRun`, `SourceItem` | Run kinds sync, prune, rebuild with counters and checkpoint; item identity (link, external id), fingerprint, document id, last-seen snapshot |
| (Application) | `ConnectorCatalog` | Descriptors from plugins |
| | `DataSources` (create, update, test saved and unsaved, pause and resume, delete; links; sync, resume and rebuild asked for; runs), `DataSourceCredentials` | Validation against the connector's schema; a test within 7 s, its failure named (settings, credential refused, source unreachable, timeout); credentials kept with `ISecretStore`, the data source holding the reference |
| | `OAuthFlowService` | Authorisation-code flow with PKCE and state; callback endpoint; token storage through `ISecretStore`; refresh before expiry and on 401 with atomic token replacement |
| | `SyncJobHandler` | Design 05 §14.1: open the run (one running per link, by a unique index; a redelivered job takes over the run it left), per batch compare fingerprints → fetch → `IDocumentSink` stores the blob and creates or updates the document with source metadata, parsing it when the link auto-parses → save the item after its document → save the checkpoint after the batch |
| | `FingerprintComparer` | New, changed, unchanged decisions |
| `PrismRag.Infrastructure` (Http) | `ConnectorHttp` | A guarded client per connector (`IGuardedHttpClientFactory`), and the source's answers as the port's failures: 429 or 503 with `Retry-After` as `ThrottledPortException`, 401 and 403 as `AuthenticationPortException`, 408 and 5xx as transient; in the infrastructure, where connector plugins reach it |
| | `IDocumentSink` (Knowledge contract) | Create or update a document from a source item, matched by external id |
| Endpoints | `/data-sources` CRUD, `:test`, `/data-sources/{id}/oauth/start`, `/oauth/callback/{connector}`, `/data-sources/{id}/links` CRUD, `POST …/links/{id}:sync`, `:resume`, `:rebuild` |

**Tests** — `PrismRag.Connectors.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DataSourceTests`, `LinkTests` | Unit | config validated against schema · schedule parsing (interval, cron with time zone) · one active sync per link invariant |
| `FingerprintComparerTests` | Unit | new, changed, unchanged · missing fingerprint treated as changed |
| `SyncJobHandlerTests` | Component (fake source) | initial load creates documents · unchanged items skipped without fetch · changed item updates the same document · batch commit atomic (kill between batches → resume without duplicates) · throttling pauses without consuming a retry · auto-parse starts ingestion · source metadata on documents |
| `OAuthFlowServiceTests` | Component (fake authorisation server) | state and PKCE verified · tokens stored encrypted · refresh on expiry and on 401 · concurrent refresh performs one exchange · revoked grant marks the data source as needing authorisation |
| `DataSourceEndpointsTests` | Component | test reports specific failure · secrets masked · only admin/owner manage · isolation |
| `ConnectorKitSelfTests` | Conformance | kit passes against the in-memory fake connector |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-conformance`

---

### WP-8.2 — Sync scheduler, prune and logs

**Requirements:** FR-CON-003, 005…008; FR-DS-015 · **Size:** L

**Code** — module `Connectors`

| Type | Responsibility |
|---|---|
| `SyncScheduler` (role `scheduler`, lease-guarded) | Computes `next_sync_at`; enqueues sync jobs with a dedup key per link; default every 30 minutes |
| `PruneJobHandler` | Snapshot enumeration under a new snapshot id; mark seen; remove documents for unseen items; incomplete enumeration deletes nothing; more than 30 % removals pauses for confirmation unless allowed |
| `RebuildCommand` | Clears cursor and item state; full sync with external-id matching |
| `SyncLogQueries` | Runs per data source and per link with counters and errors |
| `SyncConcurrencyLimiter` | The `connectors` queue's concurrency per worker (`PrismRag:Jobs:Queues:connectors:Concurrency`, 5 in the deployments; WP-8.1 serves the queue) |
| Dataset integration | Link management from the dataset side (`/datasets/{id}/data-sources`) |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `SyncSchedulerTests` | Component (fake time) | due links enqueued once · paused link skipped · two schedulers do not double-enqueue · cron with time zone |
| `PruneJobHandlerTests` | Component (fake source) | deleted source item removes its document · incomplete enumeration deletes nothing · 30 % threshold pauses and confirmation proceeds · out-of-scope item pruned after scope change |
| `RebuildTests` | Component | no duplicate documents after rebuild · cursor reset |
| `SyncLogTests` | Component | counters match fixture changes (added, updated, removed, skipped, failed) |
| `SyncIntegrationTests` | Integration | second sync with no changes ingests nothing (zero fetches, zero ingestion runs) |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** exit criterion 4 holds.

---

### WP-8.3 — Storage and web connectors

**Requirements:** FR-CON-010 (Tier 1: object stores, WebDAV, sitemap, RSS, REST) · **Size:** L · *Parallel track per connector*

**Code** — `PrismRag.Plugins.Connectors.*`

| Plugin | Incremental mechanism | Notes |
|---|---|---|
| `S3Compatible` | Listing with ETag and last-modified; prefix scope | Covers compatible object stores by endpoint |
| `AzureBlob`, `GoogleCloudStorage` | Listing with ETag / generation | Managed-identity and key auth |
| `WebDav` | `PROPFIND` depth traversal with ETag | Basic and token auth |
| `Sitemap` | `lastmod` per URL; content hash when absent | Robots rules respected; main-content extraction through `HtmlParser` |
| `Rss` | Item GUID and published date | Fetches linked article body optionally |
| `RestApi` | Configurable list endpoint, pagination style, id and updated-at fields, content field or detail endpoint | Declarative mapping |

**Tests** — one test project per plugin

| Test class | Tier | Cases |
|---|---|---|
| `<Connector>Conformance` | Conformance (emulator container or recorded HTTP) | derives `TCK-CONNECTOR` |
| `<Connector>Tests` | Unit | scope filtering · pagination · fingerprint source · error mapping · SSRF guard on configured endpoints |
| `SitemapConnectorTests` | Unit | nested sitemap indexes · robots disallow respected · unchanged `lastmod` skipped |

**Coverage:** ≥ 80 % line per plugin · **Verify:** `test-conformance`

---

### WP-8.4 — Productivity and collaboration connectors

**Requirements:** FR-CON-010 (Tier 1: SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub; Tier 2 as capacity allows) · **Size:** XL · *Parallel track per connector*

**Code** — `PrismRag.Plugins.Connectors.*`

| Plugin | Auth | Incremental mechanism | Content |
|---|---|---|---|
| `SharePoint`, `OneDrive` | OAuth (delegated and application) | Delta queries | Files and site pages; permissions metadata |
| `GoogleDrive` | OAuth, service account | Changes feed with page token | Files; native documents exported to Office formats |
| `Confluence` | OAuth, API token | Content query by last-modified | Pages and attachments; storage format → HTML parser |
| `Notion` | OAuth, integration token | Search by last-edited | Pages and databases → Markdown blocks |
| `GitHub` | App installation, token | Commits since cursor; issues and pull requests by updated-at | Repository files (filtered), issues, discussions |
| Tier 2 | — | — | Gmail, Outlook, IMAP, Slack, Teams, Jira, GitLab, Dropbox, Box, PostgreSQL, MySQL, BigQuery — same work-package shape each |

**Tests** — one test project per plugin

| Test class | Tier | Cases |
|---|---|---|
| `<Connector>Conformance` | Conformance (recorded HTTP) | derives `TCK-CONNECTOR` including token refresh and throttling |
| `<Connector>MappingTests` | Unit | source object → `SourceItem` with URL, author, timestamps, path · native format export or conversion · attachment handling · deleted-item signals |
| `<Connector>LiveTests` | Live | read-only smoke against a test tenant when credentials are present |

**Coverage:** ≥ 80 % line per plugin · **Verify:** `test-conformance`

**Done when:** exit criterion 2 holds for Tier 1.

---

### WP-8.5 — Data-source UI and CLI

**Requirements:** FR-CON-001…003, 007 · **Size:** L

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `prismrag-web/src/features/data-sources` | `DataSourceCatalogPage`, `DataSourceDetailPage` | Catalogue; configuration by `SchemaForm`; OAuth sign-in pop-up flow; test; links with schedule editor; sync now, resume, rebuild; sync logs with counters and errors; prune confirmation prompt |
| `prismrag-web/src/features/datasets` | Data-source section on dataset settings | Link existing data sources |
| `PrismRag.Cli` | `source list|add|test|remove`, `source link add|sync|logs` | |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `DataSourceDetailPageTests` | Unit (Vitest) | schema form renders · OAuth state shown (connected, needs authorisation) · sync log table · prune confirmation dialog |
| `JourneyJ5Tests` | E2E + UI | journey J5 with the fake source protocol behind a real connector plugin |

**Coverage:** web group thresholds · **Verify:** `ci-pr`, `test-ui`

**Done when:** exit criterion 1 holds.

---

### WP-8.6 — Channel framework and conformance kit

**Requirements:** FR-CH-001, 003…007 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `ChatChannelConformanceTests<TFixture>` (`TCK-CHANNEL`), `FakePlatform` | Signature verification; inbound mapping; outbound splitting; retry on rate limit; long-lived connect and reconnect |
| `PrismRag.Channels` (Domain) | `Channel` (aggregate), `ChannelConversation` | Plugin id, target (assistant or agent), config, secret, enabled; platform conversation key → session mapping; group behaviour (mention-only default) |
| (Application) | `ChannelInbox : IChannelInbox` | Inbound message → resolve session → start completion or agent run as the channel's service principal → stream result |
| | `ChannelDispatcher` | Outbound formatting per descriptor limits; splitting long messages in order; per-platform rate limiting; retry with backoff |
| | `ChannelRuntimeService` (role `channels`) | Reconciles enabled channels with running connections (long-lived transports); reconnect with backoff; runtime status |
| | `ChannelWebhookEndpoint` | `/api/v1/hooks/channels/{channelId}`; delegates verification and parsing to the plugin |
| Endpoints | `/channels` CRUD, `:enable`, `:disable`, `/channels/{id}/runtime` |
| UI | `ChannelListPage`, `ChannelDetailPage` (schema form, target selector, status) |

**Tests** — `PrismRag.Channels.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ChannelInboxTests` | Component (fake platform, scripted model) | message → reply · attachments passed to the run · each platform conversation has its own session · unmentioned group message ignored by default · mention-all mode replies |
| `ChannelDispatcherTests` | Unit | long answer split at platform limit in order · formatting downgraded per descriptor · rate limit respected · retry on transient error |
| `ChannelRuntimeServiceTests` | Component (fake time) | enabling starts a connection · disabling stops it · dropped connection reconnects with backoff · status reflects last error · two hosts do not both connect (lease) |
| `ChannelWebhookEndpointTests` | Component | unsigned request rejected · valid request accepted quickly and processed asynchronously |
| `ChannelKitSelfTests` | Conformance | kit passes against the in-memory fake channel |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-conformance`

---

### WP-8.7 — Channel adapters

**Requirements:** FR-CH-002 · **Size:** XL · *Parallel track per adapter*

**Code** — `PrismRag.Plugins.Channels.*`

| Plugin | Transport | Notes |
|---|---|---|
| `Teams` | Webhook (bot messaging endpoint) | Token validation; adaptive text formatting; threads map to sessions |
| `Slack` | Webhook (events) or socket connection | Signing-secret verification; thread timestamps as conversation keys |
| `Discord` | Long-lived gateway connection | Mention detection; message length limits |
| `Telegram` | Webhook or long polling | Secret-token header verification |
| `WhatsApp` | Webhook (business cloud API) | Signature verification; 24-hour session window rules |
| Optional | Feishu/Lark, DingTalk, WeCom, LINE, QQ Bot | Same shape |

**Tests** — one test project per plugin

| Test class | Tier | Cases |
|---|---|---|
| `<Channel>Conformance` | Conformance (recorded or simulated platform) | derives `TCK-CHANNEL` |
| `<Channel>MappingTests` | Unit | inbound payload variants (direct, group, thread, attachment, edit) · outbound formatting and limits · signature algorithm vectors |

**Coverage:** ≥ 80 % line per plugin · **Verify:** `test-conformance`

**Done when:** exit criterion 2 holds for first-party channels.

---

### WP-8.8 — MCP server

**Requirements:** FR-API-020; design 04 §9 · **Size:** M

**Code** — `PrismRag.Api/Mcp`

| Type | Responsibility |
|---|---|
| MCP endpoint at `/mcp` | Streamable HTTP transport through the official server package; API-key authentication; workspace scope |
| `ListDatasetsTool`, `ListDocumentsTool`, `RetrieveTool`, `ReadChunksTool`, `SearchMetadataTool` | Thin wrappers over module contracts with input schemas of product document 05 §6; permission checks through the same policies as REST |
| `McpServerOptions` | Enable switch, allowed scopes, rate limits |

**Tests** — `PrismRag.Api.Tests/Mcp`

| Test class | Tier | Cases |
|---|---|---|
| `McpServerTests` | Component (official MCP client) | initialise and list tools · `retrieve` returns ranked chunks with references · `read_chunks` in reading order with neighbours · unauthenticated rejected · key without scope rejected |
| `McpIsolationTests` | Security | tools never return another workspace's data; foreign ids behave as not found |
| `McpSchemaTests` | Unit | tool input schemas match the published contract (snapshot) |

**Coverage:** default thresholds · **Verify:** `test-component`, `test-security`

**Done when:** exit criterion 3 holds.

---

### WP-8.9 — External retrieval API and outbound webhooks

**Requirements:** FR-API-012, 040 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Api/ExternalRetrieval` | `POST /api/v1/external/retrieval`, health probe | Request (knowledge id, query, top-k, score threshold, metadata conditions) → scored records in the contract used by third-party LLM application platforms; API-key auth; maps to `IRetrievalService` |
| `PrismRag.Platform` | `WebhookSubscription` (aggregate) → `Delivery` | Event types, target URL (SSRF-guarded), secret; signed deliveries (HMAC-SHA256 with timestamp); exponential backoff for 24 hours; delivery log; redeliver |
| | `WebhookDispatchJobHandler` | Consumes integration events (`DocumentIngested`, `DocumentIngestionFailed`, `SyncCompleted`, `RunCompleted`, `RunFailed`, `RunSuspended`, `MessageFeedbackGiven`, …) and enqueues deliveries |
| Endpoints | `/webhook-subscriptions` CRUD, `…/deliveries`, `…/deliveries/{id}:redeliver` |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ExternalRetrievalTests` | Component | contract request and response shapes (snapshot) · score threshold and top-k honoured · metadata conditions applied · auth errors in the expected shape |
| `WebhookSubscriptionTests` | Component (WireMock, fake time) | delivery signed and verifiable · 5xx retried with backoff · gives up after 24 h and marks failed · redeliver · private target URL rejected · secret masked |
| `WebhookEventCoverageTests` | Component | each listed event type produces a delivery with the documented payload |

**Coverage:** core thresholds for Platform types · **Verify:** `test-component`

---

### WP-8.10 — Additional nodes and scheduled trigger

**Requirements:** FR-AGT-022, 024, 025, 028, 052 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Plugins.Tools.Sql` | `ExecuteSqlNodeFactory`, `SqlToolProvider` | Named database credentials (PostgreSQL, MySQL, SQL Server drivers); read-only transaction; statement timeout; row cap; connection test endpoint; result as rows and Markdown table |
| `PrismRag.Plugins.Nodes` | `data-operations`, `list-operations` | Select, filter, rename, append, remove keys; filter, sort, take, deduplicate |
| | `document-generator` | PDF, DOCX, XLSX, HTML, Markdown, TXT writers from content and a template; attachment output |
| | `multi-agent` presets (FR-AGT-055) | Sequential, concurrent and hand-off arrangements of agent definitions built with the framework's `AgentWorkflowBuilder` and bound as sub-workflows; `parallel` container completion |
| `PrismRag.Agents` | `AgentSchedule` + `ScheduleRunner` (role `scheduler`) | Cron with time zone; starts detached runs within 60 s; missed-run policy (skip or run once) |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ExecuteSqlNodeTests` | Integration (database containers) | select returns rows · write statement rejected by read-only transaction · timeout enforced · row cap · credentials never in outputs · connection test |
| `DataOperationsNodeTests`, `ListOperationsNodeTests` | Unit | each operation with edge cases |
| `DocumentGeneratorNodeTests` | Unit | each format produces a valid file (opened by its parser) · template variables rendered · attachment emitted |
| `MultiAgentPresetTests` | Component (scripted models) | sequential passes each agent's output to the next · concurrent runs all and merges results · supervisor delegating to two workers produces a combined answer · hand-off transfers control and history |
| `ScheduleRunnerTests` | Component (fake time) | run starts within 60 s of due time · time zone and daylight-saving transitions · disabled schedule skipped · missed-run policy |
| `…NodeConformance` | Conformance | `TCK-NODE` for each |

**Coverage:** core thresholds for nodes; tool plugin ≥ 80 % · **Verify:** `test-unit`, `test-integration`, `test-conformance`

---

### WP-8.11 — R4 release checks and standard-profile completion

**Requirements:** E4-1…E4-5 · **Size:** M

| Item | Content |
|---|---|
| `deploy/compose/standard/` | Completed with broker, cache, sandbox and observability profiles — document 13, section 4 |
| Scale tests | Sync of 100,000 source items; channel fan-in of 1,000 concurrent conversations; compile backlog of 10,000 documents |
| Security | Isolation and authorization suites across all new endpoints, MCP tools, webhooks and channels; SSRF set on connectors and webhook targets |
| Documentation | Connector guides, channel guides, MCP server guide, compilation guide, memory guide |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `JourneyJ5Tests`, `JourneyJ6Tests` | E2E | both journeys |
| `ComposeStandardFullSmokeTests` | E2E | standard profile with each optional Compose profile enabled reaches healthy and passes a short ingest-and-ask scenario |
| `R4LoadScenario` | Perf | scale tests above within budget |

**Verify:** `./build.ps1 ci-nightly`, `./build.ps1 release-check`

**Done when:** all R4 exit criteria in the product roadmap hold on the release commit.
