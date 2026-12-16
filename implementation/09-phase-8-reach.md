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
| | `IDocumentSink` (Knowledge contract) | Create or update a document from a source item, matched by external id; remove the documents of items gone, reading the rows again when ingestion changed them meanwhile, as the API's batch does (D-R1-55) |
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
| `SyncScheduler` (role `scheduler`, lease-guarded) | Each look (every 30 s, `PrismRag:Connectors:Scheduler`) takes the lease `connectors.scheduler`, finds the links of active data sources whose `next_sync_at` or `next_prune_at` is due, schedules their jobs with a deduplication key per link, and moves the times on by the link's schedule, under the link's row version; default every 30 minutes, prune daily |
| `PruneJob`, `PruneJobHandler` | Snapshot enumeration under a new snapshot id; mark seen; remove documents for unseen items; incomplete enumeration deletes nothing, and one that failed on what may pass (a transient or time-out failure of the connector) is retried by the job, as a sync is; more than 30 % removals pauses for confirmation unless allowed (the link and the run `awaiting_confirmation`; `POST …/links/{id}:confirm-prune` goes on, `:prune` asks for one by hand); one running run per link, as for a sync |
| (rebuild) | Delivered with WP-8.1: `DataSources.RequestAsync` with the kind `rebuild` clears the cursor and the items' fingerprints, and the sync fetches every item again into its document |
| `SyncLogQueries` | Runs per data source (`GET /data-sources/{id}/runs`) and per link (`…/links/{id}/runs`) with counters and errors |
| (sync concurrency) | No type: the job worker's concurrency of the `connectors` queue (`PrismRag:Jobs:Queues:connectors:Concurrency`, 5 in the deployments; WP-8.1 serves the queue) |
| Dataset integration | Link management from the dataset side: `GET /datasets/{id}/data-sources` (the dataset's links with their sources' names), `POST` with a `DatasetLinkRequest` |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `SyncSchedulerTests` | Component (fake time) | due links enqueued once · paused link skipped · two schedulers do not double-enqueue · cron with time zone |
| `PruneJobHandlerTests` | Component (fake source) | deleted source item removes its document · incomplete enumeration deletes nothing, and the job's retry of a failure that may pass prunes (D-R1-55) · 30 % threshold pauses and confirmation proceeds · out-of-scope item pruned after scope change |
| `RebuildTests` | Component | no duplicate documents after rebuild · cursor reset |
| `SyncLogTests` | Component | counters match fixture changes (added, updated, removed, skipped, failed) · the log of a source for its owners and admins only |
| `SyncIntegrationTests` | Integration | second sync with no changes ingests nothing (zero fetches, zero ingestion runs) |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** exit criterion 4 holds.

---

### WP-8.3 — Storage and web connectors

**Requirements:** FR-CON-010 (Tier 1: object stores, WebDAV, sitemap, RSS, REST) · **Size:** L · *Parallel track per connector*

**Code** — two plugin projects, `PrismRag.Plugins.Connectors.Storage` and `PrismRag.Plugins.Connectors.Web`, one plugin per connector; every call goes through the guarded client (`ConnectorHttp`), so the SSRF guard and the failure mapping apply to all

| Plugin | Connector | Incremental mechanism | Notes |
|---|---|---|---|
| `connector.s3` | `S3CompatibleConnector` | `ListObjectsV2` with ETag and last-modified; prefix scope; resumes with `start-after` | Signature Version 4 of its own (`S3Signer`); any compatible store by endpoint, path-style |
| `connector.azure-blob` | `AzureBlobConnector` | `List Blobs` with ETag | Account key (Shared Key) or a shared access signature; managed identity is not built |
| `connector.gcs` | `GoogleCloudStorageConnector` | JSON API listing with generation; resumes with `startOffset` | Service account key: a signed assertion (RS256) exchanged for a token, kept until it nearly expires |
| `connector.webdav` | `WebDavConnector` | `PROPFIND` depth traversal (depth 1 per level, to a set depth) with ETag | Basic and bearer token auth |
| `connector.sitemap` | `SitemapConnector` | `lastmod` per URL; content hash when absent | Nested sitemap indexes on the site's own host; robots rules respected (longest match, this agent before `*`); the pages are HTML, whose main content the HTML parser extracts at ingestion |
| `connector.rss` | `RssConnector` | Item GUID and date; content hash when undated | RSS 2.0 and Atom; the item as an HTML document, or the linked article (`fetchArticles`); an item that leaves the feed is gone at the next prune |
| `connector.rest` | `RestApiConnector` | The updated-at field; the item's hash when absent | Declarative mapping: list endpoint, paging (page, offset, cursor, link), items path, id, updated-at, title and content fields or a detail endpoint; key in a header or bearer, or basic |

