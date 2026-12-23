# 00 — Solution Structure and Bootstrap

This document fixes what every work package relies on: where the code lives, which projects exist and what each may reference, the build files, the commands, the test tiers, the coverage gates and the pipeline. Work package 0.1 creates what sections 2 to 5 describe, and work package 0.2 creates what sections 6 to 9 describe. Later work packages add projects only where section 3 already lists them.

Sources: [design 01](../design/01-solution-structure-and-conventions.md) (names, packages, dependency rules, layout, conventions) and [design 13](../design/13-test-strategy-and-quality-gates.md) (tiers, tooling, gates, the pipeline).

## 1. Prerequisites

| Item | Version | Needed for |
|---|---|---|
| .NET SDK | 10.0.400, pinned by `global.json` with `rollForward: latestFeature` | Everything |
| PowerShell | 7.4 or later | `build.ps1`, on Windows, Linux and macOS |
| A container engine | Docker Engine 27 or later, or Podman 5 or later | The integration, security and durability tiers; the sandbox |
| gVisor (`runsc`) | Current release, on the Linux agents of the pipeline | The sandbox suites at the `UserSpaceKernel` level |
| PostgreSQL | 15, 16, 17 and 18, as containers | The store suites. No local installation is needed |
| Git | 2.45 or later | The API baseline and the changed-lines coverage gate |

A developer needs the SDK, PowerShell and a container engine. The unit, component and in-memory conformance tiers need the SDK only.

## 2. Where the code lives

Prism-Agents is a folder of the suite's one repository. Its solution is rooted in the folder `Prism-Agents`, beside its `requirements`, `architecture`, `design` and `implementation` folders.

```
Prism-Agents/
  Prism.Agents.slnx
  global.json  nuget.config  Directory.Build.props  Directory.Build.targets  Directory.Packages.props
  .editorconfig  BannedSymbols.txt  build.ps1
  build/            coverage.runsettings  licences.allow.json  api/  stryker-config.json  pipeline scripts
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
    Prism.Agents.ArchitectureTests/   Prism.Agents.FrameworkProbe/    Prism.Agents.PrismWorkflow.Probe/
    Prism.Agents.IntegrationTests/    Prism.Agents.SecurityTests/     Prism.Agents.DurabilityTests/
    Prism.Agents.Benchmarks/          Prism.Agents.SampleTests/
  samples/          QuickStart/  DurableApprovals/  KnowledgeAgent/  CodeInterpreter/  MultiAgent/  ThirdPartyProvider/
  images/           sandbox-python/  executor/
  tools/            prism-agents-figures.py
```

The pipeline's definition lives where the suite's repository keeps its pipelines, and is filtered to changes under `Prism-Agents/`. Until Prism Gateway, Prism-RAG's client and Prism AI Workflow are published as packages, `nuget.config` adds one local feed, `build/local-feed`, which the pipeline fills from the builds of those components in the same repository. No project references a project of another component.

## 3. Projects and their references

A project may reference only what its row allows. Work package 0.4 turns this table into architecture tests, and the rule "no adapter references from the core" is rule 3 of the plan.

### 3.1 Source projects

