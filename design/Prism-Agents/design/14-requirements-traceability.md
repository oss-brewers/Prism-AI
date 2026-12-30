# 14 — Requirements Traceability

Every requirement of the [system requirements](../product/requirements/system-requirements.md), draft 0.7, is traced here to the design section that satisfies it and to the tests that prove it. Draft 0.7 holds 218 requirements: 163 Must, 47 Should and 8 Could. Each has one row. *Draft 0.10 added DX-6, a Should (section 3.17).*

The release check reads this file ([13](13-test-strategy-and-quality-gates.md), section 13). It fails when a requirement has no row, when a Must names no verification, and when a named test is not found in the compiled test assemblies.

## 1. Reading the tables

| Column | Meaning |
|---|---|
| Design | A design document and a section: `04 §5.3` is section 5.3 of document 04. The first entry is where the requirement is designed. The others apply it or depend on it. At most four are listed |
| Proving tests | A name in code type is a test class, a benchmark or a conformance suite. It is normative: the implementation provides a test of that name. A `TCK-…` suite is specified in [03](03-extension-points-and-conformance.md), section 6, and proves the requirement for every adapter that a release ships |
| Pipeline, Gate | A check of the build or the release pipeline ([13](13-test-strategy-and-quality-gates.md), sections 11 and 12) |
| Review | The requirement says that it is verified by review |
| External | Tests that another product owns |

The design documents: [01](01-solution-structure-and-conventions.md) solution structure, [02](02-domain-and-data-design.md) data, [03](03-extension-points-and-conformance.md) extension points, [04](04-agent-runtime.md) agent runtime, [05](05-model-gateway.md) model gateway, [06](06-tools-and-guardrails.md) tools and guardrails, [07](07-context-memory-and-knowledge.md) context and knowledge, [08](08-run-hosting-and-human-in-the-loop.md) run hosting and approvals, [09](09-tenancy-security-and-audit.md) tenancy and security, [10](10-sandbox-and-files.md) sandbox and files, [11](11-observability-hosting-and-operations.md) operations, [12](12-architecture-decision-records.md) decision records, [13](13-test-strategy-and-quality-gates.md) tests.

## 2. Platform

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| PLT-1 | Must | 04 §3.1; 08 §7 | `FrameworkAgentCompatibilityTests` |
| PLT-2 | Must | 01 §3; 03 §1; 07 §3 | `FrameworkAbstractionRuleTests` |
| PLT-3 | Must | 01 §3; 01 §10 | `FrameworkInternalsRuleTests` |
| PLT-4 | Must | 01 §3; 01 §10; 03 §7; 04 §2.3 | `PreviewDependencyRuleTests` |
| PLT-5 | Must | 01 §10; 11 §12; 13 §12 | Pipeline: the framework version matrix, lowest and highest |
| PLT-6 | Must | 01 §6; 11 §4; 11 §8 | `HostIntegrationTests`, `OptionsValidationTests` |
| PLT-7 | Must | 01 §3; 01 §5; 03 §4; 11 §14 | `AsyncSignatureRuleTests` |
| PLT-8 | Should | 04 §12; 01 §10 | `FrameworkProbeTests` |
| PLT-9 | Should | 04 §3.2 | `GovernedAgentTests` |
| PLT-10 | Must | 11 §1; 11 §3 | `SuiteContractNamesTests` |
| PLT-11 | Must | 01 §11; 05 §1 | Review: the extraction record of 01 §11 |
| PLT-12 | Must | 01 §11; 03 §6; 05 §11; 13 §1 | `ExtractionParityTests`: `TCK-MODEL`, `TCK-SANDBOX` and `TCK-TOOL` as they stood in Prism-RAG |
| PLT-13 | Should | 01 §11; 04 §2.2; 04 §7.1 | External: Prism-RAG's own test suites, run on Prism-Agents |

## 3. Functional requirements

### 3.1 Agent definition and execution

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| AGT-1 | Must | 04 §2 | `AgentDefinitionTests` |
| AGT-2 | Must | 04 §5.1 | `AgentLoopTests`, `StepExecutionTests`, `StepBarrierTests` |
| AGT-3 | Must | 04 §6; 05 §2 | `RunEndReasonTests` |
| AGT-4 | Must | 04 §6; 04 §2.4; 04 §4 | `RunLimitsTests` |
| AGT-5 | Must | 04 §7.1 | `RunEventSequenceTests` |
| AGT-6 | Must | 04 §9.4; 08 §2 | `CancellationTests` |
| AGT-7 | Must | 04 §9.1 | `StructuredOutputTests` |
| AGT-8 | Should | 04 §9.3; 04 §5.2 | `ParallelToolCallTests` |
| AGT-9 | Must | 04 §8 | `HookTests` |
| AGT-10 | Must | 04 §7.3; 05 §6 | `RunResultTests` |
| AGT-11 | Should | 04 §9.2; 04 §4 | `MultimodalInputTests` |
| AGT-12 | Must | 08 §3.5; 04 §4; 08 §2 | `RunStatusTests`, `TCK-RUNHOST` |
| AGT-13 | Must | 04 §11 | `RunReaderTests`, `TCK-STORE` |
| AGT-14 | Should | 04 §4; 02 §4.4; 02 §6 | `IdempotentStartTests`, `TCK-RUNHOST` |
| AGT-15 | Should | 04 §6; 06 §12 | `LoopDetectionTests` |
| AGT-16 | Must | 04 §2.1; 02 §1; 02 §4.2 | `AgentVersionHashTests`, `AgentVersionGoneTests` |
| AGT-17 | Could | 04 §9.5 | `DryRunTests` |

