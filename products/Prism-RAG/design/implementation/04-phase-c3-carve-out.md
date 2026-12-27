# Phase C3 — The Carve-out

**Goal:** everything that is not knowledge leaves the solution: to Prism AI Studio where it is experience, and deleted where another component has its successor. After the seams of C1, each package here removes code that nothing of the knowledge side refers to.

**Work packages:** 7 · **Engineer-weeks:** 8.5 · **Needs:** `STU-T0`, the receiving projects in `products/Prism-Studio`

| WP | Title | Size | Depends on |
|---|---|---|---|
| C3.1 | The web client moves | M | C1; `STU-T0` |
| C3.2 | The canvas and its nodes move; custom pipelines end | M | C1.4, C1.6, C1.8 |
| C3.3 | The modules Agents, Conversations and Channels move | L | C3.2, C1.5, C1.7 |
| C3.4 | Identity leaves; the Access module arrives | L | C3.3, C1.1 |
| C3.5 | The Platform module is reduced | M | C3.4, C1.3 |
| C3.6 | The run host, the sandbox, the adapters and what is left of `PrismRag.AI` are deleted | M | C3.3, C2.3 |
| C3.7 | The solution equals the design | S | C3.1 to C3.6 |

**Exit:** milestone *A backend*. Nine modules. No reference to Microsoft Agent Framework. The integration, evaluation and parity suites pass. The branch is merged to `master`.

