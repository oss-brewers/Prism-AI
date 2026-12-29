# Configuration and loading of plugins

**Level:** Intermediate → Advanced · **Status:** Available now — every setting under `Prism:Rag:Plugins`, the compiled-in catalogue, dynamic loading with an allow-list, the start-up checks and the plugin inventory

## In short

A deployment chooses its plugins in configuration alone. `Prism:Rag:Plugins:Load:Enabled` lists the plugins to load; `Prism:Rag:Plugins:<Port>:Provider` picks the provider of each infrastructure port; a plugin's own settings sit under `Prism:Rag:Plugins:<Port>:Options` or `Prism:Rag:Plugins:Catalogue:<plugin id>`. Everything is checked before the host reports ready, and a failure names the plugin and the setting. This page lists every setting, how plugins are found and loaded, every start-up message, and where to see what was loaded.

## The settings at a glance

```jsonc
{
  "Prism": {
    "Rag": {
      "Plugins": {
        "Load": {
          "Enabled": [ "queue.postgres", "search.postgres", "analysis.standard", "storage.filesystem", "secrets.dataprotection",
                       "parsing.text", "parsing.pdf", "chunking.builtin", "functions.builtin", "strategies.builtin" ],
          "DynamicDirectory": null,   // a folder enables loading from disk; null (the default) switches it off
          "AllowList": []             // SHA-256, in hexadecimal, of each assembly that may be loaded from disk
        },
        "SearchIndex": { "Provider": "postgres" },
        "BlobStore":   { "Provider": "filesystem", "Options": { "Root": "/var/lib/prismrag/blobs" } },
        "JobQueue":    { "Provider": "postgres" },
        "EventBus":    { "Provider": "postgres" },
        "Leases":      { "Provider": "postgres" },
        "SecretStore": { "Provider": "dataprotection", "Options": { "KeyEncryption": "Key", "Key": "…" } },
        "UsageSink":   { "Provider": "none" },
        "Cache":       { "Provider": "memory" },
        "Catalogue": {
          "<plugin id>": { /* settings of a plugin, whatever ports it implements */ }
        }
      }
    }
  }
}
```

The configuration is ordinary .NET configuration: JSON files, environment variables (`:` becomes `__`, for example `Prism__Rag__Plugins__BlobStore__Options__Root`), command-line arguments. Arrays are indexed in flat sources: `Prism__Rag__Plugins__Load__Enabled__0=queue.postgres`. The Compose files of `deploy/compose` set every plugin setting this way. Nothing reads the platform's old root `PrismRag:`.

## `Prism:Rag:Plugins:Load`

Read by `PluginLoadOptions.FromConfiguration` and checked by `PluginLoadOptions.Validate` ([`PluginLoadOptions.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginLoadOptions.cs)).

| Key | Type | Default | Meaning | Checked |
|---|---|---|---|---|
| `Prism:Rag:Plugins:Load:Enabled` | list of plugin ids | empty | The plugins to load. A plugin that is present but not listed stays *disabled* | Each must have the form of a plugin id; none may repeat |
| `Prism:Rag:Plugins:Load:DynamicDirectory` | path | null | The folder of dynamically loaded plugins, one sub-folder per plugin id. Null or blank switches dynamic loading off. A relative path is taken from the host's content root | — |
| `Prism:Rag:Plugins:Load:AllowList` | list of hex strings | empty | SHA-256 hashes of the assemblies that may be loaded from disk; compared without regard to case | Each must be 64 hexadecimal digits |

A plugin id is lower-case words of letters and digits, hyphenated at will, with at least one dot between them: `queue.postgres`, `connector.google-drive`.

An empty `Enabled` list is valid, and a host with no plugins then fails at start-up because the first required port, `SearchIndex`, has no provider.

## `Prism:Rag:Plugins:<Port>:Provider`

Read by `PortSelectionOptions.FromConfiguration` ([`PortResolver.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PortResolver.cs)). One setting per infrastructure port; the value is a provider key registered by an enabled plugin.

