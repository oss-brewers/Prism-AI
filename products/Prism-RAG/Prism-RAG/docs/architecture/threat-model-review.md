# Threat-model review

**Level:** Advanced · **Status:** The platform's review of 2026-12-07 (WP-9.10), re-read against the context layer on 2026-12-28 (C7.5). A security review of what is new in the context layer (templates, skills and their uploads, function invocation, the answer route, token and key handling) is part of release 1.0 (work package C7.6) and is not attested yet: the release check refuses on it, and the owner accepted it on 2026-12-29 as an open item. Nothing is released. The one finding of the re-reading, F20, is fixed (C7.4)

## In short

On 2026-12-07 the platform was reviewed module by module against the fifteen threats (T1 to T15) of its security design: for every threat that applies, is the mitigation there, does a test prove it, and what is left. Nineteen findings came out of it. Since then the platform became the context layer: the web client, accounts, chat, agents, the sandbox, channels and the model gateway left for other components of the suite. This page keeps the review's record, says for each finding whether it still concerns Prism-RAG, and states the mitigations module by module for what stayed. The threats specific to the context layer — content as data in extraction and grading, compiled knowledge carrying the access of its sources, passage handles, host interfaces — are those of [design 08](../../../design/design/08-access-tenancy-and-security.md), section 5; their tests are listed per module below.

## How the review was done

For each module the review listed:

- **Entry points:** its routes (from the endpoint metadata the authorization matrix is generated from), its jobs and event handlers, and the ports it calls.
- **Assets:** the data and credentials it holds.
- **Threats:** the baseline threats that apply, in STRIDE terms where it helps.
- **Mitigations:** where each is in the code, and which test proves it.
- **Findings:** a gap between the design and the code, or between the code and the threat, fixed or open with a reason.

