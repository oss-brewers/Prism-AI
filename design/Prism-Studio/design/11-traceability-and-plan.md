# 11 — Traceability and Plan

Which design satisfies which requirement, where each moved part comes from and what changes in it, and in what order the product is built.

## 1. Requirements to design

Every Must requirement of the [system requirements](../product/requirements/system-requirements.md) has a design section and a test that verifies it. Tests named here are from [document 09](09-operations-testing-and-observability.md), section 5, or are the golden, component or end-to-end tests of the area.

| Requirements | Design | Verified by |
|---|---|---|
| STU-WSP-1, -3, -5, -6, -10 | 07 §1, §3; 02 §3.1 | The moved identity suites; `PlaneIdentityTests` |
| STU-WSP-2, -7 | 05 §5, §6; 02 §7 | `WorkspaceProvisioningTests`: a workspace is prepared in each component, resumes after a failure, and is removed from each |
| STU-WSP-4 | 07 §2, §4 | The isolation suite; `PlaneIdentityTests` |
| STU-WSP-8, STU-SOL-7 | 04 §10 | `PackageRoundTripTests`: export, import into another deployment, run |
| STU-WSP-9 | 07 §1 | `SingleWorkspaceTests` |
| STU-SOL-1, -2 | 02 §2, §3.2; 08 §2.2 | The six templates, end to end |
| STU-SOL-3, -5, -6, -8 | 02 §3.2, §6; 04 §5, §6 | `PublicationTests`; `PinTests` |
| STU-SOL-4 | 02 §5 | `DraftConflictTests` |
| STU-CNV-1, -3 | 03 §3; 08 §3.3 | The moved canvas suites; `CatalogueAssemblyTests` |
| STU-CNV-2 | 03 §1, §10 | `DocumentUpgradeTests`, with a fixture for each node type of the moved code |
| STU-CNV-4, -5, -9 | 03 §8, §9 | Golden files of findings; `ValidatorParityTests` |
| STU-CNV-6, -7 | 08 §3.3, §3.7 | Client benchmark; accessibility tests |
| STU-AGT-1 to -10 | 03 §4; 04 §2; 05 §1.2, §1.3 | Golden agent plans; `TwoBuildsEqualTests`; runtime tests with scripted models |
| STU-ORC-1 to -5, -8 to -10 | 03 §5; 04 §3 | A golden plan and a runtime test for each pattern; `TeamBudgetTests` |
| STU-ORC-6, -7 | 04 §3 | With the condition STU-DEP-9 |
| STU-FLW-1 to -8 | 03 §6; 04 §3; 05 §1.4, §2 | The moved node suites on Prism AI Workflow; `TCK-NODE`; chaos tests of a flow across a restart |
| STU-FLW-9, -10 | 04 §10; 05 §1.4 | `WorkflowDocumentExportTests` |
| STU-CTX-1 | Architecture §6; 01 §3; 05 §3.4 | `WithoutContextTests` |
| STU-CTX-2 to -6, -10 | 03 §7; 04 §4, §6; 05 §3.4 | Golden templates; `ContextPublicationTests` against Prism-RAG; `CatalogueAssemblyTests` |
| STU-CTX-8, -9 | 05 §3.4; 08 §2.3 | The moved knowledge screens' tests, over forwarded routes |
| STU-CAT-1, -2 | 05 §3.1; 08 §2.3 | `ModelSettingsEditTests`, with a concurrent edit; the moved playground tests |
| STU-CAT-3 to -9 | 02 §3.3; 05 §4, §5 | `ToolSourceTests`; `McpPinTests`; `SkillSourceTests`; `GuardrailPackTests`; `ProjectionTests` |
| STU-CAT-10, -12; STU-GOV-1, -2 | 07 §5; 03 §9 pass 6; 04 §9 | `PolicyTests`: each rule refuses at publication, and the component refuses at run time |
| STU-TST-1 to -3, -5 | 09 §1; 04 §8 | `TestRunTests`; `EvaluationTests` |
| STU-PUB-1 to -3 | 04 §6; 06 §2 | `PublicationTests` with fault injection; `LiveVersionTests` |
| STU-PUB-4 to -8, -12 | 06 §3 to §8 | The moved chat, API, schedule and webhook suites, on the planes |
| STU-PUB-13 | 06 §9 | `AppsAloneTests` |
| STU-RUN-1 to -4, -6 | 09 §2.1, §2.2 | `RunListTests`; `InboxTests` over the three queues |
| STU-OPS-1 to -5, -7 | 09 §2.3 to §2.5; 07 §9 | `UsageViewTests`; `AuditViewTests`; `HealthTests`; `UserErasureTests` |
| STU-GOV-4, -5 | 07 §7, §8 | `AuditCoverageTests`: every action of the table has a record; `HostileContentTests` |
| STU-API-1, -3, -4 | 08 §1, §2 | `WebUsesPublicApiTests`; `ApiCompatibilityTests`; stream resumption tests |
| STU-EXT-1 | 05 §2 | `TCK-NODE` on a sample package |
| STU-ORG-1 to -3 | Section 2 below | The moved suites, green after each adaptation |
| STU-PLT-1 | 01 §3 rule 7 | `StudioRunsNothingTests` |
| STU-PLT-2 | 02 §4 | The isolation suite; a convention test for `workspace_id` |
| STU-PLT-3 | 09 §3 | A deployment test of the Minimal profile |
| STU-PLT-4 | 01 §3 rule 6 | `WithoutContextTests` |
| STU-PLT-5 | 01 §4; 05 §1 | `RuntimeAloneTests`; `AppsAloneTests` |
| STU-PLT-6 to -8 | 01 §7, §8 | Build gates; `SuiteContractNamesTests` |
| STU-PERF-1 to -6 | 08 §3.3; 05 §1.1; 06 §3 | Benchmarks and load tests named in the requirements |
| STU-REL-1 to -5 | 02 §5; 04 §6; 06 §9; 05 §3.4 | Chaos and fault-injection tests |
| STU-SEC-1 to -7 | 07 | Document 09, section 5.3 |
| STU-UX-1 to -5 | 08 §3 | Timed studies; accessibility audit; locale completeness |
| STU-OBS-1 to -4 | 09 §4 | Trace-shape test; the committed list of instruments |

