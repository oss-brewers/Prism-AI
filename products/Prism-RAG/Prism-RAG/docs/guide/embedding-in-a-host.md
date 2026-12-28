# Embedding Prism-RAG in a host

**Level:** Advanced · **Status:** Built (C6.6: the server project `src/Server/PrismRag.Server`). Its package `PrismAI.RAG.Server` cannot be packed yet, because the modules and the infrastructure it references have no packages of their own (open until C7.3 or C7.5, before C7.6 packs it); until then a host references the project

## In short

Prism-RAG's reference API host is four calls on an ASP.NET Core application. Any other ASP.NET Core application can make the same calls and carry Prism-RAG inside it: the same engine, modules, routes and MCP server, with the host's own authentication, authorisation policy, audit sink and, if it has agents, its own agentic retriever. This is how the suite's host carries Prism-RAG beside the other components, and how an application that wants a knowledge layer without a second service can have one.

```csharp
using PrismRag.Server;

var builder = WebApplication.CreateBuilder(args);
builder.AddPrismRag(rag => rag.UsePlugins().UseBearerAndKeyAuthentication());

var app = builder.Build();
app.UsePrismRag();
app.MapPrismRag();            // every route group, under /rag/v1
app.MapPrismRagMcp();         // the MCP server at /mcp
app.MapPrismRagDescription(); // /openapi/v1.json and /scalar
app.Run();
```

## What a host needs

| Need | Why |
|---|---|
| .NET 11 and ASP.NET Core | `AddPrismRag` extends `IHostApplicationBuilder`; `UsePrismRag` a `WebApplication` |
| PostgreSQL 16 or later with `pgvector`, migrated by `PrismRag.Migrator` | The relational store, and by default the search store, the queue and the leases. Hosts refuse a schema older than they need, with the command to run |
| A model connection for Prism Gateway | `AddPrismRag` registers Prism Gateway in process with its PostgreSQL stores; the host names its connections and defaults under `Prism:Gateway` ([Models through Prism Gateway](models-through-prism-gateway.md)) |
| Settings under `Prism:Rag:` | The database, the plugins of each port, the access settings ([Configuration](../operate/configuration.md)) |
| A reference to `PrismRag.Server` | The project today; the package `PrismAI.RAG.Server` once it can be packed |

## The calls

### `AddPrismRag(configure)`

Registers, in this order: options and the infrastructure (the data source with the tenancy interceptor, the outbox, jobs, the plugin host); database availability; the Access and Platform modules; the model path through Prism Gateway, with Prism-RAG's secret store, outbound guard and redactor given to the gateway; the Knowledge, Ingestion, Retrieval, Compilation, Memory, Templates and Connectors modules; the MCP server; the API conventions (problem documents with a code, `retryable`, a trace id and a localised title; the OpenAPI description). Then it applies what `configure` chose on the `PrismRagBuilder`:

| `PrismRagBuilder` | Does |
|---|---|
| `UsePlugins(PluginCatalog? catalog = null)` | Loads the compiled-in plugins of the catalogue given, or of the entry assembly, filtered by the allow-list (`Prism:Rag:Plugins`) |
| `UseBearerAndKeyAuthentication()` | Authenticates callers with Prism-RAG's own schemes: bearer tokens of the issuers under `Prism:Rag:Access:Issuers`, and `prk_` API keys. Leave it out when the host authenticates |
| `UseAuthorizer<T>()` | Decides permissions with the host's `IKnowledgeAuthorizer` in place of Prism-RAG's grants |
| `UsePrincipalDirectory<T>()` | Maps the principals a source names (a SharePoint group, a mailbox) to the identity provider's subjects and groups, with the host's `IPrincipalDirectory` |
| `UseAuditSink<T>()` | Sends audit records to the host's `IKnowledgeAuditSink` in place of the log |
| `UseAgenticRetriever<T>()` | Makes the `agentic` strategy available, run by the host's `IAgenticRetriever` |
| `UseSkillScriptRunner<T>()` | Lets templates use skills' scripts, run by the host's `ISkillScriptRunner` |

Each `Use…<T>()` replaces the default registration of its interface, with the default's lifetime. The defaults: the grants and roles of the Access module, a directory that passes a source's names through, audit to the log, no agentic retriever (the strategy is refused with the reason), no script runner (a template that uses a script is refused at validation). A host interface that is not supplied is reported once at start-up. [Host interfaces](../extending/host-interfaces.md) describes each contract.

### `UsePrismRag()`

Adds the request pipeline: the request's language, security headers, forwarded headers (when configured), the exception handler, database availability (a request that needs a database that does not answer ends with `503 database.unavailable` within seconds), deprecation headers, CORS, authentication (only when the host called `UseBearerAndKeyAuthentication`), the principal, request limits, the tenant and authorisation.

A host with an authentication of its own runs it before this pipeline. The principal step then reads the authenticated user: a credential that names no tenant or no subject is refused, as is an unknown tenant where only known tenants are admitted, or a suspended one. The claim names are set under `Prism:Rag:Access:Claims` (by default `tenant_id`, `sub`, `groups`, `prism_permission`, `roles`).

### `MapPrismRag(groups, authorizationPolicy)`

Maps Prism-RAG's routes under `/rag/v1` and serves only the groups given. When a policy is given, every route also needs it, besides the permission the route asks for.