A connector that lists everything on each sync gives as each batch's checkpoint its last key, in key order, and none with its last batch (WP-8.2).

**Tests** — one test project per plugin project

| Test class | Tier | Cases |
|---|---|---|
| `<Connector>Conformance` | Conformance (in-process fakes of each protocol) | derives `TCK-CONNECTOR`, with `ConnectorFixture.ExternalIdOf` for a source whose ids are addresses |
| `StorageConnectorTests`, `RestApiConnectorTests`, `RssConnectorTests` | Unit | scope filtering · pagination · fingerprint source · error mapping · SSRF guard on configured endpoints · the Signature Version 4 example of the S3 documentation · Shared Key · the service account's assertion verified under its public key |
| `SitemapConnectorTests` | Unit | nested sitemap indexes · robots disallow respected · unchanged `lastmod` skipped · undated pages hashed |

**Coverage:** ≥ 80 % line per plugin · **Verify:** `test-conformance`

---

### WP-8.4 — Productivity and collaboration connectors

**Requirements:** FR-CON-010 (Tier 1: SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub; Tier 2 as capacity allows) · **Size:** XL · *Parallel track per connector*

**Code** — one plugin project, `PrismRag.Plugins.Connectors.Productivity`, one plugin per connector, over the guarded client; `OAuthTokens` (code exchange with the proof key, refresh, token material) and `AppTokenCache` shared by them

| Plugin | Connector | Auth | Incremental mechanism | Content |
|---|---|---|---|---|
| `connector.sharepoint`, `connector.onedrive` | `SharePointConnector`, `OneDriveConnector` (`GraphDriveConnector`) | OAuth on behalf of a user (public client with PKCE, no client secret); an application's client credentials (`service_account`: tenantId, clientId, clientSecret) | Delta query; the next link is a page's checkpoint, the delta link the cursor | Files of a drive or a site's document library (found by site and name), a folder scope; deletions from the delta |
| `connector.google-drive` | `GoogleDriveConnector` | OAuth (an installed-app client, its secret in the settings), service account (optionally acting for a user) | A full listing, then the changes feed from the start token kept | Files, or those directly in a folder; documents, spreadsheets, presentations and drawings exported to Word, Excel, PowerPoint and PDF |
| `connector.confluence` | `ConfluenceConnector` | E-mail and API token (`basic`), personal access token (`api_key`) | CQL search by last-modified, from the latest change seen | Pages and blog posts of a space or all; the storage format as HTML, which the HTML parser reads |
| `connector.notion` | `NotionConnector` | Internal integration token | Search by last-edited, back to the latest edit seen | Pages and database rows (as pages) → Markdown of the title, properties and blocks |
| `connector.github` | `GitHubConnector` | Token, GitHub App installation (a JWT from its private key), none for a public repository | The branch's tree, each file's blob hash its version; issues and pull requests by their time of change | Repository files filtered by extension and folder, issues and pull requests with their comments as Markdown; the spent rate limit as `ThrottledPortException` |
| Tier 2 | — | — | — | Not built; P3, each the same shape when capacity allows |

