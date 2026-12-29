# Data sources

**Level:** Intermediate → Advanced · **Status:** Built: the connector framework, the storage, web and productivity connectors, and document access lists from sources' permission metadata (applied on every path since C6.3); component tests that need PostgreSQL wait for Docker

## In short

**Data sources** keep datasets up to date by copying documents in from the systems an organisation already uses — SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub, a website, a feed, an S3 bucket, a REST API — and then checking for changes on a schedule, deletions included. Each synchronised document goes through the dataset's ordinary ingestion, keeps a link back to its source for citations, and, where the source says who may read it, carries that as its access list.

Managing data sources needs `rag.sources.manage` (or the editor role on the dataset a link feeds); reading the connector catalogue needs only a credential of the tenant.

## Key ideas

| Idea | What it means |
|---|---|
| **Connector** | A plugin that knows how to read one kind of external system |
| **Data source** | One configured connection to an external system: its settings and credentials, kept in the secret store |
| **Link** | A binding of a data source (or part of it) to a dataset, with a schedule. One data source can feed several datasets |
| **Synchronisation (sync)** | A run that brings new and changed items into the dataset |
| **Incremental sync** | A sync that fetches only what changed since the last one, using the source's change cursor or modification times |
| **Prune** | A periodic reconciliation that removes documents whose source item no longer exists or is out of scope |
| **Fingerprint** | What tells an item has changed: an ETag, a version, a modified time and size, or a content hash |

## Connecting a source

1. `GET /rag/v1/connectors` lists the installed connector plugins, each with its settings schema, ways to sign in and capabilities (incremental sync, deletion detection, permission metadata).
2. Create a data source (`POST /rag/v1/data-sources`) with settings that fit the connector's schema. A key, a user name and password, or a service account's key is given with it (`credential`: `method` `api_key`, `basic` or `service_account`). For systems that need it, sign in through an **OAuth** authorisation-code flow: put the client id the system registered Prism-RAG under in the setting `clientId`, then `POST /rag/v1/data-sources/{id}/oauth/start` gives the consent page's address; after consent the provider calls back `/rag/v1/oauth/callback/{connector}`, and the browser returns to the `returnUrl` given, a path of the calling application (Prism AI Studio, for example). Tokens are renewed automatically within five minutes of their expiry, and once when the source refuses one; a source that revoked the grant is marked **needs authorisation** until someone signs in again.
3. **Test** it, saved or before saving: you get success or a specific failure (settings that do not fit the connector, a credential refused, a source that cannot be reached), within a 7-second timeout.
4. Pause, resume, update or delete it at any time. Credentials are kept encrypted in the secret store and never shown; the data source shows only that it has one, how it signs in and, for OAuth, the account and when the token expires.

## Linking to a dataset

