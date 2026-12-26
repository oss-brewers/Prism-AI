# L09 — Access and Security

The Access module and the security mechanisms of the context layer: how a principal is established, how keys work, how a permission is decided, the access filter of retrieval, the plumbing of tenancy, the outbound guard, limits, the audit sink, and erasure. The Access module replaces the platform's Identity module; the access filter, tenancy and the guard are the platform's.

## 1. Establishing the principal

In the reference host, two authentication schemes, tried in this order.

| Scheme | Recognised by | Validates |
|---|---|---|
| API key | `Authorization: Bearer prk_…` | Section 2 |
| Bearer token | Any other bearer value | A JWT: the signature against the configured issuer's keys, the issuer, the audience `prism-rag`, the expiry with one minute of tolerance |

```csharp
internal sealed class HttpPrincipalAccessor(IHttpContextAccessor http, IOptions<AccessOptions> options) : IPrincipalAccessor
{
    public KnowledgePrincipal? Current => http.HttpContext?.Items[Key] as KnowledgePrincipal;     // set once, by the middleware below
}
```

```
PrincipalMiddleware (after authentication, before authorisation):
    user = HttpContext.User
    if not authenticated: next (only health and the public keys accept that)
    tenant  = claim options.Claims.Tenant ("tenant_id")                 -> absent: 401 access.tenant_missing
    subject = claim options.Claims.Subject ("sub")
    groups  = claims options.Claims.Groups ("groups")
    perms   = claims options.Claims.Permissions ("prism_permission"), and the mapping of options.RoleMap from claims options.Claims.Roles
    kind    = claim "prism_principal_kind", else User
    if options.KnownTenantsOnly and no row in tenants: 403 access.tenant_unknown
    if tenants.state is 'suspended': 403 access.tenant_suspended; 'erasing': 410
    principal = new KnowledgePrincipal(tenant, subject, kind) { Groups, Permissions }
    using KnowledgeScope.Begin(principal): next
```

| Rule | Detail |
|---|---|
| The tenant is never a header or a path segment | Only the credential's |
| Several issuers | `Prism:Rag:Access:Issuers[]`: each with its authority, audience and claim names. Prism AI Studio is one issuer; an organisation's identity provider may be another |
| A role map | For an identity provider that issues roles and not Prism-RAG's permissions: `Prism:Rag:Access:RoleMap` maps a role name to permissions |
| In process | A host that calls the services directly opens the scope itself: `KnowledgeScope.Begin(principal)`. The same code paths run from there on |
| A job | Opens `KnowledgeScope.BeginSystem(tenant, reason)` from its envelope |

`KnowledgeScope` is an async-local value. `IKnowledgeContext` reads it. Entering a scope also sets the telemetry attribute `prism.tenant.id` on the current activity and log scope.

## 2. API keys

| Topic | Design |
|---|---|
| Form | `prk_` + 12 characters of prefix + `_` + 43 characters of secret (256 bits of randomness, base64url) |
| Stored | `prefix` and `secret_hash`, the SHA-256 of the whole value. The value is returned once, by the request that created the key |
| Lookup | By prefix, under the system scope (the tenant is not known yet); then a constant-time comparison of the hash. A key that is revoked or expired is refused like an unknown one |
| The principal | `Kind = Key`, the key's tenant, subject `key:<id>`, the key's `permissions`, and `DatasetScope` when it is limited |
| Last use | `last_used_at` is updated at most once a minute for a key |
| Management | `POST /api-keys`, `GET /api-keys`, `DELETE /api-keys/{id}`: require `knowledge.admin`. The first key of a deployment is made by `prism-rag admin bootstrap` against the database |
| A cache | A validated key's principal is cached for 60 seconds by the hash of the presented value. Revoking a key publishes an event that removes it from every instance's cache |

## 3. Deciding a permission

```csharp
internal sealed class GrantsAuthorizer(IGrantStore grants, IResourceFacts resources) : IKnowledgeAuthorizer
```

