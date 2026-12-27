# Phase C6 — Access and the Contract

**Goal:** Prism-RAG takes its callers from any identity provider, knows a tenant as an opaque string, applies document access everywhere, can be offboarded by a host, and publishes its API as a contract. This phase can run beside C4 and C5 once the carve-out is done.

**Work packages:** 6 · **Engineer-weeks:** 6.5 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| C6.1 | The tenant becomes a string | L | C3.7 |
| C6.2 | Callers: issuers, claims and keys | M | C6.1 |
| C6.3 | Document access with subjects, on every path | M | C6.2 |
| C6.4 | The missing routes | S | C6.2 |
| C6.5 | Lifecycle for a host: limits, erasure, export | M | C6.1 |
| C6.6 | The server package, the published description and the clients | M | C6.4; C5.7 for the full surface |

**Exit:** the gaps `RAG-META`, `RAG-USER` and `RAG-FORGET` that Prism-Agents recorded are closed; a consumer can pin a version of the API.

---

### C6.1 — The tenant becomes a string

**Requirements:** RAG-ACC-2, RAG-PLT-3, RAG-DEP-5 · **From:** K1.4, K7.1 · **Depends on:** C3.7 · **Size:** L

| | |
|---|---|
| Starts from | `BuildingBlocks/PrismRag.SharedKernel/Ids` (`WorkspaceId`, a wrapper of `Guid`; `UserId`); the 115 files of the kept code that name `WorkspaceId`; `Infrastructure/Tenancy/WorkspaceScope.cs`, `WorkspaceData.cs`, `WorkspaceRowEraser.cs`; `Infrastructure/Persistence/RelationalDialect.cs` (`EnableWorkspaceRls`, the settings `prismrag.workspace_id` and `prismrag.scope`); `IWorkspaceOwned`; `BlobKey`'s `ws/{workspace}` prefix; `IndexScope`; job envelopes |
| Code | `TenantId(string)` in the shared kernel, validated as L01, section 1; `WorkspaceId` removed, and the compiler finds every use. `UserId` removed from the kept code: owners and actors are subjects, strings. `IWorkspaceOwned` becomes `ITenantOwned`; `WorkspaceScope` is absorbed by `KnowledgeScope`. A migration, table by table: `workspace_id uuid` becomes `tenant_id text` (`ALTER COLUMN … TYPE text USING workspace_id::text`, then a rename), and `owner_user_id` becomes `owner_subject text` the same way, with every index, unique constraint and policy on those columns recreated; the policy becomes `tenant_isolation` on the settings `prism.tenant_id` and `prism.system_scope`, behind one constant; the application role becomes `prism_rag_app`. Records of the search store carry the tenant as a keyword already: a search migration rewrites the field's name where a provider named it after the workspace. Blob keys: new keys use `t/{tenant}/`; a storage operation moves existing development blobs. Job envelopes, outbox rows and cache keys carry the string |
| Tests | `TenantIdTests`: the accepted and refused forms; ordinal comparison · `TenantColumnTests` (architecture): every tenant-owned table has `tenant_id text` and forced row-level security with the policy's name · `TenantMigrationTests`: a database with data under workspace UUIDs migrates, and every row is readable under the tenant whose identifier is that UUID as text · the suite's isolation suite, with tenants named `acme` and `northwind` in place of UUIDs · every existing suite |
| Verify | Every tier: `ci-pr`, `test-component`, `test-conformance`, `test-integration`, `test-security`, `test-chaos`, `test-eval`, `test-parity` |
| Done when | No type, column, setting or key of the kept code is named after a workspace or holds a UUID for a tenant. A tenant named by an arbitrary valid string works end to end |

This is the widest change of the plan by files touched, and the narrowest by behaviour. It is one package so that the solution is never half in each form. It comes after the carve-out so that it touches 115 files and not the 300 or more it would have touched before.

### C6.2 — Callers: issuers, claims and keys

**Requirements:** RAG-ACC-1, RAG-ACC-5, RAG-ACC-6, RAG-HST-2 · **From:** K6.1 · **Depends on:** C6.1 · **Size:** M

