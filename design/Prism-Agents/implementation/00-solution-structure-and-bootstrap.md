# 00 — Solution Structure and Bootstrap

This document fixes what every work package relies on: where the code lives, which projects exist and what each may reference, the build files, the commands, the test tiers, the coverage gates and the pipeline. Work package 0.1 creates what sections 2 to 5 describe, and work package 0.2 creates what sections 6 to 9 describe. Later work packages add projects only where section 3 already lists them.

Sources: [design 01](../design/01-solution-structure-and-conventions.md) (names, packages, dependency rules, layout, conventions) and [design 13](../design/13-test-strategy-and-quality-gates.md) (tiers, tooling, gates, the pipeline).

## 1. Prerequisites

| Item | Version | Needed for |
|---|---|---|
| .NET SDK | 11.0.100, pinned by `global.json` with `rollForward: latestFeature`. *Revised 2026-12-23 (STATUS.md, section 4):* was 10.0.400; every component of the suite targets .NET 11 (NFR-MNT-3) | Everything |
| PowerShell | 7.4 or later | `build.ps1`, on Windows, Linux and macOS |
| A container engine | Docker Engine 27 or later, or Podman 5 or later | The integration, security and durability tiers; the sandbox |
| gVisor (`runsc`) | Current release, on the Linux agents of the pipeline | The sandbox suites at the `UserSpaceKernel` level |
| PostgreSQL | 15, 16, 17 and 18, as containers | The store suites. No local installation is needed |
| Git | 2.45 or later | The API baseline and the changed-lines coverage gate |
| Pester | 3.4.0 (`build.ps1 gate-tests` installs it when missing) | The tests of the gates, `build/tests` |

A developer needs the SDK, PowerShell and a container engine. The unit, component and in-memory conformance tiers need the SDK only.

## 2. Where the code lives

Prism-Agents is a folder of the suite's one repository. Its solution is rooted in the folder `products/Prism-Agents`, beside its `requirements`, `architecture`, `design` and `implementation` folders.

```
products/Prism-Agents/
  Prism.Agents.slnx
  global.json  nuget.config  Directory.Build.props  Directory.Build.targets  Directory.Packages.props
  .editorconfig  BannedSymbols.txt  build.ps1
  build/            licences.allow.json  dependency-rules.json  mutation-scope.json  stryker-config.json  scripts/  tests/  local-feed/ (not in git)
  src/
    Prism.Agents.Abstractions/        Prism.Agents/
    Prism.Agents.Stores.PostgreSql/   Prism.Agents.PrismWorkflow/
    Prism.Agents.Mcp/                 Prism.Agents.PrismRag/
    Prism.Agents.Sandbox.Container/   Prism.Agents.Sandbox.Remote/    Prism.Agents.Sandbox.Executor/
    Prism.Agents.Server/              Prism.Agents.OpenTelemetry/     Prism.Agents.Cli/
    Prism.Agents.Tools/               Prism.Agents.Declarative/
    Prism.Agents.Testing/             Prism.Agents.Conformance/       Prism.Agents.Evaluation/
  tests/
    <one test project for each source project>
    Prism.Agents.ArchitectureTests/   Prism.Agents.FrameworkProbe/    Prism.Agents.Probe/    Prism.Agents.PrismWorkflow.Probe/
    Prism.Agents.IntegrationTests/    Prism.Agents.SecurityTests/     Prism.Agents.DurabilityTests/
    Prism.Agents.Benchmarks/          Prism.Agents.SampleTests/
  samples/          QuickStart/  DurableApprovals/  KnowledgeAgent/  CodeInterpreter/  MultiAgent/  ThirdPartyProvider/
  images/           sandbox-python/  executor/
```

The script that draws the design's figures, `prism-agents-figures.py`, is in the suite's `tools` folder with the other design tools.

The pipeline's definition lives where the suite's repository keeps its pipelines, `.github/workflows/prism-agents.yml`, and is filtered to changes under `products/Prism-Agents/` and `design/Prism-Agents/`. Until Prism Gateway, Prism-RAG's client and Prism AI Workflow are published as packages, `nuget.config` adds one local feed, `build/local-feed`, with package source mapping for `PrismAI.Gateway*`, `PrismAI.Workflow*` and `PrismAI.RAG.*`. `build.ps1 gateway-feed`, `build.ps1 workflow-feed` and `build.ps1 rag-feed` fill it from the builds of those components in the same repository, and the pipeline runs `gateway-feed` first. The feed is not in git. No project references a project of another component.

