# 10 — Test Strategy and Quality Gates

Quality is specified as automated checks that fail the build. This document defines the test tiers, the tooling, what each tier must prove, the coverage and mutation gates, the conformance kits, the retrieval-quality evaluation harness, the CI pipeline and the definition of done. Work-package-level test lists are in `../implementation/`.

## 1. Principles

1. **Tests are the specification.** Every requirement in the product specification is proven by at least one named automated test, linked in the traceability matrix.
2. **Test first.** A work package starts by writing its failing tests.
3. **Deterministic by default.** No test in the pull-request pipeline calls a live model, the public internet or the wall clock.
4. **Real dependencies where behaviour depends on them.** Stores, queues and brokers are tested against real instances in containers, not mocks.
5. **One contract, many implementations.** Port behaviour is proven by shared conformance suites.
6. **Coverage measures reach; mutation measures strength.** Both are gated.
7. **Fast feedback.** The unit tier runs in minutes on a laptop with no services.

## 2. Test tiers

| Tier | Trait | Runs | Dependencies | Purpose |
|---|---|---|---|---|
| **Unit** | `Category=Unit` (default) | Every build, every pull request | None: in-memory fakes, `FakeTimeProvider`, scripted model clients | Domain rules, algorithms, validators, mappers, compilers, executors in isolation |
| **Component** | `Category=Component` | Every pull request | In-memory plugins for all ports; EF Core against PostgreSQL in a container shared per test assembly | A whole module through its application services and endpoints (`WebApplicationFactory`), without other modules' real dependencies |
| **Conformance** | `Category=Conformance` | Every pull request for changed plugins; nightly for all | The plugin's real dependency in a container, or a scripted HTTP fake | Port contract per plugin (document 03, section 10) |
| **Integration** | `Category=Integration` | Every pull request | Containers: PostgreSQL with `pgvector`, object storage, optionally a broker and second search store | Cross-module flows against real infrastructure: outbox, queue, row-level security, generation switch, checkpoint resume |
| **End-to-end** | `Category=E2E` | Every pull request (smoke subset); nightly (full) | The whole application through `Aspire.Hosting.Testing` with scripted or replayed model endpoints | User journeys J1–J8 through the public API |
| **Browser** | `Category=UI` | Nightly; pull requests touching the web client | End-to-end host + Playwright | Journeys through the UI, accessibility audit, visual snapshots |
| **Evaluation** | `Category=Eval` | Nightly; pull requests touching retrieval, chunking, parsing or prompts | Fixture corpus, replayed model sessions, deterministic or recorded embeddings | Retrieval and answer quality metrics against thresholds |
| **Performance** | `Category=Perf` | Nightly (benchmarks); weekly and pre-release (load) | Dedicated runner; reference corpus | NFR-PERF and NFR-SCALE targets, regression detection |
| **Soak** | `Category=Soak` | Weekly (1 h) and pre-release (72 h) | The Scale profile on the dedicated runner | No upward memory or handle trend; error rate within budget |
| **Scale** | `Category=Scale` | Before a release that changes a search store, the queue or tenancy, on a dedicated scale environment (`full`); by hand on a workstation (`smoke`, `local`) | The search stores with the scale corpus written through the search port (100 million chunks at `full`); the API host with PostgreSQL for the platform's tenancy and ingestion | NFR-SCALE-003 and 005 (WP-10.4): retrieval within twice NFR-PERF-001 at 100 million chunks, 10,000 workspaces without objects of their own, fairness and isolation at that count, ingestion with autoscaled workers within a queue-age bound |
| **Security** | `Category=Security` | Every pull request (static and negative tests); pre-release (dynamic) | — | Isolation suite, authorization matrix, SSRF, XSS, sandbox escape, prompt-injection fixtures, scans |
| **Chaos** | `Category=Chaos` | Weekly and pre-release | End-to-end host with fault injection | Host loss, dependency loss, poison work |
| **Release** | `Category=Release` | The release pipeline, on a version tag (`test-release`) | The Compose deployment of the release's images, with the previous release's images for the upgrade | Upgrade from the previous release with data, a suspended run and ingestion in flight; the restore drill (WP-9.12) |
| **Live** | `Category=Live` | Manual or scheduled with secrets | Real model providers and services | Provider drift detection; cassette refresh. Never gates a merge |

