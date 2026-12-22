# Building and testing

**Level:** Beginner → Advanced · **Status:** Available now — every target listed by `./build.ps1` runs today

## In short

One script, `build.ps1`, runs every build step, and the CI pipeline calls the same targets you run locally, so a green local run predicts a green pipeline. Restore once with `./build.ps1 restore`, then before every commit run `./build.ps1 verify` (format, lint, build with warnings as errors, contract checks) and `./build.ps1 test-unit`. Tests are .NET projects on xUnit v3 and Microsoft.Testing.Platform, grouped into tiers by a `Category` trait, plus Vitest for the web workspaces. Run `./build.ps1` with no arguments to see the targets; a target marked `-` does not exist yet.

## Prerequisites

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 10.0.400, from `global.json` (roll-forward `latestFeature`). CI installs exactly 10.0.400: another patch changes the trimming analyzers and a locked restore fails | Everything .NET |
| PowerShell | 7 or later (`pwsh`) | `build.ps1`; `build.sh` is a wrapper that calls it |
| Node.js and npm | Node.js 22.22.2 or later on the 22 line, or 24.15.0 or later (`engines` in `package.json`; `.nvmrc` says `22`); npm 10 or later | The web client and the TypeScript client |
| Container runtime | Docker-compatible | Component, integration and end-to-end tests (Testcontainers, Aspire), and running the application model |
| Git | Any recent | Changed-line coverage and the secret scan read the history and the tracked files |

Nothing else is installed globally: the .NET tools (`dotnet-ef`, `reportgenerator`, `dotnet-stryker`, `kiota`) come from the local manifest `.config/dotnet-tools.json`, and Pester is downloaded into `artifacts/tools`.

## First build

From `Prism-RAG/`:

```powershell
./build.ps1 restore      # locked-mode NuGet restore, npm ci, local tools
./build.ps1 verify
./build.ps1 test-unit
```

`restore` runs a clean `npm ci`, which is slow: about fifteen minutes on a slow machine. Start it in the background and keep it. From a POSIX shell, `./build.sh verify` does the same as `./build.ps1 verify`.

After changing a package version, run `./build.ps1 restore -Update`: it re-resolves NuGet packages and rewrites the `packages.lock.json` files, and runs `npm install` to rewrite `package-lock.json`. Then `./build.ps1 notices` regenerates `THIRD-PARTY-NOTICES.md`. Pinned versions are recorded in design document 01, section 10, and implementation document 00, section 4: change them there too.

## The build targets

`./build.ps1 <target> [-Project <name>] [-Projects <a,b>] [-Configuration Debug|Release] [-Check] [-Fix] [-Update] [-Changed] [-Smoke]`

