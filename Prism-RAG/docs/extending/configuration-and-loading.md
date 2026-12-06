# Configuration and loading of plugins

**Level:** Intermediate → Advanced · **Status:** Available now — every setting on this page is read by the current loader; settings marked *designed* are not

## In short

Three groups of settings decide what a host loads: `PrismRag:Plugins:Load` (which plugins, and whether any may be loaded from disk), `PrismRag:Plugins:<Port>:Provider` (which provider serves each infrastructure port), and each plugin's own settings (`PrismRag:Plugins:<Port>:Options` and `PrismRag:Plugins:Catalogue:<plugin id>`). If anything is wrong, the host refuses to start and the message names the setting to fix. `GET /api/v1/system/info` shows what was loaded.

## The settings at a glance

```jsonc
{
  "PrismRag": {
    "Plugins": {
      "Load": {
        "Enabled": [ "queue.postgres", "search.postgres", "analysis.standard", "storage.filesystem", "secrets.dataprotection", "testing.memory" ],
        "DynamicDirectory": null,   // a folder enables loading from disk; null (the default) switches it off
        "AllowList": []             // SHA-256, in hexadecimal, of each assembly that may be loaded from disk
      },
      "SearchIndex": { "Provider": "memory" },
      "BlobStore":   { "Provider": "filesystem", "Options": { "Root": "/var/lib/prismrag/blobs" } },
      "JobQueue":    { "Provider": "postgres",   "Options": { "ConnectionString": "…" } },
      "EventBus":    { "Provider": "postgres" },
      "Leases":      { "Provider": "postgres" },
      "SecretStore": { "Provider": "dataprotection", "Options": { "ConnectionString": "…", "KeyEncryption": "Key", "Key": "…" } },
      "Sandbox":     { "Provider": "none" },
      "UsageSink":   { "Provider": "none" },
      "Catalogue": {
        "<plugin id>": { /* settings of a plugin, whatever ports it implements */ }
      }
    }
  }
}
```

The configuration is ordinary .NET configuration: JSON files, environment variables (`:` becomes `__`, for example `PrismRag__Plugins__BlobStore__Options__Root`), command-line arguments. Arrays are indexed in flat sources: `PrismRag__Plugins__Load__Enabled__0=queue.postgres`.

## `PrismRag:Plugins:Load`

Read by `PluginLoadOptions.FromConfiguration` and checked by `PluginLoadOptions.Validate` ([`PluginLoadOptions.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginLoadOptions.cs)).

| Key | Type | Default | Meaning | Checked |
|---|---|---|---|---|
| `PrismRag:Plugins:Load:Enabled` | list of plugin ids | empty | The plugins to load. A plugin that is present but not listed stays *disabled* | Each must have the form of a plugin id; none may repeat |
| `PrismRag:Plugins:Load:DynamicDirectory` | path | null | The folder of dynamically loaded plugins, one sub-folder per plugin id. Null or blank switches dynamic loading off. A relative path is taken from the host's content root | — |
| `PrismRag:Plugins:Load:AllowList` | list of hex strings | empty | SHA-256 hashes of the assemblies that may be loaded from disk; compared without regard to case | Each must be 64 hexadecimal digits |

A plugin id is lower-case words of letters and digits, hyphenated at will, with at least one dot between them: `queue.postgres`, `models.openai-compatible`.

An empty `Enabled` list is valid, and a host with no plugins then fails at start-up because the first required port, `SearchIndex`, has no provider.

## `PrismRag:Plugins:<Port>:Provider`

Read by `PortSelectionOptions.FromConfiguration` ([`PortResolver.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PortResolver.cs)). One setting per infrastructure port; the value is a provider key registered by an enabled plugin.

