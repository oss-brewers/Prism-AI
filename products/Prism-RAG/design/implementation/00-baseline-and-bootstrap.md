# 00 — Baseline and Bootstrap

Where the plan starts, what it leaves behind, and the mechanics every work package uses: the branch, the commands, the gates, and the rules for moving and deleting code.

## 1. The starting point

The solution `products/Prism-RAG/Prism-RAG/PrismRag.slnx`, as read on 2026-12-24. Lines are of C# source without generated migrations.

| Area | Projects | Lines | Tests |
|---|---|---|---|
| Building blocks | `PrismRag.SharedKernel`, `.Abstractions`, `.Abstractions.Agents`, `.Infrastructure`, `.AI`, `.Plugins.Sdk`, `.ServiceDefaults` | 34,600 | `PrismRag.SharedKernel.Tests`, `.Abstractions.Tests`, `.Infrastructure.Tests`, `.AI.Tests` |
| Migrations | `.Infrastructure.Migrations.Postgres` (48,000 generated lines), `.Migrations.MySql` (23,800) | — | `PrismRag.Migration.Tests`, `.Migrator.Tests` |
| Knowledge modules | Knowledge, Ingestion, Compilation, Retrieval, Memory, Connectors, each with a contracts project | 31,000 | One test project for each |
| Other modules | Agents, Conversations, Channels, Identity, Models, Platform | 39,000 | One test project for each |
| Plugins | 60 projects in 17 folders | 60,000 | One test project for most; `PrismRag.Conformance` and its tests |
| Hosts | Api, Worker, Migrator, ParserHost, SandboxExecutor, Cli, AppHost | 9,700 | `PrismRag.Api.Tests`, `.Cli.Tests`, `.ParserHost.Tests`, `.SandboxExecutor.Tests`, `.Deployment.Tests` |
| Adapters | A2A, AgUi, Declarative, Common | 1,400 | `PrismRag.Adapters.Tests` |
| Clients | `PrismRag.Client`, TypeScript, Python | — | `PrismRag.Client.Tests` |
| Web client | `src/Web/prismrag-web` | 42,100 (TypeScript) | Vitest, in place |
| Cross-cutting tests | — | — | `PrismRag.ArchitectureTests`, `.Security.Tests`, `.E2E.Tests`, `.LoadTests`, `.Evaluation` and its tests, `.FrameworkProbe`; `tests/eval`, `tests/fixtures` |

| Fact | Value | Matters for |
|---|---|---|
| Target framework | `net10.0`, SDK 10.0.400 | C0.6 |
| Microsoft Agent Framework | 1.28.0, referenced by `.Abstractions.Agents`, `.AI`, the adapters, and through them by Ingestion, Compilation and Connectors | C1.4, C1.8, C3.2 |
| `Microsoft.Extensions.AI` | 11.0.1 | C0.6: Prism Gateway needs 11.1.0 |
| Files of the kept code that name `WorkspaceId` | 115 | C6.1 |
| Files of the knowledge modules and the infrastructure that use `IWorkspaceContext` | 24 | C1.1 |
| Files of the knowledge modules and their plugins that use `IModelResolver` | 20 | C1.2 |
| Files of `PrismRag.Infrastructure` that use the Identity, Platform or Models contracts | 14: `Api/ApiConventions.cs`, `EndpointModules.cs`, `EndpointSecurity.cs`, `Idempotency.cs`, `QuotaAdmission.cs`, `RegistrationSetting.cs`, `RequestProtection.cs`; `Jobs/JobWorker.cs`; `Sandbox/SandboxAccess.cs`; `Tenancy/TenancyServiceCollectionExtensions.cs`, `WorkspaceResolutionMiddleware.cs`, `WorkspaceScope.cs`; `Text/TokenBudgeting.cs`, `TokenCounters.cs` | C1.1 to C1.3 |
| Files of the Ingestion module that use `PrismRag.AI` | 9: `Application/IngestionService.cs`, `IngestionWorker.cs`, `Pipelines.cs`, `PipelineTests.cs`; `IngestionModule.cs`; `Pipeline/Compiling.cs`, `Enrichment.cs`, `PipelineNodes.cs`, `StageResults.cs` | C1.4 |
| Files of Compilation and Connectors that use `PrismRag.Abstractions.Agents` | 1: `Connectors/Application/DataSources.cs`. Compilation has the project reference and no use | C1.8 |
| Pipeline for the monorepo | None for this product: `.github/workflows` has files for Prism-Agents and Prism Gateway only | C0.4 |
| State of the platform's own plan | 131 work packages: 19 done, 112 in review. Not verified by this plan's authors: C0.1 does that | C0.1 |