### 3.2 Model providers

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| MDL-1 | Must | 05 intro | `FrameworkAbstractionRuleTests` |
| MDL-2 | Must | 05 §2; 05 §9 | `TCK-MODEL` for Anthropic, OpenAI and Ollama |
| MDL-3 | Must | 05 §9; 05 §3; 05 §5.2 | `ThirdPartyProviderSampleTests`, `PackageDependencyRuleTests` |
| MDL-4 | Should | 05 §3; 03 §1; 04 §2.4 | `ModelCapabilityTests`, `AgentBuildValidationTests` |
| MDL-5 | Must | 05 §5.2; 05 §2 | `ModelRetryTests` |
| MDL-6 | Should | 05 §5.3; 05 §2 | `ModelFallbackTests` |
| MDL-7 | Must | 05 §4; 04 §4 | `ModelParameterTests` |
| MDL-8 | Must | 05 §6; 05 §2; 02 §1; 04 §2.4 | `UsageAndCostTests` |
| MDL-9 | Could | 05 §8 | `PromptCacheTests` |
| MDL-10 | Must | 05 §11 | `TCK-MODEL` |

### 3.3 Tools

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| TOOL-1 | Must | 06 §1 | `ToolRegistrationTests` |
| TOOL-2 | Must | 06 §4.1; 06 §3 | `ToolArgumentValidationTests` |
| TOOL-3 | Must | 06 §4.3 | `ToolErrorTests` |
| TOOL-4 | Must | 06 §4.2 | `ToolTimeoutAndRetryTests` |
| TOOL-5 | Must | 06 §7 | `McpClientTests`, `TCK-TOOL` |
| TOOL-6 | Must | 06 §1; 04 §2.4 | `ToolRiskTests` |
| TOOL-7 | Must | 04 §5.7; 06 §1 | `ToolRunContextTests` |
| TOOL-8 | Should | 06 §5 | `ToolResultLimitTests` |
| TOOL-9 | Should | 06 §6 | `ToolSelectorTests` |
| TOOL-10 | Could | 06 §10 | `BuiltInToolsTests` |

### 3.4 Memory and context

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| MEM-1 | Must | 07 §2; 02 §3 | `StoredChatHistoryProviderTests`, `TCK-STORE` |
| MEM-2 | Must | 07 §3; 04 §5.2 | `ContextStrategyTests` |
| MEM-3 | Must | 07 §3; 07 §8; 04 §5.2; 06 §5 | `ContextIntegrityTests` |
| MEM-4 | Should | 07 §5 | `LongTermMemoryTests` |
| MEM-5 | Should | 07 §4 | `ContextProviderTests`, `PackageDependencyRuleTests` |
| MEM-6 | Must | 07 §7; 07 §5; 07 §6.7; 02 §3 | `DeletionCompletenessTests`, `TCK-RUNHOST` |
| MEM-7 | Must | 07 §7 | `TCK-TENANCY` |

### 3.5 Prism-RAG context layer

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| CTX-1 | Must | 07 §4; 02 §1 | `ContextProviderTests` |
| CTX-2 | Must | 07 §6.1; 07 §6.4; 07 §6.5 | `PrismRagContextProviderTests`, `PrismRagRetrievalToolsTests` |
| CTX-3 | Must | 07 §6.4 | `PrismRagRetrievalOptionsTests` |
| CTX-4 | Must | 07 §6.2 | `PrismRagTenantConfigurationTests` |
| CTX-5 | Must | 07 §6.3 | `PrismRagIdentityTests` |
| CTX-6 | Must | 07 §6.5 | `PrismRagDatasetScopeTests` |
| CTX-7 | Must | 07 §6.6; 02 §1; 04 §7.1; 04 §7.3 | `SourceRegistryTests` |
| CTX-8 | Should | 07 §6.6; 04 §7.3 | `CitationTests` |
| CTX-9 | Should | 07 §6.7; 02 §10 | `PrismRagMemoryTests` |
| CTX-10 | Must | 07 §6.8 | `PrismRagUnavailableTests` |
| CTX-11 | Must | 07 §6.9 | `PrismRagTelemetryTests` |
| CTX-12 | Must | 07 §6.1 | `PrismRagContractTests`, `PackageDependencyRuleTests`; Live: `PrismRagLiveTests` |
| CTX-13 | Could | 07 §6.10 | `PrismRagInProcessTests` |

### 3.6 Multi-agent orchestration

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| ORC-1 | Must | 04 §10.3 | `HandoffTests` |
| ORC-2 | Must | 04 §10.2 | `DelegationTests` |
| ORC-3 | Should | 04 §10.4 | `AgentWorkflowTests` |
| ORC-4 | Must | 04 §6; 04 §10.1; 02 §1; 05 §2 | `TreeBudgetTests` |
| ORC-5 | Must | 04 §10.1 | `TreeDepthTests` |
| ORC-6 | Must | 04 §10.1; 04 §7.1 | `EventAttributionTests` |
| ORC-7 | Could | 04 §10.5 | `AgentToAgentTests`, in the preview package |