5. **Link** the data source to one or more datasets (`POST /rag/v1/data-sources/{id}/links`, or `POST /rag/v1/datasets/{id}/data-sources` from the dataset's side), with a schedule: an interval or a cron expression, **every 30 minutes** by default. The first sync is a full load of everything in scope.

## How synchronisation behaves

- **Incremental**: later syncs compare fingerprints and skip unchanged items without downloading them; a sync with no changes ingests nothing.
- **Checkpointed**: progress is saved after every batch, so an interrupted sync resumes after the last committed batch without duplicating documents.
- **Retries**: failures retry with backoff; a failed sync can be **resumed** by hand (`POST …/links/{id}:resume`); a throttled source ends the run as *throttled* and it goes on at the time the source asked for, without using up a retry.
- **Rebuild** discards the sync state and reloads everything, matching documents by their external id so nothing is duplicated.
- **Prune**: a separate run, daily by default (the link's `pruneSchedule`) or asked for with `POST …/links/{id}:prune`, lists everything in the source and removes the documents whose item is gone or out of scope. An incomplete listing deletes nothing. If more than **30 %** of a link's items would be removed, the prune stops and the link shows **awaiting confirmation** (it keeps syncing) until you confirm with `POST …/links/{id}:confirm-prune`, unless the link allows large unattended deletions.
- **Concurrency**: at most 5 syncs per worker in the deployments (`Prism:Rag:Jobs:Queues:connectors:Concurrency`), and one active sync per link — two triggers for one link give one run.
- **Logs**: per data source (`GET /rag/v1/data-sources/{id}/runs`) and per link (`…/links/{id}/runs`), newest first: kind (sync, prune, rebuild, permissions), start, end, status, counts (added, updated, removed, skipped, failed, permissions) and errors.
- **Permissions**: a connector with the *permissions* capability tells who may read each item at its source. Each document keeps that list as its access list, mapped by the host's principal directory (`IPrincipalDirectory`) to the identity provider's subjects and groups; the default passes the source's names through, so they match where they equal the provider's (an e-mail address as subject, a group's name). Retrieval, answers, the tools, the MCP server and graph reads then show the document only to the principals it names and to callers with a tenant-wide read permission. An item shared with anyone, or with a whole domain, stays open to every reader of the dataset; a principal that maps to nobody gives no one access, and the run counts it as `unmapped`. When only the permissions of an item change at the source, the next sync updates the document's list and its index records without fetching or ingesting it again (counted as *permissions*). A **permission sync** (`POST …/links/{id}:sync-permissions`) reads the whole listing, fetches nothing, and maps every item's readers again. See [Access and API keys](access-and-api-keys.md#document-access-lists).

Synchronised documents go through the dataset's normal [ingestion](datasets-and-documents.md#the-document-lifecycle) and carry **source metadata** — URL, path, author, modified time and source-specific fields — usable in [metadata filters](retrieval-and-search.md#metadata-filters) and shown in citations as a link back to the source.

A whole cycle: add a SharePoint source with OAuth and test it; link a site library to a dataset on a 30-minute schedule; the first sync loads everything, later ones only changes, and a deleted page disappears from answers after the next prune; a sync fails on an expired token, the log shows why, sign in again and resume; citations link back to SharePoint.

## Connectors

| Group | Connectors | State |
|---|---|---|
| Storage and web | S3-compatible storage, Azure Blob Storage, Google Cloud Storage, WebDAV, web sitemap (respecting robots rules), RSS, generic REST API (declarative mapping of list endpoint, paging, id, updated-at and content) | Built |
| Productivity | SharePoint, OneDrive, Google Drive, Confluence, Notion, GitHub | Built |
| Others | Mail, chat archives, issue trackers, other file services and databases | Not built; a plugin can add any of them |

Each connector must pass the connector conformance kit (`TCK-CONNECTOR`) against a fake or recorded source. To write one, see [Writing a plugin](../extending/writing-a-plugin.md).

### The connectors and their settings

Every connector calls its source through the guarded client: an address on a private network is refused unless the deployment allows it (`Prism:Rag:Http:Outbound`). The settings are the connector's schema, which the catalogue gives (`GET /rag/v1/connectors`).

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

## Reference

| Route | Purpose |
|---|---|
| `GET /rag/v1/connectors` | The catalogue: each connector's id, name, ways to sign in, capabilities and settings schema |
| `/rag/v1/data-sources` (create, read, update, delete); `POST /rag/v1/data-sources:test` (unsaved); `POST …/{id}:test`, `:pause`, `:resume` | Data sources |
| `POST /rag/v1/data-sources/{id}/oauth/start`; `/rag/v1/oauth/callback/{connector}` | The OAuth flow |
| `/rag/v1/data-sources/{id}/links` (create, read, update, delete); `POST …/links/{id}:sync`, `:resume`, `:rebuild`, `:prune`, `:confirm-prune`, `:sync-permissions` (202) | Links and their runs |
| `GET /rag/v1/data-sources/{id}/runs`, `GET …/links/{id}/runs` | The sync logs |
| `GET`, `POST /rag/v1/datasets/{id}/data-sources` | Links from the dataset's side |

| Command | What it does |
|---|---|
| `prism-rag source list` | The tenant's data sources, their state and sign-in |
| `prism-rag source add <connector> --name <n> [--setting name=value…] [--settings-file f.json] [--api-key-stdin \| --username <u> \| --key-file key.json]` | Add a source; a key or password is read from standard input. An OAuth source is signed in through `…/oauth/start` |
| `prism-rag source test <id>` | Test it; exit code 1 with the problems when it fails |
| `prism-rag source remove <id> [--yes]` | Remove it with its links and logs; the documents stay |
| `prism-rag source link add <id> --dataset <id or name> [--schedule 2h] [--time-zone Europe/London] [--no-auto-parse] [--scope name=value…]` | Link a dataset; its first sync starts at once |
| `prism-rag source link sync <id> <link> [--action sync\|resume\|rebuild\|prune\|confirm-prune]` | Ask for a sync, resume, rebuild or prune, or confirm a prune that waits |
| `prism-rag source link logs <id> [--link <link>]` | The sync log: each run's kind, status, counts and error |

With [outbound webhooks](administration.md#outbound-webhooks), `sync.completed` and `sync.failed` notify other systems of sync outcomes.

## Related

- [Datasets and documents](datasets-and-documents.md) · [Access and API keys](access-and-api-keys.md) · [Writing a plugin](../extending/writing-a-plugin.md) · [Conformance kits](../extending/conformance-kits.md)
- Design: [sources, ingestion and document intelligence](../../../design/design/05-sources-ingestion-and-document-intelligence.md); low-level design [L05, section 8](../../../design/low-level-design/L05-ingestion.md)
