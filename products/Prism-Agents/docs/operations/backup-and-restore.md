# Backup and restore

All durable state of a deployment is in one PostgreSQL database: the schema `prism_agents`, the run host's schema `prism_workflow`, and, with
the default file store, the files (design 11, section 13; NFR-REL-4, STO-8). A backup of that database taken at one instant is a complete
backup. This page is the procedure; `RestoreTests` (WP-9.3) follows it on a database under load, with `pg_dump` and `pg_restore` in the
PostgreSQL container.

## What a backup holds and what it does not

| Holds | Does not hold |
|---|---|
| Both schemas, at one instant: runs, journals, sessions, the audit chain, instances, checkpoints, approvals and requests | The roles and their logins, which belong to the server: back them up with `pg_dumpall --roles-only` |
| The files of the default file store | The keys of the key provider and the secrets of the secret provider: back them up by their own means. Encrypted content cannot be read without its key |
| | What external systems did after the instant: a tool call that ran after the backup ran in the outside world, whatever the restored journal says |

## Taking a backup

`pg_dump` reads the whole database in one snapshot, so the two schemas agree with each other in the backup even while runs are being
advanced. The hosts can keep running.

```text
pg_dump --username <owner or superuser> --format custom --file prism-agents.dump <database>
pg_dumpall --username <superuser> --roles-only --file prism-agents-roles.sql
```

A point-in-time recovery of the server (a base backup and its write-ahead log) is just as complete, and is the better choice for a recovery
point of minutes. Whatever the tool, take the database as a whole.

## Restoring

1. **Stop every instance of the host.** Two deployments must never advance the same runs.
2. **On a new server only**, create the roles first:

   ```text
   psql --username <superuser> --file prism-agents-roles.sql
   ```

3. **Restore into a new, empty database:**

   ```text
   createdb --username <superuser> <new database>
   pg_restore --username <superuser> --dbname <new database> --exit-on-error prism-agents.dump
   ```

4. **Run the migration.** It finds the schema at the version of the backup, applies the scripts of a newer release if the build is newer, and
   restores the database-level grant that the owner role needs, which a dump of one database does not carry:

   ```text
   prism-agents migrate --connection "<the owner's connection string to the new database>"
   ```

   As for an upgrade, the owner's connection asks for TLS with verification of the server (`SSL Mode=VerifyFull`); for a database on the same
   host only, add `--allow-insecure-transport` to this command and the next.

5. **Verify the audit chain** of each tenant, up to the backup's instant:

   ```text
   prism-agents audit verify --connection "<the runtime role's connection string>" --tenant <tenant>
   ```

6. **Point the hosts at the new database and start them.** They check the schema's version when they start.

## What to expect after a restore

- A run that was parked at the backup's instant is still parked, with its checkpoint, its request and its journal from that instant, and it
  resumes when it is answered (design 11, section 13). A decision or an answer given after the backup is not in it: the approver or the user
  is asked again.
- A run that was between two steps resumes at the step the journal says. A tool call whose result the journal holds is not run again; a call
  that was running at the instant runs again with the same call id, as after a crash (STA-2).
- The audit chain goes on from the restored head. Records written after the backup are not in the restored chain; an audit export taken in
  the meantime still verifies by itself.
- The restored database is the system of record from now on. Runs that went on in the lost deployment after the backup are not in it.