### 3.7 Run hosting and durability

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| STA-1 | Must | 04 §5.1; 08 §3.3; 04 §5.6 | `TCK-RUNHOST`, `PrismWorkflowProbeTests` (P1) |
| STA-2 | Must | 08 §3.8; 08 §1; 13 §10 | `CrashAtEveryWriteTests` |
| STA-3 | Must | 08 §4.2; 08 §3.8; 04 §5.1; 13 §10 | `LongParkTests`, `TCK-RUNHOST` |
| STA-4 | Must | 04 §5.4; 01 §9; 02 §4.5; 02 §6 | `StepReplayTests`, `CrashAtEveryWriteTests` |
| STA-5 | Should | 08 §3.4; 01 §9; 02 §2; 11 §12 | `FormatVersionTests`, `RollingUpgradeTests` |
| STA-6 | Must | 08 §3.8; 13 §10 | `LeaseExpiryTests` |
| STA-7 | Must | 08 §3.8; 04 §5.1; 13 §10 | `ShutdownTests`, `PrismWorkflowProbeTests` (P12) |
| STA-8 | Must | 08 §3.6 | `LifecycleHandlerTests`, `TCK-RUNHOST` |
| STA-9 | Should | 08 §3.4; 02 §5; 13 §10 | `CorruptCheckpointTests` |
| STA-10 | Must | 08 §1 | `TCK-RUNHOST`, `PackageDependencyRuleTests` |
| STA-11 | Must | 08 §2; 08 §3 | `TCK-RUNHOST` on both hosts |
| STA-12 | Must | 08 §3.5; 08 §3.2; 02 §4.4 | `RunStatusMappingTests`, `TCK-RUNHOST` |
| STA-13 | Must | 04 §5.3; 02 §3; 02 §4.5; 02 §6 | `StepReplayTests`, `CrashAtEveryWriteTests` |
| STA-14 | Must | 04 §5.3; 02 §3; 02 §4.5; 02 §6 | `StepReplayTests`, `CrashAtEveryWriteTests` |
| STA-15 | Must | 08 §3.7; 08 §1; 03 §4; 05 §5.2 | `RetryLevelTests` |
| STA-16 | Must | 08 §3.9; 04 §2.2, §10.3; 11 §10; 13 §10 | `AgentVersionGoneTests`, `AgentVersionHashTests`, `HandoffVersionPinTests` (a handoff target keeps its pinned version across a resume), `StepJournalConformanceTests` (the active agent and its version) |
| STA-17 | Must | 08 §3.1 | `EmbeddedHostTests` |

### 3.8 Storage

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| STO-1 | Must | 02 §1; 02 §6 | `FrameworkAbstractionRuleTests`, `TCK-STORE` |
| STO-2 | Must | 02 §11; 07 §2 | `TCK-STORE` in memory and on PostgreSQL |
| STO-3 | Must | 11 §11; 02 §5 | `PostgreSqlOnlyDeploymentTests` |
| STO-4 | Must | 02 §8; 02 §5 | `TCK-STORE` on every supported PostgreSQL version; `MigrationTests` |
| STO-5 | Must | 02 §6; 02 §3; 02 §4.3 | `StepCommitTests`, `TCK-STORE` |
| STO-6 | Must | 02 §8; 02 §5; 02 §7; 09 §4 | `MigrationTests`, `SchemaGuardTests`, `DatabaseRoleTests` |
| STO-7 | Should | 02 §8; 08 §3.9; 11 §12; 13 §10 | `RollingUpgradeTests` |
| STO-8 | Must | 02 §5 | External: the store contract classes of `PrismAI.Workflow.Testing`; `TCK-TENANCY`; `RestoreTests` |

### 3.9 Human in the loop

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| HIL-1 | Must | 08 §4.1 | `ApprovalPolicyTests` |
| HIL-2 | Must | 08 §4.2; 02 §6 | `ApprovalDecisionTests`, `PrismWorkflowProbeTests` (P6, P10) |
| HIL-3 | Must | 08 §4.2; 13 §10 | `LongParkTests`, `DecisionRacesParkTests` |
| HIL-4 | Should | 08 §4.6; 06 §10 | `AskUserTests` |
| HIL-5 | Should | 08 §4.4; 08 §2; 08 §4.1; 09 §10 | `ApprovalExpiryTests`, `PrismWorkflowProbeTests` (P11) |
| HIL-6 | Must | 08 §4.1; 04 §7.1 | `ApprovalRequestSpecTests`, `ApprovalViewHoldsNoContentTests` |
| HIL-7 | Must | 08 §4.3; 04 §3.1 | `ApproverAuthorizationTests` |
| HIL-8 | Should | 08 §4.4 | `QuorumAndEscalationTests` |
| HIL-9 | Must | 08 §4.2; 08 §4; 04 §3.1 | `ApprovalQueueTests`, `PrismWorkflowProbeTests` (P2) |
| HIL-10 | Must | 08 §4.1; 08 §4.5; 09 §2 | `TenantApprovalPolicyTests`, `PrismWorkflowProbeTests` (P9) |
| HIL-11 | Must | 08 §4.7; 08 §2; 04 §3.1 | `InProcessApprovalTests` |