**Tests** — `PrismRag.Plugins.Connectors.Productivity.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `<Connector>Conformance` (`OneDrive`, `GoogleDrive`, `Confluence`, `Notion`, `GitHub`) | Conformance (in-process fakes of each API) | derives `TCK-CONNECTOR` including token refresh and throttling |
| `GraphDriveMappingTests`, `GoogleDriveMappingTests`, `ConfluenceMappingTests`, `NotionMappingTests`, `GitHubMappingTests` | Unit | source object → `SourceItem` with URL, author, timestamps, path · native format export · Markdown of blocks and issues · deleted-item signals · app credentials and token exchange |
| `ProductivityLiveTests` | Live | read-only smoke against a public repository when `PRISMRAG_LIVE_GITHUB_REPOSITORY` is set |

**Coverage:** ≥ 80 % line per plugin · **Verify:** `test-conformance`

**Done when:** exit criterion 2 holds for Tier 1.

---

### WP-8.5 — Data-source UI and CLI

**Requirements:** FR-CON-001…003, 007 · **Size:** L

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `prismrag-web/src/features/data-sources` | `DataSourceCatalogPage`, `DataSourceDetailPage`; `api/dataSources.ts` | Catalogue; configuration by `SchemaForm`, tested before it is created; OAuth sign-in pop-up flow; test; links with schedule editor; sync now, resume, rebuild, prune; sync logs with counters and errors; prune confirmation prompt |
| `prismrag-web/src/features/datasets` | `DatasetDataSourcesSection` on dataset settings | Link existing data sources (in the datasets feature, as a feature imports no other) |
| `PrismRag.Cli` | `SourceCommands`: `source list|add|test|remove`, `source link add|sync|logs` (`sync --action sync|resume|rebuild|prune|confirm-prune`) | |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `DataSourceDetailPageTests` (`DataSourcePages.test.tsx`), `DatasetDataSourcesSection.test.tsx` | Unit (Vitest) | schema form renders and tests before creating · OAuth state shown (connected, needs authorisation) and the pop-up opened · sync log table · prune confirmation dialog · a dataset's sources linked |
| `SourceCommandsTests` | Component | the commands against the API host with the kit's fake connector |
| `JourneyJ5Tests` | E2E | journey J5 through the API with the real REST connector plugin reading an HTTP server of the test's own: connect and test, link, initial load, a change synced, a deletion pruned, a refused key failing the sync and the sync resumed, a passage citing the source; each step waits for the run it asked for to reach its outcome, past a retry of the job (D-R1-55) |

**Coverage:** web group thresholds · **Verify:** `ci-pr`, `test-e2e`

**Done when:** exit criterion 1 holds.

---

### WP-8.6 — Channel framework and conformance kit

**Requirements:** FR-CH-001, 003…007 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `ChatChannelConformanceTests<TFixture>` (`TCK-CHANNEL`), `ChannelFixture`, `FakePlatform`, `FakeChatChannel`, `RecordingInbox` | Signature verification; inbound mapping; a message up to the limit sent whole, in order; rate limit as `ThrottledPortException`; a long-lived connection delivering until closed |
| `PrismRag.Abstractions` | `IChannelConnection` | The optional connection a long-lived channel returns, whose `Completion` tells the runtime it dropped |
| `PrismRag.Channels` (Domain) | `Channel` (aggregate), `ChannelConversation` | Plugin id, target (assistant or agent), config, secret, enabled; platform conversation key → session mapping; group behaviour (mention-only default) |
| (Application) | `ChannelInbox : IChannelInbox`, `ChannelMessageJob` and its handler (queue `channels`) | Inbound message queued (once per platform message), so a webhook is answered at once → resolve the conversation's session → `IAssistantCompletionService` or `IAgentCompletions` as the user who made the channel → the answer to the dispatcher. A conversation's messages are answered one at a time, under a lease; one that finds it busy goes back to the queue for a second, for an hour at most |
| | `ChannelDispatcher` | Outbound formatting per descriptor limits; splitting long messages in order; per-platform rate limiting; retry with backoff |
| | `ChannelRuntimeService` (role `channels`) | Reconciles enabled channels with running connections (long-lived transports); reconnect with backoff; runtime status |
| | `ChannelService`, `ChannelCatalog` | Create, update (the plugin kept), enable (the plugin validates first), disable, delete; settings against the plugin's schema; the secret in the secret store |
| | Webhook route | `GET`, `POST /api/v1/hooks/channels/{channelId}` (anonymous; 1 MB at most); delegates verification and parsing to the plugin |
| Endpoints | `/channels` CRUD, `:enable`, `:disable`, `/channels/{id}/runtime`, `GET /channel-plugins` |
| UI | `ChannelListPage`, `ChannelDetailPage` (schema form, target selector, status) |

**Tests** — `PrismRag.Channels.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ChannelInboxTests` | Component (fake platform, scripted model) | message → reply · each platform conversation has its own session · unmentioned group message ignored by default · mention-all mode replies |
| `ChannelMessageTests`, `ChannelEdgeTests` | Component | messages of one conversation arriving at once all answered, in one session · a message whose conversation is busy put off · a delivery repeated answered once · webhook body limit · secret deleted with its channel |
| `ChannelRuntimeTests`, `ChannelDeliveryTests` | Component, Unit (fake time) | waits between connection attempts and between send attempts · a connection that is well kept · leases given back · where a long answer is cut |
| `ChannelContractTests`, `ChannelModelTests` | Component, Unit | routes as in the API description · changes audited · the model as its last migration |
| `ChannelDispatcherTests` | Unit | long answer split at platform limit in order · formatting downgraded per descriptor · rate limit respected · retry on transient error |
| `ChannelRuntimeServiceTests` | Component (fake time) | enabling starts a connection · disabling stops it · dropped connection reconnects with backoff · status reflects last error · two hosts do not both connect (lease) |
| `ChannelWebhookEndpointTests` | Component | unsigned request rejected · valid request accepted quickly and processed asynchronously |
| `ChannelKitSelfTests`, `LiveChannelKitSelfTests` | Conformance | kit passes against the in-memory fake channel, webhook and long-lived |
| `ChannelEndpointsTests`, `ChannelDomainTests` | Component, Unit | the routes, secrets masked, owners and admins only, isolation; the channel's rules |
| `ChannelPages.test.tsx` | Unit (Vitest) | channels listed with their state, one made from its platform's form, the webhook address and last error shown, turned off |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`, `test-conformance`

