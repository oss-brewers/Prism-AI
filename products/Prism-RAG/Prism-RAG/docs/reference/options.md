# Configuration options

**Level:** Reference · **Status:** Available now — generated from the hosts' code; a test fails when this page and the code differ, or when an option has no description

## In short

Every key the API host, the worker, the migrator and the sandbox executor read at start-up, with the values it takes, its default and what it does. A key is set in `appsettings.json`, as an environment variable with `__` for each colon (`Prism__Rag__Jobs__Queues__ingestion__Concurrency`), or on the command line. A `*` stands for a segment the deployment names: a list's index or a dictionary's key. The settings an administrator changes while the platform runs are not here: see [Configuration](../operate/configuration.md). A plugin's options are given under `Prism:Rag:Plugins:Catalogue:<plugin id>`, or, for the plugin that provides an infrastructure port, under `Prism:Rag:Plugins:<port>:Options`. A dash in the default column marks a key whose default is not a value of an options object: the code that reads it decides, as its description says.

705 keys.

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
| `ConnectionStrings:prismrag` | a connection string | none | The PostgreSQL database, as an Npgsql connection string. Without it, the hosts build it from `Prism:Rag:Database`. |

## `Logging:LogLevel`

| Key | Values | Default | Description |
|---|---|---|---|
| `Logging:LogLevel:*` | `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical` or `None` | `Information` | The least level logged, by category; the runtime setting `logging.level` overrides it while the hosts run. |

## `Prism:Rag:Adapters`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Adapters:Responses:Enabled` | `true` or `false` | `false` | Whether `POST /openai/v1/responses` is served; off by default (WP-10.6). |

## `Prism:Rag:Agents`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Agents:AttachmentLifetime` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an attachment no run took is kept. |
| `Prism:Rag:Agents:HistoryTokenBudget` | a whole number | `4000` | The most tokens of a session's history a run is given as `sys.history`, counted roughly, four characters a token. |
| `Prism:Rag:Agents:MaximumAttachmentBytes` | a whole number | `26214400` | The largest attachment. |
| `Prism:Rag:Agents:Mcp:AllowStdio` | `true` or `false` | `false` | Whether a workspace may register a server the host starts as a process; off by default. |
| `Prism:Rag:Agents:Mcp:IdleTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long an unused connection is kept. |
| `Prism:Rag:Agents:Mcp:StdioCommands:*` | a list of text | none | The commands such a server may be started with, when stdio is allowed. |
| `Prism:Rag:Agents:Mcp:ToolListRefresh` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a server's tool list is used before it is listed again. A server with sessions also announces a change, which clears the list at once; a stateless one cannot, so this bounds how stale its list gets. |
| `Prism:Rag:Agents:Mcp:ToolTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a tool call may take unless the server's settings say otherwise. |
| `Prism:Rag:Agents:RetentionInterval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How often the retention job looks for expired attachments to remove; runs go by the retention policy (WP-9.3). |
| `Prism:Rag:Agents:Schedules:Batch` | a whole number | `100` | The most schedules started in one look. |
| `Prism:Rag:Agents:Schedules:Grace` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How late a run may start and still be the run that was due; a later one was missed. |
| `Prism:Rag:Agents:Schedules:Lease` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long the runner's lease lasts. |
| `Prism:Rag:Agents:Schedules:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How often the runner looks for due schedules; a run starts within this of its time. |
| `Prism:Rag:Agents:Webhooks:TrustedProxies:*` | a list of text | none | The proxies (addresses or CIDR ranges) whose `X-Forwarded-For` is believed; a call from any other address is from that address, whatever its headers say. |

## `Prism:Rag:Channels`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Channels:Dispatch:Attempts` | a whole number | `4` | How many times a message is tried. |
| `Prism:Rag:Channels:Dispatch:Backoff` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after the first failed attempt; it doubles with each. |
| `Prism:Rag:Channels:Dispatch:MinimumInterval` | a duration, `[d.]hh:mm:ss` | `00:00:00.2500000` | The shortest time between two messages of one channel. |
| `Prism:Rag:Channels:Runtime:Backoff` | a duration, `[d.]hh:mm:ss` | `00:00:02` | The wait after the first failed connection; it doubles with each, to the maximum. |
| `Prism:Rag:Channels:Runtime:Lease` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a connection's lease lasts; it is renewed at each look. |
| `Prism:Rag:Channels:Runtime:MaximumBackoff` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between two attempts to connect. |
| `Prism:Rag:Channels:Runtime:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:10` | How often the enabled channels are reconciled with the connections held. |

## `Prism:Rag:Compilation`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Compilation:Scheduler:Backoff` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The wait after the first failed run of a dataset and kind; it doubles with each further one. |
| `Prism:Rag:Compilation:Scheduler:Lease` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a claim lasts without renewal; it is renewed at a third of it while the run goes on. |
| `Prism:Rag:Compilation:Scheduler:PerWorker` | a whole number | `2` | The most compile runs at once on this worker (FR-KC-025). |
| `Prism:Rag:Compilation:Scheduler:PerWorkspace` | a whole number | `1` | The most compile runs at once of one workspace, on this worker. |
| `Prism:Rag:Compilation:Scheduler:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How often the scheduler looks for work when it has room. |
| `Prism:Rag:Compilation:Scheduler:QuietPeriod` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a dataset and kind must go without a change before it is compiled, so that a burst is one run. |

## `Prism:Rag:Connectors`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Connectors:Scheduler:Batch` | a whole number | `500` | The most links one look schedules; the rest wait for the next. |
| `Prism:Rag:Connectors:Scheduler:Lease` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long the scheduler's lease lasts; one scheduler at a time looks. |
| `Prism:Rag:Connectors:Scheduler:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the scheduler looks for links whose sync or prune is due. |

## `Prism:Rag:Conversations`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Conversations:Completions:DefaultContextWindow` | a whole number | `8192` | The context window of a model that does not state one. |
| `Prism:Rag:Conversations:Completions:DisconnectGrace` | a duration, `[d.]hh:mm:ss` | `00:00:10` | How long an answer goes on with no client reading it before it is cancelled, so that a client may reconnect. |
| `Prism:Rag:Conversations:Completions:Heartbeat` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a stream may be quiet before a heartbeat is written. |
| `Prism:Rag:Conversations:Completions:MaximumAttachmentBytes` | a whole number | `20971520` | The largest file attached to a conversation (FR-CHAT-013). |
| `Prism:Rag:Conversations:Completions:Retention` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long the events of a finished answer are kept for a client that reconnects. |

## `Prism:Rag:Database`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Database:Host` | a host name | none | The PostgreSQL server; with it, the connection string is built from the `Prism:Rag:Database` keys and the password file. |
| `Prism:Rag:Database:Name` | text | `prismrag` | The database. |
| `Prism:Rag:Database:OwnerUser` | text | none | The login that owns the schema, which the migrator uses; the hosts use it too when `User` is not set. |
| `Prism:Rag:Database:Password` | text | none | The login's password; prefer `PasswordFile`. |
| `Prism:Rag:Database:PasswordFile` | a file path | none | A file holding the login's password, such as a container secret. |
| `Prism:Rag:Database:Port` | a whole number, 1 to 65535 | `5432` | The port of the PostgreSQL server. |
| `Prism:Rag:Database:Provider` | text | — | The setting that chooses the relational provider: `Postgres`, the default and only value. |
| `Prism:Rag:Database:User` | text | the owner | The login the API host and the worker connect as; a member of the role `prismrag_app`. |

## `Prism:Rag:ForwardedHeaders`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:ForwardedHeaders:KnownNetworks:*` | a list of networks in CIDR notation | none | The networks of the reverse proxies whose `X-Forwarded-*` headers the API host trusts. |
| `Prism:Rag:ForwardedHeaders:KnownProxies:*` | a list of IP addresses | none | The reverse proxies whose `X-Forwarded-*` headers the API host trusts. |

## `Prism:Rag:Host`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Host:Roles` | text | — | The setting the roles are read from: a list, or one text with the roles separated by commas. |
| `Prism:Rag:Host:Roles:*` | a list of roles, or `all` | the host's own roles | The roles a host runs, such as `api`, `ingestion` or `scheduler`. |
| `Prism:Rag:Host:ShutdownDrainSeconds` | text | — | The setting that holds the drain window in seconds. |