### 3.10 Multi-tenancy

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| TEN-1 | Must | 09 §1; 02 §1 | `SchemaTenantColumnTests`, `TCK-STORE` |
| TEN-2 | Must | 09 §1; 09 §4; 02 §4.1; 04 §4 | `TenantResolutionTests` |
| TEN-3 | Must | 09 §4; 02 §3; 04 §11; 08 §1 | `TenantArgumentRuleTests`, `TCK-TENANCY` |
| TEN-4 | Must | 02 §7; 09 §4; 02 §5 | `RowLevelSecurityTests`, `TCK-TENANCY` |
| TEN-5 | Must | 09 §2; 04 §4; 05 §3; 06 §3 | `TenantSettingsTests`, `SettingsNarrowingTests` |
| TEN-6 | Must | 09 §3; 02 §3; 02 §6; 04 §4 | `TenantQuotaTests` |
| TEN-7 | Must | 09 §4; 05 §7; 06 §7; 07 §6.2 | `TenantResourceIsolationTests` |
| TEN-8 | Must | 09 §5; 02 §5; 02 §10; 04 §4 | `TenantLifecycleTests`, `DeletionCompletenessTests` |
| TEN-9 | Should | 09 §5; 02 §10 | `TenantExportTests` |
| TEN-10 | Must | 11 §3; 09 §5 | `TelemetryTenantTests` |
| TEN-11 | Must | 09 §4; 02 §5; 13 §8 | `TCK-TENANCY` |
| TEN-12 | Should | 02 §7; 09 §5 | `TenantDatabaseResolverTests` |
| TEN-13 | Should | 09 §2 | `TenantSettingsReloadTests` |
| TEN-14 | Must | 09 §4; 09 §5; 01 §3; 02 §3 | `ManagementScopeTests`, `AuthorizationMatrixTests` |

### 3.11 Safety and security

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| SEC-1 | Must | 06 §9; 06 intro | `GuardrailTests` |
| SEC-2 | Must | 06 §3; 06 intro; 06 §1; 07 §4 | `ToolAllowListTests` |
| SEC-3 | Must | 07 §1; 06 intro; 06 §5; 07 §4 | `UntrustedContentTests`, `PromptInjectionFixtureTests` |
| SEC-4 | Must | 09 §7; 05 §7; 06 §7 | `SecretCaptureTests` |
| SEC-5 | Must | 10 intro | `BannedApiRuleTests`, `CodeToolTests` |
| SEC-6 | Must | 09 §6 | `RunPrincipalTests`, `ToolRunContextTests` |
| SEC-7 | Must | 09 §8.1; 09 §6; 02 §1; 02 §3 | `AuditCoverageTests` |
| SEC-8 | Should | 09 §9; 02 §9; 05 §2; 07 §4 | `RedactionTests` |
| SEC-9 | Must | 09 §10; 04 §8; 06 intro; 06 §3 | `FailClosedTests` |
| SEC-10 | Must | 09 §6; 04 §11 | `AuthorizationMatrixTests` |
| SEC-11 | Must | 06 §8; 01 §3; 05 §7; 06 intro | `TCK-GUARD` |
| SEC-12 | Should | 09 §7; 05 §7; 06 §7 | `SecretRotationTests` |
| SEC-13 | Must | 09 §8.2; 02 §4.7 | `AuditContentReferenceTests`, `DeletionCompletenessTests` |
| SEC-14 | Should | 09 §8.2; 02 §1; 02 §4.7; 11 §10 | `AuditChainTests`, `AuditTamperTests` |
| SEC-15 | Must | 09 §8.3; 11 §10 | `AuditExportTests`, `IndependentVerifierTests` |

### 3.12 Code execution sandbox

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| SBX-1 | Must | 10 §1; 10 intro; 01 §3 | `BannedApiRuleTests`, `TCK-SANDBOX` |
| SBX-2 | Must | 10 §2; 10 §8.2; 04 §2.4 | `SandboxPolicyTests` |
| SBX-3 | Must | 10 §2; 10 §1; 11 §10 | `IsolationLevelProbeTests` |
| SBX-4 | Must | 10 §3 | `SandboxSessionTests`, `TCK-SANDBOX` |
| SBX-5 | Must | 10 §5 | `SandboxNetworkTests`, `SandboxEscapeTests` |
| SBX-6 | Must | 10 §4; 10 §8.2; 10 §8.3 | `SandboxLimitsTests`, `TCK-SANDBOX` |
| SBX-7 | Must | 10 §6 | `SandboxFileTransferTests`, `SandboxEscapeTests` |
| SBX-8 | Must | 10 §7 | `ContainerHardeningTests` |
| SBX-9 | Must | 10 §12; 06 §11 | `ToolCallOriginTests`, `TCK-SANDBOX` |
| SBX-10 | Must | 10 §13 | `SandboxAuditTests` |
| SBX-11 | Must | 10 §1; 03 §1; 04 §2.4 | `AgentBuildValidationTests`, `CodeToolTests` |
| SBX-12 | Must | 10 §11; 10 §7 | `CodeToolTests`; `TCK-SANDBOX` with each runtime |
| SBX-13 | Must | 10 §8 | `TCK-EXECUTOR`, `RemoteProtocolCompatibilityTests` |
| SBX-14 | Could | 10 §14 | `TCK-SANDBOX`, for each provider that is added |
| SBX-15 | Should | 10 §14; 05 §10 | `ProviderRunToolPolicyTests` |
| SBX-16 | Must | 10 §10 | `SandboxImageTests`; Gate: the image scan and signature |
| SBX-17 | Must | 10 §9 | `ExecutorServiceTests`, `TCK-EXECUTOR` |

### 3.13 Files and artifacts

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| ART-1 | Must | 10 §15; 02 §1; 02 §4.8 | `FileIntegrityTests`, `TCK-STORE` |
| ART-2 | Must | 10 §15; 02 §4.8 | `TCK-STORE` for the file store on PostgreSQL |
| ART-3 | Must | 10 §15; 10 §8.3; 02 §4.8 | `FileStreamingTests`, `FileLimitTests` |
| ART-4 | Must | 10 §15; 04 §11 | `FileAccessTests`, `DeletionCompletenessTests` |