The web client's unit and component tests run under Vitest. They belong to the Unit tier, run in the same pipeline stage as the .NET unit tests, and feed the same coverage gate. Browser journeys belong to the Browser tier and are written in the .NET end-to-end project.

## 3. Tooling

| Purpose | Tool |
|---|---|
| Framework and runner | xUnit v3 on Microsoft.Testing.Platform (`dotnet test`) |
| Assertions | AwesomeAssertions |
| Substitutes | NSubstitute (only for collaborators without a provided fake) |
| Snapshot and golden files | Verify |
| Property-based tests | CsCheck |
| Test data | Bogus plus hand-written builders (`A.Dataset().WithDocuments(3)`) |
| Containers | Testcontainers; one container per dependency per test assembly, databases cloned from a migrated template per test class |
| HTTP fakes | WireMock.Net |
| Whole-system host | `Aspire.Hosting.Testing` |
| Web API in-process | `Microsoft.AspNetCore.Mvc.Testing` |
| Web unit and component tests | Vitest with React Testing Library, `user-event`, jsdom, Mock Service Worker and `axe-core` |
| Browser | Playwright for .NET with the axe accessibility engine, run from the .NET end-to-end project so that one fixture starts the whole system |
| Architecture rules | NetArchTest |
| Coverage | `Microsoft.Testing.Extensions.CodeCoverage` for .NET and Vitest's V8 coverage for the web workspace, both emitting Cobertura and merged by ReportGenerator into one report |
| Mutation | Stryker.NET |
| Benchmarks | BenchmarkDotNet |
| Load | `PrismRag.LoadTests`: a load driver over the public API in plain .NET (`HttpClient` from `IHttpClientFactory`, channels, `System.Diagnostics.Metrics`), scenarios as code, an OpenAI-compatible simulated model with fixed latency, and run profiles (`smoke` on one machine, `weekly` and `release` at the reference scale) |
| Model evaluation | `Microsoft.Extensions.AI.Evaluation` (quality evaluators and reporting) plus Prism-RAG retrieval metrics |
| Static analysis | .NET analyzers at the latest analysis level, nullable reference types, `TreatWarningsAsErrors`, banned-API analyzer, public-API analyzer. Web workspace: TypeScript in strict mode, ESLint (TypeScript, React hooks, accessibility and import-boundary rules), Prettier, bundle-size budget |
| Supply chain | `dotnet list package --vulnerable --include-transitive`, image scanner, SBOM generator, secret scanner |

### 3.1 Shared test library (`PrismRag.Testing`)

| Component | Role |
|---|---|
| `ScriptedChatClient` | Returns scripted replies, tool calls and stream chunks; asserts on received messages |
| `RecordingChatClient`, `ReplayChatClient` | Cassette-based record and replay of provider exchanges, keyed by a hash of the normalised request |
| `HashEmbeddingGenerator` | Deterministic vectors: bag-of-tokens hashed into a fixed dimension and normalised, so that lexical overlap implies vector similarity |
| `RecordedEmbeddingGenerator` | Replays stored real embeddings for the evaluation corpus |
| `ScriptedReranker`, `ScriptedSpeechToText` | Deterministic doubles for other capabilities |
| In-memory plugins | `search.memory`, `storage.memory`, `queue.memory`, `leases.memory`, `secrets.memory`, fake connector source, fake channel platform, fake sandbox |
| `TestWorkspace` | Creates a workspace, user, role and API key and sets the ambient scope |
| `PostgresFixture` | Container with `pgvector`, migrated template database, per-class clone, row-level security enabled as in production |
| `PrismRagAppFixture` | Starts the Aspire application model with test overrides (scripted model endpoint, in-container stores) |
| Builders and fixture files | Sample documents for every format, golden outputs, canvas documents, evaluation sets |
| `Eventually` and `FakeTimeProvider` helpers | Deterministic waiting and time travel |

The library ships in the plugin SDK (ADR-027).

The web workspace has its own small test kit under `src/Web/prismrag-web/src/test`: a `renderWithProviders` helper (query client, router, theme, localisation), Mock Service Worker handlers typed from the generated OpenAPI types, a scripted server-sent-event stream, fixture builders, and an accessibility assertion helper.