Should and Could requirements are designed where a section names them, and are not release criteria.

## 2. Where the moved code goes

Lines are of the reading of 2026-12-24. *Adaptation* says what changes after the move, which is where the work is.

| From Prism-RAG | Lines, about | To | Adaptation |
|---|---|---|---|
| `src/Web/prismrag-web` | 42,100 | `src/Web/prism-studio-web` | Routes and navigation of document 08. The canvas gains two kinds. The knowledge screens call forwarded routes. Capabilities hide what a deployment lacks |
| `PrismRag.AI/Canvas`: model, serializer, validator, references, variables, template renderer, condition evaluator | 3,300 | `Prism.Studio.Canvas` | Document 2.0; the upgrade from 1.0; passes 5 to 7 of validation |
| `PrismRag.AI/Canvas`: compiler, node executor, catalogue, error policy, run input, step counter | 1,800 | `Prism.Studio.Canvas` (front half), `Prism.Studio.Runtime` and `Prism.Studio.Nodes` (back half) | Split at the flow plan. The back half builds for Prism AI Workflow's compiled interface in place of a bare Agent Framework workflow |
| `PrismRag.Plugins.Nodes` and the tool plugins Code and Http | 4,100 | `Prism.Studio.Nodes` | The `agent` node calls Prism-Agents' agent node. `multi-agent` becomes `team`. `code` uses Prism-Agents' sandbox. Model nodes use the model plane |
| The retrieval and memory nodes | 500 | `Prism.Studio.Nodes.Context` | Call `PrismAI.RAG.Client` |
| Module Agents: agents, versions, canvas, templates, import and export | 2,600 | `Prism.Studio.Design`, `Prism.Studio.Publishing` | An agent becomes a design of a solution. Publishing gains pins, policy and artefacts |
| Module Agents: tools, credentials, MCP servers | 1,300 | `Prism.Studio.Catalogue` | Tools gain a risk class and a source. MCP registrations are projected to Prism-Agents. Skill spaces do not move: they become Prism-RAG's skill library, and Studio's skill catalogue is new |
| `PrismRag.AI/Skills`: the skills source | 300 | `Prism.Studio.Runtime` | Reads pinned skill versions from Studio's store in place of folders of the file manager |
| Module Agents: runs, sessions, publishing, schedules, webhooks, data lifecycle | 3,500 | `Prism.Studio.Apps` | Runs are started through the planes. The run tables are gone: `run_links` points at the components |
| Module Conversations | 5,900 | `Prism.Studio.Apps` | An assistant becomes an agent design with a chat app. The completion service's retrieval, budget and citation logic stays in Prism-RAG as `POST /answers` and `POST /citations:attribute`; what moves is the conversation, the stream and the projection |
| Module Channels and `PrismRag.Plugins.Channels` | 3,100 | `Prism.Studio.Channels`, `Plugins/Channels.*` | A channel serves an app |
| Module Identity | 11,200 | `Prism.Studio.Identity`, `Prism.Studio.Workspaces` | Role names; grants on Studio's resources; provisioning of the components; the role-to-permission table |
| Module Platform: usage API, audit views, sandbox administration, plugin inventory, workspace export, retention, webhooks, operations, settings | 2,800 | `Prism.Studio.Operate`, `Prism.Studio.Workspaces`, `Prism.Studio.Catalogue` | Usage and audit become views over planes. Workspace export and deletion orchestrate the components |
| Module Models: the playground | 300 | `Prism.Studio.Catalogue` | Calls the model plane |
| `PrismRag.Api/OpenAICompat` for assistants and agents; static client hosting; API conventions | 2,400 | `Prism.Studio.Apps`, `Prism.Studio.Server`, `Prism.Studio.Host` | `model` names an app |
| `PrismRag.Cli`: auth, workspace, key, agent, assistant, completion commands | 2,300 | `Prism.Studio.Cli` | Solution, app and run commands |
| Tool plugins: Email, Web, Scholar, Sql, Mcp | 1,300 | `Plugins/Tools.*`, as `IToolSource`s | The MCP tool plugin is dropped: Prism-Agents' MCP client replaces it |

