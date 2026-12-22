# Phase 9 — General Availability

**Goal.** Make the product operable, administrable and provably safe at production scale: admin console, complete CLI and client libraries, external sign-in and roles, remaining model providers, scale-out infrastructure plugins, deployment profiles, and the security, performance and accessibility sign-offs.

**Milestone.** M7 — **R3 (GA)**, together with Phase 6: release 1.0, which ships R1, R2 and R3 together. **Effort.** ≈ 26 engineer-weeks.

**Entry criteria.** Phases 5 and 6 complete.

**Exit criteria.** Product roadmap E3-1…E3-9:

1. Journeys J3, J4, J7 and J8 pass end to end.
2. Every non-functional target is met on the reference corpus and hardware.
3. The chaos suite shows no lost work under host and dependency failures.
4. Security test sets pass; an independent penetration test has no open high or critical finding.
5. The accessibility audit passes WCAG 2.2 AA on the top 20 screens.
6. The scale profile is deployed from repository assets and soak-tested for 72 hours.
7. The mutation-score gate is met for core projects.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 9.1 | External sign-in, roles and account lifecycle | L | 1.10 |
| 9.2 | Admin console and system status | L | 1.11 |
| 9.3 | Usage, quotas and data retention | L | 2.7 |
| 9.4 | CLI completion and client libraries | L | 6.4 |
| 9.5 | Remaining model providers and model groups | L | 2.5 |
| 9.6 | Object storage, cache and broker plugins | XL | 1.4, 1.5 |
| 9.7 | Deployment: images, Docker Compose profiles, Kubernetes assets | XL | 9.6 |
| 9.8 | Observability pack and per-workspace trace export | M | 0.10 |
| 9.9 | Performance, load and soak | L | 9.7 |
| 9.10 | Security hardening and threat-model review | L | all |
| 9.11 | Localisation and accessibility | L | all UI |
| 9.12 | Upgrade, backup and restore, GA release | L | 9.7 |

---

### WP-9.1 — External sign-in, roles and account lifecycle

**Requirements:** FR-ID-003, 004, 012, 022, 040, 042 · **Size:** L

**Code** — module `Identity`, with the parts other modules and the infrastructure add

| Type | Responsibility |
|---|---|
| `ExternalLoginService`, `ExternalProviderOptions`, `ExternalSignInHandler` | OpenID Connect code flow with PKCE for configured providers (Microsoft Entra ID, Google, GitHub, generic) under `PrismRag:Identity:ExternalProviders:{id}`; state, nonce and verifier in a sealed cookie; the ID token's issuer, audience, expiry and nonce checked; account creation or linking by verified email; `GET /api/v1/auth/external`, `…/{provider}/start`, `…/{provider}/callback` |
| `RoleMatrix` completion | Viewer and Editor distinctions enforced on all endpoints added since Phase 1, checked by a generated suite over every permission route and kind of resource |
| `DocumentUploaderAccessRule`, `DocumentRefResolver` (Knowledge) | Uploader retains read, update and delete on their own documents after losing dataset access, through `GET`, `PATCH`, `DELETE /api/v1/documents/{documentId}` |
| `EmailConfirmationFlow` | Confirmation required when SMTP is configured: `SignInHandler` refuses an unconfirmed address with `auth.email_unconfirmed`; `POST /api/v1/auth/email/resend`; the web client's `/confirm-email` page |
| `DeleteAccountCommand` + `AccountDeletionJobHandler` | `DELETE /api/v1/me`; ownership transfer or workspace deletion precondition; removes or anonymises personal data across modules through `UserDeleted` handlers (`DeletedUserChats` in Conversations) |
| `WorkspaceDeletionJobHandler`, `IWorkspaceDataEraser`, `WorkspaceRowEraser` | Index records by scope (`KnowledgeIndexEraser`, `MemoryIndexEraser`), blobs by prefix, rows by workspace in every table with the workspace policy; audited completion |
| Audit coverage, `AuditContext` | Audit events for every security-relevant action listed in FR-ID-040, with actor and target; `<kind>.sharing_change` for a change of sharing scope |

**Tests** — `PrismRag.Identity.Tests` (the lifecycle through the whole API host, `LifecycleApi`), `PrismRag.Security.Tests`; web `SignInPage.test.tsx`, `SettingsPages.test.tsx`

| Test class | Tier | Cases |
|---|---|---|
| `ExternalLoginTests` | Component (fake identity provider) | code flow with PKCE creates a user · existing email links instead of duplicating · unverified email rejected · state mismatch rejected · provider disabled → not offered · GitHub's primary verified address |
| `EmailConfirmationTests` | Component | unconfirmed address refused until confirmed · resend answered alike for any address · no confirmation without email |
| `ViewerEditorMatrixTests` | Security | generated matrix across all R3 endpoints for both roles · every state-changing route a viewer may call is a reviewed use · every kind of resource has a seeder |
| `UploaderAccessTests` | Component | removed member reads and deletes own upload by id only; cannot list the dataset · same when the dataset becomes private to another |
| `AccountDeletionTests` | Integration | personal data absent from all tables and index after completion · email can register again · owned workspace must be transferred first |
| `WorkspaceDeletionTests` | Integration | no rows, records or blobs remain for the workspace · audit record written · a repeated job does nothing |
| `AuditCoverageTests` | Component | each listed action yields exactly one audit event with actor, target and outcome · a refused external sign-in is audited as a failure |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`, `test-security`

---|---|
| `ExternalLoginService` | OpenID Connect code flow with PKCE for configured providers (Microsoft Entra ID, Google, GitHub, generic); account creation or linking by verified email; provider configuration through options |
| `RoleMatrix` completion | Viewer and Editor distinctions enforced on all endpoints added since Phase 1 |
| `DocumentUploaderAccessRule` | Uploader retains read, update and delete on their own documents after losing dataset access |
| `EmailConfirmationFlow` | Confirmation required when SMTP is configured |
| `DeleteAccountCommand` + `AccountDeletionJobHandler` | Ownership transfer or workspace deletion precondition; removes or anonymises personal data across modules through `UserDeleted` handlers |
| `WorkspaceDeletionJobHandler` | Index records by scope, blobs by prefix, rows by workspace; audited completion |
| Audit coverage | Audit events for every security-relevant action listed in FR-ID-040 |

**Tests** — `PrismRag.Identity.Tests`, `PrismRag.Security.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ExternalLoginTests` | Component (fake identity provider) | code flow with PKCE creates a user · existing email links instead of duplicating · unverified email rejected · state mismatch rejected · provider disabled → not offered |
| `ViewerEditorMatrixTests` | Security | generated matrix across all R3 endpoints for both roles |
| `UploaderAccessTests` | Component | removed member reads and deletes own upload by id only; cannot list the dataset |
| `AccountDeletionTests` | Integration | personal data absent from all tables and index after completion · email can register again · owned workspace must be transferred first |
| `WorkspaceDeletionTests` | Integration | no rows, records or blobs remain for the workspace · audit record written |
| `AuditCoverageTests` | Component | each listed action yields exactly one audit event with actor, target and outcome |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`, `test-security`

---

### WP-9.2 — Admin console and system status

