# Data sources and channels

**Level:** Intermediate → Advanced · **Status:** The connector framework is available through the API (WP-8.1 and WP-8.2): data sources, OAuth sign-in, links on schedules, syncs, prunes, rebuilds and resumes, and the sync logs. The storage, web and productivity connectors are available (WP-8.3, WP-8.4), with the **Data sources** pages of the web client and the `prismrag source` commands (WP-8.5); the channel framework and the **Channels** pages (WP-8.6), and the Teams, Slack, Discord, Telegram and WhatsApp channels (WP-8.7); permission metadata for document-level access with WP-10.2 (R5).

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

*Available — WP-8.1 to WP-8.5: through the API, the **Data sources** pages and a dataset's settings, and the CLI.* Managing data sources needs the Owner or Admin role ("Manage … connectors, channels"); every member can read the catalogue of connectors.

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
- **Prune** (FR-CON-005): a separate run, daily by default (the link's `pruneSchedule`) or asked for with `POST …/links/{id}:prune`, lists everything in the source and removes the documents whose item is gone or out of scope. An incomplete listing deletes nothing. If more than **30 %** of a link's items would be removed, the prune stops and the link shows **awaiting confirmation** (it keeps syncing) until you confirm with `POST …/links/{id}:confirm-prune`, unless the link allows large unattended deletions.
- **Concurrency** (FR-CON-008): at most 5 syncs per worker in the deployments (`PrismRag:Jobs:Queues:connectors:Concurrency`), and one active sync per link — two triggers for one link give one run.
- **Logs** (FR-CON-007): per data source (`GET /data-sources/{id}/runs`) and per link (`…/links/{id}/runs`), newest first: kind (sync, prune, rebuild, permissions), start, end, status, counts (added, updated, removed, skipped, failed, permissions) and errors.
- **Permissions** (FR-CON-011, WP-10.2): a connector with the *permissions* capability tells who may read each item at its source. Each document keeps that list, mapped to the platform's users (by email address) and groups (by the identity provider's id or name, as SCIM provisions them); retrieval, the agentic tools, the MCP server, search apps and the document's own pages then show the document only to those it names, to the workspace's owners and admins, and to the dataset's owner. An item shared with anyone, or with a whole domain, stays open to every reader of the dataset; a reader the platform does not know gives no one access. When only the permissions of an item change at the source, the next sync updates the document's list and its index records without fetching or ingesting it again (counted as *permissions*). A **permission sync** (`POST …/links/{id}:sync-permissions`) reads the whole listing, fetches nothing, and maps every item's readers again — run it after provisioning new users or groups. Google Drive reports permissions (not for files of shared drives, whose permissions Drive does not list); the other connectors do not yet.

Synchronised documents go through the dataset's normal [ingestion](datasets-and-documents.md#the-document-lifecycle) and carry **source metadata** — URL, path, author, modified time and source-specific fields — usable in [metadata filters](retrieval-and-search.md#metadata-filters) and shown in citations as a link back to the source (FR-CON-009).

Journey J5 shows the whole cycle: add a SharePoint source with OAuth and test it; link a site library to a dataset on a 30-minute schedule; the first sync loads everything, later ones only changes, and a deleted page disappears from answers after the next prune; a sync fails on an expired token, the log shows why, re-authorise and resume; citations link back to SharePoint.

### Connectors

| Tier | Connectors | Arrives with |
|---|---|---|
| **Tier 1** — storage and web | S3-compatible storage, Azure Blob Storage, Google Cloud Storage, WebDAV, web sitemap (respecting robots rules), RSS, generic REST API (declarative mapping of list endpoint, paging, id, updated-at and content) | WP-8.3 (R4) — available |
| **Tier 1** — productivity | SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub | WP-8.4 (R4) — available |
| **Tier 2** | Gmail, Outlook, IMAP, Slack, Microsoft Teams, Jira, GitLab, Dropbox, Box, PostgreSQL, MySQL, BigQuery | Not built yet (P3) |
| **Tier 3** | Bitbucket, Azure DevOps, Discord, Asana, Zendesk, Salesforce, Airtable, Zotero, Moodle, Seafile, other object stores | P3; no work package yet |