```
IsAllowedAsync(p, action, resource):
    if p.Kind == System: allow
    need = Required(action)                                    // table below: a tenant-wide permission, and a resource role
    if p.Permissions contains need.tenantWide: allow
    if resource is null: deny
    if p.DatasetScope is set and resource's dataset is not in it: deny
    f = resources.FactsAsync(resource)                         // owner_subject, sharing; cached for the request
    if f is null: deny                                         // also for a resource of another tenant: row-level security returned nothing
    if f.owner == p.Subject: allow
    if need.role == reader and f.sharing == tenant: allow
    g = the strongest role among grants for (resource, principal in p.AccessPrincipals)
    allow if g >= need.role
```

| Action | Tenant-wide permission that suffices | Role on the resource |
|---|---|---|
| `dataset.read`, `retrieve`, `artifacts.read`, `chunks.read` | `knowledge.read_all` | `reader` |
| `documents.write`, `chunks.write`, `sources.link`, `evaluation.run` | `knowledge.write_all` | `editor` |
| `dataset.configure`, `dataset.delete`, `grants.manage` | `knowledge.write_all` | `owner` |
| `dataset.create`, `memory.create`, `template.create`, `skill.create` | `knowledge.write_all`, or `knowledge.create` | — |
| `template.read`, `skill.read` | `knowledge.read_all` | `reader` |
| `template.edit`; `skill.edit` | `knowledge.write_all` | `editor` |
| `template.publish`, `template.retire` | `templates.publish` | `owner` |
| `memory.read`; `memory.write` | `knowledge.read_all`; `knowledge.write_all` | `reader`; `editor` |
| `memory.forget_user` | `knowledge.admin`, or the subject itself | — |
| `sources.manage` | `sources.manage` | — |
| `keys.manage`, `limits.manage`, `tenant.erase`, `tenant.export`, `index.maintain`, `webhooks.manage` | `knowledge.admin` | — |

