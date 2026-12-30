# Controls mapping

**Level:** Advanced · **Status:** Rewritten for the context layer on 2026-12-28 (C7.5). The checks of the mapping (`EvidencePackBuildTests`) are skipped since the platform's documents were retired on 2026-12-26, and are still skipped on 2026-12-30: work package C7.6 was to rebuild the evidence pack's checks against the context layer's requirements, and that part is open; until then a row here is not verified by the build

## In short

This page lists what Prism-RAG itself does that an organisation can rely on when it assesses a deployment against a
control framework. It is part of the [compliance evidence pack](evidence-pack.md).

Read it with four limits in mind:

- **A product control is not a certification.** Prism-RAG is software that a customer deploys. The frameworks below
  apply to the organisation that operates it; most of their controls (policies, people, premises, suppliers, incident
  management) are the operator's alone. A row here says only which part of a control the product's own behaviour
  supports, and what proves that behaviour.
- **Prism-RAG is one component.** Sign-in, accounts and their life cycle are the identity provider's or Prism AI
  Studio's; model credentials, usage and quotas are Prism Gateway's; the deployment's audit store is Prism-Agents'.
  Their controls are evidenced in their own components, and are not rows here.
- **Identifiers only.** The frameworks are cited by identifier: ISO/IEC 27001:2022 Annex A controls (`A.5.15`), SOC 2
  trust services criteria (2017, with the points of focus revised in 2022; `CC6.1`) and GDPR articles (`Art. 32(1)(b)`).
  Their text is not reproduced. Requirements are those of Prism-RAG's
  [system requirements](../../../design/product/requirements/system-requirements.md) (`RAG-…`); a dash means the control
  rests on no single requirement.
- **Evidence is a test or a procedure.** A test named in back-ticks is a test class of the solution. A procedure is
  something a person does, such as the independent penetration test, and is marked as such with its state.

## The mapping

`Class` names a test class, `Class.Method` one test, and `Project/Class` a class whose name more than one test project
uses. A link names a document; `Procedure:` names evidence that is not automated.

