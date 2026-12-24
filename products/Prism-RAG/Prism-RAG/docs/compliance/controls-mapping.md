# Controls mapping

**Level:** Advanced · **Status:** Available now — the product's security and privacy controls, mapped to ISO/IEC 27001:2022 Annex A, the SOC 2 trust services criteria and the GDPR, each with the tests or procedures that evidence it; `EvidencePackBuildTests` fails when a linked test does not exist in the compiled test assemblies

## In short

This page lists what Prism-RAG itself does that an organisation can rely on when it assesses a deployment against a
control framework. It is part of the [compliance evidence pack](evidence-pack.md): the pack's builder runs every test
linked here on the release commit and records each result beside the control.

Read it with three limits in mind:

- **A product control is not a certification.** Prism-RAG is software that a customer deploys. The frameworks below
  apply to the organisation that operates it; most of their controls (policies, people, premises, suppliers, incident
  management) are the operator's alone. A row here says only which part of a control the product's own behaviour
  supports, and what proves that behaviour.
- **Identifiers only.** The frameworks are cited by identifier: ISO/IEC 27001:2022 Annex A controls (`A.5.15`), SOC 2
  trust services criteria (2017, with the points of focus revised in 2022; `CC6.1`) and GDPR articles (`Art. 32(1)(b)`).
  Their text is not reproduced; read it in the standards themselves.
- **Evidence is a test or a procedure.** A test named in back-ticks exists in a compiled test assembly and is run by the
  pack's builder (`EvidencePackBuildTests` checks the first; the builder the second). A procedure is something a person
  does, such as the independent penetration test, and is marked as such with its state.

## The mapping

`Class` names a test class, `Class.Method` one test, and `Project/Class` a class whose name more than one test project
uses. A link names a document; `Procedure:` names evidence that is not automated.

