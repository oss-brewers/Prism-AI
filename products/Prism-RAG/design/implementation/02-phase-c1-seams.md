# Phase C1 — Seams

**Goal:** the knowledge side depends on interfaces of its own, and not on the modules that leave. Everything that leaves still exists at the end of this phase, and still works: each seam has the old code behind it first. That is what lets every later removal be proven instead of hoped.

**Work packages:** 8 · **Engineer-weeks:** 9 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| C1.1 | The caller: a knowledge context in place of the workspace context | L | C0.7 |
| C1.2 | The model resolver in the abstractions | M | C0.7 |
| C1.3 | Platform services behind interfaces; the infrastructure stands alone | M | C1.1, C1.2 |
| C1.4 | The stage runner | L | C0.3, C1.2 |
| C1.5 | The answer service | M | C0.3, C1.2 |
| C1.6 | The toolset and the citation registry in the Retrieval module | M | C0.3 |
| C1.7 | The Templates module, with the skill index | S | C1.1 |
| C1.8 | Connectors and Compilation without agent abstractions | S | C1.6 |

**Exit:** milestone *Independent knowledge*. The first four lists of `TargetRules` are empty. `test-parity` passes on the new code paths. No module has moved.

---

### C1.1 — The caller: a knowledge context in place of the workspace context

**Requirements:** RAG-ACC-1, RAG-ACC-2 (the seam) · **From:** K1.4, first part · **Depends on:** C0.7 · **Size:** L

| | |
|---|---|
| Starts from | `Modules/Identity/PrismRag.Identity.Contracts/WorkspaceContext.cs` (`IWorkspaceContext`), `Permissions.cs` (`IPermissionService`), `Grants.cs`; the 24 files of the knowledge modules and the infrastructure that use them; `BuildingBlocks/PrismRag.Infrastructure/Tenancy/WorkspaceScope.cs`, `WorkspaceResolutionMiddleware.cs`, `WorkspaceData.cs`; `Infrastructure/Api/EndpointSecurity.cs` (`RequirePermission`) |
| Code | In `PrismRag.Abstractions/Access`: `KnowledgePrincipal`, `PrincipalKind`, `IKnowledgeContext`, `KnowledgeScope`, `ResourceRef`; in `Abstractions/Hosting`: `IPrincipalAccessor`, `IKnowledgeAuthorizer`, `IPrincipalDirectory` (L01, sections 1 and 6). The tenant stays a `WorkspaceId` for now: `KnowledgePrincipal.Tenant` is typed by an alias that C6.1 changes. An adapter in the Identity module, `IdentityKnowledgeBridge`, implements `IPrincipalAccessor`, `IKnowledgeAuthorizer` and `IPrincipalDirectory` over the existing workspace context, permission service, grants and directory, mapping the platform's roles to the actions of L09, section 3. The six knowledge modules, their endpoints and `PrismRag.Infrastructure` switch from `IWorkspaceContext` and `IPermissionService` to `IKnowledgeContext` and `IKnowledgeAuthorizer`. `IShareable` and `SharingScope` move to `PrismRag.Abstractions/Access`. Entities keep `OwnerUserId` until C6.1 |
| Tests | `KnowledgeScopeTests`: nested scopes; the system scope; no scope throws · `IdentityBridgeTests`: for each role and grant of the platform, the bridge allows exactly what the permission service allowed, over the matrix of the existing authorisation tests · the existing suites of the six knowledge modules and `PrismRag.Security.Tests`, unchanged in what they assert |
| Verify | `test-unit`, `test-component`, `test-security`, `arch` |
| Done when | No knowledge module or kept plugin has a `using` of `PrismRag.Identity.Contracts`. The security suite passes unchanged. The list of the third target rule has lost its Identity entries |

### C1.2 — The model resolver in the abstractions

