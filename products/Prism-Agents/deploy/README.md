# Deploying Prism-Agents with Docker Compose

This folder runs Prism-Agents on one machine:

- **PostgreSQL 17.** Its data is in a named volume, and every client reaches it over verified TLS.
- **A one-shot migration** that applies the schemas `prism_agents` and Prism AI Workflow's `prism_workflow` before the host starts.
- **The reference host** ([hosts/Prism.Agents.Host](../hosts/Prism.Agents.Host/README.md)). It serves the runtime's HTTP routes (`/agents-api`), the operator console (`/console`) and the health routes (`/health/live`, `/health/ready`). Prism Gateway runs inside it as the model access layer, and Prism AI Workflow runs inside it as the durable run host, on PostgreSQL.
- **The sandbox executor,** optionally, for code execution.
- **An OpenTelemetry collector,** optionally.

The host runs from one image, `ghcr.io/oss-brewers/prism-agents-host`. It holds the reference host, the `prism-agents` tool and the console.

| File | What it is |
|---|---|
| `compose.yaml` | The services, volume and networks |
| `auth-local.yaml`, `auth-oidc.yaml` | Who signs bearer tokens: a key of this machine's own, or an identity provider. `deploy.ps1` picks one |
| `.env.example` | Every setting, explained. `init` copies it to `.env` with generated passwords |
| `secrets.env.example` | Model provider keys, as `Prism__Gateway__Secrets__<name>`. `init` copies it to `secrets.env` |
| `config/appsettings.Production.json` | Model connections, the example agent, limits and policy, with no secrets |
| `postgres/` | PostgreSQL's TLS start script, its client rules and the script that makes the roles |
| `otel/collector.yaml` | The collector of the `telemetry` profile |
| `deploy.ps1` | Deploys and operates the stack (PowerShell 7, on Windows, Linux or macOS) |
| `publish-image.ps1` | Builds the host's image (and the executor's), and pushes them only with `-Push` |
| `smoke-test.ps1` | Drives a running stack with the offline model through the example agent's approval, and checks the console |

`.env`, `secrets.env` and `certs/` hold secrets. `.gitignore` keeps them out of version control, and none of them goes into the image.

## Quick start

You need Docker with Compose v2.24 or later, and PowerShell 7. Until the image is published, build it on this machine first. The build needs Prism Gateway's and Prism AI Workflow's packages in the local feed:

```powershell
cd Prism-Agents
./build.ps1 gateway-feed; ./build.ps1 workflow-feed
./deploy/publish-image.ps1               # builds ghcr.io/oss-brewers/prism-agents-host:<version> and :latest here; pushes nothing
```

Then:

```powershell
cd deploy
./deploy.ps1 init        # .env with random passwords, a signing key and the executor's token, secrets.env, and the PostgreSQL certificates
# add a model key to secrets.env, for example: Prism__Gateway__Secrets__anthropic=sk-ant-...
./deploy.ps1 up          # starts PostgreSQL, migrates, starts the host and waits until it is ready
$token = ./deploy.ps1 token -Operator
curl -H "Authorization: Bearer $token" -H "Content-Type: application/json" `
     -d '{"input":"Please refund order 1234; it arrived broken."}' http://127.0.0.1:8090/agents-api/agents/support/runs
