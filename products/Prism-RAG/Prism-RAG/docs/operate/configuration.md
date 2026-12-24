# Configuration

**Level:** Beginner → Advanced · **Status:** Partly available — the configuration layering, the host, job, identity and plugin settings, the runtime settings API and `prismrag admin config explain` exist; the deployment-level keys of the Compose files, start-up validation of every options class and the generated options reference are designed and arrive with later work packages (listed below)

## In short

Prism-RAG reads its settings the standard .NET way: `appsettings.json`, then `appsettings.<Environment>.json`, then environment variables, then the command line, each overriding the one before. Every product setting lives under the `PrismRag` section, so `PrismRag:Host:Roles` in a JSON file is `PrismRag__Host__Roles` as an environment variable. A small set of values that operators change while the system runs (rate limits, body-size limits) are *runtime settings*, kept in the database and changed through the administration API instead. `prismrag admin config explain` shows every setting a host in a given folder would read, masked when secret, and where each value came from.

## How configuration works

### Sources and precedence

The API host and the worker are built with the ASP.NET Core application builder (`WebApplication.CreateBuilder` and `WebApplication.CreateSlimBuilder`), and the migrator with `Host.CreateApplicationBuilder`. None of them adds a source of its own, so the framework's default order applies. A later source overrides an earlier one:

```mermaid
flowchart LR
    A["appsettings.json<br/>shipped defaults"] --> B["appsettings.&lt;Environment&gt;.json<br/>for example Development"]
    B --> C["Environment variables<br/>PrismRag__Host__Roles"]
    C --> D["Command-line arguments<br/>--PrismRag:Host:Roles=all"]
```