## `Prism:Rag:Http`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Http:Outbound:AllowedHosts:*` | a list of text | none | Hosts that may be reached although they resolve to a private address. |
| `Prism:Rag:Http:Outbound:AllowPrivateNetworks` | `true` or `false` | `false` | True to let calls reach private, loopback and link-local addresses; for a closed deployment only. |
| `Prism:Rag:Http:Outbound:MaxRedirects` | a whole number | `5` | The most redirects a call follows. |
| `Prism:Rag:Http:Outbound:MaxResponseBytes` | a whole number | `10485760` | The most bytes of an answer read. |
| `Prism:Rag:Http:Outbound:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a call may take, its redirects included. |

## `Prism:Rag:Identity`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Identity:BootstrapCode` | text | none | A fixed bootstrap code instead of a generated one, for automated installs. Generated when empty. |
| `Prism:Rag:Identity:DataProtection:CertificatePassword` | text | none | The password of the certificate file, if it has one. |
| `Prism:Rag:Identity:DataProtection:CertificatePath` | text | none | The certificate file (PKCS #12) for `Certificate`. |
| `Prism:Rag:Identity:DataProtection:Key` | text | none | The key-encryption key for `Key`: 32 bytes, base64-encoded. Supplied from outside the database. |
| `Prism:Rag:Identity:DataProtection:KeyEncryption` | one of `None`, `Key`, `Certificate` | `None` | What protects the key ring. Production refuses `None`. |
| `Prism:Rag:Identity:DataProtection:KeyLifetime` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a key of the ring is used to protect before a new one takes over. Old keys stay to read what they protected. |
| `Prism:Rag:Identity:EmailConfirmationLifetime` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an email confirmation link stays valid. |
| `Prism:Rag:Identity:ExternalProviders:*:AllowRegistration` | `true` or `false` | `true` | Create an account for a verified address that has none; when false, the provider only signs existing accounts in. |
| `Prism:Rag:Identity:ExternalProviders:*:ApiUrl` | text | none | The address of GitHub's API (`https://api.github.com` by default). |
| `Prism:Rag:Identity:ExternalProviders:*:AssumeEmailVerified` | `true` or `false` | `false` | Trust the address the provider gives when it does not say whether it verified it, as a single-tenant Entra ID directory, whose addresses its administrators set, may be trusted. Off by default: an address without `email_verified` creates and links nothing. |
| `Prism:Rag:Identity:ExternalProviders:*:Authority` | text | none | The issuer, for OpenID Connect: its discovery document is at `{Authority}/.well-known/openid-configuration`. For GitHub, the address of the server (`https://github.com` by default, or a GitHub Enterprise server). |
| `Prism:Rag:Identity:ExternalProviders:*:ClientId` | text | none | The client id the provider registered for this installation. |
| `Prism:Rag:Identity:ExternalProviders:*:ClientSecret` | text | none | The client secret, for a confidential client; none for a public client. |
| `Prism:Rag:Identity:ExternalProviders:*:DisplayName` | text | none | The name on the sign-in button; the kind's name by default. |
| `Prism:Rag:Identity:ExternalProviders:*:Enabled` | `true` or `false` | `true` | False to keep the provider configured but not offered: its sign-ins are refused. |
| `Prism:Rag:Identity:ExternalProviders:*:Kind` | one of `Oidc`, `Microsoft`, `Google`, `GitHub` | `Oidc` | What the provider is. |
| `Prism:Rag:Identity:ExternalProviders:*:RequireHttps` | `true` or `false` | `true` | Whether the metadata and endpoints must be HTTPS; turned off only for a provider on a development machine. |
| `Prism:Rag:Identity:ExternalProviders:*:Scopes:*` | a list of text | none | The scopes to ask for; the kind's by default (`openid email profile`, or `read:user user:email` for GitHub). |
| `Prism:Rag:Identity:ExternalProviders:*:TenantId` | text | none | The Entra ID tenant, for Microsoft: a tenant id or domain, or `organizations` or `common` (the default). |
| `Prism:Rag:Identity:InvitationLifetime` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an invitation to a workspace stays valid. |
| `Prism:Rag:Identity:LockoutDuration` | a duration, `[d.]hh:mm:ss` | `00:15:00` | How long a locked account stays locked. |
| `Prism:Rag:Identity:MaximumFailedSignIns` | a whole number | `5` | How many failed sign-ins in a row lock an account. |
| `Prism:Rag:Identity:MinimumPasswordLength` | a whole number | `12` | The fewest characters a password may have. |
| `Prism:Rag:Identity:PasswordResetLifetime` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How long a password reset link stays valid. |
| `Prism:Rag:Identity:PublicBaseUrl` | text | none | The address of the web client, for the links in emails, such as `https://rag.example.com`. |
| `Prism:Rag:Identity:Registration` | one of `Closed`, `Open`, `InvitationOnly` | `Closed` | Who may register at start-up; the runtime setting `identity.registration` overrides it. |
| `Prism:Rag:Identity:SessionAbsoluteExpiration` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | The longest a session lasts, however active it is. |
| `Prism:Rag:Identity:SessionSlidingExpiration` | a duration, `[d.]hh:mm:ss` | `08:00:00` | How long a session lasts without a request; each request extends it. |
| `Prism:Rag:Identity:Smtp:EnableSsl` | `true` or `false` | `true` | Whether the connection to the SMTP server is encrypted with TLS. |
| `Prism:Rag:Identity:Smtp:From` | text | none | The sender address of the emails, such as `Prism-RAG <no-reply@example.com>`. |
| `Prism:Rag:Identity:Smtp:Host` | text | none | The SMTP server; without it, no email is sent and email addresses need no confirmation. |
| `Prism:Rag:Identity:Smtp:Password` | text | none | The password of the SMTP login; give it through the secret store or the environment, never in a file. |
| `Prism:Rag:Identity:Smtp:Port` | a whole number | `587` | The port of the SMTP server. |
| `Prism:Rag:Identity:Smtp:UserName` | text | none | The login of the SMTP server, when it asks for one. |

## `Prism:Rag:Ingestion`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Ingestion:Cancellation:CheckInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How often a worker running an ingestion run looks whether a cancel was asked for. |
| `Prism:Rag:Ingestion:EmbeddingCache:Interval` | a duration, `[d.]hh:mm:ss` | `06:00:00` | How often the old vectors are removed. |
| `Prism:Rag:Ingestion:EmbeddingCache:MaxAge` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a cached vector is kept after it was made. |
| `Prism:Rag:Ingestion:Engine` | text | — | The engine that runs the built-in pipelines: `stages` (the default), the stage runner; `workflow`, the workflow engine, until it is removed. |
| `Prism:Rag:Ingestion:Images:MaximumImageBytes` | a whole number | `33554432` | The largest image a run keeps, in bytes. |
| `Prism:Rag:Ingestion:Images:MaximumImages` | a whole number | `1024` | The images a run keeps. |
| `Prism:Rag:Ingestion:Images:MaximumRunBytes` | a whole number | `1073741824` | The bytes of all the images a run keeps. |
| `Prism:Rag:Ingestion:Indexing:EmbeddingBatchSize` | a whole number | `64` | The texts sent to the embedding model in one request. |
| `Prism:Rag:Ingestion:Indexing:GuardDelay` | a duration, `[d.]hh:mm:ss` | `00:00:03` | How long a document stays in the transition set before its first record is written and after its last old one is removed: longer than the transition set is cached. |
| `Prism:Rag:Ingestion:Indexing:UpsertBatchSize` | a whole number | `500` | The records upserted at a time. |
| `Prism:Rag:Ingestion:LogRetention:Interval` | a duration, `[d.]hh:mm:ss` | `06:00:00` | How often the scheduler prunes the ingestion log. |
| `Prism:Rag:Ingestion:Stages:Retries` | a whole number | `0` | How often a stage that failed for a reason that may pass is tried again in place before the job is delivered again. |
| `Prism:Rag:Ingestion:Stages:RetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait before such a try. |

## `Prism:Rag:Jobs`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Jobs:ErrorDelay` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long the worker waits before it tries again after the queue failed. |
| `Prism:Rag:Jobs:Queues:*:Concurrency` | a whole number | `1` | How many jobs of the queue run at once in this host. |
| `Prism:Rag:Jobs:Queues:*:VisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a lease lasts before it is renewed. The worker renews at a third of it. |
| `Prism:Rag:Jobs:Retry:BaseDelay` | a duration, `[d.]hh:mm:ss` | `00:00:05` | The delay before the second attempt; it doubles with every further one. |
| `Prism:Rag:Jobs:Retry:Jitter` | a number | `0.2` | How far a delay may stray either way, as a fraction, so that jobs that failed together do not return together. |
| `Prism:Rag:Jobs:Retry:JobTypes:*:BaseDelay` | a duration, `[d.]hh:mm:ss` | none | See `BaseDelay`. |
| `Prism:Rag:Jobs:Retry:JobTypes:*:MaximumAttempts` | a whole number | none | See `MaximumAttempts`. |
| `Prism:Rag:Jobs:Retry:JobTypes:*:MaximumDelay` | a duration, `[d.]hh:mm:ss` | none | See `MaximumDelay`. |
| `Prism:Rag:Jobs:Retry:MaximumAttempts` | a whole number | `5` | How many attempts a job has before it is set aside. |
| `Prism:Rag:Jobs:Retry:MaximumDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest delay. |
| `Prism:Rag:Jobs:StatisticsInterval` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How often the queue statistics behind the depth and age metrics are read. |
| `Prism:Rag:Jobs:WorkerId` | text | set by the host when it starts | The name the worker leases under, for diagnosis. |

## `Prism:Rag:Knowledge`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Knowledge:Blobs:BatchSize` | a whole number | `500` | The most blobs one run removes. |
| `Prism:Rag:Knowledge:Blobs:GracePeriod` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a blob nothing refers to is kept, so that an upload racing its last reference does not lose it. |
| `Prism:Rag:Knowledge:Blobs:Interval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How often the collector runs. |
| `Prism:Rag:Knowledge:TransitionSet:CacheLifetime` | a duration, `[d.]hh:mm:ss` | `00:00:02` | How long a transition set is kept before it is read again; the indexer's guard delay is longer. |
| `Prism:Rag:Knowledge:Uploads:AllowedExtensions:*` | a list of text | none | The extensions a file may have, with their dot; every type the sniffer knows when empty. |
| `Prism:Rag:Knowledge:Uploads:MaxArchiveDepth` | a whole number | `3` | How deeply containers may nest: a document is 1, a workbook embedded in it 2. |
| `Prism:Rag:Knowledge:Uploads:MaxArchiveEntries` | a whole number | `10000` | The most entries a container (a Word, Excel or PowerPoint document, an e-book) and the containers nested in it may hold together (WP-9.10, archive bombs). |
| `Prism:Rag:Knowledge:Uploads:MaxArchiveExpandedBytes` | a whole number | `2147483648` | The most bytes a container and the containers nested in it may expand to: 2 GiB. |
| `Prism:Rag:Knowledge:Uploads:MaxCompressionRatio` | a whole number | `200` | How many times its compressed size an entry of a container, or the container whole, may expand to, once past 1 MiB. |
| `Prism:Rag:Knowledge:Uploads:MaxFileBytes` | a whole number | `1073741824` | The largest file: 1 GiB. |
| `Prism:Rag:Knowledge:Uploads:MaxFilesPerRequest` | a whole number | `32` | The most files one request may hold. |
| `Prism:Rag:Knowledge:Uploads:MaxImagePixels` | a whole number | `100000000` | The most pixels an uploaded image may declare in its header, read before anything decodes it: 100 million (image bombs). |
| `Prism:Rag:Knowledge:UrlImport:AllowedHosts:*` | a list of text | none | Hosts that may be fetched although they resolve to a private address. |
| `Prism:Rag:Knowledge:UrlImport:AllowPrivateNetworks` | `true` or `false` | `false` | Whether private addresses may be fetched; off, as an import must not reach the deployment's own network. |
| `Prism:Rag:Knowledge:UrlImport:MaxRedirects` | a whole number | `5` | The most redirects a fetch follows; each lands on an address the guard checks. |
| `Prism:Rag:Knowledge:UrlImport:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a fetch may take, from the request to the last byte. |

## `Prism:Rag:Mcp`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Mcp:Enabled` | `true` or `false` | `true` | Whether `/mcp` is served; on by default. |

## `Prism:Rag:Memory`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Memory:DuplicateSimilarity` | a number | `0.9` | How similar to an item already kept an extracted one must be to count as the same, from 0 to 1. |
| `Prism:Rag:Memory:ExtractionBatch` | a whole number | `40` | How many messages one extraction reads at most. |
| `Prism:Rag:Memory:MaximumSizeLimitBytes` | a whole number | `5242880` | The largest size limit a memory may have (FR-MEM-004): 5 MiB unless the operator raises it. |

## `Prism:Rag:Models`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Models:Features:*` | a list of text | none | The model target of a feature or of a prefix of features, for calls that name none (L01, section 5). |
| `Prism:Rag:Models:Gateway:CaptureContent` | `true` or `false` | `false` | The deployment's switch for recording prompts and completions in telemetry. Content is recorded only where a workspace has also opted in (design document 07, section 7.2); it is off by default. |
| `Prism:Rag:Models:Gateway:EmbeddingConcurrency` | a whole number | `4` | How many batches of one embedding request run at once. |
| `Prism:Rag:Models:Gateway:InteractiveMaxWait` | a duration, `[d.]hh:mm:ss` | `00:00:02` | How long an interactive use waits for its instance's rate limit before it fails. |
| `Prism:Rag:Models:Gateway:MaxToolIterations` | a whole number | `10` | The most round trips the tool loop makes for one request. |
| `Prism:Rag:Models:Gateway:UsageBatchSize` | a whole number | `100` | How many usage records are written in one batch. |
| `Prism:Rag:Models:Gateway:UsageCapacity` | a whole number | `10000` | How many usage records wait for the sink before the oldest are dropped. |
| `Prism:Rag:Models:Gateway:UsageFlushInterval` | a duration, `[d.]hh:mm:ss` | `00:00:02` | How long a usage record waits for its batch to fill before the batch is written. |
| `Prism:Rag:Models:Gateway:UsageSinkRetries` | a whole number | `3` | How many times a batch the sink refused is tried again before it is dropped. |
| `Prism:Rag:Models:Http:AllowedHosts:*` | a list of text | none | The hosts that may be reached although they resolve to a private address, such as a model server on the same network. |
| `Prism:Rag:Models:Http:AllowPrivateNetworks` | `true` or `false` | `false` | Whether providers may be reached at private, loopback and link-local addresses at all; off by default. |
| `Prism:Rag:Models:Http:AttemptTimeout` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long one attempt may take until the answer's headers arrive. |
| `Prism:Rag:Models:Http:BreakDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long an open circuit refuses calls before one call probes it. |
| `Prism:Rag:Models:Http:FailureRatio` | a number | `0.5` | The share of failed calls over `SamplingDuration` that opens an instance's circuit. |
| `Prism:Rag:Models:Http:MaxConcurrency` | a whole number | `32` | The calls of one instance at once; further calls queue. |
| `Prism:Rag:Models:Http:MaxRetries` | a whole number | `3` | How many times a failed attempt is tried again. |
| `Prism:Rag:Models:Http:MinimumThroughput` | a whole number | `10` | The calls over `SamplingDuration` below which the circuit stays closed whatever fails. |
| `Prism:Rag:Models:Http:QueueLimit` | a whole number | `64` | The calls of one instance that may queue; further calls are refused at once. |
| `Prism:Rag:Models:Http:RetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The first wait before a retry; it doubles, with jitter, unless the provider says how long to wait. |
| `Prism:Rag:Models:Http:SamplingDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The window over which failures are counted. |
| `Prism:Rag:Models:Http:TotalTimeout` | a duration, `[d.]hh:mm:ss` | `00:03:00` | How long a call may take with its retries, until the answer's headers arrive. |
| `Prism:Rag:Models:Path` | text | `builtin` | The path to a model: `builtin`, the platform's model gateway, or `gateway`, Prism Gateway. Only until C2.3 removes the built-in path. |
| `Prism:Rag:Models:PlatformDefaults:*` | a list of text | none | The default models a new workspace starts with (FR-MOD-010), by capability, each a reference such as `Prism:Rag:Models:PlatformDefaults:chat = gpt-4o@main@openai`. |
| `Prism:Rag:Models:Store` | text | — | The setting that chooses the gateway's store: `postgresql` (the default) or `memory`, for tests. |
| `Prism:Rag:Models:Usage:EventRetentionMonths` | a whole number | `13` | The months of usage events kept, the current one included; the daily roll-up is kept beyond them. |
| `Prism:Rag:Models:Usage:RollupInterval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How often the scheduler role rolls the events of yesterday and today up into the daily table. |

## `Prism:Rag:ParserHost`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:ParserHost:CancellationGrace` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a cancelled operation may take to stop before its process is killed. |
| `Prism:Rag:ParserHost:ExecutablePath` | text | none | The parser host to start: the path of `PrismRag.ParserHost` or of its `.dll`. Null, the default, takes the one installed next to this host. |
| `Prism:Rag:ParserHost:MaximumPages` | a whole number | `5000` | The most pages a parser in the host reads of one document. |
| `Prism:Rag:ParserHost:MaximumPixelsPerPage` | a whole number | `40000000` | The most pixels of one page image, such as a rendered page. |
| `Prism:Rag:ParserHost:MemoryLimitMegabytes` | a whole number | `2048` | The most memory a child may use, in mebibytes: its resident set is watched against it, and its managed heap is held to three quarters of it by the runtime's hard heap limit. |
| `Prism:Rag:ParserHost:MonitorInterval` | a duration, `[d.]hh:mm:ss` | `00:00:00.2000000` | How often the time and memory of a running operation are checked. |
| `Prism:Rag:ParserHost:Plugins:*` | a list of text | none | The plugins the child loads. Empty, the default, takes those that registered a parser that runs in the parser host or a layout analyser, with the plugins they require. |
| `Prism:Rag:ParserHost:PoisonMemory` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an input that crashed a child is remembered, so that a second crash on it is final. |
| `Prism:Rag:ParserHost:PoolSize` | a whole number | `2` | The most child processes at a time: the parses and page analyses that can run at once. |
| `Prism:Rag:ParserHost:RecycleAfterDocuments` | a whole number | `50` | The operations a child runs before it is replaced by a fresh one. |
| `Prism:Rag:ParserHost:StartTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a child may take to start and announce itself. |
| `Prism:Rag:ParserHost:TemporaryDirectory` | text | none | The folder the private folders of the operations are made in. Null, the default, takes the temporary folder of the system. |
| `Prism:Rag:ParserHost:TimeLimit` | a duration, `[d.]hh:mm:ss` | `00:10:00` | The longest one operation may take before its process is killed. |

## `Prism:Rag:Platform`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Platform:Export:DownloadLifetime` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long an export's download works once it is ready. |
| `Prism:Rag:Platform:Retention:Interval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | The time between two passes. |

## `Prism:Rag:Plugins:BlobStore`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:BlobStore:Options:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment (an instance or pod role). |
| `Prism:Rag:Plugins:BlobStore:Options:BaseUri` | a URI | none | The address of the JSON API, such as an emulator's `http://gcs:4443/storage/v1/`. Empty for Google's. |
| `Prism:Rag:Plugins:BlobStore:Options:BlockSizeMegabytes` | a whole number, 1 to 4000 | `8` | The size of each staged block, in MiB: the memory one upload holds. |
| `Prism:Rag:Plugins:BlobStore:Options:Bucket` | text, required | empty | The bucket the blobs are kept in. |
| `Prism:Rag:Plugins:BlobStore:Options:ChunkSizeMegabytes` | a whole number, 1 to 512 | `8` | The size of each chunk of a resumable upload, in MiB: the memory one upload holds. |
| `Prism:Rag:Plugins:BlobStore:Options:ConnectionString` | text | none | A connection string of the storage account. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:BlobStore:Options:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `Prism:Rag:Plugins:BlobStore:Options:Container` | text, required | empty | The container the blobs are kept in. |
| `Prism:Rag:Plugins:BlobStore:Options:CreateBucket` | `true` or `false` | `false` | Creates the bucket when it does not exist, in `ProjectId`. Off by default. |
| `Prism:Rag:Plugins:BlobStore:Options:CreateContainer` | `true` or `false` | `false` | Creates the container when it does not exist. Off by default: a container is normally made by its operator. |
| `Prism:Rag:Plugins:BlobStore:Options:CredentialsFile` | text | none | A service account key file. Empty to use the application default credentials of the environment (the workload identity or the instance's service account), which sign read URLs through the IAM API. |
| `Prism:Rag:Plugins:BlobStore:Options:ForcePathStyle` | `true` or `false` | none | Addresses the bucket in the path (`host/bucket/key`) instead of the host name. Most compatible servers need it; it is on whenever `ServiceUrl` is set and this is not set to false. |
| `Prism:Rag:Plugins:BlobStore:Options:FsyncOnWrite` | `true` or `false` | `true` | Whether a write is flushed to the disk before it counts as done, so that a power failure cannot lose a blob the caller was told was stored. On by default; off trades that for speed. |
| `Prism:Rag:Plugins:BlobStore:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `Prism:Rag:Plugins:BlobStore:Options:PartSizeMegabytes` | a whole number, 5 to 512 | `16` | The size of each part of a multipart upload, in MiB: the memory one upload holds. S3 asks for at least 5; an object of up to 10,000 parts can be written, so 16 MiB allows objects of 156 GiB. |
| `Prism:Rag:Plugins:BlobStore:Options:Prefix` | text | none | A prefix put before every key, so that one container can serve several deployments. |
| `Prism:Rag:Plugins:BlobStore:Options:ProjectId` | text | none | The project a bucket is created in. |
| `Prism:Rag:Plugins:BlobStore:Options:Region` | text, required | `us-east-1` | The region of the bucket, which also signs requests to a compatible server. |
| `Prism:Rag:Plugins:BlobStore:Options:Root` | text, required | empty | The directory the blobs are kept under. It is created when it does not exist. Every host that shares the blobs points at the same directory, on a shared volume when they run on more than one machine. |
| `Prism:Rag:Plugins:BlobStore:Options:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:BlobStore:Options:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `Prism:Rag:Plugins:BlobStore:Options:ServiceUri` | a URI | none | The blob address of the account, such as `https://account.blob.core.windows.net`, reached with the identity of the host (a managed identity, a workload identity, or the developer's sign-in) when no connection string is given. |
| `Prism:Rag:Plugins:BlobStore:Options:ServiceUrl` | a URI | none | The address of an S3-compatible server, such as `http://objectstore:9000`. Empty for Amazon S3 itself, which is then reached in `Region`. |
| `Prism:Rag:Plugins:BlobStore:Options:Unauthenticated` | `true` or `false` | `false` | Sends no credentials, for an emulator. Read URLs are then not signed. |
| `Prism:Rag:Plugins:BlobStore:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `BlobStore` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:Cache`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Cache:Options:Configuration` | text, required | `localhost:6379` | The server, in the client's configuration form, such as `valkey:6379` or `cache:6380,ssl=true`. |
| `Prism:Rag:Plugins:Cache:Options:KeyPrefix` | text, required | `prismrag:` | What every key the platform writes begins with, so that one server can serve several deployments. |
| `Prism:Rag:Plugins:Cache:Options:PasswordFile` | text | none | A file that holds the server's password, such as a mounted secret. |
| `Prism:Rag:Plugins:Cache:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `Cache` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:Catalogue:cache.redis`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:cache.redis:Configuration` | text, required | `localhost:6379` | The server, in the client's configuration form, such as `valkey:6379` or `cache:6380,ssl=true`. |
| `Prism:Rag:Plugins:Catalogue:cache.redis:KeyPrefix` | text, required | `prismrag:` | What every key the platform writes begins with, so that one server can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:cache.redis:PasswordFile` | text | none | A file that holds the server's password, such as a mounted secret. |

## `Prism:Rag:Plugins:Catalogue:layout.onnx`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:layout.onnx:ContainedShare` | a number, 0 to 1 | `0.9` | A region that lies this share or more inside a kept region is dropped. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:CpuBudget` | a whole number, 0 to 1024 | `0` | The processor threads the models may use together; 0 for every processor. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:IdleUnload` | a duration, `[d.]hh:mm:ss` | `00:10:00` | How long a model stays loaded without use before its sessions are released. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:LineConfidence` | a number, 0 to 1 | `0.5` | Recognised lines below this confidence are dropped. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:LineInRegion` | a number, 0 to 1 | `0.5` | A line belongs to the region that holds this share of it or more. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:ListItemGap` | a number, 0 to 200 | `14` | List items this many points apart or closer, sharing half their width, become one list. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:ModelsDirectory` | text, required | `models` | The folder the packs are installed in, one sub-folder per pack. A relative path is taken from the host's folder. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:Pack` | text, required | `c-balanced` | The pack to load. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:RegionConfidence` | a number, 0 to 1 | `0.4` | Regions below this confidence are dropped. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:SessionsPerModel` | a whole number, 1 to 64 | `1` | The inference sessions of each model; each runs one page at a time, and the CPU budget is divided between them. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:SpecificityBonus` | a number, 0 to 1 | `0.05` | How much more the score of a class other than text counts when two regions compete. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:SuppressionOverlap` | a number, 0 to 1 | `0.5` | Of two regions that overlap by this intersection over union or more, one stays. |
| `Prism:Rag:Plugins:Catalogue:layout.onnx:UseMemoryArena` | `true` or `false` | `true` | Whether ONNX Runtime keeps freed memory for the next run: faster on some machines, larger on all (finding 7 of WP-0.9). |

## `Prism:Rag:Plugins:Catalogue:parsing.docling`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:parsing.docling:ApiKey` | text | none | A key sent as `Authorization: Bearer`, when the service asks for one. |
| `Prism:Rag:Plugins:Catalogue:parsing.docling:Endpoint` | a URI | none | The address of the service; the parser is unavailable without one. |
| `Prism:Rag:Plugins:Catalogue:parsing.docling:Formats:*` | a list of text | `pdf`, `docx`, `pptx`, `xlsx`, `html`, `png`, `jpg`, `jpeg`, `tiff` | The formats sent to the service. |
| `Prism:Rag:Plugins:Catalogue:parsing.docling:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How long to wait between two polls. |
| `Prism:Rag:Plugins:Catalogue:parsing.docling:Protocol` | text, required | `docling-serve` | The protocol it speaks: `prismrag` or `docling-serve`. |
| `Prism:Rag:Plugins:Catalogue:parsing.docling:Timeout` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 02:00:00 | `00:10:00` | How long a parse may take. |

## `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence:ApiKey` | text | none | The key of the service, sent as `Ocp-Apim-Subscription-Key`. |
| `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence:ApiVersion` | text, required | `2024-11-30` | The version of the service's API. |
| `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence:Endpoint` | a URI | none | The address of the service, such as `https://example.cognitiveservices.azure.com/`; the parser is unavailable without one. |
| `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence:Model` | text, required | `prebuilt-layout` | The analysis model. |
| `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How long to wait between two polls when the service does not say. |
| `Prism:Rag:Plugins:Catalogue:parsing.document-intelligence:Timeout` | a duration, `[d.]hh:mm:ss`, 00:00:05 to 02:00:00 | `00:10:00` | How long an analysis may take. |

## `Prism:Rag:Plugins:Catalogue:parsing.media`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:parsing.media:TranscriptionApiKey` | text | none | The API key, sent as a bearer token; set it from a secret store or the environment, never in a file. |
| `Prism:Rag:Plugins:Catalogue:parsing.media:TranscriptionEndpoint` | a URI | none | The base address of a transcription API that speaks OpenAI's `/audio/transcriptions`, such as https://api.openai.com/v1/. |
| `Prism:Rag:Plugins:Catalogue:parsing.media:TranscriptionModel` | text | `whisper-1` | The transcription model. |
| `Prism:Rag:Plugins:Catalogue:parsing.media:TranscriptionTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long one piece of a recording may take to transcribe. |

## `Prism:Rag:Plugins:Catalogue:parsing.office`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:parsing.office:ConverterEndpoint` | a URI | none | The address of the converter sidecar, or null for none. The sidecar takes a `POST` of the file as `multipart/form-data` (the part `file`, named with its extension) with the query `?to=docx` (or `xlsx`, `pptx`) and answers with the converted file. |
| `Prism:Rag:Plugins:Catalogue:parsing.office:ConverterTimeout` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:02:00` | How long a conversion may take. |

## `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:AdministrationConnectionString` | text | none | The connection string of the namespace's management endpoint, when it differs from `ConnectionString`, as it does for the local emulator. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:ConcurrentHandlers` | a whole number, 1 to 100 | `4` | How many events one handler of a subscription handles at once. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:ConnectionString` | text | none | A connection string of the namespace. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:EventMaximumDeliveries` | a whole number, 1 to 2000 | `20` | After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:FullyQualifiedNamespace` | text | none | The namespace, such as `prismrag.servicebus.windows.net`, reached with the host's identity when no connection string is given. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:Prefix` | text, required | `prismrag` | What the names of the plugin's topics begin with, so that one namespace can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:queue.azure-service-bus:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the service removes it; at least five minutes. |

## `Prism:Rag:Plugins:Catalogue:queue.nats`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:queue.nats:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a connection to the server may take to open; a busy host's first connection can take seconds. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:CredentialsFile` | text | none | A NATS credentials file (a user JWT and its key), instead of a user name and password. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many deliveries to a subscription, an event is given up for it. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:EventRetention` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an event waits for its subscriptions, at most. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long the server waits to hear from the host that holds an event before it gives the event to another host. A host whose handler is still at work says so at a third of this, so this bounds only how long an event waits on a host that stopped answering (a crash, a network partition), not how long a handler may run. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:Prefix` | text, required | `prismrag` | What the plugin's subjects begin with, and, in capitals, its streams' names, so that one server can serve several deployments: `prismrag` gives the subjects `prismrag.jobs.…` and `prismrag.events` and the streams `PRISM_RAG_JOBS` and `PRISM_RAG_EVENTS`. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:Replicas` | a whole number, 1 to 5 | `1` | The replicas of each stream, in a cluster. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the server removes it. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:Url` | a URI, required | `nats://localhost:4222/` | The server, such as `nats://nats:4222`. |
| `Prism:Rag:Plugins:Catalogue:queue.nats:Username` | text | none | A user name, with `PasswordFile`. |

## `Prism:Rag:Plugins:Catalogue:queue.postgres`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:queue.postgres:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator created the plugin's tables. The login needs only to read and write rows, as the application role `prismrag_app` can. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many failed deliveries to a subscription, the event is set aside for it. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:EventRetention` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How long an event delivered to every subscription is kept, for diagnosis. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a subscription's handler holds an event before another handler may take it. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker or a subscription waits for a notification before it looks anyway. |
| `Prism:Rag:Plugins:Catalogue:queue.postgres:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |

## `Prism:Rag:Plugins:Catalogue:queue.rabbitmq`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many deliveries to a subscription, an event is given up for it. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret, when the address has none. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:Prefetch` | a whole number, 1 to 1000 | `16` | How many events a host's handler of one subscription holds unacknowledged at once. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:Prefix` | text, required | `prismrag` | What the names of the plugin's exchanges and queues begin with, so that one broker can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the broker removes its queue. |
| `Prism:Rag:Plugins:Catalogue:queue.rabbitmq:Url` | a URI, required | `amqp://localhost:5672/` | The broker, such as `amqp://prismrag@rabbitmq:5672/`, with the virtual host as its path. |

## `Prism:Rag:Plugins:Catalogue:sandbox.container`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:sandbox.container:Cpus` | a number | `1` | How many CPUs a run may use. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:Endpoint` | a URI | none | The Docker Engine API's address, or null for the platform's default socket or pipe. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:JavaScriptImage` | text | `node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb` | The image JavaScript runs in, pinned by digest. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:MaxFilesMb` | a whole number | `10` | The most bytes of files a run may leave, in MiB. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:MaxOutputKb` | a whole number | `1024` | The most standard output and standard error kept, each, in KiB. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:MemoryMb` | a whole number | `256` | How much memory a run may use, in MiB. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:Network` | text | empty | A Docker network a run that asks for the network joins; empty for none, so no run reaches the network. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:Processes` | a whole number | `64` | How many processes a run may have. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:PythonImage` | text | `python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7` | The image Python runs in, pinned by digest. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:TimeoutSeconds` | a whole number | `30` | How long a run may take unless its request says less. |
| `Prism:Rag:Plugins:Catalogue:sandbox.container:WarmPool` | a whole number | `1` | How many containers of each language are made ahead, ready to run. |

## `Prism:Rag:Plugins:Catalogue:sandbox.remote`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:sandbox.remote:Languages:*` | a list of text | `python`, `javascript` | The languages the executor runs. |
| `Prism:Rag:Plugins:Catalogue:sandbox.remote:TimeoutSeconds` | a whole number | `30` | How long a run may take unless its request says less. |
| `Prism:Rag:Plugins:Catalogue:sandbox.remote:Token` | text | none | The bearer token the executor expects, if any. |
| `Prism:Rag:Plugins:Catalogue:sandbox.remote:Url` | a URI | none | The executor's address; `POST {address}/execute` runs code. |

## `Prism:Rag:Plugins:Catalogue:scanning.clamd`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:scanning.clamd:ChunkBytes` | a whole number | `65536` | The size of each chunk of the stream. |
| `Prism:Rag:Plugins:Catalogue:scanning.clamd:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long connecting may take. |
| `Prism:Rag:Plugins:Catalogue:scanning.clamd:Host` | text | `localhost` | The daemon's host name or address, for TCP; ignored when `UnixSocket` is set. |
| `Prism:Rag:Plugins:Catalogue:scanning.clamd:MaxStreamBytes` | a whole number | `26214400` | The most bytes of one file the daemon is sent: its `StreamMaxLength`, 25 MiB by default, to be set together. A larger file is not scanned, which counts as a failure of the scanner and follows the deployment's failure mode. |
| `Prism:Rag:Plugins:Catalogue:scanning.clamd:Port` | a whole number | `3310` | The daemon's TCP port. |
| `Prism:Rag:Plugins:Catalogue:scanning.clamd:UnixSocket` | text | none | The path of the daemon's Unix socket, when it is reached by one instead of TCP. |

## `Prism:Rag:Plugins:Catalogue:search.azure-ai-search`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:Analyzer` | text, required | `standard.lucene` | The analyser of text fields that name no language of their own: one of the service's, such as `standard.lucene` or `en.microsoft`. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:ApiKey` | text | none | An admin API key of the service. A secret: keep it in the secret store or the environment, or use `ApiKeyFile`. Without a key, the plugin signs in with the host's Azure identity. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:ApiKeyFile` | text | none | A file that holds the API key, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:ApiVersion` | text, required | `2025-09-01` | The version of the service's REST interface. The plugin uses what every stable version since 2024-07-01 serves. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:Endpoint` | a URI, required | none | The address of the search service, such as `https://my-service.search.windows.net`. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:Exhaustive` | `true` or `false` | `false` | Whether a dense search compares every vector of the filter's records instead of walking the graph: exact, and slower on a large index. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:HnswEfConstruction` | a whole number, 100 to 1000 | `400` | The candidates considered while the vector graph is built. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:HnswEfSearch` | a whole number, 100 to 1000 | `500` | The candidates the graph considers for a search. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:HnswM` | a whole number, 4 to 10 | `4` | The HNSW links of each node of a new index's vector graph. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:IndexPrefix` | text, required | `prismrag-` | What every index name starts with, before the collection's name with its underscores as hyphens. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity to sign in with, when there is no API key. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:TokenScope` | text, required | `https://search.azure.com/.default` | The scope of the token the host's Azure identity asks for, which a sovereign cloud changes. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:VisibilityDelay` | a duration, `[d.]hh:mm:ss` | `00:00:00` | How long a write waits before it returns. The service makes what it indexed searchable within about a second; a deployment that reads its writes at once, such as the conformance kit, sets a delay. |
| `Prism:Rag:Plugins:Catalogue:search.azure-ai-search:WriteBatch` | a whole number, 1 to 1000 | `500` | How many records one indexing request writes; the service takes at most 1,000. |

## `Prism:Rag:Plugins:Catalogue:search.elasticsearch`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Endpoint` | a URI, required | `http://localhost:9200/` | The address of Elasticsearch's REST interface, port 9200 unless it was changed. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:HnswEfConstruction` | a whole number, 2 to 3200 | `100` | The candidates considered while the vector graph is built. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:HnswM` | a whole number, 2 to 512 | `16` | The HNSW links of each node of a new index's vector graph. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:IndexPrefix` | text, required | `prismrag_` | What every index name starts with, before the collection's name, so that one cluster can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose text is analysed apart, as ISO 639 codes, each with Elasticsearch's built-in analyser for it (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by the standard analyser. A query is analysed in each, and matches each record in the record's own. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:NumCandidates` | a whole number, 1 to 10000 | `200` | The candidates the vector index considers on each shard, at least the neighbours a search asks for. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Password` | text | none | The password of basic authentication. `PasswordFile` is preferred, so that it is not in the environment. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:PasswordFile` | text | none | A file that holds the password, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:RefreshOnWrite` | `true` or `false` | `true` | Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Replicas` | a whole number, 0 to 16 | `1` | The replicas of each shard of a new index. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Shards` | a whole number, 1 to 1024 | `1` | The primary shards of a new index. A workspace's records lie in one of them, chosen by its id. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take; a bulk write or a deletion by filter of many records takes longest. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:Username` | text | none | The user of basic authentication, if the cluster asks for one. |
| `Prism:Rag:Plugins:Catalogue:search.elasticsearch:WriteBatch` | a whole number, 1 to 10000 | `500` | How many records one bulk request writes. |

## `Prism:Rag:Plugins:Catalogue:search.opensearch`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Endpoint` | a URI, required | `http://localhost:9200/` | The address of OpenSearch's REST interface, port 9200 unless it was changed. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:HnswEfConstruction` | a whole number, 2 to 3200 | `100` | The candidates considered while the vector graph is built. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:HnswM` | a whole number, 2 to 512 | `16` | The HNSW links of each node of a new index's vector graph. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:IndexPrefix` | text, required | `prismrag_` | What every index name starts with, before the collection's name, so that one cluster can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose text is analysed apart, as ISO 639 codes, each with OpenSearch's built-in analyser for it (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by the standard analyser. A query is analysed in each, and matches each record in the record's own. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:NumCandidates` | a whole number, 1 to 10000 | `200` | The candidates the vector index considers on each shard, at least the neighbours a search asks for. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Password` | text | none | The password of basic authentication. `PasswordFile` is preferred, so that it is not in the environment. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:PasswordFile` | text | none | A file that holds the password, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:RefreshOnWrite` | `true` or `false` | `true` | Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Replicas` | a whole number, 0 to 16 | `1` | The replicas of each shard of a new index. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Shards` | a whole number, 1 to 1024 | `1` | The primary shards of a new index. A workspace's records lie in one of them, chosen by its id. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take; a bulk write or a deletion by filter of many records takes longest. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:Username` | text | none | The user of basic authentication, if the cluster asks for one. |
| `Prism:Rag:Plugins:Catalogue:search.opensearch:WriteBatch` | a whole number, 1 to 10000 | `500` | How many records one bulk request writes. |

## `Prism:Rag:Plugins:Catalogue:search.postgres`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:search.postgres:ApplicationRole` | text | `prismrag_app` | The role each transaction takes, which owns no collection and so cannot get past their row-level security. Empty to stay the login's own role, for a login that is the application role. |
| `Prism:Rag:Plugins:Catalogue:search.postgres:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator installed the plugin's functions. The login needs only to read and write rows, as the application role can. |
| `Prism:Rag:Plugins:Catalogue:search.postgres:HnswEfConstruction` | a whole number, 4 to 1000 | `64` | The HNSW parameter `ef_construction` of a new collection: the candidates considered while building. |
| `Prism:Rag:Plugins:Catalogue:search.postgres:HnswEfSearch` | a whole number, 1 to 1000 | `100` | The HNSW parameter `ef_search`: the candidates a dense search considers. Raised to the K asked for when that is larger. |
| `Prism:Rag:Plugins:Catalogue:search.postgres:HnswM` | a whole number, 2 to 100 | `16` | The HNSW parameter `m` of a new collection: the links of each node. |
| `Prism:Rag:Plugins:Catalogue:search.postgres:Partitions` | a whole number, 1 to 256 | `8` | The number of hash partitions of a new collection. Existing collections keep theirs. |
| `Prism:Rag:Plugins:Catalogue:search.postgres:StatementTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a statement may run before the database stops it. |

## `Prism:Rag:Plugins:Catalogue:search.qdrant`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:search.qdrant:ApiKey` | text | none | The API key Qdrant asks for, if it asks for one. A secret: keep it in the secret store or the environment. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:Endpoint` | a URI, required | `http://localhost:6334/` | The address of Qdrant's gRPC port, 6334 unless it was changed. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:HnswEf` | a whole number, 1 to 1000 | `128` | The candidates a dense search considers. Raised to the K asked for when that is larger. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:HnswEfConstruct` | a whole number, 4 to 1000 | `100` | The HNSW parameter `ef_construct` of a new collection: the candidates considered while building. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:HnswM` | a whole number, 0 to 100 | `0` | The HNSW links of each node of a new collection's graph over every workspace. Zero, the default, builds none: every search names its workspace, which has a graph of its own (`PayloadM`). |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose stems the lexical leg keeps apart, as ISO 639 codes. A record in one of them is analysed in it; any other record is analysed without stemming. A query is analysed once in each, and matches each record in the record's own, as the PostgreSQL store does. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:MaximumOrderedScan` | a whole number, 1 to 10000000 | `200000` | The most records a scan in a given order reads. Qdrant orders by one numeric field only, so the plugin reads the records of the scan and orders them itself: a scan of a document's chunks, not of a whole store. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:PayloadM` | a whole number, 1 to 100 | `16` | The HNSW links of each node of the graph each workspace has in a new collection. |
| `Prism:Rag:Plugins:Catalogue:search.qdrant:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a call to Qdrant may take. |

## `Prism:Rag:Plugins:Catalogue:search.vectordata`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:search.vectordata:CollectionPrefix` | text, required | `prismrag_` | What every collection's name starts with in the connector, before the platform's name. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:ConnectionString` | text | none | The PostgreSQL connection string of the pgvector connector. A secret: keep it in the secret store or the environment. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:Connector` | one of `InMemory`, `Postgres`, `Service` | `InMemory` | The connector the records are kept in. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:IndexKind` | one of `Flat`, `Hnsw` | `Flat` | How the connector finds the nearest vectors. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:MaximumCandidates` | a whole number, 1 to 100000 | `10000` | The most candidates a dense search asks the connector for. A search whose filter the plugin applies itself asks for more neighbours, four times as many each round, until enough pass or this many were read. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:MaximumScopeRead` | a whole number, 1 to 10000000 | `200000` | The most records an ordered scan, a count by value or a patch reads. The connector cannot order by a field of the platform's, so the plugin reads the records of the scope and orders them itself: a document's chunks, not a whole store. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:ReadBatch` | a whole number, 1 to 10000 | `1000` | How many records the plugin reads from the connector at a time while it scans a scope. |
| `Prism:Rag:Plugins:Catalogue:search.vectordata:ServiceKey` | text | none | The key of the `VectorStore` service the deployment registered, or null for the one registered without a key. |

## `Prism:Rag:Plugins:Catalogue:secrets.aws`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:secrets.aws:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment. |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:ForceDeleteWithoutRecovery` | `true` or `false` | `false` | Whether a deleted secret is removed at once. Off by default: Secrets Manager keeps it for its recovery window (`RecoveryWindowDays`), during which it cannot be read. |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:KeyId` | text, required | empty | The KMS key that makes and wraps the data keys: its id, ARN or alias (`alias/…`). |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:RecoveryWindowDays` | a whole number, 7 to 30 | `7` | How many days a deleted secret can be restored, when it is not removed at once. |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:Region` | text, required | `us-east-1` | The region of the key and the secrets. |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:secrets.aws:ServiceUrl` | a URI | none | The address of a compatible endpoint for both services, such as a local emulator; empty for AWS itself. |

## `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault:ApiVersion` | text | none | The version of Key Vault's interface to call, such as `7.6`, for a vault that does not yet serve the newest one (a sovereign cloud, Azure Stack Hub); empty for the newest the client knows. |
| `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault:KeyName` | text, required | `prismrag-secrets` | The RSA key that wraps the data keys. The plugin creates it when it is missing, if it may. |
| `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault:KeySize` | a whole number, 2048 to 4096 | `3072` | The size of a new version of the key, in bits. |
| `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity; empty for the host's default identity. |
| `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault:PurgeOnDelete` | `true` or `false` | `false` | Whether a deleted secret is also purged, so that nothing of it is kept for the vault's retention period. Needs the purge permission. |
| `Prism:Rag:Plugins:Catalogue:secrets.azure-key-vault:VaultUri` | a URI, required | none | The address of the vault, such as `https://my-vault.vault.azure.net/`. |

## `Prism:Rag:Plugins:Catalogue:secrets.dataprotection`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:secrets.dataprotection:CertificatePassword` | text | none | The password of the certificate file, if it has one. |
| `Prism:Rag:Plugins:Catalogue:secrets.dataprotection:CertificatePath` | text | none | The certificate file (PKCS #12) for `Certificate`. |
| `Prism:Rag:Plugins:Catalogue:secrets.dataprotection:ConnectionString` | text, required | empty | The platform's database, whose migrator created the plugin's tables. The login needs only to read and write rows. |
| `Prism:Rag:Plugins:Catalogue:secrets.dataprotection:Key` | text | none | The key-encryption key for `Key`: 32 bytes, base64-encoded. Supplied from the environment, never stored in the database. |
| `Prism:Rag:Plugins:Catalogue:secrets.dataprotection:KeyEncryption` | one of `None`, `Key`, `Certificate` | `None` | What protects the key ring. Production refuses `None`. |
| `Prism:Rag:Plugins:Catalogue:secrets.dataprotection:KeyLifetime` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a key of the ring is used for new secrets before a new one takes over. Old keys stay to read old secrets. |

## `Prism:Rag:Plugins:Catalogue:secrets.vault`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:secrets.vault:Address` | a URI, required | `http://localhost:8200/` | The address of Vault, such as `https://vault.internal:8200`. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:KvMount` | text, required | `secret` | Where the KV version 2 engine that keeps the entries is mounted. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:KvPath` | text, required | `prismrag` | The folder of the KV engine the entries are kept in. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:Namespace` | text | none | The Vault namespace, for Vault Enterprise or OpenBao namespaces; empty for none. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a call to Vault may take. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:Token` | text | none | The token the plugin calls Vault with. `TokenFile` is preferred: an agent keeps a file's token renewed. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:TokenFile` | text | none | A file that holds the token, read before every call, such as the sink of a Vault agent. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:TransitKey` | text, required | `prismrag-secrets` | The transit key that wraps the data keys. The plugin creates it when it is missing, if its policy allows. |
| `Prism:Rag:Plugins:Catalogue:secrets.vault:TransitMount` | text, required | `transit` | Where the transit engine is mounted. |

## `Prism:Rag:Plugins:Catalogue:storage.azure-blob`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:BlockSizeMegabytes` | a whole number, 1 to 4000 | `8` | The size of each staged block, in MiB: the memory one upload holds. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:ConnectionString` | text | none | A connection string of the storage account. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:Container` | text, required | empty | The container the blobs are kept in. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:CreateContainer` | `true` or `false` | `false` | Creates the container when it does not exist. Off by default: a container is normally made by its operator. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:Prefix` | text | none | A prefix put before every key, so that one container can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:storage.azure-blob:ServiceUri` | a URI | none | The blob address of the account, such as `https://account.blob.core.windows.net`, reached with the identity of the host (a managed identity, a workload identity, or the developer's sign-in) when no connection string is given. |

## `Prism:Rag:Plugins:Catalogue:storage.filesystem`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:storage.filesystem:FsyncOnWrite` | `true` or `false` | `true` | Whether a write is flushed to the disk before it counts as done, so that a power failure cannot lose a blob the caller was told was stored. On by default; off trades that for speed. |
| `Prism:Rag:Plugins:Catalogue:storage.filesystem:Root` | text, required | empty | The directory the blobs are kept under. It is created when it does not exist. Every host that shares the blobs points at the same directory, on a shared volume when they run on more than one machine. |

## `Prism:Rag:Plugins:Catalogue:storage.gcs`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:storage.gcs:BaseUri` | a URI | none | The address of the JSON API, such as an emulator's `http://gcs:4443/storage/v1/`. Empty for Google's. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:Bucket` | text, required | empty | The bucket the blobs are kept in. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:ChunkSizeMegabytes` | a whole number, 1 to 512 | `8` | The size of each chunk of a resumable upload, in MiB: the memory one upload holds. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:CreateBucket` | `true` or `false` | `false` | Creates the bucket when it does not exist, in `ProjectId`. Off by default. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:CredentialsFile` | text | none | A service account key file. Empty to use the application default credentials of the environment (the workload identity or the instance's service account), which sign read URLs through the IAM API. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:Prefix` | text | none | A prefix put before every key, so that one bucket can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:ProjectId` | text | none | The project a bucket is created in. |
| `Prism:Rag:Plugins:Catalogue:storage.gcs:Unauthenticated` | `true` or `false` | `false` | Sends no credentials, for an emulator. Read URLs are then not signed. |

## `Prism:Rag:Plugins:Catalogue:storage.s3`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:storage.s3:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment (an instance or pod role). |
| `Prism:Rag:Plugins:Catalogue:storage.s3:Bucket` | text, required | empty | The bucket the blobs are kept in. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:CreateBucket` | `true` or `false` | `false` | Creates the bucket at start-up when it does not exist. Off by default: a bucket is normally made by its operator. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:ForcePathStyle` | `true` or `false` | none | Addresses the bucket in the path (`host/bucket/key`) instead of the host name. Most compatible servers need it; it is on whenever `ServiceUrl` is set and this is not set to false. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:PartSizeMegabytes` | a whole number, 5 to 512 | `16` | The size of each part of a multipart upload, in MiB: the memory one upload holds. S3 asks for at least 5; an object of up to 10,000 parts can be written, so 16 MiB allows objects of 156 GiB. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:Prefix` | text | none | A prefix put before every key, so that one bucket can serve several deployments. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:Region` | text, required | `us-east-1` | The region of the bucket, which also signs requests to a compatible server. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `Prism:Rag:Plugins:Catalogue:storage.s3:ServiceUrl` | a URI | none | The address of an S3-compatible server, such as `http://objectstore:9000`. Empty for Amazon S3 itself, which is then reached in `Region`. |

## `Prism:Rag:Plugins:Catalogue:websearch.brave`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:websearch.brave:Endpoint` | a URI | `https://api.search.brave.com/res/v1/` | The address of the Brave Search API. |
| `Prism:Rag:Plugins:Catalogue:websearch.brave:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a search may take. |

## `Prism:Rag:Plugins:Catalogue:websearch.searxng`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:websearch.searxng:Endpoint` | a URI | none | The address of the SearXNG instance; searches fail until it is set. |
| `Prism:Rag:Plugins:Catalogue:websearch.searxng:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a search may take. |

## `Prism:Rag:Plugins:Catalogue:workflowhost.inprocess`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:workflowhost.inprocess:LeaseDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a lease lasts without renewal; a replica renews it at a third of that, and looks for runs to take at half of it. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.inprocess:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How often an observer reads again when no notification woke it. Real time, not the host's clock. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.inprocess:Replica` | text | none | The name of the replica, unique among the replicas; the machine and the process unless set. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.inprocess:SegmentTimeLimit` | a duration, `[d.]hh:mm:ss` | `00:30:00` | The longest one execution segment may run, on the host's clock (design document 04, section 6.6): a run still executing then fails with `TimeLimitCode`. A suspension ends a segment, and a reply starts another. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.inprocess:SweepBatch` | a whole number | `20` | How many runs one look takes at most. |

## `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:ApplicationRole` | text | none | The role the stores' sessions take, so that the row-level policies apply; empty for the platform's. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:ApprovalSweepInterval` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:00:30` | How often Prism Workflow's sweeper applies the expiry of approvals set by policy. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:ClaimBatchSize` | a whole number, 1 to 1000 | `10` | How many instances one claim of the dispatcher takes at most. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:ConnectionString` | text | none | The database of Prism Workflow's stores: the platform's own, whose migrator created the schema `prism_workflow`. Empty, the default, for the platform's connection string. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:InstanceInterface` | `true` or `false` | `false` | Whether Prism Workflow's own instance interface is mapped under `/internal/prism-workflow` (FR-EXT-010): read only, for platform administrators, so that a run is found by its run id (the instance's correlation id) beside the instances of Prism Workflow's other hosts. Off by default. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:LeaseDuration` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:01:00` | How long a lease lasts; it is renewed at a third of that. A replica that died is taken over after it. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:MaximumConcurrentRuns` | a whole number, 1 to 10000 | `100` | How many runs one replica executes at once. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:ObserveInterval` | a duration, `[d.]hh:mm:ss`, 00:00:00.010 to 00:01:00 | `00:00:00.2500000` | How often an observer reads a run's events that another replica stores; this replica's wake it at once. |
| `Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow:Replica` | text | none | The replica's name, as its leases carry it; the machine and process when empty. |

## `Prism:Rag:Plugins:EventBus`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:EventBus:Options:AdministrationConnectionString` | text | none | The connection string of the namespace's management endpoint, when it differs from `ConnectionString`, as it does for the local emulator. |
| `Prism:Rag:Plugins:EventBus:Options:ConcurrentHandlers` | a whole number, 1 to 100 | `4` | How many events one handler of a subscription handles at once. |
| `Prism:Rag:Plugins:EventBus:Options:ConnectionString` | text | none | A connection string of the namespace. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:EventBus:Options:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `Prism:Rag:Plugins:EventBus:Options:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a connection to the server may take to open; a busy host's first connection can take seconds. |
| `Prism:Rag:Plugins:EventBus:Options:CredentialsFile` | text | none | A NATS credentials file (a user JWT and its key), instead of a user name and password. |
| `Prism:Rag:Plugins:EventBus:Options:EventMaximumDeliveries` | a whole number, 1 to 2000 | `20` | After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten. |
| `Prism:Rag:Plugins:EventBus:Options:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:EventBus:Options:EventRetention` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an event waits for its subscriptions, at most. |
| `Prism:Rag:Plugins:EventBus:Options:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:EventBus:Options:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs. |
| `Prism:Rag:Plugins:EventBus:Options:FullyQualifiedNamespace` | text | none | The namespace, such as `prismrag.servicebus.windows.net`, reached with the host's identity when no connection string is given. |
| `Prism:Rag:Plugins:EventBus:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `Prism:Rag:Plugins:EventBus:Options:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `Prism:Rag:Plugins:EventBus:Options:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret. |
| `Prism:Rag:Plugins:EventBus:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `Prism:Rag:Plugins:EventBus:Options:Prefetch` | a whole number, 1 to 1000 | `16` | How many events a host's handler of one subscription holds unacknowledged at once. |
| `Prism:Rag:Plugins:EventBus:Options:Prefix` | text, required | `prismrag` | What the names of the plugin's topics begin with, so that one namespace can serve several deployments. |
| `Prism:Rag:Plugins:EventBus:Options:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |
| `Prism:Rag:Plugins:EventBus:Options:Replicas` | a whole number, 1 to 5 | `1` | The replicas of each stream, in a cluster. |
| `Prism:Rag:Plugins:EventBus:Options:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the service removes it; at least five minutes. |
| `Prism:Rag:Plugins:EventBus:Options:Url` | a URI, required | `nats://localhost:4222/` | The server, such as `nats://nats:4222`. |
| `Prism:Rag:Plugins:EventBus:Options:Username` | text | none | A user name, with `PasswordFile`. |
| `Prism:Rag:Plugins:EventBus:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `EventBus` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:JobQueue`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:JobQueue:Options:AdministrationConnectionString` | text | none | The connection string of the namespace's management endpoint, when it differs from `ConnectionString`, as it does for the local emulator. |
| `Prism:Rag:Plugins:JobQueue:Options:ConcurrentHandlers` | a whole number, 1 to 100 | `4` | How many events one handler of a subscription handles at once. |
| `Prism:Rag:Plugins:JobQueue:Options:ConnectionString` | text | none | A connection string of the namespace. `ConnectionStringFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:JobQueue:Options:ConnectionStringFile` | text | none | A file that holds the connection string, such as a mounted secret. |
| `Prism:Rag:Plugins:JobQueue:Options:ConnectTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:15` | How long a connection to the server may take to open; a busy host's first connection can take seconds. |
| `Prism:Rag:Plugins:JobQueue:Options:CredentialsFile` | text | none | A NATS credentials file (a user JWT and its key), instead of a user name and password. |
| `Prism:Rag:Plugins:JobQueue:Options:EventMaximumDeliveries` | a whole number, 1 to 2000 | `20` | After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten. |
| `Prism:Rag:Plugins:JobQueue:Options:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:JobQueue:Options:EventRetention` | a duration, `[d.]hh:mm:ss` | `7.00:00:00` | How long an event waits for its subscriptions, at most. |
| `Prism:Rag:Plugins:JobQueue:Options:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:JobQueue:Options:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs. |
| `Prism:Rag:Plugins:JobQueue:Options:FullyQualifiedNamespace` | text | none | The namespace, such as `prismrag.servicebus.windows.net`, reached with the host's identity when no connection string is given. |
| `Prism:Rag:Plugins:JobQueue:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's. |
| `Prism:Rag:Plugins:JobQueue:Options:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `Prism:Rag:Plugins:JobQueue:Options:PasswordFile` | text | none | A file that holds the user's password, such as a mounted secret. |
| `Prism:Rag:Plugins:JobQueue:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker waits for a signal before it looks for work anyway. |
| `Prism:Rag:Plugins:JobQueue:Options:Prefetch` | a whole number, 1 to 1000 | `16` | How many events a host's handler of one subscription holds unacknowledged at once. |
| `Prism:Rag:Plugins:JobQueue:Options:Prefix` | text, required | `prismrag` | What the names of the plugin's topics begin with, so that one namespace can serve several deployments. |
| `Prism:Rag:Plugins:JobQueue:Options:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |
| `Prism:Rag:Plugins:JobQueue:Options:Replicas` | a whole number, 1 to 5 | `1` | The replicas of each stream, in a cluster. |
| `Prism:Rag:Plugins:JobQueue:Options:SubscriptionInactivity` | a duration, `[d.]hh:mm:ss` | `1.00:00:00` | How long a subscription that no host reads from is kept before the service removes it; at least five minutes. |
| `Prism:Rag:Plugins:JobQueue:Options:Url` | a URI, required | `nats://localhost:4222/` | The server, such as `nats://nats:4222`. |
| `Prism:Rag:Plugins:JobQueue:Options:Username` | text | none | A user name, with `PasswordFile`. |
| `Prism:Rag:Plugins:JobQueue:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `JobQueue` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:Leases`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Leases:Options:Configuration` | text, required | `localhost:6379` | The server, in the client's configuration form, such as `valkey:6379` or `cache:6380,ssl=true`. |
| `Prism:Rag:Plugins:Leases:Options:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator created the plugin's tables. The login needs only to read and write rows, as the application role `prismrag_app` can. |
| `Prism:Rag:Plugins:Leases:Options:EventMaximumDeliveries` | a whole number, 1 to 1000 | `20` | After this many failed deliveries to a subscription, the event is set aside for it. |
| `Prism:Rag:Plugins:Leases:Options:EventMaximumRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:05:00` | The longest wait between deliveries of an event. |
| `Prism:Rag:Plugins:Leases:Options:EventRetention` | a duration, `[d.]hh:mm:ss` | `01:00:00` | How long an event delivered to every subscription is kept, for diagnosis. |
| `Prism:Rag:Plugins:Leases:Options:EventRetryDelay` | a duration, `[d.]hh:mm:ss` | `00:00:01` | The wait after an event's first failed delivery; it doubles with every further one. |
| `Prism:Rag:Plugins:Leases:Options:EventVisibilityTimeout` | a duration, `[d.]hh:mm:ss` | `00:05:00` | How long a subscription's handler holds an event before another handler may take it. |
| `Prism:Rag:Plugins:Leases:Options:KeyPrefix` | text, required | `prismrag:` | What every key the platform writes begins with, so that one server can serve several deployments. |
| `Prism:Rag:Plugins:Leases:Options:MaximumLeases` | a whole number, 1 to 1000 | `10` | How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy. |
| `Prism:Rag:Plugins:Leases:Options:PasswordFile` | text | none | A file that holds the server's password, such as a mounted secret. |
| `Prism:Rag:Plugins:Leases:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a worker or a subscription waits for a notification before it looks anyway. |
| `Prism:Rag:Plugins:Leases:Options:ReaperInterval` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events. |
| `Prism:Rag:Plugins:Leases:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `Leases` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:Load`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Load:AllowList` | a list of text | none | The SHA-256 hashes, in hexadecimal, of the plugin assemblies that may be loaded dynamically. |
| `Prism:Rag:Plugins:Load:AllowList:*` | a list of text | none | The SHA-256 hashes, in hexadecimal, of the plugin assemblies that may be loaded dynamically. |
| `Prism:Rag:Plugins:Load:DynamicDirectory` | text | none | The folder dynamically loaded plugins are read from, one sub-folder per plugin id. Null, the default, switches dynamic loading off. A relative path is taken from the content root of the host. |
| `Prism:Rag:Plugins:Load:Enabled` | a list of text | none | The ids of the plugins to load. A plugin that is present but not listed stays disabled. |
| `Prism:Rag:Plugins:Load:Enabled:*` | a list of text | none | The ids of the plugins to load. A plugin that is present but not listed stays disabled. |

## `Prism:Rag:Plugins:Sandbox`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:Sandbox:Options:Cpus` | a number | `1` | How many CPUs a run may use. |
| `Prism:Rag:Plugins:Sandbox:Options:Endpoint` | a URI | none | The Docker Engine API's address, or null for the platform's default socket or pipe. |
| `Prism:Rag:Plugins:Sandbox:Options:JavaScriptImage` | text | `node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb` | The image JavaScript runs in, pinned by digest. |
| `Prism:Rag:Plugins:Sandbox:Options:Languages:*` | a list of text | `python`, `javascript` | The languages the executor runs. |
| `Prism:Rag:Plugins:Sandbox:Options:MaxFilesMb` | a whole number | `10` | The most bytes of files a run may leave, in MiB. |
| `Prism:Rag:Plugins:Sandbox:Options:MaxOutputKb` | a whole number | `1024` | The most standard output and standard error kept, each, in KiB. |
| `Prism:Rag:Plugins:Sandbox:Options:MemoryMb` | a whole number | `256` | How much memory a run may use, in MiB. |
| `Prism:Rag:Plugins:Sandbox:Options:Network` | text | empty | A Docker network a run that asks for the network joins; empty for none, so no run reaches the network. |
| `Prism:Rag:Plugins:Sandbox:Options:Processes` | a whole number | `64` | How many processes a run may have. |
| `Prism:Rag:Plugins:Sandbox:Options:PythonImage` | text | `python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7` | The image Python runs in, pinned by digest. |
| `Prism:Rag:Plugins:Sandbox:Options:TimeoutSeconds` | a whole number | `30` | How long a run may take unless its request says less. |
| `Prism:Rag:Plugins:Sandbox:Options:Token` | text | none | The bearer token the executor expects, if any. |
| `Prism:Rag:Plugins:Sandbox:Options:Url` | a URI | none | The executor's address; `POST {address}/execute` runs code. |
| `Prism:Rag:Plugins:Sandbox:Options:WarmPool` | a whole number | `1` | How many containers of each language are made ahead, ready to run. |
| `Prism:Rag:Plugins:Sandbox:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `Sandbox` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:SearchIndex`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:SearchIndex:Options:Analyzer` | text, required | `standard.lucene` | The analyser of text fields that name no language of their own: one of the service's, such as `standard.lucene` or `en.microsoft`. |
| `Prism:Rag:Plugins:SearchIndex:Options:ApiKey` | text | none | An admin API key of the service. A secret: keep it in the secret store or the environment, or use `ApiKeyFile`. Without a key, the plugin signs in with the host's Azure identity. |
| `Prism:Rag:Plugins:SearchIndex:Options:ApiKeyFile` | text | none | A file that holds the API key, such as a mounted secret. |
| `Prism:Rag:Plugins:SearchIndex:Options:ApiVersion` | text, required | `2025-09-01` | The version of the service's REST interface. The plugin uses what every stable version since 2024-07-01 serves. |
| `Prism:Rag:Plugins:SearchIndex:Options:ApplicationRole` | text | `prismrag_app` | The role each transaction takes, which owns no collection and so cannot get past their row-level security. Empty to stay the login's own role, for a login that is the application role. |
| `Prism:Rag:Plugins:SearchIndex:Options:CollectionPrefix` | text, required | `prismrag_` | What every collection's name starts with in the connector, before the platform's name. |
| `Prism:Rag:Plugins:SearchIndex:Options:ConnectionString` | text, required | empty | The database: the platform's own, whose migrator installed the plugin's functions. The login needs only to read and write rows, as the application role can. |
| `Prism:Rag:Plugins:SearchIndex:Options:Connector` | one of `InMemory`, `Postgres`, `Service` | `InMemory` | The connector the records are kept in. |
| `Prism:Rag:Plugins:SearchIndex:Options:Endpoint` | a URI, required | none | The address of the search service, such as `https://my-service.search.windows.net`. |
| `Prism:Rag:Plugins:SearchIndex:Options:Exhaustive` | `true` or `false` | `false` | Whether a dense search compares every vector of the filter's records instead of walking the graph: exact, and slower on a large index. |
| `Prism:Rag:Plugins:SearchIndex:Options:HnswEf` | a whole number, 1 to 1000 | `128` | The candidates a dense search considers. Raised to the K asked for when that is larger. |
| `Prism:Rag:Plugins:SearchIndex:Options:HnswEfConstruct` | a whole number, 4 to 1000 | `100` | The HNSW parameter `ef_construct` of a new collection: the candidates considered while building. |
| `Prism:Rag:Plugins:SearchIndex:Options:HnswEfConstruction` | a whole number, 100 to 1000 | `400` | The candidates considered while the vector graph is built. |
| `Prism:Rag:Plugins:SearchIndex:Options:HnswEfSearch` | a whole number, 100 to 1000 | `500` | The candidates the graph considers for a search. |
| `Prism:Rag:Plugins:SearchIndex:Options:HnswM` | a whole number, 4 to 10 | `4` | The HNSW links of each node of a new index's vector graph. |
| `Prism:Rag:Plugins:SearchIndex:Options:IndexKind` | one of `Flat`, `Hnsw` | `Flat` | How the connector finds the nearest vectors. |
| `Prism:Rag:Plugins:SearchIndex:Options:IndexPrefix` | text, required | `prismrag-` | What every index name starts with, before the collection's name with its underscores as hyphens. |
| `Prism:Rag:Plugins:SearchIndex:Options:Languages:*` | a list of text, at least 1 | `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko` | The languages whose text is analysed apart, as ISO 639 codes, each with Elasticsearch's built-in analyser for it (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by the standard analyser. A query is analysed in each, and matches each record in the record's own. |
| `Prism:Rag:Plugins:SearchIndex:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity to sign in with, when there is no API key. |
| `Prism:Rag:Plugins:SearchIndex:Options:MaximumCandidates` | a whole number, 1 to 100000 | `10000` | The most candidates a dense search asks the connector for. A search whose filter the plugin applies itself asks for more neighbours, four times as many each round, until enough pass or this many were read. |
| `Prism:Rag:Plugins:SearchIndex:Options:MaximumOrderedScan` | a whole number, 1 to 10000000 | `200000` | The most records a scan in a given order reads. Qdrant orders by one numeric field only, so the plugin reads the records of the scan and orders them itself: a scan of a document's chunks, not of a whole store. |
| `Prism:Rag:Plugins:SearchIndex:Options:MaximumScopeRead` | a whole number, 1 to 10000000 | `200000` | The most records an ordered scan, a count by value or a patch reads. The connector cannot order by a field of the platform's, so the plugin reads the records of the scope and orders them itself: a document's chunks, not a whole store. |
| `Prism:Rag:Plugins:SearchIndex:Options:NumCandidates` | a whole number, 1 to 10000 | `200` | The candidates the vector index considers on each shard, at least the neighbours a search asks for. |
| `Prism:Rag:Plugins:SearchIndex:Options:Partitions` | a whole number, 1 to 256 | `8` | The number of hash partitions of a new collection. Existing collections keep theirs. |
| `Prism:Rag:Plugins:SearchIndex:Options:Password` | text | none | The password of basic authentication. `PasswordFile` is preferred, so that it is not in the environment. |
| `Prism:Rag:Plugins:SearchIndex:Options:PasswordFile` | text | none | A file that holds the password, such as a mounted secret. |
| `Prism:Rag:Plugins:SearchIndex:Options:PayloadM` | a whole number, 1 to 100 | `16` | The HNSW links of each node of the graph each workspace has in a new collection. |
| `Prism:Rag:Plugins:SearchIndex:Options:ReadBatch` | a whole number, 1 to 10000 | `1000` | How many records the plugin reads from the connector at a time while it scans a scope. |
| `Prism:Rag:Plugins:SearchIndex:Options:RefreshOnWrite` | `true` or `false` | `true` | Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes. |
| `Prism:Rag:Plugins:SearchIndex:Options:Replicas` | a whole number, 0 to 16 | `1` | The replicas of each shard of a new index. |
| `Prism:Rag:Plugins:SearchIndex:Options:ServiceKey` | text | none | The key of the `VectorStore` service the deployment registered, or null for the one registered without a key. |
| `Prism:Rag:Plugins:SearchIndex:Options:Shards` | a whole number, 1 to 1024 | `1` | The primary shards of a new index. A workspace's records lie in one of them, chosen by its id. |
| `Prism:Rag:Plugins:SearchIndex:Options:StatementTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a statement may run before the database stops it. |
| `Prism:Rag:Plugins:SearchIndex:Options:Timeout` | a duration, `[d.]hh:mm:ss` | `00:01:00` | The longest a call may take. |
| `Prism:Rag:Plugins:SearchIndex:Options:TokenScope` | text, required | `https://search.azure.com/.default` | The scope of the token the host's Azure identity asks for, which a sovereign cloud changes. |
| `Prism:Rag:Plugins:SearchIndex:Options:Username` | text | none | The user of basic authentication, if the cluster asks for one. |
| `Prism:Rag:Plugins:SearchIndex:Options:VisibilityDelay` | a duration, `[d.]hh:mm:ss` | `00:00:00` | How long a write waits before it returns. The service makes what it indexed searchable within about a second; a deployment that reads its writes at once, such as the conformance kit, sets a delay. |
| `Prism:Rag:Plugins:SearchIndex:Options:WriteBatch` | a whole number, 1 to 1000 | `500` | How many records one indexing request writes; the service takes at most 1,000. |
| `Prism:Rag:Plugins:SearchIndex:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `SearchIndex` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:SecretStore`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:SecretStore:Options:AccessKeyId` | text | none | The access key id. Empty to use the credentials of the environment. |
| `Prism:Rag:Plugins:SecretStore:Options:Address` | a URI, required | `http://localhost:8200/` | The address of Vault, such as `https://vault.internal:8200`. |
| `Prism:Rag:Plugins:SecretStore:Options:ApiVersion` | text | none | The version of Key Vault's interface to call, such as `7.6`, for a vault that does not yet serve the newest one (a sovereign cloud, Azure Stack Hub); empty for the newest the client knows. |
| `Prism:Rag:Plugins:SecretStore:Options:CertificatePassword` | text | none | The password of the certificate file, if it has one. |
| `Prism:Rag:Plugins:SecretStore:Options:CertificatePath` | text | none | The certificate file (PKCS #12) for `Certificate`. |
| `Prism:Rag:Plugins:SecretStore:Options:ConnectionString` | text, required | empty | The platform's database, whose migrator created the plugin's tables. The login needs only to read and write rows. |
| `Prism:Rag:Plugins:SecretStore:Options:ForceDeleteWithoutRecovery` | `true` or `false` | `false` | Whether a deleted secret is removed at once. Off by default: Secrets Manager keeps it for its recovery window (`RecoveryWindowDays`), during which it cannot be read. |
| `Prism:Rag:Plugins:SecretStore:Options:Key` | text | none | The key-encryption key for `Key`: 32 bytes, base64-encoded. Supplied from the environment, never stored in the database. |
| `Prism:Rag:Plugins:SecretStore:Options:KeyEncryption` | one of `None`, `Key`, `Certificate` | `None` | What protects the key ring. Production refuses `None`. |
| `Prism:Rag:Plugins:SecretStore:Options:KeyId` | text, required | empty | The KMS key that makes and wraps the data keys: its id, ARN or alias (`alias/…`). |
| `Prism:Rag:Plugins:SecretStore:Options:KeyLifetime` | a duration, `[d.]hh:mm:ss` | `90.00:00:00` | How long a key of the ring is used for new secrets before a new one takes over. Old keys stay to read old secrets. |
| `Prism:Rag:Plugins:SecretStore:Options:KeyName` | text, required | `prismrag-secrets` | The RSA key that wraps the data keys. The plugin creates it when it is missing, if it may. |
| `Prism:Rag:Plugins:SecretStore:Options:KeySize` | a whole number, 2048 to 4096 | `3072` | The size of a new version of the key, in bits. |
| `Prism:Rag:Plugins:SecretStore:Options:KvMount` | text, required | `secret` | Where the KV version 2 engine that keeps the entries is mounted. |
| `Prism:Rag:Plugins:SecretStore:Options:KvPath` | text, required | `prismrag` | The folder of the KV engine the entries are kept in. |
| `Prism:Rag:Plugins:SecretStore:Options:ManagedIdentityClientId` | text | none | The client id of a user-assigned managed identity; empty for the host's default identity. |
| `Prism:Rag:Plugins:SecretStore:Options:Namespace` | text | none | The Vault namespace, for Vault Enterprise or OpenBao namespaces; empty for none. |
| `Prism:Rag:Plugins:SecretStore:Options:PurgeOnDelete` | `true` or `false` | `false` | Whether a deleted secret is also purged, so that nothing of it is kept for the vault's retention period. Needs the purge permission. |
| `Prism:Rag:Plugins:SecretStore:Options:RecoveryWindowDays` | a whole number, 7 to 30 | `7` | How many days a deleted secret can be restored, when it is not removed at once. |
| `Prism:Rag:Plugins:SecretStore:Options:Region` | text, required | `us-east-1` | The region of the key and the secrets. |
| `Prism:Rag:Plugins:SecretStore:Options:SecretAccessKey` | text | none | The secret access key. `SecretAccessKeyFile` is preferred, so that the key is not in the environment. |
| `Prism:Rag:Plugins:SecretStore:Options:SecretAccessKeyFile` | text | none | A file that holds the secret access key, such as a mounted secret. |
| `Prism:Rag:Plugins:SecretStore:Options:ServiceUrl` | a URI | none | The address of a compatible endpoint for both services, such as a local emulator; empty for AWS itself. |
| `Prism:Rag:Plugins:SecretStore:Options:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:30` | The longest a call to Vault may take. |
| `Prism:Rag:Plugins:SecretStore:Options:Token` | text | none | The token the plugin calls Vault with. `TokenFile` is preferred: an agent keeps a file's token renewed. |
| `Prism:Rag:Plugins:SecretStore:Options:TokenFile` | text | none | A file that holds the token, read before every call, such as the sink of a Vault agent. |
| `Prism:Rag:Plugins:SecretStore:Options:TransitKey` | text, required | `prismrag-secrets` | The transit key that wraps the data keys. The plugin creates it when it is missing, if its policy allows. |
| `Prism:Rag:Plugins:SecretStore:Options:TransitMount` | text, required | `transit` | Where the transit engine is mounted. |
| `Prism:Rag:Plugins:SecretStore:Options:VaultUri` | a URI, required | none | The address of the vault, such as `https://my-vault.vault.azure.net/`. |
| `Prism:Rag:Plugins:SecretStore:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `SecretStore` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:UsageSink`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:UsageSink:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `UsageSink` port, by the provider name of its manifest. |

## `Prism:Rag:Plugins:WorkflowHost`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Plugins:WorkflowHost:Options:ApplicationRole` | text | none | The role the stores' sessions take, so that the row-level policies apply; empty for the platform's. |
| `Prism:Rag:Plugins:WorkflowHost:Options:ApprovalSweepInterval` | a duration, `[d.]hh:mm:ss`, 00:00:01 to 01:00:00 | `00:00:30` | How often Prism Workflow's sweeper applies the expiry of approvals set by policy. |
| `Prism:Rag:Plugins:WorkflowHost:Options:ClaimBatchSize` | a whole number, 1 to 1000 | `10` | How many instances one claim of the dispatcher takes at most. |
| `Prism:Rag:Plugins:WorkflowHost:Options:ConnectionString` | text | none | The database of Prism Workflow's stores: the platform's own, whose migrator created the schema `prism_workflow`. Empty, the default, for the platform's connection string. |
| `Prism:Rag:Plugins:WorkflowHost:Options:InstanceInterface` | `true` or `false` | `false` | Whether Prism Workflow's own instance interface is mapped under `/internal/prism-workflow` (FR-EXT-010): read only, for platform administrators, so that a run is found by its run id (the instance's correlation id) beside the instances of Prism Workflow's other hosts. Off by default. |
| `Prism:Rag:Plugins:WorkflowHost:Options:LeaseDuration` | a duration, `[d.]hh:mm:ss` | `00:00:30` | How long a lease lasts without renewal; a replica renews it at a third of that, and looks for runs to take at half of it. |
| `Prism:Rag:Plugins:WorkflowHost:Options:MaximumConcurrentRuns` | a whole number, 1 to 10000 | `100` | How many runs one replica executes at once. |
| `Prism:Rag:Plugins:WorkflowHost:Options:ObserveInterval` | a duration, `[d.]hh:mm:ss`, 00:00:00.010 to 00:01:00 | `00:00:00.2500000` | How often an observer reads a run's events that another replica stores; this replica's wake it at once. |
| `Prism:Rag:Plugins:WorkflowHost:Options:PollInterval` | a duration, `[d.]hh:mm:ss` | `00:00:01` | How often an observer reads again when no notification woke it. Real time, not the host's clock. |
| `Prism:Rag:Plugins:WorkflowHost:Options:Replica` | text | none | The name of the replica, unique among the replicas; the machine and the process unless set. |
| `Prism:Rag:Plugins:WorkflowHost:Options:SegmentTimeLimit` | a duration, `[d.]hh:mm:ss` | `00:30:00` | The longest one execution segment may run, on the host's clock (design document 04, section 6.6): a run still executing then fails with `TimeLimitCode`. A suspension ends a segment, and a reply starts another. |
| `Prism:Rag:Plugins:WorkflowHost:Options:SweepBatch` | a whole number | `20` | How many runs one look takes at most. |
| `Prism:Rag:Plugins:WorkflowHost:Provider` | the provider name of an enabled plugin | the one enabled plugin that implements it | The plugin that provides the `WorkflowHost` port, by the provider name of its manifest. |

## `Prism:Rag`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:PublicUrl` | text | — | The address users reach the deployment at. |

## `Prism:Rag:Redaction`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Redaction:Enabled` | `true` or `false` | `false` | Whether the redactor is on. Off by default: nothing is masked. |
| `Prism:Rag:Redaction:Patterns:*` | a list of text | none | Patterns of the deployment's own, as .NET regular expressions by name; a match is masked as `[REDACTED:name]`. |
| `Prism:Rag:Redaction:PatternSets:*` | a list of text | none | The built-in pattern sets to apply, by name (`SetNames`); when none is named, the default sets: `email`, `payment-card`, `iban` and `credentials`. |
| `Prism:Rag:Redaction:RedactLogs` | `true` or `false` | `true` | Whether log entries are redacted too, besides what is sent to a model. |

## `Prism:Rag:Retrieval`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Retrieval:Analysis:CorpusIdfShare` | a number | `0.7` | The share of the corpus's inverse document frequency; the general one stands in when the store has none. |
| `Prism:Rag:Retrieval:Analysis:EmphasisFactor` | a number | `1.5` | The factor of a capitalised or quoted term. |
| `Prism:Rag:Retrieval:Analysis:FineTextBoost` | a number | `1` | The boost of a match of a fine-grained token in `text`. |
| `Prism:Rag:Retrieval:Analysis:GeneralIdfShare` | a number | `0.3` | The share of the general inverse document frequency in a term's weight. |
| `Prism:Rag:Retrieval:Analysis:IdentifierFactor` | a number | `2` | The factor of a number or an alphanumeric identifier. |
| `Prism:Rag:Retrieval:Analysis:KeywordsBoost` | a number | `20` | The boost of an analysed match in `keywords`. |
| `Prism:Rag:Retrieval:Analysis:KeywordsExactBoost` | a number | `30` | The boost of a match in `keywords`, taken whole. |
| `Prism:Rag:Retrieval:Analysis:MainTermBoost` | a number | `5` | The boost of the group of the main terms. |
| `Prism:Rag:Retrieval:Analysis:MaximumSynonymsPerTerm` | a whole number | `3` | The most synonyms a term adds. |
| `Prism:Rag:Retrieval:Analysis:MaximumTerms` | a whole number | `32` | The most terms a query keeps, the highest-weighted. |
| `Prism:Rag:Retrieval:Analysis:MinimumShouldMatch` | a number | `0.3` | The share of the terms a record must match. |
| `Prism:Rag:Retrieval:Analysis:PhraseBoost` | a number | `1.5` | The boost of a phrase, times the larger weight of its terms. |
| `Prism:Rag:Retrieval:Analysis:PhraseSlop` | a whole number | `2` | How far apart the two terms of a proximity phrase may be. |
| `Prism:Rag:Retrieval:Analysis:QuestionsBoost` | a number | `20` | The boost of a match in `questions`. |
| `Prism:Rag:Retrieval:Analysis:StopWordFactor` | a number | `0.1` | The factor of a stop word. |
| `Prism:Rag:Retrieval:Analysis:SynonymBoost` | a number | `0.7` | The boost of the group of the synonyms. |
| `Prism:Rag:Retrieval:Analysis:SynonymWeight` | a number | `0.2` | The weight of a synonym, as a share of its term's. |
| `Prism:Rag:Retrieval:Analysis:TextBoost` | a number | `2` | The boost of a match in `text`. |
| `Prism:Rag:Retrieval:Analysis:TitleBoost` | a number | `2` | The boost of a match in `title`. |
| `Prism:Rag:Retrieval:Citations:BestShare` | a number | `0.99` | The share of the sentence's best similarity a source must reach to be kept beside it. |
| `Prism:Rag:Retrieval:Citations:Decay` | a number | `0.8` | What the threshold is multiplied by after a round that attached nothing. |
| `Prism:Rag:Retrieval:Citations:Floor` | a number | `0.3` | The threshold a round must stay above. |
| `Prism:Rag:Retrieval:Citations:InitialThreshold` | a number | `0.63` | The threshold of the first round. |
| `Prism:Rag:Retrieval:Citations:MaximumSources` | a whole number | `4` | The most sources one sentence cites. |
| `Prism:Rag:Retrieval:Citations:MinimumTokens` | a whole number | `5` | The fewest tokens a sentence must have to be attributed. |
| `Prism:Rag:Retrieval:Citations:VectorWeight` | a number | `0.9` | The weight of the cosine in the hybrid similarity; the keyword similarity has the rest. |
| `Prism:Rag:Retrieval:Pipeline:DenseTopK` | a whole number | `1024` | How many neighbours the dense leg contributes. |
| `Prism:Rag:Retrieval:Pipeline:LexicalTopK` | a whole number | `1024` | How many matches the lexical leg contributes. |
| `Prism:Rag:Retrieval:Pipeline:MinimumSimilarity` | a number | `0.1` | The similarity below which the dense leg drops a neighbour. |
| `Prism:Rag:Retrieval:Pipeline:QueryEmbeddingCapacity` | a whole number | `10000` | The most query vectors kept. |
| `Prism:Rag:Retrieval:Pipeline:QueryEmbeddingLifetime` | a duration, `[d.]hh:mm:ss` | `00:10:00` | How long the vector of a query is kept. |
| `Prism:Rag:Retrieval:Pipeline:RelaxedMinimumShouldMatch` | a number | `0.1` | The share of the terms a record must match on the relaxed pass (FR-RET-008). |
| `Prism:Rag:Retrieval:Pipeline:RelaxedMinimumSimilarity` | a number | `0.17` | The dense leg's floor on the relaxed pass, raised while the term match is lowered. |
| `Prism:Rag:Retrieval:Ranking:KeywordsMultiplier` | a number | `5` | The multiplier of a token of `keywords`. |
| `Prism:Rag:Retrieval:Ranking:KeywordWeight` | a number | `0.7` | The weight of keyword similarity in a record's relevance; the rest is semantic similarity's. |
| `Prism:Rag:Retrieval:Ranking:MatchSaturation` | a number | `6` | The weighted count at which a token's match counts in full; a smaller count counts its share. |
| `Prism:Rag:Retrieval:Ranking:QuestionsMultiplier` | a number | `6` | The multiplier of a token of `questions`. |
| `Prism:Rag:Retrieval:Ranking:RankConstant` | a whole number | `60` | The rank constant of reciprocal-rank fusion. |
| `Prism:Rag:Retrieval:Ranking:RerankBatchTokens` | a whole number | `8000` | The most tokens a batch of documents sent to a rerank model holds. |
| `Prism:Rag:Retrieval:Ranking:RerankTimeout` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a rerank call may take before ranking falls back to the hybrid scores. |
| `Prism:Rag:Retrieval:Ranking:TagFactor` | a number | `10` | The factor of the tag score in the rank features. |
| `Prism:Rag:Retrieval:Ranking:TextMultiplier` | a number | `1` | The multiplier of a token of `text` in a record's token counts. |
| `Prism:Rag:Retrieval:Ranking:TitleMultiplier` | a number | `2` | The multiplier of a token of `title`. |
| `Prism:Rag:Retrieval:Ranking:TokenCacheCapacity` | a whole number | `50000` | The most records whose token counts are kept. |
| `Prism:Rag:Retrieval:Reading:RegexTimeoutMs` | a whole number | `100` | The longest one match of a pattern may take, in milliseconds. |
| `Prism:Rag:Retrieval:Reading:ScanBudget` | a whole number | `5000` | The most records a regular-expression search reads when the store cannot match a pattern itself. |
| `Prism:Rag:Retrieval:Reading:SnippetRadius` | a whole number | `120` | How many characters a snippet keeps on each side of what matched. |

## `Prism:Rag:Runs`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Runs:CheckpointRetention:Interval` | a duration, `[d.]hh:mm:ss` | `01:00:00` | The time between two passes. |
| `Prism:Rag:Runs:Checkpoints:Compress` | `true` or `false` | `true` | Whether payloads are compressed. |
| `Prism:Rag:Runs:Checkpoints:MaximumPayloadBytes` | a whole number | `4194304` | The largest payload stored, after compression. |
| `Prism:Rag:Runs:ExpiryInterval` | a duration, `[d.]hh:mm:ss` | `00:01:00` | How often the hosts with the `runs` role look for suspended runs past their limit. |
| `Prism:Rag:Runs:Limits:MaximumDepth` | a whole number | — | The most levels of child runs below a run, such as sub-agents of sub-agents. |
| `Prism:Rag:Runs:Limits:MaximumSteps` | a whole number | — | The most nodes one run may execute. |
| `Prism:Rag:Runs:Limits:MaximumTokens` | a whole number | — | The most model tokens one run may use; none unless set. |
| `Prism:Rag:Runs:MaximumConcurrentRunsPerWorkspace` | a whole number | none | The most runs of one workspace that may be queued or running at once; none unless set. Child runs are not counted. |
| `Prism:Rag:Runs:SuspensionLimit` | a duration, `[d.]hh:mm:ss` | none | How long a run may wait suspended before it expires; for ever unless set (design document 04, section 6.1). |

## `Prism:Rag:Security`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Security:AllowPlainHttp` | text | — | The setting that lets credentials travel over plain HTTP outside development: for a deployment reached on this machine only, such as the Minimal profile's quick start at `http://localhost:8080`. Never for one reached over a network: put TLS in front of it instead. |
| `Prism:Rag:Security:BootstrapTokenFile` | text | — | The file of the bootstrap code, which creates the first administrator. |
| `Prism:Rag:Security:ContentScanning:FailureMode` | one of `Closed`, `Open` | `Closed` | What an upload meets when a scanner cannot be reached, times out or fails: `Closed` refuses it, `Open` keeps it unscanned. |
| `Prism:Rag:Security:ContentScanning:QuarantineRetention` | a duration, `[d.]hh:mm:ss` | `30.00:00:00` | How long a quarantined upload and its record are kept before the blob collector removes them. |
| `Prism:Rag:Security:ContentScanning:Timeout` | a duration, `[d.]hh:mm:ss` | `00:02:00` | How long one scanner may take over one upload before it counts as failed. |
| `Prism:Rag:Security:Cors:AllowedOrigins:*` | a list of text | none | The origins, such as `https://portal.example.com`, whose pages may call the API with a key; none by default. |
| `Prism:Rag:Security:Cors:PreflightMaxAge` | a duration, `[d.]hh:mm:ss` | `00:10:00` | How long a browser may keep the answer to a preflight request. |
| `Prism:Rag:Security:Headers:HstsIncludeSubDomains` | `true` or `false` | `true` | Whether the HTTPS rule covers the host's subdomains too (`includeSubDomains`). |
| `Prism:Rag:Security:Headers:HstsMaxAgeDays` | a whole number | `365` | How long a browser keeps to HTTPS for the host after a response over HTTPS, in days (`Strict-Transport-Security`, NFR-SEC-006). Sent outside development only; 0 sends no such header, for a deployment whose proxy sends its own. |
| `Prism:Rag:Security:Headers:HstsPreload` | `true` or `false` | `false` | Whether the header asks to be preloaded into browsers (`preload`); only for a domain submitted to the preload list. |
| `Prism:Rag:Security:KeyEncryptionKeyFile` | text | — | The file of the key-encryption key of the secret store's key ring and of the hosts' own: 32 bytes, base64-encoded. |

## `Prism:Rag:Telemetry`

| Key | Values | Default | Description |
|---|---|---|---|
| `Prism:Rag:Telemetry:OtlpEndpoint` | text | — | Where traces, metrics and logs are exported to, over OTLP. |
| `Prism:Rag:Telemetry:TraceExport:ExportInterval` | a duration, `[d.]hh:mm:ss` | `00:00:05` | How long a span waits for its batch before the batch is sent. |
| `Prism:Rag:Telemetry:TraceExport:MaxQueueSize` | a whole number | `2048` | How many spans of one workspace wait to be sent before new ones are dropped. |
| `Prism:Rag:Telemetry:TraceExport:Timeout` | a duration, `[d.]hh:mm:ss` | `00:00:10` | How long one send, or the test of an endpoint, may take. |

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
