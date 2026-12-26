# Implementation Status

**Date:** 2026-12-26 · Work started on 2026-12-26.

**Where things are.** The code is in `products/Prism-RAG`. This plan, with the requirements, the architecture, the design and the low-level design, is in `products/Prism-RAG/design`. The work is committed on the monorepo's branch `prism-studio/implementation`, beside Prism AI Studio's (deviation of 2026-12-26 in section 5). The owner asked on 2026-12-26 for every package to be built without interruption, building every few packages and running the full suites at the end of each phase. The platform's own documents (`products/Prism-RAG/docs`: its requirements, design and status of 131 work packages) were removed on 2026-12-26: this folder is Prism-RAG's design. They remain at the tag `prism-rag-platform-fixed-point`.

This file says where every work package of the [plan](README.md) stands. A work package is *Not started*, *In progress*, *In review* or *Done*. Whoever takes one sets its row, and names the commit when it is done. A deviation from the plan or from the design is logged in section 5, and the plan or the design is corrected in the same change.

## 1. Summary

| Phase | Work packages | Engineer-weeks | Not started | In progress | In review | Done |
|---|---|---|---|---|---|---|
| C0 Fixed Point and Foundations | 8 | 5.5 | 0 | 0 | 0 | 8 |
| C1 Seams | 8 | 9 | 0 | 0 | 0 | 8 |
| C2 Models through Prism Gateway | 3 | 2 | 0 | 1 | 0 | 2 |
| C3 The Carve-out | 7 | 8.5 | 7 | 0 | 0 | 0 |
| C4 Templates, Skills, Functions and Ontologies | 10 | 14 | 8 | 2 | 0 | 0 |
| C5 Retrieval Strategies, Answers and Profiles | 10 | 13.5 | 9 | 1 | 0 | 0 |
| C6 Access and the Contract | 6 | 6.5 | 6 | 0 | 0 | 0 |
| C7 Baseline and Release | 6 | 6 | 6 | 0 | 0 | 0 |
| **Total** | **58** | **65** | **36** | **4** | **0** | **18** |

## 2. What must arrive from outside

| Name | What it is | Needed by | State on 2026-12-24 |
|---|---|---|---|
| The owner's decision 1 | That the platform as built is tagged and not released as Prism-RAG 1.0 | C0.2 | Taken 2026-12-26: the owner asked for the plan to be built |
| `GW` | Prism Gateway's packages in a local feed | C0.6, C2.1 | Built as 1.0.0-alpha.1 |
| `STU-T0` | The receiving projects in `products/Prism-Studio` | C3.1 | Holds since 2026-12-25: Studio's T0.5, commit 20e534a9. Each destination holds a RECEIVING.md |
| `AG-RAG` | Prism-Agents' connection package implements `IAgenticRetriever` and `ISkillScriptRunner` | The acceptance test of C5.7 | Not started |

## 3. Work packages

### Phase C0 — Fixed Point and Foundations

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C0.1 | Pre-flight: the platform builds and passes | S | — | Done | Record `records/c0.1-preflight.md`: builds at the head only against Prism AI Workflow's .NET 10 source; 2,185 unit tests of the kept code pass (PDF parser intermittent); 788 architecture tests pass after the locator fix of C0.4 |
| C0.2 | The fixed point | S | C0.1; the owner's decision 1 | Done | Tag `prism-rag-platform-fixed-point` on 3c02b3e1; `build/fixed-point.ps1` (75 files, 20 kits, manifest with SHA-256); `tests/build/FixedPoint.Tests.ps1` 4/4. Branch: deviation of 2026-12-26 |
| C0.3 | Parity fixtures | M | C0.2 | Done | `tests/PrismRag.Parity.Tests` (19 tests, Unit, offline) and `tests/fixtures/parity` (18 fixtures, each naming the fixed-point tag): (a) the 13 built-in pipelines' chunks, (b) the metadata enricher with scripted answers (7 cases), (c) 20 turns through the completion projector and the citation service, (d) 26 calls of the agentic tools, (e) 50 questions' rankings through `IRetrievalService`. Recorded twice, identical; `build/targets/test-parity.ps1` (`-Update` records). Deviations in section 5 |
| C0.4 | The pipeline, the status file and the target rules | S | C0.2 | Done | `.github/workflows/prism-rag.yml`; `build/targets/status.ps1` reads this file; `TargetRules` with `TargetRules.Known.json` (counts in section 4); `TargetRulesTests` 13/13; the platform's traceability tests find its documents under `docs/`. No push yet: the pipeline's first run waits for one |
| C0.5 | The untangling spike | S | C0.2 | Done | Record `records/c0.5-spike.md`: the sizes of C1 hold; C1.4 gains Parlot's reference |
| C0.6 | .NET 11 and the suite's package versions | M | C0.4 | Done | net11.0, SDK 11.0.100; Agent Framework 1.29.0 (previews 1.29.0-preview.261207.1); Microsoft.Extensions.AI 11.1.0; ASP.NET Core and EF Core 11.0.1, Npgsql 11.0.0; nuget.config gains Prism Gateway's local feed and `build/gateway-feed.ps1` fills it; lock files and notices regenerated; .NET 11 analyzer findings fixed (CA1307, CA2016, CA2026, IDE0005, OpenAPI model types). The A2A, AG-UI and declarative adapters deleted now (deviation). Solution builds with warnings as errors; 753 architecture tests pass |
| C0.7 | The suite's names | M | C0.6 | Done | Configuration under `Prism:Rag:` (985 keys in code, tests and deployment assets; `Prism__Rag__` in environment form); `LegacyConfigurationCheck` warns once about keys under `PrismRag:`; sources and meters `Prism.Rag.*`, instruments `prism.rag.*`, attributes `prism.tenant.id` and `prism.run.id`, dashboards and alerts on `prism_rag_*`; service name `prism-rag`; tool `prism-rag`; environment variables `PRISM_RAG_*`. Tests: `TelemetryNamesTests` (committed list), `ConfigurationRootTests`, `TraceContextTests`, `PackageIdTests`; build green, 755 architecture tests pass |
| C0.8 | PostgreSQL alone | S | C0.4 | Done | MySQL migrations project, the MySQL dialect and provider value, the migrator's MySQL path and their tests deleted; a provider of `MySql` is refused with the reason. `MySqlConnector` and `Testcontainers.MySql` stay only for the SQL tool, which queries a user's databases and leaves with the tools in C3.3 |

