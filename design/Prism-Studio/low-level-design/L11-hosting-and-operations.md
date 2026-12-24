# L11 — Hosting and Operations

The host: its options, the order in which it composes the components and Studio's parts, its background work, its health, its telemetry, its migrations and its deployment.

## 1. Options

Every options class is bound from configuration, validated at start-up, and documented by generation. A failure names the key and the fix, and the host does not start.

```csharp
public sealed class StudioHostOptions                         // Prism:Studio:Host
{
    public HostRoles Roles { get; set; } = HostRoles.All;     // Design, Apps, Runtime, Context, Scheduler, Channels
    public Uri? PublicAddress { get; set; }                   // required when Design is on: the issuer of service tokens, links in emails
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxOpenStreams { get; set; } = 2000;
}

public sealed class StudioTenancyOptions                      // Prism:Studio:Tenancy
{
    public TenancyMode Mode { get; set; } = TenancyMode.Multi;
    public string? SingleWorkspace { get; set; }              // required when Mode is Single
    public bool AllowSingleOutsideLoopback { get; set; }
}

public sealed class PlaneOptions                              // Prism:Studio:Planes:<Model|Agent|Run>
{
    public PlaneBinding Binding { get; set; } = PlaneBinding.InProcess;
    public Uri? Address { get; set; }                         // required when Binding is Http
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class ContextPlaneOptions                       // Prism:Studio:Planes:Context
{
    public bool Enabled { get; set; }
    public PlaneBinding DefaultBinding { get; set; } = PlaneBinding.InProcess;
    public IList<Uri> AllowedEndpoints { get; } = [];         // for bindings a workspace adds over HTTP
}

public sealed class ArtefactOptions                           // Prism:Studio:Artefacts
{
    public ArtefactReaderKind Reader { get; set; } = ArtefactReaderKind.PostgreSql;
    public Uri? DesignPart { get; set; }                      // required when Reader is Http
    public long CacheBytes { get; set; } = 256L * 1024 * 1024;
    public int CacheDefinitions { get; set; } = 2000;
    public IList<string> RuntimeHosts { get; } = [];          // subjects allowed to call the runtime routes
}

public sealed class StudioStoreOptions                        // Prism:Studio:Stores:PostgreSql
{
    public string? ConnectionString { get; set; }             // or ConnectionStringName
    public string Schema { get; set; } = "prism_studio";
    public int CommandTimeoutSeconds { get; set; } = 30;
}
// also: IdentityOptions, AppsOptions (streams, attachments, sessions), DeploymentPolicy (L08, section 4.1), BlobOptions, MailOptions
```

| Validation at start-up | Message |
|---|---|
| A role is on and a plane it needs is neither in process nor at an address | "`Prism:Studio:Planes:Agent:Address` is required when the binding is `Http`." |
| `Runtime` is on and the artefact reader cannot be built | Names the reader's missing setting |
| `Context` is on and `Planes:Context:Enabled` is false | "The role `context` embeds Prism-RAG; set `Prism:Studio:Planes:Context:Enabled` to true, or remove the role." |
| `Single` tenancy outside loopback without the confirmation | Names the confirmation key and says what it exposes |
| `Design` is on and no secret provider can write, and none is filled | A warning, not an error: the secret screen will list names only |
| The deployment policy is not well formed | The rule and the value |

## 2. Composition

`Prism.Studio.Host/Program.cs` is one call, and the order inside it is the specification: a later registration depends on an earlier one.

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddPrismStudioHost();