## 3. Projects and their references

A project may reference only what its row allows. The table is kept as data in `products/Prism-Agents/build/dependency-rules.json`, which the architecture tests of work package 0.4 read; this section shows it, and `ReferenceTableTests` fails when the two name different projects. The rule "no adapter references from the core" is rule 3 of the plan.

### 3.1 Source projects

| Project (package `PrismAI.Agents.*`) | Created by | May reference |
|---|---|---|
| `Prism.Agents.Abstractions` | WP-0.3 | `Microsoft.Extensions.AI.Abstractions`, `Microsoft.Agents.AI.Abstractions`, `Microsoft.Extensions.*.Abstractions`, `PrismAI.Gateway.Abstractions` |
| `Prism.Agents` (the core) | WP-0.3 | Abstractions; `Microsoft.Agents.AI`, `Microsoft.Agents.AI.Workflows`, `Microsoft.Extensions.AI`; `Microsoft.Extensions.Options`, `.Options.ConfigurationExtensions`, `.Configuration.Binder`, `.Hosting.Abstractions`, `.Http`, `.*.Abstractions`. *Revised 2026-12-23 (STATUS.md, section 4):* the binder and the options' configuration extensions added, to bind `Prism:Agents` without reflection. *Revised 2026-12-24 (WP-8.2):* `Microsoft.Extensions.Diagnostics.HealthChecks` added, for `AddPrismAgentsHealthChecks` on the host's `IHealthChecksBuilder` |
| `Prism.Agents.Stores.PostgreSql` | WP-3.1 | Abstractions; `Npgsql` |
| `Prism.Agents.PrismWorkflow` | WP-4.1 | Abstractions, the core; `PrismAI.Workflow`. *Revised 2026-12-23 (WP-0.6):* Prism AI Workflow ships no `PrismAI.Workflow.Abstractions` package |
| `Prism.Agents.Mcp` | WP-2.7 | Abstractions; `ModelContextProtocol` |
| `Prism.Agents.PrismRag` | WP-5.5 | Abstractions, the core; `PrismAI.RAG.Client`; optionally `Prism.Agents.Mcp`. *Revised 2026-12-24 (WP-5.5; STATUS.md, section 4):* the core added, for the composition extension `UsePrismRag` on `AgentBuilder` and the suite's telemetry names; `PrismAI.RAG.Client` comes from `build/local-feed`, which `build.ps1 rag-feed` fills |
| `Prism.Agents.Sandbox.Container` | WP-6.2 | Abstractions; `Docker.DotNet.Enhanced` |
| `Prism.Agents.Sandbox.Remote` | WP-6.5 | Abstractions |
| `Prism.Agents.Sandbox.Executor` | WP-6.6 | Abstractions, `Prism.Agents.Sandbox.Container`; ASP.NET Core |
| `Prism.Agents.Tools` | WP-2.9 | Abstractions |
| `Prism.Agents.Declarative` | WP-8.8 | Abstractions, the core; `Microsoft.Extensions.Configuration.Binder`. *Revised 2026-12-23 (WP-8.8):* the core added, so that a declared definition is built with `AgentBuilder` and checked by the same validator as one built in code (STATUS.md, section 4) |
| `Prism.Agents.OpenTelemetry` | WP-8.1 | Abstractions, the core; `OpenTelemetry.Extensions.Hosting` |
| `Prism.Agents.Server` | WP-8.4 | Abstractions, the core; ASP.NET Core; optionally `Prism.Agents.PrismWorkflow` |
| `Prism.Agents.Cli` | WP-3.11 | Abstractions, the core, `Prism.Agents.Stores.PostgreSql`, `Prism.Agents.Evaluation`; `Microsoft.Extensions.DependencyInjection`. *Revised 2026-12-24 (WP-3.11; STATUS.md, section 4):* the container, which `config explain` builds to run the engine's start-up check as a host does |
| `Prism.Agents.Testing` | WP-0.7 | Abstractions, the core, `Prism.Agents.Stores.PostgreSql` (WP-8.6, for `AgentTestHost.WithPostgreSql`); `PrismAI.Gateway.Testing`; `Microsoft.Extensions.TimeProvider.Testing`; `Testcontainers.PostgreSql` (WP-8.6) |
| `Prism.Agents.Conformance` | WP-1.3 | Abstractions, `Prism.Agents.Testing`; `xunit.v3.extensibility.core`, `AwesomeAssertions` |
| `Prism.Agents.Evaluation` | WP-8.7 | Abstractions, the core, `Prism.Agents.Testing`; `Microsoft.Extensions.AI.Evaluation`, `.Quality` and `.Reporting` (WP-8.7, design 13, section 7) |
| `Prism.Agents.Protocols.A2A` | WP-7.5 | Abstractions; `A2A.AspNetCore` (and `A2A` through it); ASP.NET Core. *Added 2026-12-24 (WP-7.5; STATUS.md, section 4):* a preview, versioned `0.1.0-preview.1`, built from `Prism.Agents.Protocols.A2A.slnf`, left out of the version 1.0 packages; the protocol's own SDK is used directly, not Agent Framework's hosting package for it, which brings `Microsoft.ML.Tokenizers` (decision D14) |