| Project (package `PrismAI.Agents.*`) | Created by | May reference |
|---|---|---|
| `Prism.Agents.Abstractions` | WP-0.3 | `Microsoft.Extensions.AI.Abstractions`, `Microsoft.Agents.AI.Abstractions`, `Microsoft.Extensions.*.Abstractions`, `PrismAI.Gateway.Abstractions` |
| `Prism.Agents` (the core) | WP-0.3 | Abstractions; `Microsoft.Agents.AI`, `Microsoft.Agents.AI.Workflows`, `Microsoft.Extensions.AI`; `Microsoft.Extensions.Options`, `.Hosting.Abstractions`, `.Http` |
| `Prism.Agents.Stores.PostgreSql` | WP-3.1 | Abstractions; `Npgsql` |
| `Prism.Agents.PrismWorkflow` | WP-4.1 | Abstractions, the core; `PrismAI.Workflow`, `PrismAI.Workflow.Abstractions` |
| `Prism.Agents.Mcp` | WP-2.7 | Abstractions; `ModelContextProtocol` |
| `Prism.Agents.PrismRag` | WP-5.5 | Abstractions; `PrismAI.RAG.Client`; optionally `Prism.Agents.Mcp` |
| `Prism.Agents.Sandbox.Container` | WP-6.2 | Abstractions; `Docker.DotNet.Enhanced` |
| `Prism.Agents.Sandbox.Remote` | WP-6.5 | Abstractions |
| `Prism.Agents.Sandbox.Executor` | WP-6.6 | Abstractions, `Prism.Agents.Sandbox.Container`; ASP.NET Core |
| `Prism.Agents.Tools` | WP-2.9 | Abstractions |
| `Prism.Agents.Declarative` | WP-8.8 | Abstractions; `Microsoft.Extensions.Configuration.Binder` |
| `Prism.Agents.OpenTelemetry` | WP-8.1 | Abstractions, the core; `OpenTelemetry.Extensions.Hosting` |
| `Prism.Agents.Server` | WP-8.4 | Abstractions, the core; ASP.NET Core; optionally `Prism.Agents.PrismWorkflow` |
| `Prism.Agents.Cli` | WP-3.11 | Abstractions, the core, `Prism.Agents.Stores.PostgreSql`, `Prism.Agents.Evaluation` |
| `Prism.Agents.Testing` | WP-0.7 | Abstractions, the core; `PrismAI.Gateway.Testing`; `Microsoft.Extensions.TimeProvider.Testing` |
| `Prism.Agents.Conformance` | WP-1.3 | Abstractions, `Prism.Agents.Testing`; `xunit.v3.extensibility.core`, `AwesomeAssertions` |
| `Prism.Agents.Evaluation` | WP-8.7 | Abstractions, the core, `Prism.Agents.Testing` |

No source project references a model provider's SDK, a tokenizer or a price table: those are Prism Gateway's (decision D14). The package `PrismAI.Agents.Protocols.A2A` of work package 7.5 is a preview package, built from `src/Prism.Agents.Protocols.A2A` in a solution filter of its own, and is not part of version 1.0.

### 3.2 Test projects

| Project | Tiers | Notes |
|---|---|---|
| `Prism.Agents.Abstractions.Tests`, `Prism.Agents.Tests` | Unit, Component | The component tier uses `AgentTestHost` |
| `<adapter>.Tests`, one for each adapter project | Unit, Component | No container |
| `Prism.Agents.ArchitectureTests` | Unit | NetArchTest and reflection over the built assemblies |
| `Prism.Agents.FrameworkProbe` | Unit (as `FrameworkProbeTests`) and a console program | Exists. Work package 0.5 adds the test wrapper |
| `Prism.Agents.PrismWorkflow.Probe` | Integration | Work package 0.6 |
| `Prism.Agents.Conformance.Tests` | Conformance | Runs every suite against the in-memory implementations |
| `Prism.Agents.IntegrationTests` | Integration, Conformance | PostgreSQL, Prism AI Workflow embedded, a container engine, through Testcontainers |
| `Prism.Agents.SecurityTests` | Security | Isolation, escape, injection fixtures, transport |
| `Prism.Agents.DurabilityTests` | Durability | Fault injection at every write |
| `Prism.Agents.Benchmarks` | Perf | BenchmarkDotNet and load tests |
| `Prism.Agents.SampleTests` | Samples | Builds and runs each sample with the scripted model |

## 4. Build files

