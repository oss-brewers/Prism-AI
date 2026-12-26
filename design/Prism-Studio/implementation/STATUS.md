# Implementation Status

**Date:** 2026-12-25 · Phases T0 to T3 are done, with T4.4 to T4.8, T8.5 and T13.1 to T13.6; T13.7 is next.

**Where things are.** The code is in `products/Prism-Studio`, on the branch `prism-studio/implementation` (not pushed). The solution builds with `./build.ps1 feeds`, `restore`, `verify`; the unit, component and end-to-end tiers pass against PostgreSQL in a container, and the coverage gate holds. The pipeline (`.github/workflows/prism-studio.yml`) has not run on GitHub: the organisation's Actions runs are refused for billing (section 5). The code that moves from Prism-RAG is still in `products/Prism-RAG`, whose own plan has not started; the receiving projects of T0.5 wait for it.

This file says where every work package of the [plan](README.md) stands. A work package is *Not started*, *In progress*, *In review* or *Done*. Whoever takes one sets its row, and names the commit when it is done. A deviation from the plan or from the design is logged in section 5, and the plan or the design is corrected in the same change. `tools/prism-studio-plan.py --check` fails when a row here does not have the plan's title, size and dependencies.

## 1. Summary

| Phase | Work packages | Engineer-weeks | Not started | In progress | In review | Done |
|---|---|---|---|---|---|---|
| T0 Foundations | 6 | 5 | 0 | 0 | 0 | 6 |
| T1 Contracts, Store and Planes | 7 | 6.5 | 0 | 0 | 0 | 7 |
| T2 The Runtime Pack: Agents | 7 | 6.5 | 0 | 0 | 0 | 7 |
| T3 Apps: Runs and Streams | 6 | 6.5 | 0 | 0 | 0 | 6 |
| T4 Identity and Workspaces | 8 | 10 | 3 | 0 | 0 | 5 |
| T5 The Canvas and Design | 6 | 7 | 6 | 0 | 0 | 0 |
| T6 Compilers and Publication | 6 | 7 | 6 | 0 | 0 | 0 |
| T7 Flows at Run Time | 7 | 9 | 7 | 0 | 0 | 0 |
| T8 The Catalogue | 5 | 5 | 4 | 0 | 0 | 1 |
| T9 Apps: Delivery | 6 | 7 | 6 | 0 | 0 | 0 |
| T10 Context Layers | 6 | 8 | 6 | 0 | 0 | 0 |
| T11 Operate and Evaluate | 6 | 7 | 6 | 0 | 0 | 0 |
| T12 Release | 7 | 9 | 7 | 0 | 0 | 0 |
| T13 The Web Client | 13 | 19 | 7 | 0 | 0 | 6 |
| **Total** | **96** | **112.5** | **58** | **0** | **0** | **38** |

| Milestone | After | State |
|---|---|---|
| A hand-published agent | T3 | Reached 2026-12-25 (T3.6, [records/t3.6-milestone.md](records/t3.6-milestone.md)) |
| A drawn agent | T6, with T4 | Not reached |
| A solution without a context layer | T9 | Not reached |
| A solution with one | T10 | Not reached |
| Release | T12 | Not reached |

## 2. What must arrive from outside

[Document 00](00-solution-structure-and-bootstrap.md), section 3, says what each is.

| Name | Needed by | State on 2026-12-25 |
|---|---|---|
| `GW` | T0.4 | Built as 1.0.0-alpha.1 |
| `PW` | T0.4 | Built for 1.0.0, not released |
| `AG` | T0.4 | Built, in review |
| `RAG-TAG` | T0.6 | Not started |
| `RAG-C3.1` | No longer needed: the client is Studio's own (phase T13, owner's decision of 2026-12-25) | Not needed |
| `RAG-C3.2` | T5.1, T7.1 | Not started. Blocks T5 and T7 |
| `RAG-C3.3` | T7.5, T8.1 to T8.3, T9.1, T9.4 to T9.6 | Not started |
| `RAG-C3.4` | T4.1 | Not started. Blocks T4.1 to T4.3, and through them the rest of T4, T5.5 onwards, T6, T8 to T12 |
| `RAG-C3.5` | T4.8 | Not started |
| `RAG-CTX` | T10.1 | Not started |
| `AG-RAG` | T10.5 | Not started |
| The owner's confirmation of decisions S1 to S10 of the requirements | T0.1 | Open |

## 3. Work packages

### Phase T0 — Foundations

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T0.1 | The solution, the build files and the commands | S | — | Done | 25c20e66; tests/build/Build.Tests.ps1, verify green |
| T0.2 | The pipeline and its gates | S | T0.1 | Done | 25c20e66; tests/build/Gates.Tests.ps1 green; GitHub run pending (section 5) |
| T0.3 | The architecture rules | S | T0.1 | Done | 25c20e66; Prism.Studio.ArchitectureTests 29 green |
| T0.4 | The host composes the components | M | T0.1; `GW`, `PW`, `AG` | Done | 574f1783; HostOptionsTests, HostCompositionTests, MigratorTests, E2E HostStartsTests green |
| T0.5 | The receiving projects | S | T0.1 | Done | 20e534a9; ReceivingProjectsTests green |
| T0.6 | Building blocks: the kernel, the infrastructure and the store | L | T0.4; `RAG-TAG` | Done | 28ba2e86; Kernel 171, Infrastructure 11, Stores 27 tests green; coverage gate passes |

### Phase T1 — Contracts, Store and Planes

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T1.1 | The abstractions | M | T0.6 | Done | 9da4b9da; PlanSerializationTests, ErrorCatalogueTests, WorkspaceIdTests green; public-API baseline enforced |
| T1.2 | Canonical JSON and hashing | S | T1.1 | Done | 9da4b9da; CanonicalTests (RFC 8785 vectors, property-based) green; mutation run pending (section 5) |
| T1.3 | The artefact store and its readers | M | T1.2 | Done | f6c1c6f2; ArtifactWriterTests, ArtifactReaderTests, CachingReaderTests, ArtefactNamesTests green |
| T1.4 | The workspace scope and the bootstrap workspace | S | T0.6 | Done | 490f9ced; WorkspaceContextTests, SingleWorkspaceTests, WorkspaceSlugTests green |
| T1.5 | Identity on a call | M | T1.1, T1.4 | Done | 3e01a992; PermissionMapTests, AuthorizerTests, PlaneIdentityTests (first cases) green |
| T1.6 | The model, agent and run planes in process | L | T1.5 | Done | 7f1a3fad; PlanesComponentTests (phase exit on PostgreSQL), ModelPlaneTests, AgentPlaneTests, RunPlaneTests, ErrorTranslationTests, SettingsMappingTests, SettingsEditTests green; coverage gate passes |
| T1.7 | The contract suite, health, and absence of the context plane | S | T1.6 | Done | 55d26778; contract suites green on the in-process bindings (Contract tier, 19) and on the fakes (unit tier, 19); NullContextPlaneTests, WithoutContextTests, PlaneHealthTests, PlaneHealthCheckTests, PlaneVersionTests, ComponentHealthTests, FakeTests green; test-without-context and coverage gate pass |

### Phase T2 — The Runtime Pack: Agents

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T2.1 | The agent plan, version 1 | S | T1.1 | Done | ba650395; AgentPlanReaderTests (every fixture reads and writes back; missing parts, an unknown risk, another schema version refused with their paths), AgentPlanVersionTests green |
| T2.2 | The agent source and the core of the builder | M | T2.1, T1.3 | Done | 1299f5e4; StudioAgentSourceTests, AgentPlanBuilderTests, TwoBuildsEqualTests, BuiltDefinitionCacheTests, InstructionsTests green; runtime: CorePlanRuntimeTests and InstructionsRuntimeTests run artefact-only plans in Prism-Agents |
| T2.3 | Tool sources | L | T2.2 | Done | c0ac737e; HttpToolSourceTests, HttpBindingTests, PlannedFunctionTests, SecretRedactionTests, RedactorRegistrationTests, OutboundGuardTests, SecretNamesTests green; SecretLeakTests' first case (security tier) and the runtime runs of a planned http tool, an approval and the built-in tools green |
| T2.4 | MCP tools from the tenant's registrations | S | T2.3 | Done | 867b1773; McpPlanTests (runtime, against an MCP server on loopback) green |
| T2.5 | The guardrail pack | M | T2.2 | Done | 86217a24; GuardrailPackTests, InjectionDetectTests (security tier), GuardrailRegistryTests, PiiPatternsTests green; runtime: pii.mask changes the released answer, topic.allow refuses an off-topic input with no tool call |
| T2.6 | Delegates, handoffs and pinned names | M | T2.2 | Done | f019e314; PinnedNameTests green; runtime: OrchestrationRuntimeTests (a pinned delegate as a child run, a later base-name artefact ignored, the handoff history rule on the next turn) green |
| T2.7 | The sandbox policy, the code tool and the effect ledger | S | T2.3 | Done | affaf9b5; SandboxPlanTests, RunEffectLedgerTests green; runtime: PhaseExitRuntimeTests runs the plan with tools, guardrails, a delegate, a handoff, a sandbox and an output schema |

