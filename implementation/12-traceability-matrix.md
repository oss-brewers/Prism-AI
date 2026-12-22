# 12 — Traceability Matrix

Every requirement in `../product/` is traced to the work package that delivers it and the tests that prove it. `./build.ps1 release-check` parses this file and fails when a requirement in release scope has no row, or names a test that does not exist in the solution.

**Reading the tables.** *WP* is the delivering work package (the first listed is primary). *Proving tests* names test classes from the work package; the generated security suites (authorization matrix, isolation suite) apply to every endpoint and are not repeated per row. Requirements marked **Unscheduled** are priority P3 with no committed work package.

**Journeys.** The end-to-end journeys of product document 04 walk several requirements each and are added to their rows: `JourneyJ2Tests` (E2-1), `JourneyJ3Tests`, `JourneyJ4Tests`, `JourneyJ7Tests` and `JourneyJ8Tests` (E3-1, delivered with WP-9.12), `JourneyJ5Tests` and `JourneyJ6Tests` (E4-1).

**Web suites.** Tests of the React client run under Vitest. A suite listed here as `XxxTests` for a page, component, hook or store is the file `Xxx.test.tsx` (or `.test.ts`) beside the code in `src/Web/prismrag-web/src` or `src/Clients/prismrag-client-ts/src`. `TraceabilityTests` resolves names in both the .NET test assemblies and the web workspaces.

## 1. Functional requirements

### 1.1 Identity and workspaces

| Requirement | WP | Proving tests |
|---|---|---|
| FR-ID-001, 002 | 1.7, 9.10 | `RegisterUserHandlerTests`, `SignInHandlerTests`, `AuthEndpointsTests`, `PasswordHasherTests`, `HostCookieTests` |
| FR-ID-003 | 9.1 | `ExternalLoginTests` |
| FR-ID-004 | 1.7, 9.1 | `PasswordResetTests`, `EmailConfirmationTests` |
| FR-ID-005 | 10.1 | `MfaServiceTests`, `WorkspaceMfaPolicyTests`, `PasskeyFlowTests`, `TotpTests` |
| FR-ID-006 | 1.7 | `BootstrapHandlerTests` |
| FR-ID-007 | 10.1 | `ScimConformanceTests`, `TotpTests`, `AuthorizationMatrixTests` |
| FR-ID-010, 011, 013 | 1.8 | `WorkspaceTests`, `PersonalWorkspaceTests`, `InvitationFlowTests`, `MembershipChangeTests`, `WorkspaceResolutionTests`, `WorkspaceEndpointsTests` |
| FR-ID-012 | 1.10, 9.1 | `RoleMatrixTests`, `ViewerEditorMatrixTests`, `JourneyJ8Tests` |
| FR-ID-020, 021 | 1.10 | `PermissionServiceTests`, `AuthorizationMatrixTests` |
| FR-ID-022 | 9.1 | `UploaderAccessTests`, `ViewerEditorMatrixTests` |
| FR-ID-023 | 4.6, 4.7 | `AssistantCommandsTests`, `ListAssistantsTests`, `AuthorizationMatrixTests`, `ConversationCommandsTests`, `IsolationSuiteTests` |
| FR-ID-024 | 10.2 | `ResourceGrantTests`, `ResourceGrantDecisionTests`, `AuthorizationMatrixTests`, `ViewerEditorMatrixTests`, `IsolationSuiteTests` |
| FR-ID-030 | 1.9 | `ApiKeySecretTests`, `ApiKeyTests`, `ApiKeyAuthenticationTests`, `ApiKeyEndpointsTests`, `ModelsEndpointTests` (a key with a resource scope on `/openai/v1`), `JourneyJ4Tests` |
| FR-ID-031 | 1.9, 6.11, 6.14 | `EmbedTokenTests`, `PublicAgentEndpointsTests`, `PublicAssistantEndpointsTests` |
| FR-ID-040 | 1.11, 9.1 | `AuditLogTests`, `AuditTrailTests`, `AuditCoverageTests`, `JourneyJ8Tests` |
| FR-ID-041 | 1.7, 1.12 | `AuthEndpointsTests`, `ShellJourneyTests` |
| FR-ID-042 | 9.1 | `AccountDeletionTests`, `WorkspaceDeletionTests` |

### 1.2 Model providers

| Requirement | WP | Proving tests |
|---|---|---|
| FR-MOD-001, 002 | 2.1, 0.4 | `InstanceCommandsTests`, `ModelCapabilitiesTests` |
| FR-MOD-003…005 | 2.1 | `InstanceCommandsTests`, `CheckConnectionTests`, `ModelsSecretLeakTests` |
| FR-MOD-006…008 | 2.1 | `ModelCatalogMergerTests`, `ListModelsTests`, `ProviderInstanceTests` |
| FR-MOD-009, 010 | 2.1, 2.2 | `DefaultModelsTests`, `DefaultModelsEndpointsTests`, `ModelResolverTests` |
| FR-MOD-011 | 2.3, 2.5 | `ChatModelConformanceTests` (per plugin), `ReasoningNormalizerTests` |
| FR-MOD-012 | 2.3, 2.8 | `RateLimitingChatClientTests`, `ProviderResilienceTests` |
| FR-MOD-013 | 9.5 | `ModelGroupFailoverTests`, `ModelGroupRulesTests`, `ModelGroupEndpointsTests` |
| FR-MOD-014 | 2.3, 2.7 | `UsageMeteringChatClientTests`, `UsageReportTests` |
| FR-MOD-015 | 9.5 | `ModelGroupEndpointsTests` (balance query cases), `ModelProvidersPageTests` (balance shown and hidden) |
| FR-MOD-016 | 2.4 | `TiktokenTokenCounterTests`, `FallbackTokenCounterTests`, `TokenBudgetTests` |
| FR-MOD-017 | 2.5, 2.6, 5.10, 9.5 | The P0 providers: `OpenAIChatConformance`, `OpenAIEmbeddingConformance`, `CompatibleChatConformance`, `CompatibleQuirkyChatConformance`, `CompatibleEmbeddingConformance`, `OllamaChatConformance`, `OllamaEmbeddingConformance`; the P1 ones: `AzureOpenAIChatConformance`, `AzureOpenAIEmbeddingConformance`, `AnthropicChatConformance`, `GoogleChatConformance`, `GoogleEmbeddingConformance`, `BedrockChatConformance`, `BedrockEmbeddingConformance` (9.5), `CohereRerankConformance`, `JinaRerankConformance`, `VoyageRerankConformance`, `TeiRerankConformance`, `HttpRerankProviderTests` (5.10) |
| FR-MOD-018 | 2.9, 9.5 | `PlaygroundTests`, `PlaygroundStreamTests` (rerank), `ModelProvidersPageTests`, `ModelPlaygroundDialogTests` (rerank, transcription and synthesis tabs), `ProviderCommandsTests` |

