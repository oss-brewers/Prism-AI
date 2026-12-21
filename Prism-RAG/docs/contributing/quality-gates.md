# Quality gates

**Level:** Beginner → Advanced · **Status:** Partly available — analyzers, banned APIs, architecture tests, public-API baselines, the OpenAPI and generated-client checks, coverage and changed-line gates, mutation testing, scans, the pre-release check, the tracker check and the `ci`, `nightly` and `weekly` pipelines run today; the evaluation gate (WP-4.11), benchmarks (WP-9.9), image scanning and SBOMs (WP-4.12, WP-9.7) and the full release pipeline (WP-9.12) are designed

## In short

Quality in Prism-RAG is a set of automated checks that fail the build, not a review checklist. The compiler treats every analyzer warning as an error; architecture tests enforce the module boundaries; the public API of contract projects and the HTTP API are compared with committed baselines; coverage, changed-line coverage and mutation score have thresholds; and every push scans for vulnerable packages, unapproved licences and committed secrets. All of them run in `./build.ps1 verify` or `./build.ps1 ci-pr`, which is exactly what the pipeline runs on every push to `master`.

## The gates

### Compiler and analyzers

Set in `Directory.Build.props` for every project:

| Setting | Value |
|---|---|
| `TreatWarningsAsErrors` | `true` |
| `AnalysisLevel`, `AnalysisMode` | `latest`, `All` |
| `EnforceCodeStyleInBuild` | `true` |
| `Nullable` | `enable` |
| `GenerateDocumentationFile` | `true` for `src` |

`build` passes `-warnaserror` as well. Because every rule is on, some are switched off on purpose. **A suppression goes in `.editorconfig`, with a one-line comment that gives the reason**, for example:

```ini
# Nullable reference types already cover argument null checks.
dotnet_diagnostic.CA1062.severity = none
```

Never suppress with a `#pragma warning disable` that has no reason. Where a local `#pragma` is unavoidable, it carries the reason on the same line, as in the persistence code.

`format` checks C# formatting with `dotnet format` and web formatting with Prettier.

### Banned APIs

The banned-API analyzer reads `build/analyzers/BannedSymbols.txt` (and, outside host projects, `BannedSymbols.Console.txt`). Using a banned member is error RS0030 with the reason:

| Banned | Use instead |
|---|---|
| `DateTime.Now`, `DateTime.UtcNow`, `DateTime.Today`, `DateTimeOffset.Now`, `DateTimeOffset.UtcNow` | `TimeProvider`, or `IClock` in domain code |
| `Guid.NewGuid` | `IdFactory`, which makes time-ordered ids from `TimeProvider` |
| `Task.Wait` (every overload), `Task<T>.Result` | `await` |
| `new HttpClient(…)` | `IHttpClientFactory`, so that resilience, service discovery and the SSRF guard apply |
| `IgnoreQueryFilters` | `AcrossWorkspaces()` inside a system scope; it would drop the workspace filter |
| `System.Console` outside hosts | `ILogger`, or `ITestOutputHelper` in tests |

### Architecture tests

`PrismRag.ArchitectureTests` (run by `arch` and `test-unit`) asserts, among others:

- modules reference one another only through contracts and only along the designed module graph, without cycles;
- domain types do not depend on persistence, the web stack or the Agent Framework;
- contract projects expose no framework type and document every public type;
- a module project makes only its module type public;
- async methods end with `Async` and take a `CancellationToken`;
- handlers return `Result` types; repositories take no workspace-context parameter;
- endpoints and handlers do not open a system scope;
- every test class names its tier or inherits its project's default;
- only the projects in `build/PreviewAdapters.txt` resolve pre-release packages;
- every project under `src` is covered by these tests.

Each rule has a test that proves it finds a seeded violation (in `tests/fixtures/PrismRag.Fixtures.Violations`), so a rule cannot pass by matching nothing. `PrismRag.FrameworkProbe` compiles against every Agent Framework member the design uses, at the pinned version.

Two further rules live in the host and security tests: a route under `/api` that declares no security metadata (`RequirePermission`, `RequireSignedIn` or `AllowAnonymousBecause`) fails, and a workspace-owned entity without an isolation seeder fails.