### Phase C1 — Seams

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C1.1 | The caller: a knowledge context in place of the workspace context | L | C0.7 | Done | `PrismRag.Abstractions/Access`: `KnowledgePrincipal`, `PrincipalKind`, `IKnowledgeContext`, `KnowledgeScope`, and `Permission`, `ResourceRef`, `ResourceKey`, `IShareable`, `PermissionDecision`, `PermissionErrorCodes` moved from the Identity contracts; `PrismRag.Abstractions/Hosting`: `IPrincipalAccessor`, `IKnowledgeAuthorizer`, `IPrincipalDirectory`. `IdentityKnowledgeBridge` implements them over the permission service. The knowledge modules and the infrastructure use `IKnowledgeContext` and `IKnowledgeAuthorizer`; the endpoint filter decides through the authoriser. Usings of the leaving contracts 41 → 14 (the rest is lifecycle for C1.3, the source directory for C6.3, embed grants and claim names for C3.4). Tests: `KnowledgeScopeTests` 5, the bridge over the whole role matrix; build green; 777 architecture tests |
| C1.2 | The model resolver in the abstractions | M | C0.7 | Done | `IModelResolver` (`ChatAsync`, `EmbeddingAsync`, `RerankerAsync`, `DescribeAsync` → `ModelFacts`), `ModelUse`, `ModelLane`, `ModelKind`, `ModelTargets`, `ModelTarget`, `ModelFeatures`, `ModelUnavailableException`, the token-counter interfaces and `IDocumentModels` in `PrismRag.Abstractions/Models`. The platform's resolver is `IPlatformModelResolver`, which implements them by default members (stored three-part references; routes and defaults go to its defaults). Knowledge call sites name features of `ModelFeatures`; the embedding cache keys on the resolved reference. No knowledge module references `PrismRag.Models.Contracts`. `ModelUseTests`; build green; 777 architecture tests |
| C1.3 | Platform services behind interfaces; the infrastructure stands alone | M | C1.1, C1.2 | Done | `PrismRag.Abstractions/Operations`: the settings, limits (`IQuotaService` and its kinds), operations and data lifecycle (erasers, export contributors, deletion probes), moved with git mv from the Platform contracts and the Identity contracts; `PrismRag.Abstractions/Hosting`: `IKnowledgeAuditSink`, `KnowledgeAuditRecord`, with `PlatformAuditSink` over the hash-chained log; claim names, credential kinds, headers and the platform's workspace-context interfaces in `PrismRag.Abstractions/Access` (transitional, until C3.4). `PrismRag.Infrastructure` references `PrismRag.Abstractions` alone of the solution's projects: the fourth target rule is absolute, the third is down to 4 files. Tests: `AuditSinkTests`, `InfrastructureIndependenceTests`; build green; 772 architecture tests |
| C1.4 | The stage runner | L | C0.3, C1.2 | Done | `StageRunner`, `IIngestionStage` and the six stages; engine `stages` by default; `StageRunnerTests` (25), `ResumeTests` (5), `StageKeyTests` (2), the job handler's tests on both engines; migration `StageKeys` |
| C1.5 | The answer service | M | C0.3, C1.2 | Done | `IAnswerService` and `AnswerService` in the Retrieval module; `AnswerServiceTests` (10) and parity class (c) through the answer service (19 knowledge turns equal the recording) |
| C1.6 | The toolset and the citation registry in the Retrieval module | M | C0.3 | Done | `IRetrievalToolset` (grep, keyword and semantic search merged by best relevance, read, metadata, tree and structure navigation) returning data, with `RetrievalToolLimits` and `RetrievalToolErrors`, in the Retrieval contracts, its implementation `RetrievalToolset` registered by the module; `IPassageRefs`, signed expiring passage handles over time-limited data protection. The tool plugin keeps handles, citation numbers and formatting over the toolset. Tests: `RetrievalToolsetTests`, `PassageRefTests` (11); parity class (d) unchanged; unit tiers of the affected projects green; test hosts also register their fakes under the knowledge interfaces (`WorkspaceKnowledgeContext` in `PrismRag.Testing`) |
| C1.7 | The Templates module, with the skill index | S | C1.1 | Done | Module `PrismRag.Templates` and `.Contracts` registered in the API host, the worker, the solution, the architecture tests' module list (13 modules) and the target rules' knowledge set. The skill-space move is not done (deviation): skill spaces stay with the Agents module and leave with it in C3.3; C4.6 builds the skill library in this module |
| C1.8 | Connectors and Compilation without agent abstractions | S | C1.6 | Done | `JsonSchemaChecker` moved (git mv) to `PrismRag.Abstractions/Common` with its tests; Compilation and Connectors no longer reference `PrismRag.Abstractions.Agents`: the second target rule's list is empty. Build green; 777 architecture tests; 28 checker tests |