## 2. The target

[Design 01](../design/01-solution-structure-and-conventions.md), section 2, lists every project of the target. In one table, by what happens to each project of today:

| Project or folder | Becomes | In |
|---|---|---|
| `PrismRag.SharedKernel`, `.Plugins.Sdk`, `.ServiceDefaults` | Stay | — |
| `PrismRag.Abstractions` | Stays; gains the access, model, hosting, template, function and strategy contracts; loses `Sandbox/`, `Channels/`, the model-provider parts of `Models/` | C1.1, C1.2, C3.6, C4, C5 |
| `PrismRag.Abstractions.Agents` | Dissolved: node and tool contracts to Studio, the workflow host port deleted | C1.8, C3.2, C3.6 |
| `PrismRag.Infrastructure` | Stays; loses its references to module contracts, `Sandbox/`, and the workspace middleware | C1.1 to C1.3, C3.4 |
| `PrismRag.AI` | Dissolved: `Canvas/` to Studio; `Agents/Citations.cs` to Retrieval; `Context/` to Prism-Agents' connection package; `Skills/` to Studio; `Runs/`, the rest of `Agents/`, `Conversations/` deleted or moved | C1.6, C3.2, C3.6 |
| Modules Knowledge, Compilation, Retrieval, Memory, Connectors | Stay, changed | Throughout |
| Module Ingestion | Stays; `Pipeline/` and `Application/Pipelines.cs`, `PipelineTests.cs` replaced | C1.4, C4.4 |
| Module Templates | New | C1.7, C4 |
| Module Access | New, from Identity's keys and grants | C3.4, C6.2 |
| Module Platform | Reduced | C1.3, C3.5 |
| Modules Agents, Conversations, Channels, Identity | To Studio | C3.3, C3.4 |
| Module Models | Deleted; the playground to Studio | C2.3, C3.3 |
| `Plugins/Models`, `Plugins/Sandbox`, `Plugins/WorkflowHost` | Deleted | C2.3, C3.6 |
| `Plugins/Nodes`, `Plugins/Channels`, `Plugins/Tools` other than retrieval | To Studio | C3.2, C3.3 |
| `Plugins/Tools/PrismRag.Plugins.Tools.Retrieval` | Its operations into the Retrieval module; the plugin deleted | C1.6 |
| Every other plugin folder | Stays | — |
| `Plugins/Processing/PrismRag.Plugins.Functions`, `Plugins/Retrieval/PrismRag.Plugins.Strategies` | New | C4.5, C5 |
| `Adapters/*`, `Hosts/PrismRag.SandboxExecutor`, `Hosts/PrismRag.AppHost` | Deleted (the application host is rebuilt for four hosts in C7.3) | C3.6 |
| `Hosts/PrismRag.Api`, `.Worker`, `.Migrator`, `.ParserHost`, `.Cli` | Stay, trimmed | C3.6, C6.6 |
| `Server/PrismRag.Server` | New: the route groups and the MCP server, out of the API host | C6.6 |
| `Web/prismrag-web` | To Studio | C3.1 |
| `.Infrastructure.Migrations.MySql` | Deleted | C0.8 |
| `.Infrastructure.Migrations.Postgres` | Replaced by one baseline | C7.1 |