| Id | Product control | Requirements | ISO/IEC 27001:2022 | SOC 2 | GDPR | Evidence |
|---|---|---|---|---|---|---|
| PC-01 | Every data access is confined to one tenant, in three independent layers: the application's query scoping, PostgreSQL row-level security under a role that owns no table, and a mandatory tenant scope on every search and blob call | RAG-SEC-1, RAG-PLT-3 | A.8.3, A.5.15 | CC6.1 | Art. 32(1)(b) | `IsolationSuiteTests`, `SurfaceIsolationTests`, `RowLevelSecurityTests`, `RlsCoverageTests`, `WorkspaceFilterTests`, `ScopeEnforcementTests` |
| PC-02 | Authorisation is checked on the server on every request, by the permission each route declares; a resource the caller may not read is answered as not found; a host that embeds Prism-RAG serves only the route groups it chose, behind its own policy as well | RAG-ACC-3, RAG-ACC-7, RAG-HST-2, RAG-HST-7 | A.5.15, A.5.18, A.8.2, A.8.3 | CC6.1, CC6.3 | Art. 32(1)(b) | `AuthorizationMatrixTests`, `ViewerEditorMatrixTests`, `RoleMatrixTests`, `GrantsAuthorizerTests`, `RouteGroupTests` |
| PC-03 | Grants on datasets, memories, templates and skills, and document access lists from the source's permissions, enforced inside the retrieval pipeline and behind every tool, MCP tool and in-process call; compiled knowledge carries the access of the documents it rests on | RAG-ACC-3, RAG-ACC-4, RAG-SEC-2, RAG-SRC-4 | A.5.15, A.8.3 | CC6.1, CC6.3 | Art. 25(2) | `ResourceGrantTests`, `AclIsolationSuite`, `AclFilterStepTests`, `PermissionSyncTests`, `AccessOnEveryPathTests`, `McpIsolationTests`, `InProcessTests` |
| PC-04 | The caller is authenticated by the deployment's identity provider: bearer tokens of configured issuers and audiences, or API keys; the tenant is taken only from the credential; Prism-RAG stores no account, password or session | RAG-ACC-1, RAG-ACC-2, RAG-ACC-5 | A.8.5, A.5.17 | CC6.1 | Art. 32(1)(b) | `IssuerTests`, `PrincipalMiddlewareTests`, `WhoamiTests` |
| PC-05 | API keys are shown once, kept only as hashes with a lookup prefix, limited by permissions and an optional dataset scope, expire, and are revoked on every instance; a copy of the database holds no usable credential | RAG-ACC-6 | A.5.17, A.8.24 | CC6.1 | Art. 32(1)(a) | `ApiKeySecretTests`, `ApiKeyTests`, `KeyApiTests`, `StolenDatabaseTests` |
| PC-06 | Secrets are held by reference, encrypted at rest with keys held outside the database, and never returned, logged, traced or put in a model's context | RAG-SEC-5, RAG-SRC-1 | A.8.24, A.5.17, A.8.12 | CC6.1, CC6.7 | Art. 32(1)(a) | `DataProtectionSecretStoreTests`, `SecretRedactorTests`, `StolenDatabaseTests` |
| PC-07 | Transport and response protections: credentials refused over plain HTTP outside development unless an operator allows it, HSTS, security headers on every response, cross-origin requests denied by default, on every route of the API (F20 of the threat-model review, fixed in C7.4) | — | A.8.20, A.8.21, A.8.24 | CC6.7 | Art. 32(1)(a) | `SecurityHeadersTests`, `ComposeFilesTests`; [TLS and reverse proxy](../deploy/tls-and-reverse-proxy.md) |
| PC-08 | Secure defaults: no default credentials, a tenant's first key made against the database only, verbose errors off, configuration validated at start-up and documented | RAG-PLT-7 | A.8.9 | CC6.1, CC7.1 | Art. 25(2) | `OptionsDocumentationTests`, `KubernetesManifestTests`, `ErrorShapeTests`; [Security hardening](../operate/security-hardening.md) |
| PC-09 | Input handling: size and count limits, type validation by content sniffing, archive and image bomb protection, safe file names, parameterised queries | RAG-KNW-7 | A.8.26, A.8.28 | CC6.6, CC6.8 | Art. 32(1)(b) | `UploadAbuseTests`, `MediaTypeSnifferTests` |
| PC-10 | Uploads and synced files are scanned before they are kept, with a quarantine and a fail-closed choice | RAG-KNW-7 | A.8.7 | CC6.8 | Art. 32(1)(b) | `ContentScannerTests`, `ClamdScannerTests` |
| PC-11 | Content is data: sources reach a model in delimited blocks after an instruction that they are reference material; the answer model has no tools; an extraction's model may call only deterministic, pure functions; the `sql` strategy's statement is validated and run read-only | RAG-SEC-3, RAG-ANS-2 | A.8.26, A.8.28 | CC6.6 | Art. 32(1)(b) | `SqlStatementInjectionTests`, `FunctionInvokerTests`, `SkillAccessTests`; Procedure: the injection corpus of the security suite, extended to extraction, grading, the answer check and community reports in work package C7.4, not yet run |
| PC-12 | Answers can be checked: a citation names only sources that were supplied, uncited sentences are attributed by similarity, an unsupported sentence is regenerated once and then removed and reported, and a passage handle is signed, expires and is resolved under the caller's access | RAG-ANS-3, RAG-ANS-4, RAG-ANS-5, RAG-ANS-6 | A.8.26 | PI1.3 | Art. 5(1)(d) | `CitationServiceTests`, `AnswerCheckTests`, `PassageRefTests` |
| PC-13 | Server-side request forgery protection on every outbound call a tenant can steer: connectors, URL import, web search, remote parsers, webhooks, and model endpoints through Prism Gateway | RAG-SEC-4 | A.8.20, A.8.22 | CC6.6 | Art. 32(1)(b) | `SsrfFixtureTests`, `SsrfGuardHandlerTests`, `SsrfConnectorSetTests`, `SsrfWebhookTargetTests` |
| PC-14 | Code from a tenant runs only where the host supplies a sandbox: a template that needs a skill script cannot be published without a runner, and Prism-RAG runs none itself | RAG-SKL-5, RAG-HST-5 | A.8.22, A.8.19 | CC6.8 | Art. 32(1)(b) | `TemplateValidatorTests` |
| PC-15 | Rate limits per credential and tenant on management and inference, concurrency per tenant, and a tenant's limits on documents, storage, chunks and concurrent ingestion checked before work starts; the per-minute and body-size limits cover every route of the API (F20, fixed in C7.4) | RAG-OPS-1 | A.8.6 | A1.1, CC6.6 | — | `RateLimitingTests`, `RateLimitHardeningTests`, `QuotaAdmissionTests`, `LimitTests` |
| PC-16 | Plugins are loaded only if the deployment's allow-list names them, and every file of a dynamically loaded plugin is verified | RAG-PLT-9 | A.8.19 | CC6.8, CC8.1 | — | `DynamicPluginLoaderTests` |
| PC-17 | Supply chain: locked dependencies, vulnerability and licence scans of packages and images, a secret scan of files and history, signed releases with a bill of materials | RAG-SEC-7, RAG-PLT-10 | A.8.8, A.5.21, A.8.25 | CC7.1, CC9.2 | — | `ImageTests`; [the scan's tests](../../tests/build/scan.Tests.ps1); Procedure: the targets `scan` and `scan-history` on the release commit |
| PC-18 | Security-relevant actions (datasets, document access, grants, keys, templates, skills, sources, forgetting, tenant operations, refused actions, uses of the system scope) are written in the suite's audit shape to the host's audit sink; in the suite's host that is the deployment's one audit trail | RAG-HST-3 | A.8.15, A.5.28 | CC7.2, CC7.3 | Art. 5(2) | `AuditTrailTests`, `AuditOutboxTests` |
| PC-19 | An independent penetration test before general availability, with no open high or critical finding | — | A.8.29, A.8.8 | CC4.1, CC7.1 | Art. 32(1)(d) | Procedure: the independent penetration test, **not performed**; its brief is [Penetration test](../operate/penetration-test.md) |
| PC-20 | A threat model reviewed per module, with its findings tracked to a fix or an accepted reason | RAG-SEC-1, RAG-SEC-3 | A.5.8, A.8.25, A.8.27 | CC3.2 | Art. 25(1), Art. 35(7) | Procedure: the review, [Threat-model review](../architecture/threat-model-review.md); a security review of what is new in the context layer is part of release 1.0 (C7.6) and is not attested yet |
| PC-21 | Data residency: content stays in stores the customer controls and goes only to the endpoints the deployment configured; no usage beacon, no update check | RAG-PLT-4 | A.5.14, A.8.12, A.5.34 | C1.1, CC6.7 | Art. 25(2), Art. 28(3), Art. 30(1), Art. 44 | `EgressInventoryTests`, `DataFlowInventoryTests`; [Data-flow inventory](../operate/data-flow-inventory.md) |
| PC-22 | Telemetry carries no content by default: a question, a passage and an answer appear only as lengths and hashes | RAG-OBS-3 | A.8.11, A.8.12, A.5.34 | C1.1 | Art. 5(1)(c), Art. 25(2) | `TelemetryContentTests`, `TelemetryProcessorsTests` |
| PC-23 | Right to erasure: an end user's memory data is removed in one call with a report; a document's or dataset's deletion removes its derived data; a tenant is erased in one resumable operation whose completeness check verifies every store | RAG-SEC-6, RAG-MEM-5, RAG-KNW-8, RAG-OPS-2 | A.8.10, A.5.34 | C1.2, P4.3 | Art. 17(1), Art. 5(1)(e) | `MemoryForgetUserTests`, `DeletionCompletenessTests`, `ErasureTests` |
| PC-24 | Retention: ingestion messages, caches, quarantined files and old runs are purged on schedule, by the tenant's settings or the defaults | RAG-OPS-5 | A.5.33, A.8.10 | C1.2, P4.2 | Art. 5(1)(e) | `RetentionJobsTests` |
| PC-25 | Export of a tenant's content and configuration in a documented archive, without secrets | RAG-OPS-3 | A.5.34 | P5.1 | Art. 15(3), Art. 20(1) | `PrismRag.Platform.Tests/ExportTests` |
| PC-26 | An optional redaction hook masks configured patterns, such as personal identifiers, before content goes to a model or into the logs | — | A.8.11 | C1.1 | Art. 25(1), Art. 32(1)(a) | `RedactionTests` |
| PC-27 | Backup and restore: PostgreSQL and the blob store at one point in time restore everything; with a specialised search store, a rebuild from stage results | RAG-REL-3 | A.8.13 | A1.2, A1.3 | Art. 32(1)(c) | `RestoreDrillTests`, `UpgradeTests`, `SchemaGuardTests`; [Backup and restore](../operate/backup-and-restore.md) |
| PC-28 | Monitoring: traces, metrics and structured logs over OpenTelemetry, every signal with the tenant, with dashboards and alert rules shipped with the deployment assets | RAG-OBS-1, RAG-OBS-2, RAG-OBS-4 | A.8.16 | CC7.2 | Art. 32(1)(d) | `TraceShapeTests`, `MetricsInventoryTests`, `ObservabilityAssetsTests` |
| PC-29 | Change management: every change passes the same gates (format, analysers with warnings as errors, architecture tests, the test tiers, coverage and the API compatibility check) | RAG-MNT-1, RAG-MNT-2, RAG-API-2 | A.8.25, A.8.29, A.8.32 | CC8.1 | Art. 25(1) | `PrismRag.ArchitectureTests/ModuleBoundaryTests`, `SeededViolationTests`, `ApiCompatibilityTests`; Procedure: the pipeline `ci-pr`, [Quality gates](../contributing/quality-gates.md) |

## What left the mapping

The platform's mapping had controls for what Prism-RAG no longer does: second factors, provisioning by SCIM and
invitations, account and workspace deletion, cookie sessions and embed tokens, rendering of model output in a web
client, the code sandbox, retention of conversations and run history, and a hash-chained audit log of its own. Each now
belongs to the component that owns the feature: Prism AI Studio or the identity provider for accounts, sessions and
the user interface; Prism-Agents for the sandbox and the deployment's audit store; Prism AI Workflow for runs; Prism
Gateway for model credentials and usage. The platform's mapping is kept at the tag `prism-rag-platform-fixed-point`.

## Related

- [Compliance evidence pack](evidence-pack.md) · [Threat-model review](../architecture/threat-model-review.md) · [Security model](../architecture/security-model.md) · [Data-flow inventory](../operate/data-flow-inventory.md)
