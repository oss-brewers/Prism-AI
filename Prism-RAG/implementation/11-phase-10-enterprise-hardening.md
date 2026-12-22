# Phase 10 — Enterprise Hardening

**Goal.** Operate at larger scale and in regulated environments: provisioning and stronger authentication, finer permissions, additional providers, very large corpora, and a migration path for deployments of the reference implementation.

**Milestone.** M9 — **R5**. **Effort.** ≈ 18 engineer-weeks plus per-plugin work on the parallel track.

**Entry criteria.** R3 and R4 released.

**Exit criteria.** Product roadmap E5-1…E5-3:

1. NFR-SCALE-003 (100 million chunks on a specialised search store) and NFR-SCALE-005 (10,000 workspaces) are demonstrated.
2. The migration toolkit imports the fixture deployment and passes its acceptance tests.
3. The compliance evidence pack is assembled.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 10.1 | Multi-factor authentication and user provisioning | L | 9.1 |
| 10.2 | Fine-grained and document-level permissions | XL | 9.1, 8.1 |
| 10.3 | Additional search and secret-store plugins | L | 5.13 |
| 10.4 | Large-scale validation | L | 10.3 |
| 10.5 | Migration toolkit | L | R4 |
| 10.6 | Optional protocol adapters and skills | L | 6.4 |
| 10.7 | Compliance evidence pack | M | all |

---

### WP-10.1 — Multi-factor authentication and user provisioning

**Requirements:** FR-ID-005, FR-ID-007 · **Size:** L

| Code | Tests |
|---|---|
| `MfaService` (TOTP enrolment, recovery codes, passkeys through the identity framework), `WorkspaceMfaPolicy` (require a second factor), SCIM 2.0 endpoints for users and groups mapped to workspace roles (`ScimUsersEndpoint`, `ScimGroupsEndpoint`, bearer-token provisioning credential) | `MfaServiceTests` (enrol, verify, recovery code single use, clock-skew window) · `WorkspaceMfaPolicyTests` (member without a second factor blocked) · `PasskeyFlowTests` (registration and assertion with a virtual authenticator) · `ScimConformanceTests` (create, update, deactivate, group membership → role mapping, pagination, filtering) |
| The second-factor step of sign-in (`/api/v1/auth/second-factor`), the profile's two-step verification section, the workspace setting, the administration of provisioning tokens and group roles (`/api/v1/admin/scim/tokens`, `/api/v1/admin/groups`) and of a user's second factors; the CLI's `auth login` asks for the second factor | `TotpTests` (RFC 6238 vectors, window, replay; the SCIM filter subset and PATCH forms) · the authorization matrix and the isolation suite over the new routes (`AuthorizationMatrixTests`, `IsolationSuiteTests`) · the web client's tests of the sign-in step, the profile section and the provisioning page |

`PasskeyFlowTests` uses a software authenticator (an ECDSA P-256 key pair with a `none` attestation) in the component tier, against the framework's passkey handler through the routes; the browser tier's virtual authenticator is not used.

**Coverage:** core thresholds · **Verify:** `test-component`, `test-security`

---

### WP-10.2 — Fine-grained and document-level permissions

**Requirements:** FR-CON-011, FR-ID-024; open question Q7 (resolved: enforced in R5) · **Size:** XL