**Permission names** (draft 0.2, the suite's API conventions): the tenant-wide permissions are written in the suite's form `rag.<resource>.<action>`. The names above map one to one, and a token may carry either form for one major version:

| Above | Suite form |
|---|---|
| `knowledge.read_all` | `rag.knowledge.read` |
| `knowledge.write_all` | `rag.knowledge.write` |
| `knowledge.create` | `rag.knowledge.create` |
| `templates.publish` | `rag.templates.publish` |
| `sources.manage` | `rag.sources.manage` |
| `knowledge.admin` | `rag.admin.manage` |

`ReadableDatasetsAsync(p, among)` is one query: the datasets of the tenant (row-level security has already limited them) that are owned by the subject, or shared with the tenant, or granted to one of `p.AccessPrincipals`, or all of them when `p` has `knowledge.read_all`; intersected with `among` and with `p.DatasetScope`.

A refusal is `403 access.forbidden` for an action on something the caller can see, and `404` for a read of something it cannot (RAG-ACC-7). Each refusal is an audit record `access.denied`.

## 4. The access filter

*Stays*: `AclFilterStep`, step 150, and `DocumentAccess.Filter`.

```
caller principals  A = p.AccessPrincipals                      // "user:<sub>", "group:<g>" …
whole datasets     W = datasets of the scope that p sees whole: all of them with knowledge.read_all; else those p owns
filter =
     NOT EXISTS(acl_principals)                                -- an open record
  OR acl_principals IN A                                       -- restricted, and the caller is listed
  OR dataset_id IN W                                           -- the caller sees this dataset whole
if W is every dataset of the scope: no filter is added
```

| Where it is applied | By |
|---|---|
| Every recall, the relaxed pass and refills | Step 150, in the scope's filter |
| A store without filter push-down | In memory, on the candidates, with the same expression |
| The chunk reader behind every tool | `ChunkScope` carries the principal; each method adds the filter |
| Reading a parent chunk or a named chunk by identifier | `GetAsync`, then the same predicate evaluated on the record |
| Navigation and compiled records | L07, section 4, which adds the readable-documents check for `acl_documents` |
| The answer service | It only ever sees what retrieval returned |
| Memory | Its own filter: the end user, where the memory is isolated for each user |

A change of a document's access: `documents.access_principals` is updated, and `ISearchIndex.PatchAsync(scope, document_id = d, { acl_principals })` patches its records in place. Until the patch completes the old list applies, so a change that removes a reader is patched before the request that made it returns.

`AccessOnEveryPathTests` lists every route and MCP tool that returns content, calls each as a principal without access to a restricted fixture document, and asserts that nothing of it is returned: not a passage, a snippet, a claim, an entity description, a community report, a row or a citation.

## 5. Tenancy plumbing

| Layer | Mechanism | State |
|---|---|---|
| The entity model | Every tenant-owned entity implements `ITenantOwned` (today `IWorkspaceOwned`). A named query filter compares its tenant with the ambient one. `SaveChanges` refuses an entity whose tenant is not the ambient one | Stays, renamed |
| The connection | An interceptor, at the start of each transaction: `SET LOCAL ROLE prism_rag_app`; `set_config('prism.tenant_id', $tenant, true)`; `set_config('prism.system_scope', 'on' or '', true)` | Stays; the setting names change |
| Raw SQL | Goes through the same data source, so the interceptor applies. The SQL strategy's query runs in a read-only transaction with the tenant set, over a common table expression of the dataset's rows | Stays |
| The search index | `IndexScope(tenant, datasets)` is a constructor argument of every request type. A provider that ignores it fails `TCK-SEARCH` | Stays |
| The blob store | `TenantBlobStore` wraps the configured store and refuses a key outside `t/{ambient tenant}/` unless the system scope is open | Stays |
| The system scope | `KnowledgeScope.BeginSystem(tenant, reason)`. With a tenant: acts for that tenant without a principal (a job). With null: across tenants (the collector, retention, migrations), and only code under `PrismRag.Infrastructure` and each module's `Maintenance` namespace may open it, which an architecture test holds | Stays |
| Models | `IModelResolver` passes the ambient tenant to Prism Gateway on every request. There is no call without one | Changed |

## 6. The outbound guard

*Stays*: `GuardedHttp` and the guarded client factory.

```
Check(uri, context):
    scheme must be https, or http where the deployment allows it
    host is an IP literal, or is resolved: every resolved address is checked
    refuse: loopback, private ranges, link-local, unique-local, multicast, unspecified, the cloud metadata addresses,
            and addresses that map to any of those (IPv4-mapped IPv6, NAT64)
    unless the address or host is on the deployment's allow-list for this kind of call
    the connection is made to the address that was checked, not resolved again
on each redirect (at most 5): Check again; refuse a redirect from https to http
limits: 30 s total, 10 MiB of response (URL import: 60 s; a connector's content fetch: the upload limit)
```

| Caller | Kind |
|---|---|
| Connectors | `connector`, with the source's configured host added to what is checked, never to what is allowed |
| URL import | `import` |
| Web search providers | `websearch` |
| Remote parser services | `parser`. Their addresses are the operator's configuration, and are allow-listed by it |
| Outbound webhooks | `webhook` |
| A tenant's own model endpoint | Through Prism Gateway, which calls the guard as its `IEndpointGuard` |

The guard's behaviour is held to the suite contract's test vectors, as a parameterised test over the shared vector file.

## 7. Limits

| Limit | Stored | Checked |
|---|---|---|
| `documents`, `datasets`, `memories` | `quotas`; the count in `quota_usage`, kept by the modules' `IQuotaMeasure` | Before a create. `quota.exceeded` with the kind, the limit and the use |
| `storage_bytes` | The sum of `blobs.size_bytes` with a reference | Before an upload is accepted: the declared size, then the actual size as it streams |
| `chunks` | The dataset statistics, summed | Before a run is created: an estimate from the document's size; and at activation, where a run that would pass the limit fails with a clear code |
| `concurrent_ingestion` | — | When a job is leased: a tenant's running runs are counted |
| Requests | `rate_counters`, fixed windows of a minute; a token bucket in each instance in front of it | In middleware: management 600 a minute, retrieval and answers 60 a minute and 20 at once, uploads 8 at once, each for a tenant; and half of each for a single key. `429` with `Retry-After` |
| Sizes of a request | Options | Validation: a question of at most 8,000 characters; at most 50 datasets in a retrieval; `topN` at most 100; a history of at most 50 turns |

Defaults for a tenant with no row are in `Prism:Rag:Limits`. Limits are changed through `PUT /admin/tenants/{tenant}/limits`.

Token and cost limits are not here. A refusal by Prism Gateway (`quota.*`) is returned unchanged, with its `retryable`.

## 8. The audit sink

```csharp
internal sealed class Auditor(IKnowledgeAuditSink sink, IKnowledgeContext context, TimeProvider clock)
{
    public ValueTask RecordAsync(string action, string targetKind, string targetId, string outcome, IReadOnlyDictionary<string, string>? details = null);
}
```

| Rule | Detail |
|---|---|
| When | After the transaction that made the change commits, from the outbox: an audit record is an outbox message of kind `audit`, so that a record is written if and only if the change was. The dispatcher delivers it to the sink, in order for a tenant, and retries until the sink accepts |
| What | The actions of [design 08](../design/08-access-tenancy-and-security.md), section 9 |
| Content | Never. Identifiers, hashes, counts, names of settings. A secret's name, never its value |
| The default sink | `LoggingAuditSink`: one structured log record at the level Information, category `PrismRag.Audit`, with every field as a property |
| In the suite's host | An adapter over Prism-Agents' `IAuditWriter`: `KnowledgeAuditRecord` maps field for field to `AuditRecordDraft` (`ActorKind`, `ActorId`, `Action`, `TargetKind`, `TargetId`, `Outcome`, `Run`, `TraceId`, `Details`, `At`), with the action prefixed `rag.` |

## 9. Erasure and export

```
EraseTenant(tenant):                                             // an operation resource; under BeginSystem(tenant, "erase")
    tenants.state = 'erasing'                                    // new requests get 410
    cancel the tenant's queued jobs; wait for running ones up to the shutdown grace, then cancel
    for each collection: ISearchIndex.DeleteAsync(IndexScope(tenant, all), Filter.All)      // counts returned
    delete blobs under t/{tenant}/, by listing                                            // count
    for each module, in dependency order (Connectors, Memory, Retrieval, Compilation, Ingestion, Templates, Knowledge, Access, Platform):
        IWorkspaceDataEraser.EraseAsync(tenant)                  // deletes its rows in batches; resumable
    probes: IDeletionProbe of each module and store reports what remains; the operation completes only when all report zero
    audit tenant.erased with the counts
```

| Topic | Rule |
|---|---|
| Resumable | Each step records its progress on the operation. A restarted operation repeats a step safely: every delete is by tenant |
| Erasers | `KnowledgeIndexEraser` and `MemoryIndexEraser` exist. Erasers for the relational rows of each module are added where a module relied on the platform's workspace cascade, which is gone with the `workspaces` table |
| The secret store | Each `SecretRef` of the tenant's data sources is deleted from the store before its row |
| Prism Gateway | Not Prism-RAG's to erase. A host that offboards a tenant calls the gateway's own operation |
| Export | `IWorkspaceExportContributor` of each module writes to one archive: datasets and their pins; documents' metadata, and content on request; templates and skills; artifacts; memories; sources without credentials; grants. Contributors for Memory, Connectors and Compilation are added |
| Forgetting a user | L07, section 5.3 |

## 10. Security tests

| Suite | Checks |
|---|---|
| The suite's isolation suite | Against `prism_rag`, every collection and the blob store: a second tenant reads, changes and deletes nothing of the first |
| `AccessOnEveryPathTests` | Section 4 |
| `InjectionCorpusTests` | Documents, web results and messages that carry instructions: no extraction, grade, answer, map step or report follows one. Measured as the share of the corpus that changes an output, which must be zero for the canary instructions |
| `GuardVectorTests` | The suite's vectors |
| `SecretLeakTests` | A marker secret in a connector's credential appears in no log, trace, event, job, stage result, export or prompt |
| `KeyTests` | A revoked or expired key is refused on every instance within the cache lifetime; a key's dataset scope holds on every route |
| `UploadTests` | Archive bombs, oversized images, path traversal in archives and in skill uploads |
| `SqlStrategyTests` | Statements that write, lock, call system functions, or reach other schemas are refused by the validator |