---

### WP-8.7 — Channel adapters

**Requirements:** FR-CH-002 · **Size:** XL · *Parallel track per adapter*

**Code** — `PrismRag.Plugins.Channels` (one project, a plugin per channel), over the guarded HTTP client and no platform SDK

| Plugin (channel id) | Transport | Notes |
|---|---|---|
| `channel.teams` (`teams`) | Webhook (bot messaging endpoint) | Bot Framework token checked: RS256 under a key of its OpenID metadata, issuer, audience (the app id), dates, service address; answers posted to the service address of the settings (the global one by default) with the app's client-credential token, kept until it expires; Markdown; a conversation id, which carries the thread, is the conversation |
| `channel.slack` (`slack`) | Webhook (Events API) | `v0` signature of the timestamp and body under the signing secret, at most five minutes old; `url_verification` answered; a channel's top-level message starts a thread (`channel/thread`), a direct message is its channel; Markdown made `mrkdwn` |
| `channel.slack-socket` (`slack-socket`) | Socket Mode | The app-level token opens the connection; each envelope acknowledged; a `disconnect` ends the connection for the runtime to make again |
| `channel.discord` (`discord`) | Gateway | Identify with the guild-message, direct-message and message-content intents; heartbeats; a reconnect or invalid-session request ends the connection; mention detection; 2,000 characters; answers sent with mentions disabled |
| `channel.telegram` (`telegram`) | Webhook | Secret-token header, derived from the bot token and the channel's id; enabling the channel registers the webhook when `webhookBaseUrl` is set; a forum topic is its own conversation; plain text |
| `channel.telegram-polling` (`telegram-polling`) | Long polling | `getUpdates`, after removing any webhook |
| `channel.whatsapp` (`whatsapp`) | Webhook (Business Cloud API) | Subscription check against the verify token; `X-Hub-Signature-256` under the app secret; text and button replies read; an answer outside the 24-hour window is a permanent failure |
| Optional | Feishu/Lark, DingTalk, WeCom, LINE, QQ Bot | Same shape; not built in R4 |

