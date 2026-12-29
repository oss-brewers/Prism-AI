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
    public PlaneBinding DefaultBinding { get; set; } = PlaneBinding.InProcess;   // a binding in process needs an embedded host, which 1.0 does not ship: it checks as unsupported
    public IList<Uri> AllowedEndpoints { get; } = [];         // for bindings a workspace adds over HTTP
}

public sealed class ArtefactOptions                           // Prism:Studio:Artefacts
{
    public ArtefactReaderKind Reader { get; set; } = ArtefactReaderKind.PostgreSql;
    public Uri? DesignPart { get; set; }                      // required when Reader is Http
    public Uri? AppsPart { get; set; }                        // a run's identity and passages, with Reader Http; the design part's when unset
    public long CacheBytes { get; set; } = 256L * 1024 * 1024;
    public int CacheDefinitions { get; set; } = 2000;
    public IList<string> RuntimeHosts { get; } = [];          // subjects allowed to call the runtime routes, on the design part and the apps part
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
| `Context` is on and `Planes:Context:Enabled` is false | "The role `context` embeds Prism-RAG; set `Prism:Studio:Planes:Context:Enabled` to true, or remove the role." (In 1.0 the role is accepted but embeds nothing: Prism-RAG runs as its own service, reached over HTTP, as section 7's context overlay shows.) |
| `Single` tenancy outside loopback without the confirmation | Names the confirmation key and says what it exposes |
| `Design` is on and no secret provider can write, and none is filled | A warning, not an error: the secret screen will list names only |
| The deployment policy is not well formed | The rule and the value |

## 2. Composition

`Prism.Studio.Host/Program.cs` is one call, and the order inside it is the specification: a later registration depends on an earlier one.

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddPrismStudioHost();

public static StudioHostSettings AddPrismStudioHost(this WebApplicationBuilder b)
{
    var settings = StudioHostSettings.Read(b.Configuration);      // the roles and every key of section 1; a wrong key stops the host
    b.AddStudioTelemetry();
    StudioPlugins.Add(services, StudioPlugins.Load(b.Configuration)); // first, so that a package that cannot load stops the host before anything starts

    // Foundations: the data source every part shares, the store, the schema gate (section 6), the key ring's protection, service tokens.
    services.AddSingleton(NpgsqlDataSource); services.AddPrismStudioStores();
    services.Insert(0, StudioSchemaGate);                         // before any other hosted work
    KeyRingProtection.Add(services, b.Configuration, isProduction); // a key file or a certificate; Production refuses neither
    services.AddPrismStudioServiceTokens(issuer: PublicAddress);

    // Studio's modules, for every role that works on workspaces: design and apps serve their routes; scheduler and channels run their
    // leased work over the same services and serve no route.
    if (settings.ComposesModules)
        { Workspaces; Server; Operate; Catalogue; the gallery; Design; Publishing; the runtime routes (design); Identity; }
    if (Design && !Apps)       services.AddPrismStudioApps();     // manages apps and reads their runs, without followers and triggers
    if (Apps)                  { services.AddPrismStudioAppsRole(); the runtime routes (apps); services.AddPrismStudioChannels(b.Configuration); }
    if (Scheduler && !Apps)    { services.AddPrismStudioApps(); services.AddPrismStudioTriggerWork(); }
    if (Channels)              { services.AddPrismStudioApps(); services.AddPrismStudioChannelsRole(b.Configuration); }

    // The components, lowest first, where the runtime role runs or a plane of another role is bound in process. Each is registered once.
    if (settings.LoadsComponents)
    {
        services.AddPrismGateway(b.Configuration).AddPostgreSqlStores(..).AddAnthropic().AddOpenAI().AddOllama();
        StudioSecrets.PutInFront(services);                       // Studio's secrets before the operator's provider
        services.AddPrismAgents(b.Configuration).AddPostgreSqlStores(..)
                .AddMcpTools(b.Configuration)                     // the catalogue's MCP servers
                .UsePrismWorkflowHost(..)                         // Prism AI Workflow's durable run host, its stores and messaging
                .UseStudioComponentIdentity()
                .UseKeyProvider<StudioContentKeyProvider>();      // Prism-Agents' durable host encrypts content at rest: Studio's content keys
                                                                  // (content_keys); with Prism:Studio:Runtime:ContentKey set (base64, at least 32 bytes),
                                                                  // Prism-Agents' development provider instead, which Production refuses
        if (Runtime) services.AddPrismStudioRuntime(r => { r.UsePostgreSqlArtefacts() or the HTTP reader; r.ConfigureOutbound(Prism:Studio:Http:Outbound);
                                                          r.AddPlugin(tool plugins); });
        // with the HTTP reader and no module composed, a run's identity and passages from the apps part (HttpRunIdentities, HttpRunPassages; L06, section 1)
        services.AddStudioInProcessPlanes();
        // with design, Prism AI Workflow's format routes
    }
    if (settings.UsesHttpPlanes)                     HttpPlaneComposition.Add(services, settings);    // L06, section 1
    if ((Design || Apps) && planes in process or over HTTP)  services.AddPrismStudioWorkspaceSaga();  // its lease keeps one pass at a time
    if (Runtime && settings.ServesComponentApis)     ComponentApiComposition.Add(b, settings);        // the components' APIs, L06, section 1
    if (Apps || Channels)                            the chat platforms' plugins;
    if (Design && !Runtime)                          the tool sources and the guarded client, for a tool's settings, check and trial;
    if (settings.ContextEnabled)                     ContextPlaneComposition.Add(b, runtime: Runtime);  // found by name, see below
    services.TryAddSingleton<IContextPlane>(NullContextPlane.Instance);
    return settings;
}
```

| Role | Needs in process | Serves |
|---|---|---|
| `design` | The model, agent and run planes (any binding) | `/api/v1` except the app run routes; the web client's files; `/.well-known/jwks.json` and `/.well-known/openid-configuration`; the runtime routes |
| `apps` | The agent and run planes; the context plane where apps use one | The app, session, run, hook, public and OpenAI routes; the event streams; the runtime routes of a run's identity and passages (L09, section 7) |
| `runtime` | Prism Gateway, Prism AI Workflow, Prism-Agents, the runtime pack | No route of Studio's. It runs agents and workflows, and with `Prism:Studio:Runtime:ServeComponentApis` serves the components' APIs to the planes of the parts that run apart from it (L06, section 1) |
| `context` | Prism-RAG | Accepted only with `Prism:Studio:Planes:Context:Enabled`, and embeds nothing yet: Prism-RAG's packages are not in the suite's feeds, so a deployment runs Prism-RAG's own images and binds it over HTTP (section 7) |
| `scheduler` | The planes; the Apps module's services | Nothing: it holds leases |
| `channels` | The planes; the Apps module's services | The channel hooks; sockets to platforms |

The context plane's package is not referenced by the host unless it is built with `-p:PrismStudioContext=true`. With the plane enabled, the host finds `Prism.Studio.Planes.Context` by name, in its dependencies or beside its assembly, and for the role `runtime` `Prism.Studio.Nodes.Context` too; a host without them refuses to start and says how to build it. A host built without the switch therefore carries nothing of the context layer, and one with the plane off loads nothing of it.

`LoadsComponents` is true for `runtime`, and for `design`, `apps`, `scheduler` and `channels` when any of their planes is bound in process; Prism-Agents runs on Prism AI Workflow and Prism Gateway, so the three are loaded together. A host with `design` alone and every plane over HTTP therefore loads no component at all.

The middleware order, for a role that serves HTTP: forwarded headers; request identifiers and trace context; the availability check of the database; problem details; rate limiting; authentication; the workspace scope; authorisation; idempotency; the routes.

## 3. Background work

All of it is leased in `prism_studio.leases` or queued in `prism_studio.jobs`, so that any number of instances may run a role.

| Work | Role | Kind | Period | Does |
|---|---|---|---|---|
| `outbox-dispatch` | `design`, `apps` | Lease | 1 s | Delivers integration events to in-process handlers and outbound webhooks. `identity.user_deleted`, which a SCIM deletion of an account writes in the transaction that marks it deleted, starts the person's erasure: a privacy request of kind `delete` in each workspace the person is a member of, directly or through a directory group, asked by `system:privacy` with the reason `identity.user_deleted`, its identifier made from the event's and the workspace's so that a second delivery asks nothing more |
| `privacy` | `design`, `apps`, `scheduler`, `channels` | Job (`privacy.request`) | On demand | A person's request, an administrator's or one that a deleted account started: every part (`IPrivacyParticipant`: the workspace's memberships and grants, Prism-Agents' `DeleteUserDataAsync`, Prism-RAG's `ForgetUserAsync` in each binding) as `system:privacy`; a part that fails fails the request with what the others did, and the job is taken up again, five times in all |
| `audit-delivery` | `runtime` | Lease | 1 s | Reads `audit_outbox` in order for each workspace and writes through `IAuditWriter`. A record is marked delivered only after the writer returns |
| `projection-retry` | `design` | Lease | 30 s | L06, section 5 |
| `workspace-saga` | `design` | Job | On demand | Creation and deletion of a workspace, step by step |
| `schedule-dispatch` | `scheduler` | Lease | 15 s | L07, section 7.1 |
| `timer-dispatch` | `scheduler` | Lease | 5 s | Fires `runtime_timers` for the `delay` node |
| `run-follower` | `apps` | Job (`apps.follow`), one for each run | While the run lives | L07, section 5: writes the transcript and the final link |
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
| Form | Numbered SQL files in `Prism.Studio.Stores.PostgreSql/Migrations`, embedded, one or more for each work package that changed the schema. Together they are L02 |
| Baseline | Beside the scripts, not in their place: `Migrations/Baseline/NNNN_baseline.sql` (1.0: `0033_baseline.sql`) is the schema the scripts 1 to NNNN make, and names their digest. It is used only on a database with no script applied, in one transaction that records each of those scripts in `schema_info` with its own name and checksum, as applying them one by one would; a database with any script applied goes on script by script, so a deployed database keeps its checksums. `BaselineEqualsIncrementalTests` holds the two schemas equal, allowing CHECK expressions to differ only in parentheses and casts |
| Applying | `Prism.Studio.Migrator`, a console host, in one transaction for each file, under an advisory lock, recording each in `schema_info` |
| The suite's host | `prism-studio migrate --all` applies, in order, Prism Gateway's, Prism AI Workflow's, Prism-Agents', then Studio's, under one suite-wide advisory lock. Each component's own migrator is called; Studio does not hold their scripts. Prism-RAG's are not among them while the host embeds no Prism-RAG (section 2): Prism-RAG's own migrator image runs them beside its own images (section 7.2). `--allow-insecure-transport` lets the owner's connection run without verified TLS, which Prism-Agents' migrator otherwise refuses; it is for a local or test database |
| A host and its schema | On start, a host reads `schema_info`. A schema older than the build needs is refused with the command to run. A schema newer by a compatible step is accepted, so that hosts can be upgraded one after another |
| Compatible steps | Within a minor version a migration only adds: a table, a nullable column, an index built concurrently. A change that an older host cannot live with waits for the next minor version and is announced |
| The development command | `prism-studio dev publish-plan <file> --workspace <slug> [--app <slug>]` checks a hand-written agent plan against the policy in force, writes it as an artefact and makes it the live entry of an API app, for tests and the first milestone. A workspace it names that does not exist is created as the API creates one, through the lifecycle (L08, section 2): in the state `provisioning`, with the operation `create` and the saga's job, which a host that runs the saga (section 3) carries on to `active`. A test publishes, starts its host, and waits for `GET /provisioning` to answer `active` before it calls the workspace. A profile whose parts reach the planes over HTTP runs the saga in its design and apps parts too (section 2) |
| Roles | The migrator's database role owns the schema. The hosts' role has `SELECT, INSERT, UPDATE, DELETE` on the tables and nothing else, and row-level security is forced for it. `--app-login` creates the hosts' login when it is missing and grants it every component's application role; `--management-login` does the same for Prism-Agents' management login, which reads across tenants for its retention pass and a workspace's deletion and writes nothing. Their passwords come from files named in configuration (`AppPasswordFile`, `ManagementPasswordFile`), never the command line |
| Partitions | The baseline creates the current and the next two months for `messages` and `run_links`. The retention work keeps two months ahead |

## 7. Deployment

### 7.1 Images

| Image | Holds | Roles by default |
|---|---|---|
| `ghcr.io/oss-brewers/prism-studio` | The host, the built web client under `/app/web`, Prism Gateway, Prism AI Workflow and Prism-Agents as libraries | `all` |
| `ghcr.io/oss-brewers/prism-studio-migrator` | The migrator | — |

`./build.ps1 images` builds the web client, publishes the host and the migrator on the build machine (Release, deterministic, the commit recorded), writes the licence, the notice and the third-party notices beside them, sets every file's time to the commit's, and builds each image from that folder alone, copying the published files into a runtime-only base. Nothing is restored or compiled inside an image build: the suite's local feeds are reached through a junction that a build context cannot follow, and restoring inside the build would need the network. The result is reproducible, two builds of one commit giving the same image identifier. The base is ASP.NET Core's chiseled image, pinned by digest: no shell and no package manager, the unprivileged user `app`, every file read-only to it, so that a container runs on a read-only file system with a tmpfs at `/tmp`. The image's health check is the host's own probe of `/health/ready` (`Prism.Studio.Host.dll probe`), since the base has no shell. No secret is in a layer.

The sandbox executor and the parser host are the images of Prism-Agents and Prism-RAG, unchanged. Prism-RAG itself, for a deployment with context layers, is Prism-RAG's own images (section 7.2).

| Secret | Use |
|---|---|
| `owner_password` | PostgreSQL's owner, which the migrator connects as |
| `app_password`, `management_password` | The hosts' login and Prism-Agents' management login, which the migrator creates |
| `pgpass` | The three logins in PostgreSQL's password-file form. Connection strings name it with `Passfile=/run/secrets/pgpass`, since Npgsql reads no password from a file otherwise (it has no `Password_File`) |
| `key_ring_key` | 32 random bytes that encrypt the host's Data Protection key ring in PostgreSQL (`Prism:Studio:Host:KeyRing:KeyFile`; a certificate, `KeyRing:CertificateFile`, may stand in). Production refuses a host with neither. Kept apart from the database's backups and the same for every instance |

`deploy/secrets.ps1` makes them once and each profile's `.env`.

### 7.2 Minimal

One container and PostgreSQL, in `deploy/minimal` (Compose). In outline:

```yaml
services:
  studio:
    image: ghcr.io/oss-brewers/prism-studio:1.0
    environment:
      Prism__Studio__Host__Roles: all
      Prism__Studio__Host__PublicAddress: https://studio.example
      Prism__Studio__Planes__Context__Enabled: "false"       # true in the context overlay
      Prism__Studio__Stores__PostgreSql__ConnectionString: Host=db;Database=prism;Username=prism_app;Passfile=/run/secrets/pgpass
      Prism__Studio__Host__KeyRing__KeyFile: /run/secrets/key_ring_key
    depends_on: { migrate: { condition: service_completed_successfully } }
  migrate:
    image: ghcr.io/oss-brewers/prism-studio-migrator:1.0
    command: ["migrate", "--all", "--app-login", "prism_app", "--management-login", "prism_mgmt"]
  db:
    image: postgres:17-alpine
```

Every container runs read-only, with every capability dropped. The first start writes a one-time bootstrap code to the log, with which the first operator creates their account in the web client or at `POST /api/v1/auth/bootstrap`.

Context layers are an overlay, `compose.context.yaml`. Since the host embeds no Prism-RAG yet (section 2), the overlay runs Prism-RAG's own images beside the host, its migrator and its API, on the same PostgreSQL (with pgvector) in a schema of its own, with Prism-RAG's own settings and key-encryption key. It turns the context plane on and allows the one address `http://prism-rag:8080`, which a workspace binds its context layer to over HTTP; Prism-RAG trusts Studio as an issuer, by its discovery document and keys. Studio's tokens carry Prism-RAG's own permissions in `prism_permission` (L08, section 3.3), the claim Prism-RAG reads by default, so the overlay configures no claim names and no role map on Prism-RAG; the tests of the context packages start Prism-RAG's images with the same settings (`PrismRagHost`). The overlay has been checked with `docker compose config` only, not run in the deployment tests.

### 7.3 Standard and Scale

| | Standard | Scale |
|---|---|---|
| Where | `deploy/standard` (Compose, Caddy as the load balancer) | `deploy/scale` (Kustomize): each role a deployment of its own with a disruption budget and rolling updates; the migrator a job that a host of a new version waits for |
| `design` + `apps` | Two `studio` instances (the roles `design`, `apps`, `scheduler` and `channels`) behind a load balancer. Sticky sessions are not needed: streams resume anywhere | Separate deployments; `apps` scaled on open streams and request rate (the Prometheus adapter), `design` on CPU |
| `runtime` | Two instances, serving the components' APIs to the `studio` instances | Scaled on the age of the oldest pending workflow instance (KEDA) |
| `context` | Prism-RAG's own deployment, reached over HTTP at the address the profile allows (`PRISM_RAG_URL`) | Prism-RAG's own deployment, with its search store |
| `scheduler`, `channels` | In the `studio` instances | One small deployment each, two replicas, leases decide who works |
| Planes | In process within `runtime`; over HTTP from the `studio` instances to `runtime`, with at most 256 calls in flight for each plane | Over HTTP from every other role to `runtime`, which is the single point of egress |
| Artefacts | The PostgreSQL reader | The same; the HTTP reader only for a runtime in a network that may not reach Studio's schema, which then reads a run's identity and records its passages on the apps part's runtime routes (`Prism:Studio:Artefacts:AppsPart`, the apps part listing the runtime's subject in its `RuntimeHosts`) |

A load balancer must not buffer `text/event-stream` responses, and must allow a connection to stay open for as long as a run streams.

The deployment tests run the Minimal and Standard profiles against the images; the Scale profile is rendered and checked, not run.

### 7.4 Upgrade

`deploy/upgrade.ps1` carries out these steps, and the rollback, for the Compose profiles; on Kubernetes the migrator's job of the new version runs first, then the runtime deployment is updated, then the others.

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