**Requirements:** RAG-HST-1 (the seam) · **From:** K2.1, first part · **Depends on:** C0.7 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Models/PrismRag.Models.Contracts/ModelResolution.cs` (`IModelResolver`), `ModelReferences.cs`, `TokenCounting.cs`; `BuildingBlocks/PrismRag.Abstractions/Models/Models.cs`, `ModelCapabilities.cs`; the 20 files of the knowledge modules and plugins that use the resolver; `Infrastructure/Text/TokenBudgeting.cs`, `TokenCounters.cs` |
| Code | `IModelResolver`, `ModelUse`, `ModelLane`, `ModelTargets`, `ModelFacts` and the token-counter interfaces move to `PrismRag.Abstractions/Models`, in the shape of L01, section 5: every call takes a `ModelUse` with a feature, and a target as a string. Call sites are changed to state their feature (`ingestion.enrich.<enricher>`, `ingestion.embed`, `retrieval.rewrite`, `retrieval.expand`, `retrieval.filter`, `retrieval.rerank`, `retrieval.sql`, `compilation.<kind>`, `memory.extract`) and their lane. The Models module implements the moved interface with its existing resolver, through an adapter that accepts both the platform's three-part reference and a model target. `EnrichmentContext` and `CompilationContext` carry `ModelTargets` in place of a reference string |
| Tests | `ModelUseTests`: every call site of the knowledge modules states a feature from the committed list `ModelFeatures.All`, held by a Roslyn test over the sources · the existing suites of the modules and of `PrismRag.Models.Tests`, green |
| Verify | `test-unit`, `test-component`, `arch` |
| Done when | No knowledge module or kept plugin references `PrismRag.Models.Contracts`. Each model call of the knowledge side names its feature and lane |

### C1.3 — Platform services behind interfaces; the infrastructure stands alone

**Requirements:** RAG-HST-3, RAG-OPS-1 (the seams) · **From:** K1.5, first part · **Depends on:** C1.1, C1.2 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Platform/PrismRag.Platform.Contracts/Audit.cs` (`IAuditLog`), `Quotas.cs` (`IQuotaService`, `IQuotaMeasure`), `Settings.cs` (`ISettings`), `Operations.cs` (`IOperationTracker`), `DataLifecycle.cs` (`IWorkspaceDataEraser`, `IWorkspaceExportContributor`, `IDeletionProbe`); the fourteen infrastructure files of document 00, section 1 |
| Code | In `PrismRag.Abstractions/Hosting`: `IKnowledgeAuditSink` and `KnowledgeAuditRecord`. In `PrismRag.Abstractions/Operations`: `ITenantLimits` (check and measure), `ISettings`, `IOperationTracker`, and the lifecycle interfaces, moved from the Platform contracts with their members. The Platform module implements them as it does today; its audit log is wrapped by `PlatformAuditSink : IKnowledgeAuditSink`. Knowledge modules write audit records through an `Auditor` helper over the sink (L09, section 8). `PrismRag.Infrastructure` loses its three project references: `Api/QuotaAdmission.cs` uses `ITenantLimits`; `Api/RegistrationSetting.cs` moves to the Identity module; `Sandbox/SandboxAccess.cs` moves to `PrismRag.AI`, which still exists; the workspace middleware moves to the Identity module, and a neutral `PrincipalMiddleware` over `IPrincipalAccessor` takes its place in the pipeline |
| Tests | `AuditSinkTests`: each audited action of a knowledge module reaches the sink once, in the suite's shape · `InfrastructureIndependenceTests` (architecture): no reference from `PrismRag.Infrastructure` to a module's contracts · existing suites green |
| Verify | `test-unit`, `test-component`, `arch` |
| Done when | The third and fourth target rules have empty lists. `PrismRag.Infrastructure.csproj` references `PrismRag.Abstractions` only, of the solution's projects |

### C1.4 — The stage runner

**Requirements:** RAG-ING-1 to RAG-ING-4, RAG-ING-6 · **From:** K3.1 · **Depends on:** C0.3, C1.2 · **Size:** L