| Target | What it does | Options |
|---|---|---|
| `restore` | `dotnet restore` in locked mode, `npm ci`, `dotnet tool restore` | `-Update` re-resolves and rewrites the lock files |
| `build` | Builds the solution with warnings as errors, then `web-build` | `-Configuration` |
| `format` | `dotnet format` verification and Prettier check over the solution root | `-Fix` applies both |
| `web-lint` | ESLint and the TypeScript type-check of both web workspaces | |
| `web-client-check` | Fails when the TypeScript client's generated types differ from `openapi/v1.json` | |
| `web-test` | Vitest with coverage for both workspaces; Cobertura under `artifacts/test/web/<workspace>` | |
| `web-build` | Production build of the web client; fails over the bundle-size budget (entry ≤ 250 kB gzip) | |
| `test-unit` | .NET tests with `Category=Unit`, with coverage and TRX under `artifacts/test/unit`, then `web-test` | `-Project <test project>` runs one project and skips the web tests |
| `test-component` | `Category=Component`: a module or host in process, PostgreSQL in a container | `-Project` |
| `test-conformance` | `Category=Conformance`: every port implementation against its kit | `-Changed` is accepted; every kit runs until there are enough plugins to select |
| `test-integration` | `Category=Integration`: cross-module flows on real infrastructure in containers | `-Project` |
| `test-e2e` | `Category=E2E`: journeys through the public API on the Aspire application model | `-Smoke` runs the subset marked `Smoke=true` |
| `test-security` | `Category=Security`: the isolation suite and the authorization matrix | `-Project` |
| `test-chaos` | `Category=Chaos`: replicas of the API host and workers on one database, killed and restarted while runs go on (WP-6.17); the Standard Compose profile's hosts and dependencies killed, paused and cut off, and its API replicas replaced under load (WP-9.9, [Performance, load, soak and chaos](../operate/performance.md)) | `-Project` |
| `test-load` | `Category=Perf`, without coverage: the load scenarios and benchmarks, gated on their NFR targets, at the profile `PRISMRAG_LOAD_PROFILE` names; reports in `artifacts/perf/<profile>` | `-Project`; run with `-Configuration Release` |
| `test-soak` | `Category=Soak`, without coverage: the soak for the profile's time | run with `-Configuration Release` |
| `test-scale` | `Category=Scale`, without coverage: the large-scale validation (the scale corpus on each search store, 10,000 workspaces, autoscaled ingestion) at the profile `PRISMRAG_SCALE_PROFILE` names; reports in `artifacts/perf/scale-<profile>`; see [Large-scale validation](../operate/scale-validation.md) | `-Project`; run with `-Configuration Release` |
| `bench` | The `Perf` tests whose class ends in `Bench`, without coverage, then their figures against the runner's baseline (`PRISMRAG_BENCH_RUNNER`): more than 15 % worse fails | `-Update` records the run as the baseline |
| `test-ui` | Builds the web client, installs Chromium (with its system libraries on Linux), runs `Category=UI` against the API host serving the build | |
| `test-build` | The Pester tests of the build scripts (`tests/build/*.Tests.ps1`), with Pester 5.7.1 downloaded into `artifacts/tools` | |
| `arch` | `PrismRag.ArchitectureTests` and `PrismRag.FrameworkProbe` (both also run in `test-unit`) | |
| `openapi-check` | Generates the API description from the host and diffs it against `openapi/v1.json`, failing on a breaking change; regenerates the .NET client and fails if `Generated/` differs | `-Update` writes the new description and regenerates both clients, for an intended API change |
| `api-check` | Verifies the public-API baselines (`PublicAPI.Shipped.txt`, `PublicAPI.Unshipped.txt`) | |
| `coverage` | Merges every coverage report under `artifacts/test` into one Cobertura file and an HTML report in `artifacts/coverage` | |
| `coverage-gate` | Applies `build/coverage-thresholds.json` to the merged report, including changed lines | `-Projects` limits the table |
| `mutation` | Stryker.NET on each core project that has a test project; fails below 70 % | `-Project <source project>`, `-Changed`, `-Part 2-of-4`, `-Check` |
| `scan` | Vulnerable NuGet and npm packages, licences of shipped npm packages, secrets in tracked files | |
| `scan-history` | Secrets in the whole git history, with Gitleaks in Docker from a bare mirror; values redacted; reviewed fixtures in `build/gitleaks-ignore.txt` (some 16 minutes) | Docker |
| `provenance` | Text the tracked files have in common with the reference implementation, whose code is never copied: identical lines of 50 characters or more and identical passages of 40 words or more, whatever their layout. Reviewed generic matches are in `build/provenance.json`, each with its reason; any other fails it. The report goes to `artifacts/provenance` (about 10 seconds) | A clone of the reference under `references/` in the repository or `../references/` beside it; without one it passes and says so |
| `evidence-pack` | The compliance evidence pack from the current commit (which must be committed): checks the controls mapping's links, generates the data-flow inventory, runs every linked test (the scripted compliance scenario among them) with its TRX report, runs `scan` and `scan-history`, adds the penetration test's state, and writes an index and a manifest into `artifacts/evidence-pack/<commit>`; see [Compliance evidence pack](../compliance/evidence-pack.md) | Docker; `PRISMRAG_PENTEST_REPORT` names a penetration-test report to include |
| `deps-check` | Fails when a project not listed in `build/PreviewAdapters.txt` resolves a pre-release package | |
| `notices` | Regenerates `THIRD-PARTY-NOTICES.md` from the lock files | `-Check` fails when it is stale |
| `status` | Regenerates the summary and tables of `implementation/STATUS.md` from the phase files | `-Check` fails when stale or when a tracking rule is broken |
| `pack` | NuGet packages of the test toolkit and the conformance kits into `artifacts/packages` | |
| `images` | The container images into the local Docker, each with its bill of materials and vulnerability report under `artifacts/images` ([Images](../deploy/images.md)) | `-Project <image>`; `PRISMRAG_IMAGE_PLATFORMS=linux-x64,linux-arm64` for both architectures |
| `deploy-assets` | Checks the Compose files and the Kubernetes manifests against the options catalogue (`PrismRag.Deployment.Tests`), renders and validates each Kubernetes overlay, pins the third-party images by digest; output under `artifacts/deploy` | |
| `verify` | `format`, `web-lint`, `build`, `status -Check`, `deps-check`, `arch`, `api-check`, `openapi-check`, `web-client-check` | |
| `ci-pr` | `restore`, `verify`, `test-build`, `test-unit`, `test-component`, `test-conformance -Changed`, `test-integration`, `test-e2e -Smoke`, `test-security`, `coverage`, `coverage-gate`, `pack`, `scan` | |
| `ci-nightly` | The suites too slow for every change: full conformance, full end-to-end, `test-chaos`, `test-ui`, `test-eval` (with Qdrant, Chinese and layout), `bench`, `mutation`. Not `ci-pr`: run that too for everything. Run `restore` first, and `layout-assets` for the layout tests | `-Project conformance`, `e2e`, `chaos`, `ui`, `eval`, `bench` or `mutation` runs one suite |