## 3. Prerequisites from outside

| Name | What it is | Needed by | State on 2026-12-24 |
|---|---|---|---|
| The owner's decision 1 | That the platform as built is tagged and not released as Prism-RAG 1.0 (change document, section 9) | C0.2 | Open; taken on 2026-12-26, when the owner asked for the plan to be built, and stated by the owner on 2026-12-30 as a decision taken before release |
| `GW` | Prism Gateway's packages (`PrismAI.Gateway.Abstractions`, the engine, the PostgreSQL store, `PrismAI.Gateway.Testing`) restorable from a local feed, as Prism AI Workflow and Prism-Agents restore them | C0.6 (versions), C2.1 | Built; 1.0.0 since 2026-12-29 (79fcbe0b), before that 1.0.0-alpha.1; a local feed exists at `products/Prism-Gateway/build/local-feed` |
| `STU-T0` | A solution in `products/Prism-Studio` with empty receiving projects that build (Prism AI Studio's phase T0) | C3.1 | Not started; holds since 2026-12-25 (Studio's T0.5, 20e534a9) |
| `AG-RAG` | Prism-Agents' connection package implements `IAgenticRetriever` and `ISkillScriptRunner` | Acceptance of C5.7 in a host with Prism-Agents. The package itself needs only the interfaces | Not started |

No work package waits for a release of another component. `GW` is a local feed; `STU-T0` is a folder that builds; `AG-RAG` gates one acceptance test.

## 4. The branch

| Topic | Rule |
|---|---|
| Where the work is done | A long-lived branch of the monorepo, `prism-rag/context-layer`, cut at the tag of C0.2. The platform's own rule, that changes go straight to `master`, is suspended for this plan, because the carve-out leaves the product unusable for anyone else in the folder until milestone *A backend* |
| Merges to `master` | At each milestone of the README, once its criteria hold, by a merge commit |
| Keeping up | The branch takes `master` weekly. A change to a file that this plan has moved is carried to the file's new place, in Studio where that is where it went |
| Other sessions | More than one session works in this repository. Before a package that moves or deletes a folder, its executor checks `git log` of that folder on `master` since the last merge |
| History | Moves are `git mv`. Nothing is squashed across a move. No force-push |
| Commit messages | Name the work package: `C1.4: the stage runner`. The repository owner's rules on attribution in commits apply |

## 5. Commands

From `products/Prism-RAG/Prism-RAG`. Existing targets keep their meaning. Targets that mention the web client lose that part in C3.1.

| Target | Does | State |
|---|---|---|
| `restore`, `build`, `format`, `verify` | As today | Stay; `web-lint`, `web-test`, `web-build`, `web-client-check`, `test-ui` go with the web client |
| `test-unit`, `test-component`, `test-conformance`, `test-integration`, `test-security`, `test-chaos`, `test-load`, `test-soak`, `test-scale`, `test-eval`, `test-release`, `test-build` | As today | Stay |
| `arch` | Architecture tests | Changed in C0.4: also runs the target rules, and the framework probe is removed in C3.7 |
| `test-parity` | Runs `PrismRag.Parity.Tests` against the fixtures of C0.3 | New, C0.3 |
| `openapi-check`, `api-check` | Description and public-API baselines | Stay; the description's baseline is re-recorded at C3.7 and guarded from C6.6 |
| `coverage`, `coverage-gate`, `mutation` | As today, with `build/coverage-thresholds.json` | Stay; entries of projects that leave are removed with them |
| `scan`, `provenance`, `deps-check`, `notices` | As today | Stay |
| `status` | Regenerates the summary of a status file | Changed in C0.4: reads `products/Prism-RAG/design/implementation/STATUS.md` |
| `pack`, `images`, `python-client`, `release-check`, `release-notes`, `docs-build` | As today | Changed in C7 for the new package and image names |

## 6. Gates