### Public-API baselines

Projects whose public surface is a contract keep their public members in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, checked by the public-API analyzer: `PrismRag.SharedKernel`, `PrismRag.Abstractions`, `PrismRag.Abstractions.Agents`, `PrismRag.Plugins.Sdk`, `PrismRag.Client` and every `*.Contracts` project. `api-check` makes sure each has both files, that no removal is hidden, and builds them with the analyzer's rules as errors. A new public member goes into `PublicAPI.Unshipped.txt`.

### HTTP API description and generated clients

| Check | Fails when |
|---|---|
| `openapi-check` | The description generated from the API host differs from the committed `openapi/v1.json` in a breaking way: a removed path or operation, a removed response property, a new required request property, a changed type, a narrowed enum. Additive changes are listed and pass |
| `openapi-check` (client) | The .NET client regenerated by Kiota from `openapi/v1.json` differs from the committed `src/Clients/PrismRag.Client/Generated/` |
| `web-client-check` | The TypeScript types regenerated from `openapi/v1.json` differ from `src/Clients/prismrag-client-ts/src/schema.d.ts` |
| The host's own test | The committed description is not the one the host generates |

For an intended API change, `./build.ps1 openapi-check -Update` writes the new description and regenerates both clients; commit all three together.

### Coverage

`coverage-gate` applies [`build/coverage-thresholds.json`](../../build/coverage-thresholds.json) to the merged report. A more specific group overrides a more general one.

| Scope | Line | Branch |
|---|---|---|
| Default (every assembly not in a group) | 85 % | 75 % |
| Core: `PrismRag.SharedKernel`, `PrismRag.AI`, every module (`PrismRag.Identity`, `PrismRag.Platform`, …), `PrismRag.Plugins.Chunking`, `PrismRag.Plugins.Analysis.Standard`, `PrismRag.Plugins.Nodes` — excluding migrations and `*.Endpoints` namespaces | 95 % | 90 % |
| Contracts: `PrismRag.Abstractions`, `PrismRag.Abstractions.Agents` | 95 % | 90 % |
| Plugins: `PrismRag.Plugins.*` | 80 % | 70 % |
| Web: `prismrag-web/src` and `prismrag-client-ts/src`, excluding tests, test helpers, generated types, `main.tsx` and JSON | 80 % | 70 % |
| Lines changed since the base commit | 90 % | — |

Excluded throughout: test assemblies, fixtures, migrations, generated files, `Program.cs` and `AppHost.cs`, the generated .NET client, and code marked `[ExcludeFromCodeCoverage]` or `[GeneratedCode]`. An exclusion is reviewed like code.

### Mutation

`mutation` runs Stryker.NET on each core project that has a test project; a project fails below 70 % of mutants killed (the target is 80 %). Every mutant is tested once a week (`mutation.yml`, and by hand for a release candidate); each night only what changed since that run, with every other result taken from it. `PrismRag.SharedKernel` scored 86.2 % when the gate was introduced. Mutants that only change the argument of `ConfigureAwait` do not count, since they change nothing; a project whose tests "catch" them all the same fails whatever its score is.

### Supply chain

| Target | Checks | Fails on |
|---|---|---|
| `scan` | `dotnet list package --vulnerable --include-transitive` | A high or critical vulnerability in a NuGet package |
| `scan` | `npm audit --omit=dev` | A high or critical vulnerability in a shipped npm package |
| `scan` | Licences of shipped npm packages against `build/permitted-licences.txt` (MIT, MIT-0, Apache-2.0, BSD-2-Clause, BSD-3-Clause, 0BSD, ISC, PostgreSQL, BlueOak-1.0.0, CC0-1.0, Unlicense) | A shipped package with another licence; development-only packages are not checked |
| `scan-history` | Gitleaks over every commit of the history (pinned image, redacted report) | A match that `build/gitleaks-ignore.txt` does not list as a reviewed fixture |
| `scan` | Every tracked file (except lock files, notices and binaries) for things that look like secrets | Any finding |
| `deps-check` | Every `packages.lock.json` | A pre-release package in a project not listed in `build/PreviewAdapters.txt` |
| `restore` | Locked-mode restore | A changed version without an updated lock file (NU1004) |
| `notices -Check` | `THIRD-PARTY-NOTICES.md` | It is out of date with the lock files |

