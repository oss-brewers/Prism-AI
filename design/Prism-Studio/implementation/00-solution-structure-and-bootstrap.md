# 00 — Solution Structure and Bootstrap

The repository layout, every project and when it appears, the commands, the gates, how moved code is received, and what must arrive from outside.

## 1. Layout

```
products/Prism-Studio/
  Prism.Studio.slnx
  global.json, Directory.Build.props, Directory.Build.targets, Directory.Packages.props, nuget.config, .editorconfig
  build.ps1, build/                     gates, coverage thresholds, the local feeds' scripts
  src/
    BuildingBlocks/   Prism.Studio.Kernel, Prism.Studio.Infrastructure
    Abstractions/     Prism.Studio.Abstractions
    Canvas/           Prism.Studio.Canvas
    Modules/          Identity, Workspaces, Design, Catalogue, Publishing, Apps, Channels, Operate   (each with a .Contracts project)
    Runtime/          Prism.Studio.Runtime, Prism.Studio.Nodes, Prism.Studio.Nodes.Context
    Planes/           Prism.Studio.Planes.InProcess, Prism.Studio.Planes.Http, Prism.Studio.Planes.Context
    Stores/           Prism.Studio.Stores.PostgreSql
    Plugins/          Channels.*, Tools.*
    Server/           Prism.Studio.Server
    Web/              prism-studio-web
    Clients/          Prism.Studio.Client, prism-studio-client-ts
  hosts/              Prism.Studio.Host, Prism.Studio.Migrator, Prism.Studio.Cli
  tests/              one test project for each source project; Prism.Studio.ArchitectureTests; .Contract.Tests; .E2E.Tests; fixtures/
  deploy/, docs/
```

## 2. Projects