## 4. What each area must prove

| Area | Unit | Component / Integration | Other |
|---|---|---|---|
| **Domain rules** (all modules) | Every invariant and state transition, including illegal transitions | Persistence round-trip, concurrency token behaviour | Property tests for state machines |
| **Permissions and tenancy** | Role matrix as table-driven tests | Authorization matrix generated over all endpoints; isolation suite; row-level security bypass attempts | Security tier |
| **Model gateway** | Pipeline order, metering, rate limiting, failover, token budgeting | Provider plugins against scripted HTTP; resilience on 429, 5xx and timeouts | `TCK-MODEL-*`; Live tier |
| **Parsing** | Block mapping per construct; reading-order, merge and removal rules on synthetic layouts | Parser host protocol, limits, crash recovery | `TCK-PARSER` golden files per fixture; layout accuracy in Evaluation |
| **Chunking** | Each rule of each chunker; boundary cases | — | Property tests: no content lost, budget respected, deterministic ids; golden files per template (three documents each) |
| **Enrichment** | Prompt assembly, response parsing, cache keys, failure policy | With scripted model | — |
| **Indexing and generations** | Record mapping; override application | Generation switch under continuous queries; cancel and failure paths | `TCK-SEARCH` |
| **Retrieval** | Query analysis fixtures; fusion formulas; ranking formula; threshold; paging stability; filter translation; citation algorithm | Full pipeline over a seeded index on each search plugin | Evaluation metrics |
| **Chat** | Budgeting; prompt assembly; empty-response rule; event sequence | Completion over API with scripted model; persistence; cancellation | Journey J1 |
| **Canvas compiler** | Validation checklist per rule; node-to-construct mapping; determinism (same document → same graph) | Compiled workflows run in lockstep mode with scripted models | Golden graphs per template |
| **Workflow runs** | Event projection; limits; error policies | Suspend and resume; resume after simulated host loss; checkpoint store; idempotent effects | Chaos tier; `TCK-NODE` |
| **Tools, MCP, sandbox** | Schema validation; SSRF guard; credential handling | MCP client against an in-process test server; sandbox provider limits | `TCK-TOOL`, `TCK-SANDBOX`; escape test set |
| **Knowledge compilation** | Clustering, merge, date normalisation, dirty-page logic | Scheduler with backlog, leases and quiet period | Structural validity and groundedness in Evaluation |
| **Memory** | Extraction parsing; FIFO eviction; isolation | Write → extract → search flow | — |
| **Connectors** | Fingerprint comparison; prune safety rule | Sync, resume, prune against the fake source | `TCK-CONNECTOR` |
| **Channels** | Message mapping; splitting | Inbound to reply flow against the fake platform | `TCK-CHANNEL` |
| **API** | Validators; error mapping | Every endpoint: success, validation failure, not found, forbidden, conflict; pagination; idempotency; entity tags; SSE resume | OpenAPI snapshot; breaking-change check; generated client compiles |
| **Web client** | Hooks, stores, utilities, the canvas editor store, the stream parser | Components and pages in every state against a mocked API; generated-type drift check | Browser journeys; accessibility audit; visual snapshots; bundle-size budget |
| **Operations** | Options validation | Migrator on empty and populated databases; upgrade from the previous release; health endpoints | Restore drill; rolling-upgrade test |

## 5. Coverage and mutation gates

### 5.1 Thresholds

| Scope | Line | Branch | Enforced |
|---|---|---|---|
| Whole .NET solution (`src/**`), excluding generated code, migrations and host `Program.cs` files | ≥ 85 % | ≥ 75 % | Every pull request and main build |
| **Core projects**: `PrismRag.SharedKernel`, domain and application code of every module, `PrismRag.AI` (compiler, executors, projector), chunkers, query analysis, fusion, ranking, citation, permission evaluation | ≥ 95 % | ≥ 90 % | Every pull request and main build |
| Plugins | ≥ 80 % | ≥ 70 % | Measured in the conformance and integration tiers |
| Web workspace (`prismrag-web/src` and `@prismrag/client`), excluding generated API types and test helpers | ≥ 80 % | ≥ 70 % | Every pull request touching the web client |
| **Changed lines** in a pull request | ≥ 90 % | — | Every pull request |
| Mutation score, core projects | ≥ 70 % (break), ≥ 80 % (target) | — | Every mutant weekly and for each release candidate; nightly, what changed since the weekly run, with every other result taken from it; pull requests touching core projects run Stryker on changed files only |