Every test tier, `test-unit` included, runs every test project at once. Where the container engine cannot start all the containers of the container tiers (`test-component`, `test-conformance`, `test-integration`, `test-e2e`, `test-security`, `test-chaos`) together, as Docker Desktop on Windows sometimes cannot, setting `PRISMRAG_TEST_MODULES` (for example to `4`) limits how many projects run at a time, in every tier. The pipeline sets it to `4`: its runner could not start every test host at once. On that runner a test host sometimes never completes its connection back to the test platform's controller process, and the platform then aborts the controller (exit code 134), usually before any test has run and sometimes after. When a whole-solution run fails only that way, the target runs each of those projects again on its own and passes if they pass; a failed test still fails it.

A target the plan lists but that has no script yet is marked `-` in the listing. Run directly, it fails with `The target '<name>' is not implemented yet. It arrives with WP-x.y.` Inside a composite target (`verify`, `ci-pr`, `ci-nightly`) a missing step is skipped and listed at the end, so the composites grow stricter as the plan is executed.

`ci-pr` includes the slow clean npm install. Run it when you want to reproduce the pipeline exactly; `verify` plus the tiers you touched is the usual loop.

## Test tiers and traits

Every test assembly carries the trait `Category=Unit` at assembly level, set from the MSBuild property `DefaultTestCategory`. A class in another tier says so with `[Trait("Category", "<tier>")]`.

| Tier | Trait | Dependencies |
|---|---|---|
| Unit | `Category=Unit` (default) | None: fakes, `FakeTimeProvider` |
| Component | `Category=Component` | In-memory plugins; PostgreSQL in a container |
| Conformance | `Category=Conformance` | The plugin's real dependency in a container, or a scripted fake |
| Integration | `Category=Integration` | Containers: PostgreSQL with pgvector and others |
| End-to-end | `Category=E2E` (smoke subset also `Smoke=true`) | The whole application through `Aspire.Hosting.Testing` |
| Browser | `Category=UI` | End-to-end host and Playwright |
| Security | `Category=Security` | The API host on PostgreSQL |
| Evaluation, Performance, Chaos, Live | `Eval`, `Perf`, `Chaos`, `Live` | Designed (design document 10, section 2) |

A project that holds another tier only (the security suite, for example) must clear `DefaultTestCategory` and set the trait on each class. Otherwise the assembly-level `Unit` trait adds to the class trait instead of being replaced, and its tests run in both tiers. An architecture test fails when a test class names no tier and does not inherit one from its project.

## Running a single test

Tests run on Microsoft.Testing.Platform (`global.json` selects it) with the `xunit.v3.mtp-v2` package. Filters are `--filter-trait`, `--filter-class` and `--filter-method`; the VSTest `--filter` option does not exist here.

```powershell
# One project, through the build script (coverage and TRX included)
./build.ps1 test-unit -Project PrismRag.SharedKernel.Tests

# One test, directly
dotnet test --project tests/PrismRag.SharedKernel.Tests/PrismRag.SharedKernel.Tests.csproj --filter-method "*Name*"

# One class, one tier
dotnet test --project tests/PrismRag.Infrastructure.Tests/PrismRag.Infrastructure.Tests.csproj --filter-class "*WorkspaceFilterTests" --filter-trait "Category=Component"
```

A test project is an executable; `dotnet test` runs it. Exit code 8 means no test matched the filter: the build scripts accept it, because a project may hold no test of the tier being run.

A single web test, from `src/Web/prismrag-web`:

```powershell
npx vitest run src/app/HomePage.test.tsx
```

## Coverage

`test-unit` and the other tier targets write Cobertura reports under `artifacts/test/<tier>`. Then:

```powershell
./build.ps1 coverage
./build.ps1 coverage-gate
```

`coverage` merges them (the same line covered twice counts once) into `artifacts/coverage`, with an HTML report. `coverage-gate` prints one row per assembly and per web workspace and fails on any shortfall, including lines changed since the base commit (`COVERAGE_BASE` when set, otherwise the merge base with `origin/master`). A tier you did not run keeps its old reports, so run every tier before the gate locally. The thresholds are in [Quality gates](quality-gates.md).

