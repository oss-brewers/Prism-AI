# Quality gates

**Level:** Beginner → Advanced · **Status:** Available now — analyzers, banned APIs, architecture and target rules, public-API baselines, the OpenAPI and generated-client checks, coverage and changed-line gates, mutation testing, scans, the parity suite, the evaluation gate and the monorepo's pipeline; the release pipeline does not run in the monorepo yet, and nothing is released

## In short

Quality in Prism-RAG is a set of automated checks that fail the build, not a review checklist. The compiler treats every analyzer warning as an error; architecture tests enforce the module boundaries; the public API of contract projects and the HTTP API are compared with committed baselines; coverage, changed-line coverage and mutation score have thresholds; and every push scans for vulnerable packages, unapproved licences and committed secrets. All of them run in `./build.ps1 verify` or `./build.ps1 ci-pr`, which is what the pipeline runs.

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

`format` checks C# formatting with `dotnet format`, and the TypeScript client and the other text files with Prettier.

### Banned APIs

The banned-API analyzer reads `build/analyzers/BannedSymbols.txt` (and, outside host projects, `BannedSymbols.Console.txt`). Using a banned member is error RS0030 with the reason:

| Banned | Use instead |
|---|---|
| `DateTime.Now`, `DateTime.UtcNow`, `DateTime.Today`, `DateTimeOffset.Now`, `DateTimeOffset.UtcNow` | `TimeProvider`, or `IClock` in domain code |
| `Guid.NewGuid` | `IdFactory`, which makes time-ordered ids from `TimeProvider` |
| `Task.Wait` (every overload), `Task<T>.Result` | `await` |
| `new HttpClient(…)` | `IHttpClientFactory`, so that resilience, service discovery and the SSRF guard apply |
| `IgnoreQueryFilters` | `AcrossWorkspaces()` inside a system scope; it would drop the tenant filter (the method keeps the platform's name) |
| `System.Console` outside hosts | `ILogger`, or `ITestOutputHelper` in tests |

### Architecture tests

`PrismRag.ArchitectureTests` (run by `arch` and `test-unit`) asserts, among others:

- the nine modules reference one another only through contracts and only along the designed module graph, without cycles: Knowledge on Access and Platform; Templates on Knowledge; Ingestion and Compilation on Knowledge and Templates; Retrieval on Knowledge, Templates and Compilation's navigation contract; Memory on Templates; Connectors on Knowledge and Ingestion;
- no project references Microsoft Agent Framework, Prism-Agents or Prism Workflow, and no project constructs a model provider's client: models come from Prism Gateway;
- domain types do not depend on persistence or the web stack;
- contract projects expose no framework type and document every public type;
- async methods end with `Async` and take a `CancellationToken`;
- handlers return `Result` types; endpoints and handlers do not open a system scope;
- every test class names its tier or inherits its project's default;
- only the projects in `build/PreviewAdapters.txt` resolve pre-release packages;
- every project under `src` is covered by these tests.

Each rule has a test that proves it finds a seeded violation (in `tests/fixtures/PrismRag.Fixtures.Violations`), so a rule cannot pass by matching nothing. The class `TargetRules` holds the rules the plan switched on one by one, each with a committed list of known violations (`TargetRules.Known.json`) that may shorten and never lengthen; a rule whose list is empty is absolute.

Two further rules live in the host and security tests: a route under `/rag/v1` that declares no security metadata (`RequirePermission`, `RequireSignedIn` or `AllowAnonymousBecause`) fails, and a tenant-owned entity without an isolation seeder fails.

### Public-API baselines

Projects whose public surface is a contract keep their public members in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, checked by the public-API analyzer: `PrismRag.SharedKernel`, `PrismRag.Abstractions`, `PrismRag.Plugins.Sdk`, `PrismRag.Server`, `PrismRag.Client` and every `*.Contracts` project. `api-check` makes sure each has both files, that no removal is hidden, and builds them with the analyzer's rules as errors. A new public member goes into `PublicAPI.Unshipped.txt`.

### HTTP API description and generated clients

| Check | Fails when |
|---|---|
| `openapi-check` | The description generated from the API host differs from the committed `openapi/v1.json` in a breaking way: a removed path or operation, a removed response property, a new required request property, a changed type, a narrowed enum. Additive changes are listed and pass |
| `openapi-check` (client) | The .NET client regenerated by Kiota from `openapi/v1.json` differs from the committed `src/Clients/PrismRag.Client/Generated/` |
| `web-client-check` | The TypeScript types regenerated from `openapi/v1.json` differ from `src/Clients/prismrag-client-ts/src/schema.d.ts` |
| The host's own test | The committed description is not the one the host generates |

For an intended API change, `./build.ps1 openapi-check -Update` writes the new description and regenerates both clients; commit all three together, and regenerate [the API reference](../reference/api.md). The description has been guarded since C6.6; `ApiCompatibilityTests` compares it with the last released description once the first release records one under `openapi/released`; nothing is released yet.

### Coverage

`coverage-gate` applies [`build/coverage-thresholds.json`](../../build/coverage-thresholds.json) to the merged report. A more specific group overrides a more general one.

| Scope | Line | Branch |
|---|---|---|
| Default (every assembly not in a group) | 85 % | 75 % |
| Core: the assemblies of the `core` group (the shared kernel, the modules, the built-in chunkers, the standard analyser), excluding migrations and `*.Endpoints` namespaces | 95 % | 90 % |
| Contracts: `PrismRag.Abstractions` | 95 % | 90 % |
| Plugins: `PrismRag.Plugins.*` | 80 % | 70 % |
| TypeScript client: `src/Clients/prismrag-client-ts/src`, excluding tests, generated types and JSON | 80 % | 70 % |
| Lines changed since the base commit | 90 % | — |

Excluded throughout: test assemblies, fixtures, migrations, generated files, `Program.cs`, the generated .NET client, and code marked `[ExcludeFromCodeCoverage]` or `[GeneratedCode]`. An exclusion is reviewed like code.

### Mutation

`mutation` runs Stryker.NET on each core project that has a test project; a project fails below 70 % of mutants killed (the target is 80 %). Every mutant is tested once a week (`mutation.yml`, and by hand for a release candidate); each night only what changed since that run, with every other result taken from it. Mutants that only change the argument of `ConfigureAwait` do not count, since they change nothing; a project whose tests "catch" them all the same fails whatever its score is.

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

`status -Check` (part of `verify`) fails when the summary of [`STATUS.md`](../../../design/implementation/STATUS.md) is stale. The pipeline also runs `tools/prism-rag-plan.py --check` at the root of the monorepo, which checks the plan and its traceability matrix.

### Parity and evaluation

`test-parity` runs `PrismRag.Parity.Tests` against fixtures recorded at the platform's fixed point (C0.3): the built-in ingestion templates give the chunks the platform's pipelines gave, and the other recorded behaviours (metadata extraction, citations, the retrieval tools, rankings) hold. `test-eval` compares each strategy's retrieval and answer measures with `tests/eval/baseline.json`: recall@10 at least 0.85 and nDCG@10 at least 0.70, and no fall of more than 0.02. See [Specifications and work packages](specifications-and-work-packages.md).

## The pipelines

| Workflow | Trigger | Runs |
|---|---|---|
| [`prism-rag.yml`](../../../../../.github/workflows/prism-rag.yml), at the root of the monorepo | Pushes to `master`, `prism-studio/implementation` and `prism-rag/context-layer`; a nightly schedule | The plan check, Prism Gateway's feed, `./build.ps1 ci-pr` and `test-parity` on `ubuntu-latest`; `ci-nightly` on the schedule; uploads the test results |

The workflow files under `products/Prism-RAG/.github/workflows` (`ci.yml`, `nightly.yml`, `weekly.yml`, `mutation.yml`, `performance.yml`, `eval.yml`, `release.yml`) are the platform's, from when it was a repository of its own. GitHub runs only the workflows at the root of the monorepo, so they do not run; a release pipeline for the monorepo is an open item for the owner ([status](../../../design/implementation/STATUS.md), section 6).

## Definition of done

A work package is done when its own "Done when" list holds and all of these hold:

1. The listed tests exist, were written before the implementation, and pass.
2. Coverage gates pass for the affected projects, including changed-line coverage.
3. New or changed ports have updated conformance kits, and affected plugins pass them.
4. Architecture, formatting, analyzer and contract checks pass with zero warnings.
5. Public API changes are in `openapi/v1.json` and the public-API baselines, reviewed, and non-breaking (or versioned).
6. Telemetry is added for new behaviour, and asserted by a test where it carries a requirement.
7. Configuration options are validated at start-up and documented.
8. The security review checklist is completed for changes touching authentication, authorization, secrets, outbound calls, rendering or uploads.
9. Texts a person reads, such as problem titles, are in the resource files of every supported language.
10. The traceability matrix links the requirement identifiers to the new tests.
11. Documentation for the feature and any operational procedure is updated.
12. No new item on the flaky-test list; no skipped test without an issue reference.

## Related

- [Building and testing](building-and-testing.md) · [Coding conventions](coding-conventions.md) · [Specifications and work packages](specifications-and-work-packages.md)
- [Extending: conformance kits](../extending/conformance-kits.md)
- [Design 11 — Traceability, test strategy and plan](../../../design/design/11-traceability-test-strategy-and-plan.md); [implementation plan, document 00](../../../design/implementation/00-baseline-and-bootstrap.md), sections 6 and 7
