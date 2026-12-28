# Configuration

**Level:** Beginner → Advanced · **Status:** Available — the configuration layering under `Prism:Rag:`, the deployment settings of the Compose and Kubernetes assets, start-up validation of the host, access, plugin and key-ring settings, the runtime settings API, `prism-rag admin config explain`, and the generated [options reference](../reference/options.md). Open: the access settings' full list of faults is not yet checked at start-up (below)

## In short

Prism-RAG reads its settings the standard .NET way: `appsettings.json`, then `appsettings.<Environment>.json`, then
environment variables, then the command line, each overriding the one before. Every product setting lives under the
section `Prism:Rag`, so `Prism:Rag:Host:Roles` in a JSON file is `Prism__Rag__Host__Roles` as an environment variable.
The model connections are Prism Gateway's, under `Prism:Gateway`. A small set of values that operators change while the
system runs (rate limits, body-size limits, the default limits of a tenant) are *runtime settings*, kept in the database
and changed through the administration API instead. `prism-rag admin config explain` shows every setting a host in a
given folder would read, masked when secret, and where each value came from.

The root was `PrismRag:` before the context layer's plan (C0.7). Nothing reads that root any more: a host that finds keys
under it logs, once at start-up, `<n> setting(s) under the old root PrismRag: are ignored; the root is now Prism:Rag:
(environment variables Prism__Rag__…)`, with the keys.

## How configuration works

### Sources and precedence

The API host and the worker are built with the ASP.NET Core application builder, and the migrator with the generic host
builder. The framework's default order applies; a later source overrides an earlier one:

| Layer | What goes there |
|---|---|
| `appsettings.json` | Logging levels only, in the shipped files of [`PrismRag.Api`](../../src/Hosts/PrismRag.Api/appsettings.json) and [`PrismRag.Worker`](../../src/Hosts/PrismRag.Worker/appsettings.json) |
| `appsettings.Development.json` | The plugin selection used for local development |
| Environment variables | Everything a deployment sets. The Compose files and the Kubernetes settings set the `Prism__Rag__…` keys this way |
| Command line | Any key, as `--Section:Key value`, such as `--ConnectionStrings:prismrag "<connection string>"` for the migrator |
| Runtime settings table | Values an administrator changes while the system runs; see [Runtime settings](#runtime-settings) |

The API host also derives a few settings from the deployment settings a container is given as parts and files
(`AddDeploymentSettings`): the database as `Prism:Rag:Database` parts becomes the connection string
`ConnectionStrings:prismrag` and the connection strings of the PostgreSQL plugins; the file
`Prism:Rag:Security:KeyEncryptionKeyFile` becomes the key-encryption key of both key rings; and
`Prism:Rag:Telemetry:OtlpEndpoint` becomes `OTEL_EXPORTER_OTLP_ENDPOINT`. A setting given directly wins over a derived
one.

The environment is chosen by `ASPNETCORE_ENVIRONMENT` or `DOTNET_ENVIRONMENT`; without either, a host runs as
`Production`. Several behaviours depend on it (see [What changes outside Development](#what-changes-outside-development)).

### Keys and environment variables

A configuration key is a path of sections separated by colons. An environment variable spells the same path with a
double underscore:

| In JSON | As an environment variable |
|---|---|
| `{"Prism": {"Rag": {"Host": {"Roles": "all"}}}}` | `Prism__Rag__Host__Roles=all` |
| `{"Prism": {"Rag": {"Plugins": {"BlobStore": {"Options": {"Root": "/data/blobs"}}}}}}` | `Prism__Rag__Plugins__BlobStore__Options__Root=/data/blobs` |
| `{"ConnectionStrings": {"prismrag": "Host=…"}}` | `ConnectionStrings__prismrag=Host=…` |
| A list: `{"Prism": {"Rag": {"Plugins": {"Load": {"Enabled": ["queue.postgres"]}}}}}` | `Prism__Rag__Plugins__Load__Enabled__0=queue.postgres` |
| A model connection: `{"Prism": {"Gateway": {"Connections": {"main": {"Provider": "openai-compatible"}}}}}` | `Prism__Gateway__Connections__main__Provider=openai-compatible` |

Key names are matched without regard to case.

**About `PRISM_RAG_` variables.** The hosts do not read a `PRISM_RAG_` prefix. Variables of that form belong to the
tools around the hosts and to the deployment files:

| Variable | Read by | Meaning |
|---|---|---|
| `PRISM_RAG_CONFIG_DIR` | `prism-rag` CLI | The folder that holds the CLI's profiles |
| `PRISM_RAG_PROFILE` | `prism-rag` CLI | The profile to use when `--profile` is not given |
| `PRISM_RAG_MIGRATOR` | `prism-rag admin migrate`, `admin bootstrap` | The migrator executable, when `--migrator` is not given |
| `PRISM_RAG_MODELS_DIR` | `prism-rag admin models` | The folder of the layout model packs |
| `PRISM_RAG_URL`, `PRISM_RAG_API_KEY` | The quick-start samples | The deployment's address and a key ([Quick start](../quickstart.md)) |
| `PRISM_RAG_VERSION`, `PRISM_RAG_PUBLIC_URL`, `PRISM_RAG_ISSUER_AUTHORITY`, … | Docker Compose | `.env` variables, interpolated into the Compose files, which then set the real `Prism__Rag__…` keys ([Deployment profiles](deployment-profiles.md)) |

The `PRISMRAG_` names of the platform's releases were renamed `PRISM_RAG_` with the settings root; no tool reads the old
names.

### How plugins get their settings

Plugins are the implementations behind the ports (search index, blob store, queue and so on). Three groups of keys under
`Prism:Rag:Plugins` control them:

1. **Which plugins load:** `Prism:Rag:Plugins:Load:Enabled` lists plugin ids. A plugin that is compiled in but not listed
   stays disabled.
2. **Which provider serves each infrastructure port:** `Prism:Rag:Plugins:<Port>:Provider` holds a *provider key*, such
   as `postgres` or `filesystem`. The value `none` means "no provider" for a port that can do without one.
3. **The plugin's own settings:** a plugin sees only its section under `Prism:Rag:Plugins:Catalogue:<plugin id>`,
   overlaid by `Prism:Rag:Plugins:<Port>:Options` for every infrastructure port it implements. It sees no other
   configuration.

The infrastructure ports are `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases`, `SecretStore`, `UsageSink` and
`Cache`. A host refuses to start without a provider for the first six; `UsageSink` and `Cache` are optional, and `Cache`
set to `memory` (the default) means each host keeps its caches in its own memory. The platform's `WorkflowHost` and
`Sandbox` ports left with the re-scope; the strategies and the supporting functions are plugins too
(`strategies.builtin`, `functions.builtin`), enabled like any other.

[Extending: configuration and loading](../extending/configuration-and-loading.md) covers the plugin side in depth.

### Models

Prism-RAG has no model settings of its own beyond a map of features to model targets. The connections, their credentials,
routes and defaults are Prism Gateway's:

| Key | Meaning |
|---|---|
| `Prism:Gateway:Connections:<name>:Provider`, `:Endpoint`, `:Credential`, `:AllowInsecureTransport` | A model connection: `openai`, `openai-compatible`, `ollama`, or another provider Prism Gateway has; its base address; the name of its credential in the secret store, never a value |
| `Prism:Gateway:Defaults:Chat`, `:Embedding` | The deployment's default model of each kind, such as `main/gpt-4.1-mini` |
| `Prism:Rag:Models:Features:<feature prefix>` | The model target of a feature or a prefix of features, for calls that name none: `route:<name>`, `default:<kind>` or `connection/model`, such as `retrieval.grade` → `route:grading` |
| `Prism:Gateway:Stores:PostgreSql:ConnectionString` | Where the gateway keeps its catalogue and ledger; Prism-RAG's database, in the gateway's own schema, when not given |
| `Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport` | Whether the gateway's store accepts a connection without TLS verification of the server. On Prism-RAG's own database it follows Prism-RAG's connection unless set; a database given to the gateway alone needs TLS unless this is true. On Prism-RAG's database the gateway's sessions start in the role `prism_gateway_app`, which the migrator grants to the role it runs as |

A connection's endpoint passes Prism-RAG's outbound guard: a model server on a private address needs its host in
`Prism:Rag:Http:Outbound:AllowedHosts`. See [Models through Prism Gateway](../guide/models-through-prism-gateway.md) for
the whole set, and Prism Gateway's own documentation for its configuration reference.

### Access

Callers authenticate with an access token of an issuer the deployment trusts, or with an API key. The issuers are listed
under `Prism:Rag:Access:Issuers`:

```text
Prism__Rag__Access__Issuers__0__Name=token
Prism__Rag__Access__Issuers__0__Authority=https://id.example.org/realms/main
Prism__Rag__Access__Issuers__0__Audience=prism-rag
```

The claims a token's tenant, subject, groups, permissions and roles are read from (`tenant_id`, `sub`, `groups`,
`prism_permission`, `roles` by default) are set under `Prism:Rag:Access:Claims`, or for one issuer under its own
`Claims`. `Prism:Rag:Access:AllowApiKeys` (true) accepts `prk_` keys; `KnownTenantsOnly` refuses a tenant the deployment
has no row for. See [Access and API keys](../guide/access-and-api-keys.md).

### Validation at start-up

A setting that is wrong stops the host before it does any work, with a message that names the key:

| Checked | How it fails |
|---|---|
| `Prism:Rag:Host:Roles` | An unknown role, or the `api` role on the worker: `HostConfigurationException` naming the setting |
| `Prism:Rag:Host:ShutdownDrainSeconds` | Not a number from 0 to 3600: `HostConfigurationException` |
| `Prism:Rag:Access` | No issuer and API keys off: `No way to authenticate a caller: configure Prism:Rag:Access:Issuers, or allow API keys.` |
| `Prism:Rag:Plugins:Load` | Malformed plugin ids, a plugin listed twice, an allow-list entry that is not a SHA-256 hash: `PluginLoadException` |
| Port selection | A required port with no provider, or a provider key no enabled plugin registers: `PluginLoadException` naming `Prism:Rag:Plugins:<Port>:Provider` and listing the available keys |
| Plugin settings | Bound to the plugin's options class and checked with its data annotations: `PluginLoadException` naming each failing key |
| Plugin health | A plugin that serves a selected infrastructure port and reports itself unhealthy at start-up stops the host |
| Key rings | An unencrypted key ring in `Production` (the secret store's, or the hosts' own under `Prism:Rag:Access:DataProtection`) |
| Prism Gateway | A connection with an unknown setting, a missing required one, an `http` endpoint without consent or an unknown provider (the gateway's own check) |
| Database schema | The schema version guard refuses a database it cannot run against; see [Database and migrations](database-and-migrations.md) |

The exact messages are collected in [Troubleshooting](troubleshooting.md).

**Not yet:** the access section's other faults (an issuer without a name, without an authority or a signing key, or
without an audience; two issuers of one name; a role map entry that names no permission) are listed by
`AccessOptions.Problems()` but not yet checked at start-up (L11, section 1).

### Secrets in configuration

Some settings are secrets: the database password, the key-encryption key, a plugin's key. Supply them from files your
orchestrator mounts, through the `…File` settings (`Prism__Rag__Database__PasswordFile`,
`Prism__Rag__Security__KeyEncryptionKeyFile`, a plugin's `PasswordFile` or `SecretAccessKeyFile`), or as environment
variables; never commit them into an `appsettings` file. Every log entry passes through a redacting logger, and
`prism-rag admin config explain` masks values whose key name looks secret and the password of every connection string.

Secrets *inside the product* — connector credentials, the credentials of model connections, webhook secrets — are not
configuration at all: they go to the secret store, and Prism Gateway reads a connection's credential through it by name.
See [Security hardening](security-hardening.md).

### Runtime settings

Static configuration is read once, when a host starts. A handful of values change without a restart, so they live in
the database as *runtime settings*, are cached in every host, and are evicted on every host when one changes:

| Name | Default | Meaning |
|---|---|---|
| `ratelimit.management_per_minute` | `600` | Requests a minute per credential on the management API |
| `ratelimit.inference_per_minute` | `60` | Requests a minute per credential and tenant on the inference routes: retrieval, answers, citations, the tools and the MCP server |
| `ratelimit.inference_concurrency_per_workspace` | `20` | Inference requests of one tenant in flight at once (a stream counts until it ends) |
| `ratelimit.upload_concurrency_per_workspace` | `8` | Uploads of one tenant in flight at once |
| `requests.management_body_bytes` | `1048576` (1 MiB) | The largest request body of the management API |
| `quota.default_storage_bytes`, `quota.default_documents`, `quota.default_chunks`, `quota.default_datasets`, `quota.default_memories`, `quota.default_concurrent_ingestion` | none | The default limits of a tenant that has none of its own ([Administration](../guide/administration.md)) |
| `quota.soft_warning_percent` | `80` | The share of a limit at which a warning is given |
| `ingestion.log_retention_days`, `retention.temporary_blob_hours` | `30`, `24` | Retention of the ingestion log and of temporary blobs; a tenant may have its own |
| `logging.level` | — | The least severe level every host writes, applied within seconds |
| `jobs.concurrency` | — | Each queue's concurrency on every host that serves it, overriding `Prism:Rag:Jobs:Queues:<queue>:Concurrency` |

The names ending in `_per_workspace` keep the platform's spelling; the partition is the tenant. An administrator of the
deployment lists them with `GET /rag/v1/admin/settings`, changes one with `PUT /rag/v1/admin/settings/{name}` and a body
`{"value": …}`, and resets one with `DELETE`. Every change writes an audit record (`setting.change`).
`prism-rag admin settings list|get|set|reset` does the same from the terminal.

## Tasks

### See what a host will read

Run the CLI in the folder the host runs in (the folder with its `appsettings.json`), or point at it:

```powershell
prism-rag admin config explain --directory ./publish/api --environment Production
```

It reads `appsettings.json`, then `appsettings.<environment>.json`, then the environment variables whose names start with
`Prism`, `ConnectionStrings`, `Logging`, `Kestrel`, `OTEL_`, `ASPNETCORE_` or `DOTNET_`, and prints a table of key,
value and source. It does not contact a running host and does not see command-line arguments.

### See what a running host actually runs

`prism-rag admin status` or `GET /rag/v1/system/info` reports the product version, the environment, the host's roles
and every plugin with its version, status and health. `GET /rag/v1/admin/status` adds which host interfaces are supplied
(the audit sink, the agentic retriever, the skill script runner, the principal directory).

### Override one setting for one run

```powershell
$env:Prism__Rag__Host__ShutdownDrainSeconds = '60'
dotnet run --project src/Hosts/PrismRag.Worker
```

or on the command line: `dotnet run --project src/Hosts/PrismRag.Worker -- --Prism:Rag:Host:ShutdownDrainSeconds=60`.

### Change a rate limit without a restart

As an administrator of the deployment, send `PUT /rag/v1/admin/settings/ratelimit.management_per_minute` with
`{"value": 1200}`. Every host picks up the new value on its next request.

## Reference

Every key the hosts read, with its values, default and description, is generated from the code into
[Configuration options](../reference/options.md); `OptionsDocumentationTests` fails the build when that page and the
code differ, or when an option has no description. The keys an operator usually sets:

| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:prismrag` | *(none)* | The PostgreSQL database; without it, it is built from `Prism:Rag:Database` |
| `Prism:Rag:Database:Host`, `:Port`, `:Name`, `:OwnerUser`, `:User`, `:PasswordFile` | `prismrag`, port 5432 | The database in parts, the password from a mounted file |
| `Prism:Rag:Host:Roles` | API: `api`; worker: every background role | The roles of the process |
| `Prism:Rag:Host:ShutdownDrainSeconds` | `30` | How long work in flight is waited for on shutdown |
| `Prism:Rag:Jobs:Queues:<queue>:Concurrency` | `1` | The jobs of a queue run at once in this host; a host serves only the queues listed |
| `Prism:Rag:Access:Issuers:<n>:…` | *(none)* | The issuers of the access tokens |
| `Prism:Rag:Access:DataProtection:…` | — | The hosts' own key ring, which protects passage handles |
| `Prism:Rag:Plugins:Load:Enabled` | *(empty)* | The plugins to load |
| `Prism:Rag:Plugins:<Port>:Provider`, `:Options:…` | — | The provider of an infrastructure port and its settings |
| `Prism:Rag:Models:Features:<prefix>` | *(none)* | The model target of a feature |
| `Prism:Rag:Mcp:Enabled` | `true` | Whether `/mcp` is served |
| `Prism:Rag:Limits:…` | none | The deployment's default limits of a tenant: documents, storage, chunks, concurrent ingestion, datasets, memories |
| `Prism:Rag:Security:KeyEncryptionKeyFile` | *(none)* | The key-encryption key from a mounted file, for both key rings |
| `Prism:Rag:Security:AllowPlainHttp` | `false` | Credentials over plain HTTP outside development, for a deployment reached on its own machine only |
| `Prism:Rag:Security:Cors:AllowedOrigins` | *(none)* | Origins whose pages may call the API with a key |
| `Prism:Rag:ForwardedHeaders:KnownNetworks`, `:KnownProxies` | *(none)* | The reverse proxies whose `X-Forwarded-*` headers are trusted |
| `Prism:Rag:Http:Outbound:AllowedHosts`, `:AllowPrivateNetworks` | none, `false` | What the outbound guard lets through |
| `Prism:Rag:Redaction:…` | off | The redaction hook |
| `Prism:Rag:Telemetry:OtlpEndpoint` | *(none)* | Sets `OTEL_EXPORTER_OTLP_ENDPOINT` |
| `Prism:Rag:PublicUrl` | *(none)* | The address callers reach the deployment at; the deployment files set it, and nothing derives from it |

### What changes outside Development

| Behaviour | Development | Any other environment |
|---|---|---|
| Credential routes | Plain HTTP accepted | Plain HTTP refused with `auth.https_required`, unless `Prism:Rag:Security:AllowPlainHttp` is set |
| Secret store key ring | May be unencrypted (`KeyEncryption=None`) | `Production` refuses `None` |
| The hosts' key ring (`Prism:Rag:Access:DataProtection`) | May be unencrypted | `Production` refuses `None` |
| `Strict-Transport-Security` | Not sent | Sent over HTTPS |
| Plugin selection | `appsettings.Development.json` selects the development plugins | Nothing is selected: every required port must be configured |

## Related

- [Deployment profiles](deployment-profiles.md) — roles and the settings of each profile
- [Security hardening](security-hardening.md) — secrets, key rings, HTTPS
- [Troubleshooting](troubleshooting.md) — the start-up messages for wrong settings
- [Extending: configuration and loading](../extending/configuration-and-loading.md) — plugin settings from the plugin author's side
- [Administration guide](../guide/administration.md)
- Low-level design [L11, section 1 (options)](../../../design/low-level-design/L11-hosting-and-operations.md)