| Project | Origin | First appears | Complete after |
|---|---|---|---|
| `Prism.Studio.Kernel` | Forked from `PrismRag.SharedKernel` at Prism-RAG's fixed-point tag: results, errors, identifiers, domain base types | T0.6 | T0.6 |
| `Prism.Studio.Infrastructure` | Forked from the parts of `PrismRag.Infrastructure` that the moved modules use: persistence conventions, the tenancy interceptor, dispatching, the outbox and inbox, jobs and leases, API conventions, idempotency, hosting roles, graceful shutdown, localisation, redaction, telemetry | T0.6 | T4.8 |
| `Prism.Studio.Abstractions` | New; the node and channel ports arrive with the moved code | T1.1 | T10.3 |
| `Prism.Studio.Canvas` | `Canonical` is new (T1.2); the rest is moved (`PrismRag.AI/Canvas`) and extended | T1.2 | T10.3 |
| `Prism.Studio.Stores.PostgreSql` | New | T0.6 | T12.4 |
| `Prism.Studio.Planes.InProcess` | New | T1.6 | T11.4 |
| `Prism.Studio.Runtime` | New | T1.3 | T8.4 |
| `Prism.Studio.Apps` + `.Contracts` | New in T3; the moved Conversations module and the session, schedule and webhook parts of Agents join in T9 | T3.1 | T9.6 |
| `Prism.Studio.Host`, `Prism.Studio.Migrator` | New | T0.4 | T12.4 |
| `Prism.Studio.Server` | New, on the forked API conventions: the endpoint modules and the problem mapping are forked into `Prism.Studio.Infrastructure/Api` with the run routes (T3.5); paging, entity tags, request protection and web security with the packages that first need them | T3.5 | T12.4 |
| `Prism.Studio.Testing` | New: the planes' fakes, for tests only (rule 11 of design 01) | T1.7 | T12.1 |
| `Prism.Studio.Identity` + `.Contracts` | Moved (module Identity) | T4.1 | T4.7 |
| `Prism.Studio.Workspaces` + `.Contracts` | New, around moved workspace code | T1.4 | T4.8 |
| `Prism.Studio.Design`, `.Publishing` + contracts | New, around the authoring parts of the moved Agents module | T5.6 | T6.6 |
| `prism-studio-web`, `prism-studio-client-ts` | New, to design 12 and L10 (owner's decision of 2026-12-25) | T13.1 | T13.13 |
| `Prism.Studio.Nodes` | Moved (`PrismRag.Plugins.Nodes`, the executor base of `PrismRag.AI/Canvas`) | T7.1 | T7.7 |
| `Prism.Studio.Catalogue` + `.Contracts` | New in T2 for what the runtime needs; the moved tool, MCP and credential parts join in T8 | T2.3 | T8.5 |
| `Prism.Studio.Channels` + `.Contracts`, `Plugins/Channels.*` | Moved | T9.6 | T9.6 |
| `Prism.Studio.Planes.Context`, `Prism.Studio.Nodes.Context` | New; the retrieval and memory nodes are moved | T10.1 | T10.6 |
| `Prism.Studio.Operate` + `.Contracts` | New, with parts of the moved Platform module | T3.5 | T11.6 |
| `Prism.Studio.Planes.Http` | New | T12.3 | T12.3 |
| `Prism.Studio.Client`, `Prism.Studio.Cli` | New; some commands moved | T12.1 | T12.1 |

The reference rules of [design 01](../design/01-solution-structure-and-conventions.md), section 3, apply from the package that creates a project. `Prism.Studio.Kernel` and `Prism.Studio.Infrastructure` are two projects that design 01 did not list; they are added to it with this plan.

## 3. What arrives from outside

| Name | What it is | Needed by | State on 2026-12-24 |
|---|---|---|---|
| `GW` | Prism Gateway's packages in a local feed: abstractions, engine, PostgreSQL store, `PrismAI.Gateway.Testing` | T0.4 | Built as 1.0.0 (2026-12-29) |
| `PW` | Prism AI Workflow's packages in a local feed, with its PostgreSQL stores and messaging | T0.4 | Built for 1.0.0, not released |
| `AG` | Prism-Agents' packages in a local feed: abstractions, runtime, PostgreSQL stores, `PrismAI.Agents.PrismWorkflow`, `.Tools`, `.Mcp`, `.Testing` | T0.4 | Built, in review |
| `RAG-TAG` | Prism-RAG's fixed-point tag (its work package C0.2) | T0.6 | Not started |
| `RAG-C3.1` | The web client moved into `src/Web` | No longer needed: the client is Studio's own (phase T13) | Not needed |
| `RAG-C3.2` | The canvas library, the node pack and the node contracts moved | T5.1, T7.1 | Not started |
| `RAG-C3.3` | The modules Agents, Conversations and Channels, the tool and channel plugins, the OpenAI-compatible endpoints and the rest of Models moved | T7.5, T8, T9 | Not started |
| `RAG-C3.4` | The Identity module moved | T4.1 | Not started |
| `RAG-C3.5` | The audit views, trace export, sandbox administration and usage API of Platform moved | T4.8, T11 | Not started |
| `RAG-CTX` | Prism-RAG's templates, skills, strategies, answers, access and catalogue routes (its phases C4 to C6), as a running host and a published description | T10 | Not started |
| `AG-RAG` | Prism-Agents' connection package with the knowledge and memory providers in their final form | T10.5 | Not started |

A package that waits for a move does not wait for Prism-RAG to finish: it waits for one work package of Prism-RAG's plan, and for the receiving project that T0.5 made.

## 4. Commands

From `products/Prism-Studio`. `./build.ps1` with no arguments lists every target and the work package that brings it.

| Target | Does | From |
|---|---|---|
| `restore` | NuGet in locked mode, from the three local feeds and the public feed; npm | T0.1 |
| `feeds` | Fills the local feeds by running each component's own `pack-local` | T0.1 |
| `build`, `format`, `verify` | Build with warnings as errors; formatting; the two and the dependency checks together | T0.1 |
| `test-unit` | Unit tests with coverage | T0.1 |
| `test-component` | A module with its store, on PostgreSQL in a container | T0.6 |
| `test-runtime` | Plans built into definitions and run, with the components' testing packages | T2.2 |
| `test-contract` | Each plane binding against the real component | T1.7 |
| `test-without-context` | The unit, component and runtime tiers with the context plane absent and the three context packages not loaded | T1.7 |
| `test-e2e` | The whole host in a container, with a scripted model | T3.6 |
| `test-web`, `web-lint`, `web-build` | The client's tests, lint and build | T13.1 |
| `test-browser` | Browser journeys against the end-to-end host | T9.2 |
| `test-security` | Isolation, plane identity, secrets, hostile content | T1.5 |
| `test-load` | The performance requirements | T12.5 |
| `arch` | Architecture tests | T0.3 |
| `openapi-check` | The generated description against the committed one | T3.5 |
| `coverage`, `coverage-gate`, `mutation` | As in the other components, but the merge takes a tier's report only while the binaries it measured were built from the sources as they are (below) | T0.2 |
| `scan`, `notices`, `deps-check` | Vulnerabilities, licences, secrets; third-party notices; no pre-release package outside a short list | T0.2 |
| `status` | Regenerates the matrix and checks the plan (`tools/prism-studio-plan.py` at the monorepo's root) | T0.2 |
| `pack`, `images`, `release-check` | Packages, images, the release criteria | T12 |

A test target builds first; with `-NoBuild` it runs what the last build left, and refuses to when a source has changed since: each assembly's portable PDB names the sources it was compiled from, each with a checksum of the file's bytes, and a run over an assembly whose sources no longer have those checksums is stopped before it starts, naming the changed files (`Assert-CurrentBinaries` in `build/scripts/Gates.psm1`). Beside each coverage report, `<project>.<tier>.cobertura.xml`, the run records in `<project>.<tier>.sources.json` the sources, with their checksums, of the assemblies the report measured and of the test project itself, read from the PDBs it loaded before it started: those in the test project's output and in the output of each of the product's programs it starts as a process (the end-to-end tier's host, migrator and command line). `coverage` merges a report only while every source so recorded still has its checksum, and lists each report it leaves out with the change that put it out. A report of a tier whose sources did not change is kept however old it is, so a phase end reruns only the tiers a change reached; and a report written after a change by a run over binaries built before it is left out, since its PDBs carry the older checksums. File times play no part, so a commit that changes no source changes nothing, and generated sources (under `obj/`) are left out of the record: the commit in each assembly's attributes rewrites them on every build. The build's own tests hold this (`tests/build/Coverage.Tests.ps1`).

## 5. Gates

| Gate | Threshold |
|---|---|
| Build | Warnings as errors; analyzers at `latest-recommended`, as Prism-Agents and Prism Gateway run them, with code style left to `dotnet format` in `verify` (the owner's decision of 2026-12-29); a suppression only in `.editorconfig` with its reason |
| Coverage | 85 % lines and 75 % branches overall; 95 % and 90 % for `Abstractions`, `Canvas` and `Runtime`; 80 % and 70 % for plugins and the web client. Moved projects keep the thresholds they had |
| Mutation | 70 % for `Canvas` and `Runtime` |
| Architecture | The ten reference rules of design 01, and `StudioRunsNothingTests` |
| Without context | Every tier named in `test-without-context` passes |
| Contract | Each plane binding passes the plane's contract suite |
| API | No breaking difference from the committed description, from T3.5 |
| Client | The client requests no path outside the description; no node type's identifier in its source outside fixtures |
| Time | The unit tier within 5 minutes; a pull request's pipeline within 30 |

## 6. Receiving moved code

| Step | Who | What |
|---|---|---|
| 1 | This plan, T0.5 | An empty project with the target name, in the solution, building |
| 2 | Prism-RAG's plan | `git mv` of the source folder, its tests and fixtures into the receiving project's folder, in a commit that changes nothing else. The solution here may not build after it |
| 3 | The receiving package here | A commit that renames namespaces from `PrismRag.*` to `Prism.Studio.*` and assembly names, and nothing else |
| 4 | The same package | References to Prism-RAG's building blocks are pointed at `Prism.Studio.Kernel` and `Prism.Studio.Infrastructure`, which have the same types because they were forked from them |
| 5 | The same package | What the moved code assumed and Studio has differently is adapted, by the table of [design 11](../design/11-traceability-and-plan.md), section 2: the model resolver, the run service, the agent factory, the sandbox, approvals, the run tables, retrieval and memory services, the audit log, token quotas, the file manager |
| 6 | The same package | The moved tests pass. A test that asserted behaviour which belongs to a component now (a loop guard, a retry of a model call) is deleted with a row in the deviations log that names where that behaviour is tested instead |

Between steps 2 and 6 the receiving project is excluded from the solution's default build by a property in its project file, so that the rest of the solution stays green while a move is being received.

## 7. Development environment

| Need | How |
|---|---|
| PostgreSQL | Testcontainers in tests; a Compose file under `deploy/dev` for running the host |
| Models | `PrismAI.Gateway.Testing`: scripted models behind the gateway, in every tier |
| Agents and workflows in tests | `PrismAI.Agents.Testing` (scripted steps, fake tools, a scripted approver); Prism AI Workflow with its in-memory stores for unit and runtime tiers, and its PostgreSQL stores for component and end-to-end tiers |
| Prism-RAG in tests | From T10: a host of Prism-RAG in a container for the contract tier; a fake of the context plane from `Prism.Studio.Testing` everywhere else |
| The components' packages | Local feeds under `build/feeds/{gateway,workflow,agents}`, filled by `./build.ps1 feeds` |
| A sandbox | None for most tiers: `PrismAI.Agents.Testing`'s fake provider. A container engine for the sandbox cases of the end-to-end tier |

## 8. The branch and the pipeline

Studio is a new folder, so its work disturbs nobody: packages are merged to `master` by pull request, one for each work package. The pipeline is `.github/workflows/prism-studio.yml`, on a change under `products/Prism-Studio`, `design/Prism-Studio` or `tools/prism-studio-plan.py`: `verify`, `test-unit`, `test-component`, `test-runtime`, `test-without-context`, `arch`, and from the packages that bring them `test-web`, `openapi-check` and `test-contract`. The end-to-end, browser, security and load tiers run on every merge to `master` and before a release.

Moved code is the exception. Prism-RAG's plan works on a long-lived branch, `prism-rag/context-layer`, which is merged to `master` at its milestones. The moves are all in its phase C3, and reach `master` at its milestone *A backend*. Until then they exist only on that branch.

| Package | Branches from | Merges to |
|---|---|---|
| One with nothing moved (all of T0 to T3, T6, and the new parts of the other phases) | `master` | `master` |
| One that receives a move (T4.1, T4.8, T5.1, T7.1, T7.5, and those of T8 and T9 that name `RAG-C3.3`) | `prism-rag/context-layer`, at the commit of the Prism-RAG package that made the move, after `master` was merged into that branch | That branch, until Prism-RAG's milestone merges it to `master`; `master` afterwards |

So the move and its reception reach `master` together, and `master` never holds code that is in neither product or in both. `master` is merged into `prism-rag/context-layer` at least weekly, so that Studio's new code is there for the moved code to be adapted to. The pipeline runs on both branches.
