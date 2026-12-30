# The operators' guide

For whoever installs and runs a deployment of Prism AI Studio: the images, the three profiles, the roles a process takes and the planes it reaches the components by, configuration, health, telemetry, upgrades, backups and the deployment's policy. Commands run from `products/Prism-Studio`. The deployment assets themselves, with every file they hold, are described in [deploy/README.md](../../deploy/README.md).

## Contents

- [What runs](#what-runs)
- [The three profiles](#the-three-profiles)
- [Roles and planes](#roles-and-planes)
- [Configuration](#configuration)
- [The first operator](#the-first-operator)
- [Health](#health)
- [Telemetry and the dashboards](#telemetry-and-the-dashboards)
- [Upgrade and rollback](#upgrade-and-rollback)
- [Backup and restore](#backup-and-restore)
- [The deployment's policy](#the-deployments-policy)
- [Workspaces and accounts](#workspaces-and-accounts)
- [When something goes wrong](#when-something-goes-wrong)

## What runs

Two images, built by `./build.ps1 images`. Nothing of Prism AI Studio is released yet, so a deployment runs the images built from the source:

| Image | Holds | Runs |
|---|---|---|
| `prism-studio` | The host with every role, the built web client, and Prism Gateway, Prism AI Workflow and Prism-Agents as libraries | Every role, as configured |
| `prism-studio-migrator` | The migrator | `migrate --all`: each component's migrations, then Studio's, under an advisory lock, then exits |

Both run as an unprivileged user on a read-only file system, with no shell and no secret in a layer. They need PostgreSQL (with pgvector where Prism-RAG shares it). Everything a deployment keeps is in PostgreSQL: designs, published artefacts, runs, the effect ledger and the key ring, so a host holds no state of its own and any instance can serve any request.

## The three profiles

Each profile is one command from nothing to a ready product, after `./deploy/secrets.ps1` has written the secrets once.

| Profile | For | Command |
|---|---|---|
| Minimal | One machine: an evaluation, a small team | `docker compose -f deploy/minimal/compose.yaml up -d --wait` |
| Standard | A team's production: two instances behind a balancer, two runtime instances | `docker compose -f deploy/standard/compose.yaml up -d --wait` |
| Scale | Kubernetes: each role its own deployment, scaled by its own signal | `kubectl apply -k deploy/scale` |

**Minimal** runs PostgreSQL, the migrator, and one container with every role at `PRISM_STUDIO_PUBLIC_URL` (by default `http://localhost:8080`). Add `-f deploy/minimal/compose.context.yaml` for context layers: it turns the context plane on and runs Prism-RAG's own images beside the host, reached over HTTP.

**Standard** runs two `studio` instances (the roles design, apps, scheduler and channels) behind Caddy, two `runtime` instances, and PostgreSQL. The studio instances reach the components in the runtime instances over HTTP with Studio's service tokens. The scheduler's and the channels' work is leased, so it runs once whichever instance holds the lease. Sessions need not be sticky; the balancer must not buffer event streams. For context layers set `PRISM_STUDIO_CONTEXT_ENABLED=true` and `PRISM_RAG_URL`. Put TLS in front, or give Caddy the public name.

**Scale** runs each role as a deployment with a disruption budget and rolling updates. Edit `deploy/scale/settings.yaml` (the public address, PostgreSQL, Prism-RAG, the telemetry collector) and the ingress's names first, and create the secrets as [deploy/README.md](../../deploy/README.md#scale) shows. `apps` scales on open streams and request rate, `runtime` on the age of the oldest pending workflow instance (KEDA), `design` on CPU; `scheduler` and `channels` keep two replicas each and let leases decide who works.

Model providers for the whole deployment go in the profile's `models.env` (from `models.env.example`); each workspace may add its own connections.

## Roles and planes

A process of the host takes one or more **roles**, set by `Prism:Studio:Host:Roles` (a list, or `all`):

| Role | Serves |
|---|---|
| `design` | Studio's API but the app run routes, the web client's files, the keys, and the runtime's routes to published artefacts |
| `apps` | The app, session, run, hook, public and OpenAI-compatible routes, and the event streams |
| `runtime` | Prism Gateway, Prism AI Workflow, Prism-Agents and the runtime pack: runs agents and flows. No route of Studio's, unless `Prism:Studio:Runtime:ServeComponentApis` serves the components' own APIs to the other roles |
| `scheduler` | Schedules and timers |
| `channels` | The connections to messaging platforms |
| `context` | The context plane, with Prism-RAG |

The roles reach the components through three **planes**, each bound in process or over HTTP: `Prism:Studio:Planes:<Plane>:Binding` is `InProcess` or `Http`, for the planes `Model` (Prism Gateway), `Agent` (Prism-Agents) and `Run` (Prism AI Workflow). An `Http` binding needs `Address`, and takes `ReadTimeout`, `WriteTimeout`, `Retries`, `BreakerFailures`, `BreakerOpenFor`, `MaxConcurrentCalls` and `PathBase`. Over HTTP a few operations are not available (a sandbox's probe and run): they answer `studio.plane.unsupported`.

A runtime process that has no design role reads published artefacts over HTTP from the design part: `Prism:Studio:Artefacts:Reader` is `Http`, with `Prism:Studio:Artefacts:DesignPart` its address; the design part serves only subjects on its `RuntimeHosts` list. A version read once keeps building while the design part is down, so stopping the design part stops no run and no app.

The host checks at start that each role has the planes it needs, and refuses to start otherwise, naming the setting.

## Configuration

Every setting is under `Prism:Studio:`; in an environment variable write `__` for `:`. [The configuration reference](../reference/configuration.md) lists every key with its type and default. The ones a deployment sets first:

| Setting | What to put |
|---|---|
| `Prism:Studio:Host:Roles` | The roles of this process: `all` for Minimal |
| `Prism:Studio:Host:PublicAddress` | The address people reach Studio at; links in emails and channels use it |
| `Prism:Studio:Stores:PostgreSql:ConnectionString` | The hosts' connection, as the login `prism_app`, with `Passfile=` naming the password file |
| `Prism:Studio:Stores:PostgreSql:OwnerConnectionString` | The migrator's connection, as the owner; with `Prism:Studio:Stores:PostgreSql:AppPasswordFile` and `Prism:Studio:Stores:PostgreSql:ManagementPasswordFile` for the logins it creates |
| `Prism:Studio:Host:KeyRing:KeyFile` | The key that encrypts the key ring in the database: 32 random bytes in base64. Or `Prism:Studio:Host:KeyRing:CertificateFile` (with `Prism:Studio:Host:KeyRing:CertificatePasswordFile`). Production refuses a host with neither |
| `Prism:Studio:Runtime:ContentKey` | The master key of content kept at rest by the runtime: base64 of at least 32 bytes. Give every runtime instance the same one, and keep it with the key ring's key |
| `Prism:Studio:Runtime:ComponentApis:MaxStreamsPerCaller` | Where a runtime serves the components' APIs to the other parts: how many event streams one caller may hold open at once (by default 1,024). The apps part follows every run of a deployment as one caller, so keep it above the streams the deployment holds open together |
| `Prism:Studio:Tenancy:Mode` | `Multi` (workspaces, members, sign-in), or `Single` with `Prism:Studio:Tenancy:SingleWorkspace` for one machine (see below) |
| `Prism:Studio:Planes:Context:Enabled` | `true` with Prism-RAG, and `Prism:Studio:Planes:Context:AllowedEndpoints` listing the addresses a workspace may bind |
| `Prism:Studio:Policy` | The deployment's policy: the ceiling of every workspace's (see below) |
| `Prism:Studio:Plugins` | Extensions to load: an assembly's name when the host carries it, or the path of its file |
| `Prism:Studio:Gallery:Files` | Solution packages, or folders of them, added to every workspace's gallery |
| `Prism:Studio:Http:Outbound` | What tools and nodes may reach: private networks, time, redirects and size |
| `Prism:Studio:Identity` | Registration, lockout, sessions, link lifetimes, external providers |

An example for a host with every role, as `appsettings.Production.json`:

```json
{
  "Prism": {
    "Studio": {
      "Host": { "Roles": "all", "PublicAddress": "https://studio.example.com", "KeyRing": { "KeyFile": "/run/secrets/key_ring_key" } },
      "Stores": { "PostgreSql": { "ConnectionString": "Host=db;Database=prism;Username=prism_app;Passfile=/run/secrets/pgpass" } },
      "Tenancy": { "Mode": "Multi" },
      "Plugins": [ "/opt/prism-studio/plugins/Prism.Studio.Samples.Extension.dll" ]
    }
  }
}
```

Credentials are never sent over plain HTTP outside development: `Prism:Studio:Security:AllowPlainHttp` relaxes that for a test only (`studio.auth.https_required` otherwise).

## The first operator

The first start of a deployment with no account writes a one-time bootstrap code to the log. The first operator creates their account with it, in the web client (the page `/setup`) or at `POST /api/v1/auth/bootstrap`; afterwards the code is refused (`studio.auth.bootstrap_unavailable`). `Prism:Studio:Identity:BootstrapCode` fixes the code for an automated install.

**Single mode** (`Prism:Studio:Tenancy:Mode` = `Single`) serves one workspace with no sign-in, for evaluation on one machine. Anyone who reaches the port is the workspace's owner, so the host refuses the mode on an address other than loopback until `Prism:Studio:Tenancy:AllowSingleOutsideLoopback` confirms it; a container listens on every interface, so the Minimal profile sets it from `PRISM_STUDIO_SINGLE_OUTSIDE_LOOPBACK`.

## Health

| Route | Answers |
|---|---|
| `/health/live` | 200 while the process runs: restart it when this fails |
| `/health/ready` | 200 when the process can serve: its database, its planes and the components of its roles answer. A balancer sends traffic only to a ready instance |
| `GET /api/v1/workspaces/{workspace}/system/health` | For an administrator: each component, provisioning, the audit outbox and the artefact reader, with what is wrong |

A host on an older database schema refuses to start and names the command to run (`prism-studio migrate --all`); a host on a compatible newer schema starts.

## Telemetry and the dashboards

Set `OTEL_EXPORTER_OTLP_ENDPOINT` (or `Prism:Studio:Telemetry:Otlp:Endpoint`) and the host exports traces and metrics by OTLP. [The telemetry reference](../reference/telemetry.md) lists every instrument and span. No attribute holds content and no metric attribute names a workspace. Watch first:

| Instrument | Why |
|---|---|
| `prism.studio.app.overhead.duration` | Studio's own time before the first token; it should stay small and flat |
| `prism.studio.streams.open` | Open event streams: what the `apps` role scales on |
| `prism.studio.publications` | Publications by outcome: a rise in failures is a component or a policy problem |
| `prism.studio.plane.calls` | Calls to each component by outcome: failures here explain `studio.plane.unavailable` |
| `prism.studio.provisioning.pending` | Workspace settings not yet applied in a component |
| `prism.studio.scheduler.lag` | How late schedules fire |
| `prism.studio.inbox.waiting` | Approvals and questions waiting for people |

The Grafana dashboards in `deploy/dashboards` draw them: an overview, one workspace, and one run.

## Upgrade and rollback

```shell
prism-studio migrate --all --connection "Host=db;Database=prism;Username=prism_owner;Passfile=/run/secrets/pgpass"
prism-studio admin plans --unsupported-in-next --connection "Host=db;Database=prism;Username=prism_owner;Passfile=/run/secrets/pgpass"
```

The order is always: the migrator of the new version, then the runtime instances, then the studio instances. The runtime pack builds the plans of its version and of the two minor versions before it, so runs in progress continue on the new instances. `./deploy/upgrade.ps1 -Deployment standard -To 1.1.0` does this for the Compose profiles; on Kubernetes run the migrator job of the new version, then update the runtime deployment, then the others.

A rollback within a minor version replaces the studio instances, then the runtime instances, without the migrator: within a minor version a migration only adds, and a host accepts a newer schema. `./deploy/upgrade.ps1 -Deployment standard -To 1.0.0 -Rollback`.

Before the next release, `admin plans --unsupported-in-next` lists the live versions whose plan schema the next release drops (exit code 4 when there are any): ask their builders to publish again.

## Backup and restore

Back up PostgreSQL, and any blob store, at one point in time: published artefacts, the effect ledger and the key ring are in PostgreSQL, so after a restore every version builds again and a parked run resumes without repeating an effect it recorded. Keep the key ring's key (`key_ring_key`) apart from the backup and never in it: without it the key ring, and every secret it wraps, cannot be read.

## The deployment's policy

`Prism:Studio:Policy` is the ceiling every workspace's policy works within: the models and connections, the tools' highest risk and the hosts they may reach, MCP hosts, sandboxes and their isolation and limits, the limits of runs, the approvals by risk, and context layers. A workspace's policy can only narrow it. A null list means no narrowing; an empty list means nothing. The host validates it at start, and `GET /api/v1/admin/policy` shows it.

## Workspaces and accounts

An operator (a platform administrator) sees every workspace under **Administration**: their owners, members and usage. Suspending a workspace makes it read-only for its members and suspends its tenant in each component; resuming undoes it; deleting removes it in Studio and in every component, as an operation to follow. SCIM tokens let an identity provider provision accounts and groups. Studio always keeps one active operator (`studio.user.last_platform_admin`).

The database's logins, which `./deploy/secrets.ps1` makes:

| Login | Rights |
|---|---|
| `prism_owner` | Owns every schema; the migrator's |
| `prism_app` | The hosts': data rights only, with row-level security forced; cannot alter, create or drop |
| `prism_mgmt` | Prism-Agents' management login: reads its runs, tenants and quotas across tenants, for its retention pass and a workspace's deletion |

## When something goes wrong

Every refusal carries a stable code and a trace identifier: find the trace in your tracing back end by the identifier, and the code in [the error codes](../reference/errors.md), which says what to do next. The interim measures Studio takes while a component lacks something are listed in [interim measures](../interim-measures.md).

| You see | Do |
|---|---|
| A host that will not start | Read its log: the message names the setting and the fix, or the command to run |
| [`studio.plane.unavailable`](../reference/errors.md#studio.plane.unavailable) | A component did not answer: check `/health/ready` of the runtime instances and `prism.studio.plane.calls` |
| [`studio.auth.component_refused`](../reference/errors.md#studio.auth.component_refused) | Studio's role map and a component disagree: a defect; report it with the trace identifier |
| [`studio.context.unavailable`](../reference/errors.md#studio.context.unavailable) | Prism-RAG did not answer: check its deployment and the workspace's binding |
| `prism.studio.provisioning.pending` stays above zero | A component has not taken a workspace's settings: retry provisioning from the workspace's settings, and read the component's log |
