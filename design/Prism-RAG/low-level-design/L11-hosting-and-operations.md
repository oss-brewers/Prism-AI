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
    public IList<IssuerOptions> Issuers { get; } = [];       // Authority, Audience ("prism-rag"), Claims
    public ClaimNames Claims { get; set; } = new();          // Tenant "tenant_id", Subject "sub", Groups "groups", Permissions "prism_permission", Roles "roles"
    public IDictionary<string, string[]> RoleMap { get; } = new Dictionary<string, string[]>();
    public bool KnownTenantsOnly { get; set; }
    public bool AllowApiKeys { get; set; } = true;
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

Host interfaces that are not supplied are reported once at the level Information: "strategy agentic: not supplied", "skill scripts: not supplied", "audit records go to the log", "source principals are not mapped".

## 2. Composition

```csharp
public static IServiceCollection AddPrismRag(this IServiceCollection services, IConfiguration configuration, Action<PrismRagBuilder>? configure = null);

public sealed class PrismRagBuilder
{
    public PrismRagBuilder UsePlugins(Action<PluginLoadOptions>? configure = null);      // compiled-in and dynamic, filtered by the allow-list
    public PrismRagBuilder UseBearerAndKeyAuthentication();                              // the reference host's schemes and PrincipalMiddleware
    public PrismRagBuilder UseAuthorizer<T>() where T : class, IKnowledgeAuthorizer;
    public PrismRagBuilder UsePrincipalDirectory<T>() where T : class, IPrincipalDirectory;
    public PrismRagBuilder UseAuditSink<T>() where T : class, IKnowledgeAuditSink;
    public PrismRagBuilder UseAgenticRetriever<T>() where T : class, IAgenticRetriever;
    public PrismRagBuilder UseSkillScriptRunner<T>() where T : class, ISkillScriptRunner;
}
```

Inside `AddPrismRag`, in this order: options; the infrastructure (the data source with the tenancy interceptor, the outbox, jobs, the plugin host); the nine modules; `GatewayModelResolver` as `IModelResolver`; the three adapters that give Prism Gateway Prism-RAG's secret store, guard and redactor; the default host interfaces; then `configure`.

```csharp
// PrismRag.Api/Program.cs
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();                                        // health, telemetry, problem details
builder.Services.AddPrismGateway(builder.Configuration);             // engine, providers, the PostgreSQL store
builder.Services.AddPrismRag(builder.Configuration, rag => rag.UsePlugins().UseBearerAndKeyAuthentication());
var app = builder.Build();
app.UsePrismRag();                                                   // forwarded headers, trace, database availability, problem details,
                                                                     // rate limits, authentication, PrincipalMiddleware, idempotency
app.MapPrismRag(PrismRagRouteGroups.All);                            // or a subset
app.MapPrismRagMcp("/mcp");
app.Run();
```

`MapPrismRag(groups, authorizationPolicy?)` maps route groups: `Knowledge`, `Ingestion`, `Templates`, `Skills`, `Catalogue`, `Compilation`, `Graph`, `Retrieval`, `Tools`, `Evaluation`, `Memory`, `Sources`, `Access`, `Administration`, `External`. A host that embeds Prism-RAG maps the groups it wants behind its own policy.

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
| `memory.forget_user`, `tenant.erase`, `tenant.export` | Job, queue `ingestion` | On demand | L07, L09 | New, or moved from the platform's workspace jobs |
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

The instruments are those of designs 05, 06 and 09. Their names, units and attributes are a committed list, and `TelemetryNamesTests` compares what the host registers with it. Content is not in any span, log or metric: a question, a passage and an answer appear only as lengths and hashes, unless a tenant's setting and the deployment both allow capture.

## 6. Migrations

| Topic | Rule |
|---|---|
| Until the baseline | Each work package of K0 to K6 adds an ordinary migration on top of the platform's, so that the system runs after every package |
| The baseline | Work package K7.1 replaces the migration set with `0001_baseline` (L02). `PrismRag.Infrastructure.Migrations.Postgres` then holds that and what follows. A development database made before it is recreated, since nothing was released |
| The search store | Collections are ensured by the indexer when first needed. A change of the record schema (the new fields of L03) is an index migration: `prism-rag admin search migrate --schema`, which adds fields where the provider can and rebuilds from stage results where it cannot |
| Applying | `PrismRag.Migrator`: under an advisory lock, each file in a transaction, recorded in `schema_info`. It also upserts the built-in templates and skills (L04, section 7) |
| Hosts | Refuse a schema older than they need, with the command to run. Accept a newer compatible one, for rolling upgrades |
| Roles | The migrator's role owns the schema. `prism_rag_app` has data privileges only, and row-level security is forced for it |
| MySQL | `PrismRag.Infrastructure.Migrations.MySql` and the MySQL branch of `RelationalDialect` are removed in K0.4 |

## 7. Deployment

| Asset | Content | State |
|---|---|---|
| `deploy/compose/minimal` | One service, `PrismRag.Api` with `Prism__Rag__Host__Roles=all`; PostgreSQL with `pgvector`; a migrator run | Changed: no web client, no sandbox |
| `deploy/compose/standard` | API ×2, workers ×2; profiles `layout` (the model pack), `qdrant`, `s3`, `valkey`, `nats`, `observability` | Changed: the profiles `sandbox` and local models go |
| `deploy/kubernetes` | A base (API, ingress, migrator, network policy, settings, an ingestion worker, a background worker), the component `layout`, overlays `local` and `scale` | Changed: the executor is gone from the base |
| Scaling rules | The ingestion worker by the count of ready jobs in the queue `ingestion` (target 20, 1 to 8 replicas); the API by CPU (2 to 10 replicas at 70 %) | Stays |
| Images | `prism-rag` (API and worker, by role), `prism-rag-parser` (the parser host with native libraries), `prism-rag-migrator` | Changed: names |
| Dashboards and alerts | The platform's, cut to knowledge: ingestion, retrieval, sources, compilation, queues, stores | Changed |

```yaml
# deploy/compose/minimal
services:
  rag:
    image: ghcr.io/oss-brewers/prism-rag:1.0
    environment:
      Prism__Rag__Host__Roles: all
      Prism__Rag__Access__Issuers__0__Authority: https://id.example
      Prism__Rag__Plugins__SearchIndex__Provider: search.postgres
      Prism__Rag__Plugins__BlobStore__Provider: storage.filesystem
      Prism__Rag__Plugins__JobQueue__Provider: queue.postgres
      Prism__Gateway__Connections__main__Provider: openai-compatible
      ConnectionStrings__prism: Host=db;Database=prism;Username=prism_rag_app
    volumes: [ "blobs:/var/lib/prism-rag/blobs" ]
    depends_on: { migrate: { condition: service_completed_successfully } }
  migrate:
    image: ghcr.io/oss-brewers/prism-rag-migrator:1.0
  db:
    image: postgres                                  # PostgreSQL 16 or later, with the pgvector extension
```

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