| Setting | Required | Keys of the first-party plugins | Development value |
|---|---|---|---|
| `Prism:Rag:Plugins:SearchIndex:Provider` | Yes | `postgres`, `qdrant`, `elasticsearch`, `opensearch`, `azure-ai-search`, `vectordata`; `memory` | `postgres` |
| `Prism:Rag:Plugins:BlobStore:Provider` | Yes | `filesystem`, `s3`, `azure-blob`, `gcs`; `memory` | `filesystem` |
| `Prism:Rag:Plugins:JobQueue:Provider` | Yes | `postgres`, `nats`, `rabbitmq`, `azure-service-bus`; `memory` | `postgres` |
| `Prism:Rag:Plugins:EventBus:Provider` | Yes | `postgres`, `nats`, `rabbitmq`, `azure-service-bus`; `memory` | `postgres` |
| `Prism:Rag:Plugins:Leases:Provider` | Yes | `postgres`, `redis`; `memory` | `postgres` |
| `Prism:Rag:Plugins:SecretStore:Provider` | Yes | `dataprotection`, `vault`, `azure-key-vault`, `aws`; `memory` | `dataprotection` |
| `Prism:Rag:Plugins:UsageSink:Provider` | No | none | unset |
| `Prism:Rag:Plugins:Cache:Provider` | No | `redis`; `memory` means none | unset |

`memory` is the key of `testing.memory`, for tests and development only. The plugin of each key is in the [Port reference](port-reference.md).

Rules:

- A blank value or `none` (any case) means "no provider". For a required port that stops the host at start-up.
- A plugin may not register a provider under the key `none`.
- A provider key is unique per port across all enabled plugins.
- For the six required ports the selected provider is registered as a plain service (modules take `IBlobStore`, `IJobQueue` and so on). For `UsageSink`, code uses `PortResolver<IUsageSink>` and `TryResolve`.
- For `Cache`, `memory` (any case) also means "no provider": each host keeps its caches in its own memory.
- A section for a port that contract version 2.0 removed, such as `Sandbox` or `WorkflowHost`, is read by nothing.

The Development settings of the hosts ([API](../../src/Hosts/PrismRag.Api/appsettings.Development.json), [worker](../../src/Hosts/PrismRag.Worker/appsettings.Development.json)) select a provider for every required port. The default `appsettings.json` of the hosts selects nothing, so outside Development you must configure every required port yourself.

## A plugin's own settings

A plugin sees one composed section and nothing else (`PluginHost.SettingsOf`):

1. `Prism:Rag:Plugins:Catalogue:<plugin id>`, then
2. overlaid, in the order of its manifest, by `Prism:Rag:Plugins:<Port>:Options` of **every infrastructure port it implements**. A later source wins.

So the PostgreSQL queue, which implements `JobQueue`, `EventBus` and `Leases`, reads its connection string from any of `Prism:Rag:Plugins:Catalogue:queue.postgres:ConnectionString`, `Prism:Rag:Plugins:JobQueue:Options:ConnectionString`, `…:EventBus:Options:…` or `…:Leases:Options:…`. The deployment settings derive it from the database settings (`Prism:Rag:Database:…`), so a Compose file names no connection string. A catalogue-only plugin reads only `Prism:Rag:Plugins:Catalogue:<plugin id>`.

When the manifest names an `OptionsType`, the host binds it from that section, validates its data annotations, and registers the instance as a singleton of that type. An error names the first infrastructure port's `Options` path (or the `Catalogue` path for a catalogue plugin), for example `Prism:Rag:Plugins:BlobStore:Options:Root`.

### Options of the first-party plugins

**`storage.filesystem`** — `FileSystemBlobOptions`

| Key (under `Prism:Rag:Plugins:BlobStore:Options`) | Default | Meaning |
|---|---|---|
| `Root` | — (required) | The directory blobs are kept under; created when missing. Every host that shares blobs points at the same directory |
| `FsyncOnWrite` | `true` | Flush a write to disk before it counts as done |

**`queue.postgres`** — `QueuePostgresOptions` (under `Prism:Rag:Plugins:JobQueue:Options`, or the `EventBus` or `Leases` options)

| Key | Default | Meaning |
|---|---|---|
| `ConnectionString` | — (required) | The platform database, whose migrator created the plugin's tables; the login needs only to read and write rows (the application role `prism_rag_app`) |
| `PollInterval` | `00:00:05` | How long a worker or subscription waits for a notification before it looks anyway |
| `MaximumLeases` | `10` (1–1000) | Leases a job may have before the reaper sets it aside |
| `ReaperInterval` | `00:00:30` | How often expired leases are returned and delivered events removed |
| `EventVisibilityTimeout` | `00:05:00` | How long a handler holds an event before another may take it |
| `EventRetryDelay` | `00:00:01` | Wait after the first failed delivery; doubles each time |
| `EventMaximumRetryDelay` | `00:05:00` | Longest wait between deliveries |
| `EventMaximumDeliveries` | `20` (1–1000) | Failed deliveries before the event is set aside for that subscription |
| `EventRetention` | `01:00:00` | How long a fully delivered event is kept for diagnosis |