**Requirements:** FR-ADM-001…005, 008 · **Size:** L

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `PrismRag.Platform` | Admin endpoints `/admin/status`, `/admin/settings` (list, set, reset), `/admin/plugins`, `/admin/jobs/dead-letters` (list, re-drive, discard), `/admin/audit` | Platform-admin policy on the whole group; every change audited |
| `PrismRag.Identity` | Admin endpoints `/admin/users` (list, create, activate/deactivate, reset password, grant/revoke admin, delete), `/admin/workspaces` (list, delete) | The module that keeps the users, their sessions and the workspaces maps them; the last active platform administrator is kept |
| `PrismRag.Platform` | `SystemStatusService`, `DependencyHealth`, `PostgresHostHeartbeatWriter` (table `host_heartbeats`) | Dependency health, host heartbeats with roles, versions and served queues (missing after 30 s), queue depth and age, active jobs and runs (`IActiveWorkCounter`), provider health |
| | `RuntimeSettingsCatalog`, `RuntimeLogLevel` | Typed, validated settings with descriptions, types and choices: log level (`logging.level`), registration mode (`identity.registration`), job concurrency (`jobs.concurrency`), the rate and body limits; change propagated within 10 s |
| | `PluginInventory` | Version, kind, capabilities, providers, health and configuration status, a misconfigured plugin with its validation error (`PluginHost.SettingsProblems`) |
| `PrismRag.Abstractions`, `queue.postgres`, broker plugins | `IDeadLetterQueue`, `DeadLetter` | The dead letters an operator lists, re-drives once and discards |
| `prismrag-web/src/features/admin` | Pages for settings, users, workspaces, status, plugins, sandbox, jobs, audit | Route guard on the platform-admin claim |

Quota defaults join the settings catalogue with the quotas (WP-9.3); feature flags join it when a feature can be switched at run time. The `admin` CLI commands are WP-9.4's.

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `AdminEndpointsTests` (`PrismRag.Identity.Tests`, the whole API host) | Component | non-admin → 403 and anonymous → 401 on every admin route (generated) · deactivate blocks sign-in and ends sessions · reset password invalidates sessions · cannot remove, deactivate or delete the last platform admin · users and workspaces listed, searched, created, deleted · registration mode at run time · status, plugins and settings answer · dead letters through the API |
| `SystemStatusServiceTests` | Component (fake time) | stopped worker shown missing within 30 s · degraded dependency reported · queue metrics accurate · a queue whose workers are all missing still shown with its depth and age · heartbeat records served queues |
| `RuntimeSettingsTests` | Integration (two hosts) | log-level change effective on both within 10 s · invalid value rejected · the catalogue's types, groups and choices |
| `PluginInventoryTests` | Unit | a misconfigured plugin shows its validation error · providers, selection and health |
| `DeadLetterTests` (`PrismRag.Plugins.Queue.Postgres.Tests`) | Component | list shows error and job · re-drive re-enqueues once · discard removes |
| `AdminGuardTests`, `UsersPageTests`, `WorkspacesPageTests`, `AdminSettingsPageTests`, `PluginsPageTests`, `JobsPageTests`, `AuditPageTests`, `SandboxPageTests`, `StatusPageTests` | Unit (Vitest) + UI | states, confirmations, guard redirects |

**Coverage:** core thresholds; web group · **Verify:** `ci-pr`, `test-ui`

---

### WP-9.3 — Usage, quotas and data retention

**Requirements:** FR-ADM-006, 007, 012; NFR-PRIV-003, 004 · **Size:** L

**Code** — module `Platform`, with the parts the other modules add through its contracts