What the moved code assumed, and what replaces each assumption:

| Assumption in the moved code | Replacement |
|---|---|
| `IModelResolver` returns a client for `model@instance@provider` | The model plane, and in a plan a model target that Prism-Agents or the node pack hands to Prism Gateway |
| `IWorkflowRunService` runs a compiled canvas in the process | The run plane starts an instance; `StudioWorkflowSource` supplies the definition |
| `AgentFactory` builds a chat-client agent | An agent plan, built into an `AgentDefinition` by the runtime pack |
| Tool wrappers for result limits, timeouts, the loop guard and approval | Prism-Agents' tool pipeline, from the tool's descriptor |
| `ISandboxAccess` and the sandbox port | Prism-Agents' sandbox, through a profile |
| Approval requests of the Agents module | Prism AI Workflow's gates and queue, and Prism-Agents' tool approvals in it |
| The tables `runs`, `run_events`, `pending_requests`, `workflow_checkpoints`, `run_effects` | The components' own records, reached by `run_links` |
| `IRetrievalService`, `IMemoryService`, `ICitationService` in process | The context plane and `PrismAI.RAG.Client`; absent without a context layer |
| `IAuditLog` of the Platform module | `IAuditWriter` of Prism-Agents, through the agent plane |
| `IQuotaService` for tokens | Prism Gateway's quotas, through the model plane |
| The file manager, for skills and attachments | Studio's own blob table |
| `IWorkspaceContext` of `PrismRag.Identity.Contracts` | The same interface, now Studio's |