public static void AddPrismStudioHost(this WebApplicationBuilder b)
{
    var roles = b.BindRoles();

    b.AddStudioFoundations();          // options, PostgreSQL data source, secret provider and writer, outbound guard, redactor,
                                       // blob store, key ring, telemetry, problem details, health
    b.AddStudioIdentity();             // authentication schemes, IWorkspaceContext, IPermissionService, IServiceTokenSource

    // The components, lowest first. Each is registered once and shared by everything above it.
    if (roles.NeedsGateway)  b.Services.AddPrismGateway(b.Configuration);                   // + providers, PostgreSQL store, StudioGatewayAuthorizer
    if (roles.NeedsWorkflow) b.Services.AddPrismWorkflowHost(b.Configuration);              // + PostgreSQL stores and messaging
    if (roles.NeedsAgents)   b.Services.AddPrismAgents(b.Configuration)                     // + PostgreSQL stores, StudioAgentsAuthorizer,
                                        .UsePrismWorkflowHost();                            //   the durable run host, MCP, sandbox provider
    if (roles.Has(Context))  b.Services.AddPrismRag(b.Configuration);                       // the context layer, embedded

    if (roles.Has(Runtime))
        b.Services.AddPrismStudioRuntime(r =>
        {
            r.UseArtefactsFrom(b.Configuration);
            r.AddNodePack();
            if (b.ContextEnabled()) r.AddContextNodes();
        });

    b.AddStudioPlanes(roles);          // each plane by its binding; NullContextPlane when context is off
    if (roles.Has(Design))    b.AddStudioDesign();      // Workspaces, Design, Catalogue, Publishing, Operate + their routes
    if (roles.Has(Apps))      b.AddStudioApps();        // Apps, the event projectors, the OpenAI form, the public and hook routes
    if (roles.Has(Channels))  b.AddStudioChannels();
    if (roles.Has(Scheduler)) b.AddStudioScheduler();
    b.AddStudioPlugins();              // IStudioPlugin packages named in configuration
}
```

| Role | Needs in process | Serves |
|---|---|---|
| `design` | The model, agent and run planes (any binding) | `/api/v1` except the app run routes; the web client's files; `/.well-known/jwks.json`; the runtime routes |
| `apps` | The agent and run planes; the context plane where apps use one | The app, session, run, hook, public and OpenAI routes; the event streams |
| `runtime` | Prism Gateway, Prism AI Workflow, Prism-Agents, the runtime pack | No route of Studio's. It runs agents and workflows |
| `context` | Prism-RAG | Prism-RAG's own API, under `/rag` |
| `scheduler` | The planes | Nothing: it holds leases |
| `channels` | The apps part | The channel hooks; sockets to platforms |

`NeedsGateway` is true for `runtime`, and for `design` and `apps` when their model plane is in process; likewise for the other two. A host with `design` alone and every plane over HTTP therefore loads no component at all.

The middleware order, for a role that serves HTTP: forwarded headers; request identifiers and trace context; the availability check of the database; problem details; rate limiting; authentication; the workspace scope; authorisation; idempotency; the routes.

## 3. Background work

All of it is leased in `prism_studio.leases` or queued in `prism_studio.jobs`, so that any number of instances may run a role.

| Work | Role | Kind | Period | Does |
|---|---|---|---|---|
| `outbox-dispatch` | `design`, `apps` | Lease | 1 s | Delivers integration events to in-process handlers and outbound webhooks |
| `audit-delivery` | `runtime` | Lease | 1 s | Reads `audit_outbox` in order for each workspace and writes through `IAuditWriter`. A record is marked delivered only after the writer returns |
| `projection-retry` | `design` | Lease | 30 s | L06, section 5 |
| `workspace-saga` | `design` | Job | On demand | Creation and deletion of a workspace, step by step |
| `schedule-dispatch` | `scheduler` | Lease | 15 s | L07, section 7.1 |
| `timer-dispatch` | `scheduler` | Lease | 5 s | Fires `runtime_timers` for the `delay` node |
| `run-follower` | `apps` | Lease for each run | While the run lives | L07, section 5: writes the transcript and the final link |
| `run-reconcile` | `apps` | Lease | 60 s | For `run_links` with no final status older than 5 minutes: asks the component; writes the final status where the run ended and no follower recorded it; releases a session whose run is terminal |
| `artefact-sweep` | `design` | Lease | 5 min | Deletes expired test artefacts (L04, section 9) |
| `session-title` | `apps` | Job | After a first turn | A title from a model |
| `evaluation-run` | `apps` | Job | On demand | Runs a set's cases, at most 4 at a time for a workspace |
| `retention` | `scheduler` | Lease | 1 h | Sessions, runs' links, draft history, webhook calls, rate counters, delivered audit rows; drops old partitions; creates the next two months' |
| `mcp-refresh` | `design` | Job | On demand and daily | Reads a server's tool list, stores it and its hash; never changes the accepted hash |
| `mail` | `design` | Job | On demand | Invitations, notifications |
| `channel-inbound` | `channels` | Job | On demand | L07, section 10 |

| Rule | Detail |
|---|---|
| A lease | `INSERT … ON CONFLICT (name) DO UPDATE SET holder, until WHERE leases.until < now()`. Held for three periods and renewed every period. A holder that cannot renew stops its work before the lease ends |
| A job | Leased with `FOR UPDATE SKIP LOCKED`, fair across workspaces by `fair_key`. Retried with backoff up to its kind's limit, then kept as dead for an operator to see |
| The workspace scope | A job opens the scope of its `workspace_id` and restores its `trace_parent`. A lease's work opens the system scope with its own name as the reason |
| Shutdown | A role stops taking leases and jobs, finishes what it holds within `ShutdownGrace`, and releases the rest by letting its leases run out |

## 4. Health

| Endpoint | Meaning |
|---|---|
| `/health/live` | The process runs |
| `/health/ready` | PostgreSQL answers; the schema version is one this build supports; each plane that a role of this host needs is reachable. The context plane is never part of readiness |
| `GET /api/v1/system/health` | For people: each plane's `PlaneHealth`, the breakers' states, provisioning rows that are not applied, the scheduler's lag, each runtime host's last artefact read, the audit outbox's depth |

A plane that is down makes the roles that need it unready, so that a load balancer stops sending them work, and leaves the others ready.

## 5. Telemetry

```csharp
public static class StudioTelemetry
{
    public const string ServiceName = "prism-studio";
    public static readonly ActivitySource Design = new("Prism.Studio.Design"), Publishing = new("Prism.Studio.Publishing"),
                                          Apps = new("Prism.Studio.Apps"), Runtime = new("Prism.Studio.Runtime"), Planes = new("Prism.Studio.Planes");
    public static readonly Meter Meter = new("Prism.Studio");
}
```

| Span | Parent | Attributes |
|---|---|---|
| `studio.publish` | The request | `prism.tenant.id`, `prism.studio.design`, kind, mode, artefact count, outcome |
| `studio.validate` | The request, or `studio.publish` | Passes run, findings by severity |
| `studio.app.run` | The request, webhook, schedule job or channel job | `prism.tenant.id`, `prism.run.id`, `prism.session.id`, `prism.studio.app`, `prism.studio.version`, trigger, mode |
| `studio.plane.call` | Any | The plane, the operation, the binding, outcome |
| `studio.runtime.build` | The component's own span that asked for the definition | Artefact kind, name, version, cache hit, duration |
| `studio.node.execute` | The workflow's superstep span | `prism.run.id`, node id, type, step, port, retries |
| `studio.projection.apply` | The request or the retry lease | Target, wanted and applied versions |

The run in the component is a child of `studio.app.run`, because the trace context is passed on the start call: as the ambient activity in process, as `traceparent` over HTTP. The components store it with a run that parks and link the resumed work to it.

The instruments are those of [design 09](../design/09-operations-testing-and-observability.md), section 4. Their names, units and attribute sets are a committed list, `telemetry.json`, and `TelemetryNamesTests` compares what the host registers with it.

Logs are structured, with a scope that carries the tenant, the run and the trace. No log line of Studio's holds a document's content, a prompt, an answer, a tool argument or a secret. `LogContentTests` runs the end-to-end suite with marker strings in every such place and searches the captured logs for them.

## 6. Migrations

| Topic | Rule |
|---|---|
| Form | Numbered SQL files in `Prism.Studio.Stores.PostgreSql/Migrations`, embedded. `0001_baseline.sql` is L02 |
| Applying | `Prism.Studio.Migrator`, a console host, in one transaction for each file, under an advisory lock, recording each in `schema_info` |
| The suite's host | `prism-studio migrate --all` applies, in order, Prism Gateway's, Prism AI Workflow's, Prism-Agents', Prism-RAG's when the context role is configured, then Studio's. Each component's own migrator is called; Studio does not hold their scripts |
| A host and its schema | On start, a host reads `schema_info`. A schema older than the build needs is refused with the command to run. A schema newer by a compatible step is accepted, so that hosts can be upgraded one after another |
| Compatible steps | Within a minor version a migration only adds: a table, a nullable column, an index built concurrently. A change that an older host cannot live with waits for the next minor version and is announced |
| Roles | The migrator's database role owns the schema. The hosts' role has `SELECT, INSERT, UPDATE, DELETE` on the tables and nothing else, and row-level security is forced for it |
| Partitions | The baseline creates the current and the next two months for `messages` and `run_links`. The retention work keeps two months ahead |

## 7. Deployment

### 7.1 Images

| Image | Holds | Roles by default |
|---|---|---|
| `ghcr.io/oss-brewers/prism-studio` | The host, the built web client, every component as a library | `all` |
| `ghcr.io/oss-brewers/prism-studio-migrator` | The migrator | — |

The sandbox executor and the parser host are the images of Prism-Agents and Prism-RAG, unchanged.

### 7.2 Minimal

One container and PostgreSQL.

```yaml
services:
  studio:
    image: ghcr.io/oss-brewers/prism-studio:1.0
    environment:
      Prism__Studio__Host__Roles: all
      Prism__Studio__Host__PublicAddress: https://studio.example
      Prism__Studio__Stores__PostgreSql__ConnectionStringName: prism
      Prism__Studio__Planes__Context__Enabled: "true"        # leave out for a deployment without a context layer
      ConnectionStrings__prism: Host=db;Database=prism;Username=prism_app;Password_File=/run/secrets/db
    depends_on: { migrate: { condition: service_completed_successfully } }
  migrate:
    image: ghcr.io/oss-brewers/prism-studio-migrator:1.0
    command: ["migrate", "--all"]
  db:
    image: postgres:18