### Tracker

`status -Check` (part of `verify`) fails when `implementation/STATUS.md` is stale against the phase files or breaks a tracking rule, for example a work package marked done while one it depends on is not. See [Specifications and work packages](specifications-and-work-packages.md).

## The pipelines

| Workflow | Trigger | Runs |
|---|---|---|
| [`ci.yml`](../../../.github/workflows/ci.yml) | Every push to `master`, every pull request, manual | `./build.ps1 ci-pr -Configuration Release` on `ubuntu-latest` with .NET SDK 10.0.400 and the Node.js of `.nvmrc`; uploads test results and coverage; on a pull request, comments the coverage table |
| `nightly.yml` | Daily at 02:00 UTC, manual | Each suite of `ci-nightly` in a job of its own (`./build.ps1 ci-nightly -Project <suite>`), `mutation -Changed` in one job for each core project, since the commit of the latest weekly mutation run, then `mutation gate`, which takes the result of every mutant that did not change from that run, whose summary lists every score, and a non-blocking build on the .NET 11 SDK. It does not repeat `ci-pr` |
| `weekly.yml` | Mondays at 04:00 UTC | A report of packages with newer versions; changes nothing |
| `mutation.yml` | Saturdays at 00:00 UTC, manual (for each release candidate) | `mutation` in one job for each part of each core project, then `mutation gate`; keeps the reports as the artifact `mutation-baseline` for the nightly runs |
| `release.yml` | A tag `v*` | `ci-pr`, `pack`, `images`. It stops at `images`, which does not exist yet (WP-4.12), so no release can be cut by accident |

Work goes straight to `master`, so `ci.yml` is the gate after the fact: check it after every push.

**Designed but not yet in the pipeline:** the `pr-web`, `pr-eval` and `pr-mutation` jobs (when their targets exist), the evaluation gate (`test-eval`, WP-4.11), image scanning, signing and SBOMs (WP-4.12, WP-9.7), and the release stages: upgrade test and restore drill (WP-9.12). The benchmarks with their 15 % regression gate (`bench`) run in the nightly pipeline, and the load, chaos and soak suites in `performance.yml`, on its weekly schedule and dispatched before a release (WP-9.9, [Performance, load, soak and chaos](../operate/performance.md)). The time budgets are 25 minutes for a pull request and 3 hours for each suite of the nightly run (design document 10, section 10).

## Definition of done

A work package is done when its own "Done when" list holds and all of these hold (design document 10, section 11):

1. The listed tests exist, were written before the implementation, and pass.
2. Coverage gates pass for the affected projects, including changed-line coverage.
3. New or changed ports have updated conformance kits, and affected plugins pass them.
4. Architecture, formatting, analyzer and contract checks pass with zero warnings.
5. Public API changes are in `openapi/v1.json` and the public-API baselines, reviewed, and non-breaking (or versioned).
6. Telemetry is added for new behaviour, and asserted by a test where it carries a requirement.
7. Configuration options are validated at start-up and documented.
8. The security review checklist is completed for changes touching authentication, authorization, secrets, outbound calls, rendering or uploads.
9. User-visible strings are localisable; UI changes pass the accessibility audit.
10. The traceability matrix links the requirement ids to the new tests.
11. Documentation for the feature and any operational procedure is updated.
12. No new item on the flaky-test list; no skipped test without an issue reference.

## Related

- [Building and testing](building-and-testing.md) · [Coding conventions](coding-conventions.md) · [Specifications and work packages](specifications-and-work-packages.md)
- [Extending: conformance kits](../extending/conformance-kits.md)
- Design document 10, [test strategy and quality gates](../../../design/10-test-strategy-and-quality-gates.md)
- [Solution structure and bootstrap, sections 4, 7 and 8](../../../implementation/00-solution-structure-and-bootstrap.md)
