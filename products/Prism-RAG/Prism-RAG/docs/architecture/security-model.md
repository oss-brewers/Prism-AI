# Security model

**Level:** Advanced · **Status:** Built (phase C6: callers as subjects with issuers and `prk_` keys, document access on every path, tenant erasure and export, limits); deciding permissions by the per-action table of L09 and forgetting a user as an operation above 10,000 rows are open. The security tier has not yet run on phase C6 (Docker was unavailable)

## In short

Prism-RAG has **no accounts**. Someone else — the deployment's identity provider, or Prism AI Studio acting for a person or an app — has already established who is calling; Prism-RAG reads a **tenant** and a **principal** (a subject, its groups and its permissions) from the caller's access token, or from an API key that a principal made. It then decides, for every resource, whether that principal may act on it: tenant-wide permissions from the token, ownership, sharing and **grants** on datasets, memories, templates and skills, and the **access list** of each document, applied inside the retrieval pipeline and behind every tool so that no path returns what the caller may not read. Tenant isolation is enforced three times: in the application, by PostgreSQL row-level security, and in the scope every search and blob call carries.

## The caller

| Credential | Presented as | Gives |
|---|---|---|
| An access token | `Authorization: Bearer <JWT>` of one of the deployment's issuers (`Prism:Rag:Access:Issuers`) | The tenant (`tenant_id`), the subject (`sub`), groups (`groups`), tenant-wide permissions (`prism_permission`), roles (`roles`, or the older `prism_role`) that a role map turns into permissions, and the kind of principal (`prism_principal_kind`) |
| An API key | `Authorization: Bearer prk_<prefix>_<secret>`; the platform's `prismrag_…` keys are still accepted for one major version | The tenant, the subject that created the key, its permissions, optionally the datasets it is limited to |
| In process | The ambient principal the host opened with `KnowledgeScope.Begin(principal)` | The same as a token |

| Topic | Design |
|---|---|
| Validating a token | The host's authentication: issuer, audience (`prism-rag` by default), signature, expiry. Prism-RAG trusts no header for the tenant. A host that embeds Prism-RAG with its own scheme leaves `UseBearerAndKeyAuthentication()` out |
| Claim names | Configurable (`Prism:Rag:Access:Claims`), with the suite contract's as defaults; each issuer may override them for its own tokens. A token of an issuer that is not configured is refused |
| Keys | `POST /rag/v1/api-keys` with a name, permissions, an optional dataset scope and expiry; the value is shown once and stored as a SHA-256 hash with a lookup prefix. A key acts as the subject that created it, limited by its permissions. A validated key is cached for 60 seconds, and a revocation reaches every instance by an event. A tenant's first key is made against the database: `PrismRag.Migrator --bootstrap <tenant>` or `prism-rag admin bootstrap` |
| Who the caller is | `GET /rag/v1/whoami` answers the tenant, kind, subject, groups, permissions and dataset scope Prism-RAG read; retrieval and answer responses carry the same `identity` |
| A tenant's existence | A tenant is whatever a valid credential names, unless `Prism:Rag:Access:KnownTenantsOnly` is set and tenants are registered through `PUT /rag/v1/admin/tenants/{tenant}`. A suspended tenant's callers get `403 access.tenant_suspended`, an erasing tenant's `410 access.tenant_erasing` |
| Start-up | Fails only when there is no issuer and API keys are off |

The `X-Workspace-Id` header of the platform's clients is still read by the routes, as the tenant a key or token already names; it never chooses a tenant the credential does not.

## Permissions

| Level | Grants |
|---|---|
| Tenant-wide, from the credential | Permissions written `rag.<resource>.<action>`, such as `rag.knowledge.read`, `rag.knowledge.write`, `rag.admin.manage`; or roles the deployment maps to them (`Prism:Rag:Access:RoleMap`, over `owner`, `admin`, `editor`, `viewer`) |
| A resource grant | A role for a principal (`user:<subject>` or `group:<group>`) on a dataset, a memory, a template or a skill: `reader`, `editor` or `owner` (`PUT /rag/v1/grants`) |
| Ownership | The subject that created a resource is its owner (`ownerSubject`) |
| Sharing | A resource is private (its owner and grants) or shared with the tenant |

| Role on a dataset | May |
|---|---|
| `reader` | Retrieve from it; list and read its documents and chunks; read its artifacts and graph |
| `editor` | Those, and add, re-ingest and delete documents; edit chunks; link sources; run evaluation |
| `owner` | Those, and change its settings and pinned templates, grant others, delete it |

