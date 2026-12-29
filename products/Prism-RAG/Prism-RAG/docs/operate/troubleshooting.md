# Troubleshooting

**Level:** Beginner → Advanced · **Status:** Available — the start-up checks of the hosts, access, plugins, key rings, the migrator and the CLI; the diagnostics bundle `prism-rag admin diagnostics` writes the system information, status, plugins, runtime settings and dead letters, with a host's masked configuration, into one zip for support

## In short

Prism-RAG is designed to fail early and say why: when a setting is wrong, a plugin is missing or the database is at the
wrong version, the host stops at start-up with a message that names the setting at fault and what to do. Most problems
are therefore solved by reading the first error in the host's log, finding it on this page, and changing one setting.
The messages below are quoted from the code; parts in angle brackets are filled in at run time.

## How to diagnose

1. **Find the first error.** A start-up failure is an exception that stops the process. Read the process's standard
   output, or `docker compose logs <service>`. Later errors are often consequences of the first.
2. **Note the setting it names.** Most messages quote a key such as `Prism:Rag:Plugins:BlobStore:Provider`. As an
   environment variable that is `Prism__Rag__Plugins__BlobStore__Provider`.
3. **Check what the host reads.** Run `prism-rag admin config explain --directory <host folder> --environment <environment>`
   to see each setting, its (masked) value and which file or variable set it ([Configuration](configuration.md)).
4. **Check what the host runs.** Once it is up, `GET /rag/v1/system/info` or `prism-rag admin status` lists its
   environment, roles and plugins with their health.
5. **Check readiness.** `/health/ready` answers 503 when the database or a plugin that serves a required port is
   unhealthy ([Monitoring and health](monitoring-and-health.md)).
6. **Quote the trace id.** Every error answer of the API is a problem document with a `code`, `retryable` and a
   `traceId`; search the logs and traces for that id.

## Start-up failures

### Settings under the old root are ignored

```text
<n> setting(s) under the old root PrismRag: are ignored; the root is now Prism:Rag: (environment variables Prism__Rag__…): <keys>
```

**Cause.** A deployment file or an `appsettings` file still uses the platform's root `PrismRag:` (`PrismRag__…`).
**Fix.** Rename each key to `Prism:Rag:…` (`Prism__Rag__…`). The host starts anyway, without those settings, which is
usually why a later check fails.

### No way to authenticate a caller

```text
No way to authenticate a caller: configure Prism:Rag:Access:Issuers, or allow API keys.
```

**Fix.** Give the host an issuer (`Prism:Rag:Access:Issuers:0:Authority`, `:Audience`), or leave
`Prism:Rag:Access:AllowApiKeys` at `true`. See [Access and API keys](../guide/access-and-api-keys.md).

### A required port has no provider

```text
The setting 'Prism:Rag:Plugins:SearchIndex:Provider' is not set, and the host needs a SearchIndex provider. No enabled plugin provides one; add a plugin that does to 'Prism:Rag:Plugins:Load:Enabled'.
```

**Cause.** The required ports are `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases` and `SecretStore`. Outside
`Development` nothing is preselected. **Fix.** Set a provider for every required port, as the Compose files do. When
plugins are enabled but the key is wrong, the message ends with the keys that are available instead:
`The available keys are: <keys>.`

### A provider key that no plugin registers

```text
The setting 'Prism:Rag:Plugins:<Port>:Provider' is '<key>', but no enabled plugin registers a <Port> provider under that key. The available keys are: <keys>.
```

**Fix.** Use the provider key, not the plugin id: `postgres` (from `queue.postgres` or `search.postgres`), `filesystem`
(from `storage.filesystem`), `dataprotection` (from `secrets.dataprotection`). Make sure the plugin is listed in
`Prism:Rag:Plugins:Load:Enabled`.

### A plugin that is not compiled in

```text
The setting 'Prism:Rag:Plugins:Load:Enabled' names the plugin '<id>', which is not compiled into this host, and dynamic loading is switched off. The plugins compiled in are: <ids>.
```

**Fix.** Correct the id (compare with the list), or load the plugin dynamically (below). The platform's plugins that left
with the re-scope (the model providers, the channels, the agent tools and nodes, the sandbox, the workflow hosts) are not
compiled in any more: remove them from the list.

### Malformed plugin settings

```text
The setting 'Prism:Rag:Plugins:Load:Enabled' is not valid. '<id>' does not have the form of a plugin id, for example 'search.postgres'.
The setting 'Prism:Rag:Plugins:Load:Enabled' is not valid. '<id>' is listed more than once.
The setting 'Prism:Rag:Plugins:Load:AllowList' is not valid. '<hash>' is not a SHA-256 hash of 64 hexadecimal digits.
```