### 1.3 Datasets and files

| Requirement | WP | Proving tests |
|---|---|---|
| FR-DS-001, 002 | 3.1, 3.13 | `DatasetTests`, `CreateDatasetTests`, `ListDatasetsTests`, `UpdateDatasetTests`, `DocumentCommandsTests`, `IngestJourneyTests` |
| FR-DS-003 | 5.11 | `EmbeddingCompatibilityCheckerTests`, `ChangeEmbeddingModelTests` |
| FR-DS-004 | 5.13 | `ReembedDatasetTests`, `SearchCommandTests` |
| FR-DS-005 | 4.2 | `RankFeatureScorerTests`, `HybridRankerTests` |
| FR-DS-006 | 3.1, 6.13 | `CreateDatasetTests`, `DatasetPipelinePinningTests` |
| FR-DS-007 | 3.10, 5.12 | `StartIngestionTests`, `DatasetSettingsPageTests` |
| FR-DS-008 | 3.1, 3.12, 3.13 | `GenerationTests` (stats), `DatasetTests`, `DatasetSettingsPageTests` |
| FR-DS-009 | 3.1 | `DatasetPurgeTests` |
| FR-DS-010 | 7.10 | `TagSetServiceTests`, `TagExamplesTests` |
| FR-DS-011, 012 | 5.11, 5.9 | `MetadataFieldCatalogTests`, `DocumentMetadataTests`, `MetadataEnricherTests` |
| FR-DS-013 | Unscheduled | — |
| FR-DS-014 | 3.10, 3.13 | `IngestionLogTests`, `IngestionLogPageTests` |
| FR-DS-015 | 8.2 | `SyncSchedulerTests`, `DataSourceEndpointsTests` (a dataset's links from its side) |
| FR-FILE-001, 003…007 | 5.12 | `FileManagerTests`, `PreviewTests`, `FileBrowserPageTests` |
| FR-FILE-002 | 3.2 | `UploadDocumentsTests`, `StreamingUploadMemoryTests`, `ResumableUploadTests` |
| FR-FILE-008 | 9.10 | `ContentScannerTests`, `ClamdScannerTests` |

### 1.4 Documents, parsing, chunking, enrichment, indexing

| Requirement | WP | Proving tests |
|---|---|---|
| FR-ING-001 | 3.2, 3.13, 5.12, 8.1 | `UploadDocumentsTests`, `DocumentsPageTests`, `ImportFromUrlTests`, `SyncJobHandlerTests` |
| FR-ING-002…004, 006 | 3.10, 3.6, 3.13 | `IngestionRunTests`, `IngestionJobHandlerTests`, `IngestionResumeTests`, `DocumentsPageTests` |
| FR-ING-005 | 3.12 | `GenerationTests`, `IndexerStageTests`, `ReparseUnderLoadTests` |
| FR-ING-007, 009 | 3.2 | `DocumentStateMachineTests`, `DeleteDocumentTests`, `DownloadTests` |
| FR-ING-008 | 5.11 | `DocumentOverrideTests`, `DatasetSettingsPageTests` |
| FR-ING-010, 011 | 3.10, 3.13 | `ProgressStreamTests`, `IngestionEventProjectorTests`, `IngestionLogPageTests` |
| FR-ING-012 | 3.11, 3.12 | `IndexerStageTests`, `ChunkEmbedderTests`, `ParserStageExecutorTests`, `IngestionResumeAfterStageTests` |
| FR-ING-013 | 5.5 | `ImageAssetStoreTests` |
| FR-ING-014 | 1.4, 3.10 | `FairShareLeaseTests`, `FairnessTests` |
| FR-ING-020, 021 | 3.5, 3.11, 5.8 | `CanvasValidatorTests`, `BuiltInPipelinesGoldenTests`, `BuiltInPipelinesTests`, `ParserStageExecutorTests`, `ChunkerStageExecutorTests`, `ParserNodeConformance` |
| FR-ING-030…033 | 6.13 | `PipelineTests`, `PipelineValidationTests`, `PipelineEndpointTests`, `PipelineTestRunTests`, `DatasetPipelinePinningTests`, `CustomPipelineEndToEndTests` |
| FR-PARSE-001, 002 | 3.7, 3.8, 5.4, 5.5 | `<Parser>Conformance` (per format), `CharsetTests` |
| FR-PARSE-010 | 5.2, 5.3 | `PdfLayoutParserConformance`, `PdfLayoutQualityTests` |
| FR-PARSE-011 | 3.8 | `PdfTextParserConformance`, `PdfTextThroughputBench` |
| FR-PARSE-012 | 3.8, 5.3 | `PdfPageRangeTests`, `HeaderFooterRemoverTests`, `ContentsPageRemoverTests`, `ReadingOrderResolverTests` |
| FR-PARSE-013, 014 | 5.6 | `VisionPdfParserConformance`, `DocumentIntelligenceParserConformance`, `RemoteParserConformance`, `DoclingServeParserConformance`, `IngestionReaderAdapterTests`, `ParserCatalogTests`, `AlternativeParserEndToEndTests` |
| FR-PARSE-020, 021, 023, 024 | 3.7 | `DocxParserTests`, `XlsxParserTests`, `HtmlParserTests`, `MarkdownParserTests` |
| FR-PARSE-022, 025 | 5.4 | `PptxParserTests`, `LegacyOfficeParserTests`, `EmailParserTests`, `EpubParserConformance` |
| FR-PARSE-026, 027, 030…032 | 5.5 | `ImageParserTests`, `AudioParserTests`, `VisionEnhancementStepTests`, `ThumbnailGeneratorTests`, `ImageEndpointsTests`, `FigureDescriptionEndToEndTests` |
| FR-PARSE-040 | 5.1 | `ParserHostProcessTests`, `WorkerSurvivesParserCrashTests` |
| FR-CHUNK-001…004 | 3.9 | `ChunkAssemblerTests`, `DelimiterSplitterTests`, `TokenChunkerProperties` |
| FR-CHUNK-005…008 | 5.7 | `ChildSplitterTests`, `TitleChunkerHierarchyTests`, `TitleChunkerGroupTests`, `HeadingDetectorTests`, `TitleChunkerGoldenTests`, `IndexerStageTests` |
| FR-CHUNK-010, 011 | 3.9, 3.11, 5.8 | `TokenChunkerGoldenTests`, `BuiltInPipelineResolverTests`, `TemplateGoldenTests`, `TableRowChunkerTests`, `QaChunkerTests`, `BuiltInPipelinesTests`, `TemplateEndToEndTests`, `TemplateCatalogTests` |
| FR-CHUNK-020, 021 | 3.9 | `ChunkIdFactoryTests`, `ChunkerConformanceTests` |
| FR-ENR-001, 002, 004…007 | 5.9 | `KeywordEnricherTests`, `QuestionEnricherTests`, `SummaryEnricherTests`, `MetadataEnricherTests`, `EnrichmentCacheTests`, `TransformerStageExecutorTests`, `EnrichmentCassetteTests`, `EnrichmentEndToEndTests` |
| FR-ENR-003 | 7.10 | `TagEnricherTests` |
| FR-IDX-001, 005 | 3.3, 3.12 | `PostgresSearchIndexConformance`, `IndexRecordMapperTests`, `IngestionEndToEndTests` |
| FR-IDX-002 | 5.9 | `EmbeddedFieldTests` |
| FR-IDX-003, 004 | 3.12, 2.3 | `ChunkEmbedderTests`, `BatchingEmbeddingGeneratorTests` |
| FR-IDX-006 | 3.4, 5.14 | `StandardTextAnalyzerTests`, `CjkTextAnalyzerTests`, `CjkAnalyzerConformance`, `PreAnalysisTests`, `CjkRetrievalTests` |
| FR-IDX-007 | 4.3 | `ScopeStepTests` |
| FR-CHK-001 | 3.13, 5.11, 5.12 | `ListChunksTests`, `ChunkViewerPageTests`, `DocumentCommandsTests`, `AvailabilityTests` (the availability filter) |
| FR-CHK-002, 006, 007 | 5.11, 5.12 | `OverrideLifecycleTests`, `IndexerOverrideTests`, `ParsedViewTests`, `PdfViewerTests`, `SourceViewerTests`, `ChunkViewerPageTests`, `JourneyJ2Tests` |
| FR-CHK-003…005 | 5.11 | `UpdateChunkTests`, `AddDeleteChunkTests`, `AvailabilityTests`, `ChunkOverrideApplierTests`, `OverrideLifecycleTests` |

### 1.5 Knowledge compilation and retrieval

| Requirement | WP | Proving tests |
|---|---|---|
| FR-KC-001…003, 020, 021, 023…025 | 7.3 | `TemplateGroupTests`, `CompilationSchedulerTests`, `DocumentAvailabilityTests`, `ArtifactStoreTests`, `CompilationStatusTests` |
| FR-KC-010…012 | 7.4 | `TreeCompilerTests`, `PageIndexCompilerTests`, `MindMapCompilerTests`, `CompilerGroundednessEval` |
| FR-KC-013, 014 | 7.5 | `GraphCompilerTests`, `EntityResolverTests`, `TimelineCompilerTests`, `DateNormalizerTests` |
| FR-KC-015, 016 | 7.6 | `WikiCompilerIncrementalTests`, `WikiPageWriterTests`, `SkillsCompilerTests` |
| FR-KC-022, 030 | 7.7 | `ArtifactEndpointsTests`, `NavigationServiceTests`, `SummaryRetrievalTests`, `ExpansionStepsTests` |
| FR-RET-001, 003, 004, 008, 011, 016, 017 | 4.3 | `RetrievalServiceTests`, `RecallStepTests`, `ThresholdAndPageStepTests`, `ScopeStepTests`, `GenerationGuardStepTests`, `HighlighterTests`, `DatasetCatalogTests`, `RetrievalOnPostgresTests` |
| FR-RET-002, 006, 009 | 4.2, 7.10 (query tags) | `HybridRankerTests`, `WeightedSumFusionTests`, `ReciprocalRankFusionTests`, `RankFeatureScorerTests`, `KeywordSimilarityTests`, `FusionAgreesWithTheKitTests`, `RankingProperties`, `QueryTagInferenceTests` |
| FR-RET-005, 010, 012…014 | 4.2 (rerank interface), 5.10 | `RerankInvokerTests`, `RerankRankingTests`, `MetadataFilterStepTests`, `MetadataConditionTranslatorTests`, `CrossLanguageStepTests`, `KeywordAnalysisStepTests`, `ParentExpansionStepTests`, `RetrievalSettingsTests`, `RetrievalFullPipelineTests`, `RetrievalOptionsTests` |
| FR-RET-007 | 4.1 | `LexicalQueryBuilderTests`, `TermWeighterTests`, `QueryAnalyzerGoldenTests`, `QueryNormalizerTests`, `SynonymProviderTests`, `PhraseBuilderTests`, `QueryAnalyzerProperties` |
| FR-RET-015 | 7.7 | `ExpansionStepsTests` |
| FR-RET-018 | 7.1 | `ChunkReaderTests`, `AgenticToolTests` |
| FR-RET-020 | 4.4 | `RetrievalEndpointTests`, `RetrievalTestPageTests`, `RetrieveCommandTests`, `RetrievalTestJourneyTests` |
| FR-RET-021, 022 | 7.11 | `EvaluationSetTests`, `EvaluationScoringTests`, `EvaluationPanelTests` |
| FR-RET-040 | 7.10 | `SqlStatementValidatorTests`, `SqlStatementInjectionTests`, `SqlAnswerUnitTests`, `SqlKnowledgeTests`, `SqlAnswerServiceTests` |
| FR-RET-041 | 6.8, 7.11 | `<WebSearch>Conformance`, `WebSearchChatTests` |
| FR-RET-050…054 | 7.1, 7.2 | `AgenticToolTests`, `RunScriptToolTests`, `AgenticToolsetBuilderTests`, `AgenticRetrievalToolConformance`, `AgenticRetrievalAgentTests`, `BudgetEnforcerTests`, `AgenticProgressProjectorTests`, `AgenticTemplateTests`, `AgenticEvaluation` |

### 1.6 Chat, search, agents, tools, memory

| Requirement | WP | Proving tests |
|---|---|---|
| FR-CHAT-001…005, 020 | 4.6, 4.8, 4.10 | `AssistantTests`, `AssistantCommandsTests`, `ListAssistantsTests`, `AssistantAvatarTests`, `CompletionServiceTests`, `VariableContextProviderTests`, `KnowledgeContextProviderTests`, `AssistantSettingsPanelTests`, `AssistantListPageTests`, `ChatJourneyTests` |
| FR-CHAT-006 | 5.10 | `MultiTurnRewriteStepTests` |
| FR-CHAT-007, 008 | 4.5, 4.8, 4.10 | `MarkerParserTests`, `SimilarityAttributorTests`, `CitationServiceTests`, `CitationProperties`, `CompletionCitationTests`, `CitationChipTests`, `ChatJourneyTests` |
| FR-CHAT-009, 010 | 4.8, 2.4, 4.10 | `CompletionServiceTests`, `CompletionEventProjectorTests`, `CompletionEndpointTests`, `KnowledgeFormatterTests`, `AgentFactoryTests`, `MessageFitterTests`, `ChatStoreTests`, `StreamingTextTests`, `ChatPageTests`, `ChatJourneyTests` |
| FR-CHAT-011 | 4.8, 7.2 | `CompletionServiceTests`, `AgenticRetrievalAgentTests` |
| FR-CHAT-012 | 7.11 | `WebSearchChatTests`, `ChatPageFeatureTests` |
| FR-CHAT-013, 019 | 6.14 | `AttachmentContextProviderTests`, `ChatAttachmentTests`, `PublicAssistantEndpointsTests`, `PublicChatPage` (web), `WidgetScriptTests` |
| FR-CHAT-014 | 4.7, 4.8, 4.10 | `ConversationTests`, `ConversationCommandsTests`, `ConversationTitleTests`, `ConversationTitleJobTests`, `CompletionServiceTests` (regenerate, edit and resend), `ChatPageTests`, `ChatJourneyTests` |
| FR-CHAT-015 | 4.7, 6.14 | `ConversationTests`, `ConversationCommandsTests`, `ConversationHistoryProviderTests`, `FeedbackExportTests` |
| FR-CHAT-016…018 | 7.11 | `SpeechEndpointsTests`, `RelatedQuestionsTests`, `ModelChoiceTests`, `ComparisonViewTests`, `ChatPageFeatureTests` |
| FR-CHAT-021 | 4.8, 4.10 | `CompletionEventProjectorTests` (the output sanitizer), `PromptInjectionBaselineTests`, `MarkdownViewTests`, `ChatStoreTests` |
| FR-SRCH-001…004 | 7.9 | `SearchAppTests`, `SearchServiceTests`, `SearchEndpointsTests`, `SearchPageTests` |
| FR-AGT-001 | 6.15 | `CanvasEditingTests`, `CanvasPerformanceTests`, `CanvasAccessibilityTests`, `CanvasStateTests`, `CanvasSerializerTests`, `FlowCanvasTests`, `NodePaletteTests`, `NodeConfigPanelTests` |
| FR-AGT-002 | 6.3, 6.17 | `CatalogTests`, `AgentCommandsTests`, `AgentTemplatesSeedTests`, `TemplateRegressionTests` |
| FR-AGT-003 | 6.1, 6.15 | `ReferenceValidatorTests`, `VariableStoreTests`, `ReferenceParserTests`, `ReferenceResolverTests`, `TemplateRendererTests`, `SecretHandlingTests`, `VariablePickerTests` |
| FR-AGT-004…007 | 6.3, 6.15 | `AgentTests`, `AgentCommandsTests`, `DraftTests`, `PublishTests`, `ImportExportTests`, `SharingTests`; the editor's `DraftSyncTests`, `ChecklistPanelTests`, `VersionsPanelTests` |
| FR-AGT-010, 013…015, 023, 026, 027 | 6.5 (6.1: conditions) | `ConditionEvaluatorTests`, `BeginNodeTests`, `MessageNodeTests`, `AwaitResponseNodeTests`, `SwitchNodeTests`, `TextNodeTests`, `VariableAssignerNodeTests`, `VariableAggregatorNodeTests`, `FlowIntegrationTests` |
| FR-AGT-011, 012, 016, 056 | 6.6 | `AgentNodeExecutorTests`, `RetrievalNodeTests`, `CategorizeNodeTests`, `LongSessionCompactionTests`, `CompactionSelectorTests`, `SubAgentBinderTests`, `AgentNodeCassetteTests` |
| FR-AGT-017…019 | 6.7, 8.10 | `IterationNodeTests`, `IterationExecutorTests`, `LoopNodeTests`, `ParallelNodeTests`, `ContainerGoldenGraphs` |
| FR-AGT-020 | 6.10 | `CodeNodeTests`, `ContainerSandboxConformance` |
| FR-AGT-021, 030 | 6.8 | `HttpRequestNodeTests`, `<Tool>Conformance` |
| FR-AGT-022, 024, 025, 028, 052 | 8.10 | `ExecuteSqlNodeTests`, `SqlQueryCheckTests`, `SqlToolConformance`, `DataOperationsNodeTests`, `ListOperationsNodeTests`, `DocumentGeneratorNodeTests`, `ScheduleTimeTests`, `ScheduleRunnerTests` |
| FR-AGT-029 | 7.8 | `MemoryNodesConformance`, `MemoryNodeTests` |
| FR-AGT-040…042, 046, 049, 050, 054 | 6.4 (6.2: run events), 6.16 | `StartRunTests`, `DebugNodeTests`, `RunEventProjectorAgentTests`, `CancelTests`, `SessionTests`, `RespondTests`, `TraceTests`, `AttachmentTests`, `RunObserveTests`; the web client's `RunPanelTests`, `TracePanelTests`, `TriggersPageTests`; `JourneyJ3Tests` |
| FR-AGT-043, 044, 048 | 6.2; 6.1 (the step limit) | `SuspendResumeTests`, `ResumeAcrossRestartTests`, `RecoveryIdempotencyTests`, `RunLimitTests`, `RunLimitCompletionTests`, `StepLimitTests`, `CompilerProperties`, `ChildRunCoordinatorTests`, `RunAdmissionTests`, `CheckpointEnvelopeTests`, `SuspendedRunScaleTests`, `DurableRunChaosTests` |
| FR-AGT-045 | 6.8, 6.2 | `ApprovalToolWrapperTests` |
| FR-AGT-047 | 6.1 | `ErrorPolicyExecutorTests`, `NodeErrorPolicyTests`, `CanvasCompilerRoutingTests` |
| FR-AGT-051, 053 | 6.11, 6.16 | `WebhookSecurityValidatorTests`, `WebhookEndpointTests`, `WebhookRotationTests`, `WebhookAbuseTests`, `PublicAgentEndpointsTests`; `EmbedDialogTests`, `PublicPagesTests` |
| FR-AGT-055 | 6.6, 8.10 | `SubAgentBinderTests`, `MultiAgentPresetTests` |
| FR-TOOL-001, 002, 004, 005 | 6.8, 6.16 | `ToolActivatorTests`, `<Tool>Conformance`, `SsrfToolSetTests`, `ToolResultPolicyTests`, `ToolLoopGuardTests`, `RetrievalToolTests`, `ToolNodeTests`; the tool credentials page's tests, `JourneyJ4Tests` |
| FR-TOOL-003 | Unscheduled | — |
| FR-TOOL-010, 011 | 6.9, 6.16 | `McpServerTests`, `McpToolProviderTests`, `McpConnectionPoolTests`, `McpImportExportTests`, `McpToolConformance`; `McpServersPageTests` |
| FR-TOOL-020…022 | 6.10, 8.11 | `SandboxEscapeTests`, `ContainerSandboxConformance`, `RemoteSandboxConformance`, `SandboxAdminTests`, `SandboxRequirementTests`, `CodeNodeTests`, `ExecutorSandboxConformance`, `ExecutorTests` |
| FR-TOOL-030 | 10.6 | `FileManagerSkillsSourceTests`, `SkillIndexerTests`, `SkillSearchTests`, `AgentNodeSkillsTests` |
| FR-MEM-001…009 | 7.8 | `MemoryTests`, `MemoryExtractionTests`, `ForgettingPolicyTests`, `MemorySearchTests`, `MemoryContextProviderTests`, `MemoryEndpointsTests`, `MemoryCrossSessionE2E` |

### 1.7 Data sources, channels, APIs, administration, extensibility, migration

| Requirement | WP | Proving tests |
|---|---|---|
| FR-CON-001, 002, 004, 006, 009 | 8.1 | `SyncJobHandlerTests`, `OAuthFlowServiceTests`, `FingerprintComparerTests`, `DataSourceEndpointsTests`, `DataSourceTests`, `LinkTests`, `ConnectorHttpTests`, `ConnectorKitSelfTests` (`TCK-CONNECTOR`) |
| FR-CON-003, 005, 007, 008 | 8.2 | `SyncSchedulerTests`, `PruneJobHandlerTests`, `RebuildTests`, `SyncLogTests`, `SyncIntegrationTests` |
| FR-CON-001…003, 007 (screens and CLI); journey J5 | 8.5 | `DataSourceDetailPageTests` (`DataSourcePages.test.tsx`), `DatasetDataSourcesSection.test.tsx`, `SourceCommandsTests`, `JourneyJ5Tests` |
| FR-CON-010 | 8.3, 8.4 | `<Connector>Conformance` (8.3: `S3CompatibleConformance`, `AzureBlobConformance`, `GoogleCloudStorageConformance`, `WebDavConformance`, `SitemapConformance`, `RssConformance`, `RestApiConformance`), `StorageConnectorTests`, `SitemapConnectorTests`, `RssConnectorTests`, `RestApiConnectorTests`; 8.4: `OneDriveConformance`, `GoogleDriveConformance`, `ConfluenceConformance`, `NotionConformance`, `GitHubConformance`, the five `…MappingTests` |
| FR-CON-011 | 10.2 | `DocumentAclMappingTests`, `AclFilterStepTests`, `AclIsolationSuite`, `PermissionSyncTests`, `GoogleDriveMappingTests`, `SearchIndexConformanceTests` (`TCK-SEARCH`), `ConnectorConformanceTests` (`TCK-CONNECTOR`) |
| FR-CH-001, 003…007 | 8.6 | `ChannelInboxTests`, `ChannelDispatcherTests`, `ChannelRuntimeServiceTests`, `ChannelWebhookEndpointTests`, `ChannelEndpointsTests`, `ChannelDomainTests`, `ChannelKitSelfTests` (`TCK-CHANNEL`), `ChannelPages.test.tsx` |
| FR-CH-002 | 8.7 | `TeamsConformance`, `SlackConformance`, `SlackSocketConformance`, `DiscordConformance`, `TelegramConformance`, `TelegramPollingConformance`, `WhatsAppConformance` (`TCK-CHANNEL`); `ChannelPlatformTests`; `<Channel>MappingTests` |
| FR-API-001 | 1.12 | `WebUsesPublicApiTests` |
| FR-API-002…006 | 1.11 | `OpenApiDocumentTests`, `ProblemDetailsMapperTests`, `ValidationFilterTests`, `CursorPaginationTests`, `IdempotencyFilterTests`, `ETagTests`, `EventStreamTests`, `OperationTrackerTests`; SSE: `CompletionEndpointTests`, `JourneyJ4Tests` |
| FR-API-010 | 4.9, 6.12 | `ChatCompletionsEndpointTests`, `ModelsEndpointTests`, `MarkerRewriterTests`, `OpenAIClientCompatibilityTests`, `AgentCompletionAdapterTests`, `RawModelCompletionTests`, `EmbeddingsEndpointTests`, `OpenAIClientAgentCompatibilityTests`, `JourneyJ4Tests` |
| FR-API-011, 021 | 10.6 | `ResponsesEndpointTests`, `ResponsesWriterTests`, `A2AAdapterTests`, `AgUiAdapterTests`, `DeclarativeInteropTests`, `SurfaceIsolationTests` |
| FR-API-012, 040 | 8.9 | `ExternalRetrievalTests`, `WebhookSubscriptionTests`, `WebhookEventCoverageTests`, `SyncRunEventTests`, `JourneyJ4Tests` |
| FR-API-020 | 8.8 | `McpServerTests`, `McpIsolationTests`, `McpSchemaTests` |
| FR-API-030, 031 | 1.12, 9.4 | `CommandTreeTests`, `CliEndToEndTests`, `CliCommandCoverageTests`, `CliJourneyTests`; .NET client: `ServerSentEventReaderTests`, `ClientAuthTests`, the drift check of `openapi-check` (`Compare-GeneratedClient`), `ClientConvenienceTests`, `QuickStartSampleTests`; TypeScript client: `ClientTests`, `StreamEventsTests`, `SchemaDriftTests`, `TypeScriptClientHelpersTests`; the packed npm package and the Python client: `GeneratedClientSmokeTests` (release tier), `JourneyJ4Tests` |
| FR-ADM-001…003, 005, 008 | 1.11, 9.2 | `SettingsTests`, `AuditLogTests`, `AdminEndpointsTests`, `SystemStatusServiceTests`, `RuntimeSettingsTests`, `PluginInventoryTests`, `DeadLetterTests`, `UsersPageTests`, `WorkspacesPageTests`, `AdminSettingsPageTests`, `PluginsPageTests`, `JobsPageTests`, `AuditPageTests`, `AdminGuardTests`, `StatusPageTests`, `JourneyJ7Tests`, `JourneyJ8Tests` |
| FR-ADM-004 | 6.10, 9.2 | `SandboxAdminTests`, `SandboxPageTests` |
| FR-ADM-006, 007, 012 | 9.3, 2.7 | `UsageDashboardTests`, `QuotaServiceTests`, `QuotaAdmissionTests`, `RetentionJobsTests`, `JourneyJ7Tests` |
| FR-ADM-009 | 9.8 | `TraceShapeTests`, `WorkspaceTraceExportTests` |
| FR-ADM-010, 011 | 9.12, 1.1, 9.7 | `RestoreDrillTests`, `UpgradeTests`, `SchemaGuardTests`, `SchemaVersionGuardTests`, `MigrationRunnerTests`, `SchemaWaitTests`, `KubernetesAssetsTests`, `JourneyJ7Tests` |
| FR-ADM-013 | 1.12, 9.11 | `LocalizationCompletenessTests`, `LanguageTests`, `LanguageShellTests`, `PseudoLocalizationTests`, `RtlLayoutTests`, `EmailTemplateTests`, `ProblemDetailsTests` |
| FR-EXT-001, 003 | 0.4, 0.7, 3.15, 5.13 | `FilterTests`, `SearchRequestTests`, `PublicApiTests`; conformance kits; `SearchIndexFallbackTests`, `QdrantSearchIndexWithoutOptionalCapabilitiesConformance` |
| FR-EXT-002, 005, 007 | 0.4, 0.5 | `PluginManifestTests` (contract version rule); `PluginHostTests`, `DynamicPluginLoaderTests`, `PortResolverTests` |
| FR-EXT-004 | 0.5, 0.7 | `TemplateTests`, kit self-tests, `JourneyJ4Tests` |
| FR-EXT-006 | 2.5, 5.6, 6.9, 6.10 | `CompatibleChatConformance`, `RemoteParserConformance`, `McpToolProviderTests`, `RemoteSandboxConformance` |
| FR-EXT-008 | 5.13, 9.6, 10.3 | `EndToEndOnQdrantTests`, `EvaluationOnQdrantTests`, `SearchMigrationTests`, `IndexRebuildTests`, `QdrantSearchIndexConformance`, `ProviderMatrixE2E`, `ElasticsearchSearchIndexConformance`, `OpenSearchSearchIndexConformance`, `ElasticsearchStoreTests`, `OpenSearchStoreTests`, `InMemoryVectorDataSearchIndexConformance`, `PostgresVectorDataSearchIndexConformance`, `AzureAISearchSearchIndexConformance` (against a service an owner names), `AzureSearchStoreTests`, `AzureTranslatorTests`, `MySqlMigrationRunnerTests`, `MySqlGuardCoverageTests`, `MySqlPersistenceTests`, `MySqlIsolationTests`, `MySqlModelTests`, `MySqlDialectTests` (the relational tier 2 on MySQL) |
| FR-EXT-009 | 3.15, 3.6, 6.2 | `WorkflowHostContractTests`, `InMemoryWorkflowHostConformance`, `InProcessWorkflowHostConformance`, `RunServiceHostBoundaryTests`, `PortResolverTests` |
| FR-EXT-010 | 6.18 (after the probe 3.14 and its re-run on Flowline 1.1.0), 6.17 | `PrismWorkflowHostConformance`, `PrismWorkflowStoreIsolationTests`, `PostgresInstanceStoreTests`, `PostgresEventStoreTests`, `PostgresApprovalStoreTests`, `PostgresExternalRequestStoreTests`, `PrismWorkflowMigrationTests`, `PrismWorkflowRoleGateTests`, `PrismWorkflowInstanceInterfaceTests`, `EndToEndOnPrismWorkflowTests` (a run found by its run id through Prism Workflow's instance interface), `JourneyJ3OnPrismWorkflowTests` |
| FR-MIG-001…003 | 10.5 | `MigrationAcceptanceTests`, `ImportExecutorTests`, `AgentDefinitionConverterTests`, `ExportReaderTests`, `ImportPlannerTests`, `ApiImportTargetTests` |

## 2. Non-functional requirements

| Requirement | WP | Proving tests or evidence |
|---|---|---|
| NFR-PERF-001 | 3.3, 4.3, 9.9 | `RetrievalLatencyBench`, `RetrievalLoadScenario` (`PrismRag.LoadTests`, `test-load`, `bench`), `SearchPerformanceTests` |
| NFR-PERF-002…004 | 4.8, 9.9 | `ChatOverheadBench`, `ChatLoadScenario` |
| NFR-PERF-005 | 9.9 | `ManagementApiLoadScenario` |
| NFR-PERF-010 | 3.8, 3.12, 9.9 | `PdfTextThroughputBench`, `IngestionThroughputBench` (`bench`) |
| NFR-PERF-011 | 5.3, 9.9 | `PdfLayoutThroughputBench` (`bench`, with the layout assets) |
| NFR-PERF-012 | 3.2 | `StreamingUploadMemoryTests` |
| NFR-PERF-013 | 2.3 | `RateLimitingChatClientTests`; the backlog against a rate-limited provider at system level is open (WP-9.9 deviations) |
| NFR-PERF-020 | 0.8, 6.15 | Spike report; `CanvasPerformanceTests`; the render-count probe of `FlowCanvasTests` |
| NFR-PERF-021 | 9.9, 9.12 | `WebInitialLoadTests` (the sign-in page over a 10 Mbit/s link emulated in Chromium: interactive within 5 s cold and 1.5 s warm) |
| NFR-PERF-022 | 5.12 | `ViewerPerformanceTests` |
| NFR-SCALE-001, 002, 004, 006, 008, 009 | 9.9, 9.10 | `HostKeyRingTests` (001: every replica reads what another sealed), `HorizontalScaleScenario` (001, 002), `RetrievalLoadScenario` with the corpus `postgres-scale` (004), `ConcurrentStreamsScenario` (006), `FairnessScenario` (008), `BurstScenario` (009) |
| NFR-SCALE-003, 005 | 10.4 | `ScaleSearchScenario` (003), `ScaleTenancyScenario` (005, with NFR-SCALE-008 and NFR-SEC-001 at 10,000 workspaces), `ScaleIngestionScenario` (sustained ingestion with autoscaled workers, NFR-SCALE-002); `ScaleCorpusTests`, `TenantPopulationTests`, `AutoscalePolicyTests` (`PrismRag.LoadTests`, `test-scale`); the results at a reduced scale in `docs/operate/scale-validation.md`; the runs at 100 million chunks are open (WP-10.4 deviations) |
| NFR-SCALE-007 | 6.2 | `SuspendedRunScaleTests` |
| NFR-AVAIL-001 | 9.9 | `SoakScenario` at the release profile: the 72-hour soak report |
| NFR-AVAIL-002, 003 | 1.4, 3.6, 6.2, 6.17, 9.9 | `WorkerKillTests`, `RunRecoveryTests`, `RecoveryIdempotencyTests`, `DurableRunChaosTests`, `PlatformChaosTests` (the chaos tier, `test-chaos`), `NatsQueueTests` (an event held by a host cut off the network goes to another host) |
| NFR-AVAIL-004, 007 | 9.9, 9.12 | `UpgradeTests`, `RestoreDrillTests`, `RollingUpgradeUnderLoadTests` (004), `JourneyJ7Tests` |
| NFR-AVAIL-005 | 0.10, 1.4, 3.6, 9.9 | `GracefulShutdownTests`, `JobWorkerTests` and `WorkerKillTests` (a job that fails from the stop is given back), `RunHandOverTests` (a stopping replica hands its runs over), `PlatformChaosTests` (a worker stopped) |
| NFR-AVAIL-006, 009 | 2.8, 1.4, 9.2, 9.9 | `ProviderHealthTrackerTests`, `LeaseReaperTests`, `DeadLetterTests` (with a payload that is not a job envelope), `DeadLetterSummaryTests`, `PlatformChaosTests` |
| NFR-AVAIL-008 | 0.10, 9.9 | `SkeletonTests`, `RelationalReadinessTests` (a database that does not answer makes the host not ready within two seconds), `DatabaseUnavailableTests` (a request while it does not answer ends with 503 within seconds), `DatabaseAvailabilityTests`, `PlatformChaosTests` (the database paused) |
| NFR-SEC-001 | 1.2, 1.10, 9.10 | `RowLevelSecurityTests`, `RlsCoverageTests`, `WorkspaceFilterTests`, `WorkspaceScopeTests`, `SeededViolationTests` (system scope in the request path), `IsolationSuiteTests` (sessions and keys), `SurfaceIsolationTests` (MCP tools, compatible APIs, public paths), `ScopeEnforcementTests`, `JourneyJ8Tests` |
| NFR-SEC-002 | 1.7, 1.9, 9.1 | `AuthEndpointsTests`, `ApiKeyAuthenticationTests`, `ExternalLoginTests` |
| NFR-SEC-003 | 1.10 | `AuthorizationMatrixTests`, `IsolationSuiteTests`, `EndpointSecurityTests`, `SkeletonHostTests` |
| NFR-SEC-004 | 1.6, 2.1 | `DataProtectionSecretStoreTests`, `SecretRedactorTests`, `ModelsSecretLeakTests`, `JourneyJ8Tests` |
| NFR-SEC-005 | 1.9, 9.10 | `ApiKeyAuthenticationTests`, `ApiKeyEndpointsTests`, `EmbedTokenTests`, `StolenDatabaseTests` |
| NFR-SEC-006, 015 | 1.7, 9.7, 9.10 | `AuthEndpointsTests`, `ComposeFilesTests`, `SecurityHeadersTests`, `HostCookieTests` |
| NFR-SEC-007 | 3.2, 9.10 | `MediaTypeSnifferTests`, `UploadAbuseTests` |
| NFR-SEC-008 | 4.10, 9.10 | `MarkdownViewTests` (the XSS fixture set), `SecurityHeadersTests` |
| NFR-SEC-009 | 4.8, 6.8, 9.10 | `PromptInjectionBaselineTests` (the fixture set), `PromptInjectionToolTests` |
| NFR-SEC-010 | 2.8, 6.8, 8.11, 9.10 | `SsrfGuardHandlerTests`, `SsrfToolSetTests`, `SsrfConnectorSetTests`, `SsrfWebhookTargetTests`, `SsrfFixtureTests` |
| NFR-SEC-011 | 6.10, 9.10 | `SandboxEscapeTests` (with the escape fixture set) |
| NFR-SEC-012 | 1.11, 9.10 | `RateLimitingTests`, `RateLimitHardeningTests` |
| NFR-SEC-013 | 0.2, 9.7, 9.10 | `scan` and `scan-history` targets, `ImageTests` |
| NFR-SEC-014 | 0.5, 9.10 | `DynamicPluginLoaderTests` (every file of the plugin's folder) |
| NFR-SEC-016 | 1.11, 10.7 | `AuditLogTests`, `AuditTrailTests`, `ComplianceScenarioTests` (the audit export of the compliance scenario verified by an independent verifier, and a tampered copy found) |
| NFR-SEC-017 | 9.10, 10.7 | Penetration test report (not yet performed; the evidence pack carries its state, `evidence-pack`) |
| NFR-PRIV-001, 006 | 9.10, 10.7 | `EgressInventoryTests`, `DataFlowInventoryTests` (the data-flow inventory generated from the plugin manifests and the options catalogue) |
| NFR-PRIV-002 | 2.3, 9.8 | `TelemetryShapeTests`, `TelemetryContentTests`, `JourneyJ8Tests` |
| NFR-PRIV-003 | 9.3, 10.7 | `DeletionCompletenessTests`, `ComplianceScenarioTests` |
| NFR-PRIV-004 | 9.3 | `WorkspaceExportTests` |
| NFR-PRIV-005 | 2.3, 9.10 | Redaction cases in `ChatClientPipelineOrderTests`; `RedactionTests` |
| NFR-OBS-001…005, 007 | 0.10, 9.8 | `SkeletonTests`, `TraceShapeTests`, `MetricsInventoryTests`, `TelemetryContentTests`, `TelemetryProcessorsTests`, `ObservabilityAssetsTests`, `JourneyJ7Tests` |
| NFR-OBS-006 | 3.10, 6.4 | `IngestionLogTests`, `TraceTests` |
| NFR-QUAL-001…006, 008 | 4.11 | `RetrievalMetricsTests`, `AnswerEvaluatorsTests`, `BaselineComparerTests`, `EvaluationRunnerTests`; the MVP and full suites under `tests/eval` with the `BaselineComparer` gate (`./build.ps1 test-eval`, the `pr-eval` job) |
| NFR-QUAL-007 | 5.2, 5.3 | `LayoutAnalyzerGoldenTests`, `PdfLayoutQualityTests` |
| NFR-QUAL-009 | 7.2 | `AgenticEvaluation` |
| NFR-MNT-001…003, 007…009 | 0.2 | `coverage-gate` after `coverage` (001…003), `verify` (analyzers with warnings as errors, nullable references and formatting, 007), `api-check` and `openapi-check` (008), the durations of `test-unit` and `ci-pr` (009) |
| NFR-MNT-004 | 0.2 | `mutation` target on core projects |
| NFR-MNT-005 | 0.7 | `test-conformance` (the conformance kit of every shipped plugin) and the nightly matrix |
| NFR-MNT-006 | 0.10 | `ModuleBoundaryTests`, `LayeringTests`, `SeededViolationTests` |
| NFR-MNT-010 | 0.2, 9.12 | `QuarantineTests` (every quarantined test names its defect and the day it was quarantined; none is older than five working days at a release, `release-check`) |
| NFR-MNT-011 | 9.12 | `OptionsDocumentationTests` |
| NFR-PORT-001 | 0.1, 9.7 | `ImageTests` (the images of linux-x64 and linux-arm64 built and started), `ci-pr` on the Linux runner and on Windows; development on macOS is not checked by a runner |
| NFR-PORT-002, 009 | 4.12 | `ComposeMinimalSmokeTests`, `StartupTimeTests` |
| NFR-PORT-003 | 5.14, 8.11 | `ComposeStandardSmokeTests`, `ComposeStandardFullSmokeTests`, `ProxyHeadersTests`, `R4LoadScenario` |
| NFR-PORT-004, 005 | 9.7, 9.12 | `KubernetesAssetsTests`, `ComposeFilesTests`, `KubernetesManifestTests`, `OptionsCatalogueTests`, `OptionsDocumentationTests`, `JourneyJ7Tests` |
| NFR-PORT-006 | 9.6, 10.3 | `S3BlobStoreConformance`, `AzureBlobStoreConformance`, `GcsBlobStoreConformance`, `S3BlobStoreTests`, `AzureBlobStoreTests`, `GcsBlobStoreTests`, `StorageMigrationTests`, `StorageCommandTests`, `RedisLeaseConformance`, `RedisCacheTests`, `QueryEmbeddingCacheTests`, `NatsJobQueueConformance`, `NatsEventBusConformance`, `RabbitMqJobQueueConformance`, `RabbitMqEventBusConformance`, `ServiceBusJobQueueConformance`, `ServiceBusEventBusConformance`, `NatsQueueTests`, `RabbitMqQueueTests`, `ServiceBusQueueTests`, `ProviderMatrixE2E`, `AzureKeyVaultSecretStoreConformance`, `VaultSecretStoreConformance`, `AwsSecretStoreConformance`, `AzureKeyVaultStoreTests`, `AwsStoreTests`, `AzureAISearchSearchIndexConformance`, `AzureSearchStoreTests` |
| NFR-PORT-007 | 5.2, 9.7 | `ModelPackLoaderTests`, `AirGappedDeploymentTests` |
| NFR-PORT-008 | 4.12, 9.7 | `ComposeMinimalSmokeTests`, `ImageTests`, `KubernetesManifestTests` |
| NFR-UX-001…007 | 1.12, 4.10, 9.11 (and each UI work package) | `ShellJourneyTests` (axe on each page of the shell), `ChatJourneyTests` (axe on the chat page in both themes), `AccessibilityAuditTests` (the top 20 screens in both themes, J1 and J3 by keyboard), `PseudoLocalizationTests`, `RtlLayoutTests`, `ResponsiveTests`, `BrowserMatrixTests` (nightly), `ErrorStateTests` (NFR-UX-005), `LanguageShellTests`, per-page audits |
| NFR-COMP-001 | 9.12 | `ApiDeprecationTests`, `openapi-check` |
| NFR-COMP-002 | 6.3, 9.12 | `ImportExportTests`, `CanvasImportCompatibilityTests` |
| NFR-COMP-003 | 6.2, 9.12 | `CheckpointEnvelopeTests`, `CheckpointEnvelopeCompatibilityTests`, `UpgradeTests`, `JourneyJ7Tests` |
| NFR-COMP-004 | 9.11 | `BrowserMatrixTests` |
| NFR-COMP-005 | 5.13, 9.12 | `SearchMigrationTests`, `CollectionLifecycleTests`, `UpgradeTests` |

## 3. Reference behaviour map

Where a work package says "reference behaviour", these are the corresponding areas of the reference implementation's repository (paths relative to its root). They are consulted to confirm expected behaviour and defaults; Prism-RAG is implemented to this plan's specification, and no code is copied.

| Prism-RAG area | Work packages | Reference area |
|---|---|---|
| Query analysis, term weighting, synonyms | 4.1 | `internal/service/nlp/` (query builder, term weighting, synonym handling) |
| Hybrid recall, ranking, rank features | 4.2, 4.3, 5.10 | `internal/service/nlp/` (retrieval, reranking) |
| Citation attribution | 4.5 | `internal/service/citation.go` |
| Chat completion pipeline | 4.8 | `internal/service/` (chat pipeline and completion files) |
| Search store behaviour and query model | 3.3, 5.13, 10.3 | `internal/engine/` (store implementations and shared types) |
| Pipeline execution and stage hand-off | 3.10–3.12 | `internal/ingestion/pipeline/`, `internal/ingestion/task/` |
| Chunking strategies and templates | 3.9, 5.7, 5.8 | `internal/ingestion/component/chunker/`, `internal/parser/chunk/` |
| Format parsers | 3.7, 5.4, 5.5 | `internal/parser/parser/` |
| Layout-aware PDF parsing | 5.2, 5.3 | The native document-understanding packages under `internal/` (PDF layout, OCR, table structure) |
| Enrichment (keywords, questions, tags, metadata) | 5.9, 7.10 | `internal/ingestion/component/` (extractor components) |
| Knowledge compilation | 7.3–7.7 | `internal/ingestion/knowledge_compile/`, `internal/ingestion/component/knowledge_compiler/` |
| Agentic retrieval template and tools | 7.1, 7.2 | `conf/agentic_rag.yaml`, `internal/agentic_rag/` |
| Canvas format, compilation and runtime | 6.1–6.7 | `internal/agent/canvas/`, `internal/agent/runtime/`, `internal/agent/component/` |
| Agent and graph runtime (replaced by Agent Framework) | 3.5, 3.6, 6.1, 6.2 | `internal/harness/` — consulted for semantics only |
| Tools | 6.8 | `internal/agent/tool/` |
| Sandbox | 6.10 | `internal/agent/sandbox/` |
| MCP | 6.9, 8.8 | `internal/mcp/` |
| Model providers | 2.5, 2.6, 9.5 | `internal/entity/models/`, `conf/` model catalogues |
| Memory | 7.8 | `internal/service/` (memory files) |
| Connectors and sync | 8.1–8.4 | `internal/syncer/`, `internal/syncer/connector/` |
| Channels | 8.6, 8.7 | `internal/channels/` |
| Permissions | 1.10, 9.1 | `internal/permission/` |
| User-facing behaviour and defaults | all | `docs/guides/`, `docs/references/` |

## 4. Coverage of the plan

| Check | Rule | Enforced by |
|---|---|---|
| Every P0 requirement has a row with an existing test | Before R1 | `release-check` |
| Every P1 requirement has a row with an existing test | Before R3 | `release-check` |
| Every P2 requirement has a row with an existing test | Before R4 | `release-check` |
| Every work package is referenced by at least one requirement or is marked as enabling (Phase 0, spikes) | Always | `release-check` |
| Every test named here exists in the solution | Always | `TraceabilityTests` |
| Every test the controls mapping of the compliance evidence pack links exists in the compiled test assemblies, and every store, destination and endpoint setting is in the data-flow inventory | Always | `EvidencePackBuildTests`, `DataFlowInventoryTests` (WP-10.7) |