### Phase C2 — Models through Prism Gateway

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C2.1 | The resolver over the gateway | M | C1.2; `GW` | Done | `GatewayModelResolver` and `ModelPathRegistration` in `PrismRag.Infrastructure/Models`; `Prism:Rag:Models:Path` (`builtin` default, `gateway`) in both hosts; the migrator applies the gateway's schema on the gateway path; `GatewayModelResolverTests` (12, `ModelKeyTests` among them), `GatewayPathTests` (2) against an in-memory gateway |
| C2.2 | What Prism-RAG gives the gateway, and what the gateway does not serve yet | S | C2.1 | Done | The five host adapters (`GatewayHostInterfaceTests`, 9); the HTTP reranking client as the gateway's `IRerankModelProvider` (`RerankProviderTests`, 3); the audio parser's own transcription client, `Prism:Rag:Plugins:Catalogue:parsing.media` (`TranscriptionTests`, 6) |
| C2.3 | The model gateway is removed | S | C2.2 | In progress | Step 1 of 3: the experience modules (Conversations, Agents, the nodes plugin, the API host's OpenAI-compatible routes) call `IModelResolver` through `ExperienceModelCalls` instead of `IPlatformModelResolver`; the platform's path and its plugins still to delete |

### Phase C3 — The Carve-out

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C3.1 | The web client moves | M | C1; `STU-T0` | Not started | |
| C3.2 | The canvas and its nodes move; custom pipelines end | M | C1.4, C1.6, C1.8 | Not started | |
| C3.3 | The modules Agents, Conversations and Channels move | L | C3.2, C1.5, C1.7 | Not started | |
| C3.4 | Identity leaves; the Access module arrives | L | C3.3, C1.1 | Not started | |
| C3.5 | The Platform module is reduced | M | C3.4, C1.3 | Not started | |
| C3.6 | The run host, the sandbox, the adapters and what is left of `PrismRag.AI` are deleted | M | C3.3, C2.3 | Not started | |
| C3.7 | The solution equals the design | S | C3.1 to C3.6 | Not started | |

### Phase C4 — Templates, Skills, Functions and Ontologies

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C4.1 | The template document, canonical form and identity | M | C1.7 | In progress | `PrismRag.Templates.Contracts`: `TemplateKind` (six kinds), `TemplateDocument`, `TemplateReference`, `TemplateCanonical` (RFC 8785), `ResolvedTemplate`; `PrismRag.Templates/Engine`: `TemplateMerge`, `TemplateDefaults`, `TemplateYaml`, `TemplateReader`, the six kinds' JSON Schemas. 44 tests. Open: `EffectiveConfiguration` on `TemplateCanonical` |
| C4.2 | The store, the life cycle and the routes | M | C4.1, C3.4 | Not started | |
| C4.3 | Validation and the catalogue | L | C4.2 | Not started | |
| C4.4 | Ingestion templates, with parity | L | C4.3, C3.2 | Not started | |
| C4.5 | Supporting functions | L | C4.1 | Not started | |
| C4.6 | The skill library | M | C4.2 | Not started | |
| C4.7 | The extract stage | L | C4.4, C4.5, C4.6 | Not started | |
| C4.8 | Compilation templates; compilers and memory on extraction | M | C4.7 | Not started | |
| C4.9 | Trying, exporting and the command line | M | C4.7 | Not started | |
| C4.10 | Domain ontologies | M | C4.8 | In progress | `OntologyModel` (classification by name and alias, relation constraints, prompt block, schema narrowing, TPL-641/642), ontology inheritance by name, built-in ontologies `general`, `organisation`, `legal`, `biomedical`; tests. Open: the extract stage and graph compiler use, `catalog/ontologies` |

### Phase C5 — Retrieval Strategies, Answers and Profiles

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C5.1 | The strategy port, the pipeline as a service, retrieval templates | L | C4.3 | Not started | |
| C5.2 | Answers and citations as routes | M | C5.1, C1.5 | Not started | |
| C5.3 | Corrective retrieval | L | C5.2 | Not started | |
| C5.4 | Entity records, and access to compiled knowledge | L | C4.8 | Not started | |
| C5.5 | The graph strategy, local mode | M | C5.1, C5.4 | Not started | |
| C5.6 | Communities, and the global mode | L | C5.5 | Not started | |
| C5.7 | Agentic retrieval through the host, and the published toolset | M | C5.1, C1.6 | Not started | |
| C5.8 | SQL as a strategy; wiki pages as records | S | C5.1 | Not started | |
| C5.9 | Evaluation by strategy | M | C5.3, C5.5 | Not started | |
| C5.10 | RAG profiles and the Studio surface | M | C4.10, C5.6, C5.7, C5.8 | In progress | `ProfileModel` (parameters, defaults, `{{parameter}}`, bindings, plan, TPL-651 to 653), seven built-in profiles and the retrieval templates they name; tests (71 in the Templates tests in all). Open: `ProfileApplier`, the routes |

### Phase C6 — Access and the Contract

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C6.1 | The tenant becomes a string | L | C3.7 | Not started | |
| C6.2 | Callers: issuers, claims and keys | M | C6.1 | Not started | |
| C6.3 | Document access with subjects, on every path | M | C6.2 | Not started | |
| C6.4 | The missing routes | S | C6.2 | Not started | |
| C6.5 | Lifecycle for a host: limits, erasure, export | M | C6.1 | Not started | |
| C6.6 | The server package, the published description and the clients | M | C6.4; C5.7 for the full surface | Not started | |

### Phase C7 — Baseline and Release

| WP | Title | Size | Depends on | Status | Evidence |
|---|---|---|---|---|---|
| C7.1 | One baseline | M | C4, C5, C6.1, C6.5 | Not started | |
| C7.2 | The index schema on every provider | S | C5.4, C5.6, C6.3 | Not started | |
| C7.3 | Deployment assets and images | S | C6.6 | Not started | |
| C7.4 | The requirement suites | L | C7.1 to C7.3 | Not started | |
| C7.5 | Documents | M | C6.6 | Not started | |
| C7.6 | Release 1.0 | M | C7.4, C7.5 | Not started | |

## 4. Target rules

The lists of known violations of `TargetRules` ([document 00](00-baseline-and-bootstrap.md), section 7). C0.4 fills in the starting counts; each package that shortens a list updates its row.

| Rule | Starting count | Now | Empty after |
|---|---|---|---|
| No knowledge module or kept plugin references `PrismRag.AI` | 1 project (`no-ai-reference`) | 1 | C1.6 |
| No knowledge module references `PrismRag.Abstractions.Agents` | 2 projects (`no-agent-abstractions`) | 0 (C1.8) | C1.8 |
| No knowledge module references the Identity, Models or leaving Platform contracts | 56 files (`no-leaving-contracts`) | 4 (C1.3): the source-principal directory and the caller's access principals (C6.3), embed grants (C3.4) | C1.3 |
| `PrismRag.Infrastructure` references no module's contracts | 3 project references, 14 files (`infrastructure-alone`) | 0 (C1.3) | C1.3 |
| No project constructs a provider's model client | 6 projects (`no-provider-client`) | 6 | C2.3 |
| No project references a Microsoft Agent Framework package | 5 projects (`no-agent-framework`) | 5 | C3.6 |
| The solution holds exactly the projects of the design | 64 projects that leave (`solution-equals-design`) | 64 | C3.7 |
| Every tenant-owned table has `tenant_id` and forced row-level security | 79 tables with `workspace_id` (`tenant-column`) | 79 | C7.1 |

## 5. Deviations

| Date | Work package | What differs from the plan or the design | Corrected in |
|---|---|---|---|
| 2026-12-24 | Plan | The order of the change document's phases K1 and K3 is reversed for ingestion: the stage runner (C1.4) comes before the canvas leaves (C3.2), because the Ingestion module uses the canvas in nine files | This plan's README; a note in the change document, section 10 |
| 2026-12-24 | Plan | 56 work packages and 63 engineer-weeks, where the change document estimated 37 and 41.5 before the code was read file by file | This plan's README |
| 2026-12-26 | Plan | The owner added domain ontologies and base RAG profiles exposed for Prism AI Studio. Two template kinds, `ontology` and `profile` (ADR-R14), and two packages, C4.10 and C5.10: 58 packages and 65 engineer-weeks | Requirements draft 0.2, sections 7.22 and 7.23; design 04, sections 11 and 12; L04, sections 1.5, 1.6 and 5; L10, section 3.1; this plan's README and phases C4 and C5 |
| 2026-12-26 | Plan | The branch `prism-rag/context-layer` of document 00, section 4, is not used. Another session builds Prism AI Studio in the same working tree on `prism-studio/implementation`, and Studio receives the moves of C3. Prism-RAG's work is committed on that branch, limited by path to `products/Prism-RAG`, `products/Prism-RAG/design` and the destinations of its moves. Merging to `master` waits for the owner | Document 00, section 4 |
| 2026-12-26 | Plan | Builds run every few packages and the full suites at the end of each phase, at the owner's request, in place of rule 1 of the README ("green after every package") and step 5 and 6 of a package. A package is *Done* when its code and tests are written and it builds; a failure found at the phase's end is fixed in the phase | This file; the README's rules are read with this row |
| 2026-12-26 | C0.6 | The protocol adapters (`src/Adapters/*`, A2A, AG-UI, declarative, common) and `PrismRag.Adapters.Tests` are deleted in C0.6 instead of C3.6: their preview hosting packages changed their API between Agent Framework 1.28 and 1.29, and porting code that has a successor in Prism-Agents and is deleted three phases later is waste. The security suite no longer loads them, and its route matrix lost their four routes | Document 00, section 2; phase C3, C3.6 (the adapters are already gone) |
| 2026-12-26 | C0.6 | The rule that only listed projects resolve pre-release packages exempts the suite's own packages (`PrismAI.*`): Prism Gateway is 1.0.0-alpha.1 in the local feed until it is published, and every host takes it from C2.1. EF Core 11's design-time package brings a pre-release analyzer, pinned to the stable 5.9.0 in the migrations project | `ArchitectureTests.PreviewViolations`; `build/targets/deps-check.ps1` |
| 2026-12-26 | C0.6 | The Prism AI Workflow host plugin uses members that Prism AI Workflow has marked obsolete; CS0618 is suppressed for that folder in `.editorconfig`, with the reason, until C3.6 deletes the plugin. The hosts' base image is pinned by tag (`aspnet:11.0-noble-chiseled-extra`), not yet by digest: C7.3 pins it | `.editorconfig`; `Directory.Build.props` |
| 2026-12-26 | C0.7 | The row-level security settings (`prismrag.workspace_id`, `prismrag.scope`), the connection-string name `prismrag`, embedded-resource names and the data-protection key ring's name are not renamed here: the first change with C6.1, the others are not suite contract. No span carries `prism.session.id` yet: the knowledge side has no session until answers get a route (C5.2). Package identifiers were already under `PrismAI.RAG` | Phase C0, C0.7 |
| 2026-12-26 | C0.3 | One test project records and compares (the switch `PRISM_RAG_PARITY_RECORD=1`, or `test-parity -Update`) in place of a separate recorder. Internal platform types are reached by reflection, so no source file changed; the parser and chunker nodes' few lines are reproduced, not run through the workflow engine. Class (c) covers the completion service's projector and citation steps, not retrieval, the prompt or persistence; class (d) leaves out `run_script` and the navigation tools. (d) and (e) build their index from a committed chunk snapshot, `corpus/chunks.json` | Phase C0, C0.3 |
| 2026-12-26 | C4.1 | `TemplateCanonical` is in `PrismRag.Templates.Contracts`, not in the module's engine: the ingestion module's configuration hash must use it, and a module references another only through its contracts. `TemplateVersionId` is in the same contracts, not the shared kernel | L04, section 2 (code placement) |
| 2026-12-26 | C4.10 | An ontology that extends another adds to it: `entityTypes` and `relationTypes` are merged by name. The general merge rule (lists replace) would make a domain ontology lose its parent's types | L04, section 1.5 |
| 2026-12-26 | Plan | The template engine core (C4.1), the ontology model (C4.10) and the profile model (C5.10), with their built-in templates, were written during phase C0 beside C0.3, as new projects that touch nothing a running package used. They stay *In progress* until their integration work, which keeps the plan's order | This file |
| 2026-12-26 | C1.2 | The platform's resolver keeps its name space and becomes `IPlatformModelResolver`, implementing the knowledge side's `IModelResolver` and a stopgap `IDocumentModels` (speech and document recognition, which C2.2 moves into the parsers) through default interface members, so that every existing implementation and test fake serves the new interface without change. A route or a `default:` target resolves to the platform's default until C2.1; `connection/model` is refused until then. The query steps' features are `retrieval.rewrite`, `retrieval.filter` and `retrieval.expand`; enrichment's prefix is `ingestion.enrich.` | L01, section 5 (the transition) |
| 2026-12-26 | C1.1 | `IKnowledgeAuthorizer` has the decision members the knowledge modules use today (`DecideAsync` with forbidden and not found, `CanAsync`, `EnsureAsync`, `FilterReadable`, `FilterReadableAsync`) over the platform's eight `Permission` families, which moved to `PrismRag.Abstractions/Access` with `ResourceRef`, `ResourceKey`, `IShareable` and the decision type. L01's `IsAllowedAsync(principal, action, …)` and L09's action names arrive with the Access module's authoriser (C3.4), which maps them onto these members. `WorkspaceContext` in the infrastructure serves both contexts until C1.3. Six files keep a using of the Identity contracts: lifecycle (C1.3), the source-principal directory (C6.3), embed grants and claim names (C3.4) | L01, section 6 (transition) |
| 2026-12-26 | Plan | At the owner's request the design set moved from the suite's `design/Prism-RAG` into the product, as `products/Prism-RAG/design`, and is Prism-RAG's design, aligned with the suite. The platform's as-built documents (`products/Prism-RAG/docs`) were removed; links to them name the document at the tag `prism-rag-platform-fixed-point`. `tools/prism-rag-plan.py`, `tools/prism-design-diagrams.py`, the status target and the pipeline follow the new place. The platform's traceability, quarantine-register and evidence-pack tests read those documents and are retired with them | This folder; C7.5 no longer rewrites the platform's documents, only the guides under `Prism-RAG/docs` |
| 2026-12-26 | C1.3 | The limits keep the platform's names (`IQuotaService`, `QuotaKind`) in `PrismRag.Abstractions/Operations`; C3.5 cuts them to the tenant limits of the design (`ITenantLimits`). The workspace resolution middleware and the registration setting stay in the infrastructure, which needs only abstractions now (the platform's workspace-context interfaces moved to `Access` as transitional types); C3.4 replaces the middleware with the Access module's. The request protection's two codes are the infrastructure's own constants, with the same values | Phase C1, C1.3 |
| 2026-12-26 | C1.7 | The skill spaces do not move into the Templates module. C4.6 replaces them with the skill library and its own tables (`skills`, `skill_versions`, `skill_files`), and skill spaces leave with the Agents module for Prism AI Studio (C3.3), whose agents use them; moving them first would be undone by both. No skill space was released, so nothing is migrated: C4.6's migration step that turns skill spaces into skills is dropped with it | Phase C1, C1.7; phase C4, C4.6 |
| 2026-12-26 | Design | Draft 0.2 carries domain ontologies and RAG profiles through every document they touch: the README, the architecture (section 1 and new section 7.1), the design's decision list (decision 12), design 06 (section 2.1.1) and 07 (section 4.6), L02 (`datasets.profile`), L06 (the ontology block of the extraction prompt), L07 (the graph compiler under an ontology), L08 (`entityTypes` of the graph strategy) and the README of the low-level design | The documents named |
| 2026-12-26 | Design | The API follows the suite's API conventions proposed in `design/design-changes/prism-suite-api-surface.md` (draft 0.1, items AR-1 to AR-5): requirement RAG-API-10; base path `/rag/v1` with `/api/v1` as an alias (L10, section 1; design 09); the shared cross-cutting error codes and Prism-RAG's areas, with `profile` and `ontology` added; security and a summary on every operation; Scalar; permissions in the form `rag.<resource>.<action>` (L09, section 3). C6.2 and C6.6 carry the work. Adopted at the owner's request to align with the suite; if the owner decides the proposal otherwise, these follow the decision | Requirements draft 0.2; L09; L10; design 09; phase C6 |
| 2026-12-26 | C1.4 | The stage classes (`BeginStage`, `ParseStage`, `ChunkStage`, `EnrichStage`, `CompileStage`, `IndexStage`) are the bodies of the node executors they replace, nested in their node factories under `Pipeline/`, and every node now runs its stage through one shell, `StageNodeExecutor`: the two engines share one body and one stage key, which is what makes `StageKeyTests` hold. C3.2 moves them to `Stages/` when the canvas leaves. `embed` is not split out of the indexer: the embedding cache already keeps a retried index from calling the model again, and the split comes with C4.4's stage plan. No `ParsingModeConfiguration` adapter: the stage runner takes the stage order from the built-in canvas that `BuiltInPipelineResolver` already fills from the dataset's `ParsingMode`, until C4.4. A run delivered again starts at its first stage, and each stage whose result is stored under its key is recorded *skipped* with its `stage_key`; no hand-off is checkpointed. A failure that may pass is tried again in place `Prism:Rag:Ingestion:Stages:Retries` times (default 0), then the job is delivered again. The stage runner keeps no run event log, so the parser's progress events exist only on the workflow engine. Parity class (a) still runs its reproduction of the parser and chunker bodies, not the stage runner: driving internal types from the parity project would need reflection over every stage's services. C3.2 points it at the stages | Phase C1, C1.4 |
| 2026-12-26 | Plan | At the owner's request ("please do it to speed up"), checking runs at three levels in place of building the solution after every few packages. **Inner loop**, every package or two: the changed projects and their tests, or `PrismRag.Knowledge.slnf` (the solution without the modules and plugins that leave in C3), without restore or analysers; the unit tier of the affected projects. **Phase end**: the knowledge side with analysers, the component tier of the knowledge projects one at a time, a locked restore. **Milestone**: the full solution, every tier and `ci-pr`'s gates. The modules that leave get a build check only. Measured after a change to the abstractions: 138 s for the filter without analysers, 223 s for the solution with them | This file; `PrismRag.Knowledge.slnf` |
| 2026-12-26 | C1.2 | The query steps' feature mapping sent the SQL translation to `retrieval.expand`; it is `retrieval.sql`, which the SQL answer tests of the integration tier script. Found during C2.3 | `QueryModelCalls.StepFeature` |
| 2026-12-26 | C2.3 | The experience modules keep their code over the knowledge side's resolver through `ExperienceModelCalls` in `PrismRag.Models.Contracts`, the platform resolver's call shapes as extension methods of `IModelResolver`: a refusal stays `ModelResolutionException` with the gateway's code, and a tenant's default model is the stored reference `model@connection@gateway`, which the gateway's resolver reads back as `connection/model`. Both go with the modules in C3.3 | Phase C2, C2.3 |
| 2026-12-26 | C2.2 | The reranking client stays in `PrismRag.Plugins.Models.RerankHttp`, which also registers it as the gateway's `IRerankModelProvider` (`GatewayRerankProvider`); the rename to `PrismRag.Plugins.Rerank.Http` comes with C2.3, which deletes the plugins beside it. Transcription: the audio parser holds an OpenAI-compatible transcription client (`HttpSpeechToText`), configured under the plugin's settings (`Prism:Rag:Plugins:Catalogue:parsing.media:Transcription*`, where every plugin's settings are, not the `DocumentParser:<id>` the plan names), and falls back to the host's document models without one until C2.3. `ISpeechToText` and its records keep their namespace (`PrismRag.Abstractions.Models`) until C2.3 removes the model plugins that also implement them. Document recognition (`IDocumentOcr`) has no parser that uses it, so it leaves with the platform's resolver in C2.3 rather than moving. Vision parsing already obtains a chat client through `IModelResolver`, which the gateway serves | Phase C2, C2.2 and C2.3 |
| 2026-12-26 | C1.4 | The integration tier's telemetry tests found that the stage runner emitted none of what the workflow engine did for ingestion. It now records, under the catalogue's `Prism.Rag.Runs` source and meter, a span per stage (continuing the job's trace), `prism.rag.runs.node.duration` per stage and `prism.rag.runs.ended` and `.duration` per run (kind `pipeline`), from its own source and meter of those names, so no type of the workflow engine is on its stack | `StageTelemetry` |
| 2026-12-26 | C0.7 | Three leftovers of the renames: the samples in `docs/samples` still read `PRISMRAG_URL` and `PRISMRAG_API_KEY`, a telemetry test expected meters named `PrismRag.*`, and a second pin of the relational schema's version (`DialectAndVersionTests`) still named 1.18. Corrected. The guides under `Prism-RAG/docs` still name the old variables; C7.5, which rewrites them, takes them | Samples and tests; open item |
| 2026-12-26 | C2.1 | `DescribeAsync` returns the gateway's description and resolved reference, but not its token counter: the knowledge side keeps its own `ITokenCounterProvider`, which reads the tokenizer the description names, until C2.3 removes the platform's. "Every suite that calls a model, on both values of the setting" is reduced to the resolver's tests and two against a real in-memory gateway with its scripted provider (`GatewayPathTests`); the component suites run on `builtin`, the default, until C2.3 makes `gateway` the only path and runs them there. `GatewayModelOptions` holds both the feature targets and the path, under `Prism:Rag:Models`; the gateway's store is PostgreSQL unless `Prism:Rag:Models:Store` is `memory`. The Models module's namespace no longer resolves from inside the migrations project as `Models.`; its design-time factory names it in full | Phase C2, C2.1 |
| 2026-12-26 | C0.6 | Two queries failed on .NET 11, found by the phase-end component run of C1: EF Core 11 translates no array operator over a column configured with `Property(...)`, so the documents' access filter and the agents' tag filter answered 500. The five array columns configured that way (`documents.access_principals`; the agents' `tags`, `attachments`, and skills' `resources`, `scripts`) are configured with `PrimitiveCollection(...)`, as the model snapshots already had them; no migration. An array's `Contains` in a query is written `Enumerable.Contains`, since C# 14 binds it to the span overload. The committed OpenAPI description is regenerated as 3.2.0, and the test of compiled-in plugins' error codes lost its example with the declarative adapter | `records/c1-phase-end.md` |
| 2026-12-26 | C1.1, C1.2 | The phase-end component run found leftovers of C1.1 and C1.2 in test harnesses that only the component tier builds a host with: the ingestion harness registered the platform's resolver but not `IModelResolver` and `IDocumentModels`; the Memory and Compilation harnesses substituted the platform's permission service but not `IKnowledgeAuthorizer`; two ingestion tests named the enrichment feature `ingestion.enrichment.*` rather than `ingestion.enrich.*`. All corrected in the tests | Tests only |
| 2026-12-26 | C1.5 | `CompletionService` is not changed to call `IAnswerService`: the Conversations module leaves for Prism AI Studio whole in C3.3, and Studio's assistants then call Prism-RAG's answer route (C5.2). Rewiring code that is deleted two phases later would be waste. Parity class (c) is proven through `IAnswerService` directly (the 19 knowledge turns; the agentic turn is an agent's); the completion service keeps its own path and its recording until it leaves. `AnswerRetrievalCompleted` carries the counts found and included, not a strategy name: strategies arrive with C5.1. The answer service strips control characters from the model's text as the platform's output sanitiser did, and gives the citations the datasets' embedding model | Phase C1, C1.5 |
| 2026-12-26 | C1.6 | `RetrievalToolset` is a public class of the Retrieval contracts (pure logic over `IChunkReader` and `INavigationService`), so that the tool plugin and its tests build it from the reader they hold, as the module registers it. The run's citation registry stays in `PrismRag.AI` for the agent runtime until C3.3; passage handles (`IPassageRefs`) are what the routes of C5.2 and C5.7 use. The navigation tools still format over the navigation service; the toolset's navigation operations serve the routes | Phase C1, C1.6 |
| 2026-12-26 | C0.8 | `MySqlConnector` and `Testcontainers.MySql` stay until C3.3: the SQL tool, which leaves with the tool plugins, queries a user's own MySQL databases. Prism-RAG's store is PostgreSQL alone | `Directory.Packages.props` comments |
| 2026-12-26 | C0.1 | The head of the branch does not build as it stands: `PrismRag.Plugins.WorkflowHost.PrismWorkflow` references Prism AI Workflow's source, which moved to .NET 11 on 2026-12-23. The pre-flight builds against Prism AI Workflow's source at commit 86d71bec, its last on .NET 10 | `records/c0.1-preflight.md` |

## 6. Open items

| Item | Found by | Owner | State |
|---|---|---|---|
| Whether the platform's suites pass at the head | — | C0.1 | Answered: the kept code's unit tiers pass; the other tiers run at the end of C0 |
| The PDF parser's tests fail intermittently on a first run (native library) | C0.1 | C7.4 | Open |
| Four tests of `PrismRag.AI.Tests` fail on Agent Framework 1.29 (a reused workflow's executors, a regular expression's time-out, a run metric): code that C3.6 deletes, so not ported | End of C0 | C3.6 | Open: goes with the code |
| Two role-gate tests of the Prism AI Workflow host plugin find a `ModelNodeStartupCheck` hosted service that Prism AI Workflow's source added after the plugin was written | End of C1 | C3.6 | Open: goes with the plugin |
| The guides under `Prism-RAG/docs` name the environment variables `PRISMRAG_*` that C0.7 renamed to `PRISM_RAG_*` | End of C1 | C7.5 | Open |
| Whether a Leiden implementation with a permissive licence is used, or one is written in the plugin | C5.6 | C5.6 | Open |
| Whether the unused sparse-vector field is declared or its constant removed | C7.2 | C7.2 | Open |