Each package follows document 00, section 8: the move in a commit of its own, then what the move breaks. A package here is done when Prism-RAG is green; making the moved code work in Studio is [Studio's plan](../../../../design/Prism-Studio/implementation/README.md): its work packages T4.1, T4.8, T5.1, T5.7, T7.1 and T7.5, and its phases T8 and T9. A Studio package that receives a move works on this plan's branch until the milestone merges it (Studio's document 00, section 8).

---

### C3.1 — The web client moves

**Requirements:** RAG-ORG-2 · **From:** K1.3 · **Depends on:** C1; `STU-T0` · **Size:** M

| | |
|---|---|
| Starts from | `Web/prismrag-web` (202 source files); `Clients/prismrag-client-ts`; `Hosts/PrismRag.Api/StaticClient.cs`; the root `package.json`, `eslint.config.js`, `tsconfig.base.json`; the build targets `web-lint`, `web-test`, `web-build`, `web-client-check`, `test-ui`; `openapi/v1.json` |
| Code | `Web/prismrag-web` deleted: Prism AI Studio's web client is built new (the owner's decision of 2026-12-25), and the platform's remains at the tag `prism-rag-platform-fixed-point`. The TypeScript client stays, and is regenerated in C6.6. `StaticClient.cs` and the static-file middleware removed from the API host. The targets `web-build` and `test-ui` removed from `build.ps1`; `web-lint`, `web-test` and `web-client-check` check the TypeScript client alone. The web workspace removed from the root `package.json`, the client's lint rules from `eslint.config.js` and `build/eslint`, and the web client's paths from `build/coverage-thresholds.json`. The bundle-size budget, the canvas spike and the browser journeys (`tests/PrismRag.UI.E2E`) go with the client. `tests/PrismRag.E2E.Tests` has no browser case |
| Tests | `ApiHostTests`: the host serves no file and answers `404` for `/` · existing API suites |
| Verify | `ci-pr`; `test-integration` |
| Done when | No file of the solution is TypeScript but the generated client. The API host serves only API routes, the MCP endpoint and health |

### C3.2 — The canvas and its nodes move; custom pipelines end

**Requirements:** RAG-ORG-2, RAG-PLT-1 · **From:** K1.1 · **Depends on:** C1.4, C1.6, C1.8 · **Size:** M

| | |
|---|---|
| Starts from | `BuildingBlocks/PrismRag.AI/Canvas/*` (19 files, 5,050 lines); `Plugins/Nodes/PrismRag.Plugins.Nodes`; `PrismRag.Abstractions.Agents/WorkflowNodes.cs`, `NodeActivation.cs`, `Tools.cs`, `PluginBuilderAgentExtensions.cs`; `Modules/Ingestion/.../Pipeline/*`, `Application/Pipelines.cs`, `PipelineTests.cs`, `Domain/Pipelines.cs`, `Endpoints/PipelineEndpoints.cs`; the tables `pipelines`, `pipeline_versions`; `tests/PrismRag.Plugins.Nodes.Tests`, the canvas tests of `tests/PrismRag.AI.Tests` |
| Code | The canvas, the node pack, the node and tool contracts and their tests moved to Studio, into each destination's `Received/` folder: their source files, not their project, lock or public-API files, since Studio's architecture tests require every project of its tree to be in its solution. In the Ingestion module: the setting `Prism:Rag:Ingestion:Engine`, the workflow path, `PipelineDefinitionSource` and the projector of workflow events deleted; `Pipeline/*` moved to `Stages/`, the stages lifted out of their node factories, which are deleted with `StageNodeExecutor`; `Pipelines.cs`, `PipelineTests.cs`, the pipeline aggregate and its endpoints deleted. The stages of a dataset are `BuiltInStagePlan`: Begin, the parser, the template's chunker, the transformer and the indexer, their settings filled from the parsing mode as the canvas's resolver filled its nodes. `ParsingMode.PipelineVersionId` and the dataset requests' field are removed; the Knowledge module's migration `BuiltInPipelinesOnly` unpins each dataset that named a version and logs it, and the Ingestion module's `DropPipelines` drops `pipelines` and `pipeline_versions` (schema 1.21). The thirteen embedded pipeline documents are kept as test fixtures only, in `tests/fixtures/pipelines`, until C4.4 replaces them with templates. `IPipelineVersionDirectory` is removed from the Knowledge contracts. The project reference from `PrismRag.Ingestion` to `PrismRag.AI` is removed |
| Tests | `Parity.Tests`, class (a), on the stage runner alone (the module's own stages, through internal access) · the ingestion suites without the pipeline cases, on the stage runner · `NoCanvasTests` (architecture): no type named `Canvas*` in the solution, which holds once C3.6 has run, since the Agents module and the agent runtime use the canvas until they leave |
| Verify | `ci-pr`; `test-component`; `test-integration`; `test-parity`; `arch` |
| Done when | The Ingestion module references no Agent Framework type, directly or through a project. `PrismRag.AI` holds `Agents/`, `Context/`, `Conversations/`, `Runs/` and `Skills/` only |

### C3.3 — The modules Agents, Conversations and Channels move

**Requirements:** RAG-ORG-2 · **From:** K1.2 · **Depends on:** C3.2, C1.5, C1.7 · **Size:** L

| | |
|---|---|
| Starts from | `Modules/Agents`, `Modules/Conversations`, `Modules/Channels` with their contracts and tests; `Plugins/Channels`; `Plugins/Tools` other than the retrieval shell; `Hosts/PrismRag.Api/OpenAICompat/*`; what remains of `Modules/Models` after C2.3; `BuildingBlocks/PrismRag.AI/Agents`, `Context`, `Conversations`, `Skills`; `PrismRag.Abstractions/Channels`; the CLI's `AgentCommands.cs`, `AssistantCommands.cs`, `CompletionCommands.cs`, `ModelCommands.cs`, `ModelPackCommands.cs`, `ProviderCommands.cs` |
| Code | Moved to Studio by `git mv`, as source files into each destination's `Received/` folder, with their tests: the three modules, the Agents module split between Design (agents, versions, publishing, templates), Apps (sessions, runs, schedules, webhooks) and Catalogue (tools, credentials, MCP servers, skill spaces); the channel and tool plugins, the retrieval tool shell of C1.6 among them (the toolset it formats stays); the OpenAI-compatible endpoints for assistants and agents; `PrismRag.AI/Agents`, `Conversations` and `Skills`; the channel port. The rest of the Models module had already gone with C2.3; `PrismRag.Models.Contracts` stays until C3.7, for the test fakes of the knowledge side. `PrismRag.AI/Context` is deleted, not moved: Prism-Agents' connection package has its own Prism-RAG context provider. The CLI's commands for agents and assistants deleted; `CompletionCommands.cs` (shell completion) and `ModelPackCommands.cs` stay. One migration, `DropExperienceTables`, drops the 12 tables of Agents (`skills` with them: C4.6 creates its own), the 6 of Conversations, the 2 of Channels and their migration histories. The roles `runs` and `channels`, and the queues `conversations` and `channels`, removed from the hosts and the deployment files; the Platform module's webhooks for runs and feedback, which nothing publishes any more, removed with them. `PortId.Channel`, `AgentTool`, `WorkflowNode`, `ContextProvider` removed |
| Tests | `ModuleGraphTests`: the remaining modules and their graph · the deployment tests, for the roles that remain · the knowledge modules' suites, `test-eval`, `test-parity` classes (a), (b), (e). Class (c) now runs against `IAnswerService` alone; class (d) against `IRetrievalToolset` alone, with the formatting compared on the Studio side |
| Verify | `ci-pr`; `test-component`; `test-integration`; `test-security`; `test-eval`; `test-parity` |
| Done when | The solution holds the modules Knowledge, Templates, Ingestion, Compilation, Retrieval, Memory, Connectors, Identity and Platform. `PrismRag.AI` holds `Runs/` only |

### C3.4 — Identity leaves; the Access module arrives

**Requirements:** RAG-ACC-1 to RAG-ACC-3, RAG-ACC-6, RAG-ACC-7 · **From:** K1.4 · **Depends on:** C3.3, C1.1 · **Size:** L

| | |
|---|---|
| Starts from | `Modules/Identity` (35 files, 10,300 lines; 17 tables); the bridge of C1.1; `Identity/Application/Grants.cs`, `Domain/Grants.cs`, `Endpoints/GrantEndpoints.cs`, `ApiKeyEndpoints.cs`, `Domain/Credentials.cs`, `Infrastructure/CredentialInfrastructure.cs`; the CLI's `AuthCommands.cs`, `WorkspaceCommands.cs`, `KeyCommands.cs` |
| Code | A new module, `Modules/Access/PrismRag.Access` and `.Contracts`: `GrantsAuthorizer : IKnowledgeAuthorizer` (L09, section 3), written from the bridge's mapping and the grants code; the grant store; API keys (their hashing, lookup and endpoints, taken from Identity); `IdentityDirectory : IPrincipalDirectory`, the pass-through default; `HttpPrincipalAccessor` and `PrincipalMiddleware`, reading the tenant, subject, groups and permissions from claims (L09, section 1), with the reference host's bearer scheme. The tenant claim's value is still parsed as a workspace UUID until C6.1. A migration: `resource_grants` becomes `grants`, its principals rewritten as `user:<id>` and `group:<id>`, its resource kinds cut to `dataset`, `memory`, `template`, `skill`; `api_keys` keeps its rows, with `workspace_id` as the tenant. Then the Identity module, with its other 15 tables, moves to Studio. Row-level security policies that joined `workspaces` are rewritten on the tenant column alone. The CLI's `auth` and `workspace` commands are deleted; `key` stays |
| Tests | `GrantsAuthorizerTests`: the matrix of L09, section 3, action by action · `AccessParityTests`: over the fixture of users, roles and grants that `PrismRag.Security.Tests` uses, the new authoriser allows exactly what `IdentityBridgeTests` recorded in C1.1 · `PrincipalMiddlewareTests`: a token without a tenant is refused; a header never sets the tenant; a suspended tenant is refused · `ApiKeyTests`: shown once, hashed, scoped, revoked · `test-security`, with principals made from tokens in place of sign-ins |
| Verify | `ci-pr`; `test-component`; `test-security`; `test-integration` |
| Done when | Prism-RAG holds no user, session or workspace row, and no sign-in route. The security suite passes with principals from tokens and keys |

### C3.5 — The Platform module is reduced

**Requirements:** RAG-HST-3, RAG-OPS-1, RAG-OPS-5, RAG-OPS-6, RAG-API-8 · **From:** K1.5 · **Depends on:** C3.4, C1.3 · **Size:** M

| | |
|---|---|
| Starts from | `Modules/Platform` (25 files, 4,760 lines): `Administration/*`, `Application/Quotas.cs`, `Retention.cs`, `TraceExport.cs`, `Webhooks.cs`, `WorkspaceExport.cs`, `DeletionCompleteness.cs`; `Infrastructure/PlatformInfrastructure.cs` (the audit chain), `SandboxAdministration.cs`; `Infrastructure/Persistence/Auditing.cs`; the tables `audit_events`, `host_heartbeats` |
| Code | Moved to Studio: the audit views and export, trace export, sandbox administration, the usage API. Deleted: the hash-chained audit writer and `audit_events` (a migration drops it), since Prism-Agents' store is its successor and its tests are in the archive of C0.2. `LoggingAuditSink : IKnowledgeAuditSink` becomes the default, and audit records travel as outbox messages of kind `audit` (L09, section 8). Kept and renamed in place: `Quotas.cs` as tenant limits, cut to documents, storage, chunks, datasets, memories and concurrent ingestion; `Retention.cs`; `Webhooks.cs` for knowledge events; `WorkspaceExport.cs` and `DeletionCompleteness.cs` as tenant export and erasure; `RuntimeSettings.cs`, `SystemStatus.cs`, `PluginInventory.cs`. Routes move from `workspaces/{id}/…` to `admin/tenants/{tenant}/…`. `workspace_settings` becomes `tenant_settings`. A small `tenants` table (L02, section 8) |
| Tests | `AuditOutboxTests`: a change that commits writes its audit record once, in order for a tenant; a change that rolls back writes none; a failing sink is retried · `TenantLimitsTests`: each limit refuses before work starts · the existing retention, webhook, export and erasure suites, on the renamed routes |
| Verify | `ci-pr`; `test-component`; `test-integration` |
| Done when | The Platform module holds what design 01, section 2, gives it, and no audit chain exists in the solution |

### C3.6 — The run host, the sandbox, the adapters and what is left of `PrismRag.AI` are deleted

**Requirements:** RAG-PLT-1, RAG-ING-6, RAG-ORG-2 · **From:** K3.2, K1.6 · **Depends on:** C3.3, C2.3 · **Size:** M

| | |
|---|---|
| Starts from | `BuildingBlocks/PrismRag.AI/Runs/*` (15 files, 3,770 lines) and the project itself; `PrismRag.Abstractions.Agents` (`WorkflowHosting.cs`, `HostEventMapping.cs`); `Plugins/WorkflowHost/*`; `Plugins/Sandbox/*`; `Hosts/PrismRag.SandboxExecutor`; `PrismRag.Abstractions/Sandbox`; `Adapters/*`; `Hosts/PrismRag.AppHost`; `tests/PrismRag.FrameworkProbe`, `PrismRag.AI.Tests`, `PrismRag.Adapters.Tests`, `PrismRag.SandboxExecutor.Tests`, `PrismRag.Plugins.Sandbox.Tests`, `PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests`; the tables `runs`, `run_events`, `pending_requests`, `workflow_checkpoints`, `run_effects` |
| Code | All of the above deleted, after confirming that their kits and escape tests are in the archive of C0.2 (the adapters had already gone with C0.6). `ingestion_runs.workflow_run_id` is replaced by `job_id`, the job that ran the run (migration `JobIds`). The five run tables are dropped by C3.3's migration `DropExperienceTables`; the schema `prism_workflow` of the Prism AI Workflow host plugin is left for an operator, since a database shared with Prism AI Workflow keeps its tables there. `PortId.Sandbox`, `WorkflowHost`, `ProtocolAdapter` and `IPluginBuilder.AddCodeSandbox` removed (`UsageSink` stays, C2.3); the plugin contract version becomes 2.0: a 1.x manifest that implements only ports that stay still loads, and one that implements a removed port is refused with the message of L01, section 7 (`PortId.Removed`). Every package reference to `Microsoft.Agents.AI*` removed from `Directory.Packages.props`, with the Aspire hosting packages, the sandbox's Docker client and the SQL tool's MySQL packages; `build/PreviewAdapters.txt` keeps the MarkItDown parser alone. The Compose profile `sandbox`, its network and the executor's image removed (no Kubernetes manifest ran the executor). The end-to-end tests that started the Aspire host are deleted with it |
| Tests | `NoAgentFrameworkTests` (architecture): no project references a package whose name starts with `Microsoft.Agents`, and none references Prism-Agents or Prism AI Workflow · `PluginContractVersionTests`: a manifest for 1.x that registers a removed port is refused with the message; one that uses only kept ports loads · the deployment tests |
| Verify | `ci-pr`; `test-component`; `test-integration`; `test-chaos`; `deps-check`; `notices` |
| Done when | The sixth target rule's list is empty. `PrismRag.AI` and `PrismRag.Abstractions.Agents` do not exist |

### C3.7 — The solution equals the design

**Requirements:** RAG-ORG-1, RAG-ORG-2, RAG-PLT-4, and every requirement the [matrix](09-traceability-matrix.md) marks as existing · **From:** K1.6 · **Depends on:** C3.1 to C3.6 · **Size:** S

| | |
|---|---|
| Starts from | `PrismRag.slnx`; `build/Plugins.props`; `build/coverage-thresholds.json`; `deploy/*`; `openapi/v1.json`; `TargetRules.Known.json` |
| Code | The seventh target rule made absolute: the projects of the solution equal a committed list that is design 01, section 2, as it stands after C3 (the modules Templates and Access exist; `PrismRag.Server`, the functions and strategies plugins do not yet, and are added to the list by the packages that create them). Every other list of `TargetRules` is empty and the rules are absolute. `openapi/v1.json` re-recorded for the routes that remain, as the new baseline of `openapi-check`. The API host's composition is one call each to `AddPrismGateway` and to the modules' registrations. The Compose files and manifests are cut to the API host, the worker, the parser host and the migrator. A record, `records/c3.7-inventory.md`: lines by project against document 00, section 1 |
| Tests | `SolutionInventoryTests` · `AloneTests`: the integration suite passes with no host interface supplied beyond the gateway (RAG-PLT-4) · `test-eval`: the retrieval baseline holds within 0.02 · `test-parity` classes (a), (b), (c), (e) |
| Verify | Every tier: `ci-pr`, `test-component`, `test-conformance`, `test-integration`, `test-security`, `test-chaos`, `test-eval`, `test-parity`, `arch` |
| Done when | Milestone *A backend* holds, and the branch is merged to `master` |