```

The example agent `support` calls `refund_order`, and the call waits for an operator's approval. Open the console at <http://127.0.0.1:8090/console/>, paste the token from `./deploy.ps1 token -Operator`, and approve the call under **Approvals**. The run then finishes, and `GET /agents-api/runs/<run>/result` returns its answer.

`init` never overwrites anything. Run it again after deleting a file to make that file again.

### Without a model key

For a smoke test with no key and no network, set `PRISM_ENVIRONMENT=Development` and `PRISM_OFFLINE_MODEL=true` in `.env`, then run `./deploy.ps1 up`. Every model call is then answered by rules (`hosts/Prism.Agents.Host/OfflineModel.cs`): a request for a refund calls `refund_order`, a question about an order calls `order_status`, and each answer begins with `[offline model, development only]`. The host refuses to start with it in any other environment. Do not use it for anything else.

`./smoke-test.ps1` then checks such a stack end to end: a run of `support` waits for approval, an operator approves it over the API, the run completes, another tenant's token finds nothing, and the console and the health routes answer. It starts one run and changes nothing else. The pipeline's `deployment` job does the same in a copy of this folder.

## Operating it

| Command | What it does |
|---|---|
| `./deploy.ps1 up` | Starts or updates the stack, migrating first, and waits for `/health/ready` |
| `./deploy.ps1 status` | The services and the host's readiness |
| `./deploy.ps1 logs [-Service agents] [-Follow]` | Logs |
| `./deploy.ps1 migrate [-DryRun]` | Applies pending migrations of both schemas, or lists those of `prism_agents` |
| `./deploy.ps1 token [-Tenant acme] [-Operator] [-Permission ...] [-Role ...] [-Hours 8]` | A bearer token signed with this machine's key. Prints only the token |
| `./deploy.ps1 update -Tag 1.0.1` | Pulls that image, migrates, and restarts the host |
| `./deploy.ps1 cli -- tenants create --tenant acme --operator operator` | The `prism-agents` tool, with the host's composition and configuration |
| `./deploy.ps1 cli -Owner -- runs versions` | The tool with the owner's connection, for the commands that need it |
| `./deploy.ps1 down` | Stops the stack and keeps the data |
| `./deploy.ps1 down -Volumes -Force` | Stops the stack and **deletes the database** |

Plain Compose works too: `docker compose -f compose.yaml -f auth-local.yaml up -d`.

The tool's commands are described in [the command-line tool](../docs/operations/cli.md). It runs in a container of the host's image, with the host's composition (`PRISM_AGENTS_HOST`) and the host's connections. To give it the deployment's configuration file, add `--config /app/appsettings.Production.json` to the commands that take it. The operator it acts as (`--operator`) must be named in `PRISM_TOOL_OPERATOR`: the host's authoriser grants that operator every permission at the tool, because whoever runs the tool in the container already holds the database's credentials.

### Tokens and permissions

The host grants a permission of Prism-Agents when the token carries it as a `prism_permission` claim:

- for the tenant in its `prism_tenant` claim;
- for any tenant, and for the reads across tenants, when it also carries `prism_operator` = `true`.

The tenant of every call is the `prism_tenant` claim. A token without it is refused with `tenant.unresolved`.

The permissions are those of [the authorisation matrix](../../../design/Prism-Agents/implementation/records/wp-3.6-authorization-matrix.md):
- `runs.start`, `runs.read`, `runs.read_content`, `runs.read_all_tenants`, `runs.cancel`, `runs.suspend` and `runs.answer`
- `approvals.decide` and `sessions.continue_any`
- `settings.read`, `settings.write` and `policy.write`
- `data.delete`, `tenants.manage` and `tenants.export`
- `audit.read`, `audit.export` and `audit.verify`

`./deploy.ps1 token` grants all of them by default. Narrow it with `-Permission`:

```powershell
./deploy.ps1 token -Tenant acme -Subject ana -Permission runs.start,runs.read    # starts and reads acme's runs, nothing else
./deploy.ps1 token -Operator                                                    # everything, every tenant, and the group "operators"
```

Who may decide an approval is the agent's rule, not a permission alone. The example agent's rule names `group:operators`, which a token holds as a `role` claim: `-Operator` adds it, and `-Role` adds others. The decision also needs `approvals.decide`.

### The console

The console is at `/console/` (<http://127.0.0.1:8090/console/> by default). It holds no data and adds no authentication of its own: paste a bearer token, and every screen calls the host's routes with it. Set `PRISM_CONSOLE=false` to switch it off. See [the operator console](../docs/operations/operator-console.md).

## Configuration

- **Model connections:** edit `config/appsettings.Production.json`, then run `./deploy.ps1 up`. The default connections `anthropic` and `openai` need no entry. Each reads the secret of its own name. An endpoint that speaks OpenAI's protocol is a connection with `"Provider": "openai-compatible"`.
- **Agents:** declare them under `Prism:Agents:Agents:<name>` in the same file ([defining agents](../docs/guides/defining-agents.md)). The tools an agent names are registered by name in the host. A changed section becomes a new version of the agent at its next run.
- **Secrets:** add `secrets.env` lines of the form `Prism__Gateway__Secrets__<name>=<value>`. Only the host's container reads this file. A tenant's own secret is `Prism__Gateway__Secrets__Tenants__<tenant>__<name>`.
- **Port and address:** `PRISM_AGENTS_BIND` and `PRISM_AGENTS_PORT` in `.env`. The default is `127.0.0.1:8090`.
- **Every other key:** [the configuration reference](../docs/operations/configuration.md).

### Code execution

Build the executor's image (`./deploy/publish-image.ps1 -Executor`, or `./build.ps1 executor-image` and set `PRISM_EXECUTOR_IMAGE`). Then set `PRISM_PROFILES=sandbox` and `PRISM_SANDBOX_URL=http://executor:8080/` in `.env`, and run `./deploy.ps1 up`. The host's remote sandbox provider then calls the executor with the token `init` generated. The executor drives this machine's container engine through its socket (`PRISM_DOCKER_SOCKET`, with the socket's group in `PRISM_DOCKER_SOCKET_GID`).