| | |
|---|---|
| Starts from | `Modules/Ingestion/PrismRag.Ingestion/Pipeline/PipelineNodes.cs` (515 lines), `Enrichment.cs`, `Compiling.cs`, `ImageSteps.cs`, `StageResults.cs` (`StageResultStore`, `BuiltInPipelineResolver`); `Application/IngestionWorker.cs`, `IngestionService.cs`; `Indexing/Indexing.cs`, `ChunkIndexer.cs`; `Domain/EffectiveConfiguration.cs`; `BuildingBlocks/PrismRag.AI/Runs/WorkflowRunService.cs` |
| Code | In `Ingestion/Stages/`: `IIngestionStage`, `StageRunner`, `StageOrder` and the stage registry; one stage class for each of `begin`, `parse`, `chunk`, `enrich`, `compile`, `index`, each taking the body of the pipeline node it replaces and nested beside its node factory until C3.2, with `StageNodeExecutor` running it for the workflow engine. `embed` stays in the indexer until C4.4 (deviation of 2026-12-26). Stage keys as L05, section 2, with the same ingredients as today for `parse` and `chunk`, so that existing stage results are found. For now the stage order and settings come from the built-in canvas that `BuiltInPipelineResolver` fills from the dataset's `ParsingMode`, which C4.4 replaces. `IngestionWorker` runs `StageRunner` in place of `IWorkflowRunService`, behind the setting `Prism:Rag:Ingestion:Engine` (`stages` or `workflow`), which defaults to `stages` once this package's tests pass. `ingestion_stage_runs` gains `stage_key` and the status `skipped`; `ingestion_runs.workflow_run_id` stays until C3.6. Custom canvas pipelines (`pipeline_ref` of a `pipeline_versions` row) keep running on the workflow engine until C4.4, whatever the setting says |
| Tests | `StageRunnerTests`: stages run in order; a stage with a stored result is skipped; a transient failure is retried then redelivered; a permanent one fails the run with its stage; cancellation abandons the generation · `ResumeTests`: a run killed after each stage in turn resumes at the next and repeats no model call (counted on the scripted model) · `StageKeyTests`: a stage result written by the workflow engine is found by the runner · `Parity.Tests`, class (a), unchanged until C3.2 points it at the stages · the existing `PrismRag.Ingestion.Tests` on both engines · `tests/PrismRag.E2E.Tests` ingestion cases |
| Verify | `test-unit`, `test-component`, `test-integration`, `test-chaos`, `test-parity`, `test-eval` |
| Done when | With the engine `stages`, every ingestion suite and the parity class pass, and no type of `PrismRag.AI` is on the call stack of a built-in pipeline's run (asserted in `ResumeTests` by a stack check) |

### C1.5 — The answer service