| Code | Tests |
|---|---|
| `ResourceGrant` (`resource_grants`: explicit grants of a role — viewer, editor, admin — on a dataset, agent, pipeline, memory or search app to a member or a platform group), `GroupMembership` (the caller's principals from WP-10.1's `group_members`, `IAccessPrincipals`), `PermissionService` extension (grants evaluated after ownership and scope, `GrantLookup`; `FilterReadableAsync` for lists and the dataset catalogue); the routes `…/{id}/grants` and `GET /api/v1/groups` | `ResourceGrantTests` (Security: grant, revoke, precedence over sharing scope, a group's members) · `ResourceGrantDecisionTests` (Unit: the grant matrix and the decision) |
| `DocumentAcl` (principals from connector permission metadata mapped to users and groups through `IPrincipalDirectory`; `documents.access`), `AclFilterStep` (step 150: document is public-in-dataset or caller ∈ principals; workspace owners and admins and the dataset's owner bypass), the same filter in the chunk reader, `IDocumentReadCheck` on the routes of one document, index field `acl_principals` maintained by the indexer, by manual chunks and by permission-sync runs (`…/links/{linkId}:sync-permissions`); Google Drive and the test connector report permissions | `DocumentAclMappingTests` (source principals → platform principals) · `AclFilterStepTests` (caller sees only permitted documents; owner bypass rules) · `AclIsolationSuite` (generated: every retrieval entry point honours document ACLs, including agentic tools, MCP and search apps) · `PermissionSyncTests` (permission change at the source removes access after the next sync without re-ingestion) · `TCK-SEARCH` and `TCK-CONNECTOR` cases · `GoogleDriveMappingTests` |

**Coverage:** core thresholds; ACL evaluation 100 % branch · **Verify:** `test-component`, `test-security`

---

### WP-10.3 — Additional search and secret-store plugins

**Requirements:** FR-EXT-008; NFR-PORT-006 · **Size:** L · *Parallel track per plugin*

| Plugin | Notes | Tests |
|---|---|---|
| `search.elasticsearch`, `search.opensearch` | Native lexical analysis, dense vectors, server-side fusion where available, routing by workspace. The engines' REST interfaces through the host's HTTP client factory, one query translation linked into both plugins (`src/Plugins/Search/SearchEngineShared`); both legs of a hybrid search in one multi-search, fused by the plugin by the platform's definition | `ElasticsearchSearchIndexConformance`, `OpenSearchSearchIndexConformance` and their masked runs (`TCK-SEARCH`, against containers) · `ElasticsearchStoreTests`, `OpenSearchStoreTests` (one source) · `EngineTranslatorTests`; nightly end-to-end and evaluation parity |
| `search.azure-ai-search` | Vector and lexical profiles; filterable scope fields. The service's REST interface through the host's HTTP client factory, with an API key or the host's Azure identity; one index per collection; the portable filter as OData; the lexical leg in the full Lucene syntax; an HNSW profile per metric searched with the scope as a pre-filter; both legs fused by the plugin by the platform's definition | `AzureAISearchSearchIndexConformance` and its masked run (`TCK-SEARCH`, against a service an owner names: there is no emulator, and the cases are skipped without one) · `AzureSearchStoreTests`, `AzureTranslatorTests`, `AzureAISearchPluginTests` (against a fake service that checks the documented request shapes) |
| `search.vectordata` | Bridge over `Microsoft.Extensions.VectorData` connectors with reduced capabilities and platform fallbacks: the connector selects a scope and finds the nearest vectors; the plugin applies the rest of a filter, orders scans, counts by value, patches and adds rank features over the records of the scope; no lexical leg (the platform searches the dense leg alone). The in-memory and pgvector connectors built in, any other registered by the deployment | `InMemoryVectorDataSearchIndexConformance` and its masked run, `PostgresVectorDataSearchIndexConformance` (`TCK-SEARCH` against two connectors, pgvector in a container) · `VectorDataStoreTests`, `PayloadCodecTests`, `RecordMatcherTests`, `VectorDataPluginTests` |
| `secrets.azure-key-vault`, `secrets.vault`, `secrets.aws` | Envelope keys and secret storage: a data key per secret wrapped by the vault's key service (Key Vault RSA key, transit engine, KMS key), the encrypted entry in the vault's secret storage (Key Vault secrets, KV version 2, Secrets Manager); one envelope linked into the three plugins (`src/Plugins/Secrets/SecretsShared`) | `AzureKeyVaultSecretStoreConformance`, `VaultSecretStoreConformance`, `AwsSecretStoreConformance` (`TCK-SECRET` against Lowkey Vault, OpenBao and Moto in containers) · `AzureKeyVaultStoreTests`, `VaultStoreTests`, `AwsStoreTests`, `VaultErrorTests` (`PrismRag.Plugins.Secrets.Tests`) |
| Relational tier 2: MySQL (SQL Server not offered: its driver's native library is not permissively licensed) | `PrismRag.Infrastructure.Migrations.MySql`: one `Initial` migration per module generated from the same model, adapted by `MySqlModelCustomizer`; `MySqlRowVersionInterceptor`, `MySqlSchemaInfoReader`, `MySqlModuleContexts`; `MySqlDialect` beside `PostgresDialect`, chosen by `PrismRag:Database:Provider` (`RelationalProvider`); tenancy without row-level security: the query filters, the save-time guard and workspace guard triggers on every workspace-owned table (`EnableWorkspaceGuard`), with the application role holding data privileges only; the migrator on either provider. The API host and the worker refuse MySQL until the services that write SQL by hand speak the dialect | `MySqlMigrationRunnerTests`, `MySqlGuardCoverageTests`, `MySqlPersistenceTests` (Integration), `MySqlIsolationTests` (Security), against MySQL 8.4 in a container, in `PrismRag.Migrator.Tests` · `MySqlModelTests` (Unit: the migrations match the model) · `MySqlDialectTests`, `DeploymentSettingsTests` (Unit) |

**Coverage:** ≥ 80 % line per plugin · **Verify:** `test-conformance`, nightly matrix

---

### WP-10.4 — Large-scale validation

**Requirements:** NFR-SCALE-003, 005 · **Size:** L

| Code | Tests |
|---|---|
| Corpus generator for 100 million chunks with realistic vector distribution; multi-tenant generator for 10,000 workspaces; store-specific tuning guides (shards, replicas, index parameters, tenant placement) produced from results | `ScaleSearchScenario` (latency within 2× NFR-PERF-001 at 100 million chunks) · `ScaleTenancyScenario` (10,000 workspaces: no per-workspace infrastructure objects; fair scheduling holds; isolation suite sample passes) · `ScaleIngestionScenario` (sustained ingestion with autoscaled workers; queue age bounded) · `ScaleCorpusTests`, `TenantPopulationTests`, `ScaleProfileTests`, `AutoscalePolicyTests` (Unit) |

**Verify:** dedicated scale environment (`PRISMRAG_SCALE_PROFILE=full`); results committed as a report. Until one exists, the same scenarios at a reduced scale on a workstation (`local`), reported as that scale and never as the plan's (STATUS deviations, 2026-12-07)

The suite is the folder `Scale` of `tests/PrismRag.LoadTests`, at the tier `Scale` (`./build.ps1 test-scale`), beside WP-9.9's load harness, whose reports, gates and drivers it uses. `ScaleCorpus` (with `ScaleCorpusSpec` and `ClusteredVectors`) writes each chunk's record from its number and the seed: workspace, dataset, document, text drawn as the reference corpus draws it, and a vector near its document, near a topic of its workspace, leaning toward one shared direction, as embeddings of real text cluster; nothing is held per chunk, so a loader takes any range of numbers. `TenantPopulation` is the multi-tenant generator: 10,000 workspaces whose sizes follow Zipf's law, one to three datasets each, every workspace one document before the others are drawn by size along a low-discrepancy sequence. `ScaleSearchScenario` writes the corpus to each store through the search port, as the indexer writes, then measures the request the recall step sends (both legs, 1,024 candidates a leg, 64 returned) for questions drawn evenly from the chunks: the store's time, the platform's own around it being WP-9.9's. `ScaleTenancyScenario` counts each store's objects after one workspace and after all, samples isolation in pairs (searches with the other's question and datasets, reads by the other's id, scans, and on PostgreSQL a read without the workspace setting), and on the platform makes the workspaces through the API, counts the database's objects, tries the other's dataset with each workspace's own key, and queues jobs from every workspace on the PostgreSQL queue for NFR-SCALE-008 at full tenancy. `ScaleIngestionScenario` uploads at a sustained rate, with a simulated embedding provider's latency, while `QueueAutoscaler` applies the Scale profile's rule (`AutoscalePolicy`, KEDA's over the queue's rows) to in-process workers, or the deployment's own autoscaler scales (`PRISMRAG_SCALE_AUTOSCALER=external`); the oldest job's age is read from the system status. Profiles `smoke`, `local` and `full` (100 million chunks on Qdrant, Elasticsearch and OpenSearch; 10,000 workspaces; workers 1 to 16). The tuning guide is `docs/operate/search-tuning.md` and the report `docs/operate/scale-validation.md`.

---

### WP-10.5 — Migration toolkit

**Requirements:** FR-MIG-001…003; ADR-026 · **Size:** L

| Code | Tests |
|---|---|
| `tools/PrismRag.Migration` console: `ExportReader` (reads the reference implementation's exported relational data and object storage layout through a documented, versioned mapping), `ImportPlanner` (users → users and workspaces; model configuration without secrets; datasets with mapped settings; documents with original files; chat assistants; agent definitions), `ImportExecutor` (idempotent upserts keyed by source ids recorded in an import ledger; documents queued for re-ingestion), `AgentDefinitionConverter` (best-effort node and tool mapping with an unmapped-items report), `MigrationReport` | `ExportReaderTests` (fixture export parsed) · `ImportPlannerTests` (settings mapping table per template; unknown settings reported) · `ImportExecutorTests` (second run creates nothing new; partial failure resumes) · `AgentDefinitionConverterTests` (mapped nodes equivalent on fixtures; every unmapped element listed) · `MigrationAcceptanceTests` (imported dataset answers the fixture questions after re-ingestion) |

**Coverage:** ≥ 85 % line · **Verify:** `test-unit`, `test-integration`

The mapping document for the source formats is maintained with the tool, outside the product specification, and is the only place that describes the reference implementation's formats.

The tool is a client of the public API (ADR-026): it signs in as a platform administrator and makes every resource through `PrismRag.Client`, never through the database. The export it reads is one text file per table, as the source database's command-line client writes it in batch mode, and the object storage copied to one folder per bucket; secret columns are never read. Each team of the source becomes a team workspace owned by the importing administrator, with its members invited in mapped roles, because the API makes a workspace for its caller only; the original owner is invited as an administrator and the report asks for the workspace to be transferred once they accept. Passwords and provider API keys are not carried over: users set a password through the reset, and an operator may give the keys in an options file read at run time. The ledger is a file beside the export; a step that fails is reported and the run goes on with what does not need it. The tool sits in `tools/PrismRag.Migration` (document 00, section 2) with its tests in `tests/PrismRag.Migration.Tests`: `ApiImportTargetTests` (Unit) beside the listed classes, and `MigrationAcceptanceTests` (Integration) on the API test host with PostgreSQL in a container. The operator's guide is `docs/operate/migration.md`.

---

### WP-10.6 — Optional protocol adapters and skills

**Requirements:** FR-API-011, 021; FR-TOOL-030 · **Size:** L

| Code | Tests |
|---|---|
| `PrismRag.Adapters.A2A` (published agents exposed through the Agent-to-Agent protocol using the framework's preview hosting; listed in `PreviewAdapters.txt`), `PrismRag.Adapters.AgUi` (AG-UI endpoint for published agents), both dynamic plugins of the port `ProtocolAdapter` over `PrismRag.Adapters.Common` (`PublishedAgent`, an `AIAgent` over `IAgentCompletions`); Responses-style endpoint for agents (`POST /openai/v1/responses`, `PrismRag:Adapters:Responses:Enabled`); declarative-workflow import/export adapter (`PrismRag.Adapters.Declarative`, compiled in, stateless conversion routes) | `A2AAdapterTests` (agent card discovery, task round trip) · `AgUiAdapterTests` (event stream shape) · `DeclarativeInteropTests` (round trip of a supported subset; unsupported constructs reported) · `ResponsesWriterTests` (output items) · `ResponsesEndpointTests` (component) · the adapters in `AuthorizationMatrixTests` and `SurfaceIsolationTests` |
| Skill spaces: `SkillSpace` aggregate over a folder in the file manager (Agents module; the folder read through the Knowledge contract `IFileTree`), `SkillIndexer`, `FileManagerSkillsSource` (an `AgentSkillsSource` for the framework's skills provider, in `PrismRag.AI` over `ISkillSpaceReader`), skill search endpoints, Agent node setting to attach skill spaces (`skillSpaces`); web: the Agent node's skill-space setting and the Skills page | `SkillIndexerTests` · `FileManagerSkillsSourceTests` (skill discovered and loaded on demand; scripts executed only through the sandbox) · `SkillSearchTests` · `AgentNodeSkillsTests` |

**Coverage:** default thresholds; adapters ≥ 80 % · **Verify:** `test-component`

---

### WP-10.7 — Compliance evidence pack

**Requirements:** E5-3; NFR-PRIV; NFR-SEC-016, 017 · **Size:** M

| Deliverable | Content |
|---|---|
| Controls mapping | Product controls mapped to common control frameworks, each linked to the automated test or procedure that evidences it |
| Data-flow inventory | Every store and outbound destination by data category, generated from the options catalogue and the egress inventory test |
| Audit samples | Export of audit events for the scripted compliance scenario |
| Retention and deletion evidence | Output of `DeletionCompletenessChecker` for the scripted scenario |
| Security test reports | Isolation, authorization, penetration test and scan reports for the release |

| Code | Tests |
|---|---|
| The controls mapping `docs/compliance/controls-mapping.md`: product controls `PC-nn` mapped to ISO/IEC 27001:2022 Annex A, the SOC 2 trust services criteria and GDPR articles (identifiers only), each with its requirements and its evidence (test classes or methods, documents, procedures); `ControlsMapping` (the reader, with the frameworks' identifier ranges), `TestCatalogue` (the test classes of the compiled test assemblies, inherited tests and tiers included, read with the metadata reader) in `PrismRag.Deployment.Tests` | `EvidencePackBuildTests` (every control cites valid identifiers, requirements of the product and evidence; every linked test exists in the compiled test assemblies; every linked document exists; the builder collects every file the pack's tests write) |
| `DataFlowInventory` (`PrismRag.Deployment.Tests`): the stores and destinations by data category, with the plugins of each read from the manifests compiled into the hosts and the keys that name each endpoint from the options catalogue; the tables of `docs/operate/data-flow-inventory.md` generated from it | `DataFlowInventoryTests` (every port placed, every endpoint key claimed, every plugin listed, every named section exists, the page is the one the code gives); `EgressInventoryTests` writes what a journey reached |
| The scripted compliance scenario through the API host and its workers: sign-in, a team with an invited member and a role change, an API key made and revoked, content, retention, export, the deletion of a document, a member and the workspace; the audit log exported and its chain verified by the platform and by an independent verifier (`AuditChain`); the deletion check before and after each deletion; `EvidenceOutput` (`PrismRag.Testing`) writes the pack's files under `PRISMRAG_EVIDENCE_DIR` | `ComplianceScenarioTests` (Integration, `PrismRag.Platform.Tests`) |
| The target `evidence-pack` (`build/targets/evidence-pack.ps1`, `build/lib/EvidencePack.psm1`): from a committed tree, builds, checks the links, runs every linked test of the Unit, Component, Integration, Security and Conformance tiers with its TRX report, runs `scan` and `scan-history`, adds the penetration test's state (`PRISMRAG_PENTEST_REPORT`), the threat-model review and the images' bills of materials, writes `controls/results.md`, an index and a manifest with the SHA-256 of every file under `artifacts/evidence-pack/<commit>`; `release-check` checks E5-1…E5-3 | `evidence-pack.Tests.ps1` (Pester: grouping of the linked tests, TRX reading, the results of the controls, the manifest) |
| The guide `docs/compliance/evidence-pack.md` (what the pack holds, how to build it, how to verify the audit sample, the penetration test's state) | — |

**Tests:** `EvidencePackBuildTests` (the pack builds from the release commit and every linked test exists and passes: the test checks the links against the compiled assemblies; the target runs the linked tests on the commit and fails on any that fails).

**Done when:** all R5 exit criteria in the product roadmap hold. Until the independent penetration test (NFR-SEC-017) and the full-scale runs of WP-10.4 are made, the pack is assembled with them marked open.