No source project references a model provider's SDK, a tokenizer or a price table: those are Prism Gateway's (decision D14). The package `PrismAI.Agents.Protocols.A2A` of work package 7.5 is a preview package, built from `src/Prism.Agents.Protocols.A2A` in a solution filter of its own, and is not part of version 1.0.

### 3.2 Test projects

| Project | Tiers | Notes |
|---|---|---|
| `Prism.Agents.Abstractions.Tests`, `Prism.Agents.Tests` | Unit, Component | The component tier uses `AgentTestHost` |
| `<adapter>.Tests`, one for each adapter project | Unit, Component | No container |
| `Prism.Agents.ArchitectureTests` | Unit | NetArchTest and reflection over the built assemblies |
| `Prism.Agents.FrameworkProbe` | A console program | Exists, with its own exact pins; it is not in the solution and takes none of its build settings |
| `Prism.Agents.Probe` | Unit (`FrameworkProbeTests`) | Work package 0.5: the behaviours of the console program as tests, at the solution's pinned framework version, with a record for each version. *Revised 2026-12-23 (STATUS.md, section 4):* the plan put the tests in the console program's project |
| `Prism.Agents.PrismWorkflow.Probe` | Integration | Work package 0.6 |
| `Prism.Agents.Conformance.Tests` | Conformance | Runs every suite against the in-memory implementations |
| `Prism.Agents.IntegrationTests` | Integration, Conformance | PostgreSQL, Prism AI Workflow embedded, a container engine, through Testcontainers |
| `Prism.Agents.SecurityTests` | Security | Isolation, escape, injection fixtures, transport |
| `Prism.Agents.DurabilityTests` | Durability | Fault injection at every write |
| `Prism.Agents.Benchmarks` | Perf | BenchmarkDotNet and load tests |
| `Prism.Agents.SampleTests` | Samples | Builds and runs each sample with the scripted model |

*Revised 2026-12-23 (WP-3.1, WP-3.2, WP-3.5; STATUS.md, section 4):* `Prism.Agents.Stores.PostgreSql.Tests` is an adapter's project with one class of the integration tier, `RunReaderTests`, which asks a PostgreSQL in a container for its plan of the stores' internal statements; `build.ps1 test-integration` runs it with `Prism.Agents.IntegrationTests`. The isolation suite on PostgreSQL is in `Prism.Agents.IntegrationTests` with the trait `Security`, which `test-security` reads, and the store time of a step is a perf test there too: `Prism.Agents.SecurityTests` and `Prism.Agents.Benchmarks` are made when a test needs them. The coverage of `Prism.Agents.Stores.PostgreSql` is measured by `coverage-gate -Integration`, since its code runs against PostgreSQL only.

## 4. Build files