`./deploy.ps1 cli -- sandbox probe` asks the executor which isolation level it establishes. On an engine with its default runtime (runc) that is `SharedKernel`, below the runtime's default minimum, `UserSpaceKernel`, so a code tool is refused until either the engine runs sandboxes under gVisor (`runsc`; the executor's `Prism__Agents__Sandbox__Container__Runtime`) or the deployment lowers `Prism:Agents:Sandbox:MinimumIsolation` on purpose ([sandbox isolation levels](../docs/security/sandbox-isolation-levels.md)).

This shape is for one machine and for code you trust. The executor speaks plain HTTP on a private network that only the host reaches. For untrusted code, run the executor on a machine of its own, behind TLS, as [the executor's image](../images/executor/README.md) and [the sandbox setup](../docs/operations/sandbox-setup.md) describe.

### Telemetry

The host sends nothing of its own. Set `PRISM_PROFILES=telemetry` and `PRISM_OTLP_ENDPOINT=http://otel-collector:4317` to send traces, metrics and logs to the collector of this folder, which writes a summary of each to its log (`./deploy.ps1 logs -Service otel-collector`). Point `PRISM_OTLP_ENDPOINT` at your own collector to keep them. See [telemetry](../docs/operations/telemetry.md).

## How PostgreSQL is set up

- **Roles.** When the volume is first created, `postgres/initdb/10-prism-roles.sh` creates the roles of the two schemas with a login for each use:
  - `agents_owner` runs the migrations and owns `prism_agents` and `prism_workflow`.
  - `agents_app` is the host's connection. Row-level security applies to it, and it cannot change the schema.
  - `agents_management` makes the reads across tenants of the background services and of an operator (finding R-25). It writes nothing.

  None of the logins is a superuser, and none can bypass row-level security. The container's `postgres` superuser is used by nobody else. The host checks the roles of its connections at start-up and refuses to start with a login that could weaken isolation.
- **TLS.** `init` makes a certificate authority of this deployment's own, in `certs/`. It also makes a server certificate for the name `postgres`, signed by that authority:
  - PostgreSQL serves the certificate, and `postgres/pg_hba.conf` refuses any network connection without TLS.
  - The host and the migration connect with `SSL Mode=VerifyFull` and trust only that authority. The stores' default, which refuses PostgreSQL without verified TLS, stays on.
- **Networks.** PostgreSQL sits on an internal network. Only the host and the migration reach it, and PostgreSQL publishes no port.

The passwords in `.env` are set when the volume is first created. To change one later, change it in PostgreSQL first, then in `.env`, then run `./deploy.ps1 up`. For example:

```powershell
docker compose exec postgres psql -U postgres -d prism -c "ALTER ROLE agents_app PASSWORD '<new password>'"
```

## Upgrades

```powershell
./deploy.ps1 update -Tag 1.0.1
```

`update` writes the tag to `PRISM_AGENTS_IMAGE` in `.env`, then:

1. pulls the image;
2. applies the new version's migrations of both schemas;
3. restarts the host, then waits until it is ready.

A minor release only adds to the schema, so a running host keeps working while the migrations apply. A host refuses to start against a schema version it does not support, and the error names `prism-agents migrate`. The procedure, the rolling upgrade of several instances and the rollback are in [upgrading and rolling back](../docs/operations/upgrade.md).

Pin a version in production (`PRISM_AGENTS_IMAGE=ghcr.io/oss-brewers/prism-agents-host:1.0.0`), not `latest`.

## Backups

The data is in the volume `prism-agents_postgres-data`. Back it up with PostgreSQL's own tools while the stack runs:

```powershell
docker compose exec -T postgres pg_dump -U postgres -d prism -Fc > prism-agents-$(Get-Date -Format yyyyMMdd).dump
```

What a backup holds, how to restore it into an empty deployment after `./deploy.ps1 up` has created the roles, and what to expect of runs in flight afterwards are in [backup and restore](../docs/operations/backup-and-restore.md).

Also back up `.env`, `secrets.env` and `certs/`. Without `.env` the passwords are lost. Without `certs/ca.key` a new server certificate cannot be issued under the same authority.

Content past its retention is deleted by the retention service, which runs in the host under the deployment's lock; `retention purge` runs it once ([the command-line tool](../docs/operations/cli.md)). Old audit months are dropped with the owner's connection: `./deploy.ps1 cli -Owner -- audit purge --before <date>`.

## Production

This stack fits one machine. For production:

- **TLS in front.** The host speaks plain HTTP on port 8080 inside its container. Keep it on the loopback, the default, behind a reverse proxy that terminates TLS, such as Caddy, nginx or a cloud load balancer. Or bind it to a private address only.
- **An identity provider.** Set `PRISM_JWT_AUTHORITY` (and `PRISM_JWT_AUDIENCE`) in `.env`; `deploy.ps1` then uses `auth-oidc.yaml`. The host reads the provider's signing keys from its discovery document. The provider must put `prism_tenant`, `prism_permission` and, for operators, `prism_operator` into the tokens, and the approvers' groups as `role`. Remove `PRISM_JWT_SIGNING_KEY`: anyone who holds it can mint any token.
- **A managed PostgreSQL.** Remove the `postgres` service. Create the roles and their logins as `postgres/initdb/10-prism-roles.sh` does. Set the connection strings with the provider's CA in `Root Certificate`, keeping `SSL Mode=VerifyFull`.
- **Content at rest.** The reference host registers no key provider, so content is stored unencrypted in PostgreSQL; encrypt the volume or the managed database. A host of your own registers a key provider over your key service with `UseKeyProvider` (design 09, section 9).
- **Secrets from a vault.** Feed `secrets.env` from your secret store, or register a secret provider in a host of your own.
- **Your own host.** The reference host shows the composition ([hosts/Prism.Agents.Host](../hosts/Prism.Agents.Host/README.md)). A deployment with tools of its own builds its own host the same way, and runs it in place of this image.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `up` fails with `service "migrate" didn't complete successfully` | The migration's log is printed above. A refused connection usually means the volume was created with other passwords: restore the old `.env`, or `down -Volumes -Force` on a deployment with nothing to keep |
| The host restarts, and its log says `configuration.invalid` | Each error names its setting and its fix. `./deploy.ps1 cli -- config explain --config /app/appsettings.Production.json` prints the effective configuration with every error |
| The log names `PRISM_OFFLINE_MODEL` or `OfflineModel:Enabled` | The offline model is on outside `Development`. Set `PRISM_OFFLINE_MODEL=false` |
| `401` from every route | The token is expired, signed with another key, or carries another audience. Mint a new one with `./deploy.ps1 token` |
| `403` with `auth.forbidden` | The token lacks that permission, or names another tenant without `prism_operator` |
| A decision is refused with `approval.decision_refused` | The caller is not one of the rule's approvers. For the example agent, the token needs the role `operators` (`-Operator`, or `-Role operators`) |
| `/health/ready` answers 503 | A store or the run host is not ready. `./deploy.ps1 logs -Service agents` names it; the stores need the migration of the same version |
| The executor's log says the engine cannot be reached | The socket's group is wrong: set `PRISM_DOCKER_SOCKET_GID` to the group of `/var/run/docker.sock` (`stat -c %g /var/run/docker.sock`) |

## Publishing the image

```powershell
./deploy/publish-image.ps1                         # builds and tags :<version> and :latest here; pushes nothing
./deploy/publish-image.ps1 -Executor               # the executor's image too
./deploy/publish-image.ps1 -Version 1.0.0 -Push    # builds, then pushes to ghcr.io/oss-brewers
```

Every base of `images/host/Dockerfile` is pinned by digest. With `-Push`, the script signs in to ghcr.io with the GitHub CLI's token, which needs the `write:packages` scope. The token is never printed. A new package is private until you make it public in its settings.

`./build.ps1 host-image` builds the same image reproducibly, starts it and checks its health and console, and records its digest in `images/host/image.lock.json`; `./build.ps1 host-image-scan` scans it with Trivy.