## Mutation testing

```powershell
./build.ps1 mutation -Project PrismRag.SharedKernel
```

Stryker.NET changes the code in small ways and checks that a test notices. A test run that takes a minute longer than it did without the mutant is stopped and counts as a kill, so look at the number of timeouts beside the score: many of them mean slow tests, not good ones. The tests that count are those of the test project beside the source project, and for `PrismRag.AI` also `PrismRag.Plugins.Nodes.Tests`. A project fails below 70 % of mutants killed; reports go to `artifacts/mutation/<project>`. Without `-Project` it runs every core project that has a test project.

A large project takes many hours. `-Part 2-of-4` tests the second of four parts and judges nothing; once every part has run, `./build.ps1 mutation -Project <project> -Check` adds the reports up and applies the gate. The gate leaves out the mutants that only change the argument of `ConfigureAwait`, which change nothing in a host without a synchronisation context, so its score is higher than the one in Stryker's report. A score is refused when more than a quarter of those mutants count as caught: the tests then failed for a reason of their own, which the logs under `logs/test-servers` of the report show.

The pipeline tests every mutant once a week, in parts (`mutation.yml`; run it by hand for a release candidate), and keeps the reports. Each night it tests only what changed since that run's commit, with `-Changed` and `COVERAGE_BASE` set to the commit, and the gate takes the result of every other mutant from the weekly reports, which it finds under `artifacts/mutation-baseline`. To do the same here, put a weekly run's `mutation-baseline` artifact there, then:

```powershell
$env:COVERAGE_BASE = '<the weekly run''s commit>'
./build.ps1 mutation -Project PrismRag.Channels -Changed
```

A project in which nothing changed since that commit is not run again: its weekly result stands.

 It is part of `ci-nightly`, not `ci-pr`.

## Things that are easy to get wrong

- **`npm` from PowerShell on Windows.** A PowerShell script that passes arguments to npm as an array must call `npm.cmd`, not `npm`: `npm` resolves to `npm.ps1`, which re-reads the calling line and breaks. The build scripts' `Invoke-Tool` resolves every command to its executable for this reason.
- **A bare `--` in PowerShell.** It is PowerShell's own end-of-parameters token and never reaches npm; quote it (`'--'`), as `web-test` does, or the arguments after it go to npm instead of the tool.
- **TypeScript is 6.0.3, not 7.** The TypeScript 7 package has no JavaScript compiler API, which `typescript-eslint` and `openapi-typescript` need. ESLint is 10.15.0. Two peer ranges are overridden in the root `package.json` (`eslint-plugin-jsx-a11y` for ESLint, `openapi-typescript` for TypeScript); when upgrading either, re-run the seeded-violation and type-generation checks recorded for WP-0.1 in `implementation/STATUS.md`.
- **A clean npm install is slow.** `restore` and `ci-pr` run `npm ci`. For local iteration on a publish, `-p:WebClientSkipInstall=true` skips the install, and `-p:BuildWebClient=false` skips the web client altogether.
- **CI runs on Linux.** What passes on Windows can fail there:
  - paths are case-sensitive;
  - files whose names start with a dot are hidden from PowerShell's item cmdlets (`Get-ChildItem`), so read them through .NET (`[System.IO.File]::ReadAllText`);
  - the AOT-compatible projects (`PrismRag.SharedKernel`, `PrismRag.Abstractions`, `PrismRag.Client`) must not have a `packages.lock.json`: their implicit trimming-analyzer package takes its version from the SDK on the machine.
- **Analyzers in `All` mode, warnings as errors.** A suppression goes in `.editorconfig` with a one-line reason, never in a `#pragma` without one ([Quality gates](quality-gates.md)).
- **Stale coverage.** Old reports at any depth under a tier's folder are removed before a full run of that tier, but not before a run of one project.

## After pushing

Every push to `master` runs `ci-pr` on a Linux runner (`.github/workflows/ci.yml`), in Release configuration. Check it with the GitHub CLI:

```powershell
gh run list --workflow ci.yml --limit 1
gh run view <id> --log-failed
```

## Related

- [Quality gates](quality-gates.md) · [Repository layout](repository-layout.md) · [Specifications and work packages](specifications-and-work-packages.md)
- [Run it locally](../getting-started/run-locally.md)
- [`build.ps1`](../../build.ps1) · [`build/targets`](../../build/targets) · [`tests/build`](../../tests/build) · [CI workflow](../../../.github/workflows/ci.yml)
- [Solution structure and bootstrap, sections 1, 6 and 8](../../../implementation/00-solution-structure-and-bootstrap.md); design document 10, [sections 2 and 10](../../../design/10-test-strategy-and-quality-gates.md)