**`search.postgres`** — `PostgresSearchOptions` (under `Prism:Rag:Plugins:SearchIndex:Options`)

| Key | Default | Meaning |
|---|---|---|
| `ConnectionString` | — (required) | The platform database, whose migrator installed the plugin's functions; it needs `pgvector` 0.8 or later |
| `ApplicationRole` | `prism_rag_app` | The role every transaction takes, under the collections' row-level security; empty for a login that is that role |
| `Partitions` | `8` (1–256) | Hash partitions of a new collection |
| `HnswM`, `HnswEfConstruction` | `16`, `64` | HNSW parameters of a new collection |
| `HnswEfSearch` | `100` (1–1000) | Candidates a dense search considers; raised to the K asked for |
| `StatementTimeout` | `00:00:30` | The longest a statement runs before the database stops it |

The migrator ensures the chunk collection of every vector dimension the datasets use when `Prism:Rag:Plugins:SearchIndex:Provider` is `postgres` in its own configuration; a host ensures a collection for a new dimension when it first needs one.

**`secrets.dataprotection`** — `DataProtectionSecretsOptions` (under `Prism:Rag:Plugins:SecretStore:Options`)

| Key | Default | Meaning |
|---|---|---|
| `ConnectionString` | — (required) | The platform database |
| `KeyEncryption` | `None` | `None` (development only), `Key` or `Certificate`. In the `Production` environment `None` or unset stops the host |
| `Key` | — | For `Key`: 32 bytes, base64; supply it from the environment |
| `CertificatePath`, `CertificatePassword` | — | For `Certificate`: a PKCS #12 file and its password |
| `KeyLifetime` | `90.00:00:00` | How long a key protects new secrets before the next takes over |

**`testing.memory`** has no options. It serves the infrastructure ports under the key `memory`, and is `Preview`. It is compiled into the hosts as part of the walking skeleton (below), and enabled by nothing but the Development settings.

The options of every other first-party plugin are listed in [Configuration options](../reference/options.md), which is generated from the options classes.

## Compiled-in plugins

The hosts import [`build/Plugins.props`](../../build/Plugins.props). Each `PrismRagPlugin` item becomes a project reference and a line of host metadata (`AssemblyMetadata("PrismRag.Plugin", "<assembly name>")`) that `PluginCatalog.FromHost` reads at start-up.

