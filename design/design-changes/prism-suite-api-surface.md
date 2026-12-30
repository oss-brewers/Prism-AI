# Prism AI Suite: API Surface — Analysis and Design

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. Nothing in it is decided or built; section 12 lists what the owner has to decide. *Revised 2026-12-30:* still a proposal: no decision on section 12 is recorded. Two facts are to be read with it. Nothing of the suite is released, so no released client exists yet, and the aliases of section 6 protect the callers of the routes as built. And Prism-RAG has been changed into the context layer, by the owner's decision taken before release: it took the items AR-1 to AR-5 into its design at the owner's request, its base path `/rag/v1` and its Scalar reference are built, and AR-5 is open ([implementation status](../../products/Prism-RAG/design/implementation/STATUS.md), sections 3, 5 and 6) |
| Date | 2026-12-26; revised 2026-12-30 |
| Covers | The HTTP interfaces of Prism AI Studio, Prism-Agents, Prism AI Workflow, Prism-RAG and Prism Gateway, and how their reference documentation is served |
| Parent | [Suite architecture](../architecture/prism-suite-architecture.md), draft 0.5, sections 4 and 6 |
| Companions | [Simplification plan](prism-suite-simplification-plan.md); [changes to Prism-RAG](prism-rag-changes.md); [changes to Prism AI Workflow](prism-ai-workflow-changes.md) |

## 1. Summary

The five components expose about 580 HTTP operations today, through five route schemes, three pagination styles, two error dialects and no API reference page. Much of it says the same thing more than once.

| Finding | In short |
|---|---|
| **Runs, approvals and questions have three APIs** | Prism-Agents (`/runs/{run}/approvals/{request}`), Prism AI Workflow (`/approvals/{id}/decision`) and Studio (`/inbox/{id}/decision`) each decide a tool-call approval. Prism-Agents also re-exposes part of Prism AI Workflow's API (`MapPrismAgentsWorkflowApi`). Cancel, suspend, resume and answering a question exist three times, with three request shapes |
| **A workspace's settings have four writers** | Prism-Agents (`/tenant/settings`, `/quotas`, `/approval-policy`), Prism Gateway (`/manage/tenants/{tenant}/settings`, `/quotas`), Prism-RAG (`/admin/quotas`, `/admin/settings`) and Studio (`/workspaces/{w}/policy`) |
| **A tenant can be deleted five ways** | One route in each component, with different verbs, addresses and answers. The suite promises one offboarding operation (SUITE-OPS-7) |
| **Three OpenAI-shaped surfaces** | Prism Gateway's (`/v1`, models), Prism-RAG's (`/openai/v1`, assistants) and Studio's planned one (`/openai/v1`, apps). In one host, two of them collide |
| **Conventions differ where nothing requires them to** | Base paths (`/api/v1`, `/agents-api`, none, `/v1` with `/manage`); paging (`limit`+`cursor`, `pageSize`+`cursor`, `limit`+`offset`); page bodies (`items`, `records`); action style (`:publish` and `/cancel`, sometimes in the same API); permission names in three styles; Prism AI Workflow's errors carry no stable code |
| **Documentation is uneven, and has no reader** | Two components serve their OpenAPI description, two generate it only in a test, and one has none. No operation declares its security. Prism-Agents describes the success response of 11 of 34 operations; Prism-RAG has a summary on 2 of 450. Prism-RAG pins Scalar and no project uses it |
| **Prism-RAG's surface shrinks by more than half** | Of its 450 operations, about 250 belong to the experience that leaves for Studio and 27 to Prism Gateway (section 3.9) |

What this document proposes:

1. **One public edge in the suite.** Studio's API is the product's API for people and applications. The components' APIs are *service APIs*: for a component used alone, for operators, and for hosts that are not .NET. Inside Studio's host the components are reached in process, and their routes are not mapped a second time (section 5).
2. **One owner per resource, one route per action.** An approval is decided where it lives. Settings have one writer. Offboarding is one operation. Usage and audit are read from their owners (section 7).
3. **One set of API conventions, in the suite contract.** Base paths, versions, actions, tenant addressing, paging, errors and a shared code registry, concurrency, idempotency, operations, streams, permissions and OpenAPI rules (section 6). Studio's L09 and Prism-RAG's L10 already follow most of them; Prism-Agents, Prism AI Workflow and Prism Gateway change most.
4. **Scalar in every host.** Each component serves its OpenAPI 3.1 description at `/openapi/{document}.json` and a Scalar reference at `/scalar`. Studio's host serves one reference over every component's description (section 9).

The plan is 30 items over about 20.5 engineer-weeks (section 10). Nothing breaks a released client: every renamed route keeps its old address for one major version.

## 2. What exists today

The facts below are from the committed OpenAPI descriptions and the route mappings in each component's source on 2026-12-26.

*Revised 2026-12-30:* "Prism-RAG, as built" is the platform as it stood on that day. It was never released, and Prism-RAG has since been changed into the context layer, so its surface is no longer the one counted here: section 3.9 says what left.

### 2.1 Each component's surface

| | Prism AI Studio | Prism-Agents | Prism AI Workflow | Prism-RAG, as built | Prism Gateway |
|---|---|---|---|---|---|
| Operations | 39 built; about 180 designed (design 08) | 34 | 38, and health | 450 in its description; the OpenAI form (4), the MCP server and external retrieval (2) are left out of it | 13 |
| Base | `/api/v1/workspaces/{workspace}`; `/openai/v1` designed | Chosen by the host; `/agents-api` in its reference host; no version | The root; no version, except one `/v2` stream | `/api/v1`; `/openai/v1`; `/mcp`; `/api/v1/external` | `/v1` (the OpenAI form); `/manage` |
| Tenant | In the path | From the credential; `{tenant}` in the path under `/admin` | From the credential (`tenant_id` claim); the header only where the host allows | From the credential, through workspace resolution | In the path, `/manage/tenants/{tenant}` |
| OpenAPI | Served at `/openapi/v1.json`; committed as `openapi/v1.json` | Generated in a test; committed as `docs/reference/server-openapi.json`; not served | None | Served at `/openapi/{document}.json`; committed as `openapi/v1.json` | Generated in a test; committed as `docs/reference/openapi.json`; not served |
| Reference page | None | None | None | None (Scalar 3.2.0 is pinned in its package file; no project references it) | None |
| Authentication | Cookie session for its client; bearer keys; embed tokens; it signs short-lived tokens for the components (`/.well-known/jwks.json`) | The host's scheme | The host's policy | Session cookie; API keys `prismrag_…` | The host's policy |

