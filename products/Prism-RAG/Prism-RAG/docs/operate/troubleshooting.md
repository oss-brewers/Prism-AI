# Troubleshooting

**Level:** Beginner → Advanced · **Status:** Available now — for what exists today (start-up checks of the hosts, plugins, migrator, bootstrap and the CLI). The diagnostics bundle `prismrag admin diagnostics` (WP-9.4, awaiting review) writes the system information, status, plugins, runtime settings and dead letters, with a host's masked configuration, into one zip for support

## In short

Prism-RAG is designed to fail early and say why: when a setting is wrong, a plugin is missing or the database is at the wrong version, the host stops at start-up with a message that names the setting at fault and what to do. Most problems are therefore solved by reading the first error in the host's log, finding it on this page, and changing one setting. The messages below are quoted from the code; parts in angle brackets are filled in at run time.

## How to diagnose

1. **Find the first error.** A start-up failure is an exception that stops the process. In the Aspire dashboard open the resource's console log; elsewhere, read the process's standard output. Later errors are often consequences of the first.
2. **Note the setting it names.** Most messages quote a key such as `PrismRag:Plugins:BlobStore:Provider`. As an environment variable that is `PrismRag__Plugins__BlobStore__Provider`.
3. **Check what the host reads.** Run `prismrag admin config explain --directory <host folder> --environment <environment>` to see each setting, its (masked) value and which file or variable set it ([Configuration](configuration.md)).
4. **Check what the host runs.** Once it is up, `GET /api/v1/system/info` or `prismrag admin status` lists its environment, roles and plugins with their health.
5. **Check readiness.** `/health/ready` answers 503 when a plugin that serves a required port is unhealthy ([Monitoring and health](monitoring-and-health.md)).
6. **Quote the trace id.** Every error answer of the API is a problem document with a `code` and a `traceId`; search the logs and traces for that id.

## Start-up failures

### A required port has no provider

```text
The setting 'PrismRag:Plugins:SearchIndex:Provider' is not set, and the host needs a SearchIndex provider. No enabled plugin provides one; add a plugin that does to 'PrismRag:Plugins:Load:Enabled'.
```

**Cause.** The required ports are `SearchIndex`, `BlobStore`, `JobQueue`, `EventBus`, `Leases` and `SecretStore`, checked in that order. Outside `Development` nothing is preselected. The most common cause is starting a host without `ASPNETCORE_ENVIRONMENT=Development` on a development machine, so the development plugin selection is not read.

**Fix.** Run in `Development`, or set a provider for every required port. When plugins are enabled but the key is wrong, the message ends with the keys that are available instead: `The available keys are: <keys>.`

Note: there is no production search provider yet (the PostgreSQL search plugin is WP-3.3), so outside development `SearchIndex` can only be served by the in-memory test plugin.

### A provider key that no plugin registers

```text
The setting 'PrismRag:Plugins:<Port>:Provider' is '<key>', but no enabled plugin registers a <Port> provider under that key. The available keys are: <keys>.
```

**Fix.** Use the provider key, not the plugin id: `postgres` (from `queue.postgres`), `filesystem` (from `storage.filesystem`), `dataprotection` (from `secrets.dataprotection`), `memory` (from `testing.memory`). Make sure the plugin is listed in `PrismRag:Plugins:Load:Enabled`.

### A plugin that is not compiled in

```text
The setting 'PrismRag:Plugins:Load:Enabled' names the plugin '<id>', which is not compiled into this host, and dynamic loading is switched off. The plugins compiled in are: <ids>.
```

If the host has none, the message ends `This host has no plugins compiled in.` **Fix.** Correct the id (compare with the list), or load the plugin dynamically (next section). A build made with `PrismRagIncludeTestPlugins=false` does not contain `testing.memory`.

### Malformed plugin settings

```text
The setting 'PrismRag:Plugins:Load:Enabled' is not valid. '<id>' does not have the form of a plugin id, for example 'search.postgres'.
The setting 'PrismRag:Plugins:Load:Enabled' is not valid. '<id>' is listed more than once.
The setting 'PrismRag:Plugins:Load:AllowList' is not valid. '<hash>' is not a SHA-256 hash of 64 hexadecimal digits.
```

### A plugin's own settings are missing or wrong

```text
The settings of the plugin '<id>' are not valid. <path>:<Member>: <reason>
The settings of the plugin '<id>' under '<path>' could not be read: <reason>
```