| Layer | What goes there today |
|---|---|
| `appsettings.json` | Logging levels only. The shipped files of [`PrismRag.Api`](../../src/Hosts/PrismRag.Api/appsettings.json) and [`PrismRag.Worker`](../../src/Hosts/PrismRag.Worker/appsettings.json) set nothing else. |
| `appsettings.Development.json` | The plugin selection used for local development: which plugins load and which provider serves each infrastructure port (see [`PrismRag.Api`](../../src/Hosts/PrismRag.Api/appsettings.Development.json) and [`PrismRag.Worker`](../../src/Hosts/PrismRag.Worker/appsettings.Development.json)). |
| Environment variables | Everything a deployment sets. The Aspire application model passes the connection strings and the blob directory this way. |
| Command line | Any key, as `--Section:Key value`. The migrator documents `--ConnectionStrings:prismrag "<connection string>"`. |
| Runtime settings table | Values an administrator changes while the system runs; see [Runtime settings](#runtime-settings). |

The environment is chosen by `ASPNETCORE_ENVIRONMENT` or `DOTNET_ENVIRONMENT`; without either, a host runs as `Production`. Several behaviours depend on it (see [What changes outside Development](#what-changes-outside-development)).

> The local [user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) store is wired up only for `PrismRag.AppHost`, the development orchestrator. The API host and the worker do not read user secrets.

### Keys and environment variables

A configuration key is a path of sections separated by colons. An environment variable spells the same path with a double underscore, because a colon is not allowed in variable names on every platform:

| In JSON | As an environment variable |
|---|---|
| `{"PrismRag": {"Host": {"Roles": "all"}}}` | `PrismRag__Host__Roles=all` |
| `{"PrismRag": {"Plugins": {"BlobStore": {"Options": {"Root": "/data/blobs"}}}}}` | `PrismRag__Plugins__BlobStore__Options__Root=/data/blobs` |
| `{"ConnectionStrings": {"prismrag": "Host=…"}}` | `ConnectionStrings__prismrag=Host=…` |
| A list: `{"PrismRag": {"Plugins": {"Load": {"Enabled": ["queue.postgres"]}}}}` | `PrismRag__Plugins__Load__Enabled__0=queue.postgres` |

Key names are matched without regard to case.

**About `PRISMRAG_` variables.** The hosts do not read a `PRISMRAG_` prefix. The variables of that form that exist today belong to tools around the hosts:

| Variable | Read by | Meaning |
|---|---|---|
| `PRISMRAG_CONFIG_DIR` | `prismrag` CLI | The folder that holds the CLI's profiles |
| `PRISMRAG_PROFILE` | `prismrag` CLI | The profile to use when `--profile` is not given |
| `PRISMRAG_MIGRATOR` | `prismrag admin migrate` | The migrator executable, when `--migrator` is not given |
| `PRISMRAG_API_URL` | The web client's Vite development server | Where API requests are proxied; the application model sets it, and the default is `http://localhost:8080` |

The `PRISMRAG_VERSION`, `PRISMRAG_PUBLIC_URL`, `PRISMRAG_REGISTRATION` and similar variables in the Docker Compose specification are Compose `.env` variables, interpolated into the Compose file, which then sets the real `PrismRag__…` keys. They arrived with WP-4.12 (release R1); see [Deployment profiles](deployment-profiles.md) and the [quick start](../quickstart.md).

### How plugins get their settings

Plugins are the implementations behind the ports (search index, blob store, queue and so on). Three groups of keys under `PrismRag:Plugins` control them:

1. **Which plugins load:** `PrismRag:Plugins:Load:Enabled` lists plugin ids. A plugin that is compiled in but not listed stays disabled.
2. **Which provider serves each infrastructure port:** `PrismRag:Plugins:<Port>:Provider` holds a *provider key*, such as `postgres` or `filesystem`. The value `none` means "no provider" for a port that can do without one.
3. **The plugin's own settings:** a plugin sees only its section under `PrismRag:Plugins:Catalogue:<plugin id>`, overlaid by `PrismRag:Plugins:<Port>:Options` for every infrastructure port it implements. It sees no other configuration.

The infrastructure ports are `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases`, `SecretStore`, `WorkflowHost`, `Sandbox`, `UsageSink` and `Cache`. A host refuses to start without a provider for the first seven; `Sandbox`, `UsageSink` and `Cache` are optional, and `Cache` set to `memory` (the default) means each host keeps its caches in its own memory. This is why the Aspire application model gives the PostgreSQL queue its connection string as `PrismRag__Plugins__JobQueue__Options__ConnectionString`: the plugin reads its options through the job-queue port.

[Extending: configuration and loading](../extending/configuration-and-loading.md) covers the plugin side in depth.

### Validation at start-up

A setting that is wrong stops the host before it does any work, with a message that names the key. What is checked today:

| Checked | How it fails |
|---|---|
| `PrismRag:Host:Roles` | An unknown role, or the `api` role on the worker, throws `HostConfigurationException` naming the setting |
| `PrismRag:Host:ShutdownDrainSeconds` | Not a number from 0 to 3600: `HostConfigurationException` |
| `PrismRag:Plugins:Load` | Malformed plugin ids, a plugin listed twice, an allow-list entry that is not a SHA-256 hash: `PluginLoadException` |
| Port selection | A required port with no provider, or a provider key no enabled plugin registers: `PluginLoadException` naming `PrismRag:Plugins:<Port>:Provider` and listing the available keys |
| Plugin settings | Bound to the plugin's options class and checked with its data annotations (for example `[Required]` on a connection string): `PluginLoadException` naming each failing key |
| Plugin health | A plugin that serves a selected infrastructure port and reports itself unhealthy at start-up stops the host |
| Database schema | The schema version guard refuses a database it cannot run against; see [Database and migrations](database-and-migrations.md) |

The exact messages are collected in [Troubleshooting](troubleshooting.md).

**Not yet:** the design asks that *every* options class be validated at start-up with `ValidateOnStart` (design document 07, section 8). Today the job settings (`PrismRag:Jobs`) and the identity settings (`PrismRag:Identity`) are bound without validation: a value that cannot be converted fails at binding, but a value out of range is not refused. The generated reference of all options (NFR-MNT-011, `OptionsDocumentationTests`) arrives with WP-9.12 (release R3).

### Secrets in configuration

Some settings are secrets: connection-string passwords, the secret store's key-encryption key, the SMTP password, a fixed bootstrap code. Today:

- Supply them as environment variables, or from a file your orchestrator mounts and turns into an environment variable. Do not commit them into an `appsettings` file.
- Every log entry passes through a redacting logger before any provider sees it: properties with secret-like names, and every value the secret store has stored or revealed in the process, are masked.
- `prismrag admin config explain` masks values whose key name looks secret and the password of every connection string.

The Compose deployment reads secrets only from mounted files through `…File` settings (`PrismRag__Database__PasswordFile`, `PrismRag__Security__KeyEncryptionKeyFile`, `PrismRag__Security__BootstrapTokenFile`), never from environment variables; see the [Hosts](#hosts) keys. Secrets *inside the product* (model-provider keys, connector credentials) are not configuration at all: they go to the secret store; see [Security hardening](security-hardening.md).

### Runtime settings

Static configuration is read once, when a host starts. A handful of values must change without a restart, so they live in the database as *runtime settings*, are cached in every host, and are evicted on every host when one changes. The platform-wide limits:

| Name | Default | Allowed values | Meaning |
|---|---|---|---|
| `ratelimit.authentication_per_minute` | `10` | 1 to 1,000,000 | Requests a minute per client address on the authentication routes |
| `ratelimit.management_per_minute` | `600` | 1 to 1,000,000 | Requests a minute per credential on the management API |
| `ratelimit.public_embed_per_minute` | `30` | 1 to 1,000,000 | Requests a minute per embed token and client address on the public embed routes |
| `requests.management_body_bytes` | `1048576` (1 MiB) | 1 KiB to 100 MiB | The largest request body of the management API |

The quotas and the retention periods are runtime settings too: `quota.default_storage_bytes`, `quota.default_documents`, `quota.default_pages_per_month`, `quota.default_tokens_per_month`, `quota.default_concurrent_runs` (0, no limit) and `quota.soft_warning_percent` (80), all platform-wide; and `retention.conversations_days` (0, for ever), `retention.run_history_days` (90), `ingestion.log_retention_days` (30), `retention.temporary_blob_hours` (24) and `retention.soft_deleted_days` (7), which a workspace may override, and `retention.audit_months` (24), which it may not. See [Administration](../guide/administration.md#usage-quotas-retention-and-export).

A platform administrator lists them with `GET /api/v1/admin/settings` and changes one with `PUT /api/v1/admin/settings/{name}` and a body `{"value": …}`. Every change writes an audit record (`setting.change`). The body limit of the authentication routes is fixed at 64 KiB and is not a setting.

The admin console's **Settings** page lists and changes them too (WP-9.2), with three more settings: `logging.level` (the least severe level every host writes, applied within seconds), `identity.registration` (the registration mode, which overrides `PrismRag:Identity:Registration` while it is set) and `jobs.concurrency` (each queue's concurrency on every host that serves it, which overrides `PrismRag:Jobs:Queues:{queue}:Concurrency`); see [Administration](../guide/administration.md#settings-available-now). `prismrag admin settings list|get|set|reset` does the same from the terminal (WP-9.4, awaiting review); default quotas with WP-9.3 (R3).

## Tasks

### See what a host will read

Run the CLI in the folder the host runs in (the folder with its `appsettings.json`), or point at it:

```powershell
prismrag admin config explain --directory ./publish/api --environment Production
```

It reads `appsettings.json`, then `appsettings.<environment>.json`, then the environment variables whose names start with `PrismRag`, `ConnectionStrings`, `Logging`, `Kestrel`, `OTEL_`, `ASPNETCORE_` or `DOTNET_`, and prints a table of key, value and source. The environment comes from `--environment`, else `DOTNET_ENVIRONMENT`, else `ASPNETCORE_ENVIRONMENT`, else `Production`. It does not contact a running host and does not see command-line arguments.

### See what a running host actually runs

`prismrag admin status` (signed in) or `GET /api/v1/system/info` (anonymous) reports the product version, the environment, the host's roles and every plugin with its version, status and health.

### Override one setting for one run

```powershell
$env:PrismRag__Host__ShutdownDrainSeconds = '60'
dotnet run --project src/Hosts/PrismRag.Worker
```

or on the command line: `dotnet run --project src/Hosts/PrismRag.Worker -- --PrismRag:Host:ShutdownDrainSeconds=60`.

### Change a rate limit without a restart

Signed in as a platform administrator, send `PUT /api/v1/admin/settings/ratelimit.management_per_minute` with `{"value": 1200}`. Every host picks up the new value on its next request.

## Reference: keys that exist in code

Every key below is read by code today. Defaults are the values in code; a key not set keeps its default. The complete list, with every key's values, default and description, is generated from the code: [Configuration options](../reference/options.md) (WP-9.12); a test fails the build when an option has no description there.

### Hosts

| Key | Default | Read by | Meaning |
|---|---|---|---|
| `ConnectionStrings:prismrag` | *(none)* | API, worker, migrator | The PostgreSQL database (Npgsql connection string). Without it the API host and the worker register no database and no schema check, which only tests rely on; the migrator exits with code 3 |
| `PrismRag:Host:Roles` | API: `api`; worker: every background role | API, worker | Roles of the process: a list, or one text separated by commas, from `api`, `ingestion`, `compilation`, `sync`, `runs`, `channels`, `scheduler`, or `all` (every background role). The API host always has `api`; the worker may not have it. See [Deployment profiles](deployment-profiles.md) |
| `PrismRag:Host:ShutdownDrainSeconds` | `30` | API, worker | How long work in flight is waited for on shutdown, 0 to 3600 seconds |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(none)* | every host | When set, logs, metrics and traces are exported over OTLP to this address |
| `OTEL_SERVICE_NAME` | the application name | API (system information) | The service name reported by `/api/v1/system/info` |
| `ASPNETCORE_ENVIRONMENT`, `DOTNET_ENVIRONMENT` | `Production` | every host | The environment |
| `ASPNETCORE_HTTP_PORTS`, `ASPNETCORE_URLS`, `Kestrel:…` | framework defaults | API, worker | Where the web server listens (framework settings) |
| `Logging:LogLevel:…` | `Information`; `Microsoft.AspNetCore`: `Warning` | every host | Log levels (framework settings) |
| `PrismRag:AppHost:Web` | on | `PrismRag.AppHost` | `false` leaves the web client's development server out of the application model |
| `PrismRag:AppHost:Search`, `:Storage`, `:Queue`, `:Cache` | the defaults | `PrismRag.AppHost` | `qdrant`, `s3`, `nats` and `valkey` each start that provider in a container and select it on both hosts |
| `PrismRag:ForwardedHeaders:KnownNetworks`, `:KnownProxies` | *(none)* | API | Behind a reverse proxy: the networks (CIDR, such as `172.31.250.0/24`) and addresses whose `X-Forwarded-For` and `X-Forwarded-Proto` headers are read, for the client's address and scheme. Without either the headers are not read; the Standard profile's proxy overlay sets the first |
| `PrismRag:Database:Host`, `:Port`, `:Name`, `:OwnerUser`, `:PasswordFile`, `:Password` | *(none)* | API, worker, migrator | The database in parts, the password from a mounted file, as the Compose files give it. When `ConnectionStrings:prismrag` is not set, it is made from these, and so are the connection strings of the PostgreSQL plugins |
| `PrismRag:Database:Provider` | `Postgres` | API, worker, migrator | The relational database: `Postgres` or `MySql` (the relational tier 2, WP-10.3). With `MySql` the migrator migrates a MySQL 8.4 database, the parts above make a MySQL connection string, and the PostgreSQL plugins are not given it; the API host and the worker refuse to start. See [Database and migrations](database-and-migrations.md#mysql-the-relational-tier-2) |
| `PrismRag:Security:KeyEncryptionKeyFile` | *(none)* | API, worker | The key-encryption key from a mounted file; it sets `KeyEncryption=Key` and `Key` of the secret store plugin and of the hosts' own key ring (`PrismRag:Identity:DataProtection`), unless each is given its own |
| `PrismRag:Security:BootstrapTokenFile` | *(none)* | API | The one-time bootstrap code from a mounted file |
| `PrismRag:Security:AllowPlainHttp` | `false` | API | Allows sign-in over plain HTTP outside Development, for a deployment reached on its own machine only; logs a warning. The cookies then lose their `__Host-` prefix, which a browser refuses over plain HTTP |
| `PrismRag:PublicUrl` | *(none)* | API | The external base URL, for links in e-mails |
| `PrismRag:Telemetry:OtlpEndpoint` | *(none)* | every host | Sets `OTEL_EXPORTER_OTLP_ENDPOINT` |
| `PrismRag:Telemetry:TraceExport:ExportInterval`, `:MaxQueueSize`, `:Timeout` | `00:00:05`, `2048`, `00:00:10` | API, worker | How the spans of the workspaces' own OTLP endpoints are sent: the wait of a batch, the spans one workspace may have waiting, the time a send or a test may take ([Telemetry](telemetry.md#per-workspace-trace-export)) |
| `OTEL_RESOURCE_ATTRIBUTES` | *(none)* | every host | Resource attributes of the telemetry; without `service.instance.id` there, the host's machine name is the instance |

### Job worker (`PrismRag:Jobs`)

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:Jobs:Queues:<queue>:Concurrency` | `1` | How many jobs of the queue run at once in this host. A host serves only the queues listed here; with none listed it runs no job worker |
| `PrismRag:Jobs:Queues:<queue>:VisibilityTimeout` | `00:05:00` | How long a lease lasts; the worker renews it at a third of that |
| `PrismRag:Jobs:StatisticsInterval` | `00:00:15` | How often the queue statistics behind the depth and age metrics are read |
| `PrismRag:Jobs:ErrorDelay` | `00:00:05` | The wait before the worker tries again after the queue failed |
| `PrismRag:Jobs:Retry:BaseDelay` | `00:00:05` | The delay before the second attempt; it doubles with every further one |
| `PrismRag:Jobs:Retry:MaximumDelay` | `00:05:00` | The longest delay |
| `PrismRag:Jobs:Retry:MaximumAttempts` | `5` | Attempts before a job is set aside (dead-lettered) |
| `PrismRag:Jobs:Retry:Jitter` | `0.2` | How far a delay may stray either way, as a fraction |
| `PrismRag:Jobs:Retry:JobTypes:<job type>:…` | *(inherits)* | The same retry settings for one job type |
| `PrismRag:Jobs:WorkerId` | `<machine>:<process id>` | The name the worker leases under, for diagnosis |

The development settings of the worker serve the queue `ingestion` with a concurrency of 1.

### Parser host (`PrismRag:ParserHost`)

A host with the ingestion role runs every parser that asks for isolation in a pool of `PrismRag.ParserHost` child processes, installed next to the host (design document 05, section 5.3). No process starts before such a parser is first used; the health check `parser-host` is degraded while none can be started.

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:ParserHost:PoolSize` | `2` | Processes at a time: the isolated parses and page analyses that run at once |
| `PrismRag:ParserHost:TimeLimit` | `00:10:00` | The longest one operation may take before its process is killed |
| `PrismRag:ParserHost:MemoryLimitMegabytes` | `2048` | The resident memory a process may use before it is killed; its managed heap is held to three quarters of it |
| `PrismRag:ParserHost:RecycleAfterDocuments` | `50` | Operations a process runs before it is replaced |
| `PrismRag:ParserHost:MaximumPages` | `5000` | The most pages an isolated parser reads of one document |
| `PrismRag:ParserHost:MaximumPixelsPerPage` | `40000000` | The most pixels of one page image |
| `PrismRag:ParserHost:StartTimeout` | `00:00:30` | How long a process may take to start |
| `PrismRag:ParserHost:CancellationGrace` | `00:00:05` | How long a cancelled operation may take to stop before its process is killed |
| `PrismRag:ParserHost:PoisonMemory` | `1.00:00:00` | How long a file that crashed a process is remembered: a second crash on it within this time fails it for good |
| `PrismRag:ParserHost:ExecutablePath` | next to the host | The parser host's executable or `.dll` |
| `PrismRag:ParserHost:TemporaryDirectory` | the system's | Where the private folder of each operation is made, readable by the host's user alone and removed after the operation |
| `PrismRag:ParserHost:Plugins` | derived | The plugins a process loads; by default those of the isolated parsers and the layout analysers, with the plugins they require |

A process is given only what it needs: the limits, the plugins with their `Catalogue` settings, the dynamic plugin folder and allow-list, and the log levels. The platform's own settings and connection strings in the host's environment (`PrismRag__*`, `PRISMRAG_*`, `ConnectionStrings__*`, `OTEL_*`) are withheld from it.

### Plugins (`PrismRag:Plugins`)

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:Plugins:Load:Enabled` | *(empty)* | Ids of the plugins to load |
| `PrismRag:Plugins:Load:DynamicDirectory` | *(off)* | A folder to load plugins from at run time, one sub-folder per plugin id; relative to the host's content root. Unset, dynamic loading is off |
| `PrismRag:Plugins:Load:AllowList` | *(empty)* | SHA-256 hashes (64 hexadecimal digits) of the plugin assemblies that may be loaded dynamically |
| `PrismRag:Plugins:<Port>:Provider` | *(none)* | The provider key for an infrastructure port, or `none` |
| `PrismRag:Plugins:<Port>:Options:…` | — | Settings for the plugin that implements that port |
| `PrismRag:Plugins:Catalogue:<plugin id>:…` | — | Settings for one plugin, by id |

The plugins that exist today, with their settings:

| Plugin id | Ports and provider key | Settings (under the port's `Options` or the plugin's `Catalogue` section) |
|---|---|---|
| `queue.postgres` | `JobQueue`, `EventBus`, `Leases` — `postgres` | `ConnectionString` (required); `PollInterval` `00:00:05`; `MaximumLeases` `10` (1–1000); `ReaperInterval` `00:00:30`; `EventVisibilityTimeout` `00:05:00`; `EventRetryDelay` `00:00:01`; `EventMaximumRetryDelay` `00:05:00`; `EventMaximumDeliveries` `20` (1–1000); `EventRetention` `01:00:00` |
| `storage.filesystem` | `BlobStore` — `filesystem` | `Root` (required; created if missing; shared by every host); `FsyncOnWrite` `true` |
| `storage.s3` | `BlobStore` — `s3` | `Bucket` (required); `ServiceUrl` (an S3-compatible server; empty for Amazon S3); `Region` `us-east-1`; `ForcePathStyle` (on with `ServiceUrl`); `AccessKeyId`; `SecretAccessKeyFile` or `SecretAccessKey` (none: the environment's credentials); `Prefix`; `PartSizeMegabytes` `16` (5–512); `CreateBucket` `false` |
| `storage.azure-blob` | `BlobStore` — `azure-blob` | `Container` (required); `ConnectionStringFile` or `ConnectionString`, or `ServiceUri` with the host's identity and `ManagedIdentityClientId`; `Prefix`; `BlockSizeMegabytes` `8`; `CreateContainer` `false` |
| `storage.gcs` | `BlobStore` — `gcs` | `Bucket` (required); `CredentialsFile` (a service account key; none: application default credentials); `BaseUri`, `Unauthenticated` (an emulator); `Prefix`; `ChunkSizeMegabytes` `8`; `CreateBucket` `false`, `ProjectId` |
| `cache.redis` | `Cache`, `Leases` — `redis` | `Configuration` `localhost:6379` (the client's form, such as `valkey:6379,ssl=true`); `PasswordFile`; `KeyPrefix` `prismrag:` |
| `queue.nats` | `JobQueue`, `EventBus` — `nats` (needs `queue.postgres`) | `Url` `nats://localhost:4222`; `Username` and `PasswordFile`, or `CredentialsFile`; `Prefix` `prismrag`; `PollInterval` `00:00:05`; `ConnectTimeout` `00:00:15`; `EventVisibilityTimeout` `00:00:30` (how long an event waits on a host that stopped answering; a running handler reports progress at a third of it); `EventRetryDelay` `00:00:01`; `EventMaximumRetryDelay` `00:05:00`; `EventMaximumDeliveries` `20`; `EventRetention` `7.00:00:00`; `SubscriptionInactivity` `1.00:00:00`; `Replicas` `1` |
| `queue.rabbitmq` | `JobQueue`, `EventBus` — `rabbitmq` (needs `queue.postgres`) | `Url` `amqp://localhost:5672/` (the virtual host as its path); `PasswordFile`; `Prefix` `prismrag`; `PollInterval`, `EventRetryDelay`, `EventMaximumRetryDelay`, `EventMaximumDeliveries`, `SubscriptionInactivity` as for NATS; `Prefetch` `16` |
| `queue.azure-service-bus` | `JobQueue`, `EventBus` — `azure-service-bus` (needs `queue.postgres`) | `ConnectionStringFile` or `ConnectionString` (and `AdministrationConnectionString` for the emulator), or `FullyQualifiedNamespace` with the host's identity (the Data Owner role) and `ManagedIdentityClientId`; `Prefix` `prismrag`; `PollInterval`; `EventVisibilityTimeout` `00:01:00` (at most five minutes); `EventRetryDelay`, `EventMaximumRetryDelay`, `EventMaximumDeliveries`, `SubscriptionInactivity` (at least five minutes); `ConcurrentHandlers` `4` |
| `secrets.dataprotection` | `SecretStore` — `dataprotection` | `ConnectionString` (required); `KeyEncryption` `None` \| `Key` \| `Certificate` (production refuses `None`); `Key` (32 bytes, base64); `CertificatePath` (PKCS #12); `CertificatePassword`; `KeyLifetime` `90.00:00:00` |
| `search.elasticsearch` | `SearchIndex` — `elasticsearch` (Elasticsearch 9.1 or later) | `Endpoint` `http://localhost:9200`; `Username` and `PasswordFile` (or `Password`) for basic authentication; `Timeout` `00:01:00`; `IndexPrefix` `prismrag_`; `Shards` `1`; `Replicas` `1`; `Languages` (ISO 639 codes with a built-in analyser; default `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko`); `NumCandidates` `200`; `HnswM` `16`; `HnswEfConstruction` `100`; `RefreshOnWrite` `true`; `WriteBatch` `500` |
| `search.opensearch` | `SearchIndex` — `opensearch` (OpenSearch 3 with the k-NN plugin) | `Endpoint` `http://localhost:9200`; `Username` and `PasswordFile` (or `Password`) for basic authentication; `Timeout` `00:01:00`; `IndexPrefix` `prismrag_`; `Shards` `1`; `Replicas` `1`; `Languages` (ISO 639 codes with a built-in analyser; default `en`, `de`, `fr`, `es`, `it`, `pt`, `nl`, `ja`, `zh`, `ko`); `NumCandidates` `200`; `HnswM` `16`; `HnswEfConstruction` `100`; `RefreshOnWrite` `true`; `WriteBatch` `500` |
| `search.azure-ai-search` | `SearchIndex` — `azure-ai-search` (Azure AI Search, a stable REST version from 2024-07-01) | `Endpoint` (required, such as `https://my-service.search.windows.net`); `ApiKeyFile` or `ApiKey` (an admin key), or none to sign in with the host's Azure identity (the Search Index Data Contributor and Search Service Contributor roles) and `ManagedIdentityClientId`; `TokenScope` `https://search.azure.com/.default`; `ApiVersion` `2025-09-01`; `Timeout` `00:01:00`; `IndexPrefix` `prismrag-` (an index is the prefix and the collection's name, its underscores as hyphens); `Analyzer` `standard.lucene` (a text field naming a language gets that language's Lucene analyser); `HnswM` `4`; `HnswEfConstruction` `400`; `HnswEfSearch` `500`; `Exhaustive` `false`; `WriteBatch` `500` (at most 1,000); `VisibilityDelay` `00:00:00` (how long a write waits for the service to make it searchable; at most a minute) |
| `search.vectordata` | `SearchIndex` — `vectordata` (a `Microsoft.Extensions.VectorData` connector) | `Connector` `InMemory` \| `Postgres` \| `Service` (a `VectorStore` the deployment registers, keyed by `ServiceKey` or not); `ConnectionString` (required for `Postgres`: PostgreSQL with pgvector); `CollectionPrefix` `prismrag_`; `IndexKind` `Flat` (exact, over the records of the scope) \| `Hnsw`; `ReadBatch` `1000`; `MaximumCandidates` `10000` (the most neighbours a filtered dense search asks the connector for); `MaximumScopeRead` `200000` (the most records an ordered scan, a count by value or a patch reads) |
| `secrets.vault` | `SecretStore` — `vault` (HashiCorp Vault or OpenBao) | `Address` `http://localhost:8200`; `TokenFile` (preferred; read before every call, so an agent can renew it) or `Token`, one required; `Namespace`; `TransitMount` `transit`; `TransitKey` `prismrag-secrets` (created when missing); `KvMount` `secret` (KV version 2); `KvPath` `prismrag`; `Timeout` `00:00:30` |
| `secrets.azure-key-vault` | `SecretStore` — `azure-key-vault` | `VaultUri` (required); `KeyName` `prismrag-secrets` (an RSA key, created when missing); `KeySize` `3072`; `ManagedIdentityClientId` (empty: the host's default Azure identity); `ApiVersion` (empty: the newest; set for a vault that serves an older interface); `PurgeOnDelete` `false` |
| `secrets.aws` | `SecretStore` — `aws` | `KeyId` (required; a KMS key id, ARN or alias); `Region` `us-east-1`; `ServiceUrl` (a compatible endpoint); `AccessKeyId` and `SecretAccessKeyFile` (or `SecretAccessKey`; none: the environment's credentials); `ForceDeleteWithoutRecovery` `false`; `RecoveryWindowDays` `7` (7–30) |
| `layout.onnx` | `LayoutAnalyzer`, run in the parser host | `ModelsDirectory` `models` (the folder `prismrag admin models install` fills, relative to the host); `Pack` `c-balanced`; `CpuBudget` `0` (every processor); `SessionsPerModel` `1`; `IdleUnload` `00:10:00`; `UseMemoryArena` `true`; `RegionConfidence` `0.4`; `SuppressionOverlap` `0.5`; `ContainedShare` `0.9`; `SpecificityBonus` `0.05`; `ListItemGap` `14` (points); `LineConfidence` `0.5`; `LineInRegion` `0.5` |
| `testing.memory` | in-memory providers, key `memory` (development and tests only) | — |

`testing.memory` is the in-memory plugin of the test toolkit. It is compiled into the hosts only while the real providers are missing (no PostgreSQL search plugin exists yet: WP-3.3), and a build sets `PrismRagIncludeTestPlugins=false` to leave it out. The development settings use it for `SearchIndex` and `Sandbox`.

### Platform (`PrismRag:Platform`)

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:Platform:Retention:Interval` | `01:00:00` | How often the retention job runs on a host with the `scheduler` role |
| `PrismRag:Platform:Export:DownloadLifetime` | `1.00:00:00` | How long a workspace export's download works once it is ready. The archive is a temporary blob, so a workspace whose `retention.temporary_blob_hours` is shorter loses it sooner |

### Identity (`PrismRag:Identity`)

| Key | Default | Meaning |
|---|---|---|
| `PrismRag:Identity:Registration` | `Closed` | `Closed` (accounts come from bootstrap and administrators), `Open` (anyone with an email address) or `InvitationOnly` (only people with a pending invitation of their address) |
| `PrismRag:Identity:MaximumFailedSignIns` | `5` | Failed sign-ins before lockout |
| `PrismRag:Identity:LockoutDuration` | `00:15:00` | How long a lockout lasts |
| `PrismRag:Identity:SessionSlidingExpiration` | `08:00:00` | Session lifetime, renewed by use |
| `PrismRag:Identity:SessionAbsoluteExpiration` | `7.00:00:00` | The longest a session lives |
| `PrismRag:Identity:PasswordResetLifetime` | `01:00:00` | Validity of a password-reset link |
| `PrismRag:Identity:EmailConfirmationLifetime` | `1.00:00:00` | Validity of an email-confirmation link |
| `PrismRag:Identity:InvitationLifetime` | `7.00:00:00` | Validity of an invitation |
| `PrismRag:Identity:MinimumPasswordLength` | `12` | The shortest password accepted (the longest is 128) |
| `PrismRag:Identity:PublicBaseUrl` | *(none)* | The address of the web client, for links in emails, such as `https://rag.example.com` |
| `PrismRag:Identity:BootstrapCode` | *(generated)* | A fixed bootstrap code for automated installs; without it each API host generates one and logs it |
| `PrismRag:Identity:Smtp:Host` | *(none)* | SMTP server; without it no email is sent |
| `PrismRag:Identity:Smtp:Port` | `587` | |
| `PrismRag:Identity:Smtp:EnableSsl` | `true` | |
| `PrismRag:Identity:Smtp:From` | *(none)* | Sender address |
| `PrismRag:Identity:Smtp:UserName`, `PrismRag:Identity:Smtp:Password` | *(none)* | SMTP credentials |
| `PrismRag:Identity:ExternalProviders:{id}:Kind` | `Oidc` | An external sign-in provider (FR-ID-003), under an id of lower-case letters, digits and hyphens: `Microsoft` (Entra ID), `Google`, `GitHub` or `Oidc` (any OpenID Connect issuer) |
| `…:{id}:ClientId` | *(none)* | The client id the provider registered; a provider without one is not offered |
| `…:{id}:ClientSecret` | *(none)* | The client secret, from the deployment's secret source (for example `PrismRag__Identity__ExternalProviders__corp__ClientSecret`); without it the platform signs in as a public client, with PKCE alone |
| `…:{id}:Authority` | by kind | The issuer of an `Oidc` provider (required); for `GitHub`, a GitHub Enterprise server instead of `https://github.com` |
| `…:{id}:TenantId` | `common` | Microsoft: a tenant id or domain, `organizations` or `common` |
| `…:{id}:ApiUrl` | `https://api.github.com` | GitHub: the API of a GitHub Enterprise server |
| `…:{id}:DisplayName` | the kind's name | The name on the sign-in button |
| `…:{id}:Scopes` | `openid email profile` (`read:user user:email` for GitHub) | The scopes asked for |
| `…:{id}:Enabled` | `true` | `false` keeps the provider configured but neither offered nor accepted |
| `…:{id}:AllowRegistration` | `true` | Open an account for a verified address that has none; `false` signs existing accounts in only |
| `…:{id}:AssumeEmailVerified` | `false` | Trust an address the provider does not say it verified, as for a single-tenant Entra ID directory whose administrators set the addresses |
| `…:{id}:RequireHttps` | `true` | Refuse a provider whose endpoints are not HTTPS; turn off only for a provider on a development machine |

The provider's redirect address to register is `{PublicBaseUrl}/api/v1/auth/external/{id}/callback` (the request's own address when `PublicBaseUrl` is not set). When SMTP is configured, an account signs in only once its address is confirmed (FR-ID-004).

### What changes outside Development

| Behaviour | Development | Any other environment |
|---|---|---|
| Credential routes (`/api/v1/auth/*` and the other protected groups) | Plain HTTP accepted | Plain HTTP refused with `auth.https_required` |
| The hosts' cookies (session, anti-forgery, external sign-in, second factor) | Unprefixed (`prismrag_session`), `Secure` when the request is | `__Host-` prefixed: always `Secure`, path `/`, no `Domain`; unprefixed as in Development where `PrismRag:Security:AllowPlainHttp` is set |
| Secret store key ring | May be unencrypted (`KeyEncryption=None`) | `Production` refuses `None` |
| The hosts' key ring (`PrismRag:Identity:DataProtection`) | May be unencrypted (`KeyEncryption=None`) | `Production` refuses `None` |
| Plugin selection | `appsettings.Development.json` selects the development plugins | Nothing is selected: every required port must be configured |

## Reference: designed keys

These keys appear in the design or the Compose specification and are **not read by any code yet**. Do not set them expecting an effect.

| Key | Purpose | Arrives with |
|---|---|---|
| `PrismRag:Ingestion:PageConcurrency` | Pages parsed in parallel | WP-5.14 (R2) |
| `PrismRag:Host:Concurrency:<role>` | Parallel jobs for a role (today `PrismRag:Jobs:Queues:<queue>:Concurrency`) | WP-5.14 (R2), Compose standard profile |
| `PrismRag:ForwardedHeaders:KnownProxies` | Trusted reverse proxies for `X-Forwarded-*` | WP-8.11 (R4), proxy overlay |
| `PrismRag:Plugins:WorkflowHost:Provider` | Which workflow host runs canvas workflows | WP-3.15 (R1) |
| Search, S3, cache, broker and sandbox plugin options | Settings of plugins that do not exist yet | WP-3.3, WP-5.13, WP-9.6, WP-6.10 and their phases |

## Related

- [Deployment profiles](deployment-profiles.md) — roles and the settings of each profile
- [Security hardening](security-hardening.md) — secrets, key ring, HTTPS
- [Troubleshooting](troubleshooting.md) — the start-up messages for wrong settings
- [Extending: configuration and loading](../extending/configuration-and-loading.md) — plugin settings from the plugin author's side
- [Administration guide](../guide/administration.md)
- Design document 07, [section 8 (configuration)](../../../design/07-api-security-operations.md) and [design document 01, section 8 (hosts and roles)](../../../design/01-architecture-overview.md)
- [Docker Compose specification, section 6](../../../implementation/13-docker-compose.md)
