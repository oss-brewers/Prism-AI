# Backup and restore

**Level:** Intermediate → Advanced · **Status:** Available — the backup overlay and script of the Compose profiles, and the restore drill that exercises them; on Kubernetes the same steps are taken with the operators' own tools

## In short

Three things hold a deployment's state, and a fourth makes part of it readable:

| What | Holds | Backed up by | Restored |
|---|---|---|---|
| PostgreSQL | Everything authoritative: tenants and API keys, datasets, documents, templates and skills, compiled knowledge, memories, data sources, settings, the key rings of the secret store and of the hosts, Prism Gateway's catalogue and ledger, and by default the search index | A base backup and continuous archiving of the write-ahead log, for point-in-time recovery | To any moment the archive covers |
| The blob store | Uploaded originals, parsed forms, stage results, skill files | A snapshot of the `blobs` volume; versioning or replication at the object store | To a snapshot taken at or after the moment the database is restored to |
| The search store | The index (when it is not PostgreSQL) | Nothing needed | Rebuilt from the other two with `prism-rag admin search rebuild` |
| The key-encryption key | What decrypts the key rings, and so every stored secret and the key of the passage handles | A separate, secure copy | Put back where the deployment reads it |

The recovery objectives are a recovery point of at most 15 minutes and a recovery time of at most 2 hours (L11, section 8). The archive closes a segment of the log at least every 5 minutes, so a restore loses at most the last 5 minutes before a failure, provided the archive is copied off the machine as often.

## Fundamentals

### Point-in-time recovery

A *base backup* is a copy of the database's files taken while it runs. The *write-ahead log* records every change after it. Replaying the log on a base backup brings the database to any later moment the log reaches: this is point-in-time recovery, and it is how a deletion at 14:05 is undone by restoring to 14:04. The backup overlay switches on archiving: PostgreSQL copies each finished segment of its log into the volume `pgarchive`.

### Why blobs are restored to a later snapshot

The blob store only grows while documents are added, and a document's blobs are removed after the document is. A database restored to a moment refers to the blobs that existed then, so the blob snapshot to restore is the first one taken **at or after** that moment: it holds every blob the database names, and a few it does not, which are harmless. An object store with versioning restores to the same moment, or later.

### Why the index is rebuilt

The search index can be rebuilt from the database and the blobs: each document's pipeline runs again from its stored stage results, with the vectors the embedding cache keeps, so no model is called and the index comes back exactly as it was. With the default search store, PostgreSQL itself, the index is restored with the database; rebuild it anyway to check it, and always after restoring a deployment whose search store is elsewhere (Qdrant). Before it indexes a dataset again, the rebuild removes the records of documents the restored database no longer has, and those of generations other than each document's active one, so search shows nothing of a document or generation the restored database does not have.

### The key rings and the key-encryption key

Two Data Protection key rings are tables of the database, both encrypted with the key-encryption key (the file `key_encryption_key` of the Compose profiles and of the Kubernetes secret `prismrag-secrets`, `Prism:Rag:Security:KeyEncryptionKeyFile`):

| Key ring | Table | Protects | Without the key-encryption key |
|---|---|---|---|
| The secret store's (`secrets.dataprotection`) | `data_protection_keys` | Connector credentials, the credentials of model connections, webhook secrets | The stored secrets cannot be read and must be entered again |
| The hosts' own | `host_data_protection_keys` | The passage handles (`ref`) that retrieval gives and citation attribution takes back | Handles issued before cannot be read; callers retrieve again (a handle lives an hour anyway) |

A database backup therefore holds the key rings but not what decrypts them. Keep the key-encryption key in a separate, secure place (a password manager, a vault, a safe): with the database backup alone, the secrets cannot be read; with both in the same place, whoever has the backup has the secrets and can forge passage handles.

Data Protection rotates the keys of each ring by itself (a new key before the current one expires, 90 days by default; `prism-rag admin secrets rotate` rotates the secret store's at once). Back up the key-encryption key when it is made and keep each copy for as long as a backup encrypted with it is kept: a restored ring needs the key it was encrypted with. To replace the key-encryption key, start the hosts with the new one and enter the stored secrets again (the rings encrypted with the old key cannot be read under the new one; the hosts' ring makes a new key, and handles issued before stop resolving), or keep the old key until a new deployment is restored from a backup taken under the new one.

## Tasks

The commands below run from the profile's folder (`deploy/compose/minimal` or `deploy/compose/standard`) with the overlay laid over the profile. Set the files once:

```bash
export COMPOSE_FILE=compose.yaml:../../backup/compose.backup.yaml   # on Windows: compose.yaml;../../backup/compose.backup.yaml
```

### Switch archiving on (once)

```bash
docker compose up -d --wait
docker compose exec -u postgres postgres sh /opt/prismrag/backup/prismrag-backup.sh enable-archiving
docker compose restart postgres
docker compose up -d --wait
```

The settings are written into the database's own configuration, so they survive restarts and restores; the profile's other settings of the server stay as they are.

### Take backups

