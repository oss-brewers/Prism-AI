# Changes in 1.0 that need your action

Version 1.0 closes several gaps found in its security review by failing closed: a setting that used to widen by default now does nothing until
you set it. If you ran a pre-release (`1.0.0-alpha.*` or `1.0.0-rc.*`), go through this list before you upgrade. A new deployment of 1.0 needs
only the settings it uses. The release's own notes, with its packages, images and digests, are made as [the release procedure](release.md)
describes; this page is the part of them that asks something of an operator or a developer.

| # | Change | Who is affected | What to do |
|---|---|---|---|
| 1 | A tenant's limit of concurrent runs can never exceed the deployment's ceiling | Deployments whose tenants were given limits above the deployment's default | Set `Prism:Agents:Quotas:MaxConcurrentRuns` |
| 2 | Reads across tenants connect as a role of their own, `prism_agents_management` | Every PostgreSQL deployment | Run the first `migrate` with a login that has `CREATEROLE`, and give the role a login of its own |
| 3 | MCP pins cover each tool's title and annotations | Hosts that pin MCP servers' tool lists | Renew every stored pin |
| 4 | No hosted tool of a model provider is offered unless the deployment permits it | Agents that use hosted tools (web search, code execution, file search by the provider) | Set `Prism:Agents:Tools:HostedTools` |
| 5 | Every connection requires TLS unless that connection opts out | Deployments with a plain-text database, executor or MCP connection | Use TLS, or set the connection's own opt-in |

## 1. The ceiling of concurrent runs

A tenant administrator (permission `settings.write`) sets their tenant's quotas. Before 1.0 a tenant's limit replaced the deployment's
default, so an administrator could raise it without bound. Now the limit is clamped to a ceiling: `Prism:Agents:Quotas:MaxConcurrentRuns`,
or `DefaultConcurrentRuns` when that is not set (with neither set, there is no limit).

- A write above the ceiling is refused with `settings.exceeds_deployment`, which names the ceiling and its setting; nothing is written, and
  the attempt is recorded in the tenant's audit trail as `quota.change` with the outcome `denied`.
- A limit already stored above the ceiling is applied as the ceiling.
- The start-up check refuses a negative ceiling and a default above it.

**What to do:** if you gave tenants limits above your default, set `MaxConcurrentRuns` to the highest limit you intend to allow. Otherwise
those tenants are held to your default. See [tenancy](../security/tenancy.md).

## 2. The management role, and `CREATEROLE` for the first migration

Reads across tenants (an operator's list of tenants and runs, retention, tenant deletion, the quota reconciler, the start-up sweep of a named
instance) now connect as `prism_agents_management`, a role granted only what those reads need. The runtime's role can no longer read other
tenants' rows, even if it asks to.

**What to do:**

1. Run the first `prism-agents migrate` after the upgrade with a login that has `CREATEROLE` (a superuser has it), or create the role
   `prism_agents_management` beforehand. The migration runner creates the role when it is missing.
2. Give the role to a login of its own (not the runtime's login, which a host refuses if it holds the role) and set its connection string in
   `Prism:Agents:Stores:PostgreSql:ManagementConnectionString` (and `TenantManagementConnectionStrings` for tenants with a database of
   their own) on the processes that read across tenants. Without it, those reads are refused with `configuration.invalid`.

See [the database](database.md) and [upgrade](upgrade.md).

## 3. MCP pins change

A pin of an MCP server's tool list now covers each tool's title and its annotations (its title and its hints, such as whether it is
destructive), so a server that drops a "destructive" hint no longer keeps its pin. Every pin stored before this change differs from the pin
the runtime computes; the prefix stays `sha256:`.

**What to do:** after the upgrade, renew each stored pin from the server's current tool list, once you have checked that list. See
[tools](../guides/tools.md).

## 4. Hosted tools are off by default

`Prism:Agents:Tools:HostedTools` lists the kinds of hosted tool (tools a model provider runs itself) that the deployment permits. It is empty
by default, so none is offered to any model, whatever an agent or a tenant asks. A tenant can narrow the list, never widen it; a tenant
write that permits a kind the deployment does not is refused with `settings.exceeds_deployment`.

**What to do:** if your agents use hosted tools, list their kinds in `Prism:Agents:Tools:HostedTools`. See [tools](../guides/tools.md) and
[the configuration reference](configuration.md).

## 5. TLS on every connection, with opt-ins per connection

Every connection uses verified TLS unless a setting of that connection allows plain text, and the start-up log names each connection that a
setting lets go without it.

| Connection | Its opt-in |
|---|---|
| The PostgreSQL stores (the application's, tenants' and management connections) | `Prism:Agents:Stores:PostgreSql:AllowInsecureTransport` (an SSL mode of `Disable`, `Allow` or `Prefer` is otherwise refused) |
| The command-line tool's `migrate`, `audit purge`, `audit verify`, `export`, `agents list`, `runs versions` | `--allow-insecure-transport`; without it these commands now refuse a connection that does not ask for verified TLS |
| The remote sandbox's executor | `Prism:Agents:Sandbox:Remote:AllowPlainHttp`, for an `http` executor address |
| An MCP server over Streamable HTTP | `AllowPlainHttp` on its registration |
| Every other outbound call | `Prism:Agents:Http:Outbound:RequireTls` set to `false`, for all of them at once; logged at start-up |

A connection's opt-in reaches only that connection's own host, never a redirect from https or another host.

**What to do:** use TLS (`SSL Mode=VerifyFull` for PostgreSQL). Where that is not possible, for a database on the same host for example,
set the connection's own opt-in and expect its warning in the start-up log. See [the database](database.md) and
[secrets and content protection](../security/secrets-and-content-protection.md).