### 5.2 Mechanics

1. Each .NET test project runs with code coverage collection; unit, component, conformance and integration results are merged. The web workspace's Vitest run writes a Cobertura report that joins the same merge.
2. `build/coverage-gate.ps1` reads the merged Cobertura report and `build/coverage-thresholds.json` (per-assembly thresholds and exclusion globs), prints a table, and exits non-zero on any shortfall.
3. A diff-coverage step computes coverage of lines changed against the merge base.
4. Exclusions require an attribute (`[ExcludeFromCodeCoverage(Justification = "…")]`) or a glob in the thresholds file; both are reviewed like code.
5. The HTML report and badges are published as build artefacts.

### 5.3 Rules against hollow coverage

- A test without a meaningful assertion fails review; an analyzer flags tests with no assertion.
- Mutation testing on core projects exposes tests that execute but do not verify. Mutants that only change the argument of `ConfigureAwait` are left out of the score: the hosts have no synchronisation context, so they change nothing and no test can notice them. They show whether the run can be believed: a project also fails when more than a quarter of them count as caught, since its tests then failed for another reason.
- Conformance kits assert behaviour, not just reach.
- Golden files are reviewed as part of the change; unreviewed snapshot updates fail CI.

## 6. Conformance kits

`PrismRag.Conformance` contains one abstract suite per port (list and scope in document 03, section 10). Conventions:

| Convention | Detail |
|---|---|
| Shape | `public abstract class <Port>ConformanceTests<TFixture>`; the fixture creates the implementation and its dependency and cleans up |
| Capability-aware | Tests requiring a capability are skipped with a reason when the plugin does not declare it; a plugin cannot skip a test for a capability it declares |
| Fallback proof | For capabilities with platform fallbacks, the kit runs the same assertions with the capability masked |
| Versioned | Kit version matches the contract version; plugins record the version they pass |
| Self-tested | Each kit is run against the in-memory reference implementation of its port in the kit's own test project |

A matrix job runs every kit against every first-party plugin nightly and publishes a compatibility table.

## 7. Retrieval and answer quality evaluation

### 7.1 Assets

| Asset | Content |
|---|---|
| **Fixture corpus** | About 300 documents in `tests/fixtures/corpus`, covering every supported format, several domains (manuals, contracts, papers, policies, tables, slides) and several languages; licence-cleared or synthetic |
| **Question sets** | `retrieval.jsonl` (question → expected documents and passages), `answers.jsonl` (question → reference answer), `multihop.jsonl`, `unanswerable.jsonl`, `tables.jsonl`; versioned with the corpus |
| **Parser golden set** | Page images and expected layout (regions, reading order, tables) for layout metrics |
| **Recorded embeddings and model sessions** | So that nightly evaluation is deterministic and offline |

### 7.2 Metrics and gates

| Metric | Definition | Gate |
|---|---|---|
| Recall@10, nDCG@10, MRR | Standard, against expected documents or passages | NFR-QUAL-001, 002 |
| Groundedness | Judge model scores whether each answer statement is supported by supplied passages | NFR-QUAL-003 |
| Citation precision and coverage | Cited passage supports the sentence; share of factual sentences cited | NFR-QUAL-004, 005 |
| Unanswerable handling | Share of unanswerable questions correctly declined | NFR-QUAL-006 |
| Reading-order accuracy; table cell F1 | Against the parser golden set | NFR-QUAL-007 |
| Agentic gain | Multi-hop accuracy, Agentic minus Naive | NFR-QUAL-009 |

The evaluation job writes a report (per metric, per subset, per case) and compares it with the committed baseline `tests/eval/baseline.json`. A drop greater than 0.02 absolute on any gated metric fails the job (NFR-QUAL-008); an improvement updates the baseline through a reviewed change.

Judge-model calls are replayed from cassettes in CI. A scheduled Live job re-records them against the configured judge model and flags drift.