```

The first start creates the first operator through a one-time bootstrap link written to the log, as the moved host does.

### 7.3 Standard and Scale

| | Standard | Scale |
|---|---|---|
| `design` + `apps` | Two instances behind a load balancer. Sticky sessions are not needed: streams resume anywhere | Separate deployments; `apps` scaled on open streams and request rate |
| `runtime` | Two instances | Scaled on the age of the oldest pending workflow instance |
| `context` | Prism-RAG's own API and workers, reached over HTTP | Prism-RAG's own deployment, with its search store |
| `scheduler`, `channels` | In the `design` instances | One small deployment each, two replicas, leases decide who works |
| Planes | In process within `runtime`; `design` and `apps` reach agents and runs in process when co-hosted with `runtime`, or over HTTP | Over HTTP from `design` and `apps` to `runtime`; Prism Gateway's host as the single point of egress |
| Artefacts | The PostgreSQL reader | The same; the HTTP reader only for a runtime in a network that may not reach Studio's schema |

A load balancer must not buffer `text/event-stream` responses, and must allow a connection to stay open for as long as a run streams.

### 7.4 Upgrade

1. Run the migrator of the new version.
2. Replace `runtime` instances. A new runtime pack builds the plans of this version and of the two minor versions before it (design 04, section 7), so it serves every live version.
3. Replace `design` and `apps`. From here on, publications write the new plan versions, which only the new runtime reads; that is why the runtime goes first.
4. `prism-studio admin plans --unsupported-in-next` lists live versions whose plan version the next release will drop, so that they are republished in time.

A rollback within a minor version reverses steps 3 and 2. Plans published by the new `design` in between stay readable by the new runtime only; the command of step 4, run with the old version, lists them.

### 7.5 Backup

PostgreSQL and the blob store, at one point in time. Published artefacts and the effect ledger are in PostgreSQL, so after a restore every version builds again and a parked run resumes without repeating an effect it had recorded. Blobs hold skill files and attachments; a blob missing after a restore surfaces as a skill that cannot be loaded, named in the health page by the hash and the versions that pin it.

## 8. Capacity

| Quantity | Sizing rule |
|---|---|
| `published_artefacts` | A plan is 2 to 50 KB. A thousand designs at fifty versions each is a few gigabytes at most. Old versions that no app and no kept run refers to are removed by retention |
| The runtime's cache | A built agent definition holds its tools' functions and schemas: about 50 to 500 KB. 2,000 definitions fit in the default bound on a 2 GB instance |
| Open streams | One connection and a few kilobytes each in `apps`. The default of 2,000 for an instance is a safe start; the limit is the load balancer's as often as the host's |
| `messages`, `run_links` | Partitioned by month; a busy workspace of 100,000 turns a month is about 200 MB of transcript a month |
| The job queue | Polled every second by each instance of a role; a single index probe when empty |
| PostgreSQL connections | A pool of 50 for an instance by default. The components share the data source, so the Minimal profile opens one pool, not five |