| | |
|---|---|
| Starts from | The Access module of C3.4: `PrincipalMiddleware`, `HttpPrincipalAccessor`, the key store |
| Code | `AccessOptions` (L11, section 1): permissions read in the suite form `rag.<resource>.<action>` and in the older names for one major version (L09, section 3); several issuers, each with authority, audience and claim names; the role map; `KnownTenantsOnly`. The tenant claim is read as a string. `prism_principal_kind` and app principals. Keys in the form `prk_<prefix>_<secret>`, with the validated-principal cache and its invalidation event. `GET /whoami`; `PUT` and `DELETE /grants`; `POST`, `GET`, `DELETE /api-keys`; `prism-rag admin bootstrap`, which makes the first key. `Identity` on retrieval and answer responses is filled from the principal. `PrismRagBuilder.UseAuthorizer<T>()` |
| Tests | `IssuerTests`: tokens of two configured issuers are accepted, one of a third refused; a wrong audience refused; claim names are configurable · `RoleMapTests` · `KeyTests`: the form; shown once; a revoked key is refused on a second instance within the cache's lifetime · `WhoamiTests` · `RetrievalIdentityTests`: a user sees what its grants allow, a key what its scope allows, and the response names which |
| Verify | `test-unit`, `test-component`, `test-security`, `openapi-check` |
| Done when | A token of an identity provider that Prism-RAG has never seen a user of is enough to retrieve as that user. `RAG-USER` is closed |

### C6.3 — Document access with subjects, on every path

