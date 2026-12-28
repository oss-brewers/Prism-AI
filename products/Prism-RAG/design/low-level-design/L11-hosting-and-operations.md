# L11 — Hosting and Operations

The hosts of the context layer: options, composition, roles and background work, health, telemetry, migrations and deployment. The hosts and most of their machinery are the platform's; this document specifies what they are after the carve-out.

## 1. Options

Bound from configuration under `Prism:Rag:`, validated at start-up. A failure names the key and the fix.

```csharp
public sealed class RagHostOptions                           // Prism:Rag:Host
{
    public HostRoles Roles { get; set; } = HostRoles.All;    // Api, Ingestion, Compilation, Sync, Scheduler
    public IDictionary<string, int> Concurrency { get; } = new Dictionary<string, int>();   // by queue: ingestion 1, memory 2, connectors 5
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class AccessOptions                            // Prism:Rag:Access
{
    public IList<IssuerOptions> Issuers { get; } = [];       // Authority, Audience ("prism-rag"), and Claims: names that override the defaults for that issuer's tokens
    public ClaimNames Claims { get; set; } = new();          // Tenant "tenant_id", Subject "sub", Groups "groups", Permissions "prism_permission", Roles "roles",
                                                             // Role "prism_role" (the platform's claim, still read), Kind "prism_principal_kind"
    public IDictionary<string, string[]> RoleMap { get; } = new Dictionary<string, string[]>();   // over the built-in roles owner, admin, editor, viewer
    public bool KnownTenantsOnly { get; set; }
    public bool AllowApiKeys { get; set; } = true;
    public TimeSpan KeyCacheLifetime { get; set; } = TimeSpan.FromSeconds(60);   // L09, section 2
}

public sealed class RagModelOptions                          // Prism:Rag:Models
{
    public IDictionary<string, string> Features { get; } = new Dictionary<string, string>();   // feature prefix -> model target
    // e.g. "ingestion.extract" -> "route:extraction", "retrieval.grade" -> "route:grading", "answers.generate" -> "default:chat"
}

public sealed class PluginOptions                            // Prism:Rag:Plugins
{
    public IList<string> Allowed { get; } = [];              // plugin ids that may load; empty means the compiled-in set only
    public string? Folder { get; set; }                      // for dynamic plugins
    // and per port: Prism:Rag:Plugins:<Port>:Provider, Prism:Rag:Plugins:<Port>:<id>:*
}

public sealed class LimitDefaults { /* Prism:Rag:Limits: documents, storageBytes, chunks, concurrentIngestion, datasets, memories; request rates */ }
```