### Phase T3 — Apps: Runs and Streams

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T3.1 | Apps, sessions and run links | M | T1.4, T1.3 | Done | e687f4e5; AppTests, AppStoreTests (sessions' compare-and-set, the run's record in one transaction, the run lists through their indexes, row-level security on every table and partition), DevPublishPlanTests green |
| T3.2 | The app runner, for agents | M | T3.1, T2.2, T1.6 | Done | 2ff8ebdd; AppRunnerTests (each refusal, the link's run identifier, a repeated key, a busy session, a failed start) and AppPlaneIdentityTests (security tier) green |
| T3.3 | The event projection from Prism-Agents | M | T3.2 | Done | 1333292a; AgentsProjectorTests, ProjectorResumeTests (every cut point of every table), ProjectorContentTests green |
| T3.4 | Streams, the run follower and the transcript | L | T3.3 | Done | d780b397 |
| T3.5 | The API app, the run routes and a first inbox | M | T3.4 | Done | 53255f99 |
| T3.6 | The first milestone, end to end | S | T3.5, T2.7 | Done | e14eaf2f; records/t3.6-milestone.md |

### Phase T4 — Identity and Workspaces

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T4.1 | The Identity module arrives | L | T1.4; `RAG-C3.4` | Not started | |
| T4.2 | Workspaces, members and roles | M | T4.1 | Not started | |
| T4.3 | Permissions and grants | M | T4.2 | Not started | |
| T4.4 | Policy | M | T4.3 | Done | fd7771df. PolicyCombinerTests, PolicyMonotonicityTests (CsCheck), PolicyCheckTests (one plan per rule), DeploymentPolicyReadTests, PolicyRoutesTests, DevPublishPlanTests. Built ahead of T4.1 to T4.3 against the bootstrap workspace, by the phase's note |
| T4.5 | The life of a workspace in the components | L | T4.2, T1.6 | Done | 7e22955f. WorkspaceProvisioningTests, WorkspaceDeletionTests, WorkspaceSuspensionTests, IsolationTests (Security), LifecycleRoutesTests, HostCompositionTests; E2E WorkspaceLifecycleTests: a single-mode host's workspace is created in Prism Gateway and Prism-Agents and deleted from both. Built ahead of T4.2 against the bootstrap workspace |
| T4.6 | The projection of settings | M | T4.4, T4.5 | Done | 4205d58f. DesiredTests (a table of policies), ProjectorTests (applied once; a change during an apply left pending; unprojected fields kept; a component down left failed and retried), Runtime ProjectionRuntimeTests: after a lowered risk ceiling is projected, the real Prism-Agents refuses the agent with a tool above it |
| T4.7 | Keys, tokens and secrets | M | T4.3 | Done | d2510afe. CredentialFormatTests, ApiKeyTests, ServiceTokenTests, ProtectedSecretTests (Security), ApiKeyRoutesTests, SecretRouteTests (Security: no response, log line or audit record holds a value; every GET route read after a secret is written), JwksRouteTests, StudioKeysTests. Built ahead of T4.3 against the bootstrap workspace |
| T4.8 | Rate limits and the audit trail | M | T4.3; `RAG-C3.5` | Done | 443e5ff0. RateLimiterTests (a limit holds across two instances; the bucket asks the table once a second for a busy key), AuditOutboxTests (once, in order, marked after the writer returns), AuditCoverageTests (Security: every state-changing route has a case, each records its action, no record holds a secret or a key), RunLimitTests. The moved audit views, export and deletion-completeness code of RAG-C3.5 is not here: open item |

### Phase T5 — The Canvas and Design

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T5.1 | The canvas library arrives; document 2.0 | M | T1.2; `RAG-C3.2` | Not started | |
| T5.2 | Upgrading a 1.0 document | M | T5.1 | Not started | |
| T5.3 | Node descriptors and the node catalogue | M | T5.1 | Not started | |
| T5.4 | References: reach, types, rules and templates | M | T5.3 | Not started | |
| T5.5 | The validator, passes 1 to 6 | L | T5.4, T4.4 | Not started | |
| T5.6 | Solutions, designs and drafts | M | T5.5, T1.4 | Not started | |

### Phase T6 — Compilers and Publication

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T6.1 | The agent compiler | M | T5.5, T2.1 | Not started | |
| T6.2 | The flow compiler and the flow plan | M | T6.1 | Not started | |
| T6.3 | The team compiler | M | T6.1, T6.2 | Not started | |
| T6.4 | Resolution | M | T5.6, T6.1 | Not started | |
| T6.5 | The publication | L | T6.4 | Not started | |
| T6.6 | Releases and test publications | M | T6.5 | Not started | |

### Phase T7 — Flows at Run Time

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T7.1 | The node pack arrives | L | T5.3, T2.7; `RAG-C3.2` | Not started | |
| T7.2 | The flow plan's builder and the workflow source | L | T7.1, T6.2 | Not started | |
| T7.3 | Composite nodes: agent, subflow, delay | M | T7.2, T2.2 | Not started | |
| T7.4 | The approval gate and questions to a person | M | T7.2 | Not started | |
| T7.5 | Nodes with effects: model, tool, HTTP, code, documents | M | T7.2, T2.3 | Not started | |
| T7.6 | Flows as apps: the runner and the projection from Prism AI Workflow | M | T7.3, T7.4, T3.4 | Not started | |
| T7.7 | Teams at run time | M | T7.6, T6.3 | Not started | |

### Phase T8 — The Catalogue

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T8.1 | Models and the playground | M | T4.6, T1.6; `RAG-C3.3` | Not started | |
| T8.2 | Tools, credentials and tools without code | M | T4.7, T2.3; `RAG-C3.3` | Not started | |
| T8.3 | MCP servers | M | T8.2, T4.6 | Not started | |
| T8.4 | Skills | M | T4.3, T2.2 | Not started | |
| T8.5 | Guardrail choices, sandbox profiles and prompts | M | T4.6, T2.5, T2.7 | Done | f019bed1. GuardrailChoiceTests (settings outside the factory's schema refused; the hash and the required choices for the compiler), SandboxProfileTests (a profile above the ceiling refused; a lowered ceiling flags a saved profile; the profiles together are the ceiling; administrators only, field errors), SandboxTryTests (code runs in the fake provider; studio.plane.unsupported without the runtime), PromptTests (versions; an undeclared variable refused; the assistant's suggestion under studio.prompt.assist, nothing saved), DesiredTests (the ceiling in the agents' desired settings), AuditCoverageTests cases for the new routes. All 13 gates green; coverage gate 15 projects |

### Phase T9 — Apps: Delivery

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T9.1 | The chat app's back end | L | T7.6, T6.5; `RAG-C3.3` | Not started | |
| T9.2 | The public routes of shared and embedded apps | M | T9.1, T4.7 | Not started | |
| T9.3 | The live version | M | T6.5, T3.1 | Not started | |
| T9.4 | Schedules, webhooks and events | M | T9.3; `RAG-C3.3` | Not started | |
| T9.5 | The OpenAI form | M | T9.1 | Not started | |
| T9.6 | Channels | M | T9.1; `RAG-C3.3` | Not started | |

### Phase T10 — Context Layers

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T10.1 | The context plane and forwarding | L | T4.7, T4.5; `RAG-CTX` | Not started | |
| T10.2 | The context catalogue, the context canvas and pass 7 | M | T10.1, T5.5 | Not started | |
| T10.3 | The context compiler and the importer | L | T10.2, T8.4 | Not started | |
| T10.4 | Publication and activation of a context layer | M | T10.3, T6.5 | Not started | |
| T10.5 | Knowledge and memory on an agent; citations | M | T10.4, T9.2; `AG-RAG` | Not started | |
| T10.6 | Context nodes of a flow; the search app | M | T10.4, T7.5 | Not started | |

### Phase T11 — Operate and Evaluate

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T11.1 | Runs, the trace and the overlay | M | T7.6, T5.6 | Not started | |
| T11.2 | The inbox | M | T7.4, T9.3 | Not started | |
| T11.3 | Usage and cost | M | T8.1, T3.1 | Not started | |
| T11.4 | Audit, health and the operator's view | M | T4.8, T1.7 | Not started | |
| T11.5 | Evaluation | L | T6.6, T9.3 | Not started | |
| T11.6 | Retention and privacy | M | T9.1, T4.5 | Not started | |

### Phase T12 — Release

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T12.1 | Packages, the client library and the command line | M | T6.6, T13.1 | Not started | |
| T12.2 | The gallery and the extension kit | M | T12.1, T10.4 | Not started | |
| T12.3 | The HTTP bindings; the parts run apart | L | T11.4 | Not started | |
| T12.4 | Deployment | M | T12.3 | Not started | |
| T12.5 | The requirement suites | L | T12.4, T13.13, T11.6 | Not started | |
| T12.6 | Documents | M | T12.2, T12.4 | Not started | |
| T12.7 | The release | M | T12.5, T12.6 | Not started | |

### Phase T13 — The Web Client

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| T13.1 | The workspace, the toolchain and the API client | M | T3.5 | Done | 710416ac. Web (Vitest, 36): client.test.ts (a problem becomes an ApiError with its code, fields, details and retry time; a non-problem becomes studio.internal; studio.unreachable; the forgery token on unsafe methods only; the development bearer; If-Match and Idempotency-Key), sse.test.ts (a chunk that splits a line, a CR/LF pair and a character; resumption with Last-Event-ID; the reconnect event; a POST never repeated; the delays 0.5, 1, 2, 4, 8 s with jitter; a refusal stops), PendingRoutes.test.ts (106 routes: none in v1.json, all in design 08, none of a done package), WebUsesPublicApi.test.ts, the mock server's handlers, App.test.tsx; the build's bundle check (no development bearer, mock server, worker or inline script; budgets). Host: SpaFallbackTests (deep links, reserved prefixes never shadowed, caching, both policies), WebClientRoleTests (Component). Server: every path parameter declared in the description. All 16 gates green, with test-web, web-lint and web-build |
| T13.2 | The design system and the shell | L | T13.1 | Done | 3e6634fb. Web (Vitest, 205, with axe-core through vitest-axe's matcher on every component and screen tested): App.test.tsx (the shell navigates every area by pointer, by the G shortcuts and by Tab; landmarks, skip links, one h1, the tab's title; the inbox count; areas absent without the role and refused in words; no Context area without the capability; sign-in with return; a workspace not a member of; the switcher with search and states; the degraded banner; the rail collapsed, kept and a drawer below 768 px; light, dark and high contrast following the system; ? lists what works), CommandPalette.test.tsx (finds actions and cached objects, keeps recent ones, hides what the person may not do), component tests of every ui/ pattern and their states, SortableList and DropZone by pointer and by keyboard, ProblemMessages.test.ts (every code of L09 section 6 and design 12 section 8 has a sentence and a step), HostileContent (40 hostile strings through MarkdownView), TranslationCompleteness.test.ts, Secrets.test.tsx, useStudioForm.test.tsx, formatting. Coverage 86 % of statements. web-build: the shell 245.2 KB compressed against 250 KB, no development code. verify, arch, web-lint, test-web, web-build, openapi-check and scan green |
| T13.3 | Sign-in, workspaces, members and account | M | T13.2, T4.8 | Done | 251c7eb4. Web: SignIn.test.tsx (10: return address kept and never off-site; the same message for an unknown account and a wrong password; the countdown after repeated failures; second factor by code and by recovery code; passkey; identity providers; forgot password; single tenancy skips; Show), CreateWorkspace.test.tsx (6: the chooser with roles and states; the last workspace opened; the address derived from the name; the operation followed to active; a failed step with its reason, next attempt and Retry; a taken address on its field), Members.test.tsx (8: a role change optimistic and rolled back on refusal; removal confirmed; invitations checked and revoked with Undo; groups mapped to roles), Account.test.tsx (6: rename in place, theme and density; authenticator with a wrong code on its field and recovery codes once; passkeys; sessions and sign out everywhere; the session's expiry warning), with axe checks. Types and lint clean; the full suite runs at the end of phase T13 (the user's instruction of 2026-12-25) |
| T13.4 | Home, solutions and the gallery | M | T13.2 | Done | 8a965416. Web: Home.test.tsx (7: GettingStarted ticks each item from the workspace's state, is gone when all are done, is dismissed and stays so; an inbox item decided from Home; my apps and recent; a solution from a gallery template; no template for a viewer) and Solutions.test.tsx (17: cards with designs by kind and a list kept in the address; search; new solution; the empty start; designs grouped by kind with their state; apps tab; a release of two designs; rename and delete after typing the address; export downloaded; NewDesign for each kind opens with its templates and a template starts the draft; SolutionImport of a dropped package, a wrong file refused before upload, a file that is not a package). Types and lint clean; the full suite runs at the end of phase T13 |
| T13.5 | The canvas editor | L | T13.4 | Done | 3681e60f. Web: ValidatorParity.test.ts (11 golden documents of the four kinds give their findings, code for code and pointer for pointer), canvasCore.test.ts (serializer round trip over the golden documents and unknown properties; store commands with undo and redo, insert on an edge, removal with its connections, coalescing, the bound of 200, paste rewriting references, read-only, attach; the verdict table of each kind), draftSync.test.ts (each transition; autosave after 1.5 s; no overtaking; offline retries; the device copy; conflicts kept, taken and merged), CanvasEditor.test.tsx (PaletteDrop on space, on an edge and on the agent, by pointer and by Enter; reasons of unusable entries; CanvasKeyboardJourney: add, connect, configure, undo, delete without a pointer; arrows and Enter; the empty design's start and autosave; the checklist selecting a step; a draft held by another), WebKnowsNoNodeKind.test.ts. Types and lint clean; the full suite runs at the end of phase T13 |
| T13.6 | The four kinds, testing and publishing | L | T13.5 | Done | 69c411aa. Web: runState.test.ts (tables of event sequences and states; a reconnection in mid-answer; a run that parks on an approval and resumes; purity; the bound of 2,000), AgentLayout.test.ts (each attachment on its side, delegates far right, even spread, the store's attach in its slot), TeamLayout.test.ts (tree, row, fan and ring by pattern), VersionDiff.test.ts (added, removed and changed nodes with their fields; connections; settings and variables; positions and order ignored; a loop's body), TestPane.test.tsx (a streamed answer, a tool call, an approval card decided in the pane, the draft read-only while running, the overlay's outcome, time and cost; the timeline selecting a node; an approval for others; Stop), Publish.test.tsx (disabled with an error; the policy's findings with their rules; published with a note and set live in the chosen app; a version's difference by node, restored and undone). Types and lint clean; the full suite runs at the end of phase T13 |
| T13.7 | Apps, chat and the embedded chat | L | T13.2 | Not started | |
| T13.8 | The inbox and runs | M | T13.5 | Not started | |
| T13.9 | The catalogue | L | T13.2 | Not started | |
| T13.10 | Settings and policy | M | T13.3 | Not started | |
| T13.11 | Operate and the operator | M | T13.10 | Not started | |
| T13.12 | The Context area | L | T13.5 | Not started | |
| T13.13 | Accessibility, performance and the journeys | M | T13.6 to T13.12 | Not started | |

## 4. Interim measures

What Studio builds in place of something a component does not have yet (requirements, section 7.17). Each is marked in code with its identifier, and is removed by the package that follows the component's change.

| Condition | Interim measure | Built by | State | Ends when |
|---|---|---|---|---|
| STU-DEP-1 | `runtime_timers` and the leased dispatcher, for the `delay` node | T7.3 | Not started | Prism AI Workflow ships a timer service |
| STU-DEP-2 | Studio keeps triggers and starts instances itself | T9.4 | Not started | A definition from a source may declare triggers |
| STU-DEP-3 | Prism AI Workflow's descriptive routes mapped behind Studio's authorisation | T12.1 | Not started | Those routes take the host's authorisation |
| STU-DEP-4 | Flows are built through the compiled interface, not the document format | T7.2 | Not started | The document format has iteration and a workflow as a step |
| STU-DEP-5 | An agent's version is a hash of the workspace and the plan | T2.2 | Not started | The record of agent versions is keyed by tenant |
| STU-DEP-6 | Risk and description set on the binding; the target stored again under a pinned name | T2.6, T6.1 | In place in the runtime (T2.6); the compiler writes the pinned copy (T6.1) | A binding can name its target's version, and a sourced target's risk is resolved |
| STU-DEP-7 | The guardrail pack in Studio's runtime | T2.5 | In place (T2.5) | Prism-Agents has a library of guardrails as data |
| STU-DEP-8 | Skills attached as a context provider | T8.4 | Not started | Skills are part of an agent definition |
| STU-DEP-9 | The group pattern runs as a Studio flow | T7.7 | Not started | Group conversation is a tested orchestration of Prism-Agents |
| STU-DEP-10 | As STU-DEP-4, for an agent as a node | T7.3 | Not started | An agent is a node of a workflow document |
| STU-DEP-11 | Studio's host supplies the gateway's tenant resolver | T1.6, T8.1 | Not needed in process: the planes pass the tenant with each call (T1.5, section 5); over HTTP it comes with T12.3 | The gateway's reference host reads `tenant_id` |
| STU-DEP-12 | Prices and catalogue corrections shown read-only | T8.1 | Not started | An operator can change them at run time |
| STU-DEP-13 | Context layers wait for Prism-RAG's phases C4 to C6 | T10.1 | Not started | `RAG-CTX` arrives |

## 5. Deviations

| Date | Work package | What differs from the plan or the design | Corrected in |
|---|---|---|---|
| 2026-12-24 | Plan | Thirteen phases ordered from the run-time end, where design 11, section 3, sketched ten that began with identity and the canvas | This plan's README; design 11, section 3 |
| 2026-12-24 | Plan | 87 work packages and 101.5 engineer-weeks, where design 11 estimated 64 weeks before the low-level design existed | This plan's README; design 11, section 3 |
| 2026-12-24 | T0.6 | Two projects the design did not list: `Prism.Studio.Kernel` and `Prism.Studio.Infrastructure`, forked from Prism-RAG's building blocks, which Prism-RAG keeps | Design 01, section 2; design 02 |
| 2026-12-24 | T0.1 | Analyzers run at `latest-recommended`, with code style left to `dotnet format` in `verify`, as Prism-Agents and Prism Gateway do; document 00, section 5, asked for `All` mode. `All` mode in a code base of this size costs more suppressions than it finds faults | This log; document 00, section 5, when the owner agrees |
| 2026-12-24 | T0.1 | No lock files: the three local feeds are re-packed at the same pre-release versions, and a re-pack changes the content hash that locked mode checks. Prism-Agents has none for the same reason. Restore is from central versions with transitive pinning | This log |
| 2026-12-24 | T0.2 | The pipeline cannot be shown green on GitHub: the organisation's Actions runs are refused for billing since 2026-12-24 (every workflow, not only Studio's). Each gate's local run is the evidence until runs resume | This log; re-run when billing is restored |
| 2026-12-24 | T0.2 | The plan tool takes `--root <copy>`, so that the stale-matrix gate test checks a copy and never touches the plan | tools/prism-studio-plan.py |
| 2026-12-24 | T0.4 | `HostStartsTests` starts the built host as a process against PostgreSQL in a container, not the container image, which T12.4 builds. The image adds nothing the test checks | This log; T12.4 adds the image to the test |
| 2026-12-24 | T0.4 | The three components load together: Prism-Agents runs on Prism AI Workflow and Prism Gateway, so a host that needs any one in process composes all three (`StudioHostSettings.LoadsComponents`) | L11, section 2, when the design is next revised |
| 2026-12-24 | T0.4 | The migrator has two options L11 did not name: `--allow-insecure-transport` (Prism-Agents' migrator refuses an owner connection without verified TLS otherwise) and `--app-login`, which creates the hosts' login and grants it the components' application roles, since every component's start-up guard refuses an owner or a superuser | L11, section 6, when the design is next revised |
| 2026-12-24 | T0.5 | A project that is live before its code arrives (Canvas from T1.2, Apps from T3.1, Catalogue from T2.3, Operate from T3.5, Abstractions) takes the moved code into a `Received/` folder that is never compiled, instead of leaving the whole project out of the build: document 00, section 6, assumed every receiving project was empty until its move | Document 00, section 6, when the plan is next revised; each RECEIVING.md |
| 2026-12-24 | T0.6 | Forked from the head of `master` (`401861c2`), not Prism-RAG's fixed-point tag, which does not exist yet (`RAG-TAG`). Each forked project's `ORIGIN.md` names the commit, so that the files can be compared with the tag when it exists | ORIGIN.md; section 6 (the open item closes when the tag exists) |
| 2026-12-24 | T0.6 | The fork of `PrismRag.Infrastructure` is partial: the parts that Studio's new code uses now (the workspace and system scopes; the job queue, leases, outbox and inbox as contracts, implemented on Npgsql in `Prism.Studio.Stores.PostgreSql`). The EF Core persistence base is forked with the first moved module (T4.1), the API conventions with the server (T3.5), the guarded HTTP client, its SSRF guard and the redaction with the HTTP tools (T2.3). Nothing of Studio uses EF Core before T4.1 | Prism.Studio.Infrastructure/ORIGIN.md; the packages named |
| 2026-12-24 | T0.6 | `WorkspaceId` and `RunId` of L01, section 1, arrive in the Abstractions with T0.6 instead of T1.1, because the kernel and the scope need them; the kernel drops Prism-RAG's GUID workspace and run identifiers and those of datasets and documents | This log; T1.1 completes the Abstractions |
| 2026-12-24 | T0.6 | The store's own lease polls and outbox deliveries see every workspace through an internal system transaction that is not an audited system scope: opening an audited scope every second would flood the audit trail. Only `Prism.Studio.Stores.PostgreSql` can open one (`StudioDataSource.BeginInfrastructureAsync`, internal) | L02, section 2, when the design is next revised |
| 2026-12-24 | T1.1 | `ErrorKind` has the thirteen kinds that the statuses of L09, section 6, need (401, 412, 413, 423, 500 and 501 among them); L01, section 1, listed seven. `UserId` is left out of the Abstractions: the kernel's strongly typed `UserId` serves the moved modules, and `Principal` carries the subject as text | L01, section 1, when the design is next revised |
| 2026-12-24 | T1.1 | The plane data contracts were written against the components' declared APIs, which differ from L06 in names: Prism-Agents has no public event serialiser, so the agent plane serialises each `RunEvent` by its runtime type with the options of its server; neither Gateway nor Agents has a dedicated exception for a version conflict (both use their code `settings.version_conflict`); Prism AI Workflow's permissions are option defaults, not constants; the gateway's `ITenantFromPrincipal` is in its server package | L06, sections 2 and 3, when the design is next revised; T1.5 and T1.6 follow the declared APIs |
| 2026-12-24 | T1.1 | The canvas types a flow plan carries (`CanvasEdge`, `CanvasVariables`, `CanvasVariable`, `CanvasEnvironmentVariable`, `LimitSettings`) and the validation `Finding` are in the Abstractions now; T5.1 reconciles them with the moved canvas model | This log; T5.1 |
| 2026-12-24 | T1.2 | The mutation target of document 00 is not yet set up (Stryker is not installed for Studio), so T1.2's mutation run on `Canonical` is pending; the RFC's test vectors and property-based tests stand in until it is | This log; the mutation target arrives with the first package that needs it to gate |
| 2026-12-24 | T1.3 | Blobs keep their bytes in PostgreSQL (`blobs.content`), not in a separate blob store, so that Studio needs PostgreSQL and nothing else (STU-PLT-2); L02, section 5, placed the bytes in a blob store | L02, section 5, when the design is next revised |
| 2026-12-24 | T1.3 | `ArtefactNames` is in the Abstractions, not the canvas library, because the runtime needs `IsPinned` and references no canvas; and a slug may not end with a segment of the pinned form (`p` and 12 hexadecimal digits), which L04, section 2, needed for a pinned name never to meet an ordinary one | L04, section 2, when the design is next revised |
| 2026-12-24 | T1.3 | The foreign key from `published_artefacts.design_version_id` to `design_versions` is added with that table (T5.6), and an expiry may be cleared on a test artefact, which L04, section 9, needs when a test of an unchanged agent finds the published one | This log |
| 2026-12-24 | T1.4 | `workspaces` has no `workspace_id` column (its key is the slug), so its row-level security runs on `id`, and the convention test lists it with the tables of L02, section 9; the foreign keys from `workspaces.created_by` and `workspace_members.user_id` to `users` wait for that table (T4.1). The kernel's `WorkspaceRole.Editor` became `Builder` here rather than in T4.2 | L02, sections 3 and 9, when the design is next revised |
| 2026-12-24 | T1.5 | `PermissionMap` is a public table of the Workspaces contracts, and a principal carries its role's permissions in every component at once (they never collide); `ComponentCallers` gives each component only its own. L01 and L08 had the principal carry one component's set, which would make the in-process planes depend on a module to compute it. The gateway's `ITenantFromPrincipal` (STU-DEP-11) is in its server package and needed only over HTTP: it moves to T12.3 | L06, section 2.1, when the design is next revised; T12.3 |
| 2026-12-24 | T1.5 | Prism AI Workflow checks an approver by assignee (the subject, or `group:<name>` as a role) and by a role, a `permission` claim or a `scope` claim; so a workflow caller carries its groups as roles and its permissions as `permission` claims too. Of Prism AI Workflow's permissions only `prism.workflow.approve`, `.erase` and `.erase-tenant` exist; starting, reading and controlling in process are authorised by the tenant the caller passes, so the map's "start; decide assigned; read instances; control" have no permission strings | L08, section 3.3, when the design is next revised |
| 2026-12-25 | T1.6 | Prism-Agents reads a decider's groups from claims of the literal type `role`, not from the identity's role claim type (which Prism AI Workflow's `IsInRole` reads), so a component caller carries its groups both as `groups` and as `role` claims | L06, section 2.1, when the design is next revised |
| 2026-12-25 | T1.6 | The run plane follows an instance by reading its event log again every 250 ms until the instance ends: Prism AI Workflow has no public in-process reader of its live stream. The agent plane reads a run's tree through the run's handle, which follows the tree to its end whatever `follow` says; without the tree it uses the reader, which honours it | Open item; L06, section 3.4 |
| 2026-12-25 | T1.6 | Both components' `settings.exceeds_deployment` becomes `studio.policy.exceeds_deployment`; a request a plane cannot pass on as it stands (an approval with modification and no arguments, an unknown isolation, a malformed destination) is `studio.plane.invalid_request`, a code L09 does not list; Prism AI Workflow's refusals by state keep the component's terms as `workflow.<kind>` (`workflow.already_terminal`, `workflow.invalid_state`, `workflow.running`) | L09, when the design is next revised |
| 2026-12-25 | T1.6 | Prism-Agents gives no time at which a request was raised: a pending item's `RaisedAt` is the time the run took its waiting status. Prism AI Workflow's domain events are published through its `IDomainEventBroker`, which the host resolves from the messaging adapter; no `IDomainEventPublisher` is registered on its own | This log |
| 2026-12-25 | T1.6 | At T1.6's start the coverage gate did not pass: the plane and extension contracts of T1.1 (Abstractions, 80.7% of lines) and the artefact store's branches of T1.3 (Stores, 72.2%) were under their thresholds. `ContractDefaultsTests` (every contract constructed with what it requires has no null collection) and edge tests of the store bring them to 98.0/94.6 and 96.5/78.6; the gate is run with every work package from here | Corrected in 7f1a3fad |
| 2026-12-25 | T1.7 | The supported range is the component version this build was tested against, embedded from `Directory.Build.props` (the suite's release table does not exist yet), and a version of the same major, not older, is supported. In process, a plane runs its component's own health checks by name: Prism Gateway's are `prism-gateway-*`; every other check that is not Studio's (`prism-studio-*`) is Prism-Agents' or the workflow host's beneath it, so the agent and run planes share one set | L06, section 8, when the design is next revised |
| 2026-12-25 | T1.7 | `Prism.Studio.Testing` is a source project in a new folder `src/Testing`, with its own test project, and architecture rule 11 (only tests reference it; it references Abstractions alone) joins the rules of design 01. `NullContextPlane` is in the Abstractions, so that a host without any context package can register it. The run plane's contract has no workflow of its own until flows arrive (T7); its agent-plane counterpart runs a real agent with a scripted model | Design 01, section 3, when the design is next revised; T7.2 |
| 2026-12-25 | T1.7 | `build.ps1` puts the tier in `PRISM_STUDIO_TIER`, so that the contract tier's shared host (an assembly fixture, which a trait filter does not reach) starts only for that tier; two defects of the script found here are fixed: a step inherited an earlier native exit code, and a tier whose last project had no test of the tier ended the script with exit code 8, which a pipeline step reads as a failure. The pull-request job runs `test-contract`, as document 00, section 7, says from T1.7 | Corrected in 55d26778 |
| 2026-12-25 | T2.1 | Plans are validated by `PlanSchema`, an interpreter of the JSON Schema keywords the embedded schema uses, because rule 2 allows the Abstractions no validation package; the canonical form moved from `Prism.Studio.Canvas` to the Abstractions (namespace kept) so that the runtime, which references no canvas, can version plans, and the workspace's hash is `Canonical.HashFor` (the public-API analyser refuses two overloads with optional parameters). The canvas project holds no code until T5 | Design 01, section 3, and L03, section 1, when the design is next revised |
| 2026-12-25 | T2.2 | Prism-Agents gives a context provider's output to the model as data after the history, never as instructions (its SEC-3), so `InstructionsContextProvider` cannot replace the instructions as L05, section 3.1, says: the instructions keep their references and the provider supplies their values as that data. Only `sys.query` has a value until conversation variables (T3) and the workspace's environment (T6) arrive. Presence and frequency penalties, which Prism-Agents' parameters lack, travel as additional options named as `ChatOptions` names them; the plan's `schemaMode` takes Prism-Agents' output modes (`Native`, `Validated`), and compaction maps `none`, `drop-oldest`/`sliding-window`, `summarise` and `automatic` onto its strategies, the summary written by the agent's own model target | L05, section 3.1, and L01, section 5.1, when the design is next revised |
| 2026-12-25 | T2.2 | `UseArtefacts(reader)` joins `UsePostgreSqlArtefacts`, for tests and an extension's reader, and the runtime references `Prism.Studio.Stores.PostgreSql` for its reader (L05 placed the reader in the runtime; it was written in T1.3 with the store). The parts of later work packages (tools, MCP, guardrails, delegates, handoffs, the sandbox, skills) are refused by name with `studio.runtime.unsupported_part` until they arrive; the start-up check covers the reader, and the node pack's check comes with it (T7.1) | This log |
| 2026-12-25 | T2.3 | Planned tools reach Prism-Agents as one tool provider per agent (`PlannedToolProvider`), not one `AddTool` each, so that a source makes its function for each run with the run's activation (the built-in tools need Prism-Agents' per-run services); `ToolActivation` gained `Agent`. A tool marked `always` becomes an approval rule assigned to `group:studio-deciders`, because Prism-Agents refuses a rule without approvers and a plan names none; the component caller grants that group to a principal that holds `approvals.decide`. The plan's `onOverflow` takes Prism-Agents' values (`Truncate`, `Store`) | L05, sections 3.1 and 7, and L06, section 2.1, when the design is next revised |
| 2026-12-25 | T2.3 | Secret redaction is Studio's own (`ResolvedSecrets`, `StudioSecretRedactor` before the host's redactor), and the http source also takes the credential out of an answer that echoes it; Prism-RAG's pattern redaction is not forked here but with the guardrail pack (T2.5). The catalogue's part of this package is the migration of `secrets` and `tool_credentials` (names only) and `PostgreSqlSecretNames` in the store; the Catalogue module itself is switched on with T8. The outbound guard is the fork of Prism-RAG's (`Prism.Studio.Infrastructure/Http`, ORIGIN.md), with its section `Prism:Studio:Http:Outbound`, configured through `StudioRuntimeBuilder.ConfigureOutbound` | This log; T8.1 |
| 2026-12-25 | T2.4 | PrismAI.Agents.Testing has no MCP double, so the tests serve their own MCP server on loopback (`ModelContextProtocol.AspNetCore`, the version Prism-Agents uses), with Prism-Agents' TLS rule relaxed for loopback as its own MCP tests do. The provider is made when the definition is built, as L05, section 3.1, says, so the tool list is the one listed at build; a definition is built once per artefact, and a changed list takes effect for a new version | This log |
| 2026-12-25 | T2.5 | A guardrail's identifier, its action on a finding (`onFinding`) and the agent's output schema reach a factory through `GuardrailActivation` (three new members), since `IGuardrailFactory.Create` takes the settings alone; `length.limit` estimates tokens at four characters, and `injection.detect` judges the input and tool calls' arguments (Prism-Agents has no stage for a tool's result, so injected data is caught when it would leave in a call). An input guardrail's block refuses the run at its start (`RunRefusedException`, `guardrail.blocked`), which is Prism-Agents' behaviour. The personal-data patterns are forked as `PiiPatterns` (ORIGIN.md), not as a redactor | L05, section 8, when the design is next revised |
| 2026-12-25 | T2.6 | Prism-Agents applies a handoff's history rule to the agent that reads the stored conversation: the target of a handoff sees only the user's message on the turn of the handoff, and the session's next turn is read by the agent the request names. The runtime test shows the rule there (`DropHandoffCalls` hides the handoff call, `KeepAll` keeps it) rather than at the target on the first turn; the plan's `handoffHistory` is the rule of the agent whose plan it is | L05, section 3.1, when the design is next revised |
| 2026-12-25 | T2.7 | The migration is `0005_runtime.sql` (0004 holds the secrets' names of T2.3), and `IRunEffectLedger` with `IdempotencyKeys` sit in the Abstractions so that the store implements them without referencing the runtime; the ledger takes the workspace with each call for its row-level security. The http tools keep the stable `Idempotency-Key` of T2.3 and do not write the ledger: Prism-Agents journals a tool call itself. The phase's exit runs the full fixture without `context` (no context nodes before T10), `skills` (T8.4) and `mcp` (shown in T2.4), and without its cost budget, which Prism-Agents refuses on an unpriced model | L05, section 5, and the phase's exit, when the design is next revised |
| 2026-12-25 | T3.1 | The migration is `0006_apps.sql` (0005 is the runtime's of T2.7). Each monthly partition gets the parent's forced row-level security, since default privileges would give the application role a partition as a table of its own; a row beyond the made partitions is refused rather than kept in a default partition, so that a missing partition job is seen. The module's stores are Npgsql code over `StudioDataSource` (the EF Core base waits for T4.1). `IRunLinkStore.BeginAsync` takes the session, appends the user's message and writes the link in one transaction, which L07's runner (T3.2) needs. The publish command is part of the operator tool `prism-studio` (the migrator host), with an empty owner until users exist (T4.1) | L02, section 6, and L07, section 1, when the design is next revised |
| 2026-12-25 | T3.2 | `StartedRun` carries the run, its session, its component and its principal; its event stream comes with the projection (T3.3) and the stream (T3.4). Rate limits arrive with T4.8 and named grants with T4.2 (a member is refused by an app of named access until then); a member's session party is the user when the subject is `user:<uuid>`, otherwise a visitor of that subject, until identity arrives (T4.1). A request repeated under its key with a different body is refused with `studio.idempotency.mismatch`, a code L09 does not list. Only the live version can be named until design versions exist (T5.6) | L07, section 1, and L09, when the design is next revised |
| 2026-12-25 | T3.3 | Prism-Agents keeps a run's final text on its record, not in its events, and does not store transient deltas: the projector reads the outcome through a function of its context (the agent plane's run info gained `Output`, `StructuredOutput` and `Cost`), and the end of a turn's `usage` comes from `run.completed`'s totals rather than a sum of `model.completed`. A snapshot is sent on a reconnection inside a step that has produced text in the events read; Prism-Agents' record has no text of an answer in progress. The coverage merge now leaves out reports older than the newest source change, after a stale report of T1.7 read as a fall in coverage | L07, sections 4.1 and 4.3, when the design is next revised; corrected in 1333292a |
| 2026-12-25 | T3.4 | The follower's hold on a run is a job of the queue `apps.follow` (kind `run.follow`), leased and renewed, rather than a lease named by the run identifier; a job whose stream closes before the run ends (a run that waits for an answer or an approval) goes back to the queue and is followed again. Each row of a turn is written once by an identifier derived from the run and the component's event identifier (`AppendOnceAsync`), not by session and ordinal. A client's stream shows content unless the user has neither `runs.read_content` nor `runs.start`, until T4.2 brings the content grant. `cancelOnLeave` is an option in the app's settings (`App.SetOption`), counted across instances in a table of its own, `run_watch` (migration 0007), with a sweep in the apps role's maintenance for an instance that stopped within the grace. `IRunLinkStore.BeginAsync` takes a new session, so that a new session costs no transaction of its own before the component's call | L07, sections 3 and 6, and L02, section 6, when the design is next revised |
| 2026-12-25 | T3.4 | The overhead benchmark (STU-PERF-4) is a test of the `Load` tier in `Prism.Studio.Apps.Tests` (`OverheadBenchmark`), run by hand until `test-load` arrives (T12.5). On the developer machine (PostgreSQL in Docker Desktop on Windows) Studio's time before the call is 23 ms at the median and 42 to 108 ms at the 95th percentile, nearly all of it the database's: three transactions (four with an idempotency key), the last of four or five statements, at 5.4 ms for a bare transaction on that machine. The baseline is recorded in `tests/fixtures/benchmarks/stu-perf-4.json`; the test holds the median, counted in bare transactions, within half as much again, and the 50 ms is asserted only on the reference environment (`PRISM_STUDIO_REFERENCE_ENV=1`) | T12.5 |
| 2026-12-25 | T3.5 | Until sign-in (T4.1) and API keys (T4.7), a caller is named by a development key: `Prism:Studio:Development:Keys`, each a bearer value of at least 24 characters naming a workspace and either a member (subject, role, groups) or a key (subject, apps), compared by SHA-256 in constant time, refused by a host in the environment Production. `IWorkspaceContext` carries the key's apps (`KeyApps`, `IsKey`). A viewer reads only the runs they started and a builder or above every run of the workspace's apps, until ownership and grants arrive (T4.2); a key reads the runs of the apps it may use; the starter of a run may cancel it, which the component is asked as the app | L08, sections 1 and 3, when the design is next revised; ended by T4.1 and T4.7 |
| 2026-12-25 | T3.5 | The wire as built: a refused body is `400 studio.validation` with `errors` by field, and an error nobody foresaw is `500 studio.internal`, two codes L09, section 6, does not list; a component's refusal passes through with its code and `retryable`, and `Retry-After` when it names one. `wait` is at most `PT2M`. A start's `202` and `200` both carry `{ run, events }`, the `200` with `output`; `usage` carries the cost in USD alone until usage by model arrives (T11), and `links` the events alone until the trace (T11) and the canvas (T5). An inbox identifier is `ag:` and the base64url of the run and the component's request, so that it is one path segment; an item carries no app, design, title, policy or expiry until T9 and T11. `POST /runs/{run}/inputs/{requestId}` takes `{ values }` and refuses a second answer with `studio.inbox.already_decided`. The description is OpenAPI 3.1, pinned since .NET 11 writes 3.2 by default, at `/openapi/v1.json` | L09, sections 3, 3.4 and 6, when the design is next revised |
| 2026-12-25 | T3.5 | The API conventions taken from Prism-RAG are the endpoint modules and the problem mapping (`Prism.Studio.Infrastructure/Api`, ORIGIN.md); paging, entity tags, request protection and web security wait for the packages that first need them. The run routes are in the new project `Prism.Studio.Server`; Operate is switched on with the inbox, its contracts project still receiving. The host maps the API and the inbox for the roles design and apps, and the apps role's follower and maintenance; composing the runtime in the host is left to T3.6 | Document 00, section 2, when the design is next revised |
| 2026-12-25 | T3.6 | The host runs as a process on the developer's machine with PostgreSQL in a container, not in a container itself, until the images arrive (T12.4); the scripted model is an endpoint of the test that speaks OpenAI's chat completions, behind Prism Gateway's `openai` connection. `RuntimeAloneTests` is a component test of the host's composition, which shows the plan resolved; `AppsAloneTests` is an end-to-end test. The host composes the runtime pack for the role runtime (`AddPrismStudioRuntime` with the PostgreSQL artefact reader and `Prism:Studio:Http:Outbound`), and, since Prism-Agents' durable host then needs a key provider, Prism-Agents' development key provider over `Prism:Studio:Runtime:ContentKey` (base64, at least 32 bytes), or over a key of the process outside production. A member reads a run by role, whatever the app's access; the app's principal holds `runs.read_content` in Prism-Agents, beyond L07, section 8, so that an API app returns the answer of the run it started | L07, section 8, and L11, section 2, when the design is next revised |
| 2026-12-25 | T4.4 | Built before T4.3: changing the policy and reading its history need the role administrator or owner, read from the workspace context, not IPermissionService.CheckAsync(ManagePolicy). Keys are refused. | T4.3 replaces the role check with the permission |
| 2026-12-25 | T4.4 | EffectivePolicy is flat (MaxRisk, AllowedTools, SandboxAllowed, …) rather than the shape of WorkspacePolicy. 'Nothing null' cannot hold for a list that neither level narrows, which means 'every one': such a list stays null. Sandbox.WidestLimits is a typed SandboxLimitSettings, not a JsonElement, and the deployment's approval floors use the type ApprovalRules | Design L08, section 4, to follow |
| 2026-12-25 | T4.4 | List entries are patterns: exact, prefix/* (a connection's models) and *.domain (a domain's hosts). Two lists combine to what each allows that the other allows too. The design does not say how patterns combine | Design L08, section 4.2, to follow |
| 2026-12-25 | T4.4 | A new error code, studio.policy.version_changed (412), for PUT /policy with a stale If-Match. The version is also the ETag | Design L09, section 6, to follow |
| 2026-12-25 | T4.5 | Built before T4.2 and T4.3: no route creates a workspace (POST /workspaces and its owner from sign-in arrive with T4.2); the single-mode bootstrap creates through WorkspaceLifecycle and the saga, so that its workspace is provisioning until the components have it. Suspension and resumption are service members without the operator's routes (T4.2). DELETE /workspaces/{workspace} needs the role owner, not the permission DeleteWorkspace (T4.3) | T4.2 and T4.3 |
| 2026-12-25 | T4.5 | The operation resource is a table, workspace_operations, without a foreign key to workspaces: it is kept after a deletion as its receipt, with each step's outcome and each component's report, and GET /provisioning answers state deleted with it. The deletion's scan of every Studio table excludes it by name (WorkspaceRows.Kept) | Design L06, section 6, to follow |
| 2026-12-25 | T4.5 | IAgentPlane gains SuspendTenantAsync, ResumeTenantAsync and GetOperationAsync, which suspension and the following of Prism-Agents' deletion need; the fakes gain a deletion that waits and a run plane that refuses to erase a running instance | Design L06, section 3.2, to follow |
| 2026-12-25 | T4.5 | Studio's rows are deleted in one transaction: the tables with a workspace column are found in the catalogue, so that a table added later is not forgotten, and deleted in passes until the foreign keys allow, then workspaces; the design has a transaction for each table group. Step 4 (context bindings) records that there is none until T10. The targets agents-approvals and workflow are applied without a call until T4.6 and T7 | T4.6, T7, T10 |
| 2026-12-25 | T4.5 | Prism-Agents carries out a tenant's deletion in its retention pass, which runs only in a process where Prism:Agents:Retention:Interval is set and needs its management login (Prism:Agents:Stores:PostgreSql:ManagementConnectionString). The host sets the interval to an hour when the login is configured and the deployment sets none; without the login, a workspace's deletion waits at Prism-Agents' step and says so | T12.4 documents the login |
| 2026-12-25 | T4.5 | The outbox writer takes the transaction's own tenant when no ambient scope names one, so that a saga working by BeginForAsync writes its events for the workspace | Code only |
| 2026-12-25 | T4.6 | The projector is the saga's applier: SettingsProjector is the IProvisioningApplier of T4.5's row protocol (locked with SKIP LOCKED, the wanted version read first and the row left pending when it moved). The row stays locked during the component's call, so a change that arrives meanwhile waits for the lock and then raises the wanted version, which leaves the row pending as the design asks | Code only |
| 2026-12-25 | T4.6 | Desired(agents) projects the tools allowed, the risk ceiling and the hosts of http_fetch, the sandbox's least isolation and widest limits, the limit ceiling and content capture. The least isolation is left unset where the policy does not raise it above SharedKernel, and a ceiling with no limit is left unset, so that Prism-Agents' deployment applies: writing the lowest values would be refused as wider than a stricter deployment. MCP servers, sandbox profiles, retention and the Prism-RAG connection join with their tables (T8.3, T8.5, T10). Prism-Agents' approval rule has no OnExpiry: the policy's is not projected | T8.3, T8.5, T10 |
| 2026-12-25 | T4.6 | The target workflow is applied without a call until flows are live (T7). Prism-Agents enforces a lowered risk ceiling by refusing to start a run of an agent that has a tool above it, not by refusing the call: the runtime test asserts that | T7 |
| 2026-12-25 | T4.7 | Built before T4.3: a key's scope of permissions is stored and shown but not yet enforced beyond its apps, and its optional user is a column without a route to set it; managing keys and secrets needs the role administrator or owner, and making an embed token the role builder, read from the workspace context | T4.3 |
| 2026-12-25 | T4.7 | An embed token is a caller of its own kind (CallerKind.Embed): it opens exactly its one app, whatever the app's access, and nothing else; tokens are made at POST /embed-tokens with the app in the body, which the design does not name. Every visitor of one token is one principal (embed:<prefix>) until visitors have an identity of their own | T9 (open item) |
| 2026-12-25 | T4.7 | ISecretWriter takes no transaction, so that a provider outside PostgreSQL can implement it: the secret's row is written first, then the value. The Data Protection provider keeps values in secret_values, protected with a purpose that names the workspace, and the host's key ring in host_data_protection_keys (created here, not by T4.1's 0006_identity, which adapts). StudioSecretProvider sits in front of the host's ISecretProvider and falls back to it | T4.1 adapts its migration |
| 2026-12-25 | T4.7 | Prism-Agents' content keys are Studio's (StudioContentKeyProvider over content_keys, each a data key for a workspace and purpose wrapped by Data Protection), in place of the development provider unless Prism:Studio:Runtime:ContentKey is set; the system tenant's keys are kept under the name system. Service tokens are built and signed without a JWT library (ES256, P-256); the keys are in signing_keys, which joins L02, section 9's list of tables that are not a workspace's | Design L02 and L06, to follow |
| 2026-12-25 | T4.7 | Migration 0010 also gives workspace_operations an identity column, seq, by which operations are ordered: two made in one instant had no order (a fix of T4.5, found by a deletion test with a frozen clock) | Code only |
| 2026-12-25 | T4.8 | Built without RAG-C3.5: the moved audit views and export and Platform's workspace export and deletion-completeness code are not here; Studio's audit records, the outbox, its delivery and the rate limits are. The sign-in, member and grant records arrive with T4.1 to T4.3 | RAG-C3.5, T4.1 to T4.3 |
| 2026-12-25 | T4.8 | The table is asked in batches: an instance takes about a second's share of the limit (the limit over the window's seconds, at least 1) and admits from its bucket until it runs out, so that the count of grants in a window never passes the limit across instances. The limits applied now are an app's and a caller's of an app, in the runner's admission after authorisation, and a key's, in the workspace middleware; publications, tests and sign-in join with their routes (T6.5, T5.8, T4.1). Old windows are purged by the limiter itself | T4.1, T5.8, T6.5 |
| 2026-12-25 | T4.8 | A process without the agent plane writes its audit records to audit_outbox (OutboxAuditor); the runtime host delivers them under the lease audit-delivery, one chain stopping at a record that failed until it succeeds. DELETE of a workspace records studio.workspace.deleted with the outcome requested at once, and the saga's closing record with success; studio.policy.changed carries the version and a JSON Patch of the policy. A system scope is still recorded in the log only: auditing each would flood the trail with the saga's and the delivery's own passes | Design L08, section 7, to follow |
| 2026-12-25 | T13 | Owner's decision: the web client is Studio's own, written in React and TypeScript to the new design 12 (user interface) and the rewritten L10, not Prism-RAG's moved (STU-ORG-1 no longer covers the client, and RAG-C3.1 is no longer needed). A new phase T13 (13 packages, 19 engineer-weeks) builds every screen end to end, against a mock server for routes not yet served; T5.7, T5.8, T8.6 and T10.7 are removed and their requirements carried by T13; T9.2, T10.2 and T11.1 to T11.5 keep their server parts only; T12.1 and T12.5 now depend on T13. The plan has 96 packages and 112.5 engineer-weeks | Design 12, L10, implementation phase T13 |
| 2026-12-25 | T8.5 | Built before T6.1: a required guardrail choice is listed for the compiler (RequiredAsync), but the test that it appears once in every compiled agent plan, and CNV-606, wait for the agent compiler; CNV-604 (a design naming a profile outside the policy) waits for the validator's references (T5.4, T5.5) | T6.1, T5.5 |
| 2026-12-25 | T8.5 | The projection notifier raises the wanted versions in a transaction of its own after the catalogue's change commits, not in the change's transaction (L06, section 5): the Catalogue module cannot share the Workspaces module's transaction. A crash between the two leaves the targets as they were until their next change. The notifier resolves its triggers at the call, to break a dependency loop through the saga and the settings projector | T12.5 (review with the requirement suites) |
| 2026-12-25 | T8.5 | SandboxTryTests do not refuse a destination outside the profile's list in Studio: Studio checks the list's form at save and Prism-Agents enforces it in the sandbox; the end-to-end check belongs with the runtime suites | T12.5 |
| 2026-12-25 | T8.5 | Migration 0012 is guardrails, sandboxes and prompts, a number the plan gave T8.2; the Catalogue module was switched on here, ahead of T8.1 to T8.4, and those packages take the next numbers. Started new: nothing of Prism-RAG's C3.5 sandbox administration was needed | T8.1 to T8.4 |
| 2026-12-25 | T13.1 | TypeScript 5.9.3, not 7: openapi-typescript 7.13 accepts TypeScript ^5 only and typescript-eslint 8.77 below 6.1. L10, section 1, corrected; the move waits for those two | L10 |
| 2026-12-25 | T13.1 | PendingRoutes.test.ts checks the pending routes against design 08's route tables, which L09 names as the list of every route, not against L09; it also fails when the package that serves a pending route is done. Vitest's settings are in vite.config.ts, not a vitest.config.ts; ProductionBundleTests is the build's bundle check in scripts/size.mjs, which fails web-build. L10 and the plan corrected | L10, plan T13.1 |
| 2026-12-25 | T3.5 | The committed description declared no {workspace} path parameter (the middleware resolves it; no handler binds it), so a client generated from it could not name the workspace. Found by T13.1: StudioServer.DeclarePathParameters declares every template parameter, and ApiDescriptionTests holds it | T13.1 |
| 2026-12-25 | T13.1 | The host serves the client's files from one fallback endpoint, not the static-file middleware, which steps aside once routing has chosen the fallback; a missing asset and an unknown API path are both a studio.not_found problem | - |
| 2026-12-25 | T13.2 | The preferences store is lib/preferences.ts, not app/: ui/ keeps a panel's size and a grid's columns there without importing app/. The problem-code map, the address-held filters (useUrlState) and the palette's matching are in lib/ too. L10, sections 2 and 9, corrected | L10 |
| 2026-12-25 | T13.2 | To hold the shell's budget, the command palette, the shortcuts dialog, the toaster (toasts asked for earlier wait for it), the banners, the narrow-screen drawer and the switcher's search load on demand, and the account button shows initials rather than Fluent's Avatar. L10, section 13, corrected | L10 |
| 2026-12-25 | T13.2 | vitest-axe supplies the matcher; the check itself calls axe-core directly (src/test/a11y.ts), since importing vitest-axe's configureAxe into a test file failed under Vitest 5. Contrast is left to the browser tier, as jsdom computes no colours | - |
| 2026-12-25 | T13.2 | The mock server gains test doubles for served routes the client uses (the inbox), answering in tests and dev:mock and never against a host; Me gains isOperator, which design 12 section 3 needs for Admin and L09 does not yet name | T4.1 |
| 2026-12-25 | T13.3 | The identity routes design 08 named only as /auth/* and /me are typed as pending (options, the second factor, passkeys, forgotten password, OpenID Connect, profile, sessions, passkeys and the authenticator app of an account), with groups' items and POST /provisioning:retry; design 08 section 2.1 and L09 section 6 (studio.auth.sign_in_failed) corrected | design 08, L09 |
| 2026-12-25 | T13.3 | Choosing and creating a workspace live at /workspaces (outside the shell, in features/auth); / opens the last workspace, else the only one, else that list. The session's contexts moved to lib/session.ts so that features read the workspace and role without importing app/ | L10 |
| 2026-12-25 | T13.2 | Found by T13.3: a dialog opened from a menu item, or from another dialog, kept an aria-hidden from Fluent's focus manager and focus could leave it. Menus now run their actions once closed, and the dialogs hold focus and stay visible to assistive technology while open | T13.3 |
| 2026-12-25 | T13.4 | The gallery's items are typed as templates of one kind with a document (GalleryTemplate) and the gallery takes ?kind=; the models catalogue's items as ModelEntry. Releases have no route to list them (design 08 names only POST), so the Releases tab explains a release and offers Publish several | - |
| 2026-12-25 | T13.4 | Until the canvas of T13.5, a design's page shows the design, its draft's size and, while the draft is empty, its kind's templates, one of which becomes the draft's first save | T13.5 |
| 2026-12-26 | T13.5 | The server's validator (T5.5) and its golden documents do not exist yet (phase T5 has not started), so the client is first: its passes 1 to 4 are written from L03, and the golden documents with their expected findings and a fixture catalogue are under tests/fixtures/canvas for T5.5's ValidatorParityTests to read. rules.ts is written by hand until RuleCatalogue generates it. Kind-specific rules read descriptor hints (role, uiHints port, single, teamRole, lane, stage, stageRequired, source, route, bodyScope, answers); T5.3's descriptors must carry them | T5.3, T5.5 |
| 2026-12-26 | T13.5 | The settings panel is Studio's own schema form, not @rjsf/core: rjsf's validator compiles schemas with new Function, which the content security policy forbids, and validation is the canvas's passes 3 and 4. L10 section 6.6's editors are there for templates, references, rules and designs; models, catalogue items, credentials, cron, code and secrets fall back to plain fields until their pickers (T13.6, T13.9) | L10 |
| 2026-12-26 | T13.5 | The command registry moved to lib/commands.ts so that the canvas registers its shortcuts without importing app/; DesignDocument in pending.ts takes L03's form (edges from, to, port; variables by scope) | L10 |
| 2026-12-26 | T13.6 | A node's input and output for the overlay travel as optional fields of node.started and node.completed, which L09 section 4 now lists; restoring a version replaces the draft on the client as one undoable change saved like any other, rather than calling …/versions/{n}:restore; drafting instructions streams from the playground's completion route with the agent's model; the policy's findings are the server's validation findings with a rule (passes 5 and 6), read when the publish dialog opens; the component tests are .test.tsx because they render | L09 |

## 6. Open items

| Item | Found by | Owner | State |
|---|---|---|---|
| Whether the owner confirms decisions S1 to S10 of the requirements, on which every phase rests | Plan | The owner | Open |
| Whether Prism-RAG's fixed-point tag exists when T0.6 starts, or T0.6 forks from the head of `master` and re-bases | Plan | T0.6 | Open |
| Whether the two timed studies of STU-UX-1 and STU-UX-2 are run with people outside the team, and by whom | T12.5 | The owner | Open |
| The run plane polls Prism AI Workflow's event log to follow an instance; a live in-process reader would remove the delay of up to 250 ms | T1.6 | Prism AI Workflow | Open |
| STU-PERF-4 is not met on a developer's container at the 95th percentile: three transactions precede the component's call (the app, the workspace's state and the link; a fourth, the idempotency claim, when a key is sent). Setting the tenant in the same round trip as the first statement, or caching the workspace's state for a few seconds, would halve it; measured on the reference environment at T12.5 | T3.4 | T12.5 | Open |
| A key provider for content at rest over a key service or the Data Protection key ring, so that a production host can run the runtime role: Prism-Agents refuses its development provider in production, and Studio's redactor needs one under the durable host | T3.6 | T4.7 | Closed in T4.7 (d2510afe): StudioContentKeyProvider |
| POST /policy:preview (L08, section 4.3; STU-GOV-2): the apps a policy about to be saved would affect, read from the plans of live versions | T4.4 | T6.5 | Open |
| PolicyCheck does not check MCP hosts: an MCP plan names its server, not its address, until the catalogue's MCP servers arrive | T4.4 | T8.3 | Open |
| A deployment that deletes workspaces needs Prism-Agents' management login (ManagementConnectionString) and a host with its retention pass; without them a deletion waits at Prism-Agents' step | T4.5 | T12.4 | Open |
| The development command (dev publish-plan) still makes its workspace active directly, without the saga, so that the first milestone's test publishes before the host starts | T4.5 | T4.2 | Open |
| Every visitor of an embed token is one principal (embed:<prefix>) and can read the runs of that app that another visitor of the same token started, until visitors have an identity of their own | T4.7 | T9.2 | Open |
| A deployment protects the host's Data Protection key ring at rest (a certificate or a key service), since it wraps secrets' values, signing keys and content keys | T4.7 | T12.4 | Open |
| RAG-C3.5's moved audit views and export, and Platform's workspace export and deletion-completeness code, to be joined to the audit trail and to the saga of T4.5 | T4.8 | T4.8 (after RAG-C3.5) | Open |
| The embedded page's frame-ancestors are 'none' until the public routes supply the embed token's origins (L10, section 12) | T13.1 | T9.2 | Open |
| A host of the role design alone does not start: RunRoutes needs the apps role's IAppRunner. WebClientRoleTests use design,apps | T13.1 | T12.3 | Open |
| style-src 'self' with Fluent UI's run-time style insertion is to be confirmed in a browser against the host | T13.1 | T13.13 | Open |
| The forgery token's cookie is named prism-studio-csrf by the client (api/client.ts); the sign-in of T4.1 issues it under that name | T13.1 | T4.1 | Open |
| The client's build is not yet copied into the host's output or image (StudioWebClient looks for web/ beside the assemblies, or Prism:Studio:Host:WebClient:Path) | T13.1 | T12.4 | Open |
| The scan target checks the .NET packages' licences only; L10, section 1, has it check the npm dependencies' too | T13.1 | T13.13 | Open |
| The Playwright journey e2e/start.spec.ts is written and not yet run: browsers are not installed here, and test-browser arrives with T13.13 | T13.1 | T13.13 | Open |
| Vitest 5 started without its runner ('Vitest failed to find the runner', every file failed before any test). Found by T13.3: a working directory spelled with a lower-case drive letter (c:\, as some shells and editors start) makes Node load Vitest twice, once under each spelling. `npm test` now starts Vitest through scripts/vitest.mjs, which spells the drive in upper case first; build.ps1's retry is removed | T13.2 | T13.3 | Resolved |
| The shell is 245.2 KB compressed against its budget of 250 KB: little headroom for what later packages add to it | T13.2 | T13.13 | Open |
| MarkdownView renders CommonMark without GitHub's tables and strikethrough (remark-gfm is not a dependency); a model's tables come through as text | T13.2 | T13.7 | Open |
| Stat, Sparkline and Chart of L10 section 4 (Recharts) are not built: no screen of T13.2 uses them | T13.2 | T13.11 | Open |
| The command palette searches the lists in the cache until GET /search exists (L10, section 8) | T13.2 | T11.5 | Open |
| The settings sections Workspace, Keys and embed tokens, Policy and Retention introduce themselves until built | T13.3 | T13.10 | Open |
| Passkey sign-in and registration are tested against a stand-in authenticator; a real one is to be tried in the browser tier | T13.3 | T13.13 | Open |
| A list of a solution's releases needs a route (GET /solutions/{solution}/releases); design 08 has none | T13.4 | T6.6 | Open |
| An export arrives as a file in the operation's result; a large export that finishes later is to be fetched from the operation (T12.1 fixes its shape) | T13.4 | T12.1 | Open |
| A container's body is kept inside the container node and not yet drawn as a sub-canvas; the flow's body editing arrives with the four kinds. T13.6 did not build it: moved to T13.13 | T13.5 | T13.13 | Open |
| After an accepted save the server's validation (passes 5 to 7, POST draft:validate) is not yet called; the checklist shows the client's passes only. T13.6 calls it after each accepted save and adds what the client did not find, with the server's message | T13.5 | T13.6 | Resolved |
| Alignment guides while dragging, double-click rename in place and the search on the canvas (Ctrl F) are not built; snapping, the panel's name field and the palette's search stand in | T13.5 | T13.13 | Open |
| STU-PERF-1's benchmark (200 nodes interactive in 1.5 s, a drag at 50 frames a second at 500 nodes) runs in the browser tier | T13.5 | T13.13 | Open |
| Drafting instructions sends its brief from the client to the playground route; a server route for drafting and improving prompts (design 12, section 6.9) would own the brief | T13.6 | T8.4 | Open |
| Publish sets each chosen app live with PUT /apps/{app}/live after publishing; L09 has no single call that publishes and sets live, so a failure part way leaves some apps on the older version | T13.6 | T6.6 | Open |