`IKnowledgeAuthorizer` decides: a tenant-wide permission that covers the action; ownership; sharing, for a read; the strongest grant of the subject or any of its groups; otherwise no. A key's dataset scope is intersected last. As built, the default implementation still decides through the platform's role matrix: the tenant-wide permissions reach it as a tenant role (`owner` for `rag.admin.manage`, `admin` for `rag.knowledge.write`, `editor` for `rag.knowledge.create`, `viewer` for any other). A host may replace the authoriser with `PrismRagBuilder.UseAuthorizer<T>()`.

A dataset the caller may not read is answered as "not found", exactly like one that does not exist (RAG-ACC-7). Every route declares its security scheme and the permission it needs; the architecture tests fail on one that does not, and `AuthorizationMatrixTests` answers every route for every principal as the matrix predicts.

## Document access lists

| Topic | Design |
|---|---|
| Where they come from | A connector with the permissions capability reports who may read each item: `user:<email>`, `group:<id or name>`, `domain:<domain>`, `anyone`. A caller may also set a document's access through the API |
| Mapping | `user:` and `group:` source principals are mapped by the host's `IPrincipalDirectory`. The default passes the source's names through, which works where the identity provider's subjects are the e-mail addresses the source reports and its groups are the source's groups; any other deployment supplies a directory (`UsePrincipalDirectory<T>()`; Prism AI Studio supplies its own). `anyone` opens the document; `domain:<d>` opens it only when `d` is one of the tenant's own domains. A principal the directory returns nothing for grants nobody, and the sync run counts it as unmapped |
| Stored | `documents.access_principals`, and on every record `acl_principals`: absent for an open document, else `restricted` and the principals |
| Enforced | The access step (150) of the pipeline, the chunk reader behind every tool, navigation, and the answer service through retrieval, always on the principal's subject and groups. A principal with read-all permission, and the dataset's owner, see a dataset whole |
| Compiled knowledge | An artifact carries the access of the documents it rests on: an entity is filtered to the contributions the caller may read; a community report is visible only to a caller who may read every document it rests on ([ADR-R12](decisions.md)) |
| A change | Patches the records in place, without re-indexing |

`AccessOnEveryPathTests`, generated from the route table and the MCP tool list, and `TCK-SEARCH` with string principals hold that every path applies the same filter; `InProcessTests` holds it for callers in process.

## Tenancy

| Layer | Mechanism |
|---|---|
| The application | The tenant is ambient, opened by middleware for a request and from the envelope for a job; a named query filter and a save guard on every tenant-owned entity |
| The database | Forced row-level security, policy `tenant_isolation`, on every tenant-owned table; the session settings `prism.tenant_id` and `prism.system_scope` set inside each transaction, under an application role that owns no table (`prismrag_app`, renamed `prism_rag_app` in C7.1). The in-process Prism Gateway refuses a role that can bypass row-level security |
| The stores | Every search call carries `IndexScope` with the tenant; every blob key starts with `t/{tenant}/` |
| Crossing | Only under the system scope, with a reason, for maintenance; an operator's request that acts on another tenant crosses through `TenantCrossing` |

## Content is data

| Threat | Answer |
|---|---|
| An instruction inside a document, a web result or a memory | Sources reach a model in delimited blocks after an instruction that they are reference material; content is never concatenated into instructions |
| A document that tries to act through a tool | The answer model has no tools; an extraction's model can call only deterministic, pure functions; nothing has an effect |
| Markup in content | The API returns text and structured positions; highlighting escapes every markup character and adds only its own `<em>` |
| A poisoned skill | A skill is written through the API by a principal with the editor role on it, and is never read from ingested content |
| A hostile file | Limits on size, count, archive expansion and pixels; the scanner; native parsing in a child process with limits |
| A hostile SQL question | The `sql` strategy's statement is validated: one `SELECT` over `rows`, no comment, modifying clause, system function or schema-qualified name, run read-only with a timeout (`SqlStatementInjectionTests`) |
| An unsupported answer | Citations are validated against what was supplied; the answer check removes and reports unsupported sentences |

An injection corpus of documents, web results and messages that carry instructions is part of the security suite; extending it to extraction, grading, the answer check and community reports is work package C7.4.

## Outbound calls

Connectors, URL import, web search, remote parsers and outbound webhooks call addresses a tenant supplied. Every such call goes through the guarded HTTP client: loopback, private, link-local and cloud metadata addresses are refused after resolving the name (IPv4 embedded in IPv6 included), unless the deployment allow-lists them, and every redirect is checked, at most 5. A response has 30 seconds and 10 MiB by default. An architecture test fails on a plugin that builds its own handler. The same guard is registered as Prism Gateway's endpoint guard, so a tenant's own model endpoint is held to the same rules.