```bash
# A base backup: daily, or after a large import. Prints its name, such as 20270115T020000Z.
docker compose exec -u postgres postgres sh /opt/prismrag/backup/prismrag-backup.sh base
# A blob snapshot: at least as often as base backups, and after each.
docker compose --profile backup run --rm backup blobs
# The key ring and the key-encryption key: after installing and after every key rotation.
docker compose --profile backup run --rm backup keys
# What there is.
docker compose --profile backup run --rm backup list
```

Copy the volumes `backups` and `pgarchive` off the machine on a schedule (every 5 minutes for the archive, to keep the recovery point), and move the folder the `keys` command printed to a separate, secure place, then delete it from the volume. Remove backups older than you keep with `prismrag-backup.sh prune <days>` in the postgres service; it keeps the archive the oldest remaining base backup needs.

### Restore to a point in time

1. Choose the moment, in UTC, and stop everything that writes:

   ```bash
   docker compose stop prismrag   # the Standard profile: api worker
   docker compose stop postgres
   ```

2. Restore the newest base backup taken **before** the moment, and the first blob snapshot taken **at or after** it:

   ```bash
   docker compose --profile backup run --rm backup restore-database 20270115T020000Z "2027-01-15 14:04:00+00" --yes
   docker compose --profile backup run --rm backup restore-blobs 20270115T143000Z --yes
   ```

   Without a moment, the database recovers to the end of the archive.
3. If the key-encryption key was lost too, put its copy back where the deployment reads it (`deploy/compose/secrets/key_encryption_key`).
4. Start the deployment. PostgreSQL replays the archive to the moment and opens; the migrator and the hosts start after it:

   ```bash
   docker compose up -d --wait
   ```

5. Rebuild the index and wait for it:

   ```bash
   prism-rag admin search rebuild --wait
   ```

6. Check: list the datasets with a key of the tenant (`GET /rag/v1/datasets`), and run a retrieval on a dataset you know (`POST /rag/v1/retrieval`).

### Run the restore drill

`RestoreDrillTests` (the release tier, `./build.ps1 test-release`) does all of the above on the Minimal profile and checks that retrieval answers exactly as before, with the same evaluation metrics. Run it before each release and after any change to the deployment's storage. An operator's own drill follows the restore steps on a copy of the deployment and compares a retrieval test before and after.

### On Kubernetes and managed services

The same pieces apply with the platform's tools: a managed PostgreSQL's point-in-time recovery (or an operator such as CloudNativePG's backups to object storage), the object store's versioning for the blobs, the key-encryption key in the cluster's secret store with a copy outside the cluster, and `prism-rag admin search rebuild` after a restore.

## Reference

### `prismrag-backup.sh`

| Command | Runs in | Does |
|---|---|---|
| `enable-archiving` | postgres service, as `postgres` | Switches archiving on (`wal_level=replica`, `archive_mode=on`, `archive_timeout=300`); restart the service after |
| `base` | postgres service | Takes a compressed base backup into `backups/base/<name>`, with the log it needs |
| `switch-wal` | postgres service | Closes the current segment of the log and waits until it is archived |
| `now` | postgres service | Prints the database's clock, a moment to restore to |
| `prune <days>` | postgres service | Removes base backups and blob snapshots older than `<days>` days, and the archive no remaining base backup needs |
| `blobs` | backup service | Snapshots the `blobs` volume into `backups/blobs/<name>.tar.gz` |
| `keys` | backup service | Copies the key-encryption key and the key rings (`data_protection_keys`, `host_data_protection_keys`) into `backups/keys/<name>`, readable by its owner only |
| `list` | backup service | Lists the base backups, blob snapshots, key copies and the span of the archive |
| `restore-database <base> [<moment>] --yes` | backup service, postgres stopped | Replaces the database with the base backup, set to recover to the moment or to the end of the archive |
| `restore-blobs <snapshot> --yes` | backup service, application stopped | Replaces the blobs with the snapshot |

Exit codes: 0 done, 1 failed (the message says why), 2 a wrong command line.

### The overlay `deploy/backup/compose.backup.yaml`

| Adds | For |
|---|---|
| Volumes `pgarchive` and `backups` on the postgres service, and the scripts at `/opt/prismrag/backup` | Archiving and base backups |
| `backup-init` | Gives the two volumes to the database's user, once |
| `backup` (profile `backup`) | Blob snapshots, key copies and restores; root with only the capabilities to give files back to their owners |

`PRISM_RAG_BACKUP_SCRIPTS` names the scripts' folder when the profile is not run from the source tree (default `../../backup`).

## Related

- [Database and migrations](database-and-migrations.md) · [Security hardening](security-hardening.md) · [Troubleshooting](troubleshooting.md)
- [Upgrade](../deploy/upgrade.md) · [Minimal profile](../deploy/minimal.md) · [Standard profile](../deploy/standard.md)
- Low-level design [L11, section 8 (upgrade, backup, capacity)](../../../design/low-level-design/L11-hosting-and-operations.md)
