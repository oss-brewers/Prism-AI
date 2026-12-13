# Database and migrations

**Level:** Beginner → Advanced · **Status:** Partly available — PostgreSQL, the migrator, the schema version guard, row-level security, `prismrag admin migrate` and the search store's migration to Qdrant exist; and, with WP-9.12 (release R3), the upgrade test, the migrator's refusal of a newer schema, the backup scripts and the restore drill; and, with WP-10.3, MySQL as the relational tier 2 for the migrator only (the hosts run on PostgreSQL)

## In short

PostgreSQL is the only database Prism-RAG needs, and the only external dependency it cannot run without. The schema is never changed by the API host or the worker: a separate program, the migrator, applies it, records a schema version, and exits. Every host checks that version when it starts and refuses to run against a database it does not understand, with a message that says what to do. Back up the database and the secret store's key ring together; without the key ring, stored secrets cannot be read.

## Fundamentals

### Why one database

The design keeps the number of moving parts small: PostgreSQL is the relational store, and by default also the search store (`pgvector` plus full-text search, from WP-3.3), the job queue, the event bus and the leases (`queue.postgres`, available now). Other stores are optional plugins for larger deployments. The development image is `pgvector/pgvector:pg17`.

### What lives in it today

| Owner | Tables |
|---|---|
| Infrastructure | `schema_info`, `outbox_messages`, `inbox_messages`, `idempotency_records`, plus the history table of each module |
| Identity module | `users`, `user_logins`, `user_tokens`, `user_sessions`, `workspaces`, `workspace_members`, `invitations`, `api_keys`, `embed_tokens`, `host_data_protection_keys` (the hosts' key ring) |
| Platform module | `platform_settings`, `workspace_settings`, `operations`, `audit_events` |
| `queue.postgres` plugin | The queue, bus and lease tables (including `bus_events`), with a history table of their own |
| `secrets.dataprotection` plugin | `secrets`, `data_protection_keys` |

Each module has its own EF Core context and its own migration history; plugins ship their tables as SQL scripts that the migrator applies with a history table of their own. Column names are in snake case, and every table carries the `xmin` concurrency token.

### Two database roles

The initial migration creates a role **`prismrag_app`** (`NOLOGIN`) with the right to read and write the rows of every table the migrator creates, and nothing more: it cannot create or alter tables, write `schema_info` or read the migration history tables.

- **The migrator** runs with the login of its connection string, which must be able to create tables (the database owner).
- **The API host and the worker** take the role `prismrag_app` (`SET ROLE`) on every connection they open, so that the row-level security policies apply to them. The login of their connection string must therefore be a member of `prismrag_app` (or a superuser, as in development).

### Row-level security

Every table with a `workspace_id` column has a row-level security policy, and a test fails the build if one does not. On each connection the host sets the workspace of the current request. A connection that has not set a workspace sees no rows; one that has sees only that workspace's rows and cannot write another's. Application code applies the same rule a second time with an EF Core query filter, so either layer alone keeps workspaces apart. See [Architecture: security model](../architecture/security-model.md).

### MySQL: the relational tier 2

PostgreSQL is the default and the only database the API host and the worker run against. MySQL 8.4 is the **relational tier 2** (WP-10.3), and in this release it goes as far as the schema:

| What | On MySQL |
|---|---|
| Schema | Every module's migrations, generated from the same model as PostgreSQL's (`PrismRag.Infrastructure.Migrations.MySql`), with the model adapted: JSON documents in `json` columns, arrays as JSON, the case-insensitive e-mail columns in the collation `utf8mb4_0900_as_ci`, every other string compared byte for byte (`utf8mb4_bin`), PostgreSQL's identity columns and sequences as `AUTO_INCREMENT`, and the row version, which MySQL does not keep, in a column `row_version` the application raises on every save |
| Migrator | `PrismRag:Database:Provider` = `MySql`: the same steps, versions and refusals as on PostgreSQL; the agent templates are seeded |
| Workspace isolation | MySQL has no row-level security. Reads are kept to the workspace by the query filters, writes by the save-time guard, and, in the database, by three triggers on every workspace-owned table that refuse to insert, change or delete a row of a workspace other than the session's (`SQLSTATE 45000`). The triggers read the session's user variables `@prismrag_workspace_id` and `@prismrag_scope`; a session that set neither writes nothing. They do not hide rows from a read: on MySQL, keeping reads to a workspace rests on the application |
| Application role | The migration creates the role `prismrag_app` with `SELECT, INSERT, UPDATE, DELETE` on the database and nothing more, so a login that holds only this role cannot drop a trigger or change a table. Grant it to the hosts' login and make it the login's default, so that it holds on connecting: `GRANT prismrag_app TO 'prismrag_app_login'@'%'; SET DEFAULT ROLE prismrag_app TO 'prismrag_app_login'@'%'` |
| Indexes MySQL cannot say | PostgreSQL's filtered unique indexes and its `NULLS NOT DISTINCT` become unique indexes over expressions with the same effect; a filtered index that is not unique becomes a whole one; an index on a JSON document is left out; a string longer than a key allows is indexed by its first characters |
| Not on MySQL | Notifications (`NOTIFY`: listeners poll), monthly partitions (tables stay whole), and the plugins' schemas: the job queue, the event bus and the leases, the PostgreSQL secret store and the PostgreSQL search store keep their tables in PostgreSQL |
| Hosts | Refuse `MySql` at start-up: the services that write SQL by hand (the queue, the outbox's notifications, partitions, retention, usage and others) speak PostgreSQL only. The message names the setting |

So a MySQL database cannot yet carry a deployment on its own. The supported combinations, once the hosts run on it, are MySQL for the relational store with a search store that keeps its own data (Qdrant, Elasticsearch, OpenSearch, Azure AI Search, or the `Microsoft.Extensions.VectorData` bridge), a secret store of its own (Vault, Azure Key Vault or AWS), and a PostgreSQL database for the job queue, which every queue plugin keeps its rows in. SQL Server is not offered: its driver depends on a native network library under Microsoft's own licence terms, which the platform does not ship (see design document 01, section 10.3).

### Schema versions

The relational schema has a version `major.minor`, recorded in `schema_info` under the component `relational`. This build expects **1.18**.

- A **minor** step only adds (expand). A host runs against a database at its own version or any newer minor version of the same major version, which is what allows a rolling upgrade.
- A **major** step also removes or changes what an older release uses (contract). A host refuses a newer major version.

```mermaid
flowchart TD
    S[Host starts] --> R{"schema_info<br/>relational version"}
    R -- "missing" --> F1["Refuse: run the migrator"]
    R -- "older than 1.18" --> F2["Refuse: run the migrator of this release"]
    R -- "major above 1" --> F3["Refuse: upgrade the host"]
    R -- "1.18 or 1.x above" --> OK["Start"]
```

## Tasks

### Migrate a database

**With the migrator directly.** The database is the connection string `ConnectionStrings:prismrag`:

```powershell
$env:ConnectionStrings__prismrag = 'Host=db;Database=prismrag;Username=prismrag_owner;Password=…'
dotnet run --project src/Hosts/PrismRag.Migrator
```

or `PrismRag.Migrator --ConnectionStrings:prismrag "<connection string>"` for a published build. It applies, in order, the infrastructure, identity and platform migrations, then the plugin scripts of `queue.postgres` and `secrets.dataprotection`, records the schema version and prints one line per module, for example `identity: applied 3` or `platform: up to date`, then `Schema version 1.18 recorded.`

**See what would change first:**

```powershell
PrismRag.Migrator --dry-run
```

lists the pending migrations of every module and changes nothing.

**With the CLI** on a machine that has the migrator:

```powershell
prismrag admin migrate --dry-run
prismrag admin migrate --connection-string "Host=…"
```

The CLI runs the migrator named by `--migrator`, else by `PRISMRAG_MIGRATOR`, else the one published beside the CLI (`PrismRag.Migrator` or `PrismRag.Migrator.exe`), and returns its exit code. `--connection-string` is passed to the migrator as `ConnectionStrings__prismrag`.

**In the Aspire application model** the migrator is a resource that runs first; the API host and the worker wait for it to complete.

### Migrate a MySQL database

Create the database (`CREATE DATABASE prismrag CHARACTER SET utf8mb4`), then run the migrator as the database's owner with the provider set:

```powershell
$env:PrismRag__Database__Provider = 'MySql'
$env:ConnectionStrings__prismrag = 'Server=mysql;Port=3306;Database=prismrag;User ID=prismrag_owner;Password=<from your secret store>'
dotnet run --project src/Hosts/PrismRag.Migrator
```

With the database given as parts (`PrismRag:Database:Host` and the rest), `Provider` `MySql` makes a MySQL connection string, on port 3306 unless `Port` says otherwise, and gives none of the PostgreSQL plugins the platform's database. The owner's login creates triggers: with binary logging on, MySQL's default, a login without `SUPER` is refused (`ERROR 1419`) unless the server runs with `log_bin_trust_function_creators=1`; managed services usually set it through their parameter groups. A second run applies nothing; `--dry-run` lists the pending migrations of each module.

### Move one module to a chosen migration (development only)

```powershell
PrismRag.Migrator --target identity:0
```

moves one module up or down to the named migration (`0` undoes them all). It cannot be combined with `--dry-run` and does not work on plugin schemas. **No schema version is recorded afterwards**, so the hosts refuse to start until the migrator runs again without `--target`. The module names are `infrastructure`, `identity` and `platform`.

### Upgrade to a new release

As designed (design document 07, section 10.4):

1. Run the migrator of the new release. Releases are expand-only within a major version.
2. Roll the workers, then the API hosts. Old and new versions run side by side meanwhile; the old ones accept the newer minor version.
3. Each host checks `schema_info` (and, from Phase 6, the checkpoint format range it can resume).
4. A later release removes superseded columns (contract), raising the major version.

The migrator of an older release run against a database a newer release migrated changes nothing it should not: it refuses a newer major version, and keeps a newer minor version of its own major version rather than record its own (WP-9.12). The procedure, the compatibility policy and the upgrade test (`UpgradeTests`, `SchemaGuardTests`) are in [Upgrade](../deploy/upgrade.md). In the Compose profiles, `depends_on` with `service_completed_successfully` makes the hosts wait for a successful migration (WP-4.12).

### Move the search store to Qdrant

Available (WP-5.13). The records are copied with their vectors, so no model is called, and the hosts keep serving from PostgreSQL until you switch.

1. Enable the plugin on every host and point it at Qdrant's gRPC port:

   ```json
   "PrismRag": { "Plugins": {
     "Load": { "Enabled": [ "…", "search.postgres", "search.qdrant" ] },
     "Catalogue": { "search.qdrant": { "Endpoint": "http://qdrant:6334" } } } }
   ```

   Put an API key in `Catalogue:search.qdrant:ApiKey` through the secret store or the environment, never in a file.
2. Copy: `prismrag admin search migrate --target qdrant --wait`. It copies dataset by dataset; if it stops, run it again and it carries on with the next dataset.
3. Compare: `prismrag admin search verify --target qdrant --wait`. Each dataset's count of records must be the same in both stores, and samples read back from Qdrant must have the same text, generation and vector. The command exits with 1 and lists the datasets that differ.
4. Switch: set `PrismRag:Plugins:SearchIndex:Provider` to `qdrant` and restart the hosts. Keep `search.postgres` enabled, with its connection string under `Catalogue:search.postgres`, until you no longer need to copy back.

Qdrant stores cosine vectors at unit length; the embedding models the platform uses return unit vectors already. A record changed between the copy and the switch is copied by running the migration again, which, once a migration has finished, copies every dataset again.

A deployment whose Qdrant collections were written by a build from before 7 December 2026 (WP-9.9) runs `prismrag admin search rebuild --wait` once after upgrading. Those builds removed nothing from Qdrant when a document was deleted or indexed again, so search could still show the deleted document's passages and the old ones beside the new. The rebuild removes, dataset by dataset, every record of a document that no longer exists and every record of a generation other than its document's active one, then indexes each document again; its result counts the documents cleaned as `removed` (D-R1-06). Release 1.0 starts with no such collection.

### Back up and restore

Available (WP-9.12). The runbook, with the overlay and script of the Compose profiles, is [Backup and restore](backup-and-restore.md); in short:

| Store | Backup | On restore |
|---|---|---|
| PostgreSQL | Continuous archiving with point-in-time recovery | The authoritative state |
| Blob store | Versioning or replication at the provider; for `storage.filesystem`, a snapshot or copy of its `Root` directory | Originals and stage results |
| Search store | Snapshot where convenient | Optional: can be rebuilt from the two above with `prismrag admin search rebuild` (available, WP-5.13) |
| Key rings and key-encryption key | The key rings are in the database; the key-encryption key is backed up separately and securely | Without it, stored secrets are unreadable and must be entered again, and every user signs in again |

With `secrets.dataprotection` the key ring sits in the `data_protection_keys` table, and the hosts' own key ring (session cookies, anti-forgery, embed tokens) in `host_data_protection_keys`, each encrypted with the key-encryption key (`Key` setting) or certificate (`CertificatePath`). A database backup therefore contains the key rings *but not* what decrypts them: keep the key-encryption key or the certificate in a separate, secure backup ([Backup and restore](backup-and-restore.md#the-key-rings-and-the-key-encryption-key)).

The restore drill (FR-ADM-010: restore to a point in time, rebuild the index, compare evaluation results) is `RestoreDrillTests`, in the release tier (`./build.ps1 test-release`).

## Reference

### Migrator

| Item | Value |
|---|---|
| Usage | `PrismRag.Migrator [--dry-run] [--target <module>:<migration>] [configuration...]` |
| Connection string | `ConnectionStrings:prismrag` (`ConnectionStrings__prismrag`, or `--ConnectionStrings:prismrag "<…>"`) |
| Exit code 0 | Everything was applied, or the dry run listed it |
| Exit code 1 | A migration or a seed failed; the log says which (`The migration failed: …` on standard error) |
| Exit code 2 | The command line was wrong, or help was asked for (`--help`, `-h`, `-?`) |
| Exit code 3 | No database is configured: `No database is configured. Set the connection string ConnectionStrings:prismrag.` |
| Concurrency | Plugin scripts are applied under a PostgreSQL advisory lock, one transaction per script |
| Provider | `PrismRag:Database:Provider`: `Postgres` (the default) or `MySql` (the relational tier 2); another value is refused with exit code 2 |

### `prismrag admin migrate`

| Option | Meaning |
|---|---|
| `--dry-run` | List the pending migrations of each module without applying them |
| `--connection-string` | The database; the migrator's own configuration when not given |
| `--migrator` | The migrator executable; `PRISMRAG_MIGRATOR`, or the one beside the CLI, when not given |

### Schema version guard messages

Quoted from [`SchemaVersion.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Persistence/SchemaVersion.cs):

| Situation | Message |
|---|---|
| Never migrated | `The database has no schema version. Run the migrator (PrismRag.Migrator) against it, then start this host. This host needs schema 1.18.` |
| Older | `The database schema is at <found>; this host needs 1.18. Run the migrator (PrismRag.Migrator) of this release, then start this host.` |
| Newer major | `The database schema is at <found>, from a newer release; this host understands 1.x only. Upgrade the host to the release that migrated the database.` |
| Accepted (log, information) | `The database schema is at <found>; this host needs 1.18` |
| The migrator, against a newer major version (exit code 1) | `The migration failed: The database schema is at <found>, from a newer release; this migrator applies <its version> and changes nothing in a newer major version. Run the migrator of the release that migrated the database, or of a later one.` |
| The migrator, against a newer minor version | `The schema is at <found>, from a newer release of this major version, which this release runs against; it is kept.` |

## Related

- [Configuration](configuration.md) · [Troubleshooting](troubleshooting.md) · [Security hardening](security-hardening.md)
- [Architecture: domain and data](../architecture/domain-and-data.md) · [Architecture: security model](../architecture/security-model.md)
- Design document 07, [sections 10.4 and 10.5](../../../design/07-api-security-operations.md); [design document 02, domain and data design](../../../design/02-domain-and-data-design.md)
- [Phase 1, WP-1.1 and WP-1.2](../../../implementation/02-phase-1-platform-core.md); [Phase 9, WP-9.12](../../../implementation/10-phase-9-general-availability.md); [Phase 10, WP-10.3](../../../implementation/11-phase-10-enterprise-hardening.md) (the relational tier 2)