Severity: **high** (one tenant's data or a credential reachable by another, code execution), **medium** (a control missing that the design promises, a denial of service by one caller), **low** (defence in depth, hardening).

## Findings

| # | Area | Threat | Finding (2026-12-07 unless dated) | Severity | Status then | For the context layer |
|---|---|---|---|---|---|---|
| F1 | API host | T10 | The rate limits applied to `/api` only; the OpenAI-compatible API and the MCP server had none | Medium | Fixed: `RateLimitingMiddleware.LimitedPrefixes` | The OpenAI-compatible API left. The prefixes follow the routes under `/rag` since F20 was fixed |
| F2 | API host | T10 | The inference limits (60 a minute per credential; 20 in flight per tenant) and upload concurrency (8) were not built | Medium | Fixed: `EndpointClass.Inference`, `WorkspaceConcurrencyMiddleware` | Stands: retrieval, answers, the tools and the external retrieval route declare the inference class; concurrency is chosen by the class. The per-minute limit applies to the routes under `/rag` since F20 was fixed |
| F3 | API host | T9, T10 | Rate-limit partitions keyed by the raw `Authorization` header; the table of windows cleared whole | Medium | Fixed: the partition is the accepted credential, else the address | Stands. The public embed routes it also covered left with the chat widget |
| F4 | API host | T7, T8 | No security headers on the API's responses | Medium | Fixed: `SecurityHeadersMiddleware` | Stands; `Cache-Control: no-store` reaches the routes under `/rag` since F20 was fixed |
| F5 | Web client | T7 | The entry page's policy refused `blob:` addresses | Low | Fixed | Left with the web client (Prism AI Studio) |
| F6 | API host | T8 | No explicit cross-origin policy | Low | Fixed: empty by default, never with credentials | Stands: `Prism:Rag:Security:Cors:AllowedOrigins` |
| F7 | Knowledge | T6 | Containers handed to parsers without expansion limits | High | Fixed: `UploadInspector` with entry, size, ratio and nesting limits | Stands |
| F8 | Knowledge, parsing | T6 | No pixel limit before decoding an image | High | Fixed: header read at upload, 100 million pixels | Stands |
| F9 | Knowledge | T6 | `IContentScanner` was never called | Medium | Fixed: scanning before content is kept, quarantine, fail-closed | Stands |
| F10 | Plugins | T11 | The dynamic loader checked only the entry assembly's hash | High | Fixed: every file of a plugin's folder on the allow-list | Stands |
| F11 | Models, logs | T14 | `IRedactor` had no implementation | Medium | Fixed: `PatternRedactor` | Stands: registered as Prism Gateway's redactor, so it applies to every model call, and to logs |
| F12 | Identity, API host | T8 | The hosts' Data Protection keys were neither shared nor persisted | Medium | Fixed: the key ring in the database, encrypted with the key-encryption key | Stands for what is left of it: the hosts' key ring now signs passage handles (`ref`); sessions, cookies and embed tokens left with accounts |
| F13 | Identity | T8 | Cookies without the `__Host-` prefix | Low | Fixed | Left: Prism-RAG issues no cookie; callers present a bearer token or key |
| F14 | Supply chain | T15 | Seven made-up keys in test files found by the history scan | Low | No action: listed in `build/gitleaks-ignore.txt` | Stands |
| F15 | Identity | T9 | PBKDF2 is not memory-hard | Low | Fixed: Argon2id | Left with passwords: Prism-RAG stores none |
| F16 | All | All | No independent penetration test (NFR-SEC-017) | — | Open | **Open**: the brief is [Penetration test](../operate/penetration-test.md), to be redrawn for the context layer's surface |
| F17 | Outbound HTTP | T4 | The SSRF guard missed IPv4 addresses embedded in IPv6 forms | Medium | Fixed: `SsrfGuard.IsPrivate` judges the embedded address | Stands; the same guard serves Prism Gateway's endpoint checks |
| F18 | Retrieval | T10 | A retrieval over an embedding dimension never indexed answered 500 | Low | Fixed: an empty result (`UnindexedDimensionTests`) | Stands |
| F19 | API host, web client | — | `Cross-Origin-Resource-Policy` blocked the chat widget's script | High (a feature broken) | Fixed | Left with the chat widget |
| F20 | API host | T10, T7 | *2026-12-28, found while writing these pages.* Four steps of the request pipeline select requests by the prefixes `/api`, `/openai` and `/mcp`: the rate limits (`RateLimitingMiddleware`), the body-size limits (`RequestLimitsMiddleware`), `Cache-Control: no-store` (`SecurityHeadersMiddleware`) and the database-availability answer (`DatabaseAvailabilityMiddleware`). The routes moved to `/rag/v1` in C6.6, and the reference host rewrites `/api/v1` to `/rag/v1` before them, so on the REST routes none of the four applies | Medium | — | **Fixed** (C7.4, commit ab1304eb): the four steps select requests by one list, `ApiSurfaces.Prefixes` = `/rag`, `/api`, `/mcp` ([`ApiConventions.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Api/ApiConventions.cs), [`WebSecurity.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Api/WebSecurity.cs), [`DatabaseAvailabilityMiddleware.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Persistence/DatabaseAvailabilityMiddleware.cs)); `ApiSurfacesTests` names `/rag/v1` routes |

## Module by module, for the context layer

### API host, server package and request pipeline (`PrismRag.Api`, `PrismRag.Server`, `PrismRag.Infrastructure/Api`)

- **Entry points:** every route group under `/rag/v1` (and `/api/v1` as an alias on the reference host), `/mcp`, `/rag/v1/external/retrieval`, `/health/*`, `/openapi/v1.json`, `/scalar`.
- **Threats:** T1 (a route that forgets its check), T7, T8, T9 and T10.
- **Mitigations:** every route declares its security scheme and permission or the architecture tests fail; a host that maps a subset of route groups serves only those, behind its own policy as well (`RouteGroupTests`); problem documents never carry a stack trace; security headers and an explicit cross-origin policy; rate limits and concurrency per credential and tenant, on `/rag`, `/api` and `/mcp` (F20, fixed); forwarded headers only from known proxies.
- **Findings:** F1 to F4, F6, F20.
- **Tests:** `SecurityHeadersTests`, `RateLimitHardeningTests`, `AuthorizationMatrixTests`, `ViewerEditorMatrixTests`, `IsolationSuiteTests`, `RouteGroupTests`, `ErrorShapeTests`.

### Access (`PrismRag.Access`)

- **Entry points:** token and key authentication, `GET /whoami`, API keys, grants.
- **Assets:** API key hashes, grants.
- **Threats:** T2 (a stolen dump), spoofing of the tenant, elevation through a grant or a key.
- **Mitigations:** tokens validated by the host against configured issuers and audiences, the tenant taken only from the credential; keys stored as SHA-256 with a lookup prefix and compared in constant time, shown once, cached 60 seconds and revoked by an event; a key acts as its creator and never beyond its permissions; a dataset the caller may not read is answered as not found.
- **Tests:** `IssuerTests`, `PrincipalMiddlewareTests`, `ApiKeySecretTests`, `ResourceGrantTests`, `StolenDatabaseTests`.

### Platform (`PrismRag.Platform`)

- **Entry points:** settings, tenant limits, erasure and export, deletion check, operations, status, dead letters, outbound webhooks.
- **Threats:** T4 (webhook addresses), elevation through an administration route, an erasure that leaves data or reaches the caller's own tenant.
- **Mitigations:** administration routes need the administration permission; erasure crosses tenants through `TenantCrossing`, never the system scope in a request, refuses the caller's own tenant, and repeats a completeness check; outbound webhooks are signed and sent through the guarded client.
- **Tests:** `ErasureTests`, `DeletionCompletenessTests`, `SsrfWebhookTargetTests`, `RetentionJobsTests`.

### Knowledge (`PrismRag.Knowledge`)

- **Entry points:** uploads (multipart and resumable), URL imports, the file store, downloads, chunks, metadata, document access, quarantine.
- **Assets:** original documents, previews, chunk overrides, access lists.
- **Threats:** T6 (a malicious upload), T4 (URL import), T7 (a document served as a page), T1.
- **Mitigations:** content sniffing; size and count limits; container and image limits; scanning before content is kept; downloads as attachments with `nosniff`; URL import through the guarded client.
- **Findings:** F7, F8, F9.
- **Tests:** `UploadAbuseTests`, `ContentScannerTests`, `SsrfFixtureTests`.

### Templates (`PrismRag.Templates`)

- **Entry points:** templates (drafts, publication, tests, export and import), skills, the catalogue.
- **Threats:** T3 (a poisoned skill or template steering a model), T5 (code from a tenant), T10 (a costly template test).
- **Mitigations:** skills and templates are written only through the API by a principal with the editor role, never from ingested content; a published version is immutable and audited; functions are deterministic and pure, checked by `TCK-FUNCTION`; a skill's scripts run only where the host supplies a runner, and a template that needs one cannot be published without it; template tests are rate-limited for a tenant and counted against its model quota.
- **Tests:** `SkillAccessTests`, `TemplateValidatorTests`, `FunctionInvokerTests`, `BuiltInFunctionConformance`.

### Ingestion and the parser host (`PrismRag.Ingestion`, `PrismRag.ParserHost`)

- **Threats:** T6 (a parser exploit), T10 (a document that never ends), T3 (instructions inside a document reaching an extraction).
- **Mitigations:** native parsing in a supervised child process with memory and time limits; page, image, token and time budgets per template; an extraction's prompt puts the skill and the schema before the content, which is delimited as source blocks, and its model may call only pure functions.

### Compilation and Memory (`PrismRag.Compilation`, `PrismRag.Memory`)

- **Threats:** T1, T3 (compiled artifacts and memories carry text a model wrote from documents), disclosure through compiled knowledge of documents a reader may not see.
- **Mitigations:** tenant-owned tables with row-level security; an artifact carries the access of its source documents (entities filtered to readable contributions, community reports all or nothing); memories scoped to their owner and grants; compiled text delimited as data like any passage; an end user's memory erased in one call.
- **Tests:** `MemoryForgetUserTests`, `AclIsolationSuite`.

### Retrieval (`PrismRag.Retrieval`)

- **Entry points:** retrieval, answers, citation attribution, the tool routes, evaluation.
- **Threats:** T1 (a dataset of another tenant named in a request), T3 (instructions in retrieved text, web results or memories), T10, a forged or foreign passage handle, SQL injection through the `sql` strategy.
- **Mitigations:** the scope, access and generation steps always run, whatever the strategy; passages delimited as data under standing instructions; the answer model has no tools; passage handles signed and valid for an hour, resolved under the caller's access; the `sql` statement validated and run read-only with a timeout; every strategy bounded.
- **Tests:** `AclFilterStepTests`, `ScopeStepTests`, `PassageRefTests`, `SqlStatementInjectionTests`, `UnindexedDimensionTests`, `TCK-STRATEGY` (`StrategyKit`).

### Connectors (`PrismRag.Connectors`)

- **Threats:** T4 (a connector's address), T6 (a synced file), T2 (OAuth tokens and other credentials).
- **Mitigations:** credentials by reference in the secret store; synced files pass the same upload limits and scanners; every call through the guarded client; source principals mapped by the host's directory, unmapped principals granting nobody.
- **Tests:** `PermissionSyncTests`, `SsrfConnectorSetTests`.

### MCP server and external retrieval

- **Threats:** T1 (a tool naming another tenant's resource), T10.
- **Mitigations:** every tool resolves its resources under the caller's tenant and principal and applies the access filter; `write_memory` needs the permission to edit the memory; the external retrieval route needs a key with read permission and declares the inference class.
- **Tests:** `SurfaceIsolationTests`, `McpIsolationTests`, `AccessOnEveryPathTests`.

### Plugins and supply chain

- **Threats:** T11, T15.
- **Mitigations:** compiled-in plugins by default; a plugin loads only if the allow-list names it, and every file of a dynamic plugin's folder must be on it (F10); locked packages; `./build.ps1 scan` (vulnerable packages, licences, committed secrets) and `scan-history` (F14).
- **Tests:** `DynamicPluginLoaderTests`, `ClamdScannerTests`.

### What left, and who reviews it now

| Part | Threats it carried | Now owned by |
|---|---|---|
| Accounts, sessions, passwords, second factors, invitations, external sign-in | T2, T8, T9 | Prism AI Studio, or the deployment's identity provider |
| Chat assistants, conversations, the chat widget and embed tokens | T3, T7, T9 | Prism AI Studio |
| Agents, tools, MCP client, the code sandbox | T3, T4, T5 | Prism-Agents |
| Canvas workflows, runs, checkpoints, approvals | T12 (webhook spoofing of triggers) | Prism AI Studio and Prism AI Workflow |
| Channels | T12 | Prism AI Studio |
| The model gateway and provider credentials | T2, T4, T14 | Prism Gateway |
| The hash-chained audit log | T13 | Prism-Agents' audit store, through `IKnowledgeAuditSink` |

## Suites that guard the result

| Suite | Tier | What it proves |
|---|---|---|
| `AuthorizationMatrixTests`, `ViewerEditorMatrixTests`, `ResourceGrantTests` | Security | Every route answers every principal as the matrix predicts; grants decide as designed |
| `IsolationSuiteTests`, `SurfaceIsolationTests`, `AclIsolationSuite`, `AccessOnEveryPathTests`, `InProcessTests` | Security | Another tenant's ids yield nothing, and a restricted document reaches nobody who may not read it, on every route, MCP tool and in-process path |
| `SecurityHeadersTests`, `RateLimitHardeningTests` | Security | Headers and limits on every response class |
| `StolenDatabaseTests` | Security | No usable credential in a dump |
| `EgressInventoryTests` | Security | Only configured destinations are contacted |
| `ContentScannerTests`, `UploadAbuseTests`, `SsrfFixtureTests`, `RedactionTests` | Security | Quarantine and fail modes; archive and image bombs; the SSRF and redaction fixture sets |
| `AuditTrailTests` | Security | The audit records of security-relevant actions |
| `DynamicPluginLoaderTests`, `SqlStatementInjectionTests` | Unit | The plugin allow-list; the `sql` strategy's statement validation |

The security tier ran with work package C7.4 on 2026-12-28 and passes (245 tests). Its cases of removed features were reworked to the context layer: subjects and groups as the identity provider issues them, the grant roles reader, editor and owner, the audit sink in place of the platform's audit table, and, in `StolenDatabaseTests`, the secrets that stayed (API keys, a data-source credential, the webhook secret, a gateway connection's key and the key-encryption key). `ApiSurfacesTests` (unit tier) holds the request pipeline's surfaces for F20.

## Related

- [Security model](security-model.md) · [Security hardening](../operate/security-hardening.md) · [Data-flow inventory](../operate/data-flow-inventory.md) · [Penetration test](../operate/penetration-test.md)
- Design: [design 08](../../../design/design/08-access-tenancy-and-security.md), [L09](../../../design/low-level-design/L09-access-and-security.md)
- [Security policy](../../../SECURITY.md)