| File | Content |
|---|---|
| `global.json` | SDK 11.0.100, `rollForward: latestFeature`; `Microsoft.Testing.Platform` as the test runner |
| `Directory.Build.props` | `TargetFramework` `net11.0`; `LangVersion` latest; nullable and implicit usings on; `TreatWarningsAsErrors`; `AnalysisLevel` latest-recommended, as Prism Gateway's; deterministic builds; `PackageLicenseExpression` `Apache-2.0`; Source Link; `IsPackable` false by default and true under `src/`; `InternalsVisibleTo` for each project's test project only |
| `Directory.Build.targets` | Analyzer packages for every project: `Microsoft.CodeAnalysis.BannedApiAnalyzers`, `Microsoft.CodeAnalysis.PublicApiAnalyzers` under `src/`, `Meziantou.Analyzer`; the notices target |
| `Directory.Packages.props` | Central package management with transitive pinning. The versions of section 4.1 |
| `BannedSymbols.txt` | `System.Diagnostics.Process.Start`, `Assembly.Load*`, `CSharpScript`, `DateTime.Now`, `DateTime.UtcNow`, `Task.Result`, `Task.Wait`, `Thread.Sleep`, `new HttpClient()`, `Environment.GetEnvironmentVariable` outside composition (SEC-5, SBX-1, PLT-7) |
| `.editorconfig` | The suite's formatting and naming rules; file-scoped namespaces; `dotnet format` is authoritative |
| `build/scripts/Gates.psm1` | The coverage, licence, status, documentation and release-check gates, tested by `build/tests` (Pester). Coverage is collected as Cobertura by `Microsoft.Testing.Extensions.CodeCoverage` and merged here; code a source generator writes under `obj/` is outside the measure. *Revised 2026-12-23 (STATUS.md, section 4):* replaces `build/coverage.runsettings` and ReportGenerator, as in Prism Gateway; the testing package is measured, at the adapter thresholds that WP-0.7 sets |
| `build/licences.allow.json` | Apache-2.0, MIT, BSD-2-Clause, BSD-3-Clause, ISC, PostgreSQL, MS-PL for reference assemblies only (NFR-LIC-2) |
| `PublicAPI.Shipped.txt`, `PublicAPI.Unshipped.txt` beside each packable project | The shipped and unshipped public API of each packable project (EXT-5), RS0016 and RS0017 as errors. *Revised 2026-12-23 (STATUS.md, section 4):* beside the projects rather than in `build/api`, as the analyzer and Prism Gateway keep them |

### 4.1 Pinned versions

| Package | Version | Package | Version |
|---|---|---|---|
| `Microsoft.Agents.AI`, `.Abstractions`, `.Workflows` | 1.29.0 | `Microsoft.Extensions.AI`, `.Abstractions` | 11.1.0. *Revised 2026-12-23 (STATUS.md, section 4):* was 11.0.1; Prism Gateway 1.0.0-alpha.1 needs at least 11.1.0 |
| `ModelContextProtocol` | 2.4.0 | `Npgsql` | 10.0.4 |
| `Docker.DotNet.Enhanced` | 4.3.3 | `OpenTelemetry.*` | 1.21.0 |
| `xunit.v3` | 4.0.3 | `AwesomeAssertions` | 9.6.0 |
| `NSubstitute` | 6.2.0 | `Verify.XunitV3` | 33.7.2 |
| `CsCheck` | 5.0.1 | `Testcontainers`, `Testcontainers.PostgreSql` | 4.17.0 |
| `WireMock.Net` | 2.32.0 | `NetArchTest.Rules` | 1.4.5 |
| `BenchmarkDotNet` | 0.15.8 | `Microsoft.Testing.Extensions.CodeCoverage` | 18.12.0 |
| `dotnet-reportgenerator-globaltool` | 5.6.1 | `dotnet-stryker` | 5.1.0 |

The design requires Agent Framework 1.29 or later ([design 01](../design/01-solution-structure-and-conventions.md), section 10). The behaviour probe was run at 1.28.0; work package 0.5 repeated it at 1.29.0, and `Directory.Packages.props` pins 1.29.0 as `FrameworkVersion`, which the nightly matrix overrides. The console probe keeps its own exact pins. `NetArchTest.Rules`, `Verify.XunitV3` and `dotnet-reportgenerator-globaltool` are not used yet: the architecture rules are reflection over the built assemblies, and the snapshots of phase 0 are plain files. Microsoft.Extensions.* and ASP.NET Core packages are on the 11.0 line (11.0.1). *Added 2026-12-23 (WP-9.6):* the bill-of-materials tool `CycloneDX` 6.3.2, as Prism Gateway pins it, is a local tool of `.config/dotnet-tools.json`, beside `dotnet-stryker`.

