# Configuration options

**Level:** Reference · **Status:** Available now — generated from the hosts' code; a test fails when this page and the code differ, or when an option has no description

## In short

Every key the API host, the worker, the migrator and the sandbox executor read at start-up, with the values it takes, its default and what it does. A key is set in `appsettings.json`, as an environment variable with `__` for each colon (`PrismRag__Jobs__Queues__ingestion__Concurrency`), or on the command line. A `*` stands for a segment the deployment names: a list's index or a dictionary's key. The settings an administrator changes while the platform runs are not here: see [Configuration](../operate/configuration.md). A plugin's options are given under `PrismRag:Plugins:Catalogue:<plugin id>`, or, for the plugin that provides an infrastructure port, under `PrismRag:Plugins:<port>:Options`. A dash in the default column marks a key whose default is not a value of an options object: the code that reads it decides, as its description says.

695 keys.

## Environment variables

| Key | Values | Default | Description |
|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Development`, `Production` or another name | `Production` | The environment of the API host; `Development` relaxes checks meant for production. |
| `ASPNETCORE_HTTP_PORTS` | a list of ports, separated by semicolons | `8080` in the images | The ports the host listens on, on every address. |
| `ASPNETCORE_URLS` | a list of URLs, separated by semicolons | none | The addresses the host listens on; overrides `ASPNETCORE_HTTP_PORTS`. |
| `DOTNET_ENVIRONMENT` | `Development`, `Production` or another name | `Production` | The environment of the worker and the migrator. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | a URI | none | Where the hosts send their traces, metrics and logs over OTLP. |
| `OTEL_RESOURCE_ATTRIBUTES` | a list of `name=value` pairs, separated by commas | none | Attributes added to every signal of the host, such as `deployment.environment=production`. |
| `OTEL_SERVICE_NAME` | text | the host's name | The service name of the host's telemetry. |

## `ConnectionStrings`

| Key | Values | Default | Description |
|---|---|---|---|
| `ConnectionStrings:prismrag` | a connection string | none | The PostgreSQL database, as an Npgsql connection string. Without it, the hosts build it from `PrismRag:Database`. |

## `Logging:LogLevel`

| Key | Values | Default | Description |
|---|---|---|---|
| `Logging:LogLevel:*` | `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical` or `None` | `Information` | The least level logged, by category; the runtime setting `logging.level` overrides it while the hosts run. |

## `PrismRag:Adapters`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Adapters:Responses:Enabled` | `true` or `false` | `false` | Whether `POST /openai/v1/responses` is served; off by default (WP-10.6). |

## `PrismRag:Agents`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Agents:AttachmentLifetime` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an attachment no run took is kept. |
| `PrismRag:Agents:HistoryTokenBudget` | a whole number | `4000` | The most tokens of a session's history a run is given as `sys.history`, counted roughly, four characters a token. |
| `PrismRag:Agents:MaximumAttachmentBytes` | a whole number | `26214400` | The largest attachment. |
| `PrismRag:Agents:Mcp:AllowStdio` | `true` or `false` | `false` | Whether a workspace may register a server the host starts as a process; off by default. |
| `PrismRag:Agents:Mcp:IdleTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long an unused connection is kept. |
| `PrismRag:Agents:Mcp:StdioCommands:*` | a list of text | none | The commands such a server may be started with, when stdio is allowed. |
| `PrismRag:Agents:Mcp:ToolListRefresh` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a server's tool list is used before it is listed again. A server with sessions also announces a change, which clears the list at once; a stateless one cannot, so this bounds how stale its list gets. |
| `PrismRag:Agents:Mcp:ToolTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a tool call may take unless the server's settings say otherwise. |
| `PrismRag:Agents:RetentionInterval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How often the retention job looks for expired attachments to remove; runs go by the retention policy (WP-9.3). |
| `PrismRag:Agents:Schedules:Batch` | a whole number | `100` | The most schedules started in one look. |
| `PrismRag:Agents:Schedules:Grace` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How late a run may start and still be the run that was due; a later one was missed. |
| `PrismRag:Agents:Schedules:Lease` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long the runner's lease lasts. |
| `PrismRag:Agents:Schedules:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How often the runner looks for due schedules; a run starts within this of its time. |
| `PrismRag:Agents:Webhooks:TrustedProxies:*` | a list of text | none | The proxies (addresses or CIDR ranges) whose `X-Forwarded-For` is believed; a call from any other address is from that address, whatever its headers say. |

## `PrismRag:Channels`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Channels:Dispatch:Attempts` | a whole number | `4` | How many times a message is tried. |
| `PrismRag:Channels:Dispatch:Backoff` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after the first failed attempt; it doubles with each. |
| `PrismRag:Channels:Dispatch:MinimumInterval` | a duration, `[d.]hh:mm:ss` | `00:00:00.2500000` | The shortest time between two messages of one channel. |
| `PrismRag:Channels:Runtime:Backoff` | a duration, `[d.]hh:mm:ss` | `00:00:02` | The wait after the first failed connection; it doubles with each, to the maximum. |
| `PrismRag:Channels:Runtime:Lease` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a connection's lease lasts; it is renewed at each look. |
| `PrismRag:Channels:Runtime:MaximumBackoff` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between two attempts to connect. |
| `PrismRag:Channels:Runtime:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:10` | How often the enabled channels are reconciled with the connections held. |

## `PrismRag:Compilation`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Compilation:Scheduler:Backoff` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The wait after the first failed run of a dataset and kind; it doubles with each further one. |
| `PrismRag:Compilation:Scheduler:Lease` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a claim lasts without renewal; it is renewed at a third of it while the run goes on. |
| `PrismRag:Compilation:Scheduler:PerWorker` | a whole number | `2` | The most compile runs at once on this worker (FR-KC-025). |
| `PrismRag:Compilation:Scheduler:PerWorkspace` | a whole number | `1` | The most compile runs at once of one workspace, on this worker. |
| `PrismRag:Compilation:Scheduler:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How often the scheduler looks for work when it has room. |
| `PrismRag:Compilation:Scheduler:QuietPeriod` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a dataset and kind must go without a change before it is compiled, so that a burst is one run. |

## `PrismRag:Connectors`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Connectors:Scheduler:Batch` | a whole number | `500` | The most links one look schedules; the rest wait for the next. |
| `PrismRag:Connectors:Scheduler:Lease` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long the scheduler's lease lasts; one scheduler at a time looks. |
| `PrismRag:Connectors:Scheduler:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the scheduler looks for links whose sync or prune is due. |

## `PrismRag:Conversations`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Conversations:Completions:DefaultContextWindow` | a whole number | `8192` | The context window of a model that does not state one. |
| `PrismRag:Conversations:Completions:DisconnectGrace` | a duration, `[d.]hh:mm:ss` | `00:00:10` | How long an answer goes on with no client reading it before it is cancelled, so that a client may reconnect. |
| `PrismRag:Conversations:Completions:Heartbeat` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a stream may be quiet before a heartbeat is written. |
| `PrismRag:Conversations:Completions:MaximumAttachmentBytes` | a whole number | `20971520` | The largest file attached to a conversation (FR-CHAT-013). |
| `PrismRag:Conversations:Completions:Retention` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long the events of a finished answer are kept for a client that reconnects. |

## `PrismRag:Database`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Database:Host` | a host name | none | The PostgreSQL server; with it, the connection string is built from the `PrismRag:Database` keys and the password file. |
| `PrismRag:Database:Name` | text | `prismrag` | The database. |
| `PrismRag:Database:OwnerUser` | text | none | The login that owns the schema, which the migrator uses; the hosts use it too when `User` is not set. |
| `PrismRag:Database:Password` | text | none | The login's password; prefer `PasswordFile`. |
| `PrismRag:Database:PasswordFile` | a file path | none | A file holding the login's password, such as a container secret. |
| `PrismRag:Database:Port` | a whole number, 1 to 65535 | `5432` | The port of the PostgreSQL server. |
| `PrismRag:Database:Provider` | text | — | The setting that chooses the relational provider: `Postgres`, the default, or `MySql` (tier 2). |
| `PrismRag:Database:User` | text | the owner | The login the API host and the worker connect as; a member of the role `prismrag_app`. |

## `PrismRag:ForwardedHeaders`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:ForwardedHeaders:KnownNetworks:*` | a list of networks in CIDR notation | none | The networks of the reverse proxies whose `X-Forwarded-*` headers the API host trusts. |
| `PrismRag:ForwardedHeaders:KnownProxies:*` | a list of IP addresses | none | The reverse proxies whose `X-Forwarded-*` headers the API host trusts. |

## `PrismRag:Host`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Host:Roles` | text | — | The setting the roles are read from: a list, or one text with the roles separated by commas. |
| `PrismRag:Host:Roles:*` | a list of roles, or `all` | the host's own roles | The roles a host runs, such as `api`, `ingestion` or `scheduler`. |
| `PrismRag:Host:ShutdownDrainSeconds` | text | — | The setting that holds the drain window in seconds. |