### 2.2 Route groups

| Component | Groups |
|---|---|
| Prism AI Studio, built | Workspace policy and its history, provisioning, keys, embed tokens, secrets; runs (start through an app, read, events, cancel, suspend, resume, inputs); the inbox (list, decision, answer); guardrails, sandboxes, prompts |
| Prism AI Studio, designed | Identity (`/auth`, `/me`, workspaces, members, invitations, groups, grants, API keys, SCIM); design (solutions, designs, drafts, validation, publication, versions, releases, the gallery); the catalogue (`/catalog/nodes`, `/models/*` over the model plane, tools, MCP servers, skills, prompts, guardrails, sandbox profiles, secrets, context bindings, and Prism-RAG's API forwarded at `/context/{binding}/{**path}`); apps, sessions, runs, the inbox, triggers, channels, public pages, `/openai/v1`; operate (`/usage`, `/audit`, evaluation, `/system`, `/operations`, `/admin/workspaces`, webhooks, the runtime's artefact routes) |
| Prism-Agents | Runs (start, list, read, result, events, files, pending, cancel, suspend, resume, delete); approvals (list, read, decide, edit) and inputs, under a run; the tenant's settings, approval policy and quotas; deletion of a session's and a user's data; the operator's tenants (create, suspend, resume, deletion, operation, export) and runs across tenants. Separately: the A2A protocol (`MapA2AJsonRpc`, `MapA2AHttpJson`) and part of Prism AI Workflow's API re-exposed (`MapPrismAgentsWorkflowApi`) |
| Prism AI Workflow | Workflows and node configuration; instances (start, list, read, state, logs, checkpoints, events, event history, graph, cancel, rerun, retry, suspend, resume, delete); requests and their responses; approvals (list, read, decision); domain events and subscriptions; erasure of a tenant; the document language (`/dsl/*`); metrics |
| Prism-RAG | Knowledge (datasets, documents, folders, files, uploads, data sources, connectors, ingestion runs, compilation templates, retrieval, memories); the experience (agents, assistants, search apps, pipelines, channels, hooks, public pages, speech, MCP servers, tool credentials, skill spaces); identity (`/auth`, `/me`, workspaces, invitations, groups, API keys, SCIM); models (provider instances, model groups, default models); operations (`/admin/*`, `/system`, `/operations`, webhooks) |
| Prism Gateway | The OpenAI form (`/v1/chat/completions`, `/v1/embeddings`, `/v1/models`); management (a tenant's settings and quotas, a connection check, usage and its sums, export, deletion) |

### 2.3 Conventions, side by side

| Convention | Studio | Prism-Agents | Prism AI Workflow | Prism-RAG | Prism Gateway |
|---|---|---|---|---|---|
| Paging | `limit`, `cursor` → `{ items, nextCursor }` | `limit`, `cursor` → `{ items, … }` | `limit`, `offset` | `limit`, `cursor`, `sort`, `includeTotal` → `{ items, nextCursor, total }` | `pageSize`, `cursor` → `{ records, nextCursor }` |
| Errors | Problem details; `code`, `retryable`, `traceId`, `errors`, `details` | Problem details; `code`, `retryable`, `traceId` | Problem details with a title only; no code | Problem details; `code`, `traceId`, `errors`; `retryable` in the target (L10) | `code`, `retryable` |
| Code style | `studio.<area>.<reason>` | `<area>.<reason>` (`auth.forbidden`, `settings.version_conflict`) | — | `<area>.<reason>` (`access.forbidden`, `template.invalid`) | `model.*`, `quota.*`, `gateway.*` |
| Concurrency | `etag` and `If-Match`; `412` | A version in the body; `412 settings.version_conflict` | — | `ETag`, `If-Match` | `If-Match` required: `428`, `412` |
| Idempotency | `Idempotency-Key` | On starting a run | On starting an instance | On a create | — |
| Long work | `202` and an operation | `202` and `/admin/tenants/{tenant}/operations/{id}` | — | `202` and `/operations/{id}` | — |
| Actions | `:probe`, `:run`, `:publish`; and `/cancel`, `/suspend` on runs | `/cancel`, `/suspend`, `/resume`, `/deletion` | `/cancel`, `/rerun`, `/retry`, `/decision` | Both: `files:import`, `pipelines/{id}:publish`, and sub-paths | `/check` |
| Streams | SSE; typed events; `id` a sequence; `Last-Event-ID` | SSE; typed events; `Last-Event-ID` | SSE; `id` a sequence; `Last-Event-ID`; a second, `/v2` stream | SSE | SSE in the OpenAI form |
| Permissions | Four roles, mapped to the components' permissions | `runs.read`, `approvals.decide`, `settings.write`, `tenants.manage` | `prism.workflow.approve`, `prism.workflow.erase` | Its own permission enumeration, by scope | `gateway.settings.read`, `gateway.usage.read` |
| Description quality | 37 of 39 success responses described; security not declared | 11 of 34 success responses described; security not declared | No description | 428 of 450 described; summaries on 2; security schemes defined, not applied to operations | 12 of 13 described; security not declared |

Three conventions are already common: RFC 9457 problem details, server-sent events with resumption by `Last-Event-ID`, and the `/health/live` and `/health/ready` paths. Everything else differs somewhere.

## 3. Where the surfaces overlap

Each row is a concern that more than one component serves over HTTP. "Target" says what the suite architecture's ownership (section 3 of it) implies.

### 3.1 Runs and their control

| Action | Studio | Prism-Agents | Prism AI Workflow |
|---|---|---|---|
| Start | `POST /apps/{app}/runs` | `POST /agents/{agent}/runs` | `POST /workflows/{name}/instances` |
| Read | `GET /runs/{run}` | `GET /runs/{run}` | `GET /instances/{id}`; `/workflows/{name}/instances/{id}/state` |
| Events | `GET /runs/{run}/events` | `GET /runs/{run}/events` | `GET /instances/{id}/events`; `/instances/{id}/events/history`; `/v2/workflows/{name}/instances/{id}/events` |
| Cancel, suspend, resume | `POST /runs/{run}/cancel`, … | `POST /runs/{run}/cancel`, … | `POST /instances/{id}/cancel`, … |

A Studio run is a Prism-Agents run or a Prism AI Workflow instance, and an agent run on the durable host is a Prism AI Workflow instance as well. The same run can therefore be cancelled through three routes in one deployment. **Target:** each component keeps its own run resource, because each is used alone. They share one shape for the actions and one event envelope (section 6.10). In Studio's host only Studio's routes are public.

### 3.2 Approvals and questions

| Action | Studio | Prism-Agents | Prism AI Workflow |
|---|---|---|---|
| List what waits | `GET /inbox` | `GET /approvals`; `GET /runs/{run}/pending` | `GET /approvals`; `GET /instances/{id}/approvals`; `GET /instances/{id}/requests` |
| Decide an approval | `POST /inbox/{id}/decision` | `POST /runs/{run}/approvals/{request}` (and `PUT` to edit the arguments) | `POST /approvals/{id}/decision` |
| Answer a question | `POST /inbox/{id}/answer`; `POST /runs/{run}/inputs/{request}` | `POST /runs/{run}/inputs/{request}` | `POST /instances/{id}/requests/{request}/response` |

On Prism AI Workflow's host, an agent's approval *is* a Prism AI Workflow approval: one record, decided through four routes, counting the one `MapPrismAgentsWorkflowApi` re-exposes. **Target:** the decision belongs to the queue's owner, Prism AI Workflow. Prism-Agents keeps an approval resource for its in-process host, where no queue exists, with the same identity and body. Studio's inbox is a view across both, and decides through the in-process approval service.

### 3.3 A workspace's settings, policy and quotas

| Studio | Prism-Agents | Prism Gateway | Prism-RAG |
|---|---|---|---|
| `GET, PUT /workspaces/{w}/policy`; `/models/*` over the model plane | `GET, PUT /tenant/settings`; `PUT /tenant/approval-policy`; `GET, PUT /tenant/quotas` | `GET, PUT /manage/tenants/{t}/settings`; `/quotas` | `/admin/settings`; `/admin/quotas/{workspace}` |

Studio's policy is projected into the components' settings through their administration interfaces (Studio architecture, section 5). If those settings can also be written over HTTP, the projection and a direct write race, and Studio's provisioning screen is wrong. **Target:** in a deployment with Studio, Studio is the one writer. The components' settings routes are for a component used alone, and Studio's host does not map them.

### 3.4 A tenant's life

| Studio | Prism-Agents | Prism AI Workflow | Prism-RAG | Prism Gateway |
|---|---|---|---|---|
| `DELETE /workspaces/{w}` (an operation); `/admin/workspaces/{w}:suspend`, `:resume` | `POST /admin/tenants/{t}`, `/suspend`, `/resume`, `POST` and `DELETE /deletion`, `/operations/{id}`, `/export` | `DELETE /tenants/{tenantId}` | `/admin/workspaces/*`; `DELETE /workspaces/{w}` | `POST /manage/tenants/{t}/export`; `DELETE /manage/tenants/{t}` |

**Target:** one offboarding operation in the suite, Studio's, which calls each component's erasure interface in process and reports one operation. Each component keeps `/admin/tenants/{tenant}` for use alone, with the same verbs and the same operation resource.

### 3.5 Deleting a person's data

Prism-Agents has `DELETE /users/{user}/data` and `/memory`. Prism-RAG has memory routes and, in the target, the forgetting of one user. Studio's sessions and transcripts hold the same person's words. **Target:** Studio's erasure of a person calls each component in process. The components keep their routes for use alone.

### 3.6 Model access in OpenAI's form

| Surface | Path | `model` names | Target |
|---|---|---|---|
| Prism Gateway | `/v1/chat/completions`, `/v1/embeddings`, `/v1/models` | A connection and model, or a route | Stays, at `/openai/v1` |
| Prism-RAG | `/openai/v1/chat/completions`, `/responses`, `/embeddings`, `/models` | An assistant or an agent | Leaves with the experience (RG-17) |
| Studio | `/openai/v1/chat/completions`, `/responses`, `/models` (designed) | `app/{slug}` | Stays |

In Studio's host, with Prism Gateway's server package mapped, Studio's `/openai/v1` and Prism Gateway's `/v1` are two OpenAI endpoints that list different models. **Target:** one OpenAI endpoint per host, at `/openai/v1`. In Studio's host it serves `app/…` itself and hands every other `model` to Prism Gateway, for a key that may use models (section 7, AS-2).

### 3.7 Usage, audit, catalogue

| Concern | Who serves it | Target |
|---|---|---|
| Usage and cost | Prism Gateway (`/manage/…/usage`); Prism-RAG (its usage screens); Studio (`/usage`, from the model plane) | Prism Gateway's ledger only. Prism-RAG's usage routes go (RG-11). Studio's route is a view, read in process |
| Audit | Prism-RAG (`/admin/audit`, `/export`, `/verify`); Studio (`/audit`, from the agent plane); Prism-Agents (its tool and library, no route) | Prism-Agents' store. Prism-RAG's routes go with RG-7. Studio's route is a view |
| Catalogue | Studio (`/catalog/nodes`, `/models/*`, tools, skills); Prism-RAG (`/catalog/*`, skill spaces, MCP servers); Prism AI Workflow (`/dsl/nodes`); Prism Gateway (`/v1/models`) | Each component describes what it has. Studio's catalogue is the aggregation, read in process. The experience's catalogue routes leave Prism-RAG |

### 3.8 Identity and keys

Prism-RAG and Studio each have accounts, sessions, API keys, groups and SCIM. Studio signs short-lived tokens for the components. Prism-Agents, Prism AI Workflow and Prism Gateway take the host's scheme. **Target:** the suite contract's rule, extended to HTTP. Every component accepts a bearer token carrying `tenant_id`, `sub` and the permissions, validated against the configured signing keys (Studio's JWKS in the suite). Identity routes leave Prism-RAG with RG-18; Prism-RAG keeps keys and grants for use alone.

### 3.9 Prism-RAG's surface after its change

My classification of its 450 described operations by the module lists of the [change document](prism-rag-changes.md), section 3. The change document itself counts lines, not routes.

| Goes to | Operations | Groups |
|---|---|---|
| Prism AI Studio | about 248 | Agents, assistants, search apps, pipelines, channels, hooks, public pages, speech, MCP servers, tool credentials, skill spaces; `/auth`, `/me`, workspaces, invitations, groups, SCIM, secrets; the operator's users, workspaces, plugins and sandbox |
| Prism Gateway | 27 | Provider instances, model groups, default models, models, model providers |
| Prism-Agents' audit store | 3 | `/admin/audit`, `/export`, `/verify` |
| Stays | about 172 | Datasets, documents, folders, files, uploads, data sources, connectors, ingestion runs, compilation templates, retrieval, memories, API keys, webhooks, operations, system, the catalogue of stages and functions, jobs, storage, search settings |

To what stays, L10 adds templates, skills, strategies, answers and the toolset.

### 3.10 Forwarding

Studio's design forwards Prism-RAG's API at `/workspaces/{w}/context/{binding}/{**path}`. That avoids copying Prism-RAG's routes, and is the right pattern. It needs three rules to stay simple (section 7, AS-5):

- Studio swaps its session for a token it signs for Prism-RAG's audience.
- The workspace in the path must be the token's tenant.
- Prism-RAG's own description, not Studio's, documents the forwarded routes. Studio's reference links to it.

## 4. What is not overlap

Some routes look alike and are not duplicates.

| Pair | Why both stay |
|---|---|
| Prism-Agents' runs and Prism AI Workflow's instances | Different resources: an agent run has steps, tools and a budget; an instance has nodes, checkpoints and gates. Each component is used alone |
| Prism-RAG's MCP server and Prism-Agents' MCP client | One serves tools; the other calls them |
| Prism-Agents' A2A routes and Studio's apps | A2A is a protocol between agents. Apps are for people and their applications |
| Prism-RAG's external retrieval route | A fixed shape that third-party platforms expect. It is a protocol, not an API of Prism-RAG's own design |
| Each component's operator console | A console for the component used alone. Studio is the console of the suite (its decision S7, proposed) |

## 5. Principles

1. **One public edge in the suite.** Studio's API is what people and applications call. A component's API is a service API: for the component alone, for its operator, and for callers that are not .NET.
2. **In process inside one host.** Where Studio and a component share a process, Studio calls the component's interface, not its HTTP routes. The host maps a component's routes only where something outside needs them.
3. **One owner per resource, one route per action.** A resource is created, changed and decided only through its owner. Others show it as a view.
4. **One writer per setting.** With Studio present, a workspace's settings in each component are written by Studio alone.
5. **Forward rather than copy.** Where Studio must expose a component's routes, it forwards them under its own authentication and does not redefine them.
6. **Same shapes everywhere.** A page, a problem, an operation, an event, an approval decision and an action look the same in every component, by convention and a conformance check, not by a shared library (the suite contract's decision 5).
7. **Every route is described, and the description is read.** An OpenAPI 3.1 description generated from the routes, committed, checked for compatibility, and served with a Scalar reference.

## 6. The suite's API conventions

Proposed as a new topic of the suite contract (suite architecture, section 6). Each rule names the components that change to meet it.

### 6.1 Base paths and versions

| Rule | Detail | Changes |
|---|---|---|
| A component's routes sit under one prefix with the major version: `/api/v1` for Studio; `/agents/v1`, `/workflow/v1`, `/rag/v1`, `/gateway/v1` for the service APIs | The host may choose another prefix; the default is the documented one, and every component uses it in its reference host | Prism-Agents (from `/agents-api`), Prism AI Workflow (from the root), Prism-RAG (from `/api/v1`, decision 3), Prism Gateway (from `/manage`) |
| Protocol surfaces keep their own fixed paths | `/openai/v1`, `/mcp`, A2A's agent card and endpoint, `/.well-known/jwks.json`, `/health/live`, `/health/ready`, `/openapi/{document}.json`, `/scalar` | Prism Gateway (from `/v1`) |
| A breaking change takes a new major version in the path. Everything else is added without notice | The old version keeps working for at least 12 months, with `Deprecation` and `Sunset` headers | Prism-RAG has it today; the others adopt it |

### 6.2 Resources and actions

| Rule | Detail |
|---|---|
| Plural nouns, kebab case, identifiers as opaque strings | `/runs/{run}`, `/data-sources/{source}` |
| Standard methods for standard verbs | `GET` reads, `POST` on a collection creates, `PATCH` changes part, `PUT` replaces, `DELETE` deletes |
| Any other verb is an action: `POST /{resource}:{verb}` | `:cancel`, `:suspend`, `:resume`, `:publish`, `:decide`, `:answer`, `:check`, `:probe`, `:export`. One style everywhere; sub-paths such as `/cancel` are kept as aliases for one major version |
| Wire names in American English | `catalog`, not `catalogue`, as Prism-RAG's routes and .NET already spell it. Documents stay in British English (decision 4) |

### 6.3 Tenant addressing

| Caller | The tenant comes from |
|---|---|
| A person or an application at Studio's edge | The path: `/api/v1/workspaces/{workspace}/…`. A person may belong to several workspaces, and the path names the one meant. It must be one the principal belongs to |
| A caller of a service API | The credential's `tenant_id`, never the path or a header. The suite contract already says so |
| An operator of a service API | The path, under `/admin/tenants/{tenant}`, with an operator permission |

Prism Gateway's `/manage/tenants/{tenant}/…` becomes `/gateway/v1/admin/tenants/{tenant}/…` for an operator, and gains `/gateway/v1/tenant/…` from the credential for a tenant's own key.

### 6.4 Authentication and permissions

| Rule | Detail |
|---|---|
| Every service API accepts a bearer JWT | Claims `tenant_id`, `sub`, and `scope` or `permissions`. Keys are validated against configured signing keys; in the suite, Studio's `/.well-known/jwks.json` |
| A component may accept its own API keys | Prism-RAG's keys stay for use alone |
| Permissions are `<component>.<resource>.<action>` | `agents.runs.read`, `workflow.approvals.decide`, `rag.datasets.write`, `gateway.settings.read`. Prism Gateway's names already fit; Prism-Agents and Prism AI Workflow rename, with the old names accepted for one major version |
| Every operation declares its security in the description | A scheme on the document, and `security` on each operation; `[]` on an open one |

### 6.5 Collections

| Rule | Detail | Changes |
|---|---|---|
| `?limit=&cursor=` | `limit` 1 to 200, default 50; `cursor` opaque | Prism Gateway (from `pageSize`), Prism AI Workflow (from `offset`) |
| The answer is `{ "items": [ … ], "nextCursor": "…" }` | `nextCursor` left out on the last page. `total` only when asked with `includeTotal=true` | Prism Gateway (from `records`) |
| Filters are query parameters named after the field | `status=failed,cancelled`, `from=`, `to=` (RFC 3339), `sort=field` or `-field` | — |

### 6.6 Errors and the code registry

Every error is an RFC 9457 problem document, `application/problem+json`, with these extensions:

```json
{ "type": "https://prism.example/errors/approval.already_decided", "title": "The approval was already decided.", "status": 409,
  "code": "approval.already_decided", "detail": "Dana approved it at 10:02.", "retryable": false, "traceId": "4bf9…",
  "errors": [ { "field": "reason", "code": "required", "message": "…" } ] }
```

| Rule | Detail |
|---|---|
| `code` is stable; `title` and `detail` are for people and may change | A client decides by `code` and `retryable`, never by status or text |
| Codes shared by every component, with no prefix | `auth.unauthenticated` (401), `auth.forbidden` (403), `tenant.unresolved` (401), `tenant.suspended` (403), `not_found` (404, also for what the caller may not see), `validation.invalid` (400 or 422), `precondition.failed` (412), `precondition.required` (428), `idempotency.mismatch` (422), `rate_limited` (429, with `Retry-After`), `dependency.unavailable` (503, retryable), `internal` (500) |
| Every other code is `<area>.<reason>`, and each area has one owner | Prism Gateway: `model`, `quota`, `gateway`, `connection`, `route`. Prism-Agents: `run`, `agent`, `tool`, `policy`, `settings`, `sandbox`, `guardrail`. Prism AI Workflow: `workflow`, `instance`, `approval`, `node`. Prism-RAG: `dataset`, `document`, `source`, `upload`, `template`, `skill`, `retrieval`, `strategy`, `citation`, `memory`. Studio: `studio` |
| A code passes through unchanged | A component that relays another's refusal keeps its code and `retryable`. That is why Studio's own codes keep their `studio.` prefix |
| The registry is one table in the suite contract | A new area is added there first. A conformance check fails on a code whose area belongs to another component |

Prism AI Workflow adopts codes for the first time. Prism-Agents, Prism-RAG and Studio rename their cross-cutting codes, such as `access.forbidden` and `studio.auth.forbidden`, to the shared ones; Studio keeps `studio.` for its own areas.

### 6.7 Writes

| Rule | Detail |
|---|---|
| Concurrency by entity tag | An entity carries `etag`; the answer has `ETag`; a change sends `If-Match`. A mismatch is `412 precondition.failed` with the current entity. Where losing an update would be harmful, a missing `If-Match` is `428 precondition.required`. Prism-Agents moves its version from the body to the header |
| Idempotency | `Idempotency-Key` on every `POST` that creates or starts. The first answer is returned again for 24 hours; the same key with a different body is `422 idempotency.mismatch`. Prism Gateway's management writes adopt it |
| Long work | `202 Accepted` with `Location: …/operations/{id}` and `{ "operation": { "id", "state", "progress", "result", "error" } }`. States: `running`, `succeeded`, `failed`, `cancelled`. Prism-Agents' `OperationStarted`, and Prism Gateway's export and deletion, adopt the shape |

### 6.8 Streams

| Rule | Detail |
|---|---|
| Server-sent events | `event:` the type, `id:` a sequence where the stream is stored and resumable, `data:` a JSON object |
| Resumption | `Last-Event-ID`. A transient event has no `id` |
| Control events in every stream | `events.dropped` (`{ "count" }`: the client reads the resource again), `reconnect` (the server is stopping), `error` (a problem document) |
| A heartbeat | A comment line every 15 seconds |
| Each resource has one stream | Prism AI Workflow's two event routes for an instance become one |

The vocabulary of a run's events at Studio's edge is Studio's L09, section 4. The components keep their own event types, which Studio translates. Only the envelope is shared.

### 6.9 Headers, tracing, limits

| Header | Rule |
|---|---|
| `traceparent` | Accepted and continued. Every answer has `X-Trace-Id` |
| `RateLimit`, `RateLimit-Policy`, `Retry-After` | On every limited answer, with `Retry-After` on a `429` |
| `Deprecation`, `Sunset`, `Link: rel="successor-version"` | On every deprecated route |
| No custom tenant header outside development | The suite contract's rule. Prism Gateway's `X-Prism-*` request headers (run, session, feature, lane, timeout) stay, as optional tags of its OpenAI form |

### 6.10 Shared shapes

The suite contract publishes JSON Schemas for these. Each component declares its own types with the same JSON, and a check compares them (section 9.5).

| Shape | Fields |
|---|---|
| `Problem` | Section 6.6 |
| `Page<T>` | `items`, `nextCursor` |
| `Operation` | `id`, `state`, `progress`, `result`, `error` |
| `ApprovalDecision` | `{ "decision": "approve" \| "reject", "reason"?, "arguments"? }`. Editing the arguments and approving is one decision, not a separate route |
| `Answer` | `{ "value": … }`, validated against the question's schema |
| `RunState` | `id`, `status` (`queued`, `running`, `waiting`, `suspended`, `completed`, `failed`, `cancelled`), `waitingFor`, `createdAt`, `endedAt`, `endReason` |
| Event envelope | Section 6.8 |

### 6.11 Descriptions

| Rule | Detail |
|---|---|
| OpenAPI 3.1, generated from the routes by `Microsoft.AspNetCore.OpenApi` | One document per audience: `v1` for the API, `admin` for operator routes where a component has them |
| Served at `/openapi/{document}.json` and committed in the repository | `openapi/{document}.json` at the component's root. A build fails when the committed file differs from the generated one |
| Complete | Every operation has an `operationId`, a summary, a tag, its security, every success and error response with a schema, and an example for each request body |
| Checked for compatibility | A release compares its description with the last released one and fails on a removal, a rename, a type change, a new required field or a narrowed enumeration. Prism-RAG's `ApiCompatibilityTests` is the model |
| Read through Scalar | Section 9 |

## 7. Ownership map, and what changes

Items are numbered by component: AS (Studio), AA (Prism-Agents), AW (Prism AI Workflow), AR (Prism-RAG), AG (Prism Gateway), AX (the suite).

| Resource | Owner | Alone | With Studio | Changes |
|---|---|---|---|---|
| Agent run | Prism-Agents | `/agents/v1/runs/{run}`, actions `:cancel`, `:suspend`, `:resume` | Studio's `/runs/{run}`, in process | AA-2 |
| Workflow instance | Prism AI Workflow | `/workflow/v1/instances/{id}`, the same actions | Studio's `/runs/{run}`, in process | AW-4 |
| Approval | Prism AI Workflow when it is the host; Prism-Agents on its in-process host | `/workflow/v1/approvals/{id}:decide`; `/agents/v1/approvals/{id}:decide` with the same identity and body | Studio's `/inbox/{id}:decide`, through the approval service | AA-3, AW-4, AS-1 |
| Question to a person | The component whose run asked | `/agents/v1/runs/{run}/inputs/{request}:answer`; `/workflow/v1/instances/{id}/requests/{request}:answer` | Studio's `/inbox/{id}:answer` | AA-2, AW-4, AS-1 |
| A tenant's settings, policy, quotas | Each component for its own concern | `/{component}/v1/tenant/…` | Studio's `/policy` is the only writer; the components' routes are not mapped | AG-2, AS-4 |
| A tenant's life and erasure | Each component for its own data | `/{component}/v1/admin/tenants/{tenant}` and `:suspend`, `:resume`, `:export`, `DELETE`, each an operation | Studio's `/admin/workspaces/{w}` and `DELETE /workspaces/{w}`, which call every component in process | AA-4, AW-5, AG-2, AS-4 |
| Models in OpenAI's form | Prism Gateway | `/openai/v1` | Studio's `/openai/v1`: `app/…` is Studio's, every other `model` Prism Gateway's | AG-1, AS-2 |
| Usage and cost | Prism Gateway | `/gateway/v1/tenant/usage`, `/admin/tenants/{t}/usage`, `/admin/usage/sums` | Studio's `/usage`, a view | AG-2, AR (RG-11) |
| Audit | Prism-Agents | Its tool, and a read route (AA-5) | Studio's `/audit`, a view | AA-5, AR (RG-7) |
| Knowledge | Prism-RAG | `/rag/v1/…`, `/mcp` | Forwarded at `/workspaces/{w}/context/{binding}/…` | AR-1, AS-5 |
| Identity and keys | Studio; a component's own keys alone | — | Studio | AR (RG-18), AX-3 |
| Catalogue | Each component for what it has | `/{component}/v1/catalog/…` | Studio's `/catalog/…`, the aggregation | AR-4 |
| API description and reference | Each component | `/openapi/{document}.json`, `/scalar` | Studio's `/scalar`, over every component | AX-2, AS-3, and one item per component |

### 7.1 Prism AI Studio

| # | Change | Why | Size |
|---|---|---|---|
| AS-1 | Actions as `:verb` on runs and the inbox: `/runs/{run}:cancel`, `:suspend`, `:resume`, `:rerun`; `/inbox/{id}:decide`, `:answer`. The built sub-paths stay as aliases until 1.0 | One style; it already uses `:probe` and `:publish` | S |
| AS-2 | `/openai/v1` serves `app/{slug}` and hands any other `model` to Prism Gateway in process, for a key with `gateway.models.use`; `GET /openai/v1/models` lists both | One OpenAI endpoint in the host | M |
| AS-3 | The suite reference: Scalar at `/scalar` over Studio's description and each installed component's, read in process from the components' description providers; Prism-RAG's when the deployment has one | One place to read the whole API | M |
| AS-4 | Studio's host maps no component settings or tenant routes. Offboarding and suspension orchestrate the components' erasure and suspension interfaces and report one operation | One writer; one offboarding (SUITE-OPS-7) | M |
| AS-5 | The forwarder's rules (section 3.10), in design 05 and L09 | Forwarding stays simple and safe | S |
| AS-6 | Shared codes for cross-cutting refusals (`auth.forbidden`, `not_found`, `rate_limited`, …); `studio.` stays for Studio's own areas | The registry (section 6.6) | S |

### 7.2 Prism-Agents

| # | Change | Why | Size |
|---|---|---|---|
| AA-1 | Every success response described with a schema (23 of 34 are not); security declared on each operation; examples | The description is the contract, and Scalar's "try it" needs it | M |
| AA-2 | Default prefix `/agents/v1`; actions as `:verb`; questions answered at `…/inputs/{request}:answer`. The old paths stay as aliases for one major version | Section 6 | S |
| AA-3 | Approvals as a top-level resource, `/agents/v1/approvals/{id}`, with `:decide` and the shared `ApprovalDecision` body. On Prism AI Workflow's host the identity is the Prism AI Workflow approval's. `MapPrismAgentsWorkflowApi` is deprecated, then removed after one major version | One route per decision, one body | M |
| AA-4 | The operator's tenant routes adopt the shared operation shape and `:suspend`, `:resume`, `:export` | Section 6.7 | S |
| AA-5 | A read route for the audit trail, `GET /agents/v1/audit`, with `:verify` and `:export`, for the component used alone | Studio's `/audit` view has an owner to read from over HTTP | S |
| AA-6 | Permissions renamed to `agents.<resource>.<action>`; the settings version moves to `ETag` and `If-Match`; the OpenAPI description served at runtime; Scalar | Section 6 | S |

### 7.3 Prism AI Workflow

| # | Change | Why | Size |
|---|---|---|---|
| AW-1 | An OpenAPI description generated from `MapWorkflowApi`, served, committed and compatibility-checked; Scalar in the reference host | It has none | M |
| AW-2 | Problem documents with `code`, `retryable`, `traceId` and field errors, under the areas `workflow`, `instance`, `approval`, `node` | A client cannot tell its refusals apart today | M |
| AW-3 | Cursor paging (`limit`, `cursor`, `items`, `nextCursor`) on instances, approvals, logs and subscriptions; `offset` accepted for one major version | Section 6.5 | S |
| AW-4 | Default prefix `/workflow/v1`; actions as `:verb` (`:cancel`, `:rerun`, `:retry`, `:suspend`, `:resume`, `/approvals/{id}:decide`, `/requests/{request}:answer`); one event stream per instance, retiring the `/v2` route | Section 6 | S |
| AW-5 | Erasure of a tenant at `/admin/tenants/{tenant}` as an operation; `DELETE /tenants/{tenantId}` an alias | Section 6.3 | S |
| AW-6 | Permissions as `workflow.<resource>.<action>`, the current `prism.workflow.*` accepted for one major version | Section 6.4 | S |

### 7.4 Prism-RAG

Within the work of its [change document](prism-rag-changes.md), whose surface shrinks anyway.

| # | Change | Why | Size |
|---|---|---|---|
| AR-1 | The base path of the context layer, `/rag/v1` (decision 3). Its first release is breaking regardless. *2026-12-30:* no earlier release exists to break: the platform's API was never released | Section 6.1; no collision with Studio's `/api/v1` in one host | S |
| AR-2 | Security declared on every operation; a summary on every operation (2 of 450 have one) | Section 6.11 | M |
| AR-3 | Scalar at `/scalar`, using the package it already pins | Section 9 | S |
| AR-4 | The catalogue of stages, functions, strategies and skills at `/rag/v1/catalog/*`; the experience's catalogue routes leave | Section 3.7 | S |
| AR-5 | Cross-cutting codes to the shared ones (`access.forbidden` → `auth.forbidden`, …) | Section 6.6 | S |

### 7.5 Prism Gateway

| # | Change | Why | Size |
|---|---|---|---|
| AG-1 | The OpenAI form at `/openai/v1`, with `/v1` an alias for one major version | Section 3.6 | S |
| AG-2 | Management at `/gateway/v1`: `/tenant/…` from the credential for a tenant's own settings, quotas and usage; `/admin/tenants/{tenant}/…` and `/admin/usage/sums` for an operator; export and deletion as operations. `/manage/…` stays as an alias for one major version | Sections 6.3 and 6.7 | M |
| AG-3 | Paging as `limit` and `items`; `pageSize` and `records` kept for one major version | Section 6.5 | S |
| AG-4 | The description served at runtime from the server package, with security declared; Scalar in the reference host | Section 9 | S |

### 7.6 The suite

| # | Change | Why | Size |
|---|---|---|---|
| AX-1 | Section 6 becomes the suite contract's API topic, with the code registry and the shared schemas | One place for the rules | S |
| AX-2 | `tools/prism-api-check.py`: reads each component's committed description and checks it against section 6 (prefix, actions, paging, problem responses, security, summaries, the code areas, the shared schemas) | Conventions that are tested stay true (principle 7 of the suite architecture) | M |
| AX-3 | The bearer-token rule (section 6.4) in each component's reference host, validated against configured signing keys | Every service API accepts what Studio signs | M |

## 8. The API surface in the two shapes of deployment

![The API surface. Alone, each component serves its service API, its description and its reference. In Studio's host, Studio's API, its OpenAI form and one reference are the public edge, Prism-RAG is forwarded, and the components are reached in process](images/api-surface.svg)

*Figure 1. The API surface, alone and in Studio's host.*

| Shape | Public | Reached in process |
|---|---|---|
| A component alone | Its service API, `/openai/v1` (Prism Gateway), `/mcp` (Prism-RAG), A2A (Prism-Agents), `/openapi/*.json`, `/scalar`, health | — |
| Studio's host, Minimal profile | `/api/v1`, `/openai/v1`, `/mcp` (Prism-RAG, where the deployment wants it), `/openapi/*.json`, one `/scalar`, health | Prism-Agents, Prism AI Workflow, Prism Gateway, and Prism-RAG when embedded |
| Studio's host, Standard and Scale | The same | Within a role; Prism-RAG over HTTP through its service API, with tokens Studio signs |

## 9. API documentation with Scalar

### 9.1 Choice

[Scalar](https://github.com/scalar/scalar) renders an OpenAPI 3.1 document as an interactive reference, with request examples in several languages and a client to try an operation. Its ASP.NET Core package, `Scalar.AspNetCore`, maps the page beside `Microsoft.AspNetCore.OpenApi`, which every component that has a description already uses. Prism-RAG's design names Scalar already (its design 01 (`docs/design/01-architecture-overview.md` of the platform, at the tag `prism-rag-platform-fixed-point`)). It is MIT-licensed, so it passes the licence rule of every component.

What was checked, against the package in this machine's cache (2.17.9):

- `MapScalarApiReference(prefix, options)` maps the page at `/scalar` by default, and `/scalar/{document}` selects a document.
- `OpenApiRoutePattern` defaults to the pattern `MapOpenApi` uses.
- `AddDocument` and `AddDocuments` list several documents, shown as a choice on the page.
- `AddHttpAuthentication` and `AddPreferredSecuritySchemes` prefill the security scheme.
- The script is embedded in the package and served by the host, so no CDN is needed unless `WithCdnUrl` asks for one.

Prism-RAG's package file pins 3.2.0, which nothing restores yet. The suite pins one version on its release train, and the API above is confirmed against it before AX-2.

### 9.2 What every host maps

```csharp
builder.Services.AddOpenApi("v1", o => o.AddDocumentTransformer<SecuritySchemesTransformer>());   // one per document
// …
app.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();
if (reference.Enabled)
{
    app.MapScalarApiReference("/scalar", o => o
        .WithTitle("Prism-Agents API")
        .AddDocument("v1", "API")
        .AddDocument("admin", "Operator")
        .AddPreferredSecuritySchemes("bearer")
        .WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient))
       .AllowAnonymous();
}
```

Each component writes this in its own server or host package. There is no shared helper library, as the suite contract chose.

| Component | Package that maps it | Documents |
|---|---|---|
| Prism AI Studio | `PrismAI.Studio.Server` | `v1`; and the suite reference (9.3) |
| Prism-Agents | `PrismAI.Agents.Server` (`MapPrismAgentsReference`), used by its reference host | `v1`, `admin` |
| Prism AI Workflow | Its reference host, `Prism.Workflows.Service` | `v1`, `admin` |
| Prism-RAG | `PrismRag.Api` | `v1`, `admin` |
| Prism Gateway | `PrismAI.Gateway.Server` (`MapPrismGatewayReference`), used by its reference host | `openai`, `v1`, `admin` |

### 9.3 The suite reference in Studio's host

Studio's `/scalar` lists one document per installed component: Studio, Prism-Agents, Prism AI Workflow, Prism Gateway, and Prism-RAG when the deployment has a context layer. In one process, the components' descriptions are generated by their own description providers, registered by their packages, and served at `/openapi/{component}-{document}.json`. With Prism-RAG at an address, its document is fetched from there through a route of Studio's, so that the browser needs no cross-origin access. Each document's `servers` names the address where its routes are actually reached: Studio's own for its API, the forwarder for Prism-RAG's.

### 9.4 Configuration and security

| Key | Default | Meaning |
|---|---|---|
| `Prism:<Component>:Api:Description:Enabled` | `true` | Serve `/openapi/*.json` |
| `Prism:<Component>:Api:Reference:Enabled` | `true` in development, `false` otherwise | Serve `/scalar` |
| `Prism:<Component>:Api:Reference:Path` | `/scalar` | Where |
| `Prism:<Component>:Api:Reference:RequireAuthorization` | `false` | Put the page and the documents behind the host's policy |

| Concern | Rule |
|---|---|
| What the page exposes | Only the description, which holds routes and shapes and no data or secret. An operator who considers the route list sensitive turns the reference off, or puts it behind authorisation |
| Trying an operation | Uses the reader's own credential, entered on the page or sent with their session. Authentication is not persisted (`PersistentAuthentication` stays `false`), and no proxy is configured (`ProxyUrl` unset), so requests go from the browser to the host under its usual policy |
| Content security policy | The page and its script are served from the host's origin, within the policies the hosts already send. The policy of the `/scalar` route allows what Scalar's script needs, and nothing more |
| Operator routes | The `admin` document lists them; calling one still needs the operator permission |

### 9.5 Keeping the documents true

| Check | Where |
|---|---|
| The committed `openapi/{document}.json` equals the generated one | Each component's pipeline |
| The description meets section 6 | `tools/prism-api-check.py` (AX-2), in each pipeline and over all five |
| No breaking change against the last release | Each component's compatibility test, on Prism-RAG's model |
| The reference renders | A test requests `/scalar` and `/openapi/v1.json` in the reference host and finds the title and every tag |

## 10. Implementation plan

Sizes: S up to 3 days, counted as half a week, and M up to a week, for one engineer who knows the component.

| Phase | Items | Weeks | Needs |
|---|---|---|---|
| A0 The contract | AX-1; AX-2; the Scalar version pinned on the train | 1.5 | The owner's decisions of section 12 |
| A1 Descriptions and Scalar | AA-1, AA-6, AW-1, AR-2, AR-3, AG-4, AS-3 | 5.5 | A0 |
| A2 Conventions | AA-2, AA-4, AW-2, AW-3, AW-4, AW-6, AG-1, AG-3, AS-1, AS-6, AR-5 | 6 | A0 |
| A3 Ownership | AA-3, AA-5, AW-5, AG-2, AS-2, AS-4, AS-5, AR-1, AR-4 | 6.5 | A2 |
| A4 Tokens | AX-3 | 1 | A3 |
| **Total** | 30 items | **20.5** | |

Order and fit with the other plans:

| Component | Where the items go |
|---|---|
| Prism-RAG | AR-1 to AR-5 into its context-layer plan, beside the routes that leave (phase C6, access and contract) |
| Prism AI Studio | AS-1 to AS-6 into its plan before its API is released; AS-1 and AS-6 are cheapest now, while 39 operations exist |
| Prism-Agents, Prism AI Workflow, Prism Gateway | Before their 1.0 releases, so that the old shapes never need aliases. Where a release comes first, the aliases of section 6 apply |

Done when: the five committed descriptions pass `prism-api-check.py`; Studio's `/scalar` shows every installed component; a tool-call approval can be decided through one route in each shape of deployment; and a workspace is offboarded by one operation.

## 11. Risks

| Risk | Sign | Response |
|---|---|---|
| Renaming routes before 1.0 costs the products still being built | A component's plan slips | Aliases for one major version, so that a rename never blocks a release; AA-2 and AW-4 change prefixes and verbs only |
| Folding the OpenAI endpoint into Studio's host blurs who answers | A model call from `/openai/v1` is metered as an app's | The `model` name decides, `app/…` or not, and the usage record carries the feature (`studio.app` or `gateway.openai`) |
| One writer for settings surprises an operator of one component | A direct change in Prism Gateway's console is overwritten | With Studio present, the components' consoles show settings read-only, and the provisioning screen says where to change them |
| The reference reveals the route list | A security review objects | Off by default outside development; behind authorisation on request |
| A shared code registry drifts | A component invents a code in another's area | The check of AX-2 fails the build |

## 12. Decisions for the owner

| # | Decision | This document proposes |
|---|---|---|
| 1 | Is Studio the one public API of the suite, with the components' APIs as service APIs that Studio's host does not map? | Yes |
| 2 | Do the API conventions of section 6 join the suite contract, with the code registry and the shared shapes? | Yes |
| 3 | Do the service APIs take the prefixes `/agents/v1`, `/workflow/v1`, `/rag/v1` and `/gateway/v1`? For Prism-RAG this changes L10's base, `/api/v1` | Yes. In one host, Studio's `/api/v1` and Prism-RAG's would otherwise share a prefix |
| 4 | Wire names in American English (`catalog`), documents in British English? | Yes |
| 5 | Actions as `POST …:{verb}` everywhere, with sub-paths as aliases for one major version? | Yes |
| 6 | Is the decision on an approval Prism AI Workflow's alone when it is the host, with `MapPrismAgentsWorkflowApi` deprecated? This revises Prism-Agents' ADR-025 | Yes |
| 7 | Does Studio's `/openai/v1` hand non-app models to Prism Gateway, so that the host has one OpenAI endpoint? | Yes |
| 8 | Is Scalar the API reference of every component, served at `/scalar`, off by default outside development? | Yes |
| 9 | Permissions as `<component>.<resource>.<action>`? | Yes |

## 13. Sources

- The committed descriptions: [Prism AI Studio](../../products/Prism-Studio/openapi/v1.json), [Prism-Agents](../../products/Prism-Agents/docs/reference/server-openapi.json), [Prism-RAG](../../products/Prism-RAG/Prism-RAG/openapi/v1.json), [Prism Gateway](../../products/Prism-Gateway/docs/reference/openapi.json). Prism AI Workflow's routes are those of `MapWorkflowApi` in `products/Prism-Workflow/src/Prism.Workflows/Api/Endpoints.cs`.
- The designs: Studio's [design 08](../Prism-Studio/design/08-api-and-web-client.md) and [L09](../Prism-Studio/low-level-design/L09-api-contracts.md); Prism-RAG's [design 09](../../products/Prism-RAG/design/design/09-api-hosting-and-operations.md) and [L10](../../products/Prism-RAG/design/low-level-design/L10-api-contracts.md); Prism-Agents' [design 11](../Prism-Agents/design/11-observability-hosting-and-operations.md), section 9; Prism Gateway's [design 07](../Prism-Gateway/design/07-hosting-observability-and-operations.md), section 7.
- The [suite architecture](../architecture/prism-suite-architecture.md), sections 3, 4 and 6.
- `Scalar.AspNetCore` 2.17.9, its documentation comments, read from the local package cache.