Each connector must pass the connector conformance kit (`TCK-CONNECTOR`) against a fake or recorded source. To write one, see [Writing a plugin](../extending/writing-a-plugin.md).

#### The storage and web connectors

Every connector calls its source through the guarded client: an address on a private network is refused unless the deployment allows it (`PrismRag:Http:Outbound`). The settings are the connector's schema, which the catalogue gives (`GET /connectors`).

| Connector (`connectorId`) | Settings | Sign-in | Notes |
|---|---|---|---|
| `s3` | `bucket`, `region` (us-east-1), `endpoint` (another store's address, path-style), `prefix`; a link's `scope.prefix` | `basic`: the access key id as the user name, the secret key as the password; none for a public bucket | ETag as version |
| `azure-blob` | `account`, `container`, `endpoint`, `prefix`; `scope.prefix` | `api_key`: the account key, or a shared access signature (`sv=…&sig=…`); none for a public container | |
| `gcs` | `bucket`, `endpoint`, `prefix`; `scope.prefix` | `service_account`: the key file's JSON; none for a public bucket | Generation as version |
| `webdav` | `url` of the collection, `depth` (10); `scope.path` | `basic`, or `api_key` as a bearer token | |
| `sitemap` | `url` of the sitemap, or of the site whose `robots.txt` names it (`/sitemap.xml` when it names none), `maxPages` (10,000); `scope.prefix` of the pages' paths | none | Pages on the site's own host that its robots rules allow; `lastmod`, or the page's hash, as version |
| `rss` | `url` of the feed, `fetchArticles` | none | RSS 2.0 and Atom. A feed shows its latest items only: an item that has left it is removed at the next prune of the link, which asks for confirmation when it would remove more than 30 % |
| `sharepoint` | `site` (as `contoso.sharepoint.com:/sites/Team`), `library` (Documents), `folder`, `clientId`, `tenant`; `scope.folder` | `oauth` on behalf of a user (register a public client with PKCE; no secret), or `service_account`: `{"tenantId","clientId","clientSecret"}` of an app with `Sites.Read.All` | Delta queries: later syncs read only the changes, deletions included |
| `onedrive` | `driveId`, or `userId` (as an application), else the signed-in user's own; `folder`, `clientId`, `tenant`; `scope.folder` | As SharePoint, with `Files.Read.All` | As SharePoint |
| `google-drive` | `folderId` (the files directly in it), `clientId`, `clientSecret` (an installed-app client's, which Google does not treat as confidential), `subject` (the user a service account acts for); `scope.folderId` | `oauth`, or `service_account`: the key file's JSON | Google documents, spreadsheets, presentations and drawings come as Word, Excel, PowerPoint and PDF files; later syncs read the changes feed |
| `confluence` | `baseUrl` (as `https://example.atlassian.net/wiki`), `space`; `scope.space` | `basic`: the account's e-mail and an API token; `api_key`: a personal access token (Data Center) | Pages and blog posts as HTML; attachments are not read |
| `notion` | `rootPageId` (that page and those directly under it); `scope.rootPageId` | `api_key`: an internal integration's token, shared with the pages to read | Pages and database rows as Markdown |
| `github` | `owner`, `repository`, `branch` (the default), `extensions` (Markdown, text, HTML, PDF, Word), `files`, `issues`, `apiEndpoint` (GitHub Enterprise); `scope.path` | `api_key`: a token; `service_account`: `{"appId","installationId","privateKey"}` of a GitHub App; none for a public repository | Files of the branch, and issues and pull requests with their comments as Markdown |
| `rest` | `listUrl`, `itemsPath`, `idField`, `updatedField`, `titleField`, `contentField` or `detailUrl` (with `{id}`), `contentType`, `apiKeyHeader`, `pagination` (`style`: none, page, offset, cursor, link; `pageParam`, `sizeParam`, `pageSize`, `startPage`, `cursorField`, `cursorParam`, `nextLinkField`) | `api_key` (in `apiKeyHeader`, or as a bearer token), `basic`, none | Fields are dotted paths, such as `data.items` or `attributes.title` |

**Permission metadata** from sources that provide it (FR-CON-011) is stored for future document-level access control (WP-10.2, R5).

## Chat channels

*Available — WP-8.6 and WP-8.7: through the API and the **Channels** pages.*

### Setting up a channel

1. Publish the assistant or agent first (see [Chat assistants](chat-assistants.md#publishing-and-embedding) and [Agents and workflows](agents-and-workflows.md#publishing-and-triggers)).
2. Open **Channels** and create a **channel** (Owner or Admin): choose the platform, the assistant or agent that answers, and the settings the platform asks for, its tokens and secrets among them (FR-CH-001). Secrets are kept in the secret store and never shown again; a change that leaves one blank keeps it.
3. Enable it. The platform's settings are checked first; a channel that fails the check stays off and says why.
4. A webhook platform is given the address the channel page shows, `/api/v1/hooks/channels/{channelId}`. A long-lived platform is connected by the workers that hold the `channels` role.
5. The channel page shows its **status**: idle (webhook), connected, reconnecting or failed, with the last error (FR-CH-005). A dropped connection is made again with a growing wait.

The channel answers as the user who made it.

### How a channel behaves

| Behaviour | Design |
|---|---|
| Sessions (FR-CH-003) | Each platform conversation — user, group or thread — maps to its own session, so two users in one group do not share history unless configured |
| Groups (FR-CH-007) | Respond only when mentioned (the default), or to every message |
| Attachments (FR-CH-004) | Not yet passed to the run: a message is answered from its text |
| Replies (FR-CH-004) | Formatted for the platform (Markdown made plain where it is not shown); long answers are split into ordered parts. A failed answer is replaced by a short apology |
| Delivery (FR-CH-005) | Failures retry with backoff; outbound messages respect each platform's rate limits |
| Security (FR-CH-006) | Inbound webhooks at `/api/v1/hooks/channels/{channelId}` verify the platform's signature; an unsigned request is rejected |

### Platforms

| Platform | Channel | Transport | What to give it |
|---|---|---|---|
| Microsoft Teams | `teams` | Webhook: the bot's messaging endpoint | The bot's app id and client secret; the tenant for a single-tenant bot. Set the messaging endpoint of the bot to the channel's webhook address |
| Slack | `slack` | Webhook: the Events API | The bot token (`xoxb-…`) and the signing secret. Set the request URL of the app's event subscriptions (`message.im`, `message.channels`, `app_mention`) to the webhook address; Slack checks it at once |
| Slack (Socket Mode) | `slack-socket` | Connection | The bot token and an app-level token (`xapp-…`) with `connections:write`; no public address is needed |
| Discord | `discord` | Connection: the gateway | The bot token, with the Message Content intent turned on for the bot |
| Telegram | `telegram` | Webhook | The bot token, and the public address of Prism-RAG (`webhookBaseUrl`): enabling the channel registers its webhook with a secret token of its own |
| Telegram (long polling) | `telegram-polling` | Connection | The bot token; any webhook of the bot is removed |
| WhatsApp (Business Cloud API) | `whatsapp` | Webhook | The phone number id, an access token, the app secret and a verify token of your choosing; give the webhook address and the verify token to the app's WhatsApp webhook |

How each behaves:

- **Teams** answers in the conversation the message came from; in a channel, each thread is its own conversation. Answers are posted to the global service address unless the settings name another.
- **Slack** answers a direct message in the conversation, and a mention in a channel in the thread the message starts.
- **Discord** answers in the channel or thread; an answer never pings anyone. Messages longer than 2,000 characters are split.
- **Telegram** answers in the chat, or in the forum topic. In a group it answers a message that names the bot or replies to it.
- **WhatsApp** answers each person in their own conversation, and only within 24 hours of their last message, as WhatsApp allows; an answer later than that is not sent.

Each channel passes the channel conformance kit (`TCK-CHANNEL`) against a simulated platform. Feishu/Lark, DingTalk, WeCom, LINE and QQ Bot are not built in this release; a plugin can add any of them (see [writing a plugin](../extending/writing-a-plugin.md)).

## Reference

### Routes

The routes of WP-8.1 to WP-8.6 are available.

| Route | Purpose | Work package |
|---|---|---|
| `GET /connectors` | The catalogue: each connector's id, name, ways to sign in, capabilities and settings schema | WP-8.1 |
| `/data-sources` (CRUD), `POST /data-sources:test` (unsaved), `POST /data-sources/{id}:test`, `:pause`, `:resume` | Data sources | WP-8.1 |
| `/data-sources/{id}/oauth/start`, `/oauth/callback/{connector}` | OAuth flow | WP-8.1 |
| `/data-sources/{id}/links` (CRUD); `POST …/links/{id}:sync`, `:resume`, `:rebuild` (202); `GET …/links/{id}/runs` | Links, sync control and the runs of a link with their counters | WP-8.1 |
| `POST …/links/{id}:prune`, `:confirm-prune` (202); `GET /data-sources/{id}/runs` | Prune and the log of a data source | WP-8.2 |
| `POST …/links/{id}:sync-permissions` (202) | A permission sync: every item's readers mapped again, nothing fetched | WP-10.2 |
| `GET`, `POST /datasets/{id}/data-sources` | Links from the dataset side | WP-8.2 |
| `GET /channel-plugins` | The platforms the plugins bring, with their settings schemas | WP-8.6 |
| `/channels` (CRUD), `…:enable`, `…:disable`, `/channels/{id}/runtime` | Channels | WP-8.6 |
| `/api/v1/hooks/channels/{channelId}` | Inbound platform webhooks | WP-8.6 |

### CLI (WP-8.5)

| Command | What it does |
|---|---|
| `prismrag source list` | The workspace's data sources, their state and sign-in |
| `prismrag source add <connector> --name <n> [--setting name=value…] [--settings-file f.json] [--api-key-stdin \| --username <u> \| --key-file key.json]` | Add a source; a key or password is read from standard input. An OAuth source is signed in from its page in the web client |
| `prismrag source test <id>` | Test it; exit code 1 with the problems when it fails |
| `prismrag source remove <id> [--yes]` | Remove it with its links and logs; the documents stay |
| `prismrag source link add <id> --dataset <id or name> [--schedule 2h] [--time-zone Europe/London] [--no-auto-parse] [--scope name=value…]` | Link a dataset; its first sync starts at once |
| `prismrag source link sync <id> <link> [--action sync\|resume\|rebuild\|prune\|confirm-prune]` | Ask for a sync, resume, rebuild or prune, or confirm a prune that waits |
| `prismrag source link logs <id> [--link <link>]` | The sync log: each run's kind, status, counts and error |

### In the web client (WP-8.5)

**Data sources** lists the workspace's sources and adds one: choose the connector, how it signs in, and fill the form its settings schema draws; **Test** checks the settings against the source, then **Create** saves them. A source's page shows its state (active, paused, needs sign-in), who it is signed in as and when the token expires, and signs in with OAuth in a pop-up; it links datasets with a schedule (interval or cron and time zone), asks for a sync, resume, rebuild or prune, asks to confirm a prune that would remove more than 30 %, and shows the sync log. A dataset's settings list the sources that feed it and link another.

### Outbound events

With [outbound webhooks](apis-sdks-and-cli.md#mcp-server-external-retrieval-and-outbound-webhooks) (WP-8.9), `sync.completed` and `sync.failed` notify other systems of sync outcomes.

## Related

- [Datasets and documents](datasets-and-documents.md) · [Chat assistants](chat-assistants.md) · [Agents and workflows](agents-and-workflows.md) · [Writing a plugin](../extending/writing-a-plugin.md) · [Conformance kits](../extending/conformance-kits.md)
- Requirements: [FR-CON](../../../product/02-functional-requirements.md#18-data-sources-fr-con), [FR-CH](../../../product/02-functional-requirements.md#19-chat-channels-fr-ch); journey J5 in [user journeys](../../../product/04-user-journeys-and-ux.md#1-journeys)
- Design: [connector synchronisation](../../../design/05-ingestion-and-document-intelligence.md#14-connector-synchronisation)
- Work packages: WP-8.1 to 8.7 in [Phase 8](../../../implementation/09-phase-8-reach.md)
