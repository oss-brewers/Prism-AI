# 11 — Traceability Matrix

Every requirement of the [system requirements](../product/requirements/system-requirements.md) is traced to the work package that delivers it and to the tests that prove it. The proving tests are those of the [design's traceability matrix](../design/14-requirements-traceability.md), which also gives the design section for each requirement. `./build.ps1 release-check` reads this file: it fails when a requirement has no row, when a Must names no work package, and when a named test is not found in the compiled test assemblies.

**Reading the tables.** *Work packages* lists the packages that deliver the requirement, the first being the one that owns it. A name in code type under *Proving tests* is a test class, a benchmark or a conformance suite. *Pipeline*, *Gate*, *Review* and *External* are verifications that are not tests ([design 13](../design/13-test-strategy-and-quality-gates.md), section 13).

## 1. Platform

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| PLT-1 | Must | WP-1.12, WP-4.14 | `FrameworkAgentCompatibilityTests`, `AgentNodeTests` |
| PLT-2 | Must | WP-0.4 | `FrameworkAbstractionRuleTests` |
| PLT-3 | Must | WP-0.4 | `FrameworkInternalsRuleTests` |
| PLT-4 | Must | WP-0.4 | `PreviewDependencyRuleTests` |
| PLT-5 | Must | WP-0.5, WP-9.2 | Pipeline: the framework version matrix, lowest and highest |
| PLT-6 | Must | WP-0.3 | `HostIntegrationTests`, `OptionsValidationTests` |
| PLT-7 | Must | WP-0.3, WP-0.4 | `AsyncSignatureRuleTests` |
| PLT-8 | Should | WP-0.5 | `FrameworkProbeTests` |
| PLT-9 | Should | WP-1.12 | `GovernedAgentTests` |
| PLT-10 | Must | WP-8.1 | `SuiteContractNamesTests` |
| PLT-11 | Must | WP-0.8 | Review: the extraction record of 01 §11 |
| PLT-12 | Must | WP-0.8, WP-9.5 | `ExtractionParityTests`: `TCK-MODEL`, `TCK-SANDBOX` and `TCK-TOOL` as they stood in Prism-RAG |
| PLT-13 | Should | WP-9.5 | External: Prism-RAG's own test suites, run on Prism-Agents |

## 2. Agent definition and execution

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| AGT-1 | Must | WP-1.1 | `AgentDefinitionTests` |
| AGT-2 | Must | WP-1.5 | `AgentLoopTests`, `StepExecutionTests`, `StepBarrierTests` |
| AGT-3 | Must | WP-1.7 | `RunEndReasonTests` |
| AGT-4 | Must | WP-1.1, WP-1.6, WP-1.7 | `RunLimitsTests` |
| AGT-5 | Must | WP-1.9, WP-4.3 | `RunEventSequenceTests` |
| AGT-6 | Must | WP-1.8, WP-1.11 | `CancellationTests` |
| AGT-7 | Must | WP-1.11 | `StructuredOutputTests` |
| AGT-8 | Should | WP-1.11 | `ParallelToolCallTests` |
| AGT-9 | Must | WP-1.10 | `HookTests` |
| AGT-10 | Must | WP-1.9 | `RunResultTests` |
| AGT-11 | Should | WP-1.11 | `MultimodalInputTests` |
| AGT-12 | Must | WP-1.8, WP-4.2 | `RunStatusTests`, `TCK-RUNHOST` |
| AGT-13 | Must | WP-1.13, WP-3.2 | `RunReaderTests`, `TCK-STORE` |
| AGT-14 | Should | WP-1.6 | `IdempotentStartTests`, `TCK-RUNHOST` |
| AGT-15 | Should | WP-1.7 | `LoopDetectionTests` |
| AGT-16 | Must | WP-1.2 | `AgentVersionHashTests`, `AgentVersionGoneTests` |
| AGT-17 | Could | WP-1.11 | `DryRunTests` |

## 3. Model providers

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| MDL-1 | Must | WP-1.4 | `FrameworkAbstractionRuleTests` |
| MDL-2 | Must | WP-1.4 | External: Prism Gateway's `TCK-MODEL` for Anthropic, OpenAI and Ollama |
| MDL-3 | Must | WP-1.4 | `ThirdPartyProviderSampleTests`, `PackageDependencyRuleTests` |
| MDL-4 | Should | WP-1.1 | `ModelCapabilityTests`, `AgentBuildValidationTests` |
| MDL-5 | Must | WP-1.4 | `ModelRetryTests` |
| MDL-6 | Should | WP-1.4 | `ModelFallbackTests` |
| MDL-7 | Must | WP-1.4 | `ModelParameterTests` |
| MDL-8 | Must | WP-1.4 | `UsageAndCostTests` |
| MDL-9 | Could | WP-1.4 | `PromptCacheTests` |
| MDL-10 | Must | WP-9.2 | External: Prism Gateway's `TCK-MODEL` |

## 4. Tools

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| TOOL-1 | Must | WP-2.1 | `ToolRegistrationTests` |
| TOOL-2 | Must | WP-2.2 | `ToolArgumentValidationTests`, `ToolPipelineScreeningTests` |
| TOOL-3 | Must | WP-2.3 | `ToolErrorTests`, `SingleInvokerRuleTests` |
| TOOL-4 | Must | WP-2.3 | `ToolTimeoutAndRetryTests` |
| TOOL-5 | Must | WP-2.7 | `McpClientTests`, `TCK-TOOL` (`McpToolConformance`) |
| TOOL-6 | Must | WP-1.1, WP-2.1 | `ToolRiskTests` |
| TOOL-7 | Must | WP-2.1 | `ToolRunContextTests` |
| TOOL-8 | Should | WP-2.4 | `ToolResultLimitTests` |
| TOOL-9 | Should | WP-2.5 | `ToolSelectorTests` |
| TOOL-10 | Could | WP-2.9 | `BuiltInToolsTests`, `BuiltInToolPipelineTests`, `BuiltInToolConformance` (`TCK-TOOL`) |

## 5. Memory and context

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| MEM-1 | Must | WP-5.1 | `StoredChatHistoryProviderTests`, `PostgreSqlSessionHistoryTests`, `TCK-STORE` |
| MEM-2 | Must | WP-5.2 | `ContextStrategyTests` |
| MEM-3 | Must | WP-5.2 | `ContextIntegrityTests`, `ContextStrategyTests` |
| MEM-4 | Should | WP-5.4 | `LongTermMemoryTests` |
| MEM-5 | Should | WP-5.4 | `ContextProviderTests`, `PackageDependencyRuleTests` |
| MEM-6 | Must | WP-3.10 | `DeletionCompletenessTests`, `TCK-RUNHOST` |
| MEM-7 | Must | WP-3.5 | `TCK-TENANCY` |

## 6. Prism-RAG context layer

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| CTX-1 | Must | WP-5.3 | `ContextProviderTests` |
| CTX-2 | Must | WP-5.5, WP-5.6 | `PrismRagContextProviderTests`, `PrismRagRetrievalToolsTests` |
| CTX-3 | Must | WP-5.6 | `PrismRagRetrievalOptionsTests` |
| CTX-4 | Must | WP-5.5 | `PrismRagTenantConfigurationTests` |
| CTX-5 | Must | WP-5.5 | `PrismRagIdentityTests` |
| CTX-6 | Must | WP-5.6 | `PrismRagDatasetScopeTests` |
| CTX-7 | Must | WP-5.7 | `SourceRegistryTests` |
| CTX-8 | Should | WP-5.7 | `CitationTests` |
| CTX-9 | Should | WP-5.8 | `PrismRagMemoryTests` |
| CTX-10 | Must | WP-5.6 | `PrismRagUnavailableTests` |
| CTX-11 | Must | WP-5.8 | `PrismRagTelemetryTests` |
| CTX-12 | Must | WP-5.5 | `PrismRagContractTests`, `PackageDependencyRuleTests`; Live: `PrismRagLiveTests` |
| CTX-13 | Could | WP-5.8 | `PrismRagInProcessTests` |

## 7. Multi-agent orchestration

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| ORC-1 | Must | WP-7.3 | `HandoffTests`, `CrashAtEveryWriteTests` |
| ORC-2 | Must | WP-7.2 | `DelegationTests`, `CrashAtEveryWriteTests`, `PostgreSqlDurableDelegationTests` |
| ORC-3 | Should | WP-7.4 | `AgentWorkflowTests` |
| ORC-4 | Must | WP-7.1 | `TreeBudgetTests`, `TreeCancellationTests`, `RunStoreConformanceTests` (the tree's version), `PostgreSqlDurableDelegationTests` |
| ORC-5 | Must | WP-7.1 | `TreeDepthTests` |
| ORC-6 | Must | WP-1.9, WP-7.1 | `EventAttributionTests` |
| ORC-7 | Could | WP-7.5 | `AgentToAgentTests`, in the preview package |

## 8. Run hosting and durability

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| STA-1 | Must | WP-0.6, WP-4.1 | `TCK-RUNHOST`, `PrismWorkflowProbeTests` (P1), `AgentRunnerOnWorkflowTests` |
| STA-2 | Must | WP-4.4, WP-4.13 | `CrashAtEveryWriteTests`, `PostgreSqlLostWakeTests` |
| STA-3 | Must | WP-4.4 | `LongParkTests`, `TCK-RUNHOST` |
| STA-4 | Must | WP-1.5, WP-2.3 | `StepReplayTests`, `CrashAtEveryWriteTests` |
| STA-5 | Should | WP-4.2, WP-9.3 | `FormatVersionTests`, `RollingUpgradeTests` |
| STA-6 | Must | WP-4.4, WP-4.13 | `ShutdownAndLeaseTests`, `TCK-RUNHOST` (a stop in a step, on the durable host) |
| STA-7 | Must | WP-4.4, WP-4.13 | `ShutdownAndLeaseTests`, `InProcessShutdownTests`, `PrismWorkflowProbeTests` (P12) |
| STA-8 | Must | WP-4.3 | `LifecycleHandlerTests`, `RunProjectionTests`, `TCK-RUNHOST` |
| STA-9 | Should | WP-4.2 | `CorruptCheckpointTests` |
| STA-10 | Must | WP-1.8 | `TCK-RUNHOST`, `PackageDependencyRuleTests` |
| STA-11 | Must | WP-1.8, WP-4.1 | `TCK-RUNHOST` on both hosts |
| STA-12 | Must | WP-4.2 | `RunStatusMappingTests`, `TCK-RUNHOST` |
| STA-13 | Must | WP-1.5, WP-4.13 | `StepReplayTests`, `CrashAtEveryWriteTests` |
| STA-14 | Must | WP-1.5, WP-2.3, WP-4.13 | `StepReplayTests`, `CrashAtEveryWriteTests` |
| STA-15 | Must | WP-2.3, WP-4.4 | `RetryLevelTests` |
| STA-16 | Must | WP-1.2, WP-4.5, WP-8.5 | `AgentVersionGoneTests`, `AgentVersionHashTests`, `CliOperationsTests`, `CliHostCompositionTests` |
| STA-17 | Must | WP-4.1 | `EmbeddedHostTests` |

## 9. Storage

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| STO-1 | Must | WP-1.3, WP-5.1 | `FrameworkAbstractionRuleTests`, `TCK-STORE` |
| STO-2 | Must | WP-1.3, WP-3.2 | `TCK-STORE` in memory and on PostgreSQL |
| STO-3 | Must | WP-4.12 | `PostgreSqlOnlyDeploymentTests` |
| STO-4 | Must | WP-3.1 | `TCK-STORE` on every supported PostgreSQL version; `MigrationTests` |
| STO-5 | Must | WP-1.3, WP-1.5, WP-3.2 | `StepCommitTests`, `TCK-STORE` |
| STO-6 | Must | WP-3.1, WP-3.11 | `MigrationTests`, `SchemaGuardTests`, `DatabaseRoleTests`, `CliDatabaseTests` |
| STO-7 | Should | WP-9.3 | `RollingUpgradeTests` |
| STO-8 | Must | WP-4.12 | External: the store contract classes of `PrismAI.Workflow.Testing`; `TCK-TENANCY`; `RestoreTests` |

## 10. Human in the loop

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| HIL-1 | Must | WP-2.2, WP-4.6 | `ApprovalPolicyTests` |
| HIL-2 | Must | WP-0.6, WP-4.7 | `ApprovalDecisionTests`, `PrismWorkflowProbeTests` (P6, P10) |
| HIL-3 | Must | WP-4.7 | `LongParkTests`, `DecisionRacesParkTests` |
| HIL-4 | Should | WP-2.9, WP-4.10 | `AskUserTests` |
| HIL-5 | Should | WP-4.8 | `ApprovalExpiryTests`, `PrismWorkflowProbeTests` (P11), `PostgreSqlApprovalRestartTests` |
| HIL-6 | Must | WP-4.6 | `ApprovalRequestSpecTests`, `ApprovalViewHoldsNoContentTests` |
| HIL-7 | Must | WP-4.8 | `ApproverAuthorizationTests` |
| HIL-8 | Should | WP-4.8 | `QuorumAndEscalationTests`, `PostgreSqlApprovalRestartTests` |
| HIL-9 | Must | WP-0.6, WP-4.7 | `ApprovalQueueTests`, `PrismWorkflowProbeTests` (P2) |
| HIL-10 | Must | WP-4.6, WP-4.9 | `TenantApprovalPolicyTests`, `PrismWorkflowProbeTests` (P9) |
| HIL-11 | Must | WP-4.11 | `InProcessApprovalTests` |

## 11. Multi-tenancy

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| TEN-1 | Must | WP-1.3, WP-3.3 | `SchemaTenantColumnTests`, `TCK-STORE` |
| TEN-2 | Must | WP-1.6, WP-3.3 | `TenantResolutionTests` |
| TEN-3 | Must | WP-1.3, WP-3.5 | `TenantArgumentRuleTests`, `TCK-TENANCY` |
| TEN-4 | Must | WP-3.1, WP-4.12 | `RowLevelSecurityTests`, `TCK-TENANCY` |
| TEN-5 | Must | WP-3.3 | `TenantSettingsTests`, `SettingsNarrowingTests` |
| TEN-6 | Must | WP-3.4 | `TenantQuotaTests` |
| TEN-7 | Must | WP-2.7, WP-3.5 | `TenantResourceIsolationTests` |
| TEN-8 | Must | WP-3.10 | `TenantLifecycleTests`, `DeletionCompletenessTests` |
| TEN-9 | Should | WP-3.10 | `TenantExportTests` |
| TEN-10 | Must | WP-8.1 | `TelemetryTenantTests` |
| TEN-11 | Must | WP-3.5, WP-4.12 | `TCK-TENANCY` |
| TEN-12 | Should | WP-3.2 | `TenantDatabaseResolverTests` |
| TEN-13 | Should | WP-3.3 | `TenantSettingsReloadTests` |
| TEN-14 | Must | WP-0.4, WP-3.6 | `ManagementScopeTests`, `AuthorizationMatrixTests` |

## 12. Safety and security

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| SEC-1 | Must | WP-2.8 | `GuardrailTests` |
| SEC-2 | Must | WP-2.1, WP-2.2 | `ToolAllowListTests` |
| SEC-3 | Must | WP-2.4, WP-5.3 | `UntrustedContentTests`, `PromptInjectionFixtureTests` |
| SEC-4 | Must | WP-2.7, WP-3.7, WP-9.4 | `SecretCaptureTests` |
| SEC-5 | Must | WP-6.8 | `BannedApiRuleTests`, `CodeToolTests` |
| SEC-6 | Must | WP-2.1, WP-3.6 | `RunPrincipalTests`, `ToolRunContextTests` |
| SEC-7 | Must | WP-3.8 | `AuditCoverageTests` |
| SEC-8 | Should | WP-3.9 | `RedactionTests` |
| SEC-9 | Must | WP-1.10, WP-2.2, WP-2.8, WP-9.4 | `FailClosedTests`, `FailClosedInventoryTests`, `FailClosedReviewTests` |
| SEC-10 | Must | WP-3.6 | `AuthorizationMatrixTests` |
| SEC-11 | Must | WP-2.6 | `TCK-GUARD` (`OutboundGuardConformanceTests`) |
| SEC-12 | Should | WP-2.7, WP-3.7 | `SecretRotationTests` |
| SEC-13 | Must | WP-3.8 | `AuditContentReferenceTests`, `DeletionCompletenessTests` |
| SEC-14 | Should | WP-3.8 | `AuditChainTests`, `AuditTamperTests` |
| SEC-15 | Must | WP-3.8, WP-3.11 | `AuditExportTests`, `IndependentVerifierTests`, `CliDatabaseTests` |

## 13. Code execution sandbox

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| SBX-1 | Must | WP-6.1, WP-6.9 | `BannedApiRuleTests`, `TCK-SANDBOX` |
| SBX-2 | Must | WP-6.1, WP-6.9 | `SandboxPolicyTests` |
| SBX-3 | Must | WP-6.1, WP-6.9, WP-8.5 | `IsolationLevelProbeTests` |
| SBX-4 | Must | WP-6.3, WP-6.9 | `SandboxSessionTests`, `TCK-SANDBOX` |
| SBX-5 | Must | WP-6.3, WP-6.9 | `SandboxNetworkTests`, `SandboxEscapeTests` |
| SBX-6 | Must | WP-6.3, WP-6.9 | `SandboxLimitsTests`, `TCK-SANDBOX` |
| SBX-7 | Must | WP-6.3, WP-6.9 | `SandboxFileTransferTests`, `SandboxEscapeTests` |
| SBX-8 | Must | WP-6.2, WP-6.9 | `ContainerHardeningTests` |
| SBX-9 | Must | WP-2.10 | `ToolCallOriginTests`, `TCK-SANDBOX` |
| SBX-10 | Must | WP-6.8 | `SandboxAuditTests` |
| SBX-11 | Must | WP-6.1 | `AgentBuildValidationTests`, `CodeToolTests` |
| SBX-12 | Must | WP-6.2, WP-6.8 | `CodeToolTests`; `TCK-SANDBOX` with each runtime |
| SBX-13 | Must | WP-6.5 | `TCK-EXECUTOR`, `RemoteProtocolCompatibilityTests` |
| SBX-14 | Could | WP-6.10 | `TCK-SANDBOX`, for each provider that is added |
| SBX-15 | Should | WP-6.10 | `ProviderRunToolPolicyTests` |
| SBX-16 | Must | WP-6.7 | `SandboxImageTests`; Gate: the image scan and signature |
| SBX-17 | Must | WP-6.6 | `ExecutorServiceTests`, `TCK-EXECUTOR` (`ExecutorConformance`, `ContainerExecutorConformance`) |

## 14. Files and artifacts

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| ART-1 | Must | WP-6.4 | `FileIntegrityTests`, `TCK-STORE` |
| ART-2 | Must | WP-6.4 | `TCK-STORE` for the file store on PostgreSQL |
| ART-3 | Must | WP-6.4 | `FileStreamingTests`, `FileLimitTests` |
| ART-4 | Must | WP-6.4 | `FileAccessTests`, `DeletionCompletenessTests` |

## 15. Observability

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| OBS-1 | Must | WP-8.1 | `TraceShapeTests` |
| OBS-2 | Must | WP-8.1 | `MetricNamesTests` |
| OBS-3 | Must | WP-8.1 | `LogScopeTests` |
| OBS-4 | Must | WP-8.1 | `ContentCaptureTests` |
| OBS-5 | Must | WP-8.1 | `NoDefaultExporterTests` |
| OBS-6 | Should | WP-1.13, WP-8.3 | `StepReconstructionTests` |
| OBS-7 | Should | WP-8.2 | `HealthCheckTests` |

## 16. Testing and evaluation

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| EVL-1 | Must | WP-0.7 | `ScriptedChatClientTests` |
| EVL-2 | Should | WP-8.6 | `CassetteTests`, `ReplayToolSetTests` |
| EVL-3 | Should | WP-8.7 | `EvaluationHarnessTests`, `EvaluationSetTests`, `CliEvalTests` |
| EVL-4 | Could | WP-8.7 | `EvaluationBaselineTests`, `CliEvalTests` |
| EVL-5 | Should | WP-0.7, WP-8.6 | `TestDoublesTests` |

## 17. Extensibility and configuration

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| EXT-1 | Must | WP-0.4 | `ExtensionPointReplacementTests` |
| EXT-2 | Must | WP-0.4 | `PackageDependencyRuleTests` |
| EXT-3 | Must | WP-0.3, WP-1.1, WP-3.11 | `OptionsValidationTests`, `AgentBuildValidationTests`, `CliTests` |
| EXT-4 | Should | WP-8.8 | `DeclarativeAgentTests` |
| EXT-5 | Must | WP-0.2 | Gate: the public-API baseline |
| EXT-6 | Must | WP-0.3 | `ErrorCatalogueTests`, `ErrorMappingTests` |
| EXT-7 | Must | WP-1.3, WP-6.9, WP-9.2 | `ConformanceKitSelfTests`, `SandboxKitSelfTests`, `SandboxEscapeKitSelfTests` |

## 18. Hosting and developer experience

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| DX-1 | Must | WP-1.3, WP-8.9 | `EmbeddedRuntimeTests`, `QuickStartSampleTests` |
| DX-2 | Must | WP-8.10 | Review; Gate: the documentation build |
| DX-3 | Should | WP-8.9 | `QuickStartSampleTests` |
| DX-4 | Should | WP-8.4 | `ServerEndpointsTests`, `ServerRequestValidationTests`, `ServerTenantFilterTests`, `WorkflowApiFilterTests`, `AuthorizationMatrixTests` (server) |
| DX-5 | Could | WP-8.5 | `CliTests`, `CliOperationsTests`, `CliTenantsTests`, `CompositionLoaderTests`, `CliHostCompositionTests` |
| DX-6 | Should | WP-8.11 | `OperatorConsoleTests`, `OperatorConsoleRoutesTests`, `AuthorizationMatrixTests` (server); Pipeline: the operator console's Vitest suite, its typed client against `server-openapi.json`, licences and build (`build.ps1 webui`) |

## 19. What Prism AI Workflow must provide

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| FLW-1 | Must | WP-4.12 | External: the store contract classes of `PrismAI.Workflow.Testing`, on PostgreSQL |
| FLW-2 | Must | WP-4.1 | `FrameworkProbeTests` at the shared version; Pipeline: the framework version matrix |
| FLW-3 | Must | WP-4.12 | `PostgreSqlOnlyDeploymentTests`, `PostgreSqlTwoInstanceTests` |
| FLW-4 | Must | WP-0.6, WP-4.7 | `PrismWorkflowProbeTests` (P2, P3, P7, P8) |
| FLW-5 | Must | WP-0.6, WP-4.7 | `PrismWorkflowProbeTests` (P6) |
| FLW-6 | Must | WP-4.12 | `DeletionCompletenessTests`, `TCK-RUNHOST` |
| FLW-7 | Must | WP-4.12 | `TCK-TENANCY` on the schema `prism_workflow` |
| FLW-8 | Should | WP-3.4 | `TenantQuotaTests` |

## 20. What Prism Gateway must provide

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| GWY-1 | Must | WP-1.4 | `ModelAccessTests`; External: Prism Gateway's `TCK-MODEL-CHAT` |
| GWY-2 | Must | WP-1.4 | `ModelCapabilityTests`, `AgentBuildValidationTests` |
| GWY-3 | Must | WP-1.4 | `ModelRetryTests`, `ModelFallbackTests` |
| GWY-4 | Must | WP-1.4 | `UsageAndCostTests` |
| GWY-5 | Must | WP-3.3 | `TenantSettingsTests`, `TenantResourceIsolationTests`; External: Prism Gateway's `TCK-GATEWAY-TENANCY` |
| GWY-6 | Must | WP-3.4 | `TenantQuotaTests` |
| GWY-7 | Must | WP-1.4 | `ModelAccessTests`, `TraceShapeTests` |
| GWY-8 | Must | WP-0.7 | `ScriptedChatClientTests` |
| GWY-9 | Should | WP-3.10 | `DeletionCompletenessTests` |
| GWY-10 | Should | WP-5.2 | `ContextStrategyTests`, `ContextWindowGuardTests` |

## 21. Performance

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| NFR-PERF-1 | Must | WP-9.1 | `StepOverheadBenchmark` |
| NFR-PERF-2 | Must | WP-1.9, WP-9.1 | `StreamingLatencyBenchmark`, `StreamingOrderTests` |
| NFR-PERF-3 | Should | WP-1.8, WP-9.1 | `ConcurrentRunsTests` |
| NFR-PERF-4 | Should | WP-3.2, WP-9.1 | `ReferenceDeploymentStepBenchmark` |

## 22. Reliability

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| NFR-REL-1 | Must | WP-4.13 | `CrashAtEveryWriteTests` |
| NFR-REL-2 | Must | WP-4.13 | `OptionalComponentFailureTests` |
| NFR-REL-3 | Must | WP-2.6 | `TimeoutCoverageTests` |
| NFR-REL-4 | Should | WP-9.3 | `RestoreTests` |

## 23. Scalability

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| NFR-SCL-1 | Must | WP-4.4 | `PostgreSqlTwoInstanceTests`, `ShutdownAndLeaseTests`, `TCK-RUNHOST`; Pipeline: `TwoInstanceThroughputTests` on the reference deployment |
| NFR-SCL-2 | Must | WP-4.4 | `PostgreSqlTwoInstanceTests`, `ShutdownAndLeaseTests`, `StepCommitTests` |
| NFR-SCL-3 | Should | WP-3.4, WP-9.1 | `TenantFairnessLoadTests` |

## 24. Security and privacy

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| NFR-SEC-1 | Must | WP-2.6, WP-9.4 | `TransportSecurityTests` |
| NFR-SEC-2 | Should | WP-3.10 | `RetentionTests` |
| NFR-SEC-3 | Should | WP-0.2, WP-9.6 | Gate: signatures, the bill of materials and the vulnerability scan |
| NFR-SEC-4 | Should | WP-3.9 | `ContentEncryptionTests`, `KeyRotationTests` |
| NFR-SEC-5 | Should | WP-9.4 | Review: the published security policy (`products/Prism-Agents/SECURITY.md`) |

## 25. Maintainability and portability

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| NFR-MNT-1 | Must | WP-0.2 | Gate: line coverage of the core packages |
| NFR-MNT-2 | Must | WP-0.2, WP-8.10 | Gate: the documentation build |
| NFR-MNT-3 | Must | WP-0.1 | `BuildSmokeTests` |
| NFR-PRT-1 | Must | WP-0.1, WP-6.2, WP-9.2 | Pipeline: the platform matrix; `SandboxPlatformDescriptorTests` |

## 26. Licensing and distribution

| Requirement | Priority | Work packages | Proving tests |
|---|---|---|---|
| NFR-LIC-1 | Must | WP-0.1, WP-9.6 | Review; Gate: the licence expression of every package |
| NFR-LIC-2 | Must | WP-0.2, WP-9.6 | Gate: the licence allow-list |
| NFR-LIC-3 | Should | WP-0.1, WP-9.6 | Gate: the generated third-party notices |

## 27. Work packages and what they deliver

| Work package | Title | Requirements |
|---|---|---|
| WP-0.1 | Repository, solution and build files | NFR-LIC-1, NFR-LIC-3, NFR-MNT-3, NFR-PRT-1 |
| WP-0.2 | The pipeline and its gates | EXT-5, NFR-LIC-2, NFR-MNT-1, NFR-MNT-2, NFR-SEC-3 |
| WP-0.3 | Abstractions: errors, identifiers, options and composition | EXT-3, EXT-6, PLT-6, PLT-7 |
| WP-0.4 | Architecture rules | EXT-1, EXT-2, PLT-2, PLT-3, PLT-4, PLT-7, TEN-14 |
| WP-0.5 | The framework probe at Agent Framework 1.29 | PLT-5, PLT-8 |
| WP-0.6 | The probe on Prism AI Workflow | FLW-4, FLW-5, HIL-2, HIL-9, STA-1 |
| WP-0.7 | The testing package, first slice | EVL-1, EVL-5, GWY-8 |
| WP-0.8 | Extraction spikes | PLT-11, PLT-12 |
| WP-1.1 | Agent definition, builder and build-time checks | AGT-1, AGT-4, EXT-3, MDL-4, TOOL-6 |
| WP-1.2 | The catalogue, versions and the configuration hash | AGT-16, STA-16 |
| WP-1.3 | Store interfaces and the in-memory stores | DX-1, EXT-7, STO-1, STO-2, STO-5, TEN-1, TEN-3 |
| WP-1.4 | Model access: the chain above Prism Gateway | GWY-1, GWY-2, GWY-3, GWY-4, GWY-7, MDL-1, MDL-2, MDL-3, MDL-5, MDL-6, MDL-7, MDL-8, MDL-9 |
| WP-1.5 | The stepper and the step journal | AGT-2, STA-4, STA-13, STA-14, STO-5 |
| WP-1.6 | Starting a run: the request, admission and idempotent start | AGT-4, AGT-14, TEN-2 |
| WP-1.7 | Limits, budgets and the reasons a run ends | AGT-3, AGT-4, AGT-15 |
| WP-1.8 | The run-host port and the in-process host | AGT-6, AGT-12, NFR-PERF-3, STA-10, STA-11 |
| WP-1.9 | Events, the streaming path and the result | AGT-5, AGT-10, NFR-PERF-2, ORC-6 |
| WP-1.10 | Hooks | AGT-9, SEC-9 |
| WP-1.11 | Structured output, inputs, parallel calls, cancellation and dry run | AGT-6, AGT-7, AGT-8, AGT-11, AGT-17 |
| WP-1.12 | An agent as a framework agent, and governing one that exists | PLT-1, PLT-9 |
| WP-1.13 | Reading and controlling runs | AGT-13, OBS-6 |
| WP-2.1 | The tool model and registration | SEC-2, SEC-6, TOOL-1, TOOL-6, TOOL-7 |
| WP-2.2 | The tool pipeline: screening | HIL-1, SEC-2, SEC-9, TOOL-2 |
| WP-2.3 | The tool pipeline: execution | STA-4, STA-14, STA-15, TOOL-3, TOOL-4 |
| WP-2.4 | Results: limits, masking and storing | SEC-3, TOOL-8 |
| WP-2.5 | A tool set that changes | TOOL-9 |
| WP-2.6 | The outbound guard | NFR-REL-3, NFR-SEC-1, SEC-11 |
| WP-2.7 | The MCP client | SEC-4, SEC-12, TEN-7, TOOL-5 |
| WP-2.8 | Guardrails | SEC-1, SEC-9 |
| WP-2.9 | Built-in tools and tool packages | HIL-4, TOOL-10 |
| WP-2.10 | Calls that do not come from the model | SBX-9 |
| WP-3.1 | The PostgreSQL schema, migrations and roles | STO-4, STO-6, TEN-4 |
| WP-3.2 | The PostgreSQL stores | AGT-13, NFR-PERF-4, STO-2, STO-5, TEN-12 |
| WP-3.3 | Tenants: resolution, settings and the narrowing rule | GWY-5, TEN-1, TEN-2, TEN-5, TEN-13 |
| WP-3.4 | Quotas and admission under contention | FLW-8, GWY-6, NFR-SCL-3, TEN-6 |
| WP-3.5 | The tenant isolation suite | MEM-7, TEN-3, TEN-7, TEN-11 |
| WP-3.6 | Authorisation and permissions | SEC-6, SEC-10, TEN-14 |
| WP-3.7 | Secrets | SEC-4, SEC-12 |
| WP-3.8 | The audit trail | SEC-7, SEC-13, SEC-14, SEC-15 |
| WP-3.9 | Redaction and encryption of content | NFR-SEC-4, SEC-8 |
| WP-3.10 | A tenant's life: retention, deletion and export | GWY-9, MEM-6, NFR-SEC-2, TEN-8, TEN-9 |
| WP-3.11 | The command-line tool: migrate, audit, retention, configuration | EXT-3, SEC-15, STO-6 |
| WP-4.1 | The Prism AI Workflow host: embedding and the run graph | FLW-2, STA-1, STA-11, STA-17 |
| WP-4.2 | Start, status and the cursor | AGT-12, STA-5, STA-9, STA-12 |
| WP-4.3 | Events, the projection and lifecycle handlers | AGT-5, STA-8 |
| WP-4.4 | Leases, shutdown, suspension and failures | NFR-SCL-1, NFR-SCL-2, STA-2, STA-3, STA-6, STA-7, STA-15 |
| WP-4.5 | Agent versions on the host | STA-16 |
| WP-4.6 | Approval policy and the approval request | HIL-1, HIL-6, HIL-10 |
| WP-4.7 | Approvals on Prism AI Workflow | FLW-4, FLW-5, HIL-2, HIL-3, HIL-9 |
| WP-4.8 | Who may decide; expiry, quorum and escalation | HIL-5, HIL-7, HIL-8 |
| WP-4.9 | A tenant's approval policy | HIL-10 |
| WP-4.10 | Questions to the user | HIL-4 |
| WP-4.11 | Approvals with the in-process host | HIL-11 |
| WP-4.12 | Tenancy on the host, and the isolation suite on its tables | FLW-1, FLW-3, FLW-6, FLW-7, STO-3, STO-8, TEN-4, TEN-11 |
| WP-4.13 | Durability tests | NFR-REL-1, NFR-REL-2, STA-2, STA-6, STA-7, STA-13, STA-14 |
| WP-4.14 | An agent as a node of a business workflow | PLT-1 |
| WP-5.1 | Sessions and history | MEM-1, STO-1 |
| WP-5.2 | Context strategies and the integrity check | GWY-10, MEM-2, MEM-3 |
| WP-5.3 | Context providers and their journal | CTX-1, SEC-3 |
| WP-5.4 | Long-term memory | MEM-4, MEM-5 |
| WP-5.5 | The Prism-RAG connection: the package, tenant configuration and identity | CTX-2, CTX-4, CTX-5, CTX-12 |
| WP-5.6 | The retrieval provider and the retrieval tools | CTX-2, CTX-3, CTX-6, CTX-10 |
| WP-5.7 | Sources and citations | CTX-7, CTX-8 |
| WP-5.8 | Memory through Prism-RAG; telemetry and audit of retrieval | CTX-9, CTX-11, CTX-13 |
| WP-6.1 | The sandbox port, policy and isolation levels | SBX-1, SBX-2, SBX-3, SBX-11 |
| WP-6.2 | The container provider | NFR-PRT-1, SBX-8, SBX-12 |
| WP-6.3 | Sessions, limits and the network | SBX-4, SBX-5, SBX-6, SBX-7 |
| WP-6.4 | The file store | ART-1, ART-2, ART-3, ART-4 |
| WP-6.5 | The remote provider and protocol 1.1 | SBX-13 |
| WP-6.6 | The executor service | SBX-17 |
| WP-6.7 | The default image | SBX-16 |
| WP-6.8 | The code execution tool | SBX-10, SBX-12, SEC-5 |
| WP-6.9 | Sandbox conformance and the escape set | EXT-7, SBX-1, SBX-2, SBX-3, SBX-4, SBX-5, SBX-6, SBX-7, SBX-8 |
| WP-6.10 | A provider's hosted tools | SBX-14, SBX-15 |
| WP-7.1 | The tree: lineage, one budget, depth | ORC-4, ORC-5, ORC-6 |
| WP-7.2 | Delegation | ORC-2 |
| WP-7.3 | Handoff | ORC-1 |
| WP-7.4 | Workflows of agents | ORC-3 |
| WP-7.5 | Agents in other processes | ORC-7 |
| WP-8.1 | Traces, metrics and logs | OBS-1, OBS-2, OBS-3, OBS-4, OBS-5, PLT-10, TEN-10 |
| WP-8.2 | Health checks | OBS-7 |
| WP-8.3 | Reconstructing a step | OBS-6 |
| WP-8.4 | The server package | DX-4 |
| WP-8.5 | The command-line tool: the rest | DX-5, SBX-3, STA-16 |
| WP-8.6 | Record and replay, and the rest of the testing package | EVL-2, EVL-5 |
| WP-8.7 | The evaluation harness | EVL-3, EVL-4 |
| WP-8.8 | Declarative agents | EXT-4 |
| WP-8.9 | Samples and the quick start | DX-1, DX-3 |
| WP-8.10 | Documentation | DX-2, NFR-MNT-2 |
| WP-8.11 | The operator console | DX-6 |
| WP-8.12 | The reference host and its deployment | STO-3, STO-6, DX-6, NFR-SEC-1 |
| WP-9.1 | Performance on the reference deployment | NFR-PERF-1, NFR-PERF-2, NFR-PERF-3, NFR-PERF-4, NFR-SCL-3 |
| WP-9.2 | The conformance and platform matrix | EXT-7, MDL-10, NFR-PRT-1, PLT-5 |
| WP-9.3 | Upgrade, rolling upgrade and restore | NFR-REL-4, STA-5, STO-7 |
| WP-9.4 | The security review and its tests | NFR-SEC-1, NFR-SEC-5, SEC-4, SEC-9 |
| WP-9.5 | Parity with Prism-RAG | PLT-12, PLT-13 |
| WP-9.6 | Release engineering | NFR-LIC-1, NFR-LIC-2, NFR-LIC-3, NFR-SEC-3 |
| WP-9.7 | The release check | — |
