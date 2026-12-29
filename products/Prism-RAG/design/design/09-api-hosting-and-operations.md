# 09 — API, Hosting and Operations

The interfaces of Prism-RAG, the hosts that serve them, and how a deployment is run. The API conventions and the hosts are the platform's (its design 07 (`docs/design/07-api-security-operations.md` of the platform, at the tag `prism-rag-platform-fixed-point`)); the surface shrinks to knowledge and gains the routes of templates, strategies and answers.

## 1. Interfaces

| Interface | For | State |
|---|---|---|
| The REST API, `/rag/v1` (the suite's API conventions; `/api/v1` is answered as an alias for one major version by the reference API host only) | Everything | Changed |
| The MCP server, `/mcp` | Agents that speak the protocol | Changed: more tools |
| In process | A host that embeds Prism-RAG: the same contracts, without HTTP | Changed: published as `PrismAI.RAG.Abstractions` |
| `PrismAI.RAG.Client`, and TypeScript and Python clients | Code | Changed: generated for the whole API |
| `prism-rag` | People and scripts | Changed |
| The external retrieval route | Third-party LLM application platforms that expect a knowledge source of a fixed shape | Stays |
| Outbound webhooks | Systems that react to events | Stays |
| The OpenAI-compatible API, the web client, embed pages, channel hooks, agent webhooks | — | Leave |

## 2. API conventions

Unchanged: resource-oriented routes; RFC 9457 problem details with a stable code; cursor pagination; idempotency keys on writes; entity tags for concurrency; `202` with an operation resource for long work; server-sent events with resumption by last event id; a deprecation header and 12 months' notice.

| Changed | How |
|---|---|
| The tenant | Not in the path. It is the credential's. The platform's `workspaces/{id}` routes are gone |
| The base path | `/rag/v1` for every route group (AR-1). The reference host also answers `/api/v1`, rewritten to `/rag/v1` before routing (`AddPrismRagLegacyRoot`); a host that embeds Prism-RAG does not |
| Errors | Gain `retryable`, on every problem: true for 408, 429, 502, 503 and 504 unless the error says otherwise. A model refusal carries Prism Gateway's code (`model.*`, `quota.*`, `gateway.*`) and its `retryable` unchanged. Authentication and tenancy keep the `access.*` codes: the suite's shared codes (AR-5, `auth.*`) are not adopted, an open decision for the owner and the suite |
| The description | Covers every route (188 paths at C6.6), is published with each release, and is the contract a consumer pins (RAG-API-2). `ApiCompatibilityTests` compares each build with the last released description and the MCP tool list; the comparison starts with the first release |
| The reference | A [Scalar](https://github.com/scalar/scalar) reference at `/scalar` over the description at `/openapi/v1.json`, both mapped by `MapPrismRagDescription()` ([API surface report](../../../../design/design-changes/prism-suite-api-surface.md), section 9; AR-2, AR-3). Every operation declares its security scheme and carries a summary. In Prism AI Studio's host the description is shown in Studio's reference, at the forwarder's address |

## 3. Routes

*New* routes are marked. Everything else exists.

| Group | Routes |
|---|---|
| Datasets | `datasets` (CRUD); under one: `stats`, `tags`, `metadata`, `metadata/fields`, `embedding-model:check`, `reembed`, `templates` (the ordered pins; changed), `documents:reapply` (changed) |
| Documents | `datasets/{id}/documents` (list, upload, batch), `documents:parse`, `:cancel`, `:retry`; one document: `content`, `parsed`, `thumbnail`, `chunks`, `chunks:batch`, `access` |
| Files | `files`, `folders`, `uploads`, `uploads/quarantine`, `files:import`, `:move`, `:delete`, `:link` |
| Ingestion | `ingestion-runs`, `datasets/{id}/ingestion-runs`, `datasets/{id}/events` (stream) |
| Templates (new) | `templates` (CRUD of drafts; `?kind=`), `templates/{name}/versions`, `templates/{name}:publish`, `:retire`, `templates:validate`, `templates:test`, `templates:export`, `templates:import` |
| Skills (new) | `skills` (list, search), `skills/{name}/versions`, `skills/{name}/versions/{version}`, `…/files/{path}` |
| Catalogue | `catalog/parsers`, `/templates` (exist); `/chunkers`, `/enrichers`, `/compilers`, `/functions`, `/strategies`, `/capabilities` (new) |
| Compilation | `datasets/{id}/compilation/status`, `artifacts`, `artifacts:regenerate`, `navigation`, `navigation/{node}/children`, `documents/{doc}/structure`, `documents/{doc}/claims` |
| Graph | `datasets/{id}/artifacts/graph` (exists); `datasets/{id}/graph/entities`, `/entities/{key}/neighbours`, `/communities`, `/community?key=` (C5.6; the key holds slashes) |
| Retrieval | `retrieval` (changed: template and strategy), `retrieval/comparison`; `answers` (new, stream), `citations:attribute` (new) |
| Tools (new as routes) | `tools/grep-chunks`, `tools/search-keyword-chunks`, `tools/search-semantic-chunks`, `tools/read-chunks`, `tools/search-metadata`, `tools/navigate-tree`, `tools/navigate-structure`, `tools/graph-neighbours` |
| Evaluation | `datasets/{id}/evaluation-sets`, `…/runs`, `…/comparison`, `saved-queries` |
| Memory | `memories` (CRUD), `…/messages`, `…/items`, `…/items/search`, `…/items/{id}/forget`; `memories/users/{subject}` (new: `DELETE`) |
| Sources | `connectors`, `data-sources` (`:test`, `:pause`, `:resume`, `oauth/start`, `links`, `links/{id}/runs`, `:confirm-prune`), `oauth`, `datasets/{id}/data-sources` |
| Access (new) | `api-keys`, `grants`, `whoami` |
| Administration | `admin/tenants/{tenant}` (name, state and own domains, limits, retention, `:erase`, `:export` and its exports; changed), `admin/deletion-check`, `admin/search` (`migrate`, `verify`, `rebuild`), `admin/storage`, `admin/jobs` (dead letters), `admin/plugins`, `admin/status`, `webhook-subscriptions`, `operations` |
| External | `external/retrieval`, `external/retrieval/health` |
| Health | `/health/live`, `/health/ready` |

`PrismRag.Server` maps the fifteen groups of [L11](../low-level-design/L11-hosting-and-operations.md), section 2, with `MapPrismRag(groups, authorizationPolicy)`, so that a host exposes what it chooses: Prism AI Studio's host maps everything but administration behind its own authorisation, and forwards to it. A route belongs to a group by its path, and an action (`…:{verb}`) to its resource's group.

## 4. The MCP server

Streamable HTTP at `/mcp`, authenticated as the REST API is, by a token or a key.

| Tool | State |
|---|---|
| `list_datasets`, `list_documents`, `retrieve`, `read_chunks`, `search_metadata` | Stay |
| `answer` | New: the answer operation, with citations in the structured result |
| `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `navigate_tree`, `navigate_structure`, `graph_neighbours` | New as MCP tools |
| `search_memory`, `write_memory` | New as MCP tools |
| `list_skills`, `read_skill` | New |

A tool's description says what it returns and that its content is reference material. Every tool is read-only except `write_memory`, which the server offers only to a credential with the permission, and marks as not read-only in its annotations.

## 5. In process

A host that embeds Prism-RAG calls the contracts directly: `IRetrievalService`, `IAnswerService`, `ICitationService`, `IMemoryService`, `IChunkReader`, `INavigationService`, `ITemplateService`, `ISkillLibrary`. It sets the ambient principal first, with `KnowledgeScope.Begin(principal)`, and the same authorisation and access filter run as for a request; a principal that carries only permissions takes the role they map to. `InProcessTests` holds it for a retrieval, an answer and a memory write.

`PrismAI.Agents.PrismRag` uses this path when it finds the contracts registered, and the client otherwise (the suite's condition CTX-13).

## 6. The command line

`prism-rag`, over the client, on `/rag/v1`.

| Group | Commands |
|---|---|
| `dataset` | `list`, `create`, `show`, `delete`, `upload`, `parse`, `reapply`, `templates set` |
| `source` | `list`, `create`, `test`, `link`, `sync`, `prune` |
| `template` | `list`, `validate`, `test`, `publish`, `retire`, `export`, `import`, `diff` |
| `skill` | `list`, `push` (a folder), `show`, `pull` |
| `search` | `retrieve`, `answer`, `compare` |
| `eval` | `run`, `compare`, `baseline` |
| `admin` | `bootstrap`, `status`, `tenants`, `search migrate` (with `--schema`, C7.2), `search verify`, `search rebuild`, `models install`, `jobs`, `erase`, `export` |
| `key` | `create`, `list`, `revoke` |

Gone: `auth`, `workspace`, `provider`, `model`, `agent`, `assistant`, `completion`. A template and a skill are files a person keeps in version control and pushes with this tool; that is the workflow the product is designed around when there is no Studio.

## 7. Hosts

| Host | Roles | State |
|---|---|---|
| `PrismRag.Api` | `api`, and any worker role | Changed: serves no page |
| `PrismRag.Worker` | `ingestion`, `compilation`, `sync`, `scheduler` | Changed: `runs` and `channels` are gone |
| `PrismRag.ParserHost` | — | Stays |
| `PrismRag.Migrator` | — | Stays |

| Role | Runs |
|---|---|
| `api` | The routes, the MCP server, the event streams |
| `ingestion` | The ingestion worker and the stage runner; the queues `ingestion` and `memory` |
| `compilation` | The compilation scheduler |
| `sync` | The queue `connectors` |
| `scheduler` | Leased singletons: the sync scheduler, the blob collector, cache eviction, retention, partitions, quarantine expiry |

Composition, in the reference host:

```csharp
builder.AddPrismRag(rag => rag
    .UsePlugins(catalog)                                            // by configuration and the allow-list
    .UseBearerAndKeyAuthentication());                              // the reference host's
builder.Services.AddPrismRagLegacyRoot();                           // /api/v1 as an alias: the reference host only
var app = builder.Build();
app.UsePrismRag();
app.MapPrismRagDescription();                                       // /openapi/v1.json and /scalar
app.MapPrismRag(PrismRagRouteGroups.All);
app.MapPrismRagMcp();                                               // /mcp
```

`AddPrismRag` takes the host's builder (`IHostApplicationBuilder`), since the modules read the host's environment, and registers the model path through Prism Gateway with the modules. `PrismRag.Server` (package `PrismAI.RAG.Server`) holds these calls, and the API host is a composition of them; the package is not packable until the modules and the infrastructure have packages (C7). [L11](../low-level-design/L11-hosting-and-operations.md), section 2, gives the signatures.

In the suite's host, `AddPrismRag` is called beside the other components, Prism Gateway is registered once, and Prism-Agents' package registers `IAgenticRetriever` and `ISkillScriptRunner`.

## 8. Deployment

| Profile | Shape | State |
|---|---|---|
| Minimal | One container, `PrismRag.Api` with `Roles = all`, and PostgreSQL | Stays |
| Standard | API ×2, workers ×2, PostgreSQL; optional profiles for the layout model pack, a search store, object storage, a cache, a broker, observability | Changed: the `sandbox` and local-model profiles go to the products that own them |
| Scale | Kustomize: a base (API, ingress, migrator, network policy, settings, ingestion worker, background worker), a component for the layout pack, overlays for a production cluster and for one machine. The ingestion worker scales on the number of ready jobs in the queue | Stays |

These are Prism-RAG's own assets for use alone. In the suite's deployment assets, Prism-RAG is the `context` role of Prism AI Studio's host, or a deployment of its own that Studio reaches over HTTP.

## 9. Operations

| Task | How |
|---|---|
| Install | The profile's assets. The migrator runs first; the first API key is created by `prism-rag admin bootstrap`, which prints it once |
| Upgrade | The migrator of the new version, then the hosts. A host refuses a schema it does not support. Within a minor version a rolling upgrade works |
| Back up and restore | PostgreSQL and the blob store at one point in time. With a specialised search store, either its own backup or `search rebuild` from stage results after a restore |
| Scale | Add API instances for requests and workers for queues. Any worker can take any job |
| Move the search store | `admin search migrate`, which copies, verifies and switches, and resumes if interrupted |
| A new record schema | `admin search migrate --schema`, with ingestion stopped: the operation `search.migrate_schema` adds fields in place or rebuilds each collection from its own records, and resumes if interrupted |
| Change an embedding model | `datasets/{id}/reembed`: a new collection of the model's dimension is filled, and the dataset switches when it is complete |
| A stuck document | Its run's log and stage rows; a retry resumes at the failed stage |
| A dead job | `admin jobs`: list, retry, discard |
| Offboard a tenant | `admin/tenants/{tenant}:erase` |

## 10. Health and readiness

| Endpoint | Meaning |
|---|---|
| `/health/live` | The process runs |
| `/health/ready` | PostgreSQL answers and its schema is supported; the search store, the blob store and the queue answer; every plugin the configuration requires is loaded. Prism Gateway being unable to reach a provider does not make Prism-RAG unready: retrieval without model steps still works |
| `GET /admin/status` | For people: each store's health, queue depths and ages, the parser host pool, the backlog, which host interfaces are supplied, the plugin list with versions |

## 11. Telemetry

| Topic | Design |
|---|---|
| Names | Service `prism-rag`, namespace `prism`. Sources and meters `Prism.Rag.<Area>`. Attributes `prism.tenant.id`, `prism.run.id` (an ingestion run, or the caller's run when it sent one), `prism.session.id` |
| Traces | A request: the route, the strategy, each pipeline step, each model call (emitted by Prism Gateway), each store call. An ingestion run: the job, each stage. The caller's `traceparent` is continued |
| Content | Absent by default |
| Dashboards and alerts | The platform's six dashboards, cut to knowledge, and its alert rules: ingestion lag, failed runs, retrieval latency, empty-result rate, parser host restarts, dead letters, backlog age |

| Instrument | Meaning |
|---|---|
| `prism.rag.retrieval.duration` | By strategy and outcome |
| `prism.rag.retrieval.empty` | Retrievals that returned nothing, by strategy |
| `prism.rag.retrieval.step.duration` | By step |
| `prism.rag.retrieval.corrections` | Rounds of the corrective strategy, by decision |
| `prism.rag.retrieval.grades` | Passages graded, by grade |
| `prism.rag.answers.duration`, `.first_token` | — |
| `prism.rag.answers.unsupported` | Sentences removed by the check |
| `prism.rag.templates.published`, `.validation.findings` | By kind; by code |
| `prism.rag.queue.depth`, `.age` | By queue |

The instruments of ingestion, compilation and memory are in documents 05 and 06.