| Id | Product control | Requirements | ISO/IEC 27001:2022 | SOC 2 | GDPR | Evidence |
|---|---|---|---|---|---|---|
| PC-01 | Every data access is confined to one workspace, in two independent layers: the application's query scoping and PostgreSQL row-level security; the search store filters by workspace on every query | NFR-SEC-001 | A.8.3, A.5.15 | CC6.1 | Art. 32(1)(b) | `IsolationSuiteTests`, `SurfaceIsolationTests`, `RowLevelSecurityTests`, `RlsCoverageTests`, `WorkspaceFilterTests`, `ScopeEnforcementTests` |
| PC-02 | Authorisation is checked on the server on every request, streaming and downloads included, by policies generated from the role matrix; an identifier alone grants nothing | NFR-SEC-003, FR-ID-012, FR-ID-020 | A.5.15, A.5.18, A.8.2, A.8.3 | CC6.1, CC6.3 | Art. 32(1)(b) | `AuthorizationMatrixTests`, `ViewerEditorMatrixTests`, `RoleMatrixTests`, `PermissionServiceTests`, `EndpointSecurityTests` |
| PC-03 | Explicit grants on a resource and document-level access lists from the source's permissions, enforced on every retrieval entry point | FR-ID-024, FR-CON-011 | A.5.15, A.8.3 | CC6.1, CC6.3 | Art. 25(2) | `ResourceGrantTests`, `ResourceGrantDecisionTests`, `AclIsolationSuite`, `AclFilterStepTests`, `DocumentAclMappingTests`, `PermissionSyncTests` |
| PC-04 | Standard authentication: cookie sessions with anti-forgery, OpenID Connect with PKCE, API keys as bearer tokens; no cryptography of the product's own | NFR-SEC-002, FR-ID-001, FR-ID-003 | A.8.5, A.5.17 | CC6.1 | Art. 32(1)(b) | `AuthEndpointsTests`, `SignInHandlerTests`, `ExternalLoginTests`, `ApiKeyAuthenticationTests` |
| PC-05 | Second factors (authenticator apps, passkeys, recovery codes), required per workspace when its owner asks | FR-ID-005 | A.8.5, A.5.17 | CC6.1 | Art. 32(1)(b) | `MfaServiceTests`, `TotpTests`, `PasskeyFlowTests`, `WorkspaceMfaPolicyTests` |
| PC-06 | Provisioning and deprovisioning: SCIM 2.0 users and groups mapped to workspace roles, invitations, membership changes, account and workspace deletion | FR-ID-007, FR-ID-010, FR-ID-042 | A.5.16, A.5.18, A.8.2 | CC6.2, CC6.3 | Art. 5(1)(e) | `ScimConformanceTests`, `InvitationFlowTests`, `MembershipChangeTests`, `AccountDeletionTests`, `WorkspaceDeletionTests` |
| PC-07 | API keys, embed tokens and session keys are kept only as hashes and compared in constant time; a copy of the database holds no usable credential | NFR-SEC-005 | A.5.17, A.8.24 | CC6.1 | Art. 32(1)(a) | `ApiKeySecretTests`, `EmbedTokenTests`, `ApiKeyEndpointsTests`, `StolenDatabaseTests` |
| PC-08 | Secrets are encrypted at rest with keys held outside the database, rotate, and are never returned or logged | NFR-SEC-004 | A.8.24, A.5.17, A.8.12 | CC6.1, CC6.7 | Art. 32(1)(a) | `DataProtectionSecretStoreTests`, `SecretRedactorTests`, `ModelsSecretLeakTests`, `WebhookRotationTests` |
| PC-09 | Transport and browser protections: HTTPS with HSTS in production, security headers and a content security policy on every response, cross-origin requests denied by default | NFR-SEC-006, NFR-SEC-015 | A.8.20, A.8.21, A.8.24 | CC6.7 | Art. 32(1)(a) | `SecurityHeadersTests`, `ComposeFilesTests`; [TLS and reverse proxy](../deploy/tls-and-reverse-proxy.md) |
| PC-10 | Secure defaults: no default credentials, registration closed, debug endpoints and verbose errors off; configuration validated at start-up and documented | NFR-SEC-015 | A.8.9 | CC6.1, CC7.1 | Art. 25(2) | `AuthEndpointsTests`, `OptionsDocumentationTests`, `KubernetesManifestTests`; [Security hardening](../operate/security-hardening.md) |
| PC-11 | Input handling: size limits, type validation by content sniffing, archive and image bomb protection, safe file names, parameterised queries | NFR-SEC-007 | A.8.26, A.8.28 | CC6.6, CC6.8 | Art. 32(1)(b) | `UploadAbuseTests`, `MediaTypeSnifferTests` |
| PC-12 | Uploads are scanned before they become available, with a quarantine and a fail-closed choice | FR-FILE-008 | A.8.7 | CC6.8 | Art. 32(1)(b) | `ContentScannerTests`, `ClamdScannerTests` |
| PC-13 | Model output and document content are untrusted: rendered HTML is sanitised and links are marked external | NFR-SEC-008 | A.8.26, A.8.28 | CC6.6 | — | `SecurityHeadersTests`; [the XSS fixture set](../../src/Web/prismrag-web/src/components/MarkdownView.test.tsx) |
| PC-14 | Prompt-injection containment: retrieved content and tool results are delimited as data; tools with side effects need configuration and may need approval; no tool reaches credentials, other workspaces or the platform's internals | NFR-SEC-009 | A.8.26, A.8.28 | CC6.6 | Art. 32(1)(b) | `PromptInjectionBaselineTests`, `PromptInjectionToolTests` |
| PC-15 | Server-side request forgery protection on every outbound fetch a user can steer: tools, connectors, URL import, webhooks, MCP, model endpoints | NFR-SEC-010 | A.8.20, A.8.22 | CC6.6 | Art. 32(1)(b) | `SsrfFixtureTests`, `SsrfGuardHandlerTests`, `SsrfToolSetTests`, `SsrfConnectorSetTests`, `SsrfWebhookTargetTests` |
| PC-16 | Code runs in an isolated sandbox: no host file system, no platform network, no secrets, limited resources, not as root | NFR-SEC-011 | A.8.22, A.8.19 | CC6.8 | Art. 32(1)(b) | `SandboxEscapeTests` |
| PC-17 | Rate limits per identity and per workspace on authentication, management and inference, and on requests in flight | NFR-SEC-012 | A.8.6 | A1.1, CC6.6 | — | `RateLimitingTests`, `RateLimitHardeningTests` |
| PC-18 | Plugins loaded at run time are restricted to an operator's allow-list, verified by hash for every file | NFR-SEC-014 | A.8.19 | CC6.8, CC8.1 | — | `DynamicPluginLoaderTests` |
| PC-19 | Supply chain: locked dependencies, vulnerability and licence scans of packages and images, a secret scan of files and history, a bill of materials per image | NFR-SEC-013 | A.8.8, A.5.21, A.8.25 | CC7.1, CC9.2 | — | `ImageTests`; [the scan's tests](../../tests/build/scan.Tests.ps1); Procedure: the targets `scan` and `scan-history` on the release commit, whose output the pack keeps |
| PC-20 | The security audit trail records every security-relevant action with actor, workspace, target, outcome and client address; it is append-only and hash-chained, and administrators export and verify it | NFR-SEC-016, FR-ID-040, FR-ADM-008 | A.8.15, A.5.28, A.5.33 | CC7.2, CC7.3 | Art. 5(2), Art. 33(5) | `AuditTrailTests`, `AuditLogTests`, `AuditCoverageTests`, `ComplianceScenarioTests` |
| PC-21 | An independent penetration test before general availability, with no open high or critical finding | NFR-SEC-017 | A.8.29, A.8.8 | CC4.1, CC7.1 | Art. 32(1)(d) | Procedure: the independent penetration test, **not performed**; its brief is [Penetration test](../operate/penetration-test.md) |
| PC-22 | A threat model reviewed per module, with its findings tracked to a fix or an accepted reason | NFR-SEC-001, NFR-SEC-009 | A.5.8, A.8.25, A.8.27 | CC3.2 | Art. 25(1), Art. 35(7) | Procedure: the review of each release, [Threat-model review](../architecture/threat-model-review.md) |
| PC-23 | Data residency: content stays in stores the customer controls and goes only to the endpoints the deployment configured; no usage beacon, no update check | NFR-PRIV-001, NFR-PRIV-006 | A.5.14, A.8.12, A.5.34 | C1.1, CC6.7 | Art. 25(2), Art. 28(3), Art. 30(1), Art. 44 | `EgressInventoryTests`, `DataFlowInventoryTests`; [Data-flow inventory](../operate/data-flow-inventory.md) |
| PC-24 | Telemetry carries no content by default; capturing prompts and completions is an opt-in per deployment and per workspace | NFR-PRIV-002, NFR-OBS-005 | A.8.11, A.8.12, A.5.34 | C1.1 | Art. 5(1)(c), Art. 25(2) | `TelemetryContentTests`, `TelemetryShapeTests`, `TelemetryProcessorsTests` |
| PC-25 | Right to erasure: deleting a user, document, dataset or workspace removes its derived data (chunks, vectors, blobs, caches, conversations), which the administration's deletion check verifies | NFR-PRIV-003, FR-ID-042 | A.8.10, A.5.34 | C1.2, P4.3 | Art. 17(1), Art. 5(1)(e) | `DeletionCompletenessTests`, `ComplianceScenarioTests`, `AccountDeletionTests`, `WorkspaceDeletionTests` |
| PC-26 | Retention settings per workspace for conversations, run history, logs and temporary files, and for the audit log platform-wide, with scheduled purging | FR-ADM-012 | A.5.33, A.8.10 | C1.2, P4.2 | Art. 5(1)(e) | `RetentionJobsTests` |
| PC-27 | Export of a workspace's content and configuration in a documented format, without secrets | NFR-PRIV-004 | A.5.34 | P5.1 | Art. 15(3), Art. 20(1) | `WorkspaceExportTests` |
| PC-28 | An optional redaction hook masks configured patterns, such as personal identifiers, before content goes to a model or into the logs | NFR-PRIV-005 | A.8.11 | C1.1 | Art. 25(1), Art. 32(1)(a) | `RedactionTests`, `ChatClientPipelineOrderTests` |
| PC-29 | Backup and restore: a documented backup and a restore drill that reproduces retrieval on the restored deployment | FR-ADM-010, NFR-AVAIL-007 | A.8.13 | A1.2, A1.3 | Art. 32(1)(c) | `RestoreDrillTests`, `UpgradeTests`, `SchemaGuardTests`; [Backup and restore](../operate/backup-and-restore.md) |
| PC-30 | Monitoring: traces, metrics and structured logs over OpenTelemetry, with dashboards and alert rules shipped with the deployment assets | NFR-OBS-001, NFR-OBS-004, NFR-OBS-007, FR-ADM-009 | A.8.16 | CC7.2 | Art. 32(1)(d) | `TraceShapeTests`, `MetricsInventoryTests`, `ObservabilityAssetsTests`, `WorkspaceTraceExportTests` |
| PC-31 | Change management: every change passes the same gates (format, analysers with warnings as errors, architecture tests, the test tiers, coverage and contract checks), and every requirement is traced to its tests | NFR-MNT-001, NFR-MNT-005, NFR-MNT-006 | A.8.25, A.8.29, A.8.32 | CC8.1 | Art. 25(1) | `TraceabilityTests`, `PrismRag.ArchitectureTests/ModuleBoundaryTests`, `SeededViolationTests`; Procedure: the pipeline `ci-pr` on every push, [Quality gates](../contributing/quality-gates.md) |