A platform's secrets are fields of its schema with the format `secret`. The Channels module (WP-8.6) takes them out of the settings and keeps them together in the secret store, as one JSON object that a change merges into, so that the settings shown back never hold them.

**Tests** — `tests/PrismRag.Plugins.Channels.Tests`, over a local server that plays the five platforms (their APIs, keys, tokens and gateways)

| Test class | Tier | Cases |
|---|---|---|
| `<Channel>Conformance` (seven) | Conformance | derives `TCK-CHANNEL` |
| `ChannelPlatformTests` | Component | Slack's URL verification, thread replies, refused token, socket acknowledgement and disconnect · Discord's intents, heartbeat, reconnect request, mentions disabled, rate limit from the body · Telegram's webhook registration with its secret, topics, group mentions, wrong token · WhatsApp's subscription check, 24-hour window, media and other numbers ignored · Teams' token kept between answers, a token for another service refused, a wrong secret reported · the guard refusing a private address |
| `<Channel>MappingTests`, `ChannelSupportTests`, `ChannelPluginTests` | Unit | inbound payload variants (direct, group, thread or topic, mention, edit, bot, caption, button) · outbound formatting · signature algorithms against an independent computation · token checks (audience, key, dates, algorithm) · secrets read from the JSON object · each plugin's id and channel |
| `ChannelEndpointsTests` (WP-8.6 project) | Component | settings the schema marks secret kept in the secret store, and one left out of a change kept |
| `TelemetryRedactionTests` | Unit | a bot token in a path, and query values, left out of a traced address |

**Coverage:** ≥ 80 % line for the plugin · **Verify:** `test-conformance`

**Done when:** exit criterion 2 holds for first-party channels.

---

### WP-8.8 — MCP server

**Requirements:** FR-API-020; design 04 §9 · **Size:** M

**Code** — `PrismRag.Api/Mcp`, and `IKnowledgeBrowser` in the Knowledge contracts

| Type | Responsibility |
|---|---|
| MCP endpoint at `/mcp` | Streamable HTTP through the official server package, stateless, so that each tool runs in the request that called it; API-key authentication; workspace scope; the key scope `datasets:read` |
| `McpTools`: `list_datasets`, `list_documents`, `retrieve`, `read_chunks`, `search_metadata` | Thin wrappers over module contracts (`IKnowledgeBrowser`, `IRetrievalService`, `IChunkReader`, `IChunkStore`, `IDatasetCatalog`) with the input schemas of product document 05 §6; a dataset or document the caller may not read is answered as one that does not exist |
| `IKnowledgeBrowser` (Knowledge) | The datasets and documents the caller may read, a page at a time, and the dataset of a document |
| `McpServerSettings` | `PrismRag:Mcp:Enabled` (on by default); the API's own rate limits apply |

**Tests** — `PrismRag.Api.Tests/Mcp`

| Test class | Tier | Cases |
|---|---|---|
| `McpServerTests` | Component (official MCP client) | initialise and list tools · datasets and documents listed with their status, a status or id that is not valid an error · `retrieve` returns ranked chunks with references · `read_chunks` in reading order with neighbours, by id and by range · conditions that are not valid an error · unauthenticated rejected · key without scope rejected |
| `McpIsolationTests` | Security | tools never return another workspace's data; foreign ids behave as not found |
| `McpSchemaTests` | Unit | tool input schemas match the published contract (snapshot `Mcp/tools.snapshot.json`) |

**Coverage:** default thresholds · **Verify:** `test-component`, `test-security`

**Done when:** exit criterion 3 holds.

---

### WP-8.9 — External retrieval API and outbound webhooks

