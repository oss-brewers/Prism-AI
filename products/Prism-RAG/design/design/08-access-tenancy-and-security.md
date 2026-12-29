# 08 — Access, Tenancy and Security

Who may read what in Prism-RAG, and what it does to stay safe. The platform had an Identity module with accounts, sign-in, second factors, provisioning and workspaces. The context layer has an Access module with none of those: it knows a tenant and a principal, because someone else already established both.

## 1. The caller

| Credential | Presented as | Gives |
|---|---|---|
| An access token | `Authorization: Bearer <JWT>` from one of the deployment's configured issuers (an identity provider, or Prism AI Studio acting for a person or an app) | The tenant (`tenant_id`, a string), the subject (`sub`), groups (`groups`), tenant-wide permissions (`prism_permission`) and roles (`roles`, or the older `prism_role`) that a role map turns into permissions, the kind of principal (`prism_principal_kind`) |
| An API key | `Authorization: Bearer prk_<prefix>_<secret>` (the platform's `prismrag_…` keys are read for one major version) | The tenant, the subject that created the key, its permissions, optionally the datasets it is limited to |
| In process | The ambient principal that the host set | The same as a token |

```csharp
public sealed record KnowledgePrincipal(TenantId Tenant, string Subject, PrincipalKind Kind)   // User, App, Key, Service, System
{
    public IReadOnlyList<string> Groups { get; init; } = [];
    public IReadOnlySet<string> Permissions { get; init; } = FrozenSet<string>.Empty;
    public IReadOnlyList<DatasetId>? DatasetScope { get; init; }      // a key limited to some datasets
}
```

| Topic | Design |
|---|---|
| Who validates a token | The host's authentication: issuer, audience (`prism-rag`), signature, expiry. Prism-RAG reads claims and trusts no header for the tenant |
| The claims' names | Configurable (`Prism:Rag:Access:Claims`), with the suite contract's as defaults; each issuer may override them for its own tokens |
| Several issuers | Each with its authority, audience and claim names. A token of an issuer that is not configured is refused. Start-up fails only when there is no issuer and keys are off |
| Keys | Stored as a SHA-256 hash with a lookup prefix; shown once; with an expiry and a last-use time. A key acts as the subject that created it, limited by its permissions. Managed by `POST /api-keys`, which needs the tenant-wide permission to manage keys; a validated key is cached for 60 seconds, and a revocation reaches every instance by an event. A deployment's first key is made against the database (`prism-rag admin bootstrap`) |
| Who the caller is | `GET /whoami` answers the tenant, the kind, the subject, the groups, the permissions and the dataset scope that Prism-RAG read from the credential; retrieval and answer responses carry the same `identity` |
| A tenant's existence | A tenant is whatever a valid credential names. The first write creates nothing special. A deployment that wants to admit only known tenants sets `Prism:Rag:Access:KnownTenantsOnly`, and tenants are then registered through the administration routes. A suspended tenant's callers are refused with `403`, an erasing tenant's with `410` |
| The system principal | For maintenance work: the scheduler, retention, erasure. It names its reason, which goes to the audit sink |

## 2. Permissions

### 2.1 The model

| Level | Grants |
|---|---|
| Tenant-wide, from the credential | `knowledge.read_all`, `knowledge.write_all`, `knowledge.admin` (limits, keys, erasure, webhooks, index maintenance), `templates.publish`, `sources.manage` |
| A resource grant, in `grants` | A role for a principal (a subject or a group) on a dataset, a memory, a template or a skill: `reader`, `editor`, `owner` |
| Ownership | The subject that created a resource is its owner |
| Sharing | A resource is `private` (its owner and grants) or `tenant` (readable by every principal of the tenant) |

| Role on a dataset | May |
|---|---|
| `reader` | Retrieve from it; list and read its documents and chunks; read its artifacts and graph |
| `editor` | Those, and add, re-ingest and delete documents; edit chunks; link sources; run evaluation |
| `owner` | Those, and change its settings and pinned templates, grant others, delete it |

### 2.2 The decision

```csharp
public interface IKnowledgeAuthorizer
{
    ValueTask<bool> IsAllowedAsync(KnowledgePrincipal principal, string action, ResourceRef resource, CancellationToken ct);
    ValueTask<IReadOnlyList<DatasetId>> ReadableDatasetsAsync(KnowledgePrincipal principal, IReadOnlyCollection<DatasetId>? among, CancellationToken ct);
}
```

The default implementation decides in this order: a tenant-wide permission that covers the action; ownership; sharing, for a read; the strongest grant of the subject or any of its groups; otherwise no. A key's `DatasetScope` is intersected last.

As built, the default implementation still decides with the platform's role matrix: the tenant-wide permissions (written `rag.<resource>.<action>`, or by the older names above) reach it as a tenant role, `owner` for `rag.admin.manage`, `admin` for `rag.knowledge.write`, `editor` for `rag.knowledge.create` and `viewer` for any other, and no role without a permission. Deciding by the per-action table of [L09](../low-level-design/L09-access-and-security.md), section 3, is open.

A host may replace it. Prism AI Studio does not need to: it sends tokens whose claims carry a person's tenant-wide role, and creates grants through the API for what a person shares.

`ReadableDatasetsAsync` is what `IDatasetCatalog` uses for retrieval's scope step. A dataset it does not return is "not found" to the caller, whether it does not exist or may not be read (RAG-ACC-7).

## 3. Document access lists

Unchanged in mechanism: the platform's design 07, section 3.3.

| Topic | Design | State |
|---|---|---|
| Where it comes from | A connector with the `Permissions` capability reports, for each item, who may read it: `user:<email>`, `group:<id or name>`, `domain:<domain>`, `anyone`. A caller may also set a document's access through the API | Stays |
| Mapping | Each `user:` and `group:` source principal is mapped to a principal of Prism-RAG by `IPrincipalDirectory`: the first `user:<subject>` or `group:<group>` of its kind that the directory returns is admitted. One for which nothing is returned is unmapped and grants nobody, and a sync run counts the unmapped. `anyone` opens the document; `domain:<d>` opens it only when `d` is one of the tenant's own domains (`tenants.own_domains`, set through `PUT /admin/tenants/{tenant}`), and any other domain grants nobody | Changed: the directory is a host interface, where it was the Identity module |
| Stored | `documents.access_principals`, and on every record of the document `acl_principals`: absent for an open document; otherwise the marker `restricted` and the principals, as `user:<subject>` and `group:<group>` | Changed: subjects and groups are the token's strings |
| Enforced | `AclFilterStep` adds to every search: the record has no `acl_principals`, or one of them is among the caller's principals, or the record's dataset is one the caller sees whole | Stays |
| Who sees a dataset whole | A principal with `knowledge.read_all`, and the dataset's owner | Stays |
| Everywhere | The same filter is applied by the chunk reader behind every tool, by navigation, and by the answer service through retrieval, always on `KnowledgePrincipal.AccessPrincipals`. `TCK-SEARCH` (with string principals) and `AccessOnEveryPathTests`, generated from the route table and the MCP tool list, hold it | Stays; compiled artifacts are added ([document 06](06-compiled-knowledge-and-memory.md), section 2.4) |
| A change | A change of a document's access patches its records in place, without re-indexing | Stays |

```csharp
public interface IPrincipalDirectory
{
    ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken ct);
}
```

The default passes the source's own names through: it maps `user:<x>` to `user:<x>` and `group:<x>` to `group:<x>`, so that it works where the identity provider's subject is the email address the source reports, or its groups are the source's groups. Groups are strings, as the token names them. Any other deployment supplies a directory, with `PrismRagBuilder.UsePrincipalDirectory<T>()`. Prism AI Studio supplies its own.

Access lists written before C6.3 are not rewritten: `user:<uuid>` principals still match, since owners and users kept their UUID's text as their subject (C6.2), and a principal that held a platform group's UUID grants nothing until a permissions sync re-reads the source.

## 4. Tenancy

Three layers, as the platform has them (its ADR-022).

| Layer | Mechanism |
|---|---|
| The application | The tenant is ambient, opened by middleware for a request and from the envelope for a job. Entities have a named query filter on it and a guard on save. No repository takes a tenant from its caller |
| The database | Forced row-level security, policy `tenant_isolation` over `tenant_id character varying(64)`, on the tenant-owned tables that had it before the baseline ([L02](../low-level-design/L02-database.md), section 2). The connection sets the tenant (`prism.tenant_id`) and the system scope (`prism.system_scope`) as session settings when it opens, under a role that owns no table, `prism_rag_app` (renamed from `prismrag_app` in C7.1). Prism Gateway refuses a role that can bypass row-level security |
| The stores | Every call to the search index carries an `IndexScope` with the tenant, a keyword string, which a provider must turn into a filter or a routing key. Every blob key starts with the tenant's prefix `t/{tenant}/`, and a key that does not is refused before the store is called |
| Crossing | Only under the system scope (`KnowledgeScope.BeginSystem`), with a reason, for maintenance: the collector, retention, migrations, erasure. A request handler never opens it: an operator's request that acts on another tenant crosses through `TenantCrossing` |

Prism Gateway is given the tenant as an argument on every model call. A model never receives content of another tenant, because a prompt is only ever assembled from the results of a scoped search.

## 5. Content is data

| Threat | Answer |
|---|---|
| An instruction inside a document, a web result or a memory | Sources reach a model in delimited blocks, after an instruction that they are reference material. An extraction's content is placed after the skill and the schema, in source blocks. Prism-RAG never concatenates content into instructions |
| A document that tries to exfiltrate through a tool | An extraction's model can call only deterministic, pure functions. The answer model has no tools. There is nothing to call |
| Markup in content | The API returns text and structured positions. Highlighting escapes every markup character of the source and adds only its own `<em>` |
| A poisoned skill | A skill is written by a principal with the editor role, and is never read from ingested content. An archive is checked as an upload is |
| A hostile file | Limits on size, count, archive expansion and pixels; the scanner; native parsing in a child process with limits; a second crash on the same input is final |
| A hostile address | Section 6 |
| An answer the sources do not support | Citations are validated against what was supplied; the answer check removes and reports unsupported sentences |

An injection corpus (documents, web results and messages that carry instructions) is part of the security tests: no extraction, answer or grade may follow one.

## 6. Outbound calls

Connectors, URL import, web search, remote parsers and outbound webhooks call addresses that a tenant supplied.

| Rule | Detail |
|---|---|
| The guard | Refuses loopback, private, link-local and cloud metadata addresses, after resolving the name, unless the deployment allow-lists them. Checks every redirect, of which at most 5 are followed |
| Limits | 30 seconds and 10 MiB for a response by default; 60 seconds for a URL import |
| One client | Every outbound call goes through the guarded HTTP client factory. An architecture test fails on a plugin that constructs its own handler |
| The suite's vectors | The guard is held to the suite contract's test vectors, with the guards of Prism-Agents and Prism AI Workflow |
| For Prism Gateway | The same guard is registered as the gateway's `IEndpointGuard`, so that a tenant's own model endpoint is checked by the same rules |

## 7. Secrets

| Rule | Detail |
|---|---|
| Held by reference | A connector's credential is a `SecretRef` in its row. The value is in the secret store |
| The store | `ISecretStore`, with plugins: Data Protection with a purpose for each tenant (the default), and vault services with envelope encryption |
| For Prism Gateway | Prism-RAG's secret store is registered behind the gateway's `ISecretProvider` |
| Never in | A log, a trace, an event, a job envelope, a stage result, an export, or a model's context. The redactor masks known secret values and patterns in what is logged |
| Keys | Hashed, never stored in a form that can be shown again |

## 8. Limits

| Limit | Scope | Enforced |
|---|---|---|
| Documents, storage bytes, chunks | A tenant | Before an upload or a sync item is accepted; `quota.exceeded` with the limit and the use |
| Concurrent ingestion runs | A tenant | At lease time, by the fair-share key and a cap |
| Requests | A tenant and a key: management 600 a minute, retrieval and answers 60 a minute with 20 at once, uploads 8 at once, by default | `429` with `Retry-After` |
| Tokens and cost | A tenant | By Prism Gateway. Its refusal passes through with its own code |
| A request's size, a question's length, `topN`, datasets in one retrieval | A request | Validation |

Limits are set through the administration routes, by the operator or by a host such as Prism AI Studio: `PUT /admin/tenants/{tenant}/limits` replaces a tenant's limits, and a kind it leaves out takes the defaults. A limit is the tenant's own, else the deployment's default in configuration (`Prism:Rag:Limits`), else the platform's default setting.

## 9. Audit

```csharp
public interface IKnowledgeAuditSink
{
    ValueTask WriteAsync(KnowledgeAuditRecord record, CancellationToken ct);
}
```

A record has the suite's audit shape: tenant, actor, action, target, outcome, time, trace, and details that refer to content by hash and never hold it.

| Action | When |
|---|---|
| `dataset.created`, `.updated`, `.deleted`, `.templates_changed` | — |
| `document.deleted`, `.access_changed` | Not each upload: ingestion has its own records |
| `grant.added`, `.removed`; `key.created`, `.revoked` | — |
| `template.published`, `.retired`; `skill.version_added` | — |
| `source.created`, `.credential_changed`, `.deleted`; `prune.confirmed` | — |
| `memory.user_forgotten` | With counts |
| `tenant.limits_changed`, `.erased`, `.exported` | — |
| `index.migrated`, `.rebuilt`; `dataset.reembedded` | — |
| `access.denied` | A refused action, with the action and resource kind |
| `system.scope` | Each use of the system scope, with its reason |

The default sink writes a structured log record. In the suite's host the sink is the audit store that Prism-Agents ships, so that a deployment has one trail. Prism-RAG keeps no chain of its own: the platform's hash-chained log is the code Prism-Agents' store was extracted from.

Retrievals are not audit records. They are telemetry, and where the host wants them recorded, the caller that ran them (an agent's run, an app's session) records them.

## 10. Erasure and export

| Operation | Does |
|---|---|
| Erase a tenant | `POST /admin/tenants/{tenant}:erase`, by an operator in their own tenant (erasing one's own tenant is refused). In order: the index, dataset by dataset; the secrets, deleted from the store before their rows; the blobs under its prefix; the rows of every module in dependency order; a completeness check, repeated up to three passes; the tenant's own row last. While it runs, the tenant's callers get `410` and its queued jobs are dropped. It is an operation resource, resumable, and reports counts for each store and module. `ITenantDataEraser` implementers do the work, one for each module and store, since no cascade from a `workspaces` table exists |
| Forget a user | Section 4.4 of document 06. Documents are an organisation's, not a user's, and are not touched. It runs in the request; an operation for a user with more than 10,000 rows is open |
| Export a tenant | Datasets with their settings and pins, documents' metadata and content, templates, skills, artifacts, memories, sources without credentials. `ITenantExportContributor`s of each module (Memory, Templates, Connectors and Compilation among them) write to one archive, whose manifest is `prismrag.tenant-export`. There is no import route; the import tool is pending, an owner's decision |
| Verify | A deletion probe for each store reports what remains (`GET /admin/deletion-check?kind=tenant&tenant=…`), and the operation is complete only when each reports nothing |