### 3.14 Observability

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| OBS-1 | Must | 11 §2; 05 §2 | `TraceShapeTests` |
| OBS-2 | Must | 11 §3; 05 §2 | `MetricNamesTests` |
| OBS-3 | Must | 11 §4 | `LogScopeTests` |
| OBS-4 | Must | 11 §5; 07 §4; 07 §6.9 | `ContentCaptureTests` |
| OBS-5 | Must | 11 §5 | `NoDefaultExporterTests` |
| OBS-6 | Should | 11 §6; 11 §10; 02 §4.2; 02 §4.5 | `StepReconstructionTests` |
| OBS-7 | Should | 11 §7 | `HealthCheckTests` |

### 3.15 Testing and evaluation

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| EVL-1 | Must | 13 §4 | `ScriptedChatClientTests` |
| EVL-2 | Should | 13 §4 | `CassetteTests`, `ReplayToolSetTests` |
| EVL-3 | Should | 13 §7; 11 §10 | `EvaluationHarnessTests` |
| EVL-4 | Could | 13 §7; 11 §10 | `EvaluationBaselineTests` |
| EVL-5 | Should | 13 §4; 01 §5 | `TestDoublesTests` |

### 3.16 Extensibility and configuration

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| EXT-1 | Must | 03 §1; 03 intro; 01 §3 | `ExtensionPointReplacementTests` |
| EXT-2 | Must | 01 §3; 03 intro; 03 §1; 05 §5.2 | `PackageDependencyRuleTests` |
| EXT-3 | Must | 01 §7; 04 §2.4; 11 §8; 11 §10 | `OptionsValidationTests`, `AgentBuildValidationTests` |
| EXT-4 | Should | 04 §2.3 | `DeclarativeAgentTests` |
| EXT-5 | Must | 03 §7; 03 intro; 11 §12 | Gate: the public-API baseline |
| EXT-6 | Must | 01 §8; 05 §2; 05 §5.1 | `ErrorCatalogueTests`, `ErrorMappingTests` |
| EXT-7 | Must | 03 §6; 03 intro; 03 §1; 05 §11 | `ConformanceKitSelfTests` |

### 3.17 Hosting and developer experience

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| DX-1 | Must | 01 §6; 02 §11; 08 §2 | `EmbeddedRuntimeTests`, `QuickStartSampleTests` |
| DX-2 | Must | 11 §15 | Review; Gate: the documentation build |
| DX-3 | Should | 01 §6; 11 §15; 13 §2 | `QuickStartSampleTests` |
| DX-4 | Should | 11 §9 | `ServerEndpointsTests`, `ServerTenantFilterTests` |
| DX-5 | Could | 11 §10 | `CliTests` |
| DX-6 | Should | 11 §9.1; 11 §9; 08 §4.2 | `OperatorConsoleTests`, `OperatorConsoleRoutesTests`; Pipeline: the operator console's component tests and its client checked against the published OpenAPI document (`build.ps1 webui`) |

### 3.18 What Prism AI Workflow must provide

The status of each condition after Prism AI Workflow's code was read is in [08](08-run-hosting-and-human-in-the-loop.md), section 5. FLW-4, FLW-5 and FLW-8 need no change to Prism AI Workflow. FLW-1, FLW-2, FLW-3, FLW-6 and FLW-7 do.

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| FLW-1 | Must | 08 §5; 08 §3.4; 01 §2; 01 §11 | External: the store contract classes of `PrismAI.Workflow.Testing`, on PostgreSQL |
| FLW-2 | Must | 08 §5 | `FrameworkProbeTests` at the shared version; Pipeline: the framework version matrix |
| FLW-3 | Must | 08 §5; 08 §3.8; 01 §2; 11 §11 | `PostgreSqlOnlyDeploymentTests`, `TwoInstanceTests` |
| FLW-4 | Must | 08 §5; 08 §4.2 | `PrismWorkflowProbeTests` (P2, P3, P7, P8) |
| FLW-5 | Must | 08 §5; 08 §4.2 | `PrismWorkflowProbeTests` (P6) |
| FLW-6 | Must | 08 §5; 02 §5 | `DeletionCompletenessTests`, `TCK-RUNHOST` |
| FLW-7 | Must | 08 §5; 08 §3.10; 02 §5 | `TCK-TENANCY` on the schema `prism_workflow` |
| FLW-8 | Should | 08 §5; 09 §3 | `TenantQuotaTests` |

## 4. Non-functional requirements

### 4.1 Performance

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| NFR-PERF-1 | Must | 13 §9; 11 §3; 11 §14 | `StepOverheadBenchmark` |
| NFR-PERF-2 | Must | 13 §9; 04 §7.2; 06 §9; 11 §14 | `StreamingLatencyBenchmark`, `StreamingOrderTests` |
| NFR-PERF-3 | Should | 13 §9; 08 §2; 11 §14 | `ConcurrentRunsTests` |
| NFR-PERF-4 | Should | 13 §9; 02 §5; 02 §12; 11 §3 | `ReferenceDeploymentStepBenchmark` |

### 4.2 Reliability

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| NFR-REL-1 | Must | 13 §10; 11 §14 | `CrashAtEveryWriteTests` |
| NFR-REL-2 | Must | 11 §14; 05 §6; 09 §10; 13 §10 | `OptionalComponentFailureTests` |
| NFR-REL-3 | Must | 11 §14; 05 §5.2; 06 §8 | `TimeoutCoverageTests` |
| NFR-REL-4 | Should | 11 §13; 02 §5; 02 §10; 13 §10 | `RestoreTests` |

