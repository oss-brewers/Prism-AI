# Data sources and channels

**Level:** Intermediate → Advanced · **Status:** The connector framework is available through the API (WP-8.1): data sources, OAuth sign-in, links, and syncs, rebuilds and resumes asked for by hand. No connector ships with it yet (WP-8.3 and WP-8.4); schedules, prune and the sync logs arrive with WP-8.2, the screens and the CLI with WP-8.5 (release R4); chat channels with WP-8.6 and WP-8.7 (R4); permission metadata for document-level access with WP-10.2 (R5).

## In short

Two features connect Prism-RAG to the systems your organisation already uses. **Data sources** keep datasets up to date by copying documents in from places like SharePoint, Google Drive, Confluence, a website or an S3 bucket, and then checking for changes on a schedule. **Chat channels** put a published assistant or agent into Microsoft Teams, Slack, Discord, Telegram or WhatsApp, so people can ask it questions where they already talk.

## Key ideas

| Idea | What it means |
|---|---|
| **Connector** | A plugin that knows how to read one kind of external system. |
| **Data source** | One configured connection to an external system: its settings and credentials. |
| **Link** | A binding of a data source (or part of it) to a dataset, with a schedule. One data source can feed several datasets. |
| **Synchronisation (sync)** | A run that brings new and changed items into the dataset. |
| **Incremental sync** | A sync that fetches only what changed since the last one, using the source's change cursor or modification times. |
| **Prune** | A periodic reconciliation that removes documents whose source item no longer exists or is out of scope. |
| **Fingerprint** | What tells an item has changed: an ETag, a version, a modified time and size, or a content hash. |
| **Channel** | The binding of a published assistant or agent to a messaging platform. |

## Data sources

*Available through the API — WP-8.1; the rest with WP-8.2 to WP-8.5 (release R4).* Managing data sources needs the Owner or Admin role ("Manage … connectors, channels"); every member can read the catalogue of connectors.

### Connecting a source

1. Open **Data sources**: the catalogue lists the installed connector plugins, each with its configuration, authentication methods and capabilities (incremental sync, deletion detection, permission metadata) (FR-CON-001).
2. Create a data source with the form drawn from the connector's schema. A key, a user name and password, or a service account's key is given with it (`credential`: `method` `api_key`, `basic` or `service_account`). For systems that need it, sign in through an **OAuth** authorisation-code flow: put the client id the system registered Prism-RAG under in the setting `clientId`, then `POST /data-sources/{id}/oauth/start` gives the consent page's address; after consent the browser comes back to the path given as `returnUrl` (a path of the web client only). Tokens are renewed automatically within five minutes of their expiry, and once when the source refuses one; a source that revoked the grant is marked **needs authorisation** until someone signs in again (FR-CON-002).
3. **Test** it, saved or before saving: you get success or a specific failure (settings that do not fit the connector, a credential refused, a source that cannot be reached), within a 7-second timeout.
4. Pause, resume, update or delete it at any time. Credentials are kept encrypted in the secret store and never shown; the data source shows only that it has one, how it signs in and, for OAuth, the account and when the token expires.

### Linking to a dataset

5. **Link** the data source to one or more datasets, from the data source or from the dataset's settings, with a schedule: an interval or a cron expression, **every 30 minutes** by default. The first sync is a full load of everything in scope (FR-CON-003, FR-DS-015).

### How synchronisation behaves

- **Incremental**: later syncs compare fingerprints and skip unchanged items without downloading them; a sync with no changes ingests nothing (FR-CON-004).
- **Checkpointed**: progress is saved after every batch, so an interrupted sync resumes after the last committed batch without duplicating documents (FR-CON-006).
- **Retries**: failures retry with backoff; a failed sync can be **resumed** by hand (`POST …/links/{id}:resume`); a throttled source ends the run as *throttled* and it goes on at the time the source asked for, without using up a retry.
- **Rebuild** discards the sync state and reloads everything, matching documents by their external id so nothing is duplicated.
- **Prune** (FR-CON-005): a separate run lists everything in the source and removes the documents whose item is gone or out of scope. An incomplete listing deletes nothing. If more than **30 %** of a link's items would be removed, the prune pauses for your confirmation, unless the link allows large unattended deletions.
- **Concurrency** (FR-CON-008): at most 5 syncs per worker in the deployments (`PrismRag:Jobs:Queues:connectors:Concurrency`), and one active sync per link — two triggers for one link give one run.
- **Logs** (FR-CON-007): per data source and per link: start, end, status, counts (added, updated, removed, skipped, failed) and errors.

Synchronised documents go through the dataset's normal [ingestion](datasets-and-documents.md#the-document-lifecycle) and carry **source metadata** — URL, path, author, modified time and source-specific fields — usable in [metadata filters](retrieval-and-search.md#metadata-filters) and shown in citations as a link back to the source (FR-CON-009).

Journey J5 shows the whole cycle: add a SharePoint source with OAuth and test it; link a site library to a dataset on a 30-minute schedule; the first sync loads everything, later ones only changes, and a deleted page disappears from answers after the next prune; a sync fails on an expired token, the log shows why, re-authorise and resume; citations link back to SharePoint.

### Connectors