| Group | Plugins |
|---|---|
| Parsing (also the parser host's) | `parsing.text`, `parsing.web`, `parsing.office`, `parsing.pdf`, `layout.onnx`, `parsing.email`, `parsing.media`, `parsing.vision`, `parsing.document-intelligence`, `parsing.docling` |
| Stores, queues and secrets | `queue.postgres`, `queue.nats`, `queue.rabbitmq`, `queue.azure-service-bus`, `search.postgres`, `search.qdrant`, `search.elasticsearch`, `search.opensearch`, `search.azure-ai-search`, `search.vectordata`, `storage.filesystem`, `storage.s3`, `storage.azure-blob`, `storage.gcs`, `cache.redis`, `secrets.dataprotection`, `secrets.vault`, `secrets.azure-key-vault`, `secrets.aws` |
| Processing and retrieval | `analysis.standard`, `analysis.cjk`, `chunking.builtin`, `enrichment.builtin`, `compilation.builtin`, `functions.builtin`, `strategies.builtin`, `rerank.http`, `websearch.searxng`, `websearch.brave`, `scanning.clamd` |
| Connectors | `connector.s3`, `connector.azure-blob`, `connector.gcs`, `connector.webdav`, `connector.sitemap`, `connector.rss`, `connector.rest`, `connector.sharepoint`, `connector.onedrive`, `connector.google-drive`, `connector.confluence`, `connector.notion`, `connector.github` |
| Walking skeleton | `PrismRag.Testing` (the plugin `testing.memory`). Excluded with the MSBuild property `PrismRagIncludeTestPlugins=false` |

The parser host (`PrismRagParserHost=true`) compiles in the parsing group alone. `parsing.markitdown` rests on a preview library and is not compiled in: a deployment adds it as a dynamic plugin. A host that embeds Prism-RAG builds its own catalogue and passes it to `PrismRagBuilder.UsePlugins(catalog)`; without one, the entry assembly's metadata is read.

## Dynamic loading

Off unless `Prism:Rag:Plugins:Load:DynamicDirectory` is set ([`DynamicPluginLoader.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/DynamicPluginLoader.cs)). An id in `Enabled` that is not compiled in is then looked up on disk:

```text
<DynamicDirectory>/
└── acme.prismrag.storage/            the folder name is the plugin id
    ├── plugin.json                   {"id":"acme.prismrag.storage","assembly":"Acme.PrismRag.Storage.dll"}
    ├── Acme.PrismRag.Storage.dll     the entry assembly, whose SHA-256 must be on the allow-list
    ├── Acme.PrismRag.Storage.deps.json
    └── …                             the plugin's own dependencies
```

| Rule | Why |
|---|---|
| `plugin.json` is a JSON object with the text properties `id` and `assembly` | The loader reads nothing else from it |
| The folder name, the `id` in `plugin.json` and the manifest id agree | So a folder cannot claim to be another plugin |
| `assembly` is a file name, without a path, of a file in that folder | So it cannot point elsewhere |
| The SHA-256 of the entry assembly's bytes is on `AllowList` | A loaded plugin runs with the host's full trust |
| The bytes that were hashed are the bytes that are loaded; dependencies are also read into memory | The file cannot be swapped between check and load, and no plugin file is held open |
| An assembly the host already has is taken from the host; anything else from the folder | Contract types are the same types on both sides |
| One non-collectible `AssemblyLoadContext` per plugin, named `Prism.Rag.Plugin.<id>` | Isolation of dependencies; a plugin cannot be unloaded without a restart |

Only the entry assembly is checked against the allow-list. Its dependencies in the folder are loaded without a hash check, so protect the folder itself.

## What start-up checks, and what it says

Loading happens in two places, so errors appear at two moments:

1. **While services are registered** (`AddPrismRagPlugins`, during host build): option form, resolving ids, dynamic loading, contract version, required plugins, options, `Register` and its checks.
2. **Before the host reports ready** (`PluginStartupValidator`, an `IHostedLifecycleService` that runs in `StartingAsync`): each required port has a provider, each selected key is registered, each selected provider can be constructed, and plugin health checks pass for the plugins that serve a selected infrastructure port.

Every failure is a `PluginLoadException` with `PluginId` and `Setting` where they apply. The full list of messages:

| Stage | Message (abridged where marked …) |
|---|---|
| Options | `The setting 'Prism:Rag:Plugins:Load:Enabled' is not valid. 'X' does not have the form of a plugin id, for example 'search.postgres'.` / `'x' is listed more than once.` |
| Options | `The setting 'Prism:Rag:Plugins:Load:AllowList' is not valid. 'abc' is not a SHA-256 hash of 64 hexadecimal digits.` |
| Resolve | `The setting 'Prism:Rag:Plugins:Load:Enabled' names the plugin 'x', which is not compiled into this host, and dynamic loading is switched off. The plugins compiled in are: …` |
| Catalogue | `Two plugins have the id 'x': one in A and one in B. A plugin id must be unique.` |
| Catalogue | `The host H names the plugin assembly 'A', which could not be loaded: …` |
| Catalogue | `T in A is named as a plugin entry point but is not a concrete IPrismRagPlugin.` / `… needs a public constructor without parameters.` / `… could not be created: …` / `… has no manifest.` |
| Catalogue | `The manifest of the plugin in A is not valid. …` (id form, display name, contract version form, at least one port) |
| Dynamic | `The plugin 'x' is not compiled into this host and was not found on disk: there is no plugin.json in '<folder>'.` |
| Dynamic | `The file '<path>' is not valid JSON: …` / `must be a JSON object with the text properties 'id' and 'assembly', …` / `is for the plugin 'y', but it lies in the folder of 'x'.` / `must name its assembly by file name alone, without a path.` / `names the assembly 'A', which is not in that folder.` |
| Dynamic | `The assembly of the plugin 'x' (A) is not on the allow-list, so it was not loaded. Its SHA-256 is <hash>; add that to 'Prism:Rag:Plugins:Load:AllowList' only if you trust the plugin.` |
| Dynamic | `The assembly of the plugin 'x' is not a .NET assembly: …` / `declares no plugin entry point.` / `The folder 'x' holds the plugin 'y'. The folder name, the id in plugin.json and the id of the plugin must agree.` |
| Ports | `The plugin 'x' implements the port P, which contract version 2.0 removed: <where it went>. …` |
| Version | `The plugin 'x' was built against contract version 3.0, and this host implements 2.2. …` |
| Dependencies | `The plugin 'x' requires the plugin 'y'; add it to 'Prism:Rag:Plugins:Load:Enabled'.` |
| Settings | `The settings of the plugin 'x' under '<path>' could not be read: …` / `The settings of the plugin 'x' are not valid. <key>: <message>` |
| Register | `The plugin 'x' failed while registering: …` |
| Register | `… registers an implementation of the P port, which its manifest does not declare. The manifest declares: …` / `The manifest of the plugin 'x' declares the port P, but the plugin registered nothing for it.` |
| Register | `… registers a P provider under the key 'none', which is reserved for 'no provider'.` / `… registers the P provider 'k', which the plugin 'y' has already registered. A provider key must be unique for its port.` |
| Register | `The plugin 'x' removed or replaced a service that was registered before it. A plugin may only add services.` |
| Start-up | `The setting 'Prism:Rag:Plugins:P:Provider' is not set, and the host needs a P provider. The available keys are: …` (or `No enabled plugin provides one; add a plugin that does to 'Prism:Rag:Plugins:Load:Enabled'.`) |
| Start-up | `The setting 'Prism:Rag:Plugins:P:Provider' is 'k', but no enabled plugin registers a P provider under that key. The available keys are: …` |
| Start-up | `The P provider 'k' of the plugin 'x' could not be created: …` |
| Start-up | `A plugin that serves a selected infrastructure port is unhealthy, so the host cannot start. 'x' (check): …` |

A plugin may add its own refusals in `Register`; `secrets.dataprotection` does in `Production`: `The secret store's key ring would be stored unencrypted. Production needs a key-encryption key: set the KeyEncryption setting to Key (with Key) or Certificate (with CertificatePath).`

On success the validator logs `Plugins validated: {EnabledCount} enabled, {CheckCount} health checks run`, and an unhealthy or degraded plugin that does not block is logged as a warning: `Plugin {PluginId} health check {CheckName} is {State}: {Description}`.

## Seeing what was loaded

### `GET /rag/v1/admin/plugins`

For operators. Every plugin the host knows, enabled or not, with its version, origin, stability, the ports it implements, the provider keys it registered and which are selected, its health, and the state of its settings with their validation errors. `prism-rag admin plugins list` prints the same.

### `GET /rag/v1/system/info`

Anonymous. The product, its version, the environment, the host's roles, and every plugin with its status (`enabled` or `disabled`), ports and health (`healthy`, `degraded`, `unhealthy`, or null for a plugin without a health check), and whether telemetry is exported. It does not report selected keys or settings.

### Other views

| Where | What |
|---|---|
| `prism-rag admin status`, `GET /rag/v1/admin/status` | Each store with its latency, the queues, the parser pool, the schema version and the plugin list |
| `prism-rag admin config explain` | Each setting a host started on this machine would read, masked when secret, and its source |
| `GET /rag/v1/catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers`, `/functions`, `/strategies`, `/capabilities` | What the enabled catalogue plugins offer to templates and requests |
| `/health/ready` | Includes the check `plugins`: unhealthy while a plugin serving a selected infrastructure port is unhealthy, degraded while any other enabled plugin is unhealthy or degraded. It reflects the results recorded at start-up |
| `PluginRegistry` (in code) | `Plugins` (manifest, origin, status, health), `Registrations` (port, key, plugin, type), `HealthChecks`, `ProviderKeys(port)`, `FindProvider(port, key)` |

## Related

- [The plugin model](README.md), [Writing a plugin](writing-a-plugin.md), [Port reference](port-reference.md)
- [Configuration options](../reference/options.md); [Operate: configuration](../operate/configuration.md), [monitoring and health](../operate/monitoring-and-health.md), [troubleshooting](../operate/troubleshooting.md), [security hardening](../operate/security-hardening.md)
- Specification: [design 03 — Ports and plugins](../../../design/design/03-ports-and-plugins.md); [L11 — Hosting and operations](../../../design/low-level-design/L11-hosting-and-operations.md), section 1