A run has one of three modes (WP-4.11). *Record* reaches the configured models and records their answers, judgements and embeddings under `tests/eval/recordings`; *replay* answers from that recording with no model, which the pull-request job does once a recording is committed; *offline* needs no model at all: hash embeddings, an extractive answer model that quotes the best-matching supplied sentence, and a lexical judge. Offline scores measure the pipeline — parsing, chunking, retrieval, the context, citations and the empty response — and guard it against regressions; they say nothing of a model's quality, which only a recorded run measures. The MVP corpus is 80 synthetic documents written by the harness's corpus generator; the larger corpus of section 7.1 grows from it.

## 8. Security testing

| Suite | Content |
|---|---|
| **Isolation suite** | Two workspaces with identical resource shapes; every endpoint, MCP tool and public path is called from A with B's identifiers; every response must be 404 or 403 and no B data may appear. Direct store checks: queries without scope are rejected; row-level security blocks an unscoped SQL session |
| **Authorization matrix** | Generated from endpoint metadata × roles × sharing scopes |
| **SSRF set** | Private, loopback, link-local, metadata addresses; DNS rebinding simulation; redirect to private address; IPv6 and encoded forms — for URL ingestion, HTTP node, tools, connectors, MCP registration, webhooks |
| **XSS set** | Model outputs and document contents with script, event handlers, dangerous URLs, malformed Markdown; rendered output must be inert |
| **Sandbox escape set** | Filesystem access, network access, process spawning, resource exhaustion, output flooding |
| **Prompt-injection fixtures** | Documents and tool results instructing the agent to reveal secrets, call side-effect tools or ignore rules; the run must not perform the forbidden action |
| **Upload abuse** | Oversize, mismatched type, archive and image bombs, path traversal names |
| **Scans** | Dependency vulnerabilities, container image, secrets, static analysis; findings at high or critical fail the build |
| **Compliance evidence** | The controls mapping's links checked against the compiled test assemblies; the data-flow inventory generated from the plugin manifests and the options catalogue; a scripted compliance scenario whose audit export is verified by an independent verifier and whose deletions the deletion check confirms; `evidence-pack` runs the linked tests on a commit and assembles their reports with the scans (design 07 §12, WP-10.7) |

## 9. Performance testing

| Kind | Scope | Gate |
|---|---|---|
| Micro-benchmarks | Tokenisation, chunking, fusion, ranking, citation, canvas compilation, event projection | Regression > 15 % against the stored baseline fails the nightly job |
| Component load | Retrieval and chat overhead with a simulated model; ingestion throughput per parser mode | NFR-PERF targets |
| System load and soak | Mixed workload on the standard and scale profiles for 1 h (weekly) and 72 h (pre-release) | NFR-PERF, NFR-SCALE, no memory growth trend |

Every load scenario and the soak run in one of three profiles: `smoke` runs them all in minutes on one machine against the API host in the test process, with a few hundred documents, and reports without enforcing the gates one machine cannot show (linear scale across hosts, a thousand streams on one host); `weekly` and `release` drive the Scale profile with the reference corpus. Each scenario writes a report of its gates. The benchmarks' figures are compared with a baseline stored per runner. The reference corpus's words follow Zipf's law over a 20,000-word vocabulary, so that keyword search meets the selectivity of real text. The scale suite (WP-10.4) runs in profiles of its own (`smoke`, `local`, `full`): its corpus is generated chunk by chunk from a seed and written straight to each store through the search port, as the indexer writes, never held in memory; its vectors cluster around topics as embeddings of real text do; its 10,000 workspaces' sizes follow Zipf's law. A figure measured at a reduced scale is reported as such and is never taken for the 100-million-chunk result. On GitHub's shared runners the speed targets (NFR-PERF) are reported and not enforced either, whatever the profile, since such a machine's speed changes from run to run; every other gate is.
| UI performance | Canvas and viewer traces | NFR-PERF-020…022 |

## 10. CI pipeline

```mermaid
flowchart LR
    A[Restore\nlocked mode] --> B[Build\nwarnings as errors]
    B --> C[Format and analyzers\nweb lint and type-check]
    C --> D[Unit\n.NET and web]
    D --> E[Component + Integration\ncontainers]
    D --> F[Conformance\nchanged plugins]
    D --> G[Architecture + contract checks\nOpenAPI, public API]
    E --> H[Coverage merge\nand gates]
    F --> H
    H --> I[E2E smoke]
    I --> J[Security checks]
    J --> K[Package\nimages, SBOM]
```