| Tier | Connectors | Arrives with |
|---|---|---|
| **Tier 1** — storage and web | S3-compatible storage, Azure Blob Storage, Google Cloud Storage, WebDAV, web sitemap (respecting robots rules), RSS, generic REST API (declarative mapping of list endpoint, paging, id, updated-at and content) | WP-8.3 (R4) |
| **Tier 1** — productivity | SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub | WP-8.4 (R4) |
| **Tier 2** | Gmail, Outlook, IMAP, Slack, Microsoft Teams, Jira, GitLab, Dropbox, Box, PostgreSQL, MySQL, BigQuery | WP-8.4 as capacity allows (P3) |
| **Tier 3** | Bitbucket, Azure DevOps, Discord, Asana, Zendesk, Salesforce, Airtable, Zotero, Moodle, Seafile, other object stores | P3; no work package yet |

Each connector must pass the connector conformance kit (`TCK-CONNECTOR`) against a fake or recorded source. To write one, see [Writing a plugin](../extending/writing-a-plugin.md).

**Permission metadata** from sources that provide it (FR-CON-011) is stored for future document-level access control (WP-10.2, R5).

## Chat channels

*Designed — WP-8.6, WP-8.7 (release R4).*

### Setting up a channel

1. Publish the assistant or agent first (see [Chat assistants](chat-assistants.md#publishing-and-embedding) and [Agents and workflows](agents-and-workflows.md#publishing-and-triggers)).
2. Create a **channel** (Owner or Admin): choose the platform adapter, the target assistant or agent, and the platform's settings and secrets (encrypted) (FR-CH-001).
3. Enable it. The channel page shows its **runtime status**: connected, last event, last error (FR-CH-005). A revoked platform token shows as an error.

### How a channel behaves

| Behaviour | Design |
|---|---|
| Sessions (FR-CH-003) | Each platform conversation — user, group or thread — maps to its own session, so two users in one group do not share history unless configured |
| Groups (FR-CH-007) | Respond only when mentioned (the default), or to every message |
| Attachments (FR-CH-004) | Inbound attachments are passed to the run as files |
| Replies (FR-CH-004) | Formatted for the platform; long answers are split into ordered parts |
| Delivery (FR-CH-005) | Failures retry with backoff; outbound messages respect each platform's rate limits |
| Security (FR-CH-006) | Inbound webhooks at `/api/v1/hooks/channels/{channelId}` verify the platform's signature; an unsigned request is rejected |

### Adapters

| Adapter | Transport | Release |
|---|---|---|
| Microsoft Teams | Webhook (bot messaging endpoint); threads map to sessions | R4 |
| Slack | Webhook (events) or socket connection; signing-secret verification | R4 |
| Discord | Long-lived gateway connection; mention detection | R4 |
| Telegram | Webhook or long polling; secret-token header | R4 (P3) |
| WhatsApp (Business Cloud API) | Webhook; signature verification; 24-hour session window rules | R4 (P3) |
| Feishu/Lark, DingTalk, WeCom, LINE, QQ Bot | Optional, same shape | P3 |

Each adapter passes the channel conformance kit (`TCK-CHANNEL`) with a simulated platform.

## Reference

### Routes

The routes of WP-8.1 are available; the others are designed.

| Route | Purpose | Work package |
|---|---|---|
| `GET /connectors` | The catalogue: each connector's id, name, ways to sign in, capabilities and settings schema | WP-8.1 |
| `/data-sources` (CRUD), `POST /data-sources:test` (unsaved), `POST /data-sources/{id}:test`, `:pause`, `:resume` | Data sources | WP-8.1 |
| `/data-sources/{id}/oauth/start`, `/oauth/callback/{connector}` | OAuth flow | WP-8.1 |
| `/data-sources/{id}/links` (CRUD); `POST …/links/{id}:sync`, `:resume`, `:rebuild` (202); `GET …/links/{id}/runs` | Links, sync control and the runs of a link with their counters | WP-8.1 |
| `/datasets/{id}/data-sources` | Links from the dataset side | WP-8.2 |
| `/channels` (CRUD), `…:enable`, `…:disable`, `/channels/{id}/runtime` | Channels | WP-8.6 |
| `/api/v1/hooks/channels/{channelId}` | Inbound platform webhooks | WP-8.6 |

### Designed CLI (WP-8.5)

`prismrag source list|add|test|remove`, `prismrag source link add|sync|logs`.

### Outbound events

With [outbound webhooks](apis-sdks-and-cli.md#mcp-server-external-retrieval-and-outbound-webhooks) (WP-8.9), `sync.completed` and `sync.failed` notify other systems of sync outcomes.

## Related

- [Datasets and documents](datasets-and-documents.md) · [Chat assistants](chat-assistants.md) · [Agents and workflows](agents-and-workflows.md) · [Writing a plugin](../extending/writing-a-plugin.md) · [Conformance kits](../extending/conformance-kits.md)
- Requirements: [FR-CON](../../../product/02-functional-requirements.md#18-data-sources-fr-con), [FR-CH](../../../product/02-functional-requirements.md#19-chat-channels-fr-ch); journey J5 in [user journeys](../../../product/04-user-journeys-and-ux.md#1-journeys)
- Design: [connector synchronisation](../../../design/05-ingestion-and-document-intelligence.md#14-connector-synchronisation)
- Work packages: WP-8.1 to 8.7 in [Phase 8](../../../implementation/09-phase-8-reach.md)
