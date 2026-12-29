# Database and migrations

**Level:** Beginner → Advanced · **Status:** Available — PostgreSQL, the migrator with its built-in templates and skills, the first API key (`--bootstrap`), the schema version guard, row-level security by tenant, `prism-rag admin migrate` and `admin bootstrap`, the one baseline migration of each module (C7.1), the application role `prism_rag_app`, and the search store's migration to Qdrant. Open: the tables are in the connection's schema (`public`), not yet in the schema `prism_rag` the low-level design names

## In short

PostgreSQL is the only database Prism-RAG needs, and the only external dependency it cannot run without. The schema is
never changed by the API host or the worker: a separate program, the migrator, applies it, records a schema version,
upserts the built-in templates and skills, and exits. Every host checks that version when it starts and refuses to run
against a database it does not understand, with a message that says what to do. The migrator also makes a tenant's first
API key, from which every other key is made over the API. Back up the database and the key-encryption key apart;
without the key, stored secrets cannot be read.

## Fundamentals

### Why one database

PostgreSQL is the relational store, and by default also the search store (`pgvector` plus full-text search,
`search.postgres`), the job queue, the event bus and the leases (`queue.postgres`). Other stores are optional plugins for
larger deployments. Prism Gateway keeps its catalogue and its usage ledger in the same database, in a schema of its own,
unless it is given another. The images and the development profile use `pgvector/pgvector:pg17`.

### What lives in it

| Owner | Holds |
|---|---|
| Infrastructure | `schema_info`, the outbox and inbox, idempotency records, plus the history table of each module |
| Access | Tenants, API keys (the hashes of their secrets), grants, and the hosts' own key ring (`host_data_protection_keys`) |
| Platform | Settings, a tenant's settings and limits, operations, webhook subscriptions and deliveries, the quota measure |
| Knowledge | Datasets, the file store, documents and their generations, chunks' overrides, metadata, uploads, quarantined uploads |
| Templates | Templates of every kind and their versions, a dataset's template pins, skills and their files |
| Ingestion | Ingestion runs, their stages and messages, the embedding, enrichment and extraction caches |
| Compilation | Artifacts and their edges, the compile backlog and runs |
| Retrieval | Evaluation sets and runs, saved queries |
| Memory | Memories, their messages and extracted items |
| Connectors | Data sources, their links to datasets, sync runs |
| `queue.postgres` plugin | The queue, bus and lease tables, with a history table of their own |
| `secrets.dataprotection` plugin | `secrets`, `data_protection_keys` |
| `search.postgres` plugin | The search collections, one for each embedding width |

Each module has its own EF Core context and its own migration history, which starts with one migration, `Baseline`
(C7.1): the platform's migrations were replaced by it, with check constraints on every enumeration and row-level security
forced on every tenant-owned table. Plugins ship their tables as SQL scripts that the migrator applies with a history
table of their own. Users, workspaces, invitations, assistants, conversations, agents, workflow runs and the platform's
model tables are gone: no table of them exists. The low-level design (L02) puts the tables in the schema `prism_rag`;
this build keeps them in the connection's schema (`public` by default), since moving them needs a search path on every
connection, the plugins' scripts and the gateway's store, and that move is still open.

A database made before the baseline, by a build of the platform, is not upgraded in place: the migrator refuses it with
`The database was made before the migration baseline of Prism-RAG 1.0: its history holds migrations this release no
longer has.` and asks for it to be recreated, its data brought across with the import tool.

### Database roles

The baseline creates a role **`prism_rag_app`** (`NOLOGIN`) with the right to read and write the rows of every table the
migrator creates, and nothing more: it cannot create or alter tables, write `schema_info` or turn off row-level
security. Prism Gateway's migrations, which the migrator applies with Prism-RAG's, create the gateway's own role
**`prism_gateway_app`** in the same way, for its tables in the schema `prism_gateway`.

- **The migrator** runs with the login of its connection string, which must be able to create tables (the owner:
  `Prism:Rag:Database:OwnerUser`, `prism_rag_owner` in the Compose files).
- **The API host and the worker** take the role `prism_rag_app` (`SET ROLE`) on every connection they open, so that
  the row-level security policies apply to them. Their login (`Prism:Rag:Database:User`, the owner when not set) must
  therefore be a member of `prism_rag_app`; the Compose files connect as the owner, `prism_rag_owner`.
