# Upgrading and rolling back a deployment

This page is the procedure for moving a running deployment of Prism-Agents to a new minor or patch release one instance at a time, with no
request failing and no run lost, and for moving it back. It follows design 11, section 12. The tests that follow these steps are
`RollingUpgradeTests` and `MigrationTests` (WP-9.3); what each step relies on is named beside it.

## What makes a rolling upgrade possible

| Rule | What it means for you | Checked by |
|---|---|---|
| A minor release only adds to the schema | The previous release keeps working on a database the new release has migrated. A table or a column is removed or renamed one major release later | `MigrationTests.Each_migration_only_adds_to_what_the_level_before_it_reads` on the schema, and `MigrationRunner.FindDestructive` on each script's text, in every pull request |
| A release reads every format an earlier release of its major version wrote, and writes only formats the previous minor release reads | A run parked under the old build resumes under the new one, and the other way round | `RollingUpgradeTests` (a cursor of the old format is upgraded), `FormatVersionTests` |
| A run keeps the agent version it started with | A run of a version that one build does not hold waits for a build that holds it. It does not fail, and it uses up none of its attempts | `RollingUpgradeTests` |
| An instance refuses a schema it does not support at start-up | A build older than the schema's major version, or a schema not migrated yet, does not start | `SchemaGuardTests` |

## Before you start

1. Read the release notes. A major release cannot be rolled; it has its own procedure in its notes.
2. List the agent versions that still have runs to resume:

   ```text
   prism-agents runs versions --connection "<the runtime role's connection string>"
   ```

   The new build must still hold each version listed, because a run resumes only under the version it started with (design 08, section 3.9).
   A version that no instance has reported for `Prism:Agents:RunHost:VersionGrace` (15 minutes by default) is gone, and its runs end with
   `agent.version_unavailable`.
3. Take a backup, as [backup-and-restore.md](backup-and-restore.md) describes. A migration is never undone; the backup is the way back from a
   migration that fails half-way.

## Upgrade

1. **Migrate.** Run the new release's migration once, with the owner's connection. It applies the new scripts of `prism_agents` and of the run
   host under an advisory lock, so a second run at the same time waits and then applies nothing. The instances of the old release keep running.

   ```text
   prism-agents migrate --connection "<the owner's connection string>" --dry-run
   prism-agents migrate --connection "<the owner's connection string>"
   ```

   The owner's connection asks for TLS with verification of the server (`SSL Mode=VerifyFull`); for a database on the same host only, add
   `--allow-insecure-transport`. The migration runner creates the roles it needs when they are missing, among them `prism_agents_management`,
   the role of reads across tenants: the first migration after a release that adds a role needs a login with `CREATEROLE` (a superuser has it),
   or the role created beforehand. Give that role to a login of its own, and its connection string to the processes that read across tenants
   (`Prism:Agents:Stores:PostgreSql:ManagementConnectionString`): the start-up sweep of a named in-process instance, retention, the deletion of
   tenants and an operator's reads across tenants refuse without it.

2. **Roll the workers, then the starters.** For each instance in turn:
   1. Start one instance of the new build beside it, with the same configuration.
   2. Wait until `/health/ready` answers 200 on the new instance. It reports the agent versions it holds when it starts.
   3. Take the old instance out of the load balancer, so that it receives no new request.
   4. Stop the old instance with a normal stop signal. It accepts no further start, lets the step in flight commit within its grace period
      (`Prism:Agents:RunHost:PrismWorkflow:DrainGrace`, 20 seconds by default), and leaves every run resumable. Another instance takes the runs it held.

   A process with the role `All` is both a worker and a starter.
3. **While both builds run**, a run of a version that only the new build holds is given back by an old instance that claims it, and is taken by
   a new one. A run parked under the old build resumes under the new one when it is answered.
4. **Afterwards**, check `/health/ready` on every instance and list the versions again with `runs versions`. Keep a version in the build until
   no run of it is left.

## Rolling back

A rollback before the next major release is a rolling upgrade in the other direction, without a migration:

1. Do not undo the migration. The previous release runs on the migrated schema, because a minor release only adds to it.
2. Roll the previous build back in, instance by instance, as in step 2 of the upgrade: start it, wait until it is ready, take the new instance
   out of the load balancer, stop it.
3. Runs that started under an agent version that only the new build holds wait for an instance that holds it, for `VersionGrace`. Keep one
   instance of the new build until they have ended, or they end with `agent.version_unavailable` when the grace has passed.
4. The previous release reads what the new one wrote, by the format rule above. If a checkpoint of a format the running build does not know is
   ever met, the run ends with `checkpoint.unsupported` and is never resumed from it; the rest of the build carries on.

Restoring the backup is the way back only from a migration that failed or from a major release, and it loses what happened since the backup.