**Example.** `The settings of the plugin 'queue.postgres' are not valid. PrismRag:Plugins:JobQueue:Options:ConnectionString: The ConnectionString field is required.` — the PostgreSQL queue was enabled without its connection string. The Aspire application model passes it; a hand-started host must set `PrismRag__Plugins__JobQueue__Options__ConnectionString` (and likewise `…SecretStore__Options__ConnectionString` and `…BlobStore__Options__Root`). The first form names each failing key; the second means a value could not be converted (for example a time span that is not `hh:mm:ss`).

### A plugin needs another plugin

```text
The plugin '<id>' requires the plugin '<other>'; add it to 'PrismRag:Plugins:Load:Enabled'.
```

### A plugin built for another contract version

```text
The plugin '<id>' was built against contract version <x.y>, and this host implements <x.y>. A plugin loads when it has the same major version and a minor version the host already has.
```

**Fix.** Use a build of the plugin made against this host's contract version.

### A plugin failed or misbehaved while registering

```text
The plugin '<id>' failed while registering: <reason>
The plugin '<id>' removed or replaced a service that was registered before it. A plugin may only add services.
The manifest of the plugin '<id>' declares the port <Port>, but the plugin registered nothing for it.
The <Port> provider '<key>' of the plugin '<id>' could not be created: <reason>
```

The first is how a plugin's own refusal reaches you; see the secret store below.

### A plugin is unhealthy at start-up

```text
A plugin that serves a selected infrastructure port is unhealthy, so the host cannot start. '<id>' (<check>): <description>
```

**Cause.** For `queue.postgres`, usually the database is unreachable or its tables are missing (the migrator has not run). **Fix.** Check the connection string and run the migrator.

### The secret store refuses to start in production

```text
The plugin 'secrets.dataprotection' failed while registering: The secret store's key ring would be stored unencrypted. Production needs a key-encryption key: set the KeyEncryption setting to Key (with Key) or Certificate (with CertificatePath).
```

**Fix.** Set `PrismRag:Plugins:SecretStore:Options:KeyEncryption` to `Key` with `…:Key` (32 random bytes, base64) or to `Certificate` with `…:CertificatePath`. See [Security hardening](security-hardening.md). Related messages from the same plugin:

| Message | Meaning |
|---|---|
| `The Key setting must be 32 bytes, base64-encoded; it is <n>.` | The key has the wrong length |
| `The Key setting is not base64.` | The key is not base64 text |
| `The CertificatePath setting must name a certificate file; '<path>' does not exist.` | Wrong path, or the file is not mounted |
| `The certificate of the CertificatePath setting has no private key, so it cannot decrypt the key ring.` | Export the certificate with its private key (PKCS #12) |
| `The key ring was encrypted with another key-encryption key than the one configured.` | The key or certificate changed, or the database came from another installation. Restore the original key; without it, the stored secrets cannot be read |

### A host refuses to start in production: the hosts' key ring

```text
The hosts' Data Protection key ring (session cookies, anti-forgery, embed tokens) would be stored unencrypted. Production needs a key-encryption key: set PrismRag:Identity:DataProtection:KeyEncryption to Key (with PrismRag:Identity:DataProtection:Key) or Certificate (with PrismRag:Identity:DataProtection:CertificatePath).
```

**Fix.** Give the host `PrismRag:Security:KeyEncryptionKeyFile`, as the Compose and Kubernetes assets do, or the settings the message names; every API and worker host needs the same key. The other messages are those of the secret store above, with the setting named in full (`The PrismRag:Identity:DataProtection:Key setting is not base64.`). Users signed out after a restore or a change of key: the hosts' key ring was encrypted with another key-encryption key, so the cookies it sealed cannot be read and a new key is made; users sign in again.

### The database schema does not match

```text
The database has no schema version. Run the migrator (PrismRag.Migrator) against it, then start this host. This host needs schema 1.18.
The database schema is at <found>; this host needs 1.18. Run the migrator (PrismRag.Migrator) of this release, then start this host.
The database schema is at <found>, from a newer release; this host understands 1.x only. Upgrade the host to the release that migrated the database.
```

**Fix.** Run the migrator of the same release as the host ([Database and migrations](database-and-migrations.md)). After `PrismRag.Migrator --target …` no version is recorded on purpose, so the first message appears until the migrator runs again without `--target`. The third message means a later release migrated the database: start the hosts of that release, or restore the database from a backup taken before the upgrade ([Backup and restore](backup-and-restore.md)); a host is never run against a newer major version.

### A host setting is wrong

```text
The setting 'PrismRag:Host:Roles' holds '<name>', which is not a role. The roles are: api, ingestion, compilation, sync, runs, channels, scheduler, or all.
The setting 'PrismRag:Host:Roles' gives the worker the role 'api'. The worker serves no public HTTP; run the API host for that.
The setting 'PrismRag:Host:ShutdownDrainSeconds' is '<value>'; it must be a number of seconds from 0 to 3600.
```

### Dynamic plugin loading

| Message | Fix |
|---|---|
| `The plugin '<id>' is not compiled into this host, and dynamic loading is switched off. Set 'PrismRag:Plugins:Load:DynamicDirectory' to load plugins from disk.` | Set the folder, or use a compiled-in plugin |
| `The plugin '<id>' is not compiled into this host and was not found on disk: there is no plugin.json in '<folder>'.` | Put the plugin in a sub-folder named after its id, with its `plugin.json` manifest |
| `The assembly of the plugin '<id>' (<file>) is not on the allow-list, so it was not loaded. Its SHA-256 is <hash>; add that to 'PrismRag:Plugins:Load:AllowList' only if you trust the plugin.` | Add the hash, if you trust the plugin |
| `The folder '<id>' holds the plugin '<other>'. The folder name, the id in plugin.json and the id of the plugin must agree.` | Rename the folder or fix the manifest |
| `The file '<path>' must be a JSON object with the text properties 'id' and 'assembly', …` | Fix the manifest |
| `The assembly of the plugin '<id>' declares no plugin entry point.` | The assembly is not a Prism-RAG plugin |

## Migrator

| Output | Exit code | Fix |
|---|---|---|
| `No database is configured. Set the connection string ConnectionStrings:prismrag.` followed by the usage | 3 | Set `ConnectionStrings__prismrag` or pass `--ConnectionStrings:prismrag "<…>"` |
| `--dry-run and --target cannot be used together.` | 2 | Use one |
| `'<value>' is not <module>:<migration>.` | 2 | For example `--target identity:0` |
| `The migration failed: <reason>` | 1 | Read the log lines before it for the module that failed |
| `There is no module '<name>'. The modules are: infrastructure, identity, platform, …` (in the failure reason) | 1 | Use one of the listed names |
| `The migration failed: The database schema is at <found>, from a newer release; this migrator applies <version> and changes nothing in a newer major version. …` | 1 | Run the migrator of the release that migrated the database, or a later one (WP-9.12) |
| `The schema is at <found>, from a newer release of this major version, which this release runs against; it is kept.` | 0 | Nothing: an older migrator never lowers the version a newer one recorded |

## Backup and restore

| Symptom | Cause and fix |
|---|---|
| `switch-wal` says archiving is off | Run `prismrag-backup.sh enable-archiving` in the postgres service and restart it ([Backup and restore](backup-and-restore.md)) |
| `restore-database` says PostgreSQL is running | Stop the postgres service first; a server that did not stop cleanly leaves `postmaster.pid` behind: start and stop it once |
| The postgres service does not start after a restore, and its log says `recovery ended before configured recovery target was reached` | The archive does not reach the moment: choose an earlier one, or copy the missing segments of the log back into `pgarchive` |
| Its log says the requested recovery stop point is before the consistent recovery point | The moment is earlier than the end of the base backup: restore an older base backup |
| Documents fail when the index is rebuilt after a restore | Their blobs are missing: restore the first blob snapshot taken at or after the moment the database was restored to |
| Stored secrets (model provider keys, connector credentials) cannot be read after a restore | The key-encryption key is not the one the key ring was encrypted with: put back the copy taken with `prismrag-backup.sh keys` |

## A deprecated API operation

A response with the `Deprecation` and `Sunset` headers comes from an operation that will be removed after the sunset; the `Link` header and the API description (`x-successor`) name what replaces it. Move to the successor before the sunset; the release notes list every deprecated operation ([Upgrade](../deploy/upgrade.md)).

## First sign-in

| Symptom | Cause and fix |
|---|---|
| No account can sign in on a new installation | Nobody exists until bootstrap. Find the warning `No user exists yet. Create the first administrator with the bootstrap code <code> at POST /api/v1/auth/bootstrap. The code works once.` in the API host's log, and use the code with `prismrag admin bootstrap --server <url> --code <code> --email <address> --display-name <name>` or the web client's bootstrap page |
| `auth.bootstrap_code_invalid`: "The bootstrap code is wrong. Use the code the host printed to its log." | With several API hosts each prints its own code; use the code of the host you are talking to, or set `PrismRag:Identity:BootstrapCode`. A host restarted before bootstrap prints a new code |
| `auth.bootstrap_unavailable`: "This installation already has users; bootstrap is over." | Sign in instead |
| `auth.https_required`: "Use HTTPS: credentials are not accepted over plain HTTP." | Outside `Development` the credential routes need HTTPS; behind a TLS-terminating proxy see [Security hardening](security-hardening.md) |
| `auth.antiforgery_failed`: "Send the anti-forgery token from GET /api/v1/auth/antiforgery in the X-CSRF-TOKEN header." | A state-changing request without the token; clients built on `@prismrag/client` or `PrismRag.Client` fetch it for you |
| `auth.registration_closed`: "Registration is not open. Ask an administrator for an account or an invitation." | `PrismRag:Identity:Registration` is `Closed` (the default) |
| HTTP 429 on sign-in | More than 10 authentication requests a minute from one address; an administrator can raise `ratelimit.authentication_per_minute` |
| Password-reset emails never arrive | `PrismRag:Identity:Smtp:Host` is not set, so no email is sent |

## CLI

| Message | Fix |
|---|---|
| `No migrator was found beside this tool in <folder>. Name it with --migrator or PRISMRAG_MIGRATOR, or run the migrator container of the deployment.` | Point `prismrag admin migrate` at the migrator |
| `There is no migrator at <path>.` | Wrong `--migrator` path |
| `There is no profile '<name>'. Sign in first: prismrag auth login --server https://your-deployment` | Sign in with that profile, or pick another with `--profile` |
| `Give the deployment's address with --server.` | `admin bootstrap` needs the server the first time |

## Faults at run time

| Symptom | Explanation |
|---|---|
| `/health/ready` answers 503 with `database: The database did not answer within 2 seconds.` while `/health/live` answers 200 | The platform database accepts connections but does not answer: it is paused, overloaded or cut off. The host stays out of service until it answers again; nothing needs restarting. Check the database's own health and the network between them |
| API requests answer `503` with the code `database.unavailable` and `Retry-After: 5`, and the log says `The database does not answer (…); requests that need it are answered 503 until it does` | The same: the API host asks the database every second and, while it does not answer, ends each request at once rather than after the database driver's timeouts. The requests answer again within a second of the database answering. A single request answered 503 with the log line `A request found the database not answering (…); the host asks it again now`, and no `The database does not answer` after it, was one slow connection of a busy database: look at the database's load and connection count |
| A dead-lettered job is shown as unreadable, with the error "The job's payload is not a job envelope, so no worker can run it" | Its row in `jobs` held something other than a job envelope, so the queue set it aside on its first lease. Discard it; a re-drive would only set it aside again. Find what wrote the row |
| With NATS as the broker, documents uploaded while a host was cut off the network or crashed stay queued for up to `EventVisibilityTimeout` (30 s by default) before another host starts them | Expected: the upload's event was held by the host that stopped answering, and JetStream gives it to another host when that time passes without word from the holder. A longer value delays this; a handler that runs longer than it keeps its event, as its host reports progress |

## Other

| Symptom | Explanation |
|---|---|
| `PrismRag.ParserHost` exits immediately with code 64 | Expected: it is a placeholder until its protocol arrives with WP-5.1 (R2) |
| Data in the search index is gone after a restart | Expected in development: the index is the in-memory test plugin |
| Signed out after the API host restarts, or randomly with several API hosts | The API host's own Data Protection keys are not persisted or shared yet; see [Security hardening](security-hardening.md) |
| `./build.ps1 <target>` says `The target '<name>' is not implemented yet. It arrives with WP-x.y.` | The target is planned but not built; see [Building and testing](../contributing/building-and-testing.md) |

## Related

- [Configuration](configuration.md) · [Database and migrations](database-and-migrations.md) · [Security hardening](security-hardening.md) · [Monitoring and health](monitoring-and-health.md)
- [Extending: configuration and loading](../extending/configuration-and-loading.md)
- [Guide: APIs, SDKs and CLI](../guide/apis-sdks-and-cli.md)
- Design document 07, [sections 8 and 11](../../../design/07-api-security-operations.md)