The platform's, unchanged in level. A work package is not done while one fails for a project it touched.

| Gate | Threshold |
|---|---|
| Build | Warnings as errors; analyzers in `All` mode |
| Coverage | 85 % lines and 75 % branches overall; 95 % and 90 % for contracts and the core; 80 % and 70 % for plugins |
| Mutation | 70 % to pass |
| Conformance | Every kit on every shipped provider |
| Architecture | The platform's rules, and from C0.4 the target rules of section 7 |
| Retrieval quality | recall@10 ≥ 0.85 and nDCG@10 ≥ 0.70; no fall of more than 0.02 from `tests/eval/baseline.json` |
| Parity | From C0.3: every parity test that applies to the code as it stands |
| Time | Unit tier within 5 minutes; the pull-request pipeline within 25 |

## 7. The target rules, switched on one by one

`PrismRag.ArchitectureTests` gains a class `TargetRules`. Each rule is written in C0.4 with a list of known violations taken from the code as it stands. A work package that removes violations shortens the list in the same change, and a rule whose list is empty becomes absolute. No package may lengthen a list.

| Rule | Empty after |
|---|---|
| No knowledge module or kept plugin references `PrismRag.AI` | C1.6 |
| No knowledge module references `PrismRag.Abstractions.Agents` | C1.8 |
| No knowledge module references `PrismRag.Identity.Contracts`, `PrismRag.Models.Contracts`, or the parts of `PrismRag.Platform.Contracts` that leave | C1.3 |
| `PrismRag.Infrastructure` references no module's contracts | C1.3 |
| No project constructs a provider's model client | C2.3 |
| No project references a Microsoft Agent Framework package | C3.6 |
| The solution holds exactly the projects of design 01, section 2 | C3.7 |
| Only the Retrieval module calls `ISearchIndex.SearchAsync`, save Memory for its own collections | Already holds |
| Every tenant-owned table has `tenant_id` and forced row-level security | C7.1 |

## 8. Moving and deleting

| Operation | Procedure |
|---|---|
| Move to Prism AI Studio | 1. Confirm the receiving project exists and builds (`STU-T0`). 2. `git mv` the folder, its test project and its fixtures, in one commit that changes nothing else. 3. In Prism-RAG: remove the project from the solution and from `build/coverage-thresholds.json`, `build/Plugins.props` and the deployment tests; fix what no longer compiles. 4. In Studio: its own plan adapts the moved code. This plan's package is done when Prism-RAG is green; Studio's when its side is |
| Delete because another component has the successor | 1. Confirm the kit or the parity fixture for that code is in the archive of C0.2. 2. Delete the project and its tests. 3. Remove its port from `PortId`, its registration from `IPluginBuilder`, its options, its migration's tables (by a new migration), and its documentation |
| Replace in place | 1. The parity test passes on the old code. 2. The new code is written beside the old, behind the same interface or a setting. 3. The parity test passes on the new code. 4. The old code is deleted in a later commit of the same package |
| A table that leaves | A migration that drops it, in the package that removes its last reader. C7.1 then leaves it out of the baseline |

## 9. Development environment

| Need | How |
|---|---|
| PostgreSQL with `pgvector` | The platform's `deploy/compose/dev`, or Testcontainers in tests, as today |
| Models in tests | From C2.1: `PrismAI.Gateway.Testing`, scripted. Until then the platform's own fakes |
| Recorded model sessions | `tests/eval` in the modes record, replay and offline, as today |
| The layout model pack | `prismrag admin models install`, as today; the command is renamed with the tool in C0.7 |
| Prism Gateway's packages | A local feed, `products/Prism-Gateway/build/local-feed`, which holds the committed 1.0.0 packages the lock files pin (a repack embeds its commit, so it never matches the locks). `build/gateway-feed.ps1` (C0.6) fills it with Prism Gateway's `build.ps1 pack-local` when it is empty, as Prism AI Workflow's script of the same name does |