## `PrismRag:Http`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Http:Outbound:AllowedHosts:*` | a list of text | none | Hosts that may be reached although they resolve to a private address. |
| `PrismRag:Http:Outbound:AllowPrivateNetworks` | `true` or `false` | `false` | True to let calls reach private, loopback and link-local addresses; for a closed deployment only. |
| `PrismRag:Http:Outbound:MaxRedirects` | a whole number | `5` | The most redirects a call follows. |
| `PrismRag:Http:Outbound:MaxResponseBytes` | a whole number | `10485760` | The most bytes of an answer read. |
| `PrismRag:Http:Outbound:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a call may take, its redirects included. |

## `PrismRag:Identity`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Identity:BootstrapCode` | text | none | A fixed bootstrap code instead of a generated one, for automated installs. Generated when empty. |
| `PrismRag:Identity:DataProtection:CertificatePassword` | text | none | The password of the certificate file, if it has one. |
| `PrismRag:Identity:DataProtection:CertificatePath` | text | none | The certificate file (PKCS #12) for `Certificate`. |
| `PrismRag:Identity:DataProtection:Key` | text | none | The key-encryption key for `Key`: 32 bytes, base64-encoded. Supplied from outside the database. |
| `PrismRag:Identity:DataProtection:KeyEncryption` | one of `None`, `Key`, `Certificate` | `None` | What protects the key ring. Production refuses `None`. |
| `PrismRag:Identity:DataProtection:KeyLifetime` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a key of the ring is used to protect before a new one takes over. Old keys stay to read what they protected. |
| `PrismRag:Identity:EmailConfirmationLifetime` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an email confirmation link stays valid. |
| `PrismRag:Identity:ExternalProviders:*:AllowRegistration` | `true` or `false` | `true` | Create an account for a verified address that has none; when false, the provider only signs existing accounts in. |
| `PrismRag:Identity:ExternalProviders:*:ApiUrl` | text | none | The address of GitHub's API (`https://api.github.com` by default). |
| `PrismRag:Identity:ExternalProviders:*:AssumeEmailVerified` | `true` or `false` | `false` | Trust the address the provider gives when it does not say whether it verified it, as a single-tenant Entra ID directory, whose addresses its administrators set, may be trusted. Off by default: an address without `email_verified` creates and links nothing. |
| `PrismRag:Identity:ExternalProviders:*:Authority` | text | none | The issuer, for OpenID Connect: its discovery document is at `{Authority}/.well-known/openid-configuration`. For GitHub, the address of the server (`https://github.com` by default, or a GitHub Enterprise server). |
| `PrismRag:Identity:ExternalProviders:*:ClientId` | text | none | The client id the provider registered for this installation. |
| `PrismRag:Identity:ExternalProviders:*:ClientSecret` | text | none | The client secret, for a confidential client; none for a public client. |
| `PrismRag:Identity:ExternalProviders:*:DisplayName` | text | none | The name on the sign-in button; the kind's name by default. |
| `PrismRag:Identity:ExternalProviders:*:Enabled` | `true` or `false` | `true` | False to keep the provider configured but not offered: its sign-ins are refused. |
| `PrismRag:Identity:ExternalProviders:*:Kind` | one of `Oidc`, `Microsoft`, `Google`, `GitHub` | `Oidc` | What the provider is. |
| `PrismRag:Identity:ExternalProviders:*:RequireHttps` | `true` or `false` | `true` | Whether the metadata and endpoints must be HTTPS; turned off only for a provider on a development machine. |
| `PrismRag:Identity:ExternalProviders:*:Scopes:*` | a list of text | none | The scopes to ask for; the kind's by default (`openid email profile`, or `read:user user:email` for GitHub). |
| `PrismRag:Identity:ExternalProviders:*:TenantId` | text | none | The Entra ID tenant, for Microsoft: a tenant id or domain, or `organizations` or `common` (the default). |
| `PrismRag:Identity:InvitationLifetime` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an invitation to a workspace stays valid. |
| `PrismRag:Identity:LockoutDuration` | a duration, `[d.]hh:mm:ss` | `00:15:00` | How long a locked account stays locked. |
| `PrismRag:Identity:MaximumFailedSignIns` | a whole number | `5` | How many failed sign-ins in a row lock an account. |
| `PrismRag:Identity:MinimumPasswordLength` | a whole number | `12` | The fewest characters a password may have. |
| `PrismRag:Identity:PasswordResetLifetime` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How long a password reset link stays valid. |
| `PrismRag:Identity:PublicBaseUrl` | text | none | The address of the web client, for the links in emails, such as `https://rag.example.com`. |
| `PrismRag:Identity:Registration` | one of `Closed`, `Open`, `InvitationOnly` | `Closed` | Who may register at start-up; the runtime setting `identity.registration` overrides it. |
| `PrismRag:Identity:SessionAbsoluteExpiration` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | The longest a session lasts, however active it is. |
| `PrismRag:Identity:SessionSlidingExpiration` | a duration, `[d.]hh:mm:ss` | `08:00:00` | How long a session lasts without a request; each request extends it. |
| `PrismRag:Identity:Smtp:EnableSsl` | `true` or `false` | `true` | Whether the connection to the SMTP server is encrypted with TLS. |
| `PrismRag:Identity:Smtp:From` | text | none | The sender address of the emails, such as `Prism-RAG <no-reply@example.com>`. |
| `PrismRag:Identity:Smtp:Host` | text | none | The SMTP server; without it, no email is sent and email addresses need no confirmation. |
| `PrismRag:Identity:Smtp:Password` | text | none | The password of the SMTP login; give it through the secret store or the environment, never in a file. |
| `PrismRag:Identity:Smtp:Port` | a whole number | `587` | The port of the SMTP server. |
| `PrismRag:Identity:Smtp:UserName` | text | none | The login of the SMTP server, when it asks for one. |

## `PrismRag:Ingestion`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Ingestion:Cancellation:CheckInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How often a worker running an ingestion run looks whether a cancel was asked for. |
| `PrismRag:Ingestion:EmbeddingCache:Interval` | a duration, `[d.]hh:mm:ss` | `06:00:00` | How often the old vectors are removed. |
| `PrismRag:Ingestion:EmbeddingCache:MaxAge` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a cached vector is kept after it was made. |
| `PrismRag:Ingestion:Images:MaximumImageBytes` | a whole number | `33554432` | The largest image a run keeps, in bytes. |
| `PrismRag:Ingestion:Images:MaximumImages` | a whole number | `1024` | The images a run keeps. |
| `PrismRag:Ingestion:Images:MaximumRunBytes` | a whole number | `1073741824` | The bytes of all the images a run keeps. |
| `PrismRag:Ingestion:Indexing:EmbeddingBatchSize` | a whole number | `64` | The texts sent to the embedding model in one request. |
| `PrismRag:Ingestion:Indexing:GuardDelay` | a duration, `[d.]hh:mm:ss` | `00:00:03` | How long a document stays in the transition set before its first record is written and after its last old one is removed: longer than the transition set is cached. |
| `PrismRag:Ingestion:Indexing:UpsertBatchSize` | a whole number | `500` | The records upserted at a time. |
| `PrismRag:Ingestion:LogRetention:Interval` | a duration, `[d.]hh:mm:ss` | `06:00:00` | How often the scheduler prunes the ingestion log. |

## `PrismRag:Jobs`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Jobs:ErrorDelay` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long the worker waits before it tries again after the queue failed. |
| `PrismRag:Jobs:Queues:*:Concurrency` | a whole number | `1` | How many jobs of the queue run at once in this host. |
| `PrismRag:Jobs:Queues:*:VisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a lease lasts before it is renewed. The worker renews at a third of it. |
| `PrismRag:Jobs:Retry:BaseDelay` | a duration, `[d.]hh:mm:ss` | `00:00:05` | The delay before the second attempt; it doubles with every further one. |
| `PrismRag:Jobs:Retry:Jitter` | a number | `0.2` | How far a delay may stray either way, as a fraction, so that jobs that failed together do not return together. |
| `PrismRag:Jobs:Retry:JobTypes:*:BaseDelay` | a duration, `[d.]hh:mm:ss` | none | See `BaseDelay`. |
| `PrismRag:Jobs:Retry:JobTypes:*:MaximumAttempts` | a whole number | none | See `MaximumAttempts`. |
| `PrismRag:Jobs:Retry:JobTypes:*:MaximumDelay` | a duration, `[d.]hh:mm:ss` | none | See `MaximumDelay`. |
| `PrismRag:Jobs:Retry:MaximumAttempts` | a whole number | `5` | How many attempts a job has before it is set aside. |
| `PrismRag:Jobs:Retry:MaximumDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest delay. |
| `PrismRag:Jobs:StatisticsInterval` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How often the queue statistics behind the depth and age metrics are read. |
| `PrismRag:Jobs:WorkerId` | text | set by the host when it starts | The name the worker leases under, for diagnosis. |

## `PrismRag:Knowledge`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Knowledge:Blobs:BatchSize` | a whole number | `500` | The most blobs one run removes. |
| `PrismRag:Knowledge:Blobs:GracePeriod` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a blob nothing refers to is kept, so that an upload racing its last reference does not lose it. |
| `PrismRag:Knowledge:Blobs:Interval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How often the collector runs. |
| `PrismRag:Knowledge:TransitionSet:CacheLifetime` | a duration, `[d.]hh:mm:ss` | `00:00:02` | How long a transition set is kept before it is read again; the indexer's guard delay is longer. |
| `PrismRag:Knowledge:Uploads:AllowedExtensions:*` | a list of text | none | The extensions a file may have, with their dot; every type the sniffer knows when empty. |
| `PrismRag:Knowledge:Uploads:MaxArchiveDepth` | a whole number | `3` | How deeply containers may nest: a document is 1, a workbook embedded in it 2. |
| `PrismRag:Knowledge:Uploads:MaxArchiveEntries` | a whole number | `10000` | The most entries a container (a Word, Excel or PowerPoint document, an e-book) and the containers nested in it may hold together (WP-9.10, archive bombs). |
| `PrismRag:Knowledge:Uploads:MaxArchiveExpandedBytes` | a whole number | `2147483648` | The most bytes a container and the containers nested in it may expand to: 2 GiB. |
| `PrismRag:Knowledge:Uploads:MaxCompressionRatio` | a whole number | `200` | How many times its compressed size an entry of a container, or the container whole, may expand to, once past 1 MiB. |
| `PrismRag:Knowledge:Uploads:MaxFileBytes` | a whole number | `1073741824` | The largest file: 1 GiB. |
| `PrismRag:Knowledge:Uploads:MaxFilesPerRequest` | a whole number | `32` | The most files one request may hold. |
| `PrismRag:Knowledge:Uploads:MaxImagePixels` | a whole number | `100000000` | The most pixels an uploaded image may declare in its header, read before anything decodes it: 100 million (image bombs). |
| `PrismRag:Knowledge:UrlImport:AllowedHosts:*` | a list of text | none | Hosts that may be fetched although they resolve to a private address. |
| `PrismRag:Knowledge:UrlImport:AllowPrivateNetworks` | `true` or `false` | `false` | Whether private addresses may be fetched; off, as an import must not reach the deployment's own network. |
| `PrismRag:Knowledge:UrlImport:MaxRedirects` | a whole number | `5` | The most redirects a fetch follows; each lands on an address the guard checks. |
| `PrismRag:Knowledge:UrlImport:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a fetch may take, from the request to the last byte. |

## `PrismRag:Mcp`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Mcp:Enabled` | `true` or `false` | `true` | Whether `/mcp` is served; on by default. |

## `PrismRag:Memory`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Memory:DuplicateSimilarity` | a number | `0.9` | How similar to an item already kept an extracted one must be to count as the same, from 0 to 1. |
| `PrismRag:Memory:ExtractionBatch` | a whole number | `40` | How many messages one extraction reads at most. |
| `PrismRag:Memory:MaximumSizeLimitBytes` | a whole number | `5242880` | The largest size limit a memory may have (FR-MEM-004): 5 MiB unless the operator raises it. |

## `PrismRag:Models`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Models:Gateway:CaptureContent` | `true` or `false` | `false` | The deployment's switch for recording prompts and completions in telemetry. Content is recorded only where a workspace has also opted in (design document 07, section 7.2); it is off by default. |
| `PrismRag:Models:Gateway:EmbeddingConcurrency` | a whole number | `4` | How many batches of one embedding request run at once. |
| `PrismRag:Models:Gateway:InteractiveMaxWait` | a duration, `[d.]hh:mm:ss` | `00:00:02` | How long an interactive use waits for its instance's rate limit before it fails. |
| `PrismRag:Models:Gateway:MaxToolIterations` | a whole number | `10` | The most round trips the tool loop makes for one request. |
| `PrismRag:Models:Gateway:UsageBatchSize` | a whole number | `100` | How many usage records are written in one batch. |
| `PrismRag:Models:Gateway:UsageCapacity` | a whole number | `10000` | How many usage records wait for the sink before the oldest are dropped. |
| `PrismRag:Models:Gateway:UsageFlushInterval` | a duration, `[d.]hh:mm:ss` | `00:00:02` | How long a usage record waits for its batch to fill before the batch is written. |
| `PrismRag:Models:Gateway:UsageSinkRetries` | a whole number | `3` | How many times a batch the sink refused is tried again before it is dropped. |
| `PrismRag:Models:Http:AllowedHosts:*` | a list of text | none | The hosts that may be reached although they resolve to a private address, such as a model server on the same network. |
| `PrismRag:Models:Http:AllowPrivateNetworks` | `true` or `false` | `false` | Whether providers may be reached at private, loopback and link-local addresses at all; off by default. |
| `PrismRag:Models:Http:AttemptTimeout` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long one attempt may take until the answer's headers arrive. |
| `PrismRag:Models:Http:BreakDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long an open circuit refuses calls before one call probes it. |
| `PrismRag:Models:Http:FailureRatio` | a number | `0.5` | The share of failed calls over `SamplingDuration` that opens an instance's circuit. |
| `PrismRag:Models:Http:MaxConcurrency` | a whole number | `32` | The calls of one instance at once; further calls queue. |
| `PrismRag:Models:Http:MaxRetries` | a whole number | `3` | How many times a failed attempt is tried again. |
| `PrismRag:Models:Http:MinimumThroughput` | a whole number | `10` | The calls over `SamplingDuration` below which the circuit stays closed whatever fails. |
| `PrismRag:Models:Http:QueueLimit` | a whole number | `64` | The calls of one instance that may queue; further calls are refused at once. |
| `PrismRag:Models:Http:RetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The first wait before a retry; it doubles, with jitter, unless the provider says how long to wait. |
| `PrismRag:Models:Http:SamplingDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The window over which failures are counted. |
| `PrismRag:Models:Http:TotalTimeout` | a duration, `[d.]hh:mm:ss` | `00:03:00` | How long a call may take with its retries, until the answer's headers arrive. |
| `PrismRag:Models:PlatformDefaults:*` | a list of text | none | The default models a new workspace starts with (FR-MOD-010), by capability, each a reference such as `PrismRag:Models:PlatformDefaults:chat = gpt-4o@main@openai`. |
| `PrismRag:Models:Usage:EventRetentionMonths` | a whole number | `13` | The months of usage events kept, the current one included; the daily roll-up is kept beyond them. |
| `PrismRag:Models:Usage:RollupInterval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How often the scheduler role rolls the events of yesterday and today up into the daily table. |

## `PrismRag:ParserHost`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:ParserHost:CancellationGrace` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a cancelled operation may take to stop before its process is killed. |
| `PrismRag:ParserHost:ExecutablePath` | text | none | The parser host to start: the path of `PrismRag.ParserHost` or of its `.dll`. Null, the default, takes the one installed next to this host. |
| `PrismRag:ParserHost:MaximumPages` | a whole number | `5000` | The most pages a parser in the host reads of one document. |
| `PrismRag:ParserHost:MaximumPixelsPerPage` | a whole number | `40000000` | The most pixels of one page image, such as a rendered page. |
| `PrismRag:ParserHost:MemoryLimitMegabytes` | a whole number | `2048` | The most memory a child may use, in mebibytes: its resident set is watched against it, and its managed heap is held to three quarters of it by the runtime's hard heap limit. |
| `PrismRag:ParserHost:MonitorInterval` | a duration, `[d.]hh:mm:ss` | `00:00:00.2000000` | How often the time and memory of a running operation are checked. |
| `PrismRag:ParserHost:Plugins:*` | a list of text | none | The plugins the child loads. Empty, the default, takes those that registered a parser that runs in the parser host or a layout analyser, with the plugins they require. |
| `PrismRag:ParserHost:PoisonMemory` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an input that crashed a child is remembered, so that a second crash on it is final. |
| `PrismRag:ParserHost:PoolSize` | a whole number | `2` | The most child processes at a time: the parses and page analyses that can run at once. |
| `PrismRag:ParserHost:RecycleAfterDocuments` | a whole number | `50` | The operations a child runs before it is replaced by a fresh one. |
| `PrismRag:ParserHost:StartTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a child may take to start and announce itself. |
| `PrismRag:ParserHost:TemporaryDirectory` | text | none | The folder the private folders of the operations are made in. Null, the default, takes the temporary folder of the system. |
| `PrismRag:ParserHost:TimeLimit` | a duration, `[d.]hh:mm:ss` | `00:10:00` | The longest one operation may take before its process is killed. |

## `PrismRag:Platform`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Platform:Export:DownloadLifetime` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an export's download works once it is ready. |
| `PrismRag:Platform:Retention:Interval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | The time between two passes. |

## `PrismRag:Plugins:BlobStore`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:BlobStore:Options:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment (an instance or pod role). |
| `PrismRag:Plugins:BlobStore:Options:BaseUri` | a URI | none | The address of the JSON API, such as an emulator's `http://gcs:4443/storage/v1/`. Empty for Google's. |
| `PrismRag:Plugins:BlobStore:Options:BlockSizeMegabytes` | a whole number, 1 to 4000 | `8` | The size of each staged block, in MiB: the memory one upload holds. |
| `PrismRag:Plugins:BlobStore:Options:Bucket` | text, required | empty | The bucket the blobs are kept in. |
| `PrismRag:Plugins:BlobStore:Options:ChunkSizeMegabytes` | a whole number, 1 to 512 | `8` | The size of each chunk of a resumable upload, in MiB: the memory one upload holds. |
| `PrismRag:Plugins:BlobStore:Options:ConnectionString` | text | none | A connection string of the storage account. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:BlobStore:Options:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `PrismRag:Plugins:BlobStore:Options:Container` | text, required | empty | The container the blobs are kept in. |
| `PrismRag:Plugins:BlobStore:Options:CreateBucket` | `true` or `false` | `false` | Creates the bucket when it does not exist, in `ProjectId`. Off by default. |
| `PrismRag:Plugins:BlobStore:Options:CreateContainer` | `true` or `false` | `false` | Creates the container when it does not exist. Off by default: a container is normally made by its operator. |
| `PrismRag:Plugins:BlobStore:Options:CredentialsFile` | text | none | A service account key file. Empty to use the application default credentials of the environment (the workload identity or the instance's service account), which sign read URLs through the IAM API. |
| `PrismRag:Plugins:BlobStore:Options:ForcePathStyle` | `true` or `false` | none | Addresses the bucket in the path (`host/bucket/key`) instead of the host name. Most compatible servers need it; it is on whenever `ServiceUrl` is set and this is not set to false. |
| `PrismRag:Plugins:BlobStore:Options:FsyncOnWrite` | `true` or `false` | `true` | Whether a write is flushed to the disk before it counts as done, so that a power failure cannot lose a blob the caller was told was stored. On by default; off trades that for speed. |
| `PrismRag:Plugins:BlobStore:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `PrismRag:Plugins:BlobStore:Options:PartSizeMegabytes` | a whole number, 5 to 512 | `16` | The size of each part of a multipart upload, in MiB: the memory one upload holds. S3 asks for at least 5; an object of up to 10,000 parts can be written, so 16 MiB allows objects of 156 GiB. |
| `PrismRag:Plugins:BlobStore:Options:Prefix` | text | none | A prefix put before every key, so that one container can serve several deployments. |
| `PrismRag:Plugins:BlobStore:Options:ProjectId` | text | none | The project a bucket is created in. |
| `PrismRag:Plugins:BlobStore:Options:Region` | text, required | `us-east-1` | The region of the bucket, which also signs requests to a compatible server. |
| `PrismRag:Plugins:BlobStore:Options:Root` | text, required | empty | The directory the blobs are kept under. It is created when it does not exist. Every host that shares the blobs points at the same directory, on a shared volume when they run on more than one machine. |
| `PrismRag:Plugins:BlobStore:Options:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:BlobStore:Options:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `PrismRag:Plugins:BlobStore:Options:ServiceUri` | a URI | none | The blob address of the account, such as `https://account.blob.core.windows.net`, reached with the identity of the host (a managed identity, a workload identity, or the developer's sign-in) when no connection string is given. |
| `PrismRag:Plugins:BlobStore:Options:ServiceUrl` | a URI | none | The address of an S3-compatible server, such as `http://objectstore:9000`. Empty for Amazon S3 itself, which is then reached in `Region`. |
| `PrismRag:Plugins:BlobStore:Options:Unauthenticated` | `true` or `false` | `false` | Sends no credentials, for an emulator. Read URLs are then not signed. |
| `PrismRag:Plugins:BlobStore:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `BlobStore` port, by the provider name of its manifest. |

## `PrismRag:Plugins:Cache`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Cache:Options:Configuration` | text, required | `localhost:6379` | The server, in the client's configuration form, such as `valkey:6379` or `cache:6380,ssl=true`. |
| `PrismRag:Plugins:Cache:Options:KeyPrefix` | text, required | `prismrag:` | What every key the platform writes begins with, so that one server can serve several deployments. |
| `PrismRag:Plugins:Cache:Options:PasswordFile` | text | none | A file that holds the server's password, such as a mounted secret. |
| `PrismRag:Plugins:Cache:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `Cache` port, by the provider name of its manifest. |

## `PrismRag:Plugins:Catalogue:cache.redis`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:cache.redis:Configuration` | text, required | `localhost:6379` | The server, in the client's configuration form, such as `valkey:6379` or `cache:6380,ssl=true`. |
| `PrismRag:Plugins:Catalogue:cache.redis:KeyPrefix` | text, required | `prismrag:` | What every key the platform writes begins with, so that one server can serve several deployments. |
| `PrismRag:Plugins:Catalogue:cache.redis:PasswordFile` | text | none | A file that holds the server's password, such as a mounted secret. |

## `PrismRag:Plugins:Catalogue:layout.onnx`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:layout.onnx:ContainedShare` | a number, 0 to 1 | `0.9` | A region that lies this share or more inside a kept region is dropped. |
| `PrismRag:Plugins:Catalogue:layout.onnx:CpuBudget` | a whole number, 0 to 1024 | `0` | The processor threads the models may use together; 0 for every processor. |
| `PrismRag:Plugins:Catalogue:layout.onnx:IdleUnload` | a duration, `[d.]hh:mm:ss` | `00:10:00` | How long a model stays loaded without use before its sessions are released. |
| `PrismRag:Plugins:Catalogue:layout.onnx:LineConfidence` | a number, 0 to 1 | `0.5` | Recognised lines below this confidence are dropped. |
| `PrismRag:Plugins:Catalogue:layout.onnx:LineInRegion` | a number, 0 to 1 | `0.5` | A line belongs to the region that holds this share of it or more. |
| `PrismRag:Plugins:Catalogue:layout.onnx:ListItemGap` | a number, 0 to 200 | `14` | List items this many points apart or closer, sharing half their width, become one list. |
| `PrismRag:Plugins:Catalogue:layout.onnx:ModelsDirectory` | text, required | `models` | The folder the packs are installed in, one sub-folder per pack. A relative path is taken from the host's folder. |
| `PrismRag:Plugins:Catalogue:layout.onnx:Pack` | text, required | `c-balanced` | The pack to load. |
| `PrismRag:Plugins:Catalogue:layout.onnx:RegionConfidence` | a number, 0 to 1 | `0.4` | Regions below this confidence are dropped. |
| `PrismRag:Plugins:Catalogue:layout.onnx:SessionsPerModel` | a whole number, 1 to 64 | `1` | The inference sessions of each model; each runs one page at a time, and the CPU budget is divided between them. |
| `PrismRag:Plugins:Catalogue:layout.onnx:SpecificityBonus` | a number, 0 to 1 | `0.05` | How much more the score of a class other than text counts when two regions compete. |
| `PrismRag:Plugins:Catalogue:layout.onnx:SuppressionOverlap` | a number, 0 to 1 | `0.5` | Of two regions that overlap by this intersection over union or more, one stays. |
| `PrismRag:Plugins:Catalogue:layout.onnx:UseMemoryArena` | `true` or `false` | `true` | Whether ONNX Runtime keeps freed memory for the next run: faster on some machines, larger on all (finding 7 of WP-0.9). |

## `PrismRag:Plugins:Catalogue:parsing.docling`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:parsing.docling:ApiKey` | text | none | A key sent as `Authorization: Bearer`, when the service asks for one. |
| `PrismRag:Plugins:Catalogue:parsing.docling:Endpoint` | a URI | none | The address of the service; the parser is unavailable without one. |
| `PrismRag:Plugins:Catalogue:parsing.docling:Formats:*` | a list of text | `pdf`, `docx`, `pptx`, `xlsx`, `html`, `png`, `jpg`, `jpeg`, `tiff` | The formats sent to the service. |
| `PrismRag:Plugins:Catalogue:parsing.docling:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How long to wait between two polls. |
| `PrismRag:Plugins:Catalogue:parsing.docling:Protocol` | text, required | `docling-serve` | The protocol it speaks: `prismrag` or `docling-serve`. |
| `PrismRag:Plugins:Catalogue:parsing.docling:Timeout` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 02:00:00 | `00:10:00` | How long a parse may take. |

## `PrismRag:Plugins:Catalogue:parsing.document-intelligence`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:parsing.document-intelligence:ApiKey` | text | none | The key of the service, sent as `Ocp-Apim-Subscription-Key`. |
| `PrismRag:Plugins:Catalogue:parsing.document-intelligence:ApiVersion` | text, required | `2024-11-30` | The version of the service's API. |
| `PrismRag:Plugins:Catalogue:parsing.document-intelligence:Endpoint` | a URI | none | The address of the service, such as `https://example.cognitiveservices.azure.com/`; the parser is unavailable without one. |
| `PrismRag:Plugins:Catalogue:parsing.document-intelligence:Model` | text, required | `prebuilt-layout` | The analysis model. |
| `PrismRag:Plugins:Catalogue:parsing.document-intelligence:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How long to wait between two polls when the service does not say. |
| `PrismRag:Plugins:Catalogue:parsing.document-intelligence:Timeout` | a duration, `[d.]hh:mm:ss`, 00:00:05 to 02:00:00 | `00:10:00` | How long an analysis may take. |

## `PrismRag:Plugins:Catalogue:parsing.office`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:parsing.office:ConverterEndpoint` | a URI | none | The address of the converter sidecar, or null for none. The sidecar takes a `POST` of the file as `multipart/form-data` (the part `file`, named with its extension) with the query `?to=docx` (or `xlsx`, `pptx`) and answers with the converted file. |
| `PrismRag:Plugins:Catalogue:parsing.office:ConverterTimeout` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:02:00` | How long a conversion may take. |

## `PrismRag:Plugins:Catalogue:queue.azure-service-bus`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:AdministrationConnectionString` | text | none | The connection string of the namespace's management endpoint, when it differs from `ConnectionString`, as it does for the local emulator. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:ConcurrentHandlers` | a whole number, 1 to 100 | `4` | How many events one handler of a subscription handles at once. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:ConnectionString` | text | none | A connection string of the namespace. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:EventMaximumDeliveries` | a whole number, 1 to 2000 | `20` | After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:FullyQualifiedNamespace` | text | none | The namespace, such as `prismrag.servicebus.windows.net`, reached with the host's identity when no connection string is given. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:Prefix` | text, required | `prismrag` | What the names of the plugin's topics begin with, so that one namespace can serve several deployments. |
| `PrismRag:Plugins:Catalogue:queue.azure-service-bus:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the service removes it; at least five minutes. |

## `PrismRag:Plugins:Catalogue:queue.nats`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:queue.nats:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a connection to the server may take to open; a busy host's first connection can take seconds. |
| `PrismRag:Plugins:Catalogue:queue.nats:CredentialsFile` | text | none | A NATS credentials file (a user JWT and its key), instead of a user name and password. |
| `PrismRag:Plugins:Catalogue:queue.nats:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many deliveries to a subscription, an event is given up for it. |
| `PrismRag:Plugins:Catalogue:queue.nats:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:Catalogue:queue.nats:EventRetention` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an event waits for its subscriptions, at most. |
| `PrismRag:Plugins:Catalogue:queue.nats:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:Catalogue:queue.nats:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long the server waits to hear from the host that holds an event before it gives the event to another host. A host whose handler is still at work says so at a third of this, so this bounds only how long an event waits on a host that stopped answering (a crash, a network partition), not how long a handler may run. |
| `PrismRag:Plugins:Catalogue:queue.nats:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:queue.nats:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `PrismRag:Plugins:Catalogue:queue.nats:Prefix` | text, required | `prismrag` | What the plugin's subjects begin with, and, in capitals, its streams' names, so that one server can serve several deployments: `prismrag` gives the subjects `prismrag.jobs.…` and `prismrag.events` and the streams `PRISMRAG_JOBS` and `PRISMRAG_EVENTS`. |
| `PrismRag:Plugins:Catalogue:queue.nats:Replicas` | a whole number, 1 to 5 | `1` | The replicas of each stream, in a cluster. |
| `PrismRag:Plugins:Catalogue:queue.nats:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the server removes it. |
| `PrismRag:Plugins:Catalogue:queue.nats:Url` | a URI, required | `nats://localhost:4222/` | The server, such as `nats://nats:4222`. |
| `PrismRag:Plugins:Catalogue:queue.nats:Username` | text | none | A user name, with `PasswordFile`. |

## `PrismRag:Plugins:Catalogue:queue.postgres`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:queue.postgres:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator created the plugin's tables. The login needs only to read and write rows, as the application role `prismrag_app` can. |
| `PrismRag:Plugins:Catalogue:queue.postgres:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many failed deliveries to a subscription, the event is set aside for it. |
| `PrismRag:Plugins:Catalogue:queue.postgres:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:Catalogue:queue.postgres:EventRetention` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How long an event delivered to every subscription is kept, for diagnosis. |
| `PrismRag:Plugins:Catalogue:queue.postgres:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:Catalogue:queue.postgres:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a subscription's handler holds an event before another handler may take it. |
| `PrismRag:Plugins:Catalogue:queue.postgres:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `PrismRag:Plugins:Catalogue:queue.postgres:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker or a subscription waits for a notification before it looks anyway. |
| `PrismRag:Plugins:Catalogue:queue.postgres:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |

## `PrismRag:Plugins:Catalogue:queue.rabbitmq`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many deliveries to a subscription, an event is given up for it. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret, when the address has none. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:Prefetch` | a whole number, 1 to 1000 | `16` | How many events a host's handler of one subscription holds unacknowledged at once. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:Prefix` | text, required | `prismrag` | What the names of the plugin's exchanges and queues begin with, so that one broker can serve several deployments. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the broker removes its queue. |
| `PrismRag:Plugins:Catalogue:queue.rabbitmq:Url` | a URI, required | `amqp://localhost:5672/` | The broker, such as `amqp://prismrag@rabbitmq:5672/`, with the virtual host as its path. |

## `PrismRag:Plugins:Catalogue:sandbox.container`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:sandbox.container:Cpus` | a number | `1` | How many CPUs a run may use. |
| `PrismRag:Plugins:Catalogue:sandbox.container:Endpoint` | a URI | none | The Docker Engine API's address, or null for the platform's default socket or pipe. |
| `PrismRag:Plugins:Catalogue:sandbox.container:JavaScriptImage` | text | `node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb` | The image JavaScript runs in, pinned by digest. |
| `PrismRag:Plugins:Catalogue:sandbox.container:MaxFilesMb` | a whole number | `10` | The most bytes of files a run may leave, in MiB. |
| `PrismRag:Plugins:Catalogue:sandbox.container:MaxOutputKb` | a whole number | `1024` | The most standard output and standard error kept, each, in KiB. |
| `PrismRag:Plugins:Catalogue:sandbox.container:MemoryMb` | a whole number | `256` | How much memory a run may use, in MiB. |
| `PrismRag:Plugins:Catalogue:sandbox.container:Network` | text | empty | A Docker network a run that asks for the network joins; empty for none, so no run reaches the network. |
| `PrismRag:Plugins:Catalogue:sandbox.container:Processes` | a whole number | `64` | How many processes a run may have. |
| `PrismRag:Plugins:Catalogue:sandbox.container:PythonImage` | text | `python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7` | The image Python runs in, pinned by digest. |
| `PrismRag:Plugins:Catalogue:sandbox.container:TimeoutSeconds` | a whole number | `30` | How long a run may take unless its request says less. |
| `PrismRag:Plugins:Catalogue:sandbox.container:WarmPool` | a whole number | `1` | How many containers of each language are made ahead, ready to run. |

## `PrismRag:Plugins:Catalogue:sandbox.remote`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:sandbox.remote:Languages:*` | a list of text | `python`, `javascript` | The languages the executor runs. |
| `PrismRag:Plugins:Catalogue:sandbox.remote:TimeoutSeconds` | a whole number | `30` | How long a run may take unless its request says less. |
| `PrismRag:Plugins:Catalogue:sandbox.remote:Token` | text | none | The bearer token the executor expects, if any. |
| `PrismRag:Plugins:Catalogue:sandbox.remote:Url` | a URI | none | The executor's address; `POST {address}/execute` runs code. |

## `PrismRag:Plugins:Catalogue:scanning.clamd`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:scanning.clamd:ChunkBytes` | a whole number | `65536` | The size of each chunk of the stream. |
| `PrismRag:Plugins:Catalogue:scanning.clamd:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long connecting may take. |
| `PrismRag:Plugins:Catalogue:scanning.clamd:Host` | text | `localhost` | The daemon's host name or address, for TCP; ignored when `UnixSocket` is set. |
| `PrismRag:Plugins:Catalogue:scanning.clamd:MaxStreamBytes` | a whole number | `26214400` | The most bytes of one file the daemon is sent: its `StreamMaxLength`, 25 MiB by default, to be set together. A larger file is not scanned, which counts as a failure of the scanner and follows the deployment's failure mode. |
| `PrismRag:Plugins:Catalogue:scanning.clamd:Port` | a whole number | `3310` | The daemon's TCP port. |
| `PrismRag:Plugins:Catalogue:scanning.clamd:UnixSocket` | text | none | The path of the daemon's Unix socket, when it is reached by one instead of TCP. |

## `PrismRag:Plugins:Catalogue:search.azure-ai-search`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:Analyzer` | text, required | `standard.lucene` | The analyser of text fields that name no language of their own: one of the service's, such as `standard.lucene` or `en.microsoft`. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:ApiKey` | text | none | An admin API key of the service. A secret: keep it in the secret store or the environment, or use `ApiKeyFile`. Without a key, the plugin signs in with the host's Azure identity. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:ApiKeyFile` | text | none | A file that holds the API key, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:ApiVersion` | text, required | `2025-09-01` | The version of the service's REST interface. The plugin uses what every stable version since 2024-07-01 serves. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:Endpoint` | a URI, required | none | The address of the search service, such as `https://my-service.search.windows.net`. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:Exhaustive` | `true` or `false` | `false` | Whether a dense search compares every vector of the filter's records instead of walking the graph: exact, and slower on a large index. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:HnswEfConstruction` | a whole number, 100 to 1000 | `400` | The candidates considered while the vector graph is built. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:HnswEfSearch` | a whole number, 100 to 1000 | `500` | The candidates the graph considers for a search. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:HnswM` | a whole number, 4 to 10 | `4` | The HNSW links of each node of a new index's vector graph. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:IndexPrefix` | text, required | `prismrag-` | What every index name starts with, before the collection's name with its underscores as hyphens. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity to sign in with, when there is no API key. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:TokenScope` | text, required | `https://search.azure.com/.default` | The scope of the token the host's Azure identity asks for, which a sovereign cloud changes. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:VisibilityDelay` | a duration, `[d.]hh:mm:ss` | `00:00:00` | How long a write waits before it returns. The service makes what it indexed searchable within about a second; a deployment that reads its writes at once, such as the conformance kit, sets a delay. |
| `PrismRag:Plugins:Catalogue:search.azure-ai-search:WriteBatch` | a whole number, 1 to 1000 | `500` | How many records one indexing request writes; the service takes at most 1,000. |

## `PrismRag:Plugins:Catalogue:search.elasticsearch`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Endpoint` | a URI, required | `http://localhost:9200/` | The address of Elasticsearch's REST interface, port 9200 unless it was changed. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:HnswEfConstruction` | a whole number, 2 to 3200 | `100` | The candidates considered while the vector graph is built. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:HnswM` | a whole number, 2 to 512 | `16` | The HNSW links of each node of a new index's vector graph. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:IndexPrefix` | text, required | `prismrag_` | What every index name starts with, before the collection's name, so that one cluster can serve several deployments. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose text is analysed apart, as ISO 639 codes, each with Elasticsearch's built-in analyser for it (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by the standard analyser. A query is analysed in each, and matches each record in the record's own. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:NumCandidates` | a whole number, 1 to 10000 | `200` | The candidates the vector index considers on each shard, at least the neighbours a search asks for. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Password` | text | none | The password of basic authentication. `PasswordFile` is preferred, so that it is not in the environment. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:PasswordFile` | text | none | A file that holds the password, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:RefreshOnWrite` | `true` or `false` | `true` | Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Replicas` | a whole number, 0 to 16 | `1` | The replicas of each shard of a new index. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Shards` | a whole number, 1 to 1024 | `1` | The primary shards of a new index. A workspace's records lie in one of them, chosen by its id. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take; a bulk write or a deletion by filter of many records takes longest. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:Username` | text | none | The user of basic authentication, if the cluster asks for one. |
| `PrismRag:Plugins:Catalogue:search.elasticsearch:WriteBatch` | a whole number, 1 to 10000 | `500` | How many records one bulk request writes. |

## `PrismRag:Plugins:Catalogue:search.opensearch`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:search.opensearch:Endpoint` | a URI, required | `http://localhost:9200/` | The address of OpenSearch's REST interface, port 9200 unless it was changed. |
| `PrismRag:Plugins:Catalogue:search.opensearch:HnswEfConstruction` | a whole number, 2 to 3200 | `100` | The candidates considered while the vector graph is built. |
| `PrismRag:Plugins:Catalogue:search.opensearch:HnswM` | a whole number, 2 to 512 | `16` | The HNSW links of each node of a new index's vector graph. |
| `PrismRag:Plugins:Catalogue:search.opensearch:IndexPrefix` | text, required | `prismrag_` | What every index name starts with, before the collection's name, so that one cluster can serve several deployments. |
| `PrismRag:Plugins:Catalogue:search.opensearch:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose text is analysed apart, as ISO 639 codes, each with OpenSearch's built-in analyser for it (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by the standard analyser. A query is analysed in each, and matches each record in the record's own. |
| `PrismRag:Plugins:Catalogue:search.opensearch:NumCandidates` | a whole number, 1 to 10000 | `200` | The candidates the vector index considers on each shard, at least the neighbours a search asks for. |
| `PrismRag:Plugins:Catalogue:search.opensearch:Password` | text | none | The password of basic authentication. `PasswordFile` is preferred, so that it is not in the environment. |
| `PrismRag:Plugins:Catalogue:search.opensearch:PasswordFile` | text | none | A file that holds the password, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:search.opensearch:RefreshOnWrite` | `true` or `false` | `true` | Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes. |
| `PrismRag:Plugins:Catalogue:search.opensearch:Replicas` | a whole number, 0 to 16 | `1` | The replicas of each shard of a new index. |
| `PrismRag:Plugins:Catalogue:search.opensearch:Shards` | a whole number, 1 to 1024 | `1` | The primary shards of a new index. A workspace's records lie in one of them, chosen by its id. |
| `PrismRag:Plugins:Catalogue:search.opensearch:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take; a bulk write or a deletion by filter of many records takes longest. |
| `PrismRag:Plugins:Catalogue:search.opensearch:Username` | text | none | The user of basic authentication, if the cluster asks for one. |
| `PrismRag:Plugins:Catalogue:search.opensearch:WriteBatch` | a whole number, 1 to 10000 | `500` | How many records one bulk request writes. |

## `PrismRag:Plugins:Catalogue:search.postgres`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:search.postgres:ApplicationRole` | text | `prismrag_app` | The role each transaction takes, which owns no collection and so cannot get past their row-level security. Empty to stay the login's own role, for a login that is the application role. |
| `PrismRag:Plugins:Catalogue:search.postgres:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator installed the plugin's functions. The login needs only to read and write rows, as the application role can. |
| `PrismRag:Plugins:Catalogue:search.postgres:HnswEfConstruction` | a whole number, 4 to 1000 | `64` | The HNSW parameter `ef_construction` of a new collection: the candidates considered while building. |
| `PrismRag:Plugins:Catalogue:search.postgres:HnswEfSearch` | a whole number, 1 to 1000 | `100` | The HNSW parameter `ef_search`: the candidates a dense search considers. Raised to the K asked for when that is larger. |
| `PrismRag:Plugins:Catalogue:search.postgres:HnswM` | a whole number, 2 to 100 | `16` | The HNSW parameter `m` of a new collection: the links of each node. |
| `PrismRag:Plugins:Catalogue:search.postgres:Partitions` | a whole number, 1 to 256 | `8` | The number of hash partitions of a new collection. Existing collections keep theirs. |
| `PrismRag:Plugins:Catalogue:search.postgres:StatementTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a statement may run before the database stops it. |

## `PrismRag:Plugins:Catalogue:search.qdrant`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:search.qdrant:ApiKey` | text | none | The API key Qdrant asks for, if it asks for one. A secret: keep it in the secret store or the environment. |
| `PrismRag:Plugins:Catalogue:search.qdrant:Endpoint` | a URI, required | `http://localhost:6334/` | The address of Qdrant's gRPC port, 6334 unless it was changed. |
| `PrismRag:Plugins:Catalogue:search.qdrant:HnswEf` | a whole number, 1 to 1000 | `128` | The candidates a dense search considers. Raised to the K asked for when that is larger. |
| `PrismRag:Plugins:Catalogue:search.qdrant:HnswEfConstruct` | a whole number, 4 to 1000 | `100` | The HNSW parameter `ef_construct` of a new collection: the candidates considered while building. |
| `PrismRag:Plugins:Catalogue:search.qdrant:HnswM` | a whole number, 0 to 100 | `0` | The HNSW links of each node of a new collection's graph over every workspace. Zero, the default, builds none: every search names its workspace, which has a graph of its own (`PayloadM`). |
| `PrismRag:Plugins:Catalogue:search.qdrant:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose stems the lexical leg keeps apart, as ISO 639 codes. A record in one of them is analysed in it; any other record is analysed without stemming. A query is analysed once in each, and matches each record in the record's own, as the PostgreSQL store does. |
| `PrismRag:Plugins:Catalogue:search.qdrant:MaximumOrderedScan` | a whole number, 1 to 10000000 | `200000` | The most records a scan in a given order reads. Qdrant orders by one numeric field only, so the plugin reads the records of the scan and orders them itself: a scan of a document's chunks, not of a whole store. |
| `PrismRag:Plugins:Catalogue:search.qdrant:PayloadM` | a whole number, 1 to 100 | `16` | The HNSW links of each node of the graph each workspace has in a new collection. |
| `PrismRag:Plugins:Catalogue:search.qdrant:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a call to Qdrant may take. |

## `PrismRag:Plugins:Catalogue:search.vectordata`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:search.vectordata:CollectionPrefix` | text, required | `prismrag_` | What every collection's name starts with in the connector, before the platform's name. |
| `PrismRag:Plugins:Catalogue:search.vectordata:ConnectionString` | text | none | The PostgreSQL connection string of the pgvector connector. A secret: keep it in the secret store or the environment. |
| `PrismRag:Plugins:Catalogue:search.vectordata:Connector` | one of `InMemory`, `Postgres`, `Service` | `InMemory` | The connector the records are kept in. |
| `PrismRag:Plugins:Catalogue:search.vectordata:IndexKind` | one of `Flat`, `Hnsw` | `Flat` | How the connector finds the nearest vectors. |
| `PrismRag:Plugins:Catalogue:search.vectordata:MaximumCandidates` | a whole number, 1 to 100000 | `10000` | The most candidates a dense search asks the connector for. A search whose filter the plugin applies itself asks for more neighbours, four times as many each round, until enough pass or this many were read. |
| `PrismRag:Plugins:Catalogue:search.vectordata:MaximumScopeRead` | a whole number, 1 to 10000000 | `200000` | The most records an ordered scan, a count by value or a patch reads. The connector cannot order by a field of the platform's, so the plugin reads the records of the scope and orders them itself: a document's chunks, not a whole store. |
| `PrismRag:Plugins:Catalogue:search.vectordata:ReadBatch` | a whole number, 1 to 10000 | `1000` | How many records the plugin reads from the connector at a time while it scans a scope. |
| `PrismRag:Plugins:Catalogue:search.vectordata:ServiceKey` | text | none | The key of the `VectorStore` service the deployment registered, or null for the one registered without a key. |

## `PrismRag:Plugins:Catalogue:secrets.aws`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:secrets.aws:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment. |
| `PrismRag:Plugins:Catalogue:secrets.aws:ForceDeleteWithoutRecovery` | `true` or `false` | `false` | Whether a deleted secret is removed at once. Off by default: Secrets Manager keeps it for its recovery window (`RecoveryWindowDays`), during which it cannot be read. |
| `PrismRag:Plugins:Catalogue:secrets.aws:KeyId` | text, required | empty | The KMS key that makes and wraps the data keys: its id, ARN or alias (`alias/…`). |
| `PrismRag:Plugins:Catalogue:secrets.aws:RecoveryWindowDays` | a whole number, 7 to 30 | `7` | How many days a deleted secret can be restored, when it is not removed at once. |
| `PrismRag:Plugins:Catalogue:secrets.aws:Region` | text, required | `us-east-1` | The region of the key and the secrets. |
| `PrismRag:Plugins:Catalogue:secrets.aws:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:Catalogue:secrets.aws:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:secrets.aws:ServiceUrl` | a URI | none | The address of a compatible endpoint for both services, such as a local emulator; empty for AWS itself. |

## `PrismRag:Plugins:Catalogue:secrets.azure-key-vault`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:secrets.azure-key-vault:ApiVersion` | text | none | The version of Key Vault's interface to call, such as `7.6`, for a vault that does not yet serve the newest one (a sovereign cloud, Azure Stack Hub); empty for the newest the client knows. |
| `PrismRag:Plugins:Catalogue:secrets.azure-key-vault:KeyName` | text, required | `prismrag-secrets` | The RSA key that wraps the data keys. The plugin creates it when it is missing, if it may. |
| `PrismRag:Plugins:Catalogue:secrets.azure-key-vault:KeySize` | a whole number, 2048 to 4096 | `3072` | The size of a new version of the key, in bits. |
| `PrismRag:Plugins:Catalogue:secrets.azure-key-vault:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity; empty for the host's default identity. |
| `PrismRag:Plugins:Catalogue:secrets.azure-key-vault:PurgeOnDelete` | `true` or `false` | `false` | Whether a deleted secret is also purged, so that nothing of it is kept for the vault's retention period. Needs the purge permission. |
| `PrismRag:Plugins:Catalogue:secrets.azure-key-vault:VaultUri` | a URI, required | none | The address of the vault, such as `https://my-vault.vault.azure.net/`. |

## `PrismRag:Plugins:Catalogue:secrets.dataprotection`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:secrets.dataprotection:CertificatePassword` | text | none | The password of the certificate file, if it has one. |
| `PrismRag:Plugins:Catalogue:secrets.dataprotection:CertificatePath` | text | none | The certificate file (PKCS #12) for `Certificate`. |
| `PrismRag:Plugins:Catalogue:secrets.dataprotection:ConnectionString` | text, required | empty | The platform's database, whose migrator created the plugin's tables. The login needs only to read and write rows. |
| `PrismRag:Plugins:Catalogue:secrets.dataprotection:Key` | text | none | The key-encryption key for `Key`: 32 bytes, base64-encoded. Supplied from the environment, never stored in the database. |
| `PrismRag:Plugins:Catalogue:secrets.dataprotection:KeyEncryption` | one of `None`, `Key`, `Certificate` | `None` | What protects the key ring. Production refuses `None`. |
| `PrismRag:Plugins:Catalogue:secrets.dataprotection:KeyLifetime` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a key of the ring is used for new secrets before a new one takes over. Old keys stay to read old secrets. |

## `PrismRag:Plugins:Catalogue:secrets.vault`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:secrets.vault:Address` | a URI, required | `http://localhost:8200/` | The address of Vault, such as `https://vault.internal:8200`. |
| `PrismRag:Plugins:Catalogue:secrets.vault:KvMount` | text, required | `secret` | Where the KV version 2 engine that keeps the entries is mounted. |
| `PrismRag:Plugins:Catalogue:secrets.vault:KvPath` | text, required | `prismrag` | The folder of the KV engine the entries are kept in. |
| `PrismRag:Plugins:Catalogue:secrets.vault:Namespace` | text | none | The Vault namespace, for Vault Enterprise or OpenBao namespaces; empty for none. |
| `PrismRag:Plugins:Catalogue:secrets.vault:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a call to Vault may take. |
| `PrismRag:Plugins:Catalogue:secrets.vault:Token` | text | none | The token the plugin calls Vault with. `TokenFile` is preferred: an agent keeps a file's token renewed. |
| `PrismRag:Plugins:Catalogue:secrets.vault:TokenFile` | text | none | A file that holds the token, read before every call, such as the sink of a Vault agent. |
| `PrismRag:Plugins:Catalogue:secrets.vault:TransitKey` | text, required | `prismrag-secrets` | The transit key that wraps the data keys. The plugin creates it when it is missing, if its policy allows. |
| `PrismRag:Plugins:Catalogue:secrets.vault:TransitMount` | text, required | `transit` | Where the transit engine is mounted. |

## `PrismRag:Plugins:Catalogue:storage.azure-blob`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:storage.azure-blob:BlockSizeMegabytes` | a whole number, 1 to 4000 | `8` | The size of each staged block, in MiB: the memory one upload holds. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:ConnectionString` | text | none | A connection string of the storage account. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:Container` | text, required | empty | The container the blobs are kept in. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:CreateContainer` | `true` or `false` | `false` | Creates the container when it does not exist. Off by default: a container is normally made by its operator. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:Prefix` | text | none | A prefix put before every key, so that one container can serve several deployments. |
| `PrismRag:Plugins:Catalogue:storage.azure-blob:ServiceUri` | a URI | none | The blob address of the account, such as `https://account.blob.core.windows.net`, reached with the identity of the host (a managed identity, a workload identity, or the developer's sign-in) when no connection string is given. |

## `PrismRag:Plugins:Catalogue:storage.filesystem`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:storage.filesystem:FsyncOnWrite` | `true` or `false` | `true` | Whether a write is flushed to the disk before it counts as done, so that a power failure cannot lose a blob the caller was told was stored. On by default; off trades that for speed. |
| `PrismRag:Plugins:Catalogue:storage.filesystem:Root` | text, required | empty | The directory the blobs are kept under. It is created when it does not exist. Every host that shares the blobs points at the same directory, on a shared volume when they run on more than one machine. |

## `PrismRag:Plugins:Catalogue:storage.gcs`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:storage.gcs:BaseUri` | a URI | none | The address of the JSON API, such as an emulator's `http://gcs:4443/storage/v1/`. Empty for Google's. |
| `PrismRag:Plugins:Catalogue:storage.gcs:Bucket` | text, required | empty | The bucket the blobs are kept in. |
| `PrismRag:Plugins:Catalogue:storage.gcs:ChunkSizeMegabytes` | a whole number, 1 to 512 | `8` | The size of each chunk of a resumable upload, in MiB: the memory one upload holds. |
| `PrismRag:Plugins:Catalogue:storage.gcs:CreateBucket` | `true` or `false` | `false` | Creates the bucket when it does not exist, in `ProjectId`. Off by default. |
| `PrismRag:Plugins:Catalogue:storage.gcs:CredentialsFile` | text | none | A service account key file. Empty to use the application default credentials of the environment (the workload identity or the instance's service account), which sign read URLs through the IAM API. |
| `PrismRag:Plugins:Catalogue:storage.gcs:Prefix` | text | none | A prefix put before every key, so that one bucket can serve several deployments. |
| `PrismRag:Plugins:Catalogue:storage.gcs:ProjectId` | text | none | The project a bucket is created in. |
| `PrismRag:Plugins:Catalogue:storage.gcs:Unauthenticated` | `true` or `false` | `false` | Sends no credentials, for an emulator. Read URLs are then not signed. |

## `PrismRag:Plugins:Catalogue:storage.s3`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:storage.s3:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment (an instance or pod role). |
| `PrismRag:Plugins:Catalogue:storage.s3:Bucket` | text, required | empty | The bucket the blobs are kept in. |
| `PrismRag:Plugins:Catalogue:storage.s3:CreateBucket` | `true` or `false` | `false` | Creates the bucket at start-up when it does not exist. Off by default: a bucket is normally made by its operator. |
| `PrismRag:Plugins:Catalogue:storage.s3:ForcePathStyle` | `true` or `false` | none | Addresses the bucket in the path (`host/bucket/key`) instead of the host name. Most compatible servers need it; it is on whenever `ServiceUrl` is set and this is not set to false. |
| `PrismRag:Plugins:Catalogue:storage.s3:PartSizeMegabytes` | a whole number, 5 to 512 | `16` | The size of each part of a multipart upload, in MiB: the memory one upload holds. S3 asks for at least 5; an object of up to 10,000 parts can be written, so 16 MiB allows objects of 156 GiB. |
| `PrismRag:Plugins:Catalogue:storage.s3:Prefix` | text | none | A prefix put before every key, so that one bucket can serve several deployments. |
| `PrismRag:Plugins:Catalogue:storage.s3:Region` | text, required | `us-east-1` | The region of the bucket, which also signs requests to a compatible server. |
| `PrismRag:Plugins:Catalogue:storage.s3:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:Catalogue:storage.s3:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `PrismRag:Plugins:Catalogue:storage.s3:ServiceUrl` | a URI | none | The address of an S3-compatible server, such as `http://objectstore:9000`. Empty for Amazon S3 itself, which is then reached in `Region`. |

## `PrismRag:Plugins:Catalogue:websearch.brave`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:websearch.brave:Endpoint` | a URI | `https://api.search.brave.com/res/v1/` | The address of the Brave Search API. |
| `PrismRag:Plugins:Catalogue:websearch.brave:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a search may take. |

## `PrismRag:Plugins:Catalogue:websearch.searxng`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:websearch.searxng:Endpoint` | a URI | none | The address of the SearXNG instance; searches fail until it is set. |
| `PrismRag:Plugins:Catalogue:websearch.searxng:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a search may take. |

## `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:ApplicationRole` | text | none | The role the stores' sessions take, so that the row-level policies apply; empty for the platform's. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:ApprovalSweepInterval` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:00:30` | How often Prism Workflow's sweeper applies the expiry of approvals set by policy. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:ClaimBatchSize` | a whole number, 1 to 1000 | `10` | How many instances one claim of the dispatcher takes at most. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:ConnectionString` | text | none | The database of Prism Workflow's stores: the platform's own, whose migrator created the schema `prism_workflow`. Empty, the default, for the platform's connection string. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:InstanceInterface` | `true` or `false` | `false` | Whether Prism Workflow's own instance interface is mapped under `/internal/prism-workflow` (FR-EXT-010): read only, for platform administrators, so that a run is found by its run id (the instance's correlation id) beside the instances of Prism Workflow's other hosts. Off by default. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:LeaseDuration` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:01:00` | How long a lease lasts; it is renewed at a third of that. A replica that died is taken over after it. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:MaximumConcurrentRuns` | a whole number, 1 to 10000 | `100` | How many runs one replica executes at once. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:ObserveInterval` | a duration, `[d.]hh:mm:ss`, 00:00:00.010 to 00:01:00 | `00:00:00.2500000` | How often an observer reads a run's events that another replica stores; this replica's wake it at once. |
| `PrismRag:Plugins:Catalogue:workflowhost.prismworkflow:Replica` | text | none | The replica's name, as its leases carry it; the machine and process when empty. |

## `PrismRag:Plugins:Catalogue:workflowhost.inprocess`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Catalogue:workflowhost.inprocess:LeaseDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a lease lasts without renewal; a replica renews it at a third of that, and looks for runs to take at half of it. |
| `PrismRag:Plugins:Catalogue:workflowhost.inprocess:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How often an observer reads again when no notification woke it. Real time, not the host's clock. |
| `PrismRag:Plugins:Catalogue:workflowhost.inprocess:Replica` | text | none | The name of the replica, unique among the replicas; the machine and the process unless set. |
| `PrismRag:Plugins:Catalogue:workflowhost.inprocess:SegmentTimeLimit` | a duration, `[d.]hh:mm:ss` | `00:30:00` | The longest one execution segment may run, on the host's clock (design document 04, section 6.6): a run still executing then fails with `TimeLimitCode`. A suspension ends a segment, and a reply starts another. |
| `PrismRag:Plugins:Catalogue:workflowhost.inprocess:SweepBatch` | a whole number | `20` | How many runs one look takes at most. |

## `PrismRag:Plugins:EventBus`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:EventBus:Options:AdministrationConnectionString` | text | none | The connection string of the namespace's management endpoint, when it differs from `ConnectionString`, as it does for the local emulator. |
| `PrismRag:Plugins:EventBus:Options:ConcurrentHandlers` | a whole number, 1 to 100 | `4` | How many events one handler of a subscription handles at once. |
| `PrismRag:Plugins:EventBus:Options:ConnectionString` | text | none | A connection string of the namespace. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:EventBus:Options:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `PrismRag:Plugins:EventBus:Options:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a connection to the server may take to open; a busy host's first connection can take seconds. |
| `PrismRag:Plugins:EventBus:Options:CredentialsFile` | text | none | A NATS credentials file (a user JWT and its key), instead of a user name and password. |
| `PrismRag:Plugins:EventBus:Options:EventMaximumDeliveries` | a whole number, 1 to 2000 | `20` | After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten. |
| `PrismRag:Plugins:EventBus:Options:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:EventBus:Options:EventRetention` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an event waits for its subscriptions, at most. |
| `PrismRag:Plugins:EventBus:Options:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:EventBus:Options:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs. |
| `PrismRag:Plugins:EventBus:Options:FullyQualifiedNamespace` | text | none | The namespace, such as `prismrag.servicebus.windows.net`, reached with the host's identity when no connection string is given. |
| `PrismRag:Plugins:EventBus:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `PrismRag:Plugins:EventBus:Options:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `PrismRag:Plugins:EventBus:Options:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret. |
| `PrismRag:Plugins:EventBus:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `PrismRag:Plugins:EventBus:Options:Prefetch` | a whole number, 1 to 1000 | `16` | How many events a host's handler of one subscription holds unacknowledged at once. |
| `PrismRag:Plugins:EventBus:Options:Prefix` | text, required | `prismrag` | What the names of the plugin's topics begin with, so that one namespace can serve several deployments. |
| `PrismRag:Plugins:EventBus:Options:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |
| `PrismRag:Plugins:EventBus:Options:Replicas` | a whole number, 1 to 5 | `1` | The replicas of each stream, in a cluster. |
| `PrismRag:Plugins:EventBus:Options:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the service removes it; at least five minutes. |
| `PrismRag:Plugins:EventBus:Options:Url` | a URI, required | `nats://localhost:4222/` | The server, such as `nats://nats:4222`. |
| `PrismRag:Plugins:EventBus:Options:Username` | text | none | A user name, with `PasswordFile`. |
| `PrismRag:Plugins:EventBus:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `EventBus` port, by the provider name of its manifest. |

## `PrismRag:Plugins:JobQueue`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:JobQueue:Options:AdministrationConnectionString` | text | none | The connection string of the namespace's management endpoint, when it differs from `ConnectionString`, as it does for the local emulator. |
| `PrismRag:Plugins:JobQueue:Options:ConcurrentHandlers` | a whole number, 1 to 100 | `4` | How many events one handler of a subscription handles at once. |
| `PrismRag:Plugins:JobQueue:Options:ConnectionString` | text | none | A connection string of the namespace. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:JobQueue:Options:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `PrismRag:Plugins:JobQueue:Options:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a connection to the server may take to open; a busy host's first connection can take seconds. |
| `PrismRag:Plugins:JobQueue:Options:CredentialsFile` | text | none | A NATS credentials file (a user JWT and its key), instead of a user name and password. |
| `PrismRag:Plugins:JobQueue:Options:EventMaximumDeliveries` | a whole number, 1 to 2000 | `20` | After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten. |
| `PrismRag:Plugins:JobQueue:Options:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:JobQueue:Options:EventRetention` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an event waits for its subscriptions, at most. |
| `PrismRag:Plugins:JobQueue:Options:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:JobQueue:Options:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs. |
| `PrismRag:Plugins:JobQueue:Options:FullyQualifiedNamespace` | text | none | The namespace, such as `prismrag.servicebus.windows.net`, reached with the host's identity when no connection string is given. |
| `PrismRag:Plugins:JobQueue:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `PrismRag:Plugins:JobQueue:Options:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `PrismRag:Plugins:JobQueue:Options:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret. |
| `PrismRag:Plugins:JobQueue:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `PrismRag:Plugins:JobQueue:Options:Prefetch` | a whole number, 1 to 1000 | `16` | How many events a host's handler of one subscription holds unacknowledged at once. |
| `PrismRag:Plugins:JobQueue:Options:Prefix` | text, required | `prismrag` | What the names of the plugin's topics begin with, so that one namespace can serve several deployments. |
| `PrismRag:Plugins:JobQueue:Options:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |
| `PrismRag:Plugins:JobQueue:Options:Replicas` | a whole number, 1 to 5 | `1` | The replicas of each stream, in a cluster. |
| `PrismRag:Plugins:JobQueue:Options:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the service removes it; at least five minutes. |
| `PrismRag:Plugins:JobQueue:Options:Url` | a URI, required | `nats://localhost:4222/` | The server, such as `nats://nats:4222`. |
| `PrismRag:Plugins:JobQueue:Options:Username` | text | none | A user name, with `PasswordFile`. |
| `PrismRag:Plugins:JobQueue:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `JobQueue` port, by the provider name of its manifest. |

## `PrismRag:Plugins:Leases`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Leases:Options:Configuration` | text, required | `localhost:6379` | The server, in the client's configuration form, such as `valkey:6379` or `cache:6380,ssl=true`. |
| `PrismRag:Plugins:Leases:Options:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator created the plugin's tables. The login needs only to read and write rows, as the application role `prismrag_app` can. |
| `PrismRag:Plugins:Leases:Options:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many failed deliveries to a subscription, the event is set aside for it. |
| `PrismRag:Plugins:Leases:Options:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `PrismRag:Plugins:Leases:Options:EventRetention` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How long an event delivered to every subscription is kept, for diagnosis. |
| `PrismRag:Plugins:Leases:Options:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `PrismRag:Plugins:Leases:Options:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a subscription's handler holds an event before another handler may take it. |
| `PrismRag:Plugins:Leases:Options:KeyPrefix` | text, required | `prismrag:` | What every key the platform writes begins with, so that one server can serve several deployments. |
| `PrismRag:Plugins:Leases:Options:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `PrismRag:Plugins:Leases:Options:PasswordFile` | text | none | A file that holds the server's password, such as a mounted secret. |
| `PrismRag:Plugins:Leases:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker or a subscription waits for a notification before it looks anyway. |
| `PrismRag:Plugins:Leases:Options:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |
| `PrismRag:Plugins:Leases:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `Leases` port, by the provider name of its manifest. |

## `PrismRag:Plugins:Load`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Load:AllowList` | a list of text | none | The SHA-256 hashes, in hexadecimal, of the plugin assemblies that may be loaded dynamically. |
| `PrismRag:Plugins:Load:AllowList:*` | a list of text | none | The SHA-256 hashes, in hexadecimal, of the plugin assemblies that may be loaded dynamically. |
| `PrismRag:Plugins:Load:DynamicDirectory` | text | none | The folder dynamically loaded plugins are read from, one sub-folder per plugin id. Null, the default, switches dynamic loading off. A relative path is taken from the content root of the host. |
| `PrismRag:Plugins:Load:Enabled` | a list of text | none | The ids of the plugins to load. A plugin that is present but not listed stays disabled. |
| `PrismRag:Plugins:Load:Enabled:*` | a list of text | none | The ids of the plugins to load. A plugin that is present but not listed stays disabled. |

## `PrismRag:Plugins:Sandbox`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:Sandbox:Options:Cpus` | a number | `1` | How many CPUs a run may use. |
| `PrismRag:Plugins:Sandbox:Options:Endpoint` | a URI | none | The Docker Engine API's address, or null for the platform's default socket or pipe. |
| `PrismRag:Plugins:Sandbox:Options:JavaScriptImage` | text | `node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb` | The image JavaScript runs in, pinned by digest. |
| `PrismRag:Plugins:Sandbox:Options:Languages:*` | a list of text | `python`, `javascript` | The languages the executor runs. |
| `PrismRag:Plugins:Sandbox:Options:MaxFilesMb` | a whole number | `10` | The most bytes of files a run may leave, in MiB. |
| `PrismRag:Plugins:Sandbox:Options:MaxOutputKb` | a whole number | `1024` | The most standard output and standard error kept, each, in KiB. |
| `PrismRag:Plugins:Sandbox:Options:MemoryMb` | a whole number | `256` | How much memory a run may use, in MiB. |
| `PrismRag:Plugins:Sandbox:Options:Network` | text | empty | A Docker network a run that asks for the network joins; empty for none, so no run reaches the network. |
| `PrismRag:Plugins:Sandbox:Options:Processes` | a whole number | `64` | How many processes a run may have. |
| `PrismRag:Plugins:Sandbox:Options:PythonImage` | text | `python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7` | The image Python runs in, pinned by digest. |
| `PrismRag:Plugins:Sandbox:Options:TimeoutSeconds` | a whole number | `30` | How long a run may take unless its request says less. |
| `PrismRag:Plugins:Sandbox:Options:Token` | text | none | The bearer token the executor expects, if any. |
| `PrismRag:Plugins:Sandbox:Options:Url` | a URI | none | The executor's address; `POST {address}/execute` runs code. |
| `PrismRag:Plugins:Sandbox:Options:WarmPool` | a whole number | `1` | How many containers of each language are made ahead, ready to run. |
| `PrismRag:Plugins:Sandbox:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `Sandbox` port, by the provider name of its manifest. |

## `PrismRag:Plugins:SearchIndex`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:SearchIndex:Options:Analyzer` | text, required | `standard.lucene` | The analyser of text fields that name no language of their own: one of the service's, such as `standard.lucene` or `en.microsoft`. |
| `PrismRag:Plugins:SearchIndex:Options:ApiKey` | text | none | An admin API key of the service. A secret: keep it in the secret store or the environment, or use `ApiKeyFile`. Without a key, the plugin signs in with the host's Azure identity. |
| `PrismRag:Plugins:SearchIndex:Options:ApiKeyFile` | text | none | A file that holds the API key, such as a mounted secret. |
| `PrismRag:Plugins:SearchIndex:Options:ApiVersion` | text, required | `2025-09-01` | The version of the service's REST interface. The plugin uses what every stable version since 2024-07-01 serves. |
| `PrismRag:Plugins:SearchIndex:Options:ApplicationRole` | text | `prismrag_app` | The role each transaction takes, which owns no collection and so cannot get past their row-level security. Empty to stay the login's own role, for a login that is the application role. |
| `PrismRag:Plugins:SearchIndex:Options:CollectionPrefix` | text, required | `prismrag_` | What every collection's name starts with in the connector, before the platform's name. |
| `PrismRag:Plugins:SearchIndex:Options:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator installed the plugin's functions. The login needs only to read and write rows, as the application role can. |
| `PrismRag:Plugins:SearchIndex:Options:Connector` | one of `InMemory`, `Postgres`, `Service` | `InMemory` | The connector the records are kept in. |
| `PrismRag:Plugins:SearchIndex:Options:Endpoint` | a URI, required | none | The address of the search service, such as `https://my-service.search.windows.net`. |
| `PrismRag:Plugins:SearchIndex:Options:Exhaustive` | `true` or `false` | `false` | Whether a dense search compares every vector of the filter's records instead of walking the graph: exact, and slower on a large index. |
| `PrismRag:Plugins:SearchIndex:Options:HnswEf` | a whole number, 1 to 1000 | `128` | The candidates a dense search considers. Raised to the K asked for when that is larger. |
| `PrismRag:Plugins:SearchIndex:Options:HnswEfConstruct` | a whole number, 4 to 1000 | `100` | The HNSW parameter `ef_construct` of a new collection: the candidates considered while building. |
| `PrismRag:Plugins:SearchIndex:Options:HnswEfConstruction` | a whole number, 100 to 1000 | `400` | The candidates considered while the vector graph is built. |
| `PrismRag:Plugins:SearchIndex:Options:HnswEfSearch` | a whole number, 100 to 1000 | `500` | The candidates the graph considers for a search. |
| `PrismRag:Plugins:SearchIndex:Options:HnswM` | a whole number, 4 to 10 | `4` | The HNSW links of each node of a new index's vector graph. |
| `PrismRag:Plugins:SearchIndex:Options:IndexKind` | one of `Flat`, `Hnsw` | `Flat` | How the connector finds the nearest vectors. |
| `PrismRag:Plugins:SearchIndex:Options:IndexPrefix` | text, required | `prismrag-` | What every index name starts with, before the collection's name with its underscores as hyphens. |
| `PrismRag:Plugins:SearchIndex:Options:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose text is analysed apart, as ISO 639 codes, each with Elasticsearch's built-in analyser for it (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by the standard analyser. A query is analysed in each, and matches each record in the record's own. |
| `PrismRag:Plugins:SearchIndex:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity to sign in with, when there is no API key. |
| `PrismRag:Plugins:SearchIndex:Options:MaximumCandidates` | a whole number, 1 to 100000 | `10000` | The most candidates a dense search asks the connector for. A search whose filter the plugin applies itself asks for more neighbours, four times as many each round, until enough pass or this many were read. |
| `PrismRag:Plugins:SearchIndex:Options:MaximumOrderedScan` | a whole number, 1 to 10000000 | `200000` | The most records a scan in a given order reads. Qdrant orders by one numeric field only, so the plugin reads the records of the scan and orders them itself: a scan of a document's chunks, not of a whole store. |
| `PrismRag:Plugins:SearchIndex:Options:MaximumScopeRead` | a whole number, 1 to 10000000 | `200000` | The most records an ordered scan, a count by value or a patch reads. The connector cannot order by a field of the platform's, so the plugin reads the records of the scope and orders them itself: a document's chunks, not a whole store. |
| `PrismRag:Plugins:SearchIndex:Options:NumCandidates` | a whole number, 1 to 10000 | `200` | The candidates the vector index considers on each shard, at least the neighbours a search asks for. |
| `PrismRag:Plugins:SearchIndex:Options:Partitions` | a whole number, 1 to 256 | `8` | The number of hash partitions of a new collection. Existing collections keep theirs. |
| `PrismRag:Plugins:SearchIndex:Options:Password` | text | none | The password of basic authentication. `PasswordFile` is preferred, so that it is not in the environment. |
| `PrismRag:Plugins:SearchIndex:Options:PasswordFile` | text | none | A file that holds the password, such as a mounted secret. |
| `PrismRag:Plugins:SearchIndex:Options:PayloadM` | a whole number, 1 to 100 | `16` | The HNSW links of each node of the graph each workspace has in a new collection. |
| `PrismRag:Plugins:SearchIndex:Options:ReadBatch` | a whole number, 1 to 10000 | `1000` | How many records the plugin reads from the connector at a time while it scans a scope. |
| `PrismRag:Plugins:SearchIndex:Options:RefreshOnWrite` | `true` or `false` | `true` | Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes. |
| `PrismRag:Plugins:SearchIndex:Options:Replicas` | a whole number, 0 to 16 | `1` | The replicas of each shard of a new index. |
| `PrismRag:Plugins:SearchIndex:Options:ServiceKey` | text | none | The key of the `VectorStore` service the deployment registered, or null for the one registered without a key. |
| `PrismRag:Plugins:SearchIndex:Options:Shards` | a whole number, 1 to 1024 | `1` | The primary shards of a new index. A workspace's records lie in one of them, chosen by its id. |
| `PrismRag:Plugins:SearchIndex:Options:StatementTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a statement may run before the database stops it. |
| `PrismRag:Plugins:SearchIndex:Options:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take. |
| `PrismRag:Plugins:SearchIndex:Options:TokenScope` | text, required | `https://search.azure.com/.default` | The scope of the token the host's Azure identity asks for, which a sovereign cloud changes. |
| `PrismRag:Plugins:SearchIndex:Options:Username` | text | none | The user of basic authentication, if the cluster asks for one. |
| `PrismRag:Plugins:SearchIndex:Options:VisibilityDelay` | a duration, `[d.]hh:mm:ss` | `00:00:00` | How long a write waits before it returns. The service makes what it indexed searchable within about a second; a deployment that reads its writes at once, such as the conformance kit, sets a delay. |
| `PrismRag:Plugins:SearchIndex:Options:WriteBatch` | a whole number, 1 to 1000 | `500` | How many records one indexing request writes; the service takes at most 1,000. |
| `PrismRag:Plugins:SearchIndex:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `SearchIndex` port, by the provider name of its manifest. |

## `PrismRag:Plugins:SecretStore`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:SecretStore:Options:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment. |
| `PrismRag:Plugins:SecretStore:Options:Address` | a URI, required | `http://localhost:8200/` | The address of Vault, such as `https://vault.internal:8200`. |
| `PrismRag:Plugins:SecretStore:Options:ApiVersion` | text | none | The version of Key Vault's interface to call, such as `7.6`, for a vault that does not yet serve the newest one (a sovereign cloud, Azure Stack Hub); empty for the newest the client knows. |
| `PrismRag:Plugins:SecretStore:Options:CertificatePassword` | text | none | The password of the certificate file, if it has one. |
| `PrismRag:Plugins:SecretStore:Options:CertificatePath` | text | none | The certificate file (PKCS #12) for `Certificate`. |
| `PrismRag:Plugins:SecretStore:Options:ConnectionString` | text, required | empty | The platform's database, whose migrator created the plugin's tables. The login needs only to read and write rows. |
| `PrismRag:Plugins:SecretStore:Options:ForceDeleteWithoutRecovery` | `true` or `false` | `false` | Whether a deleted secret is removed at once. Off by default: Secrets Manager keeps it for its recovery window (`RecoveryWindowDays`), during which it cannot be read. |
| `PrismRag:Plugins:SecretStore:Options:Key` | text | none | The key-encryption key for `Key`: 32 bytes, base64-encoded. Supplied from the environment, never stored in the database. |
| `PrismRag:Plugins:SecretStore:Options:KeyEncryption` | one of `None`, `Key`, `Certificate` | `None` | What protects the key ring. Production refuses `None`. |
| `PrismRag:Plugins:SecretStore:Options:KeyId` | text, required | empty | The KMS key that makes and wraps the data keys: its id, ARN or alias (`alias/…`). |
| `PrismRag:Plugins:SecretStore:Options:KeyLifetime` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a key of the ring is used for new secrets before a new one takes over. Old keys stay to read old secrets. |
| `PrismRag:Plugins:SecretStore:Options:KeyName` | text, required | `prismrag-secrets` | The RSA key that wraps the data keys. The plugin creates it when it is missing, if it may. |
| `PrismRag:Plugins:SecretStore:Options:KeySize` | a whole number, 2048 to 4096 | `3072` | The size of a new version of the key, in bits. |
| `PrismRag:Plugins:SecretStore:Options:KvMount` | text, required | `secret` | Where the KV version 2 engine that keeps the entries is mounted. |
| `PrismRag:Plugins:SecretStore:Options:KvPath` | text, required | `prismrag` | The folder of the KV engine the entries are kept in. |
| `PrismRag:Plugins:SecretStore:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity; empty for the host's default identity. |
| `PrismRag:Plugins:SecretStore:Options:Namespace` | text | none | The Vault namespace, for Vault Enterprise or OpenBao namespaces; empty for none. |
| `PrismRag:Plugins:SecretStore:Options:PurgeOnDelete` | `true` or `false` | `false` | Whether a deleted secret is also purged, so that nothing of it is kept for the vault's retention period. Needs the purge permission. |
| `PrismRag:Plugins:SecretStore:Options:RecoveryWindowDays` | a whole number, 7 to 30 | `7` | How many days a deleted secret can be restored, when it is not removed at once. |
| `PrismRag:Plugins:SecretStore:Options:Region` | text, required | `us-east-1` | The region of the key and the secrets. |
| `PrismRag:Plugins:SecretStore:Options:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `PrismRag:Plugins:SecretStore:Options:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `PrismRag:Plugins:SecretStore:Options:ServiceUrl` | a URI | none | The address of a compatible endpoint for both services, such as a local emulator; empty for AWS itself. |
| `PrismRag:Plugins:SecretStore:Options:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a call to Vault may take. |
| `PrismRag:Plugins:SecretStore:Options:Token` | text | none | The token the plugin calls Vault with. `TokenFile` is preferred: an agent keeps a file's token renewed. |
| `PrismRag:Plugins:SecretStore:Options:TokenFile` | text | none | A file that holds the token, read before every call, such as the sink of a Vault agent. |
| `PrismRag:Plugins:SecretStore:Options:TransitKey` | text, required | `prismrag-secrets` | The transit key that wraps the data keys. The plugin creates it when it is missing, if its policy allows. |
| `PrismRag:Plugins:SecretStore:Options:TransitMount` | text, required | `transit` | Where the transit engine is mounted. |
| `PrismRag:Plugins:SecretStore:Options:VaultUri` | a URI, required | none | The address of the vault, such as `https://my-vault.vault.azure.net/`. |
| `PrismRag:Plugins:SecretStore:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `SecretStore` port, by the provider name of its manifest. |

## `PrismRag:Plugins:UsageSink`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:UsageSink:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `UsageSink` port, by the provider name of its manifest. |

## `PrismRag:Plugins:WorkflowHost`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Plugins:WorkflowHost:Options:ApplicationRole` | text | none | The role the stores' sessions take, so that the row-level policies apply; empty for the platform's. |
| `PrismRag:Plugins:WorkflowHost:Options:ApprovalSweepInterval` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:00:30` | How often Prism Workflow's sweeper applies the expiry of approvals set by policy. |
| `PrismRag:Plugins:WorkflowHost:Options:ClaimBatchSize` | a whole number, 1 to 1000 | `10` | How many instances one claim of the dispatcher takes at most. |
| `PrismRag:Plugins:WorkflowHost:Options:ConnectionString` | text | none | The database of Prism Workflow's stores: the platform's own, whose migrator created the schema `prism_workflow`. Empty, the default, for the platform's connection string. |
| `PrismRag:Plugins:WorkflowHost:Options:InstanceInterface` | `true` or `false` | `false` | Whether Prism Workflow's own instance interface is mapped under `/internal/prism-workflow` (FR-EXT-010): read only, for platform administrators, so that a run is found by its run id (the instance's correlation id) beside the instances of Prism Workflow's other hosts. Off by default. |
| `PrismRag:Plugins:WorkflowHost:Options:LeaseDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a lease lasts without renewal; a replica renews it at a third of that, and looks for runs to take at half of it. |
| `PrismRag:Plugins:WorkflowHost:Options:MaximumConcurrentRuns` | a whole number, 1 to 10000 | `100` | How many runs one replica executes at once. |
| `PrismRag:Plugins:WorkflowHost:Options:ObserveInterval` | a duration, `[d.]hh:mm:ss`, 00:00:00.010 to 00:01:00 | `00:00:00.2500000` | How often an observer reads a run's events that another replica stores; this replica's wake it at once. |
| `PrismRag:Plugins:WorkflowHost:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How often an observer reads again when no notification woke it. Real time, not the host's clock. |
| `PrismRag:Plugins:WorkflowHost:Options:Replica` | text | none | The name of the replica, unique among the replicas; the machine and the process unless set. |
| `PrismRag:Plugins:WorkflowHost:Options:SegmentTimeLimit` | a duration, `[d.]hh:mm:ss` | `00:30:00` | The longest one execution segment may run, on the host's clock (design document 04, section 6.6): a run still executing then fails with `TimeLimitCode`. A suspension ends a segment, and a reply starts another. |
| `PrismRag:Plugins:WorkflowHost:Options:SweepBatch` | a whole number | `20` | How many runs one look takes at most. |
| `PrismRag:Plugins:WorkflowHost:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `WorkflowHost` port, by the provider name of its manifest. |

## `PrismRag`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:PublicUrl` | text | — | The address users reach the deployment at. |

## `PrismRag:Redaction`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Redaction:Enabled` | `true` or `false` | `false` | Whether the redactor is on. Off by default: nothing is masked. |
| `PrismRag:Redaction:Patterns:*` | a list of text | none | Patterns of the deployment's own, as .NET regular expressions by name; a match is masked as `[REDACTED:name]`. |
| `PrismRag:Redaction:PatternSets:*` | a list of text | none | The built-in pattern sets to apply, by name (`SetNames`); when none is named, the default sets: `email`, `payment-card`, `iban` and `credentials`. |
| `PrismRag:Redaction:RedactLogs` | `true` or `false` | `true` | Whether log entries are redacted too, besides what is sent to a model. |

## `PrismRag:Retrieval`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Retrieval:Analysis:CorpusIdfShare` | a number | `0.7` | The share of the corpus's inverse document frequency; the general one stands in when the store has none. |
| `PrismRag:Retrieval:Analysis:EmphasisFactor` | a number | `1.5` | The factor of a capitalised or quoted term. |
| `PrismRag:Retrieval:Analysis:FineTextBoost` | a number | `1` | The boost of a match of a fine-grained token in `text`. |
| `PrismRag:Retrieval:Analysis:GeneralIdfShare` | a number | `0.3` | The share of the general inverse document frequency in a term's weight. |
| `PrismRag:Retrieval:Analysis:IdentifierFactor` | a number | `2` | The factor of a number or an alphanumeric identifier. |
| `PrismRag:Retrieval:Analysis:KeywordsBoost` | a number | `20` | The boost of an analysed match in `keywords`. |
| `PrismRag:Retrieval:Analysis:KeywordsExactBoost` | a number | `30` | The boost of a match in `keywords`, taken whole. |
| `PrismRag:Retrieval:Analysis:MainTermBoost` | a number | `5` | The boost of the group of the main terms. |
| `PrismRag:Retrieval:Analysis:MaximumSynonymsPerTerm` | a whole number | `3` | The most synonyms a term adds. |
| `PrismRag:Retrieval:Analysis:MaximumTerms` | a whole number | `32` | The most terms a query keeps, the highest-weighted. |
| `PrismRag:Retrieval:Analysis:MinimumShouldMatch` | a number | `0.3` | The share of the terms a record must match. |
| `PrismRag:Retrieval:Analysis:PhraseBoost` | a number | `1.5` | The boost of a phrase, times the larger weight of its terms. |
| `PrismRag:Retrieval:Analysis:PhraseSlop` | a whole number | `2` | How far apart the two terms of a proximity phrase may be. |
| `PrismRag:Retrieval:Analysis:QuestionsBoost` | a number | `20` | The boost of a match in `questions`. |
| `PrismRag:Retrieval:Analysis:StopWordFactor` | a number | `0.1` | The factor of a stop word. |
| `PrismRag:Retrieval:Analysis:SynonymBoost` | a number | `0.7` | The boost of the group of the synonyms. |
| `PrismRag:Retrieval:Analysis:SynonymWeight` | a number | `0.2` | The weight of a synonym, as a share of its term's. |
| `PrismRag:Retrieval:Analysis:TextBoost` | a number | `2` | The boost of a match in `text`. |
| `PrismRag:Retrieval:Analysis:TitleBoost` | a number | `2` | The boost of a match in `title`. |
| `PrismRag:Retrieval:Citations:BestShare` | a number | `0.99` | The share of the sentence's best similarity a source must reach to be kept beside it. |
| `PrismRag:Retrieval:Citations:Decay` | a number | `0.8` | What the threshold is multiplied by after a round that attached nothing. |
| `PrismRag:Retrieval:Citations:Floor` | a number | `0.3` | The threshold a round must stay above. |
| `PrismRag:Retrieval:Citations:InitialThreshold` | a number | `0.63` | The threshold of the first round. |
| `PrismRag:Retrieval:Citations:MaximumSources` | a whole number | `4` | The most sources one sentence cites. |
| `PrismRag:Retrieval:Citations:MinimumTokens` | a whole number | `5` | The fewest tokens a sentence must have to be attributed. |
| `PrismRag:Retrieval:Citations:VectorWeight` | a number | `0.9` | The weight of the cosine in the hybrid similarity; the keyword similarity has the rest. |
| `PrismRag:Retrieval:Pipeline:DenseTopK` | a whole number | `1024` | How many neighbours the dense leg contributes. |
| `PrismRag:Retrieval:Pipeline:LexicalTopK` | a whole number | `1024` | How many matches the lexical leg contributes. |
| `PrismRag:Retrieval:Pipeline:MinimumSimilarity` | a number | `0.1` | The similarity below which the dense leg drops a neighbour. |
| `PrismRag:Retrieval:Pipeline:QueryEmbeddingCapacity` | a whole number | `10000` | The most query vectors kept. |
| `PrismRag:Retrieval:Pipeline:QueryEmbeddingLifetime` | a duration, `[d.]hh:mm:ss` | `00:10:00` | How long the vector of a query is kept. |
| `PrismRag:Retrieval:Pipeline:RelaxedMinimumShouldMatch` | a number | `0.1` | The share of the terms a record must match on the relaxed pass (FR-RET-008). |
| `PrismRag:Retrieval:Pipeline:RelaxedMinimumSimilarity` | a number | `0.17` | The dense leg's floor on the relaxed pass, raised while the term match is lowered. |
| `PrismRag:Retrieval:Ranking:KeywordsMultiplier` | a number | `5` | The multiplier of a token of `keywords`. |
| `PrismRag:Retrieval:Ranking:KeywordWeight` | a number | `0.7` | The weight of keyword similarity in a record's relevance; the rest is semantic similarity's. |
| `PrismRag:Retrieval:Ranking:MatchSaturation` | a number | `6` | The weighted count at which a token's match counts in full; a smaller count counts its share. |
| `PrismRag:Retrieval:Ranking:QuestionsMultiplier` | a number | `6` | The multiplier of a token of `questions`. |
| `PrismRag:Retrieval:Ranking:RankConstant` | a whole number | `60` | The rank constant of reciprocal-rank fusion. |
| `PrismRag:Retrieval:Ranking:RerankBatchTokens` | a whole number | `8000` | The most tokens a batch of documents sent to a rerank model holds. |
| `PrismRag:Retrieval:Ranking:RerankTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a rerank call may take before ranking falls back to the hybrid scores. |
| `PrismRag:Retrieval:Ranking:TagFactor` | a number | `10` | The factor of the tag score in the rank features. |
| `PrismRag:Retrieval:Ranking:TextMultiplier` | a number | `1` | The multiplier of a token of `text` in a record's token counts. |
| `PrismRag:Retrieval:Ranking:TitleMultiplier` | a number | `2` | The multiplier of a token of `title`. |
| `PrismRag:Retrieval:Ranking:TokenCacheCapacity` | a whole number | `50000` | The most records whose token counts are kept. |
| `PrismRag:Retrieval:Reading:RegexTimeoutMs` | a whole number | `100` | The longest one match of a pattern may take, in milliseconds. |
| `PrismRag:Retrieval:Reading:ScanBudget` | a whole number | `5000` | The most records a regular-expression search reads when the store cannot match a pattern itself. |
| `PrismRag:Retrieval:Reading:SnippetRadius` | a whole number | `120` | How many characters a snippet keeps on each side of what matched. |

## `PrismRag:Runs`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Runs:CheckpointRetention:Interval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | The time between two passes. |
| `PrismRag:Runs:Checkpoints:Compress` | `true` or `false` | `true` | Whether payloads are compressed. |
| `PrismRag:Runs:Checkpoints:MaximumPayloadBytes` | a whole number | `4194304` | The largest payload stored, after compression. |
| `PrismRag:Runs:ExpiryInterval` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How often the hosts with the `runs` role look for suspended runs past their limit. |
| `PrismRag:Runs:Limits:MaximumDepth` | a whole number | — | The most levels of child runs below a run, such as sub-agents of sub-agents. |
| `PrismRag:Runs:Limits:MaximumSteps` | a whole number | — | The most nodes one run may execute. |
| `PrismRag:Runs:Limits:MaximumTokens` | a whole number | — | The most model tokens one run may use; none unless set. |
| `PrismRag:Runs:MaximumConcurrentRunsPerWorkspace` | a whole number | none | The most runs of one workspace that may be queued or running at once; none unless set. Child runs are not counted. |
| `PrismRag:Runs:SuspensionLimit` | a duration, `[d.]hh:mm:ss` | none | How long a run may wait suspended before it expires; for ever unless set (design document 04, section 6.1). |

## `PrismRag:Security`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Security:AllowPlainHttp` | text | — | The setting that lets credentials travel over plain HTTP outside development: for a deployment reached on this machine only, such as the Minimal profile's quick start at `http://localhost:8080`. Never for one reached over a network: put TLS in front of it instead. |
| `PrismRag:Security:BootstrapTokenFile` | text | — | The file of the bootstrap code, which creates the first administrator. |
| `PrismRag:Security:ContentScanning:FailureMode` | one of `Closed`, `Open` | `Closed` | What an upload meets when a scanner cannot be reached, times out or fails: `Closed` refuses it, `Open` keeps it unscanned. |
| `PrismRag:Security:ContentScanning:QuarantineRetention` | a duration, `[d.]hh:mm:ss` | `30.00:00:00` | How long a quarantined upload and its record are kept before the blob collector removes them. |
| `PrismRag:Security:ContentScanning:Timeout` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long one scanner may take over one upload before it counts as failed. |
| `PrismRag:Security:Cors:AllowedOrigins:*` | a list of text | none | The origins, such as `https://portal.example.com`, whose pages may call the API with a key; none by default. |
| `PrismRag:Security:Cors:PreflightMaxAge` | a duration, `[d.]hh:mm:ss` | `00:10:00` | How long a browser may keep the answer to a preflight request. |
| `PrismRag:Security:Headers:HstsIncludeSubDomains` | `true` or `false` | `true` | Whether the HTTPS rule covers the host's subdomains too (`includeSubDomains`). |
| `PrismRag:Security:Headers:HstsMaxAgeDays` | a whole number | `365` | How long a browser keeps to HTTPS for the host after a response over HTTPS, in days (`Strict-Transport-Security`, NFR-SEC-006). Sent outside development only; 0 sends no such header, for a deployment whose proxy sends its own. |
| `PrismRag:Security:Headers:HstsPreload` | `true` or `false` | `false` | Whether the header asks to be preloaded into browsers (`preload`); only for a domain submitted to the preload list. |
| `PrismRag:Security:KeyEncryptionKeyFile` | text | — | The file of the key-encryption key of the secret store's key ring and of the hosts' own: 32 bytes, base64-encoded. |

## `PrismRag:Telemetry`

| Key | Values | Default | Description |
|---|---|---|---|
| `PrismRag:Telemetry:OtlpEndpoint` | text | — | Where traces, metrics and logs are exported to, over OTLP. |
| `PrismRag:Telemetry:TraceExport:ExportInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a span waits for its batch before the batch is sent. |
| `PrismRag:Telemetry:TraceExport:MaxQueueSize` | a whole number | `2048` | How many spans of one workspace wait to be sent before new ones are dropped. |
| `PrismRag:Telemetry:TraceExport:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:10` | How long one send, or the test of an endpoint, may take. |

## `Sandbox`

| Key | Values | Default | Description |
|---|---|---|---|
| `Sandbox:DefaultTimeoutSeconds` | a whole number, 1 to 3600 | `30` | The longest a program runs when its request names no time, in seconds. |
| `Sandbox:MaxConcurrent` | a whole number, 1 to 64 | `4` | How many programs run at once; a request beyond them waits its turn. |
| `Sandbox:MaxFileBytes` | a whole number, 0 to 268435456 | `16777216` | The most bytes of files a program may leave in its output folder to be returned. |
| `Sandbox:MaximumTimeoutSeconds` | a whole number, 1 to 3600 | `300` | The longest a program may run whatever its request asks, in seconds. |
| `Sandbox:MaxOutputBytes` | a whole number, 1024 to 16777216 | `1048576` | The most bytes kept of each of a program's standard output and error. |
| `Sandbox:MemoryLimitMb` | a whole number, 16 to 65536 | `512` | The address space a program may use when its request names none, in MiB (Linux only). |
| `Sandbox:Node` | text, required | `node` | The JavaScript runtime. |
| `Sandbox:Python` | text, required | `python3` | The Python interpreter. |
| `Sandbox:Token` | text | none | The bearer token every request must carry, read from `TokenFile` when that is set; none when empty. |
| `Sandbox:TokenFile` | text | none | A file that holds the token, such as a mounted secret. |
| `Sandbox:WorkRoot` | text, required | `/work` | The folder each run's own folder is made in. |