| Type | Responsibility |
|---|---|
| `IQuotaService`, `QuotaService`, `IQuotaMeasure`, `QuotaSettings`, `QuotaAdministration` | Limits per workspace (`quotas`): storage, documents, pages per month, tokens per month, concurrent runs; soft-warning and hard-stop thresholds, the platform's defaults as runtime settings; monthly counters (`quota_usage`) that the usage sink adds the tokens and pages it writes to; storage and documents measured by the Knowledge module, concurrent runs by the Agents module; `platform.quota_warning` once a period; `GET /workspaces/{id}/quotas`, `GET`, `PUT /admin/quotas/{workspace}[/{kind}]` |
| `QuotaAdmissionFilter`, `QuotaAdmissionFilters.RequireQuota` (infrastructure) | Checks at upload (the content routes) and completion start (the completion routes); the ingestion service checks at ingestion start, and `QuotaRunAdmission` (Agents, an `IRunQuota`) at run start |
| `UsageReportHandler`, `UsageCsv` (Models, extending WP-2.7) | Per workspace, user, feature and model with CSV export, with documents, pages and storage: the Knowledge module records each uploaded document and the Ingestion module each document's parsed pages as usage records of their own kinds (`UsageKind.DocumentUpload`, `DocumentPages`); `usage_daily.units` |
| `RetentionPolicy`, `IRetentionPurger`, `RetentionJobs`, `TemporaryBlobPurger`, `WorkspaceRetention` | Conversations and agent sessions, run history, logs (the ingestion log's setting), audit (partition drops, platform-wide), temporary blobs, soft-deleted assistants, agents and sessions — per-workspace overrides; purgers in Conversations (`ConversationPurger`, `DeletedAssistantPurger`) and Agents (`AgentRunHistoryPurger`, `AgentSessionPurger`, `DeletedAgentPurger`); `GET`, `PUT /workspaces/{id}/retention[/{category}]`; `IWorkspaceDirectory` (Identity) for the workspaces the temporary blobs are looked for in |
| `DeletionCompletenessChecker`, `IDeletionProbe` | Verifies derived data removal after deletes (used by tests and `GET /admin/deletion-check`): rows by workspace or id, blobs by prefix, index records and orphaned document folders (`KnowledgeDeletionProbe`); the Ingestion module removes a deleted document's blobs and the cached vectors and enrichment answers it made (`DeletedDocumentCaches`, `DeletedDatasetCaches`) |
| `WorkspaceExportService`, `WorkspaceExportJob(Handler)`, `IWorkspaceExportContributor` (NFR-PRIV-004) | Exports a workspace's configuration and content as a documented archive: datasets and settings, original documents, chunk files, assistants, agent and pipeline definitions, conversations, from each module's contributor; tracked as an operation with a time-limited download (`POST`, `GET /workspaces/{id}/exports[/{exportId}[/download]]`) |
| `prismrag-web/src/features/settings/DataPages.tsx`, `features/admin/QuotasPage.tsx` | `/settings/usage` (usage and quotas), `/settings/data` (retention and export), `/admin/quotas` |

**Tests** — `PrismRag.Platform.Tests` (the whole API host, `DataLifecycleApi`), `PrismRag.Models.Tests`; web `DataPages.test.tsx`, `QuotasPage.test.tsx`

| Test class | Tier | Cases |
|---|---|---|
| `QuotaServiceTests` | Component (fake time) | counters accumulate · period rollover resets · soft threshold emits a warning event once · hard stop rejects new work with `quota.exceeded` · a measured quota warns again once it fell back · the platform's defaults until a workspace has its own · a deleted workspace counts nothing, and the retention pass's sweep removes the counters and limits a deleted workspace left |
| `QuotaAdmissionTests` | Component | each admission point enforces its quota |
| `UsageDashboardTests` | Component | totals reconcile with recorded model calls and ingestion counters · days before the kept events from the roll-up · the export's columns |
| `RetentionJobsTests` | Integration (fake time) | records older than the period purged · newer kept · partition drops · per-workspace override |
| `DeletionCompletenessTests` | Integration | after document, dataset and workspace deletion no chunk, vector, cache entry, blob, row or message content remains · the check is for platform administrators |
| `WorkspaceExportTests` | Integration | archive contains every listed resource in the documented layout · contains no secrets · only owners and admins may export · download link expires |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

---

### WP-9.4 — CLI completion and client libraries

**Requirements:** FR-API-030, 031 · **Size:** L

**Code**

| Project | Item |
|---|---|
| `PrismRag.Cli` | All command areas of product document 05 §9: `assistant list|get|create|delete|ask` (streams), `agent list|get|create|delete|export|import|publish|run` (streams) and `runs list|get|cancel`, `pipeline list|get|delete|export|import|publish|test`, `retrieve`, `model chat|embed|rerank|transcribe|speak`, `workspace members list|invite|remove`, `chunk get|update|delete`, and `admin status` (with the system status), `users list|create|activate|deactivate|grant-admin|revoke-admin|delete`, `workspaces list|delete`, `settings list|get|set|reset`, `plugins list`, `jobs list|redrive|discard`, `secrets rotate`, `diagnostics` (beside `search migrate|verify|rebuild` and `models install` of earlier work packages); every command with `--output json`; a dataset, assistant, agent or pipeline named by its id or its name; `completion bash|zsh|fish|pwsh` over the `[suggest]` directive; packaged as a .NET tool (`PrismRag.Cli`) and as a self-contained single-file binary per runtime by `./build.ps1 pack` (`PRISMRAG_CLI_RUNTIMES`) |
| `PrismRag.Platform` | `POST /api/v1/admin/secrets/rotate` (platform administrators, audited as `secrets.rotate`) over the secret store's `RotateKeysAsync`, for `admin secrets rotate` |
| `PrismRag.Client` | Hand-written convenience layer over the generated client: `Datasets.UploadAsync` and `UploadFileAsync` (resumable, in parts; `UploadInterruptedException` names the session to resume with `UploadOptions.UploadId`), `Documents.WaitForIngestionAsync` (`IngestionFailedException` with the failed run), `Assistants.AskAsync`/`CompleteAsync` and `Agents.RunAsync`/`StartRunAsync` returning `IAsyncEnumerable` of typed events (`AssistantEvent`, `AgentRunEvent`); NuGet package with README and the quick-start sample |
| Plugin SDK packages | `PrismRag.SharedKernel`, `PrismRag.Abstractions`, `PrismRag.Abstractions.Agents` and `PrismRag.Plugins.Sdk` packable, beside the toolkits of WP-0.7 |
| `@prismrag/client` (TypeScript) | Already used by the web client since WP-1.12; here it gains the same helpers (`createPrismRag`: `datasets.upload`, `documents.waitForIngestion`, `assistants.ask`, `agents.run`), a README with samples, a build to ES modules with declarations (`scripts/pack.mjs`), and publication to the npm registry in the release pipeline, for tags only, by trusted publishing with its provenance statement (OIDC, no stored token) |
| Python client | Generated from an OpenAPI 3.0 copy of `openapi/v1.json` (`build/lib/OpenApi30.psm1`) by OpenAPI Generator's `python` generator (Apache-2.0; urllib3, pydantic, python-dateutil, typing-extensions), run from its image pinned by digest, by `./build.ps1 python-client`; a hand-written reader of event streams (`src/Clients/prismrag-client-python`); built and smoke-tested in the release pipeline, and published to PyPI for tags by trusted publishing |
| `docs/samples` | Quick-start samples (≤ 30 lines) in .NET (a file-based program), TypeScript and Python: upload a document, wait for its ingestion and ask a question |
| `.github/workflows/release.yml` | The npm package and the Python client for the release tier's smoke tests; the CLI binaries for five runtimes, the npm package and the wheel among the release's assets, attested; npm and PyPI publication for tags |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `CliCommandCoverageTests` | Unit | every documented command exists and parses with `--output json` · every area has list/get/create/delete where applicable · every command takes `--output json` · the new commands write one JSON document against a stubbed deployment · names resolve to ids · the completion script of each shell · the `[suggest]` directive completes the word at the cursor |
| `CliJourneyTests` | E2E | journey J4's steps from the terminal: an API key and a profile signed in with it; with the key, an upload followed to its end, an assistant's streamed answer, a retrieval and an agent run; the plugins and the system status; the key revoked |
| `ClientConvenienceTests` | Component | upload helper resumes after an interrupted part (an answer lost after the part was stored, a part that never arrived) · carries on with the session of an upload that stopped · wait helper completes on Succeeded, throws on Failed with the run error, gives up after its timeout · typed event streams of an answer and a run · every event name of the contract has its kind |
| `QuickStartSampleTests` | E2E | each sample holds at most 30 lines and no key · the .NET sample compiles and runs against the test host on a port |
| `TypeScriptClientHelpersTests` | Unit (Vitest) | upload helper resumes after an interrupted part · stops with the session and resumes it · wait helper resolves on Succeeded, rejects on Failed with the run error, gives up after its timeout · stream helpers yield typed events · a failure before a stream begins rejects with the problem |
| `GeneratedClientSmokeTests` | Release | the packed npm package installs into a clean Node.js project, and the Python client into a clean virtual environment; each lists datasets and runs its quick-start sample, which streams an answer |

**Coverage:** default thresholds · **Verify:** `ci-pr`, `test-release`, release pipeline

---

### WP-9.5 — Remaining model providers and model groups

**Requirements:** FR-MOD-013, 015, 017, 018 · **Size:** L · *Parallel track per provider*

**Code**

| Project | Content |
|---|---|
| `PrismRag.Plugins.Models.AzureOpenAI` | Key (`api-key` header) and managed-identity auth (a bearer token for Cognitive Services through `Azure.Identity`); the OpenAI SDK on the resource's v1 API (`{endpoint}/openai/v1`); deployments as models, added to an instance by hand, as the data plane does not list them; chat, embedding, speech |
| `PrismRag.Plugins.Models.Anthropic` | Chat with tools, vision and reasoning content through the provider SDK's `Microsoft.Extensions.AI` chat client, the client the framework's provider bridge wraps; the models and what each can do from the provider's listing |
| `PrismRag.Plugins.Models.Google` | Chat, embedding, vision on the Gemini API through the provider SDK's `Microsoft.Extensions.AI` adapters; the models from the listing, the widths of the known embedding models from a small catalogue; a rate limit's delay from the error's retry information |
| `PrismRag.Plugins.Models.Bedrock` | Chat (Converse) and embedding through the provider's `Microsoft.Extensions.AI` integration; an access key whose secret is the instance's credential, or the host's AWS credentials; the provider's own models as presets, others added by hand, as the runtime has no listing |
| `src/Plugins/Models/ProviderShared.cs` | What the three plugins on a vendor SDK share, linked into each: the HTTP client of the instance (the host's resilience pipeline and address guard beneath the plugin's handler), the handler that puts the key on each request and turns an error status into its port failure with the provider's delay, and the error mapping of chat clients and embedding generators |
| `PrismRag.Models` | `ModelGroup` aggregate (table `model_groups`, its members an ordered list), referenced as `name@workspace@group` wherever a model reference is accepted; `ModelGroupFailoverChatClient` (ordered failover on unavailable, rate-limited and timeout errors before the first token), above the members' own pipelines; endpoints `/model-groups` with members added and removed |
| | `AccountBalanceQuery` for providers implementing `IAccountBalanceProvider`, at `GET /provider-instances/{id}/balance` |
| | Playground completion: `POST /models/rerank`; the web client's rerank, transcription and synthesis tabs (the last two on the speech routes) |
| `PrismRag.Abstractions` | `UsageOutcome.FailedOver`: the usage record of a member that a group failed over from |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `AzureOpenAIChatConformance`, `AzureOpenAIEmbeddingConformance`, `AnthropicChatConformance`, `GoogleChatConformance`, `GoogleEmbeddingConformance`, `BedrockChatConformance`, `BedrockEmbeddingConformance` | Conformance | derive the model kits (Anthropic has no embedding models) |
| `<Provider>ProviderPluginTests` | Unit | authentication header or signature, listing, connection check, registration |
| `ModelGroupFailoverTests` | Unit | primary success uses primary · primary unavailable → secondary · no failover after the first token · all fail → last error · failover event recorded in usage |
| `ModelGroupEndpointsTests` | Component | create, add and remove members, order preserved · group usable wherever a model reference is accepted · balance shown for a provider that says it and unsupported otherwise |
| `ModelPlaygroundDialogTests` | Unit (Vitest) | rerank, transcription and synthesis tabs |
| `<Provider>LiveSmokeTests` | Live | one call per capability |

**Coverage:** plugins ≥ 80 %; failover core thresholds · **Verify:** `test-conformance`, `test-unit`

---

### WP-9.6 — Object storage, cache and broker plugins

**Requirements:** NFR-PORT-003, 004, 006; FR-EXT-008 · **Size:** XL · *Parallel track per plugin*

**Code**

| Project | Content |
|---|---|
| `PrismRag.Plugins.Storage.S3` | Streaming multipart upload from one reused buffer, conditional writes (`If-None-Match`), ranged reads, server-side copy, pre-signed URLs; any compatible endpoint |
| `PrismRag.Plugins.Storage.AzureBlob`, `.Gcs` | Blocks staged and committed with the hash, or resumable uploads in chunks; ranged reads; server-side copy; signed URLs (account key or user delegation key; a V4 signature when the credential can sign); managed identity or application default credentials |
| `PrismRag.Abstractions` | `PortId.Cache`, an optional infrastructure port served as `IDistributedCache`; `BlobPrefix.Roots` |
| `PrismRag.Plugins.Cache.Redis` | `IDistributedCache` on Redis or Valkey, the second level of the query vectors' cache (`QueryEmbeddingCache`, which also embeds a query once for callers asking at once); `ILeaseProvider` with fencing |
| `PrismRag.Plugins.Queue.Nats` | JetStream transport carrying job ids as wake-up signals; the job rows of `queue.postgres` remain authoritative; the event bus on durable JetStream consumers |
| `PrismRag.Plugins.Queue.RabbitMq`, `.AzureServiceBus` | Same contract: a topic exchange, or a topic with a filtered subscription per listener, for the signals; a durable queue with a delay queue, or a subscription that dead-letters, for the events |
| `PrismRag.Infrastructure`, `PrismRag.Ingestion`, `PrismRag.Cli` | `BlobMigrator`; the operation `storage.migrate` behind `POST /api/v1/admin/storage/migrate`; `admin storage migrate --target [--workspace] [--wait]` (copy blobs by prefix with verification, resumable) |
| `PrismRag.AppHost` | `PrismRag:AppHost:Storage=s3`, `Queue=nats`, `Cache=valkey`, each a container the hosts are given |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `S3BlobStoreConformance`, `AzureBlobStoreConformance`, `GcsBlobStoreConformance` | Conformance (emulator containers: RustFS, Azurite, fake-gcs-server) | derive `TCK-BLOB` |
| `S3BlobStoreTests`, `AzureBlobStoreTests`, `GcsBlobStoreTests`; `S3ErrorTests`, `AzureBlobErrorTests`, `GcsSigningTests` | Integration; Unit | signed URL read without credentials; a blob larger than a part, block or chunk; a conditional write in parts; prefixes apart; health checks; error translation; signing |
| `RedisLeaseConformance`, `RedisCacheTests`, `QueryEmbeddingCacheTests` | Conformance, Integration, Unit | `TCK-LEASE`; what one host writes or removes the other sees at once; expiry (absolute, sliding); a password from its file; a vector shared between hosts; stampede protection; a second level that fails is a miss |
| `<Broker>JobQueueConformance`, `<Broker>EventBusConformance` | Conformance (containers: NATS, RabbitMQ, the Service Bus emulator) | derive `TCK-QUEUE` and `TCK-BUS` |
| `NatsQueueTests`, `RabbitMqQueueTests`, `ServiceBusQueueTests`, `BrokerSharedTests` | Integration, Unit | broker outage → jobs still written and found by polling, and signals resume; a worker woken at once; what a signal carries; a failing event given up or dead-lettered without holding up the next |
| `StorageMigrationTests`, `StorageCommandTests` | Integration, Component | filesystem → S3-compatible copy verified by hash; resumable; a copy that reads back different fails; the CLI's migration and its refusals |
| `ProviderMatrixE2E` | E2E (one combination in every run; the nightly matrix, `PRISMRAG_E2E_MATRIX=1`) | end-to-end suite on each combination: {PostgreSQL, Qdrant} search × {filesystem, S3} storage × {PostgreSQL, NATS} queue |

**Coverage:** plugins ≥ 80 % · **Verify:** `test-conformance`, nightly matrix

---

### WP-9.7 — Deployment: images, Docker Compose profiles, Kubernetes assets

**Requirements:** NFR-PORT-002…005, 008; FR-ADM-011 · **Size:** XL

**Code**

| Item | Content |
|---|---|
| Container images (`build/targets/images.ps1`) | `prismrag/api`, `prismrag/worker` (with parser-host native assets), `prismrag/migrator`, `prismrag/cli`, `prismrag/sandbox-executor` (the sandbox's languages); x64 and arm64, each platform built and tagged `<version>-amd64` and `<version>-arm64` (`PRISMRAG_IMAGE_PLATFORMS`), the first also `<version>`; non-root; read-only root; base images pinned by the digest of their multi-platform index; an SPDX bill of materials (syft) and a vulnerability report (trivy, from the image itself, which covers the distribution's packages) for each image and platform under `artifacts/images`. One multi-architecture tag and the signatures come with publication to a registry (WP-9.12) |
| `deploy/compose/` | `dev`, `minimal`, `standard` — the complete specification is document 13; the air-gapped overlay `standard/compose.airgap.yaml`; health checks on every development service |
| `deploy/kubernetes/` | Kustomize manifests: a base (deployments per group of roles — the API, the ingestion workers, the other background roles —, services, ingress, config maps, secret references, the migrator job, a horizontal autoscaler for the API, a KEDA scaler on the ingestion queue's depth, pod disruption budgets, network policies), a component that installs the layout model pack, and the overlays `scale` (a production cluster) and `local` (a cluster on one machine, with PostgreSQL and an object store in the namespace) |
| `PrismRag.Migrator` | `--wait <seconds>`: changes nothing and waits until the database is at a schema the release runs against (`SchemaWait`, the hosts' `SchemaVersionGuard`); each host pod's init container, so the hosts start after the migration job |
| `build/targets/deploy-assets.ps1`, `build/tools.json`, `build/lib/Tools.psm1` | Checks the Compose files and the Kubernetes manifests against the options catalogue (the deployment tests), renders each overlay and validates it with kubeconform, pins the third-party images by digest (`artifacts/deploy`); the pinned tools (kubectl, kind, kubeconform, syft, trivy, KEDA's manifest), downloaded into `artifacts/tools` and checked by SHA-256, or run as images pinned by digest |
| `tests/PrismRag.Deployment.Tests` | `OptionsCatalogue`: every configuration key the hosts read, built from their assemblies (options types bound from a section, each plugin's options under `Catalogue:<id>` and its infrastructure ports' `Options`, each port's `Provider`, the keys read by name) |
| `docs/deploy/*.md` | Per-profile guides (Minimal, Standard, Kubernetes, air-gapped), images, sizing, TLS and reverse proxy, upgrade |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `ComposeFilesTests` | Unit | `docker compose config` succeeds for every file and profile combination · every variable given to a Prism-RAG container exists in the options catalogue · every interpolated variable is documented in `.env.example` · no default credentials present · secrets are files · every long-running service has a health check (the observability profile's collector and dashboard excepted, document 13 §8) · the security settings of document 13 §8 · images pinned · the air-gapped overlay leaves a route out to the proxy alone |
| `KubernetesManifestTests`, `OptionsCatalogueTests` | Unit | every setting and variable of a Prism-RAG container is in the options catalogue · pods non-root, read-only, without capabilities or token, memory bounded · every deployment probed, waiting for the migration, with a disruption budget and `maxUnavailable: 0` · the ingestion workers scaled on queue depth · secrets references only · default-deny ingress · release image tags · every file named by its kustomization; the catalogue's keys |
| `SchemaWaitTests` | Unit | the wait ends once the schema is recorded, through an unreachable database and an older schema · a schema never recorded ends it with the reason · a newer major schema is not one to run against |
| `ComposeMinimalSmokeTests`, `ComposeStandardFullSmokeTests` | E2E | as defined in WP-4.12 and WP-8.11, on release images |
| `ImageTests` | E2E | runs as non-root · read-only root filesystem works · image scan has no high or critical finding · SBOM present · both architectures start (arm64 under emulation) |
| `AirGappedDeploymentTests` | E2E | with outbound network blocked, the standard profile starts, installs the layout model pack from an offline bundle, and completes ingest-and-ask against a local model endpoint |
| `KubernetesAssetsTests` | E2E (cluster in CI) | manifests apply to a test cluster · migrator job completes before deployments become ready · autoscaler reacts to queue depth · rolling update keeps the API available |

**Verify:** `./build.ps1 images`, `./build.ps1 deploy-assets`, `test-e2e`

---

### WP-9.8 — Observability pack and per-workspace trace export

**Requirements:** NFR-OBS-001…007; FR-ADM-009 · **Size:** M

**Code**

| Item | Content |
|---|---|
| `PrismRag.Infrastructure/Telemetry` | Activity sources and meters catalogue (`TelemetryCatalog`); `SpanEnrichmentProcessor` (the workspace on every span, revealed secrets masked) and `LogEnrichmentProcessor` (the workspace on every log record); `WorkspaceTraceExportProcessor` and `WorkspaceTraceExportRegistry` forwarding a workspace's generative-AI spans to its own OTLP endpoint (headers stored as secrets); `HostResourceMetrics`; `AddPrismRagTelemetry`, which the hosts call before their exporters |
| `PrismRag.Models` | `TelemetryContentPolicy` (WP-2.3) keeps the content policy where content enters spans; `ModelMetadataChatClient`, `ModelMetadataEmbeddingGenerator` name the provider and model to the generative-AI instrumentation |
| `PrismRag.AI`, `PrismRag.Retrieval`, `PrismRag.Infrastructure/Resilience` | The run metrics and spans (`RunMetrics`, meter and source `PrismRag.Runs`; `runs.trace_parent`, which each segment of a run continues; the Agent Framework's workflow instrumentation on every compiled workflow); the retrieval span, duration and cache lookups; the provider circuit gauge |
| Endpoints (`PrismRag.Platform`) | `/workspaces/{id}/trace-export` (get, set, delete, test): `TraceExportService`, `TraceExportLoader` |
| `deploy/observability/` | Dashboards (requests, queues, ingestion, retrieval, models, runs) and alert rules (queue age, error rate, provider breaker open, dead letters, disk and memory); the observability profile's collector offers the metrics for scraping |
| `docs/operate/telemetry.md` | Signals, attributes, content policy |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `TraceShapeTests` (`PrismRag.Api.Tests`) | Integration (in-memory exporter) | one trace per chat turn spanning retrieval and model call · one trace per ingestion run across queue hops · generative-AI attributes present |
| `MetricsInventoryTests` (`PrismRag.Api.Tests`) | Integration | every metric in the catalogue is emitted during the end-to-end path (an upload ingested, chat turns, retrievals with and without hits, a failed request), but those the catalogue marks conditional |
| `TelemetryContentTests` (`PrismRag.Api.Tests`) | Security | no prompt, completion, document text or secret in spans, logs or metrics by default · content captured only with both switches · redaction applied |
| `WorkspaceTraceExportTests` (`PrismRag.Api.Tests`) | Component (fake collector) | only that workspace's model spans forwarded · bad endpoint does not affect requests · headers masked |
| `ObservabilityAssetsTests` (`PrismRag.Deployment.Tests`), `TelemetryProcessorsTests` (`PrismRag.Infrastructure.Tests`) | Unit | the dashboards and alert rules read only metrics of the catalogue, every instrument is on a dashboard, the plan's alerts are there · the workspace on a span, a revealed secret masked, the traces address of an endpoint, its headers never shown |

**Coverage:** default thresholds · **Verify:** `test-integration`, `test-security`

---

### WP-9.9 — Performance, load and soak

**Requirements:** NFR-PERF, NFR-SCALE, NFR-AVAIL-001…006, 008, 009 · **Size:** L

**Code** — `tests/PrismRag.LoadTests`, `tests/PrismRag.E2E.Tests/Chaos`; the build targets `test-load`, `test-soak` and `bench`; the workflow `.github/workflows/performance.yml`

| Item | Content |
|---|---|
| Reference corpus generator | `ReferenceCorpus`, `ReferenceCorpusSpec`: 10,000 documents / 2 million chunks of 1,024 dimensions (`Reference`); 50-workspace variant of 40,000 chunks each (`MultiTenant`); `R1` (100,000 chunks) and `PostgresScale` (5 million) by `PRISMRAG_LOAD_CORPUS`. Mixed PDF, DOCX, HTML, Markdown and text, written lazily; words drawn from a 20,000-word vocabulary by Zipf's law, so keyword search meets the selectivity of real text; questions name a document's code and two of its rare words |
| Load driver | Over the public API: `LoadSession` and `LoadWorkspace` (an API key per tenant, `HttpClient` from `IHttpClientFactory`, round robin over the API replicas), `LoadDriver` (closed loop for latency, open loop on a schedule for bursts, with channels of work), `LoadRecorder` (outcomes by kind, `LatencyHistogram` of fixed size, the meter `PrismRag.LoadTests`), `SimulatedModelEndpoint` (OpenAI-compatible, first token after 800 ms, the arrival of each request and the write of each token recorded on the run's clock) |
| Deployments | `InProcessDeployment` (the API host in the test process on ports of the machine, as API and worker replicas of one PostgreSQL database in a container of the run's own with a memory limit; the smoke profile's) and `RemoteDeployment` (a deployment `PRISMRAG_LOAD_TARGET` names, scaled by `PRISMRAG_LOAD_SCALE_COMMAND`, probed through `docker stats`) |
| Profiles and gates | `LoadProfile`: `smoke` (one machine, minutes), `weekly` and `release` (the plan's scale: reference corpus, 1,000 streams, API ×1…8, workers ×1…16, soak 1 h and 72 h). `Gates`: each gate of the test table at its NFR target; the smoke profile reports, without enforcing, the gates one machine cannot show (scale efficiency, 1,000 streams per host). `LoadReport` writes `artifacts/perf/<profile>/<scenario>.json` and `summary.md` |
| Load scenarios | Retrieval; chat with the simulated model; management traffic; ingestion throughput; horizontal scale with the backlog's drain rate; fairness; burst at 10×; concurrent streams |
| Soak | `SoakScenario`: mixed workload for the profile's soak time with memory (the settled heap in process, the container's use otherwise) and handle samples; `Trend` fits a least-squares line after the warm-up |
| Chaos scenarios | `ChaosComposeFixture`: the Standard profile with PostgreSQL, Qdrant, the object store and NATS in containers of their own, two API replicas and two workers, every container labelled `prismrag.test=chaos`; only containers of the run's own Compose project are touched. Kill API, worker, parser host; pause database, search store, blob store, broker; network partition of a worker; worker stopped with its grace; poison job |
| Performance fixes | As found, each with a benchmark or a test that reproduces it (see the record of WP-9.9) |
| Fixes of the defects the chaos suite found | Readiness reports a database that does not answer within two seconds (`RelationalStoreHealthCheck`); a dead letter or a job whose payload is not a job envelope is listed as unreadable, or set aside at its lease, instead of failing the list or the lease (`DeadLetter.PayloadUnreadable`, `payloadUnreadable` in the API); the NATS event bus pulls eight events at a time and reports a running handler's progress, so that an event held by a host that stopped answering goes to another within `EventVisibilityTimeout`, now 30 s; the Qdrant store reads a scope id written as the platform writes it in filters, and shows it so in facets and in the tests on the records read back |

**Tests**

| Scenario | Class (project, tier) | Gate |
|---|---|---|
| Retrieval | `RetrievalLoadScenario`, `RetrievalLatencyBench` (`PrismRag.LoadTests`, Perf) | NFR-PERF-001 |
| Chat overhead and time to first token | `ChatLoadScenario`, `ChatOverheadBench` (Perf) | NFR-PERF-002, 003, 004 |
| Management API | `ManagementApiLoadScenario` (Perf) | NFR-PERF-005 |
| Ingestion throughput (text and layout) | `IngestionThroughputBench` (Perf); layout: `PdfLayoutThroughputBench` of WP-5.3, which `bench` runs with the layout assets | NFR-PERF-010, 011 |
| Horizontal scale (API ×8, workers ×16) | `HorizontalScaleScenario` (Perf) | NFR-SCALE-001, 002 |
| Fairness under saturation | `FairnessScenario` (Perf) | NFR-SCALE-008 |
| Burst | `BurstScenario` (Perf) | NFR-SCALE-009 |
| Streams | `ConcurrentStreamsScenario` (Perf) | NFR-SCALE-006 |
| Chaos | `PlatformChaosTests` (`PrismRag.E2E.Tests`, Chaos), with `DurableRunChaosTests` of WP-6.17 | NFR-AVAIL-002, 003, 005, 006, 009 |
| A database that does not answer (found later, D-R1-03) | `DatabaseUnavailableTests` (`PrismRag.Api.Tests`, Component; the host on a port, its database behind a proxy that pauses): a request ends with `503 database.unavailable` within 15 s and the host works again after; `DatabaseAvailabilityTests` (Unit; a request whose own command did not answer is answered 503 and wakes the monitor, and the next request goes on, D-R1-63) | NFR-AVAIL-008 |
| The defects the chaos suite found | `RelationalReadinessTests` (`PrismRag.Infrastructure.Tests`, Component); `DeadLetterTests` (`PrismRag.Plugins.Queue.Postgres.Tests`, Component), `DeadLetterSummaryTests` (`PrismRag.Platform.Tests`, Unit), `JobsPageTests` (web); `NatsQueueTests` (`PrismRag.Plugins.Messaging.Tests`, Integration: a host cut off the network, a handler slower than the visibility timeout); `TCK-SEARCH` on the document id as the platform writes it, for every store, and `QdrantFilterTranslatorTests`, `RecordFilterTests` (Unit) | NFR-AVAIL-002, 006, 008, 009 |
| Web client initial load | `WebInitialLoadTests` (`PrismRag.UI.E2E`, UI): the sign-in page over a 10 Mbit/s link that Chromium emulates, interactive within 5 s from a cold cache and 1.5 s from a warm one | NFR-PERF-021 |
| Rolling upgrade under load | `RollingUpgradeUnderLoadTests` (Chaos): each API replica replaced in turn under load, the same image; the version change is WP-9.12's `UpgradeTests` | NFR-AVAIL-004 |
| Soak | `SoakScenario` (Soak) | No upward memory or handle trend (≤ 10 % of the median after the warm-up); error rate ≤ 0.1 % |
| The harness itself | `LatencyHistogramTests`, `ReferenceCorpusTests`, `GateTests`, `TrendTests`, `LoadProfileTests`, `LoadDriverTests` (Unit), `SimulatedModelEndpointTests` (Component) | — |

**Verify:** `./build.ps1 test-load`, `bench`, `test-soak` and `test-chaos` with `-Configuration Release`; the smoke profile on a development machine, the weekly and release profiles from `.github/workflows/performance.yml` (weekly schedule; dispatched with the release profile before a release) on the Scale profile. `docs/operate/performance.md` describes the suites, profiles, variables and gates.

---

### WP-9.10 — Security hardening and threat-model review

**Requirements:** NFR-SEC-001…017; NFR-PRIV-001, 005, 006; FR-FILE-008 · **Size:** L

| Item | Content |
|---|---|
| Threat-model sessions per module | Starting from design 07 §5, every module and host reviewed for its entry points, assets, threats, mitigations and tests; findings fixed in code or recorded open in `STATUS.md` with a reason. The review is `docs/architecture/threat-model-review.md` |
| Hardening | `SecurityHeadersMiddleware` on every response class (content security policy, `X-Frame-Options`, `Referrer-Policy`, `Cross-Origin-*`, `Permissions-Policy`, HSTS outside development, `Cache-Control: no-store` on the API surfaces; options `PrismRag:Security:Headers`); the web client's own policy with `blob:` where the client needs it; cookie flags checked; an explicit cross-origin policy, empty by default and never with credentials (`PrismRag:Security:Cors`); upload abuse limits in `UploadInspector` (container entries, expanded bytes, compression ratio, nesting depth, entries that lie about their size; image pixels from the header for PNG, GIF, BMP, WebP, JPEG and TIFF; `PrismRag:Knowledge:Uploads`) and a pixel check before decoding in the image parser; rate-limit tuning (the inference class at 60 a minute per credential and workspace, `/openai` and `/mcp` limited, `WorkspaceConcurrencyMiddleware` for 20 inference requests and 8 uploads in flight per workspace, embed routes partitioned by the accepted credential, a partitioned limiter that evicts idle windows); the SSRF guard's IPv4-compatible and NAT64 forms; dependency updates where `scan` finds a vulnerability; the history secret scan `scan-history` (Gitleaks, MIT, pinned image, a bare mirror of the history, values redacted, reviewed fixtures in `build/gitleaks-ignore.txt`) |
| Upload scanning hook (FR-FILE-008) | `ContentScanning` runs every `IContentScanner` (catalogue port `ContentScanner`) after the content is stored under a temporary key and before it is kept: a flagged upload is moved to `ws/{workspace}/quarantine/`, recorded in `quarantined_uploads`, audited (`upload.quarantined`), refused with 422 `upload.quarantined` and listed at `GET /api/v1/uploads/quarantine`; a failed scanner refuses the upload (503 `upload.scan_unavailable`) or, with `FailureMode=Open`, keeps it and audits `upload.scan_skipped` (`PrismRag:Security:ContentScanning`); the retention removes records and content. Reference adapter `scanning.clamd` (`PrismRag.Plugins.Scanning.Clamd`): our own client of the clamd protocol (`zINSTREAM`, `zPING`) over TCP or a Unix socket |
| Plugin allow-list verification | `DynamicPluginLoader` checks the SHA-256 of every file a plugin loads from its folder (entry assembly, dependencies, native libraries); operator documentation in the hardening guide |
| Redaction hook | `PatternRedactor` (`PrismRag:Redaction`): the sets `email`, `phone`, `payment-card` (Luhn), `iban` (checksum), `ip-address`, `us-ssn`, `uk-nino`, `credentials`, and the deployment's own patterns; applied to model calls and, by default, to logs |
| The hosts' key ring (found later, D-R1-01; NFR-SCALE-001) | The hosts' own Data Protection (session cookie, anti-forgery, embed tokens, external sign-in, second factors) keeps its key ring in the Identity module's table `host_data_protection_keys` (migration `HostKeyRing`, relational schema 1.18), under the application name `PrismRag` for every host, through `DatabaseKeyRing` (`PrismRag.Infrastructure.Security`), which the secret store's plugin now uses too; each key encrypted under a key-encryption key from `PrismRag:Identity:DataProtection` (`KeyEncryption`, `Key`, `CertificatePath`, `CertificatePassword`, `KeyLifetime`) or, in a deployment, `PrismRag:Security:KeyEncryptionKeyFile`; production refuses to start without one |
| Cookie prefix (found by the review, F13; D-R1-07) | `HostCookies` (`PrismRag.Infrastructure.Api`), a singleton the Identity module registers from `RequestProtection.AllowsPlainHttp`: where plain HTTP is not allowed every cookie the hosts issue (session, anti-forgery, external sign-in state, the second factor's pending sign-in and passkey ceremony) takes the `__Host-` prefix, `Secure`, `Path=/` and no `Domain`; with `PrismRag:Security:AllowPlainHttp` (kept, decision D14) or in development the names stay unprefixed and the host keeps its warning. The .NET client tells the anti-forgery cookie by either name; the API description names `__Host-prismrag_session` |
| Memory-hard password hash (found by the review, F15; D-R1-08, decision D1) | `Argon2PasswordHasher` replaces `FrameworkPasswordHasher` (WP-1.7): Argon2id through `BouncyCastle.Cryptography` 2.7.0 (MIT, no dependencies; already shipped through MimeKit), OWASP's minimum cost (19 MiB, two passes, one lane), PHC strings; PBKDF2 hashes and Argon2id hashes of a lower cost verify and are replaced at the next sign-in |
| External penetration test | Scope, test tenant, rules, severity gate and fix-and-retest cycle in `docs/operate/penetration-test.md`; the test itself is run by an independent party before GA |
| Security documentation | Hardening guide (`docs/operate/security-hardening.md`), data-flow inventory (`docs/operate/data-flow-inventory.md`), responsible-disclosure policy (`SECURITY.md` at the repository root, where GitHub reads a security policy) |

**Tests** — `PrismRag.Security.Tests` (tier `Security`) unless named otherwise

| Suite | Cases |
|---|---|
| Isolation and authorization | `AuthorizationMatrixTests` and `ViewerEditorMatrixTests` over every route; `IsolationSuiteTests` with a session and with a key of every scope, and a key naming another workspace in the header; `SurfaceIsolationTests`: every MCP tool, the OpenAI-compatible API, the external retrieval API and every public path asked for another workspace's resources |
| SSRF, XSS, sandbox escape, prompt injection, upload abuse | `SsrfFixtureTests` (every range and form, literal tricks through the guarded client, a redirect, the URL import); `MarkdownView` XSS set (Vitest); `SandboxEscapeTests` escape set (`PrismRag.Plugins.Sandbox.Tests`); `PromptInjectionBaselineTests` payload set (`PrismRag.Conversations.Tests`); `UploadAbuseTests` (decompression bombs by ratio, size, entries, nesting and forged sizes; image bombs in six formats; disguised executables and containers; counts, sizes and names) |
| `SecurityHeadersTests` | Headers and content security policy on every response class: JSON, problem documents, an unhandled error, 413, a stream, a download, health, the API description, `/openai`, `/mcp`, a preflight, the entry page, the client's files and a public page; HSTS; cookie flags and the `__Host-` prefix; the cross-origin policy |
| `HostCookieTests` (Component, `PrismRag.Identity.Tests`), `ExternalLoginServiceTests` (Unit, additions), `ClientHandlerTests` (Unit, `PrismRag.Client.Tests`, additions) | Every cookie of a flow through sign-up, a second factor, a passkey ceremony and sign-out takes the `__Host-` prefix with `Secure`, `Path=/` and no `Domain` where plain HTTP is not allowed, and keeps its name over plain HTTP where it is; the external sign-in state in both modes; the .NET client keeps its anti-forgery token when only the anti-forgery cookie is set, under either name |
| `PasswordHasherTests` (Unit), `SignInHandlerTests` (Component, `PrismRag.Identity.Tests`) | A new hash is Argon2id of the current cost; the reference vector verifies; a PBKDF2 hash and an Argon2id hash of a lower cost verify and ask for a rehash, and a sign-in replaces them; a tampered or malformed hash fails without throwing |
| `HostKeyRingTests` (Integration, `PrismRag.Identity.Tests`), `HostKeyRingSettingsTests` (Unit) | Two hosts on one database read each other's session and anti-forgery cookies, a host started again reads the cookies it issued, and the ring's keys are stored encrypted; production refuses a ring without a key-encryption key, naming the settings |
| `StolenDatabaseTests` | With the Data Protection secret store and a key-encryption key: no API key, embed token, session key, password, provider key or key-encryption key in a dump of every table, in any form; the key ring encrypted; a stored hash is no key |
| `EgressInventoryTests` | The only destinations the in-process API host resolves or connects to during a journey through its public surfaces are the configured ones |
| `ContentScannerTests` | A flagged upload is quarantined, reported and never parsed; a clean upload proceeds; the file manager is scanned; scanner outage follows the configured fail-open or fail-closed policy |
| `RateLimitHardeningTests`, `RedactionTests` | The tuned limits; the pattern sets, the deployment's patterns, the time limit, the host's registration and the logs |
| `ClamdScannerTests` (Unit, `PrismRag.Plugins.Scanning.Clamd.Tests`), `DynamicPluginLoaderTests` (Unit) | The adapter against a fake daemon of the test kit (`FakeScanningDaemon`); the allow-list for dependencies and native libraries |

**Verify:** `test-security`; `scan`; `scan-history`; penetration test report

---

### WP-9.11 — Localisation and accessibility

**Requirements:** FR-ADM-013; NFR-UX-001…007 · **Size:** L

| Item | Content |
|---|---|
| Localisation framework completion | Web client: JSON resource files per feature and language under `src/i18n/locales/<language>/<feature>.json`, English for the shell bundled and every other file fetched on demand (`changeLanguage`, `loadNamespaces`, `src/i18n/i18n.ts`); the language from the profile's existing `locale` (`applyProfile`, no API change), before sign-in from the address's `locale`, the browser's last language, then its own (`initialLanguage`); dates, times, numbers and sizes through `Intl` in the profile's region and time zone (`src/i18n/format.ts`: `useFormat`, `currentFormat`); the language sent as `Accept-Language` (`language` option of `@prismrag/client`); built-in node types, agent templates and chunking templates named by the client. Server: the first middleware sets the request's user-interface culture from `Accept-Language` (`PlatformLanguages`, `UsePrismRagLanguage`); problem titles, and the detail of an unexpected error, from `problems.<language>.json` (`ProblemMapping.Texts`, `ProblemMapping.Localise`); the Identity emails from `emails.<language>.json` (`EmailTemplates`). Four additional languages: **German (`de`), French (`fr`), Spanish (`es`) and Arabic (`ar`)**, written by the project and awaiting review by native speakers; right-to-left layout through `FluentProvider dir` and the document's `dir` |
| Pseudo-localisation build | The language `en-XA`, made from English as it loads (`pseudoLocalise`: bracketed `⟦…⟧`, vowels doubled, placeholders kept), chosen with `localStorage['prismrag.language']`; the ESLint rules `localisation/no-hard-coded-text`, `no-concatenated-text` and `no-locale-default-format` (`build/eslint/localisation.js`) |
| Accessibility remediation | Keyboard paths, focus order, labels, contrast, live regions, reduced motion across the top 20 screens (listed in `docs/reference/accessibility.md` and `tests/PrismRag.UI.E2E/Screens.cs`): a skip link and a focusable content region on every signed-in page; the navigation folded behind a menu button below 640 px; field descriptions tied to their fields as hints; errors announced as alerts; the design system's motion tokens at zero and every transition stopped under `prefers-reduced-motion`; the canvas library's labels and edge names in the user's language |
| Empty states and error messages review | UX rules of product document 04 §3: `ErrorState` says what failed, what happened, the next step by the status of the failure, and the trace id, with actions inside the message; the empty states of the top 20 screens give their next action as a line of their own |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `LocalizationCompletenessTests` | Unit (Vitest) | every namespace and key exists in every language · every plural category of the language · no unused keys · placeholders match · no empty string |
| `LanguageTests`, `FormatTests`, `LanguageShellTests`, `ErrorStateTests` | Unit (Vitest) | language from a locale, direction, format locale, loading on demand, plural forms, pseudo-language, profile applied; `Intl` formats; the shell in German and Arabic, the language choice of the profile, the skip link and the menu; the error's next step and trace id |
| `EmailTemplateTests` | Unit | every template in every language with the same values; rendering; fallback to English |
| `ProblemDetailsTests` (additions) | Component | a problem titled in the request's language with its code unchanged; every title translated; `Accept-Language` resolution |
| `PseudoLocalizationTests` | UI | no untranslated or concatenated string on the top 20 screens |
| `AccessibilityAuditTests` | UI | automated audit passes on the top 20 screens in both themes · keyboard-only completion of journeys J1 (steps 4–7) and J3 (template, greeting, test run, publication) |
| `RtlLayoutTests` | UI | the top 20 screens right to left in Arabic, the navigation on the right, no overflow; visual snapshots of four screens whose content does not change, compared with the baselines of the platform and browser (`tests/PrismRag.UI.E2E/Snapshots/<platform>-<browser>`) |
| `ResponsiveTests` | UI | chat and public pages at 360 px; management at 1,024 px |
| `BrowserMatrixTests` | UI (nightly) | journeys J1 and J3 in each browser of `PRISMRAG_BROWSER_MATRIX` (the nightly run: `chromium`, `firefox`, `webkit`, `chrome`, `msedge`); a previous major version of an engine when `PRISMRAG_BROWSER_PREVIOUS_<ENGINE>` names its executable |

**Verify:** `test-ui`

---

### WP-9.12 — Upgrade, backup and restore, GA release

**Requirements:** FR-ADM-010, 011; NFR-AVAIL-004, 007; NFR-COMP-001…005 · **Size:** L

| Item | Content |
|---|---|
| Upgrade test harness | The Minimal profile at the previous release (`PRISMRAG_UPGRADE_FROM`, pulled from the registry; without it the release under test rolls onto itself) with two API containers behind a load balancer, with data, a suspended run and in-flight ingestion → the new release's migrator while the old API serves → the new API started, the old one stopped gracefully → verify (`UpgradeTests`) |
| Schema guard | `MigrationRunner` refuses a database of a newer major version (`SchemaVersionMismatchException`, exit code 1) and keeps a newer minor version instead of recording its own (`MigrationReport.KeptVersion`); the hosts' `SchemaVersionGuard` as built in WP-1.1 |
| Backup and restore runbook and scripts | `deploy/backup/compose.backup.yaml` (archive and backup volumes, the run-to-completion `backup` service) and `deploy/backup/prismrag-backup.sh` (`enable-archiving`, `base`, `switch-wal`, `now`, `prune`, `blobs`, `keys`, `list`, `restore-database`, `restore-blobs`): database point-in-time recovery from base backups and the archived write-ahead log, blob snapshots (versioning at an object store), key-ring and key-encryption-key copies; `prismrag admin search rebuild` after restore; the runbook `docs/operate/backup-and-restore.md` |
| Compatibility policy | `ApiDeprecation` and `.Deprecated(...)` (sunset at least 12 months after deprecation), the `Deprecation`, `Sunset` and `Link` headers on every response of a deprecated operation, `DeprecationTransformer` marking it in the description; canvas import fixtures per schema version (`tests/fixtures/canvas`); the checkpoint envelope range `CheckpointEnvelopeMigrator.OldestVersion`…`CurrentVersion` with a stored checkpoint per version (`tests/fixtures/checkpoints`); the policy in `docs/deploy/upgrade.md` |
| Release pipeline | `.github/workflows/release.yml` on a `v*` tag (by hand: a dry run that publishes nothing): `ci-pr` and `release-check` once the last nightly run passed; `test-release`; images for both architectures with SBOM and scan, pushed under one multi-architecture tag, signed keyless with Sigstore through the workflow's OIDC identity and attested (provenance, SBOM); NuGet packages by trusted publishing; `release-notes` from the changes; `docs-build` published to the documentation site. No key or token is stored: repository variables `NUGET_USER` and `RELEASE_ATTESTATIONS` by name |
| Operator documentation | Install, configure, upgrade, backup, scale, troubleshoot: the operator's guide in `docs/operate/README.md`, `docs/operate/backup-and-restore.md`, `docs/deploy/upgrade.md`, and `docs/reference/options.md`, generated from the code |
| Build targets | `test-release` (`Category=Release`), `release-notes`, `docs-build`; `release-check` gains the E0 and E3 criteria and reports every failure at the end |

**Tests**

| Test class | Tier | Cases |
|---|---|---|
| `UpgradeTests` | Release (E2E) | previous release → this one with populated data: no failed request through the load balancer while the hosts roll; the suspended run resumes and ends; the in-flight ingestion completes; retrieval answers as before |
| `RestoreDrillTests` | Release (E2E) | archiving on, base backup, a change only the archive holds, blob snapshot and key copy; data lost after the chosen moment; database restored to the moment and blobs to the snapshot; index rebuilt; retrieval and evaluation metrics identical to before; the change before the moment kept, the one after it gone |
| `SchemaGuardTests` | Integration | the worker and API host of this build, started from their build output, refuse a newer major schema with the guard's message; the worker runs against a newer minor version; the migrator refuses a newer major version and changes nothing, keeps a newer minor version, and refuses in a dry run too |
| `CanvasImportCompatibilityTests` | Unit | every supported schema version has an agent and a pipeline export; each imports into the recorded current document; a version no release reads is refused with the versions it does read |
| `CheckpointEnvelopeCompatibilityTests` | Unit | a stored checkpoint of each envelope version in the range reads and opens to its payload; the fixtures are the range; one outside it is refused as unsupported |
| `OptionsDocumentationTests` | Unit | every key of the options catalogue has an entry in `docs/reference/options.md` with its values, default and description; an option without a description fails the build; the page is the one the code gives |
| `ApiDeprecationTests` | Component | a deprecated operation answers with the `Deprecation`, `Sunset` and `Link` headers, also when it fails, and is marked in the description with its dates and successor; an operation that is not deprecated has none; a sunset under 12 months is refused; every deprecated operation of the committed description keeps the 12 months |
| `JourneyJ4Tests` | E2E | journey J4 (E3-1) through the product's surfaces, on the API test host on PostgreSQL with the chat model scripted: a key scoped to one assistant finds no other; the official OpenAI .NET client streams the assistant's answer from `/openai/v1` with its citations in the extension field `reference`; the .NET client uploads with a dataset key and polls ingestion to the end; a tool plugin made from the SDK template passes its derived `TCK-TOOL`, is deployed to the dynamic plugin folder on the allow-list and its tool appears in the catalogue; a webhook for `document.failed` receives a failed document's event, signed |
| `JourneyJ7Tests` | E2E | journey J7 (E3-1) on a deployment of three hosts on one database with the roles and queues of the Kubernetes base (API, ingestion workers, background workers), installed by the real migrator: the scale overlay's deployments and autoscaler; the system status's hosts, queues and dependencies; the queue-age alert's condition with the ingestion workers stopped and a stopped worker missing; ingestion concurrency raised at run time; a document quota's hard stop, usage and quotas; the migrator run again while the hosts serve, every host replaced, a suspended run resumed; a cold backup of the database and files restored, the index rebuilt, retrieval identical. A cluster deployment and the soak are E3-7 (attested); the upgrade between releases and the point-in-time restore are `UpgradeTests` and `RestoreDrillTests` |
| `JourneyJ8Tests` | E2E | journey J8 (E3-1): the role matrix of product 02 §1.1, read from the document, tried row by row as an owner, admin, editor and viewer through the API; sharing changes in the audit log, its viewer, export and verification; a generated sample of the isolation suite (every route naming a resource of eight kinds of a second team, with a member's session and a key of every scope) answers 404 or 403 and nothing of it; no content of an ingestion and a chat in spans, log records or metrics; the provider key, a tool credential, a webhook secret and an API key in no later answer, log record, span or audit record |
| `ReleaseCheck` | — | all E0 and E3 criteria verified by `release-check`: test classes, files, or the release manager's attestation (`PRISMRAG_RELEASE_ATTESTATIONS`) for E0-5, E3-2, E3-5 and E3-7 |

**Verify:** `./build.ps1 test-release`, `./build.ps1 release-check`; the release pipeline

**Done when:** all R3 exit criteria in the product roadmap hold on the release commit.