### 4.3 Scalability

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| NFR-SCL-1 | Must | 11 §14 | `TwoInstanceTests`, `TCK-RUNHOST` |
| NFR-SCL-2 | Must | 02 §6; 11 §14; 02 §5; 08 §3.8 | `TwoInstanceTests`, `StepCommitTests` |
| NFR-SCL-3 | Should | 13 §9; 11 §14; 02 §12; 05 §2 | `TenantFairnessLoadTests` |

### 4.4 Security and privacy

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| NFR-SEC-1 | Must | 09 §11; 05 §7; 06 §8 | `TransportSecurityTests` |
| NFR-SEC-2 | Should | 02 §10; 10 §15; 11 §10 | `RetentionTests` |
| NFR-SEC-3 | Should | 09 §11; 01 §12 | Gate: signatures, the bill of materials and the vulnerability scan |
| NFR-SEC-4 | Should | 02 §9; 09 §9; 11 §10 | `ContentEncryptionTests`, `KeyRotationTests` |
| NFR-SEC-5 | Should | 09 §11 | Review: the published security policy |

### 4.5 Maintainability and portability

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| NFR-MNT-1 | Must | 13 §11; 13 intro | Gate: line coverage of the core packages |
| NFR-MNT-2 | Must | 01 §5; 11 §15 | Gate: the documentation build |
| NFR-MNT-3 | Must | 01 §10 | `BuildSmokeTests` (the target framework is the suite's, net11.0) |
| NFR-PRT-1 | Must | 01 §10; 10 §7; 11 §11 | Pipeline: the platform matrix; `SandboxPlatformDescriptorTests` |

### 4.6 Licensing and distribution

| Requirement | Priority | Design | Proving tests |
|---|---|---|---|
| NFR-LIC-1 | Must | 01 §12 | Review; Gate: the licence expression of every package |
| NFR-LIC-2 | Must | 01 §12 | Gate: the licence allow-list |
| NFR-LIC-3 | Should | 01 §12 | Gate: the generated third-party notices |

## 5. Decisions, SOC 2 alignment and release criteria

**Decisions.** Section 2 of the requirements records thirteen decisions.

| Decision | Applied in | Decision record |
|---|---|---|
| D1, built on Agent Framework | 04 §3 and §5; 01 §3 | ADR-001 |
| D2, three model providers | 05 §9 | — |
| D3, state through the framework's extension points, the run host's stores and Prism-Agents' stores; PostgreSQL by default | 02; 07 §2; 08 §3.4 | ADR-008, ADR-013, ADR-018 |
| D4, Apache License 2.0 | 01 §12 | ADR-020 |
| D5, multi-tenant by design | 09 §1 to §5; 02 §7 | ADR-009 |
| D6, code execution in 1.0, behind a provider interface | 10 | ADR-011 |
| D7, SOC 2 is the target | 09 §13 | — |
| D8, Prism-RAG as the context layer | 07 §6 | ADR-019 |
| D9, the lowest framework version is 1.29 | 01 §10; 04 §12 | ADR-021 |
| D10, the name | 01 §1 | ADR-003 |
| D11, durable runs on Prism AI Workflow, behind a port | 08 | ADR-005, ADR-006 |
| D12, version 1.0 by extraction | 01 §11 | ADR-002 |
| D13, the names of the suite contract | 11 §1; 01 §1 | ADR-003 |

**SOC 2 alignment.** Section 9 of the requirements maps nine groups of criteria to requirements. [09](09-tenancy-security-and-audit.md), section 13 restates that mapping with the design section and the release evidence for each control. Every requirement that the mapping names has a row above.

**Release criteria.** Section 11 of the requirements lists nine. [13](13-test-strategy-and-quality-gates.md), section 13 says how each is checked.

## 6. Open questions of the requirements

Section 13 of the requirements leaves six questions open. The design takes a position on each, so that it can be reviewed as a whole. None is settled until the owner settles it.

| # | Question | Position of this design | Where | What settles it |
|---|---|---|---|---|
| 1 | Who owns the remote sandbox protocol, and does Prism-RAG adopt the extension? | Prism-Agents owns it, with the sandbox. Version 1.1 adds the missing fields; Prism-RAG's executor stays valid at 1.0 and adopts 1.1 when it takes its sandbox from Prism-Agents. *Revised 2026-12-30:* Prism-RAG has no sandbox or executor any more (its work package C3.6), so only the ownership is left to confirm | 10 §8; ADR-012 | The owner's confirmation |
| 2 | Which parts of Prism-RAG's context layer are in scope? | Retrieval and memory. Attachments and prompt variables stay in Prism-RAG | 07 §6.11 | The owner's confirmation |
| 3 | Is one set of tables with row-level security the default? | Yes, with a database per tenant as an option through a connection resolver | 02 §7; 09 §4; ADR-009 | The owner's confirmation |
| 4 | Which SOC 2 categories beyond Security? | Availability and Confidentiality are supported. Privacy is not a target | 09 §13 | The owner's confirmation |
| 5 | Who owns the PostgreSQL stores and messaging for Prism AI Workflow? | The Prism AI Workflow repository, as two packages. Seven of the twelve stores exist in Prism-RAG's host plugin and are the base. The design lists eleven things Prism-Agents needs of the store package | 02 §5; 08 §5 | The owner's decision. The simplification plan keeps the same question open |
| 6 | How do tool-call approvals reach Prism AI Workflow's gates? | By neither way the question names. A gated node per call does not work, and no change to Prism AI Workflow is known to be needed: the step raises the approval itself and parks on a request port | 08 §4.2; ADR-006 | The probe, questions P1 to P16 of 08 §6 |

## 7. Suite requirements

The [suite architecture](../../architecture/prism-suite-architecture.md) binds the three products with requirements of its own. The table shows what Prism-Agents contributes to each. A suite requirement is verified at suite level, and nothing here replaces that.

| Suite requirement | What Prism-Agents contributes | Design |
|---|---|---|
| SUITE-OPS-1, one container | It runs in process, as libraries, with the Prism AI Workflow runtime embedded and no route of its own | 08 §3.1; 11 §11 |
| SUITE-OPS-3, no optional component for correctness | PostgreSQL alone, the files included | 11 §11; 10 §15 |
| SUITE-OPS-4, one migration tool | Its migrations are a set that the tool applies for both schemas, and that a suite migrator can host | 02 §8 |
| SUITE-OPS-5, one backup | All durable state is in PostgreSQL | 11 §13 |
| SUITE-OPS-6, settings under one root, validated | Keys under `Prism:Agents:`, validated at start-up, with a generated reference | 01 §7; 11 §8 |
| SUITE-OPS-7, one operation removes a tenant | Tenant deletion as a restartable operation, which calls the run host's erasure | 09 §5; 02 §10 |
| SUITE-OPS-8, each product works alone | A working runtime with no service but a model provider. The Prism-RAG connection is a separate package | 01 §6; 07 §6.1 |
| SUITE-OBS-1, one trace across a wait | The trace context of a start is stored with the run and continued on resume | 11 §2 |
| SUITE-OBS-2, tenant and run on every signal | The three suite attributes on spans, logs, events and audit records | 11 §1 to §4 |
| SUITE-OBS-3, a timeline without a telemetry backend | Run events are the run host's stored event history | 08 §3.6 |
| SUITE-OBS-5, lineage | Sources by step, the audit record of each action, usage and cost by run | 07 §6.6; 09 §8; 05 §6 |
| SUITE-OBS-6, one audit trail | The audit store, into which the other two products write | 09 §8 |
| SUITE-OBS-7, no content in telemetry by default | Capture needs the deployment and the tenant both to turn it on | 11 §5 |
| SUITE-REL-1, SUITE-REL-2, at least once | The step journal, and the same words for the guarantee | 04 §5.4; 08 §3.8 |
| SUITE-REL-4, shutdown | The turn yields at a step boundary | 08 §3.8 |
| SUITE-REL-5, a lost dependency degrades only its features | Without a sandbox provider, code tools are unavailable. Without Prism-RAG, the agent's setting decides | 10 §1; 07 §6.8 |
| SUITE-SEC-1, isolation in the database | Four policies on every tenant-owned table, and one suite for both schemas | 02 §7; 09 §4 |
| SUITE-SEC-2, the tenant is bound to the principal | The claim resolver. A header resolver is refused outside development | 09 §1 |
| SUITE-SEC-3, the same outbound guard | The shared test vectors | 06 §8 |
| SUITE-SEC-4, content is data | Delimited context, and nothing a model reads enters the instructions | 07 §1; 06 §5 |
| SUITE-SEC-5, secrets | One secret provider. A test searches every output for fixture secrets | 09 §7 |
| SUITE-SEC-6, one SOC 2 mapping | Prism-Agents' part of it | 09 §13 |
| SUITE-SEC-7, licences, signatures, bill of materials | The allow-list and the release pipeline | 01 §12; 09 §11 |
| SUITE-PERF-1, SUITE-PERF-2 | A step budget on the reference deployment. An interactive start is claimed at once by the instance that accepted it | 13 §9; 08 §3.2 |
| SUITE-PERF-3, no buffering | Every stage forwards an update before it does anything else with it | 04 §7.2 |
| SUITE-CMP-1, one .NET and one framework version | The supported range, and the probe | 01 §10; 04 §12 |
| SUITE-CMP-3, state readable across minor versions | Format versions on every stored value; additive migrations | 01 §9; 02 §8 |
| SUITE-CMP-4, twelve months of deprecation | The versioning rules of the contracts | 03 §7; 11 §12 |

## 8. What the design asks of the requirements

Designing against the requirements, and reading the code of the two neighbouring products, found places where the requirements should change. Each is a proposal to the owner.

| # | Requirement | What the design found | Proposal |
|---|---|---|---|
| 1 | FLW-4, open question 6 | The fallback named there, a gated node for each gated tool call, does not work on Prism AI Workflow: a gate that a loop revisits passes on the earlier decision, and a rejection ends the instance | Record the shape of ADR-006 as the answer once the probe has passed, and remove the fallback |
| 2 | Section 7.18 | Eighteen findings beyond FLW-1 to FLW-8 (N1 to N18 of 08 §5) | Add the ones that change Prism AI Workflow's behaviour: the initiator of an approval is recorded (N1), escalation reassigns (N2), decisions and controls check the tenant and audit a refusal (N3), a locked gate keeps its assignees and its expiry (N4), a node can yield its run at a step boundary during a drain (N8), a decision cannot leave an instance parked (N13), an instance's lifetime does not count the time it is parked (N15), raising an approval takes an idempotency key (N17). Each has an interim measure in the host package, so Should is enough, except N13, which the probe may show to be a Must |
| 3 | FLW-6 | There is no interim measure. Until Prism AI Workflow can erase an instance and a tenant, MEM-6 and TEN-8 cannot be met under its host | Name FLW-6 as a blocker of the release, not only as a condition |
| 4 | AGT-3, AGT-4 | A wall-clock limit that counted the time a run waits for an approver would end every approved run | Say that the time limit counts active time, and that a wait is bounded by the expiry of what the run waits for (ADR-023) |
| 5 | SBX-9 | It constrains a tool call made from sandboxed code. Neither provider of version 1.0 offers such calls | Confirm that the contract with no provider behind it meets the requirement in 1.0 (ADR-024) |
| 6 | PLT-4 | The framework's compaction strategies are in a stable package and marked experimental | Confirm that an experimental part of a stable package may be used behind one adapter file, with no experimental type in a public signature (ADR-021) |
| 7 | Section 6, PLT-11 | The requirements expect that most of what Prism-Agents adds exists in Prism-RAG's runtime. About half does (01 §11) | Correct the statement, and the sizing that rests on it |
| 8 | None | No requirement covers an agent as a node of a business workflow, which is seam S6 of the suite architecture and item AG-5 of the simplification plan. It is designed in 08 §7 | Add a requirement, as a Should |
| 9 | The suite contract | Row-level security needs the same two session settings in every schema of the database | Add `prism.tenant_id` and `prism.scope` to the suite contract (02 §7) |
| 10 | STO-8, FLW-1 | "Every store" is twelve interfaces. Prism AI Workflow's SQL Server package covers nine | State the number, so that the PostgreSQL package is not measured against the SQL Server one |
| 11 | CTX-12, release criterion 7 | The Prism-RAG connection needs its retrieval and memory routes in a released version | Name the Prism-RAG release that seam S2 waits for |

| 12 | STO-5 | "Committed in one transaction" reads as one write for a step. STA-13 and STA-14 need the response and each result to be recorded earlier, so a step writes at up to five points, and its last write, the commit, is the one transaction (02 §6) | Say that the records that complete a step are committed in one transaction |
| 13 | STA-1 | A step of a child run ends at a commit of the child's own journal. The host's checkpoint follows the parent's step, which ends when the delegate has returned (04 §10.2) | Say that the rule is for the steps of a root run, or accept the child's commit in place of a checkpoint |
| 14 | SEC-8, STA-13 | Redaction before storage, and the exact replay of a call that has not yet run, cannot both hold without encryption (ADR-017) | Record the rule of 02 §9: exact and encrypted until the call has run, and a redactor without a key provider refused under a durable host unless the operator accepts a lossy resume |
| 15 | TEN-6 | The concurrency quota is applied when a run is admitted. A run that resumes after a wait is not admitted again, so a tenant can exceed the quota by the runs that resume while it is at its limit (09 §3) | Say that the quota bounds admission |
| 16 | MEM-6 | Usage records are kept after a session is deleted, without the user and the session, because the tenant's accounts need them (02 §10) | Name usage records beside audit records as what remains |
| 17 | ART-3 | A file that is sent to a model is held in memory for that request, within a cap (04 §9.2) | Limit the rule to the stores and the sandbox, or accept the cap |
| 18 | NFR-PERF-2 | An agent may hold its final answer until its output guardrails have judged it (06 §9). That is buffering, by the author's choice | Exempt that setting |
| 19 | HIL-10 | The requirement speaks of a lock by the deployment. The design gives the deployment rules of its own, always locked, and a setting that locks every author's rule (08 §4.1) | Confirm the mechanism |
| 20 | PLT-13 | Two behaviours change on purpose when Prism-RAG runs on Prism-Agents: a repeated call ends the run, and approval is decided for each call (01 §11) | Accept the two differences |

## 9. Should requirements that depend on something outside

The release criteria ask that a Should which slips is recorded with its reason. These are the ones whose delivery in 1.0 does not rest with Prism-Agents alone.

| Requirement | Depends on |
|---|---|
| PLT-13 | Prism-RAG running its assistants on Prism-Agents, which the simplification plan places after Prism-Agents 1.0. The requirement can be verified only then. *Revised 2026-12-30:* Prism-RAG no longer has assistants: they moved to Prism AI Studio in its change into the context layer, decided before any release. The requirement has no subject in Prism-RAG (requirements draft 0.11, open question 7) |
| EXT-4 | Agent Framework's declarative package. It could not be examined at the version this design was verified against, so its fit is not yet known |
| CTX-9 | Prism-RAG's memory routes, in a released version |
| HIL-5, HIL-8 | Prism AI Workflow's expiry sweeper and quorum. Escalation is supplied by the host package until finding N2 is closed |
| NFR-PERF-3, NFR-PERF-4, NFR-SCL-3 | Targets that the requirements ask to be confirmed against a prototype. The reference deployment of 13 §9 is where they are confirmed |
| DX-4 | The tenant filter over Prism AI Workflow's routes, which exists because of finding N3 |
| ORC-7 | Agent Framework's agent-to-agent packages, which are previews. The adapter ships after 1.0, in a package marked as a preview |

**Slipped.** A Should that will not be in version 1.0 is listed here, with its reason and the release it moved to. None is listed yet.

## 10. Out of scope

Section 12 of the requirements lists what Prism-Agents does not do: training or hosting models, a visual builder, a chat interface, ingestion and vector search, authenticating users, hosts in other languages, a durable run engine, a managed service. No design section builds any of them. Where the design touches one, it is at a boundary: authentication is the host's ([09](09-tenancy-security-and-audit.md), section 6), retrieval is Prism-RAG's ([07](07-context-memory-and-knowledge.md), section 6), and the durable engine is Prism AI Workflow's ([08](08-run-hosting-and-human-in-the-loop.md)).