### A plugin's own settings are missing or wrong

```text
The settings of the plugin '<id>' are not valid. <path>:<Member>: <reason>
The settings of the plugin '<id>' under '<path>' could not be read: <reason>
```

**Example.** `The settings of the plugin 'queue.postgres' are not valid. Prism:Rag:Plugins:JobQueue:Options:ConnectionString: The ConnectionString field is required.`
— the PostgreSQL queue was enabled without its connection string. Given the database as parts
(`Prism:Rag:Database:Host` and the rest), the host gives the PostgreSQL plugins theirs; a host given neither must set
`Prism__Rag__Plugins__JobQueue__Options__ConnectionString` (and likewise for `SecretStore` and `SearchIndex`).

### A plugin needs another plugin, or another contract version

```text
The plugin '<id>' requires the plugin '<other>'; add it to 'Prism:Rag:Plugins:Load:Enabled'.
The plugin '<id>' was built against contract version <x.y>, and this host implements <x.y>. A plugin loads when it has the same major version and a minor version the host already has.
```

### A plugin failed or misbehaved while registering

```text
The plugin '<id>' failed while registering: <reason>
The plugin '<id>' removed or replaced a service that was registered before it. A plugin may only add services.
The manifest of the plugin '<id>' declares the port <Port>, but the plugin registered nothing for it.
The <Port> provider '<key>' of the plugin '<id>' could not be created: <reason>
```

### A plugin is unhealthy at start-up

```text
A plugin that serves a selected infrastructure port is unhealthy, so the host cannot start. '<id>' (<check>): <description>
```

**Cause.** For `queue.postgres`, usually the database is unreachable or its tables are missing (the migrator has not
run). **Fix.** Check the connection string and run the migrator.

### The secret store refuses to start in production

```text
The plugin 'secrets.dataprotection' failed while registering: The secret store's key ring would be stored unencrypted. Production needs a key-encryption key: set the KeyEncryption setting to Key (with Key) or Certificate (with CertificatePath).
```

**Fix.** Give the host `Prism:Rag:Security:KeyEncryptionKeyFile`, as the Compose and Kubernetes assets do, or set
`Prism:Rag:Plugins:SecretStore:Options:KeyEncryption` to `Key` with `…:Key` (32 random bytes, base64) or to
`Certificate` with `…:CertificatePath`. Related messages:

| Message | Meaning |
|---|---|
| `The Key setting must be 32 bytes, base64-encoded; it is <n>.` | The key has the wrong length |
| `The Key setting is not base64.` | The key is not base64 text |
| `The CertificatePath setting must name a certificate file; '<path>' does not exist.` | Wrong path, or the file is not mounted |
| `The certificate of the CertificatePath setting has no private key, so it cannot decrypt the key ring.` | Export the certificate with its private key (PKCS #12) |
| `The key ring was encrypted with another key-encryption key than the one configured.` | The key or certificate changed, or the database came from another installation. Restore the original key; without it, the stored secrets cannot be read |

### The hosts' key ring refuses to start in production

```text
The hosts' Data Protection key ring (passage handles) would be stored unencrypted. Production needs a key-encryption key: set Prism:Rag:Access:DataProtection:KeyEncryption to Key (with Prism:Rag:Access:DataProtection:Key) or Certificate (with Prism:Rag:Access:DataProtection:CertificatePath).
```

**Fix.** Give the host `Prism:Rag:Security:KeyEncryptionKeyFile`, or the settings the message names; every API and
worker host needs the same key. After a restore or a change of key, passage handles issued before cannot be resolved
(`citation.bad_ref`): the caller retrieves again.

### Prism Gateway refuses a connection

Prism Gateway checks its connections when the host starts: an unknown setting, a missing required one, an `http`
endpoint without consent or an unknown provider stops start-up with a message that names the key and the fix.
**Fix.** Correct `Prism:Gateway:Connections:<name>:…`: the provider is `openai`, `openai-compatible`, `ollama`, or
another provider Prism Gateway has; an `http` endpoint (a local Ollama) needs `AllowInsecureTransport=true`. See
[Models through Prism Gateway](../guide/models-through-prism-gateway.md).

### The database schema does not match

```text
The database has no schema version. Run the migrator (PrismRag.Migrator) against it, then start this host. This host needs schema 1.0.
The database schema is at <found>; this host needs 1.0. Run the migrator (PrismRag.Migrator) of this release, then start this host.
The database schema is at <found>, from a newer release; this host understands 1.x only. Upgrade the host to the release that migrated the database.
The database was made before the migration baseline of Prism-RAG 1.0: its history holds migrations this release no longer has. A database of that form is not upgraded in place. Recreate it (drop and create it, then run the migrator), and load its content again through the API: make the datasets and upload the original documents.
```

**Fix.** Run the migrator of the same release as the host ([Database and migrations](database-and-migrations.md)).
After `PrismRag.Migrator --target …` no version is recorded on purpose, so the first message appears until the migrator
runs again without `--target`. A database made before the one baseline of C7.1 (by the platform, or by the context
layer at schema 2.x or 3.x) is not upgraded: a host reports it as from a newer release, and the migrator refuses it with
the last message. Recreate it, run the migrator, and bring the content in again through the API.

### A host setting is wrong

```text
The setting 'Prism:Rag:Host:Roles' holds '<name>', which is not a role. The roles are: api, ingestion, compilation, sync, scheduler, or all.
The setting 'Prism:Rag:Host:Roles' gives the worker the role 'api'. The worker serves no public HTTP; run the API host for that.
The setting 'Prism:Rag:Host:ShutdownDrainSeconds' is '<value>'; it must be a number of seconds from 0 to 3600.
```

The platform's roles `runs` and `channels` are refused as unknown: remove them.

### Dynamic plugin loading

| Message | Fix |
|---|---|
| `The plugin '<id>' is not compiled into this host, and dynamic loading is switched off. Set 'Prism:Rag:Plugins:Load:DynamicDirectory' to load plugins from disk.` | Set the folder, or use a compiled-in plugin |
| `The plugin '<id>' is not compiled into this host and was not found on disk: there is no plugin.json in '<folder>'.` | Put the plugin in a sub-folder named after its id, with its `plugin.json` manifest |
| `The assembly of the plugin '<id>' (<file>) is not on the allow-list, so it was not loaded. Its SHA-256 is <hash>; add that to 'Prism:Rag:Plugins:Load:AllowList' only if you trust the plugin.` | Add the hash, if you trust the plugin |
| `The folder '<id>' holds the plugin '<other>'. The folder name, the id in plugin.json and the id of the plugin must agree.` | Rename the folder or fix the manifest |
| `The assembly of the plugin '<id>' declares no plugin entry point.` | The assembly is not a Prism-RAG plugin |

## Migrator

| Output | Exit code | Fix |
|---|---|---|
| `No database is configured. …` followed by the usage | 3 | Set `ConnectionStrings__prismrag` or the `Prism__Rag__Database__…` parts |
| `--dry-run and --target cannot be used together.` | 2 | Use one |
| `'<value>' is not <module>:<migration>.` | 2 | For example `--target knowledge:0` |
| `The migration failed: <reason>` | 1 | Read the log lines before it for the module that failed |
| `There is no module '<name>'. The modules are: <modules>.` (in the failure reason) | 1 | Use one of the listed names |
| `The migration failed: The database schema is at <found>, from a newer release; this migrator applies <version> and changes nothing in a newer major version. …` | 1 | Run the migrator of the release that migrated the database, or a later one |
| `The schema is at <found>, from a newer release of this major version, which this release runs against; it is kept.` | 0 | Nothing: an older migrator never lowers the version a newer one recorded |

## Callers are refused

| Answer | Cause and fix |
|---|---|
| 401 `access.unauthenticated` | No credential, an expired token, or a key that is revoked, expired or unknown. Send `Authorization: Bearer <token or key>` |
| 401 `access.tenant_missing` | The token has no tenant claim: the issuer must put the tenant in `tenant_id`, or the deployment must name its claim (`Prism:Rag:Access:Claims:Tenant`, or the issuer's own `Claims:Tenant`) |
| 403 `access.tenant_unknown` | `KnownTenantsOnly` is on and the tenant has no row: an administrator of the deployment creates it (`PUT /rag/v1/admin/tenants/{tenant}`) |
| 403 `access.tenant_suspended`; 410 `access.tenant_erasing` | The tenant is suspended, or being erased |
| 403 `access.forbidden` | The caller's permissions or grants do not allow the action; `GET /rag/v1/whoami` shows the tenant, subject, groups and permissions the deployment read from the credential |
| 404 for a dataset that exists | The caller may not read it: Prism-RAG answers a resource the caller may not see as not found |
| `auth.https_required`: "Use HTTPS: credentials are not accepted over plain HTTP." | Outside `Development` the credential routes need HTTPS; behind a TLS-terminating proxy see [Security hardening](security-hardening.md) |
| 404 for a route under `/api/v1` | Only the reference API host answers the old root; a host that embeds Prism-RAG serves `/rag/v1` alone |
| 409 `strategy.unavailable` for `agentic` | No agentic retriever is registered in this host: the strategy needs a host that supplies one ([Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)) |
| `model.*`, `gateway.*`, `quota.*` | Prism Gateway's codes, passed through with their `retryable`: a connection, a route or a tenant's model quota. See Prism Gateway's documentation |

## Backup and restore

| Symptom | Cause and fix |
|---|---|
| `switch-wal` says archiving is off | Run `prismrag-backup.sh enable-archiving` in the postgres service and restart it ([Backup and restore](backup-and-restore.md)) |
| `restore-database` says PostgreSQL is running | Stop the postgres service first; a server that did not stop cleanly leaves `postmaster.pid` behind: start and stop it once |
| The postgres service does not start after a restore, and its log says `recovery ended before configured recovery target was reached` | The archive does not reach the moment: choose an earlier one, or copy the missing segments of the log back into `pgarchive` |
| Documents fail when the index is rebuilt after a restore | Their blobs are missing: restore the first blob snapshot taken at or after the moment the database was restored to |
| Stored secrets (connector or model-connection credentials) cannot be read after a restore | The key-encryption key is not the one the key ring was encrypted with: put back the copy taken with `prismrag-backup.sh keys` |

## A deprecated API operation

A response with the `Deprecation` and `Sunset` headers comes from an operation that will be removed after the sunset;
the `Link` header and the API description (`x-successor`) name what replaces it. Move to the successor before the sunset
([Upgrade](../deploy/upgrade.md)).

## CLI

| Message | Fix |
|---|---|
| `No migrator was found beside this tool in <folder>. Name it with --migrator or PRISM_RAG_MIGRATOR, or run the migrator container of the deployment.` | Point `prism-rag admin migrate` or `admin bootstrap` at the migrator |
| `There is no migrator at <path>.` | Wrong `--migrator` path |
| `There is no profile '<name>'. Sign in first: prism-rag auth login --server https://your-deployment` | Sign in with that profile (an API key or a token on standard input), or pick another with `--profile` |
| `Give the deployment's address with --server.` | `auth login` needs the server the first time |

## Faults at run time

| Symptom | Explanation |
|---|---|
| `/health/ready` answers 503 with `database: The database did not answer within 2 seconds.` while `/health/live` answers 200 | The database accepts connections but does not answer: it is paused, overloaded or cut off. The host stays out of service until it answers again; nothing needs restarting |
| API requests answer `503` with the code `database.unavailable` and `Retry-After: 5` | The same: the API host asks the database every second and, while it does not answer, ends each request at once rather than after the database driver's timeouts |
| A dead-lettered job is shown as unreadable, with the error "The job's payload is not a job envelope, so no worker can run it" | Its row in `jobs` held something other than a job envelope, so the queue set it aside on its first lease. Discard it; a re-drive would only set it aside again |
| With NATS as the broker, documents uploaded while a host was cut off stay queued for up to `EventVisibilityTimeout` (30 s by default) before another host starts them | Expected: the upload's event was held by the host that stopped answering, and JetStream gives it to another host when that time passes |
| An answer ends with `completeness` partial | A strategy reached a bound (rounds, tokens, time) or found its requirements missing (no compiled graph, no communities) and returned what it had; the trace says which |
| A document fails to ingest at the embed stage | Most often the embedding model cannot be reached: check the Prism Gateway connection and the default embedding model ([Models through Prism Gateway](../guide/models-through-prism-gateway.md)); the run's log names the error. The model providers' state is Prism Gateway's, not reported by Prism-RAG's API ([Prism Gateway operations](../../../../Prism-Gateway/docs/operations.md)) |

## Related

- [Configuration](configuration.md) · [Database and migrations](database-and-migrations.md) · [Security hardening](security-hardening.md) · [Monitoring and health](monitoring-and-health.md)
- [Extending: configuration and loading](../extending/configuration-and-loading.md)
- [Guide: APIs, SDKs and CLI](../guide/apis-sdks-and-cli.md)
- Low-level design [L10, section 7 (errors)](../../../design/low-level-design/L10-api-contracts.md), [L11, section 1 (start-up validation)](../../../design/low-level-design/L11-hosting-and-operations.md)