**Requirements:** RAG-ANS-1 to RAG-ANS-4, RAG-ANS-7, RAG-ANS-8 (the service) · **From:** K5.2, first part · **Depends on:** C0.3, C1.2 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Conversations/PrismRag.Conversations/Completions/CompletionService.cs` (668 lines): the short-circuit, the budget, source formatting, generation, the citation call; `Modules/Retrieval/PrismRag.Retrieval/Citations/Citations.cs` |
| Code | In the Retrieval module: `IAnswerService`, `AnswerRequest`, `AnswerEvent` and its cases (L01, section 4.2), and `AnswerService` (L08, section 8), written from the completion service's steps 2 to 7, with a chat client from `IModelResolver` and the feature `answers.generate`, and no agent. The marker buffer. No route yet: C5.2 adds it. `CompletionService` is left as it is: it leaves with the Conversations module in C3.3, and Prism AI Studio's assistants then call the answer route (deviation of 2026-12-26) |
| Tests | `AnswerServiceTests`: empty retrieval with and without `emptyResponse`; the budget's arithmetic at three window sizes; sources that do not fit are left out in rank order; markers are never streamed · `Parity.Tests`, class (c): for the 20 recorded turns, the citations and the final text equal the recording, through `IAnswerService` directly, for the 19 knowledge turns (the agentic turn is an agent's) · the existing `PrismRag.Conversations.Tests` |
| Verify | `test-unit`, `test-component`, `test-parity`, `test-eval` |
| Done when | The answer service gives the recorded citations and final text for every knowledge turn of parity class (c), and its tests pass |

### C1.6 — The toolset and the citation registry in the Retrieval module

**Requirements:** RAG-RET-13 (the operations) · **From:** K1.1 and K5.6, first parts · **Depends on:** C0.3 · **Size:** M

| | |
|---|---|
| Starts from | `Plugins/Tools/PrismRag.Plugins.Tools.Retrieval/AgenticTools.cs` (477 lines), `NavigationTools.cs`, `RetrievalTool.cs`, `AgenticToolset.cs`; `BuildingBlocks/PrismRag.AI/Agents/Citations.cs` (the registry of handles), `AgenticRetrieval.cs`, `AgenticToolsets.cs`, `AgenticHandles.cs`; `Modules/Retrieval/PrismRag.Retrieval/Reading/ChunkReader.cs` |
| Code | In the Retrieval module: `IRetrievalToolset`, with one method for each of `grep_chunks`, `search_keyword_chunks`, `search_semantic_chunks`, `read_chunks`, `search_metadata`, `navigate_tree`, `navigate_structure`; each holds the logic that was in the tool plugin, over `IChunkReader` and `INavigationService`, and returns data, not text for a model. `PassageRefs`: the signed, expiring handle of L08, section 7, in place of the in-run registry of `Citations.cs`; the registry's lookup moves here. The tool plugin becomes a thin shell that formats the toolset's results for a model, so that the agent runtime still in `PrismRag.AI` keeps working until it leaves. `think`, the to-do provider and `run_script` stay in `PrismRag.AI` |
| Tests | `RetrievalToolsetTests`: each operation's limits and shapes; the access filter on each · `PassageRefTests`: a ref resolves; an expired, forged or foreign one is refused · `Parity.Tests`, class (d): each tool's output for the recorded calls equals the recording through the shell · the existing `PrismRag.Plugins.Tools.Tests` and the agentic cases of `PrismRag.AI.Tests` |
| Verify | `test-unit`, `test-component`, `test-security`, `test-parity` |
| Done when | No kept project references `PrismRag.AI`: the first target rule's list is empty. The tool plugin holds formatting only |

### C1.7 — The Templates module, with the skill index

**Requirements:** RAG-SKL-1, RAG-SKL-2 (as they are today) · **From:** K4.4, first part · **Depends on:** C1.1 · **Size:** S

| | |
|---|---|
| Starts from | `Modules/Agents/PrismRag.Agents/Application/SkillSpaces.cs` (473 lines), `Domain/SkillSpaces.cs`, `Endpoints/SkillSpaceEndpoints.cs`; the tables `skill_spaces`, `skills`; `BuildingBlocks/PrismRag.AI/Skills/FileManagerSkills.cs` (`ISkillSpaceReader`) |
| Code | Two new projects, `Modules/Templates/PrismRag.Templates` and `.Contracts`, registered in the hosts and in the architecture tests' module graph. The skill space aggregate, its indexing, its tables and its endpoints move into it unchanged, with a migration that moves the tables' ownership to the module's context. The Agents module reads skills through the Templates contracts, and still implements `ISkillSpaceReader` for the skills provider in `PrismRag.AI` |
| Tests | The skill space tests, moved from `PrismRag.Agents.Tests` to a new `PrismRag.Templates.Tests` · `ModuleGraphTests` with the new module |
| Verify | `test-unit`, `test-component`, `arch` |
| Done when | Skill spaces work as before, from the Templates module |

### C1.8 — Connectors and Compilation without agent abstractions

**Requirements:** RAG-PLT-1 (part) · **From:** K1.1, part · **Depends on:** C1.6 · **Size:** S

| | |
|---|---|
| Starts from | `PrismRag.Abstractions.Agents/JsonSchemaChecker.cs`, which is all that the knowledge side uses of that project: in `Modules/Connectors/PrismRag.Connectors/Application/DataSources.cs` (a connector's settings against its schema) and `Modules/Compilation/PrismRag.Compilation/Domain/Compilation.cs` (a compiler's settings). The project references from `PrismRag.Compilation` and `PrismRag.Connectors` to `PrismRag.Abstractions.Agents` |
| Code | `JsonSchemaChecker` moves to `PrismRag.Abstractions/Common`, beside `JsonSchemaDocument`, which is there already. Template validation and the function port will use it too. The two project references are removed |
| Tests | `JsonSchemaCheckerTests`, moved with the type · existing suites |
| Verify | `test-unit`, `arch` |
| Done when | The second target rule's list is empty. Of the knowledge side, only the Ingestion module's canvas pipelines for custom pipelines still reach Agent Framework types, and only through the setting of C1.4 |