| Setting | Required | Keys available today | Development value |
|---|---|---|---|
| `PrismRag:Plugins:SearchIndex:Provider` | Yes | `postgres` (`search.postgres`), `memory` | `postgres` |
| `PrismRag:Plugins:BlobStore:Provider` | Yes | `filesystem` (`storage.filesystem`), `memory` | `filesystem` |
| `PrismRag:Plugins:JobQueue:Provider` | Yes | `postgres` (`queue.postgres`), `memory` | `postgres` |
| `PrismRag:Plugins:EventBus:Provider` | Yes | `postgres`, `memory` | `postgres` |
| `PrismRag:Plugins:Leases:Provider` | Yes | `postgres`, `memory` | `postgres` |
| `PrismRag:Plugins:SecretStore:Provider` | Yes | `dataprotection` (`secrets.dataprotection`), `memory` | `dataprotection` |
| `PrismRag:Plugins:Sandbox:Provider` | No | `memory` (a fake) | `memory` |
| `PrismRag:Plugins:UsageSink:Provider` | No | none | unset |
| `PrismRag:Plugins:WorkflowHost:Provider` | Yes, once it exists | — | *Designed* — WP-3.15 adds it as a required port with the built-in key `inprocess` |

Rules:

- A blank value or `none` (any case) means "no provider". For a required port that stops the host at start-up.
- A plugin may not register a provider under the key `none`.
- A provider key is unique per port across all enabled plugins.
- For the six required ports the selected provider is registered as a plain service (modules take `IBlobStore`, `IJobQueue` and so on). For `Sandbox` and `UsageSink`, code uses `PortResolver<ICodeSandbox>` or `PortResolver<IUsageSink>` and `TryResolve`.
- The `Cache` port in the configuration example of [design 03 §5](../../../design/03-plugin-architecture.md#5-configuration) does not exist in the code; a `PrismRag:Plugins:Cache` section is ignored.

The Development settings of both hosts ([API](../../src/Hosts/PrismRag.Api/appsettings.Development.json), [worker](../../src/Hosts/PrismRag.Worker/appsettings.Development.json)) select a provider for every port that has one. The default `appsettings.json` of the hosts selects nothing, so outside Development you must configure every required port yourself.

## A plugin's own settings

A plugin sees one composed section and nothing else (`PluginHost.SettingsOf`):

1. `PrismRag:Plugins:Catalogue:<plugin id>`, then
2. overlaid, in the order of its manifest, by `PrismRag:Plugins:<Port>:Options` of **every infrastructure port it implements**. A later source wins.

So the PostgreSQL queue, which implements `JobQueue`, `EventBus` and `Leases`, reads its connection string from any of `PrismRag:Plugins:Catalogue:queue.postgres:ConnectionString`, `PrismRag:Plugins:JobQueue:Options:ConnectionString`, `…:EventBus:Options:…` or `…:Leases:Options:…`. The application model passes it as `PrismRag__Plugins__JobQueue__Options__ConnectionString`. A catalogue-only plugin reads only `PrismRag:Plugins:Catalogue:<plugin id>`.

When the manifest names an `OptionsType`, the host binds it from that section, validates its data annotations, and registers the instance as a singleton of that type. An error names the first infrastructure port's `Options` path (or the `Catalogue` path for a catalogue plugin), for example `PrismRag:Plugins:BlobStore:Options:Root`.

### Options of the first-party plugins

**`storage.filesystem`** — `FileSystemBlobOptions`

| Key (under `PrismRag:Plugins:BlobStore:Options`) | Default | Meaning |
|---|---|---|
| `Root` | — (required) | The directory blobs are kept under; created when missing. Every host that shares blobs points at the same directory |
| `FsyncOnWrite` | `true` | Flush a write to disk before it counts as done |

**`queue.postgres`** — `QueuePostgresOptions` (under `PrismRag:Plugins:JobQueue:Options`, or the `EventBus` or `Leases` options)

| Key | Default | Meaning |
|---|---|---|
| `ConnectionString` | — (required) | The platform database, whose migrator created the plugin's tables; the login needs only to read and write rows (the application role `prismrag_app`) |
| `PollInterval` | `00:00:05` | How long a worker or subscription waits for a notification before it looks anyway |
| `MaximumLeases` | `10` (1–1000) | Leases a job may have before the reaper sets it aside |
| `ReaperInterval` | `00:00:30` | How often expired leases are returned and delivered events removed |
| `EventVisibilityTimeout` | `00:05:00` | How long a handler holds an event before another may take it |
| `EventRetryDelay` | `00:00:01` | Wait after the first failed delivery; doubles each time |
| `EventMaximumRetryDelay` | `00:05:00` | Longest wait between deliveries |
| `EventMaximumDeliveries` | `20` (1–1000) | Failed deliveries before the event is set aside for that subscription |
| `EventRetention` | `01:00:00` | How long a fully delivered event is kept for diagnosis |

**`search.postgres`** — `PostgresSearchOptions` (under `PrismRag:Plugins:SearchIndex:Options`)

| Key | Default | Meaning |
|---|---|---|
| `ConnectionString` | — (required) | The platform database, whose migrator installed the plugin's functions; it needs `pgvector` 0.8 or later |
| `ApplicationRole` | `prismrag_app` | The role every transaction takes, under the collections' row-level security; empty for a login that is that role |
| `Partitions` | `8` (1–256) | Hash partitions of a new collection |
| `HnswM`, `HnswEfConstruction` | `16`, `64` | HNSW parameters of a new collection |
| `HnswEfSearch` | `100` (1–1000) | Candidates a dense search considers; raised to the K asked for |
| `StatementTimeout` | `00:00:30` | The longest a statement runs before the database stops it |

The migrator ensures the chunk collection of every vector dimension the datasets use when `PrismRag:Plugins:SearchIndex:Provider` is `postgres` in its own configuration; a host ensures a collection for a new dimension when it first needs one.

**`secrets.dataprotection`** — `DataProtectionSecretsOptions` (under `PrismRag:Plugins:SecretStore:Options`)

| Key | Default | Meaning |
|---|---|---|
| `ConnectionString` | — (required) | The platform database |
| `KeyEncryption` | `None` | `None` (development only), `Key` or `Certificate`. In the `Production` environment `None` or unset stops the host |
| `Key` | — | For `Key`: 32 bytes, base64; supply it from the environment |
| `CertificatePath`, `CertificatePassword` | — | For `Certificate`: a PKCS #12 file and its password |
| `KeyLifetime` | `90.00:00:00` | How long a key protects new secrets before the next takes over |

**`testing.memory`** has no options. It serves `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases`, `SecretStore` and `Sandbox` under the key `memory`, and is `Preview`. It is compiled into the hosts only as part of the walking skeleton (below).

## Compiled-in plugins

The hosts import [`build/Plugins.props`](../../build/Plugins.props). Each `PrismRagPlugin` item becomes a project reference and a line of host metadata (`AssemblyMetadata("PrismRag.Plugin", "<assembly name>")`) that `PluginCatalog.FromHost` reads at start-up.

| Group | Plugins |
|---|---|
| R1 | `PrismRag.Plugins.Queue.Postgres`, `PrismRag.Plugins.Search.Postgres`, `PrismRag.Plugins.Analysis.Standard`, `PrismRag.Plugins.Storage.FileSystem`, `PrismRag.Plugins.Secrets.DataProtection`, and the model plugins |
| Walking skeleton | `PrismRag.Testing` (the plugin `testing.memory`), for the code sandbox until a real one arrives. Excluded with the MSBuild property `PrismRagIncludeTestPlugins=false` |

## Dynamic loading

Off unless `PrismRag:Plugins:Load:DynamicDirectory` is set ([`DynamicPluginLoader.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/DynamicPluginLoader.cs)). An id in `Enabled` that is not compiled in is then looked up on disk:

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
| One non-collectible `AssemblyLoadContext` per plugin, named `PrismRag.Plugin.<id>` | Isolation of dependencies; a plugin cannot be unloaded without a restart |

Only the entry assembly is checked against the allow-list. Its dependencies in the folder are loaded without a hash check, so protect the folder itself.

## What start-up checks, and what it says

Loading happens in two places, so errors appear at two moments:

1. **While services are registered** (`AddPrismRagPlugins`, during host build): option form, resolving ids, dynamic loading, contract version, required plugins, options, `Register` and its checks.
2. **Before the host reports ready** (`PluginStartupValidator`, an `IHostedLifecycleService` that runs in `StartingAsync`): each required port has a provider, each selected key is registered, each selected provider can be constructed, and plugin health checks pass for the plugins that serve a selected infrastructure port.

Every failure is a `PluginLoadException` with `PluginId` and `Setting` where they apply. The full list of messages:

| Stage | Message (abridged where marked …) |
|---|---|
| Options | `The setting 'PrismRag:Plugins:Load:Enabled' is not valid. 'X' does not have the form of a plugin id, for example 'search.postgres'.` / `'x' is listed more than once.` |
| Options | `The setting 'PrismRag:Plugins:Load:AllowList' is not valid. 'abc' is not a SHA-256 hash of 64 hexadecimal digits.` |
| Resolve | `The setting 'PrismRag:Plugins:Load:Enabled' names the plugin 'x', which is not compiled into this host, and dynamic loading is switched off. The plugins compiled in are: …` |
| Catalogue | `Two plugins have the id 'x': one in A and one in B. A plugin id must be unique.` |
| Catalogue | `The host H names the plugin assembly 'A', which could not be loaded: …` |
| Catalogue | `T in A is named as a plugin entry point but is not a concrete IPrismRagPlugin.` / `… needs a public constructor without parameters.` / `… could not be created: …` / `… has no manifest.` |
| Catalogue | `The manifest of the plugin in A is not valid. …` (id form, display name, contract version form, at least one port) |
| Dynamic | `The plugin 'x' is not compiled into this host and was not found on disk: there is no plugin.json in '<folder>'.` |
| Dynamic | `The file '<path>' is not valid JSON: …` / `must be a JSON object with the text properties 'id' and 'assembly', …` / `is for the plugin 'y', but it lies in the folder of 'x'.` / `must name its assembly by file name alone, without a path.` / `names the assembly 'A', which is not in that folder.` |
| Dynamic | `The assembly of the plugin 'x' (A) is not on the allow-list, so it was not loaded. Its SHA-256 is <hash>; add that to 'PrismRag:Plugins:Load:AllowList' only if you trust the plugin.` |
| Dynamic | `The assembly of the plugin 'x' is not a .NET assembly: …` / `declares no plugin entry point.` / `The folder 'x' holds the plugin 'y'. The folder name, the id in plugin.json and the id of the plugin must agree.` |
| Version | `The plugin 'x' was built against contract version 2.0, and this host implements 1.0. A plugin loads when it has the same major version and a minor version the host already has.` |
| Dependencies | `The plugin 'x' requires the plugin 'y'; add it to 'PrismRag:Plugins:Load:Enabled'.` |
| Settings | `The settings of the plugin 'x' under '<path>' could not be read: …` / `The settings of the plugin 'x' are not valid. <key>: <message>` |
| Register | `The plugin 'x' failed while registering: …` |
| Register | `… registers an implementation of the P port, which its manifest does not declare. The manifest declares: …` / `The manifest of the plugin 'x' declares the port P, but the plugin registered nothing for it.` |
| Register | `… registers a P provider under the key 'none', which is reserved for 'no provider'.` / `… registers the P provider 'k', which the plugin 'y' has already registered. A provider key must be unique for its port.` |
| Register | `The plugin 'x' removed or replaced a service that was registered before it. A plugin may only add services.` |
| Start-up | `The setting 'PrismRag:Plugins:P:Provider' is not set, and the host needs a P provider. The available keys are: …` (or `No enabled plugin provides one; add a plugin that does to 'PrismRag:Plugins:Load:Enabled'.`) |
| Start-up | `The setting 'PrismRag:Plugins:P:Provider' is 'k', but no enabled plugin registers a P provider under that key. The available keys are: …` |
| Start-up | `The P provider 'k' of the plugin 'x' could not be created: …` |
| Start-up | `A plugin that serves a selected infrastructure port is unhealthy, so the host cannot start. 'x' (check): …` |

A plugin may add its own refusals in `Register`; `secrets.dataprotection` does in `Production`: `The secret store's key ring would be stored unencrypted. Production needs a key-encryption key: set the KeyEncryption setting to Key (with Key) or Certificate (with CertificatePath).`

On success the validator logs `Plugins validated: {EnabledCount} enabled, {CheckCount} health checks run`, and an unhealthy or degraded plugin that does not block is logged as a warning: `Plugin {PluginId} health check {CheckName} is {State}: {Description}`.

## Seeing what was loaded

### `GET /api/v1/system/info`

Anonymous (the web client reads it before sign-in). It reports the host, its roles and every plugin the host knows, enabled or not ([`SystemEndpoints.cs`](../../src/Modules/Platform/PrismRag.Platform/Endpoints/SystemEndpoints.cs)):

```json
{
  "product": "Prism-RAG",
  "version": "0.1.0",
  "environment": "Development",
  "roles": [ "api" ],
  "plugins": [
    { "id": "queue.postgres", "displayName": "PostgreSQL queue, event bus and leases", "version": "0.1.0",
      "status": "enabled", "implements": [ "JobQueue", "EventBus", "Leases" ], "health": "healthy" },
    { "id": "storage.filesystem", "displayName": "File-system blob store", "version": "0.1.0",
      "status": "enabled", "implements": [ "BlobStore" ], "health": null }
  ],
  "telemetry": { "exporting": true, "serviceName": "api" }
}
```

The values above are illustrative. `status` is `enabled` or `disabled`; `health` is `healthy`, `degraded`, `unhealthy`, or null for a plugin without a health check. `telemetry.exporting` is true when `OTEL_EXPORTER_OTLP_ENDPOINT` is set; `serviceName` is `OTEL_SERVICE_NAME` or the application name. The endpoint does not report which provider key is selected for each port, nor the registrations of each plugin; `GET /api/v1/admin/plugins` (WP-9.2, platform administrators) does, with the state of each plugin's settings and their validation errors (see [Administration](../guide/administration.md#plugin-inventory)).

### Other views

| Where | What |
|---|---|
| `prismrag admin status` | The same information from the command line |
| `prismrag admin config explain` | Each setting a host started on this machine would read, masked when secret, and its source |
| `/health/ready` | Includes the check `plugins`: unhealthy while a plugin serving a selected infrastructure port is unhealthy, degraded while any other enabled plugin is unhealthy or degraded. It reflects the results recorded at start-up |
| `PluginRegistry` (in code) | `Plugins` (manifest, origin, status, health), `Registrations` (port, key, plugin, type), `HealthChecks`, `ProviderKeys(port)`, `FindProvider(port, key)` |

## Related

- [The plugin model](README.md), [Writing a plugin](writing-a-plugin.md), [Port reference](port-reference.md)
- [Operate: configuration](../operate/configuration.md), [monitoring and health](../operate/monitoring-and-health.md), [troubleshooting](../operate/troubleshooting.md), [security hardening](../operate/security-hardening.md)
- Specification: [design 03 §5 Configuration](../../../design/03-plugin-architecture.md#5-configuration), [§8 Discovery and loading](../../../design/03-plugin-architecture.md#8-discovery-and-loading); [WP-0.5](../../../implementation/01-phase-0-foundations.md); deviations log in [`STATUS.md`](../../../implementation/STATUS.md)