- **Prism Gateway's stores**, in the same hosts and on the same database, start their sessions in the role
  `prism_gateway_app` (through the connection's startup options), so that the gateway's own row-level security holds.
  The migrator grants that role to the login it runs as; a separate host login (`Prism:Rag:Database:User`) needs to be
  a member of it too. Prism Gateway refuses a role that can bypass row-level security.

### Row-level security

Every tenant-owned table has a `tenant_id` column and a row-level security policy, forced for the application's role,
and a test fails the build if one does not. On each connection it opens, the host sets the tenant of the current
request (`prism.tenant_id`). A session that has not set a tenant sees no rows; one that has sees only that tenant's
rows and cannot write another's. Application code applies the same rule a second time with an EF Core query filter, so
either layer alone keeps tenants apart. See [Architecture: security model](../architecture/security-model.md).

### Schema versions

The relational schema has a version `major.minor`, recorded in `schema_info` under the component `relational`. This
build expects **1.0**: the baseline started the count again (C7.1). The versions 2.0 to 3.1 of the platform's builds
belong to databases made before the baseline, which the migrator refuses (above).

- A **minor** step only adds (expand). A host runs against a database at its own version or any newer minor version of
  the same major version, which is what allows a rolling upgrade.
- A **major** step also removes or changes what an older release uses (contract). A host refuses a newer major version,
  and a host of the previous major version refuses the database.

## Tasks

### Migrate a database

**With the migrator directly.** The database is the connection string `ConnectionStrings:prismrag`, or the parts under
`Prism:Rag:Database`:

```powershell
$env:ConnectionStrings__prismrag = 'Host=db;Database=prismrag;Username=prism_rag_owner;Password=<from your secret store>'
dotnet run --project src/Hosts/PrismRag.Migrator
```

or `PrismRag.Migrator --ConnectionStrings:prismrag "<connection string>"` for a published build. It applies the
migrations of each module in order, then the plugin scripts, records the schema version, upserts the built-in templates
and skills (a template version is inserted when its identity is new; nothing is deleted), prints one line per module and
exits. `PrismRag.Migrator --dry-run` lists the pending migrations of every module and changes nothing.

**With the CLI** on a machine that has the migrator:

```powershell
prism-rag admin migrate --dry-run
prism-rag admin migrate --connection-string "Host=…"
```

The CLI runs the migrator named by `--migrator`, else by `PRISM_RAG_MIGRATOR`, else the one published beside the CLI,
and returns its exit code.

**In the Compose profiles** the `migrator` service runs first, and the hosts wait for it to succeed
(`service_completed_successfully`); on Kubernetes the migrator is a job, and each host pod waits for the schema in an init
container ([Kubernetes](../deploy/kubernetes.md)).

### Make the first API key

Prism-RAG has no accounts and no bootstrap page. A tenant's first API key is made against the database by the migrator,
after it migrates, and printed once:

```powershell
PrismRag.Migrator --bootstrap acme --key-name bootstrap
# or, on a machine with the CLI and the migrator:
prism-rag admin bootstrap --tenant acme --name bootstrap --connection-string "Host=…"
# or, in a Compose deployment:
docker compose -f deploy/compose/minimal/compose.yaml run --rm migrator --bootstrap acme
```

The key carries every scope: it administers the tenant (`rag.admin.manage`) and works in it, making datasets and asking
for answers. Keep it in a secret store, make the keys your applications use with
it (`POST /rag/v1/api-keys`, or `prism-rag key create`), and revoke it when it is no longer needed. Callers who hold a token
of the deployment's identity provider need no key at all. See [Access and API keys](../guide/access-and-api-keys.md).

### Move one module to a chosen migration (development only)

```powershell
PrismRag.Migrator --target knowledge:0
```

moves one module up or down to the named migration (`0` undoes them all). It cannot be combined with `--dry-run` and
does not work on plugin schemas. **No schema version is recorded afterwards**, so the hosts refuse to start until the
migrator runs again without `--target`. A wrong module name is answered with the list of modules.

### Upgrade to a new release

1. Run the migrator of the new release. Releases are expand-only within a major version.
2. Roll the workers, then the API hosts. Old and new versions run side by side meanwhile; the old ones accept the newer
   minor version.
3. A later release removes superseded columns (contract), raising the major version.

The migrator of an older release run against a database a newer release migrated changes nothing it should not: it
refuses a newer major version, and keeps a newer minor version of its own major version rather than record its own. The
procedure and the compatibility policy are in [Upgrade](../deploy/upgrade.md).

### Move the search store to Qdrant

The records are copied with their vectors, so no model is called, and the hosts keep serving from PostgreSQL until you
switch.

1. Enable the plugin on every host and point it at Qdrant's gRPC port:

   ```json
   "Prism": { "Rag": { "Plugins": {
     "Load": { "Enabled": [ "…", "search.postgres", "search.qdrant" ] },
     "Catalogue": { "search.qdrant": { "Endpoint": "http://qdrant:6334" } } } } }
   ```

   Put an API key in `Catalogue:search.qdrant:ApiKey` through the secret store or the environment, never in a file.
2. Copy: `prism-rag admin search migrate --target qdrant --wait`. It copies dataset by dataset; if it stops, run it again
   and it carries on with the next dataset.
3. Compare: `prism-rag admin search verify --target qdrant --wait`. Each dataset's count of records must be the same in
   both stores, and samples read back from Qdrant must have the same text, generation and vector. The command exits with
   1 and lists the datasets that differ.
4. Switch: set `Prism:Rag:Plugins:SearchIndex:Provider` to `qdrant` and restart the hosts. Keep `search.postgres`
   enabled, with its connection string under `Catalogue:search.postgres`, until you no longer need to copy back.

A collection written before the record schema of the context layer (entity, community and claim records, string
principals) reaches it with `prism-rag admin search migrate --schema` (C7.2).

### Back up and restore

The runbook, with the overlay and script of the Compose profiles, is [Backup and restore](backup-and-restore.md). The
key rings (the secret store's and the hosts' own, which protects passage handles) are tables of the database, encrypted
with the key-encryption key; a database backup therefore contains the key rings *but not* what decrypts them.

## Reference

### Migrator

| Item | Value |
|---|---|
| Usage | `PrismRag.Migrator [--dry-run] [--target <module>:<migration>] [--wait <seconds>] [--bootstrap <tenant> [--key-name <name>]] [configuration...]` |
| Connection string | `ConnectionStrings:prismrag`, or the parts under `Prism:Rag:Database` |
| `--wait <seconds>` | Changes nothing; waits until the database is at a schema this release runs against (a Kubernetes init container) |
| Exit code 0 | Everything was applied, or the dry run listed it |
| Exit code 1 | A migration or a seed failed; the log says which (`The migration failed: …` on standard error) |
| Exit code 2 | The command line was wrong, or help was asked for |
| Exit code 3 | No database is configured |
| Concurrency | Under a PostgreSQL advisory lock, each script in a transaction |
| Bootstrap line | `Bootstrap key: prk_…`, the key, printed once |

### `prism-rag admin migrate` and `admin bootstrap`

| Option | Meaning |
|---|---|
| `--dry-run` (`migrate`) | List the pending migrations of each module without applying them |
| `--tenant`, `--name` (`bootstrap`) | The tenant whose first key is made, and the key's name (`bootstrap`) |
| `--connection-string` | The database; the migrator's own configuration when not given |
| `--migrator` | The migrator executable; `PRISM_RAG_MIGRATOR`, or the one beside the CLI, when not given |

### Schema version guard messages

Quoted from [`SchemaVersion.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Persistence/SchemaVersion.cs) and, for the last, the migrator's [`MigrationRunner.cs`](../../src/Hosts/PrismRag.Migrator/MigrationRunner.cs):

| Situation | Message |
|---|---|
| Never migrated | `The database has no schema version. Run the migrator (PrismRag.Migrator) against it, then start this host. This host needs schema 1.0.` |
| Older | `The database schema is at <found>; this host needs 1.0. Run the migrator (PrismRag.Migrator) of this release, then start this host.` |
| Newer major | `The database schema is at <found>, from a newer release; this host understands 1.x only. Upgrade the host to the release that migrated the database.` |
| Made before the baseline (migrator) | `The database was made before the migration baseline of Prism-RAG 1.0: its history holds migrations this release no longer has. A database of that form is not upgraded in place. Recreate it (drop and create it, then run the migrator), and bring its data across with the import tool.` |
| Accepted (log, information) | `The database schema is at <found>; this host needs 1.0` |

## Related

- [Configuration](configuration.md) · [Troubleshooting](troubleshooting.md) · [Security hardening](security-hardening.md)
- [Architecture: domain and data](../architecture/domain-and-data.md) · [Architecture: security model](../architecture/security-model.md)
- Low-level design [L02, database](../../../design/low-level-design/L02-database.md) and [L11, section 6 (migrations)](../../../design/low-level-design/L11-hosting-and-operations.md)