**Requirements:** RAG-ACC-4, RAG-SRC-4, RAG-HST-6, RAG-SEC-2 · **From:** K6.1 · **Depends on:** C6.2 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Knowledge/.../Domain/DocumentAcl.cs`, `Application/DocumentAccess.cs`; `Modules/Retrieval/.../Pipeline/AccessSteps.cs` (`AclFilterStep`); `IPrincipalDirectory` and its pass-through default (C3.4); the Google Drive connector, the one that reports permissions today |
| Code | `acl_principals` holds `user:<subject>` and `group:<group>` as the token names them; a search migration rewrites development data. `DocumentAcl` maps source principals through `IPrincipalDirectory`; `tenants.own_domains` decides which `domain:` principals open a document; an unmapped principal grants nobody, and the count of unmapped principals is on the sync run. `PrismRagBuilder.UsePrincipalDirectory<T>()`. A sync run of kind `permissions` re-reads access without content. `KnowledgePrincipal.AccessPrincipals` is what every filter matches |
| Tests | `DocumentAclTests`: with a directory supplied, and with the default; `anyone`; an own domain; an unmapped principal · `AccessOnEveryPathTests`: generated from the route table and the MCP tool list: every route and tool that returns content is called by a principal without access to a restricted fixture document, and nothing of it comes back, as a passage, a snippet, a claim, an entity description, a community report, a row, a citation or a parsed block. A new content route without a case in this test fails the test · `TCK-SEARCH`: the access filter with string principals |
| Verify | `test-unit`, `test-component`, `test-conformance`, `test-security` |
| Done when | Access lists work with an identity provider's own subjects and groups, and a test that knows every route holds that no path skips them |

### C6.4 — The missing routes

**Requirements:** RAG-MEM-5, RAG-RET-13, RAG-SEC-6, RAG-DEP-4 · **From:** K6.2 · **Depends on:** C6.2 · **Size:** S

| | |
|---|---|
| Starts from | `IChunkReader.ListAsync` and `SearchMetadataAsync`, reachable only as MCP tools and agent tools; `Modules/Memory/.../Application/Memories.cs`, `ForgettingPolicy.cs`, where items are forgotten one at a time; the interim measures in Prism-Agents' connection package |
| Code | `POST /tools/read-chunks` and `POST /tools/search-metadata` (if C5.7 has not added them yet, they are added here with the route group). `IMemoryService.ForgetUserAsync` (L07, section 5.3) and `DELETE /memories/users/{subject}`, in the request for a small memory and as an operation above 10,000 rows; the indexes on (`tenant_id`, `end_user`). The audit record `memory.user_forgotten` |
| Tests | `MetadataSearchRouteTests`, `ChunkReadRouteTests` · `MemoryForgetUserTests`: a user's messages, items and records are gone from every memory of the tenant; another user's are not; an item with sources of both users keeps the other's; a second call reports zeros; the permission |
| Verify | `test-unit`, `test-component`, `test-security`, `openapi-check` |
| Done when | `RAG-META` and `RAG-FORGET` are closed. A note is sent to Prism-Agents' plan that its interim measures can go |

### C6.5 — Lifecycle for a host: limits, erasure, export

**Requirements:** RAG-OPS-1 to RAG-OPS-3, RAG-OPS-5 · **From:** K6.4 · **Depends on:** C6.1 · **Size:** M

| | |
|---|---|
| Starts from | The Platform module after C3.5; `IWorkspaceDataEraser` with its two implementers (`KnowledgeIndexEraser`, `MemoryIndexEraser`), `IWorkspaceExportContributor` with two (`KnowledgeExportContributor`, the pipeline one, gone), `IDeletionProbe` with one; `Infrastructure/Tenancy/WorkspaceRowEraser.cs`; the cascade from the `workspaces` table, which no longer exists |
| Code | The lifecycle interfaces renamed for tenants. Erasers for the relational rows of every module, in the dependency order of L09, section 9, since no cascade does it; the search and blob erasers by tenant; secret references deleted from the store before their rows. Deletion probes for each module and each store. `POST /admin/tenants/{tenant}:erase` and `:export` as operations that resume; the tenant's state `erasing`, which refuses requests. Export contributors for Templates (templates and skills), Memory, Connectors (without credentials) and Compilation. `PUT /admin/tenants/{tenant}/limits`; `ITenantLimits` reads `quotas` with the defaults of `Prism:Rag:Limits`. The jobs `tenant.erase` and `tenant.export` |
| Tests | `ErasureTests`: after an erasure, a scan of every table, every collection and the blob prefix finds nothing of the tenant, and another tenant's data is untouched; an erasure interrupted at each step resumes and completes · `ExportTests`: a tenant exported and imported into an empty deployment retrieves the same passages for the fixture questions · `LimitTests`: each limit, with and without a stored row |
| Verify | `test-unit`, `test-component`, `test-integration`, `test-security` |
| Done when | A host can offboard a tenant through Prism-RAG's interface alone, and prove that nothing remains |

### C6.6 — The server package, the published description and the clients

**Requirements:** RAG-API-1 to RAG-API-3, RAG-API-5, RAG-API-7, RAG-API-10, RAG-HST-7 · **From:** K6.3 · **Depends on:** C6.4; C5.7 for the full surface · **Size:** M

| | |
|---|---|
| Starts from | `Hosts/PrismRag.Api`: `ApiHost.cs`, `Mcp/*`, `ExternalRetrieval/*`, the OpenAPI transformers; `Infrastructure/Api/EndpointModules.cs` (`MapApiGroup`); `openapi/v1.json`; `Clients/PrismRag.Client`, `prismrag-client-ts`, `prismrag-client-python`; the targets `openapi-check`, `api-check`, `python-client` |
| Code | A new project `Server/PrismRag.Server` (`PrismAI.RAG.Server`): `MapPrismRag(PrismRagRouteGroups groups, string? authorizationPolicy)`, `MapPrismRagMcp(path)`, `UsePrismRag()`, moved from the API host, which becomes a composition of three calls (L11, section 2). `AddPrismRag(configuration, configure)` and `PrismRagBuilder` in the engine package. The in-process contracts are public in `PrismAI.RAG.Abstractions` and the modules' contracts, with `KnowledgeScope.Begin` as the entry. Errors gain `retryable`; the gateway's codes pass through. The suite's API conventions (RAG-API-10; the suite API-surface design, items AR-1 to AR-5): routes under `/rag/v1` with `/api/v1` as an alias, the shared cross-cutting codes, security and a summary on every operation, Scalar at `/scalar`. `openapi/v1.json` is the release baseline; `ApiCompatibilityTests` compares each build with the last released description and with the MCP tool list. The three clients regenerated from it; `PrismAI.RAG.Client` has no dependency on another Prism-RAG package The dataset routes take and give template pins in place of the parsing mode: a migration converts each dataset's `parsing_mode` to pins (the built-in template of its mode, and a tenant template that extends it where its settings differ), `parsing_mode` is dropped and `ParsingMode` leaves the contracts (moved from C4.4). |
| Tests | `RouteGroupTests`: a host that maps a subset serves only it, behind its own policy · `InProcessTests`: a retrieval, an answer and a memory write through the contracts, with a principal set by `KnowledgeScope`, apply the same access as the routes · `ApiDescriptionTests`; `ApiCompatibilityTests`: a seeded removal, rename, type change and new required field each fail · `ClientContractTests`: each client calls each route group against a test host · `ErrorShapeTests`: every problem has a code from the catalogue of L10, section 7 |
| Verify | `test-unit`, `test-component`, `openapi-check`, `api-check`, `pack`, `python-client` |
| Done when | Another host can embed Prism-RAG with one registration and map the routes it wants; a consumer can pin the description; the three clients are built from it by the release pipeline |