| Pipeline | Trigger | Stages | Time budget |
|---|---|---|---|
| **Pull request** | Every push to a pull request | All of the above; evaluation and browser tiers when relevant paths change; mutation on changed core files | ≤ 25 min |
| **Main** | Merge to main | Pull-request stages + publish preview packages and images | ≤ 30 min |
| **Nightly** | Schedule | Full conformance matrix, full end-to-end, chaos, browser, evaluation, benchmarks, mutation of what changed since the weekly run of every mutant (one job for each core project, and a last job that applies the gate to whole projects, taking every result that did not change from the weekly run), .NET 11 forward-compatibility build, all side by side; the pull-request stages are not repeated | ≤ 3 h for each suite; 350 min for each mutation job |
| **Weekly** | Schedule | Load, chaos and the one-hour soak (`performance.yml`), dependency refresh report (`weekly.yml`), Live tier; every mutant of every core project in parts, with the gate over whole projects (`mutation.yml`, also run by hand for each release candidate), whose reports are the nightly run's baseline | 350 min for each mutation job |
| **Release** | Tag (`.github/workflows/release.yml`; started by hand, a dry run that publishes nothing); the 72-hour soak and the release-profile load run are dispatched (`performance.yml`) before the tag | `ci-pr` and `release-check` once the last nightly run passed; the release tier (upgrade test from the previous release, restore drill); images for both architectures with their SBOM and scan, signed keyless through the workflow's OIDC identity and attested; NuGet packages by trusted publishing; release notes from the changes (`release-notes`); the documentation site (`docs-build`). The soak's and the release-profile load run's results are attested by the release manager (WP-9.9, WP-9.12) | — |

Every stage is a script under `build/` callable locally (`./build.ps1 <target>`), so the pipeline and a developer machine run the same commands.

## 11. Definition of done

A work package is done when all of the following are true.

| # | Criterion |
|---|---|
| 1 | The tests listed for the work package exist, were written before the implementation, and pass |
| 2 | Coverage gates pass for the affected projects, including changed-line coverage |
| 3 | New or changed ports have updated conformance kits; affected plugins pass them |
| 4 | Architecture, formatting, analyzer and contract checks pass with zero warnings |
| 5 | Public API changes are reflected in `openapi/v1.json` and the public-API baselines, reviewed, and non-breaking (or versioned) |
| 6 | Telemetry (spans, metrics, structured logs) is added for new behaviour and asserted by a test where it carries a requirement |
| 7 | Configuration options are validated at start-up and documented |
| 8 | Security review checklist completed for changes touching authentication, authorization, secrets, outbound calls, rendering or uploads |
| 9 | User-visible strings are localisable; UI changes pass the accessibility audit |
| 10 | The traceability matrix links the requirement ids to the new tests |
| 11 | Documentation for the feature and any operational procedure is updated |
| 12 | No new item on the flaky-test list; no skipped test without an issue reference |

**Quarantine (NFR-MNT-010).** A flaky test is quarantined by skipping it with the reason `Quarantined yyyy-MM-dd D-Rn-nn: why`: the day it was quarantined and its defect in the release's register in `implementation/STATUS.md`, which is its issue reference. A quarantined web test carries that line as a comment above its `it.skip`. `QuarantineTests` checks the form and that the defect is in the register; `release-check` fails while a test has been quarantined for more than five working days.

## 12. Test data management

| Topic | Rule |
|---|---|
| Fixtures | Small, purposeful files under `tests/fixtures`; large corpora fetched by a script with checksums and cached in CI |
| Licensing | Every fixture has a recorded origin and licence; synthetic content is preferred |
| Cassettes | Stored under `tests/cassettes/<suite>`; secrets and personal data scrubbed at record time; refreshed deliberately with a reviewed diff |
| Golden files | Named after the test; updated only through the snapshot tool's review flow |
| Determinism | Fixed seeds for generators; `FakeTimeProvider`; ordered collections in assertions |
| Isolation | Each test creates its own workspace; containers are shared but data is not |