**Requirements:** FR-API-012, 040 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Api/ExternalRetrieval` | `POST /api/v1/external/retrieval`, `GET …/health` | Request (knowledge id, query, top-k, score threshold, metadata conditions) → scored records in the contract used by third-party LLM application platforms; API key with `datasets:read`; errors as `{ error_code, error_msg }`; maps to `IRetrievalService` |
| `PrismRag.Platform` | `WebhookSubscription` → `WebhookDelivery` | Event types, target URL (`https`, not on a private network; the guarded client at delivery), secret in the secret store shown once; signed deliveries (HMAC-SHA256 with timestamp); exponential backoff for 24 hours; delivery log; redeliver |
| | `WebhookPublisher`, the event consumers, `WebhookDeliveryJobHandler` (queue `webhooks`) | Consume integration events (`DocumentIngested`, `DocumentIngestionFailed`, `DatasetDeleted`, `SyncCompleted`, `RunCompleted`, `RunSuspended`, `MessageFeedbackGiven`) and enqueue deliveries; post them |
| Connectors, Conversations, AI runtime | `SyncCompleted`, `MessageFeedbackGiven`, `RunSuspended` | The integration events the webhooks need that did not exist |
| Endpoints | `/webhook-subscriptions` CRUD, `…/deliveries`, `…/deliveries/{id}:redeliver` |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ExternalRetrievalTests` (`PrismRag.Api.Tests`) | Component | contract request and response shapes · score threshold and top-k honoured · metadata conditions read or refused · errors in the expected shape |
| `WebhookSubscriptionTests` (`PrismRag.Platform.Tests`) | Component (a local receiver, fake time) | delivery signed and verifiable · 5xx retried with backoff · gives up after 24 h and marks failed · another answer fails at once · redeliver · private target URL rejected · secret shown once |
| `WebhookEventCoverageTests` | Component | each listed event type produces a delivery with the documented payload |
| `SyncRunEventTests`, the feedback and suspension cases of `ConversationTests` and `RunUnitTests` | Unit | the new integration events |

**Coverage:** core thresholds for Platform types

---

### WP-8.10 — Additional nodes and scheduled trigger

**Requirements:** FR-AGT-022, 024, 025, 028, 052, 055 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Plugins.Tools.Sql` | `SqlToolProvider` (`execute_sql`), `SqlExecutor`, `SqlCredential`, `DatabaseCredentialTester` | A tool credential of kind `database` naming the driver (`postgresql` through Npgsql, `mysql` through MySqlConnector) and its connection string; one query, refused before it runs when it writes; a read-only transaction, rolled back; statement timeout; row cap; result as rows and a Markdown table; the connection test. As a canvas step it is the Tool node (WP-6.8) with this tool. SQL Server is not shipped: its driver's native network library is under Microsoft's proprietary licence terms |
| `PrismRag.Abstractions.Agents`, `PrismRag.Agents` | `IToolCredentialTester`, `ToolCredentials.TestAsync` | `POST /tool-credentials/{id}:test` runs the tester a plugin registers for the credential's kind; the answer never holds the value |
| `PrismRag.Plugins.Nodes` | `data-operations`, `list-operations` | Select, remove, rename, append, filter keys; filter, sort, take first or last N, deduplicate |
| | `document-generator` | PDF, DOCX, XLSX, HTML, Markdown and TXT writers from Markdown content written with variables, and rows; the file is the run's attachment |
| | `multi-agent` (FR-AGT-055) | Sequential, concurrent and hand-off arrangements of published agents, each a child run of this one through `ISubAgentInvoker` (WP-6.6); a model chooses the agent of a hand-off. The supervisor arrangement is the Agent node calling agents as tools (WP-6.6) |
| `PrismRag.Agents` | `AgentSchedule`, `AgentSchedules`, `ScheduleRunner` (role `scheduler`) | `/agents/{agentId}/schedules`; five-field cron (Cronos) read in a time zone; starts detached runs of the published version within 60 s; missed-run policy (skip or run once); table `agent_schedules` under workspace row-level security |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ExecuteSqlNodeTests` | Integration (PostgreSQL and MySQL containers) | select returns rows · write statement refused, and one a function hides stopped by the read-only transaction · timeout enforced · row cap · credentials never in outputs · connection test |
| `SqlQueryCheckTests` | Unit | the statements that may run and those refused · the credential's form · the Markdown table |
| `DataOperationsNodeTests`, `ListOperationsNodeTests` | Unit | each operation with edge cases |
| `DocumentGeneratorNodeTests`, `DocumentGeneratorRunTests` | Unit | each format produces a valid file (opened by its parser) · template variables rendered · attachment emitted |
| `MultiAgentPresetTests` | Component (scripted agents and model) | sequential passes each agent's output to the next · concurrent runs all and merges results · hand-off transfers control and history · a failed or missing agent fails the node. The supervisor delegating to workers is `SubAgentBinderTests` and the `multi-agent-supervisor` template's regression case (WP-6.6) |
| `ScheduleTimeTests` | Unit | time zone and daylight-saving transitions · an expression or zone that cannot be read |
| `ScheduleRunnerTests` | Component (fake time) | run starts within 60 s of due time, once · disabled schedule skipped · missed-run policy, skip and run once · no look without the scheduler role · the routes |
| `ToolActivatorTests` | Component | a credential tested by the tester of its kind, its value never in the answer |
| `…NodeConformance`, `SqlToolConformance` | Conformance | `TCK-NODE` for each node; `TCK-TOOL` for the SQL tool over a PostgreSQL container |