| File | Content |
|---|---|
| `global.json` | SDK 10.0.400; `Microsoft.Testing.Platform` as the test runner |
| `Directory.Build.props` | `TargetFramework` `net10.0`; `LangVersion` latest; nullable and implicit usings on; `TreatWarningsAsErrors`; `AnalysisLevel` latest-all; deterministic builds; `PackageLicenseExpression` `Apache-2.0`; Source Link; `IsPackable` false by default and true under `src/`; `InternalsVisibleTo` for each project's test project only |
| `Directory.Build.targets` | Analyzer packages for every project: `Microsoft.CodeAnalysis.BannedApiAnalyzers`, `Microsoft.CodeAnalysis.PublicApiAnalyzers` under `src/`, `Meziantou.Analyzer`; the notices target |
| `Directory.Packages.props` | Central package management with transitive pinning. The versions of section 4.1 |
| `BannedSymbols.txt` | `System.Diagnostics.Process.Start`, `Assembly.Load*`, `CSharpScript`, `DateTime.Now`, `DateTime.UtcNow`, `Task.Result`, `Task.Wait`, `Thread.Sleep`, `new HttpClient()`, `Environment.GetEnvironmentVariable` outside composition (SEC-5, SBX-1, PLT-7) |
| `.editorconfig` | The suite's formatting and naming rules; file-scoped namespaces; `dotnet format` is authoritative |
| `build/coverage.runsettings` | Cobertura output; exclusions for generated code and `*.Testing` |
| `build/licences.allow.json` | Apache-2.0, MIT, BSD-2-Clause, BSD-3-Clause, ISC, PostgreSQL, MS-PL for reference assemblies only (NFR-LIC-2) |
| `build/api/*.txt` | The shipped and unshipped public API of each packable project (EXT-5) |

### 4.1 Pinned versions

| Package | Version | Package | Version |
|---|---|---|---|
| `Microsoft.Agents.AI`, `.Abstractions`, `.Workflows` | 1.29.x (see below) | `Microsoft.Extensions.AI`, `.Abstractions` | 11.0.1 |
| `ModelContextProtocol` | 2.4.0 | `Npgsql` | 10.0.4 |
| `Docker.DotNet.Enhanced` | 4.3.3 | `OpenTelemetry.*` | 1.21.0 |
| `xunit.v3` | 4.0.3 | `AwesomeAssertions` | 9.6.0 |
| `NSubstitute` | 6.2.0 | `Verify.XunitV3` | 33.7.2 |
| `CsCheck` | 5.0.1 | `Testcontainers`, `Testcontainers.PostgreSql` | 4.17.0 |
| `WireMock.Net` | 2.32.0 | `NetArchTest.Rules` | 1.4.5 |
| `BenchmarkDotNet` | 0.15.8 | `Microsoft.Testing.Extensions.CodeCoverage` | 18.12.0 |
| `dotnet-reportgenerator-globaltool` | 5.6.1 | `dotnet-stryker` | 5.1.0 |

The design requires Agent Framework 1.29 or later ([design 01](../design/01-solution-structure-and-conventions.md), section 10). The behaviour probe was run at 1.28.0. Work package 0.5 repeats it at 1.29 and fixes the exact patch version here. Until then the build pins 1.28.0 and the probe project keeps its own exact pins.

## 5. Bootstrap

Work package 0.1 runs these once, from `Prism-Agents/`, and commits the result.

```
dotnet new sln --format slnx --name Prism.Agents
dotnet new classlib -o src/Prism.Agents.Abstractions
dotnet new classlib -o src/Prism.Agents
dotnet new xunit3   -o tests/Prism.Agents.Abstractions.Tests
dotnet new xunit3   -o tests/Prism.Agents.Tests
dotnet new xunit3   -o tests/Prism.Agents.ArchitectureTests
dotnet sln add (Get-ChildItem -Recurse -Filter *.csproj)
dotnet new tool-manifest
dotnet tool install dotnet-reportgenerator-globaltool --version 5.6.1
dotnet tool install dotnet-stryker --version 5.1.0
```

Every other project is created by the work package that section 3 names, with the same two commands and a row in the solution. A project file holds its references and nothing that `Directory.Build.props` already sets.

## 6. Build targets

`build.ps1 <target> [-Project <name>] [-Projects <names>] [-Configuration Release]` is the one entry point, for a developer and for the pipeline. A target exits non-zero on failure.

| Target | What it does |
|---|---|
| `restore` | `dotnet restore` in locked mode |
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
| `probe` | Runs the framework probe and compares its summary with the recorded one |
| `release-check` | The release criteria of work package 9.7 |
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
| Pull request | A change under `Prism-Agents/` | `restore`, `verify`, `test-unit`, `test-component`, `test-conformance`, `test-samples`, `test-integration` for changed projects, `coverage-gate`, `probe`, `status` | All must pass; no live model; no internet beyond the package feeds |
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