Each module keeps its options class under its own section, as today (`Ingestion`, `Knowledge:Uploads`, `Knowledge:TransitionSet`, `Compilation:Scheduler`, `Retrieval`, `Memory`, `ParserHost`, `Http:Outbound`, `Security:ContentScanning`, `Jobs`), with the root changed from `PrismRag:` to `Prism:Rag:`. Two are new: `Templates` (the document size limit, the test rate, the skill token budget) and `Retrieval:Strategies` (defaults and ceilings of each strategy's bounds).

| Start-up validation | Message |
|---|---|
| No `IModelGateway` is registered | "Prism-RAG obtains every model from Prism Gateway. Call `AddPrismGateway` before `AddPrismRag`." |
| No issuer and keys are off | "No way to authenticate a caller: configure `Prism:Rag:Access:Issuers`, or allow API keys." |
| A port has no provider, or names one that is not loaded or not on the allow-list | The port, the provider and the allow-list key |
| A provider lacks a capability that has no fallback | The capability and what needs it |
| The role `ingestion` is on and a parser that the built-in templates name is not loaded | The parser and the templates |
| A feature in `Models:Features` has a target that does not parse | The key |
| The old root `PrismRag:` holds any key | A warning that lists them: nothing reads that root |

Of the access settings, only "no issuer and keys are off" fails start-up today. `AccessOptions.Problems()` lists the other faults of the section, each with its key and fix (an issuer without a name, without an authority or signing key, or without an audience; two issuers of one name; a role map entry that names no permission), but is not yet called at start-up.

Host interfaces that are not supplied are reported once at the level Information: "strategy agentic: not supplied", "skill scripts: not supplied", "audit records go to the log", "source principals are not mapped".

## 2. Composition

The project `src/Server/PrismRag.Server` (package identifier `PrismAI.RAG.Server`) holds the composition. Since C7.3 it can be packed with the engine as its dependencies: the modules, their contracts and the infrastructure are packable, one package for each project, `PrismAI.RAG.<name>` (`PrismAI.RAG.Knowledge`, `PrismAI.RAG.Knowledge.Contracts`, `PrismAI.RAG.Infrastructure` and so on), not the single `PrismAI.RAG` of the sketches (design 01, section 2). The identifiers are given only when `./build.ps1 pack` asks for them (`PrismRagPackageIds`, with a restore of its own), since NuGet records a project reference by its package identifier and an identifier given always would rewrite the lock files.

```csharp
namespace PrismRag.Server;

public static class PrismRagServer
{
    public static IHostApplicationBuilder AddPrismRag(this IHostApplicationBuilder builder, Action<PrismRagBuilder>? configure = null);
    public static WebApplication UsePrismRag(this WebApplication app);
    public static RouteGroupBuilder MapPrismRag(this IEndpointRouteBuilder endpoints, PrismRagRouteGroups groups = PrismRagRouteGroups.All, string? authorizationPolicy = null);
    public static IEndpointRouteBuilder MapPrismRagMcp(this IEndpointRouteBuilder endpoints, string path = "/mcp");
    public static IEndpointRouteBuilder MapPrismRagDescription(this IEndpointRouteBuilder endpoints);     // /openapi/{document}.json and Scalar at /scalar
    public static IServiceCollection AddPrismRagLegacyRoot(this IServiceCollection services);            // /api/v1 answered as /rag/v1: the reference host only
}

public sealed class PrismRagBuilder
{
    public PrismRagBuilder UsePlugins(PluginCatalog? catalog = null);                    // compiled-in and dynamic, filtered by the allow-list
    public PrismRagBuilder UseBearerAndKeyAuthentication();                              // the reference host's schemes and PrincipalMiddleware
    public PrismRagBuilder UseAuthorizer<T>() where T : class, IKnowledgeAuthorizer;
    public PrismRagBuilder UsePrincipalDirectory<T>() where T : class, IPrincipalDirectory;
    public PrismRagBuilder UseAuditSink<T>() where T : class, IKnowledgeAuditSink;
    public PrismRagBuilder UseAgenticRetriever<T>() where T : class, IAgenticRetriever;
    public PrismRagBuilder UseSkillScriptRunner<T>() where T : class, ISkillScriptRunner;
}
```

`AddPrismRag` takes the host's builder, not a service collection and a configuration: the modules read the host's environment as well as its configuration. `UsePlugins` takes a plugin catalogue (the compiled-in set when none is given), where the sketch had an `Action<PluginLoadOptions>`. The five `Use…<T>()` methods replace a host interface's default registration, with the default's lifetime.

Inside `AddPrismRag`, in this order: options and the infrastructure (the data source with the tenancy interceptor, the outbox, jobs, the plugin host); database availability; the Access and Platform modules; the model path through Prism Gateway (`GatewayModelResolver` as `IModelResolver`, and the three adapters that give the gateway Prism-RAG's secret store, guard and redactor); the Knowledge, Ingestion, Retrieval, Compilation, Memory, Templates and Connectors modules; the MCP server; the API conventions (problem details with a trace identifier, `retryable` and a localised title; the description and its transformers); then the choices `configure` made, which replace the defaults.

`UsePrismRag()` adds the request pipeline: the request's language, security headers, forwarded headers, the exception handler, database availability, deprecation headers, CORS, authentication (only when the host called `UseBearerAndKeyAuthentication`, so that a host with its own scheme keeps it), the principal, request limits, the tenant, and authorisation.

```csharp
// PrismRag.Api: ApiHost, a composition of these calls
builder.Configuration.AddDeploymentSettings();
builder.Services.AddPrismRagTelemetry(builder.Configuration);
builder.AddServiceDefaults();                                        // health, telemetry
builder.AddPrismRag(rag => rag.UsePlugins(catalog).UseBearerAndKeyAuthentication());
builder.Services.AddPrismRagLegacyRoot();                            // callers of the releases before still use /api/v1
var app = builder.Build();
app.UsePrismRag();
app.MapDefaultEndpoints();
app.MapPrismRagDescription();
app.MapPrismRag(PrismRagRouteGroups.All);                            // or a subset, behind a policy
app.MapPrismRagMcp();
app.Run();
```

`MapPrismRag(groups, authorizationPolicy?)` maps every route under `/rag/v1` (`EndpointModuleExtensions.ApiRoot`) and serves only the groups given: `Knowledge`, `Ingestion`, `Templates`, `Skills`, `Catalogue`, `Compilation`, `Graph`, `Retrieval`, `Tools`, `Evaluation`, `Memory`, `Sources`, `Access`, `Administration`, `External`. The routes are built once through a `GroupedRouteBuilder`, and a `GroupedEndpointDataSource` filters them by group; `PrismRagRouteGroupRules` assigns a route to a group by its path, and an action segment (`…:{verb}`) takes its resource's group. The policy, when given, is required by every route besides the permission each route asks for. A host that embeds Prism-RAG maps the groups it wants behind its own policy. `RouteGroupTests` holds that a host serving a subset serves only it, behind its policy.

`AddPrismRagLegacyRoot()` adds a start-up filter that rewrites a request under `/api/v1` to `/rag/v1` before routing. Only the reference host adds it; a host that embeds Prism-RAG beside other components serves `/rag/v1` alone.

An in-process caller opens `KnowledgeScope.Begin(principal)` and calls the contracts; a principal that carries only permissions takes its role from them (`RagPermissions.RoleOf`, L09, section 3). `InProcessTests` holds that a retrieval, an answer and a memory write made that way apply the same access as the routes.

In the suite's host, `AddPrismRag` is called once beside the other components, with `UseAgenticRetriever` and `UseSkillScriptRunner` given by `PrismAI.Agents.PrismRag`, `UseAuditSink` by the adapter over Prism-Agents' audit writer, and `UsePrincipalDirectory` by Prism AI Studio.

## 3. Roles and background work

| Role | Hosted services | State |
|---|---|---|
| `api` | The routes; the MCP server; the event relay (a bus subscription that feeds open streams); the outbox dispatcher | Stays |
| `ingestion` | Job workers for the queues `ingestion` and `memory`; the parser host pool | Stays |
| `compilation` | `CompilationScheduler` | Stays |
| `sync` | Job workers for the queue `connectors` | Stays |
| `scheduler` | The leased singletons below | Stays |
| `runs`, `channels` | — | Gone |

| Work | Kind | Period | Does | State |
|---|---|---|---|---|
| `ingestion.run` | Job, queue `ingestion` | On demand | L05 | Changed |
| `ingestion.thumbnail`, `ingestion.search_maintenance`, `knowledge.dataset_purge` | Job, queue `ingestion` | On demand | — | Stays |
| `memory.extract` | Job, queue `memory` | After a write | L07, section 5.1 | Changed |
| `tenant.erase`, `tenant.export` | Job, queue `ingestion` | On demand | L09, section 9 | Changed: were the platform's `platform.*` workspace jobs |
| `memory.forget_user` | Job, queue `ingestion` | On demand, above 10,000 rows | L07, section 5.3 | Open (C7): forgetting a user runs in the request for now |
| `connectors.sync`, `connectors.prune` | Job, queue `connectors` | By schedule | L05, section 8 | Stays |
| The sync scheduler | Lease | 30 s | Enqueues due links | Stays |
| The compilation scheduler | Lease for each dataset and kind | Poll 5 s | L07, section 1.2 | Stays |
| The outbox dispatcher | Per instance, `FOR UPDATE SKIP LOCKED` | On notify, and 1 s | Events to the bus, webhooks and the audit sink | Stays; the audit kind is new |
| The blob collector | Lease | 1 h | Unreferenced content older than 24 h; orphaned stage results | Stays |
| Cache eviction | Lease | 1 d | Cache rows older than 90 days | Stays |
| Retention | Lease | 1 h | Ingestion messages, webhook deliveries, old runs, evaluation runs | Stays |
| Partitions | Lease | 1 d | Next months' partitions of `ingestion_messages`; drops expired ones | Stays |
| Quarantine expiry | Lease | 1 d | Quarantined uploads older than 30 days | Stays |
| Template maintenance | Lease | 1 d | Retired versions that nothing pins, past retention; test blobs older than 15 minutes | New |
| Quota measure | Lease | 10 min | Recounts `quota_usage` from the modules' `IQuotaMeasure` | Stays |

| Rule | Detail |
|---|---|
| A job | Carries the tenant, a deduplication key, and the trace context. The worker opens the tenant's system scope and continues the trace |
| Fairness | The queue leases by turn across fair keys, the tenant. As today |
| Retry | 5 attempts, 5 seconds to 5 minutes, jitter 0.2; then the dead-letter table, listed at `GET /admin/jobs` |
| Shutdown | Stop leasing; cancel what runs after the grace period; release leases without counting an attempt |

## 4. Health

| Endpoint | Checks |
|---|---|
| `/health/live` | The process |
| `/health/ready` | PostgreSQL reachable and its schema version supported; the search provider, the blob store and the queue answer; required plugins loaded; for the role `ingestion`, the parser host pool has a ready child. The readiness of Prism Gateway's providers is not part of it |
| `GET /admin/status` | Each store with latency; queue depth and oldest age by queue; dead letters; the compile backlog by kind; the parser pool; the schema version; the plugin list with versions and contract versions; which host interfaces are supplied; the catalogue's entity tag |

Readiness reflects required dependencies only (the suite contract). A host is ready within 30 seconds of start (kept, NFR-PORT-009).

## 5. Telemetry

```csharp
public static class RagTelemetry
{
    public const string ServiceName = "prism-rag";
    public static readonly ActivitySource Retrieval = new("Prism.Rag.Retrieval"), Ingestion = new("Prism.Rag.Ingestion"),
        Compilation = new("Prism.Rag.Compilation"), Templates = new("Prism.Rag.Templates"), Memory = new("Prism.Rag.Memory"), Connectors = new("Prism.Rag.Connectors");
    public static readonly Meter Meter = new("Prism.Rag");
}
```

| Span | Under | Attributes |
|---|---|---|
| `rag.retrieve` | The request | `prism.tenant.id`, strategy, template identity, dataset count, result count, completeness |
| `rag.pipeline` | `rag.retrieve`, once for each run of the pipeline | The query's hash (never the query), candidates |
| `rag.pipeline.step` | `rag.pipeline` | The step's id, duration, candidates |
| `rag.strategy.round` | `rag.retrieve` | Round, decision, graded count |
| `rag.answer` | The request | Sources used, citations, unsupported count |
| `rag.ingestion.run` | The job | `prism.tenant.id`, `prism.run.id` (the ingestion run), trigger, template identity |
| `rag.ingestion.stage` | `rag.ingestion.run` | Stage, plugin, skipped, counters |
| `rag.extract` | `rag.ingestion.stage` | Template, units, function calls, invalid results |
| `rag.compile.run` | The scheduler | Dataset, kind, plan sizes |
| `rag.sync.run` | The job | Link, connector, items |

Model calls are spans of Prism Gateway, under whichever of these made the call, with the feature as an attribute. Search and blob calls are spans of their providers.

`prism.run.id` carries the caller's run where the request has one: a caller sends it in the header `X-Prism-Run-Id` (and the session in `X-Prism-Session-Id`), and Prism-RAG puts both on its spans and passes them to Prism Gateway as tags, so that an agent's run shows the retrievals and model calls made for it.

The instruments are those of designs 05, 06 and 09, with three added in C7.3 for the dashboards: `prism.rag.retrieval.corrections` (`{round}`, the corrective strategy's rounds that searched a rewritten query again), `prism.rag.retrieval.grades` (`{passage}`, by `grade`) and `prism.rag.answers.unsupported` (`{sentence}`, removed by the answer check). There are no instruments for extraction units or communities, so no dashboard shows them. Their names, units and attributes are a committed list, and `TelemetryNamesTests` compares what the host registers with it. Content is not in any span, log or metric: a question, a passage and an answer appear only as lengths and hashes, unless a tenant's setting and the deployment both allow capture.

## 6. Migrations

| Topic | Rule |
|---|---|
| Until the baseline | Each work package of C0 to C6 added an ordinary migration on top of the platform's, so that the system ran after every package |
| The baseline | C7.1 replaced the 137 migration files with one migration `Baseline` for each of the ten contexts (L02, section 1.1). `PrismRag.Infrastructure.Migrations.Postgres` holds them and what follows. A database made before them is refused by the migrator, which says to recreate it and bring the data across with the import tool (`PreBaselineDatabaseTests`) |
| The search store | Collections are ensured by the indexer when first needed. A change of the record schema (the new fields of L03) is an index migration: `prism-rag admin search migrate --schema`, which adds fields where the provider can and otherwise rebuilds each collection from its own records under its name, as a resumable operation run with ingestion stopped (L03, section 3) |
| Applying | `PrismRag.Migrator`: under an advisory lock, each file in a transaction, recorded in `schema_info`. Built-in templates and skills are not upserted: they are resolved from the embedded files (L04, section 7) |
| Hosts | Refuse a schema older than they need, with the command to run. Accept a newer compatible one, for rolling upgrades |
| Roles | The migrator's role owns the schema. The application's role, `prism_rag_app` since C7.1, has data privileges only, and row-level security is forced for it; Prism Gateway refuses a role that can bypass row-level security. The Infrastructure baseline creates it; the hosts connect as the owner login (`prism_rag_owner` in the deployment assets, which the backups use too) and take the role on every connection (L02, section 2) |
| Schema versions | 1.0 from the baseline of C7.1. Before it: 2.0 (C6.1, the tenant as a string), 3.0 (C6.2, subjects as text), 3.1 (C6.4, the end-user index). A major step means a host of the previous major refuses the database |
| The first key | `PrismRag.Migrator --bootstrap <tenant>`, or `prism-rag admin bootstrap`, makes a tenant's first API key against the database and prints it once (L09, section 2) |
| MySQL | `PrismRag.Infrastructure.Migrations.MySql` and the MySQL branch of `RelationalDialect` are removed in K0.4 |

## 7. Deployment

| Asset | Content | State |
|---|---|---|
| `deploy/compose/minimal` | One application service, `prismrag` (the image `prism-rag` with `Prism__Rag__Host__Roles=all`); PostgreSQL with `pgvector`; a migrator run; `volumes-init`, which gives the non-root user of the images the named volumes once; Prism Gateway's connections in an optional `models.env` | Changed: no web client, no sandbox (C7.3) |
| `deploy/compose/standard` | `api` (roles `api`) and `worker` (the image `prism-rag-parser`, roles `ingestion,compilation,sync,scheduler`, replicas by `PRISM_RAG_WORKER_REPLICAS`); profiles `layout` (the model pack, through `prism-rag-cli`), `qdrant`, `s3`, `valkey`, `nats`, `observability` | Changed: the profiles `sandbox` and local models go; no mail catcher in the development profile (C7.3) |
| `deploy/kubernetes` | A base (API, ingress, migrator, network policy, settings, an ingestion worker and a background worker, both on `prism-rag-parser`), the component `layout`, overlays `local` and `scale` | Changed: the executor is gone from the base |
| Scaling rules | The ingestion worker by the count of ready jobs in the queue `ingestion` (target 20, 1 to 8 replicas); the API by CPU (2 to 10 replicas at 70 %) | Stays |
| Images | Under `ghcr.io/oss-brewers`, made by the target `images`: `prism-rag` (the API host, which takes every background role as well when given them, as in Minimal), `prism-rag-parser` (the worker host: the background roles, with the parser host and its native libraries; both worker groups use it), `prism-rag-migrator`, and `prism-rag-cli` (the tool, for the one-off jobs of the layout profile). The base image is pinned by digest: `mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled-extra` (`ContainerBaseImage` in `Directory.Build.props`), since the runtime of .NET 11 is published on Ubuntu 26.04 (resolute) and no noble image of it exists | Changed in C7.3: names; the worker on the parser image |
| Dashboards and alerts | The platform's, cut to knowledge: requests, queues, ingestion (with extraction and the compile stage), retrieval (with corrective rounds, grades and unsupported sentences), sources (in place of runs), models; two alerts added | Changed in C7.3 |
| Local orchestration | No application host: the Aspire hosting packages are not pinned or locked (open, for the owner) | Open |

```yaml
# deploy/compose/minimal (abridged)
services:
  postgres:
    image: ${POSTGRES_IMAGE:-pgvector/pgvector:pg17}     # PostgreSQL 16 or later, with the pgvector extension
    environment: { POSTGRES_DB: prismrag, POSTGRES_USER: prism_rag_owner, POSTGRES_PASSWORD_FILE: /run/secrets/postgres_password }
  volumes-init:                                       # chown of the named volumes to the images' user, once; no network
    image: ${BUSYBOX_IMAGE:-busybox:1.37}
  migrator:
    image: ${PRISM_RAG_IMAGE_PREFIX:-ghcr.io/oss-brewers}/prism-rag-migrator:${PRISM_RAG_VERSION}
    environment: &prismrag-db
      Prism__Rag__Database__Host: postgres
      Prism__Rag__Database__Name: prismrag
      Prism__Rag__Database__OwnerUser: prism_rag_owner
      Prism__Rag__Database__PasswordFile: /run/secrets/postgres_password
  prismrag:
    image: ${PRISM_RAG_IMAGE_PREFIX:-ghcr.io/oss-brewers}/prism-rag:${PRISM_RAG_VERSION}
    depends_on: { migrator: { condition: service_completed_successfully }, volumes-init: { condition: service_completed_successfully } }
    env_file: [ { path: ./models.env, required: false } ]  # Prism Gateway's connections (Prism__Gateway__…)
    environment:
      <<: *prismrag-db
      Prism__Rag__Host__Roles: all
      Prism__Rag__Plugins__SearchIndex__Provider: postgres
      Prism__Rag__Plugins__JobQueue__Provider: postgres
      Prism__Rag__Plugins__BlobStore__Provider: filesystem
      Prism__Rag__Access__Issuers__0__Authority: ${PRISM_RAG_ISSUER_AUTHORITY:-}
    volumes: [ "blobs:/var/lib/prismrag/blobs", "models:/var/lib/prismrag/models" ]
```

The hosts connect as the owner login and take the role `prism_rag_app` on every connection, which the migrator creates. A gateway connection's API key cannot yet be given as a file (`Prism:Gateway:Secrets` is never read; open, C7.3).

The Minimal profile has no parser host container: the API host starts parser children itself. Layout analysis needs the model pack, installed once by `prism-rag admin models install`.

## 8. Upgrade, backup, capacity

| Task | Procedure |
|---|---|
| Upgrade | Run the migrator. Replace workers, then API hosts. Within a minor version the two may run mixed: a worker of the new version reads stage results and templates written by the old, since both are addressed by content |
| A template format change | A new minor format is read by old hosts with unknown properties kept and ignored. A host never rewrites a published version |
| Back up | PostgreSQL and the blob store at one point in time. With PostgreSQL as the search store, that is everything |
| Restore with a specialised search store | Restore PostgreSQL and blobs, then `prism-rag admin search rebuild`: every record is rebuilt from stage results, without parsing or model calls, save embeddings that are no longer in the cache |
| Recovery objectives | Recovery point 15 minutes, recovery time 2 hours (kept) |

| Quantity | Sizing rule |
|---|---|
| The search store on PostgreSQL | About 5 million chunks at 1,024 dimensions before a specialised store is advised (kept, NFR-SCALE-004). Entity and community records add a few per cent |
| Stage results | Roughly the size of the extracted text, compressed, for each generation kept. Old generations' results are deleted after the switch |
| The embedding cache | One row for each distinct text and model: 4 bytes a dimension. Evicted after 90 days |
| Workers | One ingestion run at a time for a process by default. Layout analysis is the heavy stage: 2 pages in parallel on 8 cores |
| Model spend of ingestion | Dominated by embedding, then by enrichment and extraction where a template has them. Each is visible by feature in Prism Gateway's ledger, and bounded for a run by the template's token budget |
| Communities | One report call for each changed community. `maxReports` bounds a run; the rest wait for later runs |