| `PrismRagRouteGroups` | Routes |
|---|---|
| `Knowledge` | Datasets, documents, chunks, files, folders, tags, metadata and navigation |
| `Ingestion` | Uploads, parsing and ingestion runs, and their events |
| `Templates` | Templates and a dataset's template pins |
| `Skills` | Skills |
| `Catalogue` | The catalogue of components, templates, strategies and profiles |
| `Compilation` | Compilation templates and a dataset's compiled artifacts |
| `Graph` | A dataset's graph: entities, communities and neighbours |
| `Retrieval` | Retrieval, answers and citations |
| `Tools` | The retrieval tools as routes |
| `Evaluation` | Evaluation sets and runs |
| `Memory` | Memories |
| `Sources` | Data sources, their links and runs, and connectors |
| `Access` | Keys, grants and the caller (`whoami`) |
| `Administration` | Operators' routes, operations, the system, webhooks and quarantined uploads |
| `External` | The external retrieval API |
| `All` | Every group (the default) |

A route belongs to a group by its path: its first segment (`/datasets`, `/templates`, `/retrieval`, …), or, under `/datasets/{id}/`, the sub-resource (`grants` is `Access`, `templates` is `Templates`, `graph` is `Graph`, `uploads` and `ingestion-runs` are `Ingestion`, …); an action (`…:verb`) takes its resource's group. `PrismRagRouteGroupRules.Of(pattern)` answers it, and `RouteGroupTests` hold that a host serving a subset serves only it, behind its policy.

A host that gives its users a read-only knowledge base, behind its own sign-in:

```csharp
builder.Services.AddAuthentication().AddJwtBearer();               // the host's own scheme
builder.Services.AddAuthorization(options => options.AddPolicy("staff", policy => policy.RequireClaim("staff")));
builder.AddPrismRag(rag => rag
    .UsePlugins()
    .UseAuditSink<HostAuditSink>()
    .UsePrincipalDirectory<HostDirectory>());

var app = builder.Build();
app.UseAuthentication();
app.UsePrismRag();
app.MapPrismRag(PrismRagRouteGroups.Knowledge | PrismRagRouteGroups.Retrieval | PrismRagRouteGroups.Tools, authorizationPolicy: "staff");
app.MapPrismRagMcp();
app.Run();
```

### `MapPrismRagMcp(path)`

Maps the MCP server at `/mcp`, or the path given, when `Prism:Rag:Mcp:Enabled` is true (the default). It is stateless Streamable HTTP; each tool runs in the request that called it, under the caller's credential, tenant and access, and needs the key scope `datasets:read`. See [Tools and the MCP server](tools-and-mcp.md).

### `MapPrismRagDescription()`

Maps the OpenAPI description at `/openapi/v1.json` and its reference pages (Scalar) at `/scalar`.

### `AddPrismRagLegacyRoot()`

Answers `/api/v1`, the root of the platform's releases, as `/rag/v1`, by rewriting the path before routing. Only the reference API host adds it, for callers that still use the old root; a host that embeds Prism-RAG beside other components serves `/rag/v1` alone.

## The reference API host

`src/Hosts/PrismRag.Api` is these calls, with the service defaults (health at `/health/live` and `/health/ready`, telemetry) and the deployment's settings files:

```csharp
builder.Configuration.AddDeploymentSettings();
builder.Services.AddPrismRagTelemetry(builder.Configuration);
builder.AddServiceDefaults();
builder.AddPrismRag(rag => rag.UsePlugins(catalog).UseBearerAndKeyAuthentication());
builder.Services.AddPrismRagLegacyRoot();
var app = builder.Build();
app.UsePrismRag();
app.MapDefaultEndpoints();
app.MapPrismRagDescription();
app.MapPrismRag(PrismRagRouteGroups.All);
app.MapPrismRagMcp();
app.Run();
```

Background work (ingestion, compilation, sync, scheduling) runs in the same process when the host's roles include it (`Prism:Rag:Host:Roles`, all of them by default), or in `PrismRag.Worker` processes beside it. See [Deployment profiles](../operate/deployment-profiles.md).

## Calling Prism-RAG in process

A host that carries Prism-RAG can call its contracts directly, without HTTP. It opens a knowledge scope for the caller, and every call inside it applies the same access as a route would:

```csharp
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

var principal = new KnowledgePrincipal(new TenantId("acme"), "dana@example.org", PrincipalKind.User)
{
    Groups = ["legal"],
    Permissions = new HashSet<string> { RagPermissions.KnowledgeRead },
};

using (KnowledgeScope.Begin(principal))
{
    var retrieval = services.GetRequiredService<IRetrievalService>();
    var found = await retrieval.RetrieveAsync(new RetrievalRequest("What is the notice period?", [datasetId]), cancellationToken);
}
```

A principal that carries only permissions takes the role they amount to. `InProcessTests` hold that a retrieval, an answer and a memory write made this way apply the same access as the routes.

## In the suite's host

The suite's host calls `AddPrismRag` once beside the other components. Prism-Agents supplies `UseAgenticRetriever` and `UseSkillScriptRunner` (its agents and its sandbox), an adapter over its audit writer supplies `UseAuditSink`, and Prism AI Studio supplies `UsePrincipalDirectory`. Prism-RAG references none of them: the interfaces are its own, and an architecture test holds that no Prism-RAG package references Microsoft Agent Framework, Prism-Agents or Prism AI Workflow.

## Related

- [Host interfaces](../extending/host-interfaces.md) · [Access and API keys](access-and-api-keys.md) · [Tools and the MCP server](tools-and-mcp.md) · [Configuration](../operate/configuration.md) · [API reference](../reference/api.md)
- Low-level design: [L11, section 2](../../../design/low-level-design/L11-hosting-and-operations.md)