**Coverage:** core thresholds for nodes; tool plugin ≥ 80 % · **Verify:** `test-unit`, `test-integration`, `test-conformance`

---

### WP-8.11 — R4 release checks and standard-profile completion

**Requirements:** E4-1…E4-5 · **Size:** M

| Item | Content |
|---|---|
| `deploy/compose/standard/` | Completed with the `s3`, `valkey`, `nats`, `sandbox`, `observability` and `ollama` profiles, `objectstore.env.example`, `otel-collector.yaml`, and the TLS proxy overlay `compose.proxy.yaml` with its `Caddyfile` — document 13, section 4 |
| `PrismRag.SandboxExecutor`, `deploy/images/sandbox-executor` | The executor of the `sandbox` profile: `POST /execute` of the remote sandbox protocol, Python and JavaScript in a process and a folder of their own under time and memory limits; its image, built by `./build.ps1 images` |
| `PrismRag.Api`, `PrismRag.Cli` | `PrismRag:ForwardedHeaders` (known networks and proxies) behind the proxy; `admin compose init` makes the `s3_secret_key` secret and every `*.env` from its example |
| Scale tests | Sync of 100,000 source items; channel fan-in of 1,000 concurrent conversations; compile backlog of 10,000 documents |
| Security | Isolation and authorization suites across all new endpoints, MCP tools, webhooks and channels; SSRF set on connectors and webhook targets |
| `build/targets/release-check.ps1` | The R4 exit criteria and the test classes that demonstrate each |
| Documentation | Connector guides, channel guides, MCP server guide, compilation guide, memory guide (WP-8.1 to WP-8.9, WP-7.x); the deployment profiles and configuration guides |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `JourneyJ5Tests`, `JourneyJ6Tests` | E2E | both journeys |
| `ComposeStandardFullSmokeTests` | E2E | the standard profile with every optional Compose profile and the proxy overlay reaches healthy and passes a short ingest-and-ask scenario; the sandbox runs a program for the API and has no route to the backend or the internet; the proxy serves the API over TLS |
| `ExecutorSandboxConformance`, `ExecutorTests`, `ProxyHeadersTests` | Conformance, Component, Unit | `TCK-SANDBOX` against the executor's image on an internal network; the executor in process; the forwarded headers |
| `SsrfConnectorSetTests`, `SsrfWebhookTargetTests` | Security | the SSRF set against the web connectors and webhook targets |
| `R4LoadScenario` | Perf | scale tests above within budget (sync: 20 minutes, an unchanged sync 5; fan-in: 5 minutes; backlog: queued in 2 minutes, claimed in 30 seconds) |

**Verify:** `./build.ps1 ci-pr`, `./build.ps1 ci-nightly`, `./build.ps1 release-check`

**Done when:** all R4 exit criteria in the product roadmap hold on the release commit.