## 3. Plan

Phases in the format of the suite's other plans. Sizes are engineer-weeks for people who know the moved code.

*Refined since.* This section is the sketch that the design ended with. The [implementation plan](../implementation/README.md) is what is executed: it was written against the low-level design and the code that moves, has 13 phases, 87 work packages and 101.5 engineer-weeks, and orders the work from the run-time end, so that a hand-written plan runs as an app before any code moves. Its README maps each phase below to its own. Where the two differ, the implementation plan holds. The milestones and the risks below stand; the first milestone is now preceded by two earlier ones.

| Phase | Content | Weeks | Needs |
|---|---|---|---|
| T0 | Foundations: the solution, the build, the gates, the architecture tests, the host with every component composed and nothing else. The receiving projects for Prism-RAG's K1 | 3 | — |
| T1 | Identity and workspaces: the moved module; roles; the three mandatory planes in process; provisioning; policy | 6 | Prism-RAG K1.4 |
| T2 | The canvas: the moved library and editor; document 2.0; the catalogue; validation; drafts, versions, differences | 6 | Prism-RAG K1.1, K1.3 |
| T3 | Compile and run: the agent plan and its source; the flow plan and its source; the node pack on Prism AI Workflow; publication; test publication | 9 | T2; Prism-Agents and Prism AI Workflow as built |
| T4 | The catalogue: models and the playground; tools and tool sources; MCP; skills; the guardrail pack; sandbox profiles; secrets; projections | 7 | T1 |
| T5 | Apps: the runner; the event projection; chat; the API and the OpenAI form; schedules and webhooks; embedding; channels | 8 | T3; Prism-RAG K1.2 |
| T6 | Teams: the five patterns, their plans and their runs | 4 | T3 |
| T7 | Context layers: the context plane and forwarding; the context canvas; template compilation; activation; knowledge on agents; citations; the search app | 8 | Prism-RAG K4 to K6 |
| T8 | Operate and evaluate: runs, the inbox, usage, audit, health; evaluation sets and gates | 6 | T5 |
| T9 | Release: packages and the command line; the gallery's six templates; the HTTP bindings and the runtime pack alone; deployment assets; documents; the release criteria | 7 | All |
| **Total** | | **64** | |

![Order of the phases, and what they need of Prism-RAG's plan](images/plan-order.svg)

*Figure 1. Order of the phases, and what they need of Prism-RAG's plan.*

Two milestones make the order worth holding.

| Milestone | After | Shows |
|---|---|---|
| **A solution without a context layer** | T0 to T5 | An agent with tools, designed on the canvas, published, served as a chat app, with an approval in the inbox, on Prism-Agents, Prism AI Workflow and Prism Gateway, and with Prism-RAG not installed. It is decision S2 demonstrated, and it does not wait for Prism-RAG's templates |
| **A solution with one** | T7 | The same agent with knowledge, an extraction template drawn and tried on a sample, and a cited answer |

## 4. Risks of the plan

| Risk | Sign that it is happening | Response |
|---|---|---|
| The carve-out and the receiving solution block one another | Prism-RAG's K1 waits for a project that T0 has not made, or the reverse | T0 makes empty receiving projects first. K1 then moves into them, package by package, and both solutions stay green |
| Adapting moved code costs more than moving it | A moved suite stays red for more than a package | Each adaptation of section 2 is a package of its own with the moved suite as its test. One that proves larger is split, never merged into a feature |
| A component's interface changes under the runtime pack | The shared probe of the release train fails on Studio's uses | Studio's uses are in the probe from T3 on |
| T7 waits for Prism-RAG | Prism-RAG's K4 to K6 slip | The first milestone and T6, T8 do not need them. T7's context plane can be built against Prism-RAG's published description before its engine is done |
| The interim measures become permanent | A condition of section 7.17 of the requirements has no owner in its component | Each condition is raised in the component's own plan when this design is accepted, and each measure names its condition in code |
