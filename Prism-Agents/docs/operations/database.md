# The database

A durable deployment of Prism-Agents keeps all its state in one PostgreSQL database: the schema `prism_agents` (runs, journals, sessions,
files, tenants, settings, quotas, the audit trail), and, with the Prism AI Workflow run host, that product's schema `prism_workflow`
(instances, checkpoints, the approval queue). This page covers the supported versions, the roles and logins, migrations, TLS, tenants with
a database of their own, and partitions. The procedures for an upgrade and a restore are [upgrade](upgrade.md) and
[backup and restore](backup-and-restore.md).

## Versions

PostgreSQL 15, 16, 17 and 18. A host checks the server's version when it starts and refuses one outside
`Prism:Agents:Stores:PostgreSql:MinServerVersion` and `MaxServerVersion` (15 and 18).

## Registering the stores

`AddPostgreSqlStores(configuration)` reads `Prism:Agents:Stores:PostgreSql`:

```json
{
  "Prism": {
    "Agents": {
      "Stores": {
        "PostgreSql": {
          "ConnectionString": "Host=db.internal;Database=agents;Username=agents_runtime;Password=<from your vault>;SSL Mode=VerifyFull",
          "ManagementConnectionString": "Host=db.internal;Database=agents;Username=agents_management;Password=<from your vault>;SSL Mode=VerifyFull"
        }
      }
    }
  }
}
```

Every key is in [the configuration reference](configuration.md#prismagentsstorespostgresql). Keep passwords in your secret store and
supply them through configuration (environment variables or a configuration provider over the vault), not in a committed file.

## Roles and logins

The migration creates three roles. None of them can log in: you create logins and grant each the one role it needs.

| Role | For | May |
|---|---|---|
| `prism_agents_owner` | `prism-agents migrate` and `prism-agents audit purge` | Owns every object of the schema; the only role that may change the schema or delete audit records |
| `prism_agents_app` | Every instance of the runtime | Read and write tenant-owned rows, always within one tenant: every tenant-owned table has forced row-level security, so a query that does not set its tenant sees nothing |
| `prism_agents_management` | Reads across tenants: the operator's list of tenants and runs, retention, tenant deletions, the reconciliation of quotas, the start-up sweep of a named instance | Enter a session and read `runs`, `tenants`, `quota_usage` and `schema_info` across tenants; nothing else |

```sql
CREATE ROLE agents_runtime LOGIN PASSWORD '<secret>' IN ROLE prism_agents_app;
CREATE ROLE agents_management LOGIN PASSWORD '<secret>' IN ROLE prism_agents_management;
CREATE ROLE agents_migrator LOGIN PASSWORD '<secret>' IN ROLE prism_agents_owner;
```

With the Prism AI Workflow run host, the runtime's login is also a member of that product's application role for `prism_workflow`
(`prism_workflow_app`).

The rules, which every host checks when it starts and refuses to break:

- The runtime's login is not a superuser, has no `BYPASSRLS`, is not a member of `prism_agents_owner`, and is not a member of
  `prism_agents_management`. A runtime that sets the cross-tenant scope itself is ignored by the database: only the management role's
  sessions are honoured.
- The management login is a member of `prism_agents_management` and of neither `prism_agents_app` nor `prism_agents_owner`, and has no
  `BYPASSRLS`.
- The owner's login is used only by the migration job and the purge, never by a running instance.

Give the management connection string only to the processes that read across tenants ([deployment](deployment.md#what-each-process-needs)).
Without it, every read across tenants is refused with `configuration.invalid`. For tenants with a database of their own (below), give
`TenantManagementConnectionStrings`, or the tenant's application connection string is used with the management login's user name and
password.

## Migrations

`prism-agents migrate` creates and upgrades the schema with the owner's connection: a superuser, or a login that is a member of
`prism_agents_owner`.

```text
prism-agents migrate --connection "<owner connection string>" --dry-run
prism-agents migrate --connection "<owner connection string>"
```

- It creates the three roles when they are missing, then applies each pending script in order, each in its own transaction, all under an
  advisory lock, so two runs at once apply each script once. It is safe to run again.
- A script whose checksum differs from the one recorded stops the run: the database and the build disagree.
- A minor release only adds to the schema, so the previous release keeps working on a migrated database during a rolling upgrade
  ([upgrade](upgrade.md)).
- `--to <n>` stops after script number *n*; `--dry-run` lists what it would apply.

**The first `migrate` after upgrading to 1.0** creates the new role `prism_agents_management`, which needs a login with `CREATEROLE` (a
superuser has it). If your migration login cannot create roles, have a database administrator run `CREATE ROLE prism_agents_management
NOLOGIN NOBYPASSRLS NOCREATEDB NOCREATEROLE;` beforehand, then run `migrate` as usual. The other changes of 1.0 that need your action are on [their own page](release-notes-actions.md).

**Prism AI Workflow's schema.** `prism-agents migrate` also migrates the schemas the host's composition adds. With the Prism AI Workflow run
host, the composition gives it that product's migrator, with
`host.MigrateSchemaWith(async (owner, ct) => (await new WorkflowMigrator(owner).MigrateAsync(ct)).Applied)` on the run host's builder
(`WorkflowMigrator` is in `PrismAI.Workflow.Stores.PostgreSql`), and the command runs it after `prism_agents` when given the host's
assembly:

```text
prism-agents migrate --connection "<owner connection string>" --host ./MyHost.dll
```

[The DurableApprovals sample](../../samples/DurableApprovals) migrates both schemas this way.

Instances check the schema's version when they start, and refuse a schema that is not migrated yet, or of another major version.

## TLS

Every connection to PostgreSQL must ask for TLS with verification of the server: `SSL Mode=VerifyFull` (or `VerifyCA`). A host refuses to
start with a connection string that does not, and names the setting.

| Connection | How to allow plain text, for a database on the same host only |
|---|---|
| The runtime's, the management and every tenant's connection | `Prism:Agents:Stores:PostgreSql:AllowInsecureTransport` set to `true` |
| The command-line tool's `migrate`, `audit verify`, `audit export`, `audit purge`, `retention purge`, `agents list`, `runs versions` | `--allow-insecure-transport` |

A host that allows plain text names each such connection, without its credentials, in a warning of its start-up log, as it does for every
plain-text connection of the deployment (the sandbox executor, an MCP server, the outbound guard; see
[the security model](../security/README.md#outbound-connections-and-tls)).

## Tenants with a database of their own

A tenant can be placed in a database of its own, with the same schema and policies: give its application connection string in
`TenantConnectionStrings:<tenant>`, and migrate that database too. `RequireTenantDatabase` refuses a tenant that has none, rather than
place it in the shared database. A host with other placement rules registers its own `ITenantConnectionResolver`.

## Partitions

Audit records are stored in monthly partitions. `prism-agents migrate` keeps 24 months of partitions ahead, so run it at least once a year
even without a release (every release's migration does it anyway). Old months are removed by `prism-agents audit purge`
([the audit trail](../security/audit-trail.md#purging-old-records)).

## Command timeout and health

`CommandTimeout` (15 seconds) bounds every command. The health check `prism-agents-stores` runs a bounded query of the schema's version and
reports unhealthy when the database does not answer within two seconds or the schema's version is not one this build supports
([health](health.md)). The metrics `prism.agents.store.duration` and `prism.agents.store.round_trips` show the time spent in the database by
store operation ([telemetry](telemetry.md)).