## 5. Bootstrap

Work package 0.1 runs these once, from `products/Prism-Agents/`, and commits the result.

```
dotnet new sln --format slnx --name Prism.Agents
dotnet new classlib -o src/Prism.Agents.Abstractions
dotnet new classlib -o src/Prism.Agents
dotnet new xunit3   -o tests/Prism.Agents.Abstractions.Tests
dotnet new xunit3   -o tests/Prism.Agents.Tests
dotnet new xunit3   -o tests/Prism.Agents.ArchitectureTests
dotnet sln add (Get-ChildItem -Recurse -Filter *.csproj)
dotnet new tool-manifest
dotnet tool install dotnet-stryker --version 5.1.0
```

Every other project is created by the work package that section 3 names, with the same two commands and a row in the solution. A project file holds its references and nothing that `Directory.Build.props` already sets.

## 6. Build targets

`build.ps1 <target> [-Project <name>] [-Projects <names>] [-Configuration Release]` is the one entry point, for a developer and for the pipeline. A target exits non-zero on failure.

| Target | What it does |
|---|---|
| `restore` | `dotnet restore`. *Revised 2026-12-23 (STATUS.md, section 4):* not in locked mode: the packages of the local feed are packed again at the same version, which changes their content hash |
| `build` | `dotnet build` with warnings as errors |
| `format` | `dotnet format --verify-no-changes` |
| `test-unit` | Tests with `Category=Unit` |
| `test-component` | `Category=Component`: the in-process host, in-memory stores, the scripted model |
| `test-conformance` | `Category=Conformance`: every suite on the in-memory implementations; with `-Integration`, on PostgreSQL, Prism AI Workflow and the container engine too |
| `test-integration` | `Category=Integration`: needs a container engine |
| `test-security` | `Category=Security` |
| `test-durability` | `Category=Durability` |
| `test-samples` | Builds every sample and runs `Prism.Agents.SampleTests` |
| `bench` | `Category=Perf`, and the benchmarks, against the budgets of [design 13](../design/13-test-strategy-and-quality-gates.md), section 9 |
| `architecture` | `Prism.Agents.ArchitectureTests` |
| `api-baseline` | Fails when the public API differs from `build/api` without an entry in the unshipped file |
| `licences` | Checks every package of the restore graph against the allow-list, and regenerates `THIRD-PARTY-NOTICES.txt` |
| `coverage-gate` | Merges coverage, applies the thresholds of section 8, and checks changed lines against the merge base |
| `mutation` | Stryker over the projects of section 8 |
| `verify` | `format`, `build`, `architecture`, `api-baseline`, `licences` |
| `vulnerability` | `dotnet list package --vulnerable --include-transitive`; High and Critical fail (NFR-SEC-3). *Revised 2026-12-23 (WP-9.6):* unless `build/release/vulnerability-exceptions.json` records an exception that has not expired |
| `docs` | The documentation build: relative links resolve and code fences close, in `design/Prism-Agents` and `Prism-Agents` (NFR-MNT-2) |
| `gate-tests` | The Pester tests of the gates, `build/tests` |
| `gateway-feed`, `workflow-feed`, `rag-feed` | Pack Prism Gateway, Prism AI Workflow, or Prism-RAG's client, from the same repository into `build/local-feed` |
| `probe` | Runs the framework probe and compares its summary with the recorded one |
| `release-check` | The release criteria of work package 9.7 |
| `pack`, `pack-local` | *Added 2026-12-23 (WP-9.6):* every packable project of `src/`, with symbols, README, notices and Source Link, as a continuous-integration build in an artifacts folder of its own, stamped with the commit's time: `pack [-Version]` into `build/release/packages` (with a version, checked against the previous release tag and the API baseline), `pack-local` at the version of `Directory.Build.props` into `build/local-feed`, for the suite's other components |
| `package-check` | *Added 2026-12-23 (WP-9.6):* the content of each package; throw-away consumers that restore the packages from their folder alone, build, and load every assembly; the licence allow-list, the notices and the vulnerability scan on the graph they bring. Writes `build/release/package-check.md` |
| `bom` | *Added 2026-12-23 (WP-9.6):* a CycloneDX bill of materials for each package, by the pinned tool, into `build/release/bom` |
| `signatures` | *Added 2026-12-23 (WP-9.6):* reports the unsigned packages; with `-RequireSignatures`, refuses them. Signing is deferred (the owner's decision) |
| `release-notes`, `api-ship` | *Added 2026-12-23 (WP-9.6):* the release notes from `STATUS.md`; the move of the public API from unshipped to shipped, on the release commit |
| `release` | *Added 2026-12-23 (WP-9.6):* `-Version` from the tag: the version check, `licences`, `pack`, a second pack that must be byte-identical, `package-check`, `bom`, `vulnerability`, `signatures`, `release-notes`, and the provenance record `build/release/provenance.intoto.json` |
| `status` | Checks that `STATUS.md` and the traceability matrix name every work package and every requirement |

## 7. Test tiers

Every test carries the trait `Category`. A tier never needs more than its row states.

| Tier | Needs | Runs on |
|---|---|---|
| Unit | Nothing | Every pull request |
| Component | Nothing: `AgentTestHost`, in-memory stores, the scripted model, a fake clock | Every pull request |
| Conformance | Nothing in memory; containers with `-Integration` | Every pull request in memory; nightly on the matrix |
| Integration | A container engine | Every pull request, for the projects that changed; nightly in full |
| Security | A container engine, gVisor for the escape set | Nightly; on a pull request that touches tenancy, the sandbox or the outbound guard |
| Durability | A container engine | Nightly |
| Perf | The reference deployment | Weekly, and before a release |
| Samples | Nothing | Every pull request |
| Release | Everything | Before a release |
| Live | A real model, a real Prism-RAG | Manual, never a gate |

## 8. Coverage and mutation

| Scope | Lines | Branches | Mutation score |
|---|---|---|---|
| `Prism.Agents.Abstractions`, `Prism.Agents` ("core thresholds") | ≥ 90% | ≥ 80% | ≥ 70% for the stepper, the tool pipeline, the approval logic, quotas and the audit chain |
| Every adapter project ("adapter thresholds") | ≥ 80% | ≥ 70% | — |
| Changed lines of a pull request | ≥ 90% | — | — |

Coverage counts the unit, component and in-memory conformance tiers. A line covered only by an integration test does not count towards the core thresholds.

## 9. The pipeline

| Stage | Trigger | Steps | Gate |
|---|---|---|---|
| Pull request | A change under `products/Prism-Agents/` | `restore`, `verify`, `test-unit`, `test-component`, `test-conformance`, `test-samples`, `test-integration` for changed projects, `coverage-gate`, `probe`, `status` | All must pass; no live model; no internet beyond the package feeds |
| Nightly | Schedule | Everything of a pull request in full; `test-conformance -Integration` on PostgreSQL 15 to 18; `test-security`; `test-durability`; the framework version matrix (lowest supported and newest); `mutation` | A failure opens an issue and blocks a release |
| Weekly | Schedule | `bench` on the reference deployment; the platform matrix (Windows, Linux x64 and arm64, macOS) | Budgets of design 13, section 9 |
| Release | A tag | Everything above; packing, signing, the bill of materials, the vulnerability scan, the image scan and signature; `release-check` | Work package 9.6 and 9.7 |

## 10. Conventions

- One public type per file. Namespaces follow folders under `Prism.Agents.*`.
- Every asynchronous method takes a `CancellationToken` as its last parameter and never blocks ([design 01](../design/01-solution-structure-and-conventions.md), section 5). Time comes from `TimeProvider`.
- Options classes are bound under `Prism:Agents:` and validated at start-up with `IValidateOptions<T>`. An invalid option fails start-up with an `AgentConfigurationException` that names the key and the fix.
- A failed operation throws an `AgentException` with an `AgentError` from the catalogue. A run that ends returns a `RunResult`. No other shape crosses a public boundary.
- A test class name ends in `Tests`, a benchmark in `Benchmark`. A test name reads as a sentence about behaviour.
- A branch is named `wp-<p>.<n>-<slug>`, and a pull request delivers one work package or a stated slice of one.
- Text that a model produced, a tool returned or a server described is data. It is never concatenated into instructions, and never logged above the debug level without redaction.
