# 08 — Access, Tenancy and Security

Who may read what in Prism-RAG, and what it does to stay safe. The platform had an Identity module with accounts, sign-in, second factors, provisioning and workspaces. The context layer has an Access module with none of those: it knows a tenant and a principal, because someone else already established both.

## 1. The caller

| Credential | Presented as | Gives |
|---|---|---|
| An access token | `Authorization: Bearer <JWT>` from the deployment's identity provider, or from Prism AI Studio acting for a person or an app | The tenant (`tenant_id`), the subject (`sub`), groups (`groups`), tenant-wide roles and permissions (`prism_permission`), the kind of principal |
| An API key | `Authorization: Bearer prk_<prefix>_<secret>` | The tenant, a scope of permissions, optionally the datasets it is limited to |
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
| The claims' names | Configurable (`Prism:Rag:Access:Claims`), with the suite contract's as defaults |
| Keys | Stored as a SHA-256 hash with a lookup prefix; shown once; with an expiry and a last-use time. Managed by `POST /api-keys`, which needs the tenant-wide permission to manage keys |
| A tenant's existence | A tenant is whatever a valid credential names. The first write creates nothing special. A deployment that wants to admit only known tenants sets `Prism:Rag:Access:KnownTenantsOnly`, and tenants are then registered through the administration routes |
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

A host may replace it. Prism AI Studio does not need to: it sends tokens whose claims carry a person's tenant-wide role, and creates grants through the API for what a person shares.

`ReadableDatasetsAsync` is what `IDatasetCatalog` uses for retrieval's scope step. A dataset it does not return is "not found" to the caller, whether it does not exist or may not be read (RAG-ACC-7).

## 3. Document access lists

Unchanged in mechanism: the platform's design 07, section 3.3.

| Topic | Design | State |
|---|---|---|
| Where it comes from | A connector with the `Permissions` capability reports, for each item, who may read it: `user:<email>`, `group:<id or name>`, `domain:<domain>`, `anyone`. A caller may also set a document's access through the API | Stays |
| Mapping | Each source principal is mapped to a principal of Prism-RAG by `IPrincipalDirectory`. One that cannot be mapped grants nobody. `anyone`, or a domain the tenant lists as its own, opens the document | Changed: the directory is a host interface, where it was the Identity module |
| Stored | `documents.access_principals`, and on every record of the document `acl_principals`: absent for an open document; otherwise the marker `restricted` and the principals, as `user:<subject>` and `group:<group>` | Changed: subjects and groups are the token's strings |
| Enforced | `AclFilterStep` adds to every search: the record has no `acl_principals`, or one of them is among the caller's principals, or the record's dataset is one the caller sees whole | Stays |
| Who sees a dataset whole | A principal with `knowledge.read_all`, and the dataset's owner | Stays |
| Everywhere | The same filter is applied by the chunk reader behind every tool, by navigation, and by the answer service through retrieval. `TCK-SEARCH` and a route-by-route security test hold it | Stays; compiled artifacts are added ([document 06](06-compiled-knowledge-and-memory.md), section 2.4) |
| A change | A change of a document's access patches its records in place, without re-indexing | Stays |

```csharp
public interface IPrincipalDirectory
{
    ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken ct);
}
```

The default maps `user:<x>` to `user:<x>` and `group:<x>` to `group:<x>`: it works where the identity provider's subject is the email address the source reports, or its groups are the source's groups. Any other deployment supplies a directory. Prism AI Studio supplies its own.

## 4. Tenancy

Three layers, as the platform has them (its ADR-022).

| Layer | Mechanism |
|---|---|
| The application | The tenant is ambient, opened by middleware for a request and from the envelope for a job. Entities have a named query filter on it and a guard on save. No repository takes a tenant from its caller |
| The database | Forced row-level security on every tenant-owned table. The connection sets the tenant as a session setting inside each transaction, under a role that owns no table |
| The stores | Every call to the search index carries an `IndexScope` with the tenant, which a provider must turn into a filter or a routing key. Every blob key starts with the tenant's prefix, and a key that does not is refused before the store is called |
| Crossing | Only under `SystemScope`, with a reason, for maintenance: the collector, retention, migrations, erasure |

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

Limits are set through the administration routes, by the operator or by a host such as Prism AI Studio. A deployment's defaults are in configuration.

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
| Erase a tenant | Every row of the tenant in every table; every record with the tenant in every collection, by a filtered delete; every blob under its prefix; its cache rows. It is an operation resource, resumable, and reports counts for each store. `IWorkspaceDataEraser` implementers of each module do the work, as today, and Compilation, Connectors, Templates and Memory gain theirs where the platform had none |
| Forget a user | Section 4.4 of document 06. Documents are an organisation's, not a user's, and are not touched |
| Export a tenant | Datasets with their settings and pins, documents' metadata and content, templates, skills, artifacts, memories, sources without credentials. Contributors of each module write to one archive; Memory, Connectors and Compilation gain contributors the platform lacked |
| Verify | A deletion probe for each store reports what remains, and the operation is complete only when each reports nothing |