## Secrets

A connector's credential is a reference to the secret store (`ISecretStore`: Data Protection with a purpose for each tenant by default, or a vault plugin). Prism-RAG's secret store is registered behind Prism Gateway's secret provider. A secret never appears in a log, a trace, an event, a job envelope, a stage result, an export or a model's context; the redactor masks known values and patterns. Keys are hashed, never stored in a form that can be shown again. The key-encryption key that protects both key rings (the secret store's and the hosts' own, which sign passage handles) is held outside the database.

## Request pipeline

`UsePrismRag()` adds, in order: the request's language, security headers (a content security policy, `X-Frame-Options`, `Referrer-Policy`, `Cache-Control: no-store`, HSTS outside development), forwarded headers from known proxies only, the exception handler (a problem document, never a stack trace), database availability (`503` within seconds when PostgreSQL does not answer), deprecation headers, CORS (an explicit list, empty by default, never with credentials), authentication where Prism-RAG's own is used, the principal, rate limits per credential, the tenant, concurrency per tenant, authorisation. Credentials over plain HTTP are refused outside development unless `Prism:Rag:Security:AllowPlainHttp` is set, which the host logs as a warning.

> **Open finding (F20 of the [threat-model review](threat-model-review.md)).** Four steps of this pipeline still choose the requests they apply to by the platform's path prefixes `/api`, `/openai` and `/mcp`: the rate limits (`RateLimitingMiddleware.LimitedPrefixes`), the body-size limits (`RequestLimitsMiddleware`), `Cache-Control: no-store` (`SecurityHeadersMiddleware`) and the `503` on an unavailable database (`DatabaseAvailabilityMiddleware`). Since the routes moved to `/rag/v1` in C6.6, and the reference host rewrites `/api/v1` to `/rag/v1` before the pipeline, they apply to `/mcp` only. Until it is fixed, the limits below are not enforced on the REST routes.

| Limit | Default |
|---|---|
| Management requests | 600 a minute for a tenant and a key |
| Retrieval and answers | 60 a minute, 20 at once |
| Uploads | 8 at once |
| Documents, storage, chunks, concurrent ingestion, datasets, memories | A tenant's limits, `PUT /rag/v1/admin/tenants/{tenant}/limits`, else `Prism:Rag:Limits`; `quota.exceeded` before work starts |
| Model tokens and cost | Prism Gateway's quotas; its refusal passes through with its code |

## Audit

`IKnowledgeAuditSink` receives a record of the suite's shape (tenant, actor, action, target, outcome, time, trace, details that refer to content by hash) for dataset, document access, grant, key, template, skill, source, memory-forgetting, tenant and index actions, refused actions (`access.denied`) and every use of the system scope. The default sink writes a structured log record; in the suite's host the sink is the audit store Prism-Agents ships, so a deployment has one trail. Prism-RAG keeps no audit table and no chain of its own any more: the platform's hash-chained log is the code Prism-Agents' store was extracted from. Retrievals are telemetry, not audit records.

## Erasure and export

| Operation | Does |
|---|---|
| Erase a tenant | `POST /rag/v1/admin/tenants/{tenant}:erase`, by an operator of another tenant (erasing one's own is refused, `tenant.erase_own`). The index dataset by dataset, the secrets, the blobs, the rows of every module in dependency order, a completeness check repeated up to three passes, then the tenant's own row. While it runs the tenant's callers get `410` and its queued jobs are dropped. An operation resource, resumable, with counts for each store and module |
| Forget an end user | `DELETE /rag/v1/memories/users/{subject}`, by that subject or a tenant administrator: their memory messages and items and their records, reported with counts. Documents are the organisation's and are not touched |
| Export a tenant | `POST /rag/v1/admin/tenants/{tenant}:export`: datasets with settings and pins, documents' metadata and content, templates, skills, artifacts, memories, sources without credentials, in one archive whose manifest is `prismrag.tenant-export`. No import route |
| Verify | `GET /rag/v1/admin/deletion-check?kind=tenant&tenant=…` reports what each store still holds |

## Related

- [Threat-model review](threat-model-review.md) · [Security hardening](../operate/security-hardening.md) · [Access and API keys](../guide/access-and-api-keys.md) · [Data-flow inventory](../operate/data-flow-inventory.md)
- Design: [design 08](../../../design/design/08-access-tenancy-and-security.md), [L09](../../../design/low-level-design/L09-access-and-security.md)
- [Security policy](../../../SECURITY.md)
