# Phase 9 — Release

**Goal.** Version 1.0: every release criterion of [section 11 of the requirements](../product/requirements/system-requirements.md) is checked by a script or by a signed record, on the reference deployment and on every supported platform, and the packages, the images and their evidence are produced by the pipeline.

**Milestone.** M9 — Version 1.0.

**Effort.** 8.5 engineer-weeks in 7 work packages.

**Entry criteria.** Phases 0 to 8 are complete, except work package 7.5. Prism Gateway, Prism-RAG and Prism AI Workflow have released the versions that the prerequisites `GW-1.0`, `RAG-1.0`, `PW-1.29`, `PW-PG` and `PW-ERASE` name, and `Directory.Packages.props` pins them from the public feed and no longer from the local one. *Revised 2026-12-30:* `RAG-1.0` now names Prism-RAG's first release, which will be the context layer: Prism-RAG's change into it was decided before any release, and no Prism-RAG 1.0 is released as the platform it was first built as. On this date none of the three components is released, and each is pinned at 1.0.0 from the local feed ([STATUS](STATUS.md), section 2).

**Exit criteria.**

1. `./build.ps1 release-check` passes on a release candidate built by the pipeline from a tag.
2. Every Must requirement has a row in the [traceability matrix](11-traceability-matrix.md) with a work package that is done and a proving test, gate or review that passed on the candidate.
3. No test is skipped for a missing prerequisite.
4. The performance budgets hold on the reference deployment, with the report attached to the release.
5. The security review has no open finding of high or critical severity.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 9.1 | Performance on the reference deployment | L | 4.13, 3.2 |
| 9.2 | The conformance and platform matrix | M | 6.9, 3.5, 4.12 |
| 9.3 | Upgrade, rolling upgrade and restore | M | 4.13 |
| 9.4 | The security review and its tests | L | 3.5, 6.9, 2.6 |
| 9.5 | Parity with Prism-RAG | M | 0.8, all extractions |
| 9.6 | Release engineering | M | 0.2 |
| 9.7 | The release check | S | all |

---

### WP-9.1 — Performance on the reference deployment

**Requirements:** NFR-PERF-1, NFR-PERF-2, NFR-PERF-3, NFR-PERF-4, NFR-SCL-3; design 13 §9 · **Depends on:** WP-4.13, WP-3.2 · **Size:** L

**Code** — `tests/Prism.Agents.Benchmarks`, `build/reference-deployment/`

| Item | Responsibility |
|---|---|
| The reference deployment | The deployment of design 11 §14 as code: two instances of a host with the Prism AI Workflow host, one PostgreSQL of the stated size, the scripted model served with a fixed latency, so that the runtime's own time is what is measured |
| `StepOverheadBenchmark` | The time the runtime adds to one step beyond the model and the tools, in process with in-memory stores (NFR-PERF-1) |
| `ReferenceDeploymentStepBenchmark` | The same on the reference deployment, with the store time and round trips of WP-3.2 (NFR-PERF-4) |
| `StreamingLatencyBenchmark` | The first delta's delay on both hosts (NFR-PERF-2) |
| The load profile | Sustained runs at the concurrency of NFR-PERF-3 for an hour, with a share that wait for approval, and two tenants of unequal load for NFR-SCL-3 |
| The report | Budgets, results, the environment and the commit, as a file attached to the release. A result outside its budget fails `bench` |

**Tests** — `tests/Prism.Agents.Benchmarks`

| Test class | Tier | Cases |
|---|---|---|
| `StepOverheadBenchmark`, `ReferenceDeploymentStepBenchmark`, `StreamingLatencyBenchmark` | Perf | each against its budget, at the percentiles the requirement names |
| `ConcurrentRunsTests` | Perf | the load profile: every run completes, no error beyond the allowed rate, memory and connections return to baseline (adds to WP-1.8) |
| `TenantFairnessLoadTests` | Perf | the fairness profile on the reference deployment (adds to WP-3.4) |

**Coverage:** n/a · **Verify:** `bench`

**Done when:** exit criterion 4 holds; the weekly pipeline runs the benchmarks and compares with the previous report, so that a regression is seen before a release.

*Revised 2026-12-24 (WP-9.1; STATUS.md, section 4):* `tests/Prism.Agents.Benchmarks` is a console program: its budget run judges NFR-PERF-1 (the runtime's `prism.agents.step.overhead`) and NFR-PERF-2 at their percentiles and writes the report, `--compare` checks a report against the previous one, and `StepOverheadBenchmark` and `StreamingLatencyBenchmark` are BenchmarkDotNet classes, run in process. `ReferenceDeploymentStepBenchmark` and `TenantFairnessLoadTests` are in `tests/Prism.Agents.IntegrationTests`; `ConcurrentRunsTests` and `TwoInstanceThroughputTests` (NFR-SCL-1) in `tests/Prism.Agents.DurabilityTests`. Until the reference deployment exists, the results are local and recorded in `records/wp-9.1-local-performance.md`.

---

### WP-9.2 — The conformance and platform matrix

**Requirements:** EXT-7, MDL-10, NFR-PRT-1, PLT-5; design 13 §6 · **Depends on:** WP-6.9, WP-3.5, WP-4.12 · **Size:** M

**Code** — the pipeline, `src/Prism.Agents.Conformance`

| Item | Responsibility |
|---|---|
| The suite matrix | Every suite on every implementation that ships: `TCK-STORE` in memory and on PostgreSQL 15 to 18; `TCK-RUNHOST` on both hosts; `TCK-TENANCY` on `prism_agents` and `prism_workflow`; `TCK-TOOL` on host functions, MCP and built-in tools; `TCK-GUARD`; `TCK-SANDBOX` on each provider and runtime; `TCK-EXECUTOR` |
| Model conformance | Prism Gateway's `TCK-MODEL-CHAT` (design 14: `TCK-MODEL`) for Anthropic, OpenAI and Ollama, run by the release pipeline against the gateway version that is pinned, with the gateway's recorded results accepted as evidence where a live run is not possible (MDL-2, MDL-10). Then one live run of the quick start on each provider |
| The platform matrix | Unit, component and conformance tiers on Windows, Linux x64, Linux arm64 and macOS; the sandbox suites where `SandboxPlatformDescriptor` says a level is supported (NFR-PRT-1) |
| The version matrix | The lowest supported and the newest Agent Framework version, with `probe` (PLT-5). .NET is not a dimension: every package targets the suite's .NET version, which `BuildSmokeTests` checks (NFR-MNT-3). *Revised 2026-12-23: the .NET SDK dimension removed, the owner's decision* |
| The conformance package as a product | The package can be referenced by a third party's adapter tests: its README, a sample for each suite, and `ConformanceKitSelfTests` green |

**Tests** — the pipeline

| Test class | Tier | Cases |
|---|---|---|
| Every `TCK-*` suite | Conformance | each cell of the suite matrix |
| `ConformanceKitSelfTests` | Conformance | each suite catches its broken implementations (adds to WP-1.3 and WP-6.9) |
| `SandboxPlatformDescriptorTests` | Unit | the descriptor matches what the matrix found (adds to WP-6.2) |
| `FrameworkProbeTests` | Unit | at each framework version of the matrix |

**Coverage:** n/a · **Verify:** `test-conformance -Integration`, the nightly and weekly pipelines

**Done when:** the matrix is green on a release candidate, and its result table is generated into the documentation.

*Revised 2026-12-24 (WP-9.2; STATUS.md, section 4):* the result table is `products/Prism-Agents/docs/conformance/matrix.md`, one row per cell with its pipeline job and its last result and date, written from the runs until the pipeline's results can generate it; `SandboxPlatformMatrixTests` reads its sandbox cells against the descriptor. The Linux sandbox cells (default runtime, gVisor, Podman) are the job `sandbox-runtimes`; the Windows and macOS engines are `sandbox-desktop`, on self-hosted runners behind the variable `PRISM_AGENTS_DESKTOP_RUNNERS`; Kata needs a runner with KVM and is not in the pipeline; `TCK-MODEL` stays in Prism Gateway's pipeline.

---

### WP-9.3 — Upgrade, rolling upgrade and restore

**Requirements:** STO-7, STA-5, NFR-REL-4; design 11 §12, §13 · **Depends on:** WP-4.13 · **Size:** M

**Code** — `tests/Prism.Agents.DurabilityTests`, `docs/operations`

| Item | Responsibility |
|---|---|
| The upgrade harness | Starts the previous released build of a host and the candidate against one database, and moves traffic between them. Before the first release, "previous" is a frozen build from the end of phase 8 with a deliberately older cursor and schema format |
| Expand and contract | The rule for migrations that a rolling upgrade needs: a release only adds; removal comes one release later. A migration check in the pipeline fails a script that drops or renames what the previous release reads |
| Restore | A backup taken during load, restored into a new database; runs in flight at the time of the backup resume or end cleanly; the audit chain verifies up to the backup point; `prism_agents` and `prism_workflow` are consistent with each other |
| The procedures | Upgrade, rollback, and restore, written as steps that the tests follow |

**Tests** — `tests/Prism.Agents.DurabilityTests`

| Test class | Tier | Cases |
|---|---|---|
| `RollingUpgradeTests` | Durability | runs started on the old build finish on the new · runs started on the new build are not picked up wrongly by the old · a cursor of the old format is upgraded · the old build refuses a format it does not know, cleanly · no request fails during the switch |
| `FormatVersionTests` | Unit | the committed samples of every released format are still read (adds to WP-4.2) |
| `RestoreTests` | Durability | a restored database starts · runs in flight resume or end with a clear reason · no step is repeated with a side effect · the audit chain verifies · the two schemas agree |
| `MigrationTests` | Integration | the expand-and-contract check rejects a destructive script (adds to WP-3.1) |

**Coverage:** n/a · **Verify:** `test-durability`, `test-integration`

**Done when:** an operator can upgrade a running deployment instance by instance, and can restore from a backup, by following the written procedure.

*Revised 2026-12-24 (WP-9.3; STATUS.md, section 4):* before the first release the old build of `RollingUpgradeTests` is this build composed as the previous release (one agent version, cursors written in format 0); the procedures are `products/Prism-Agents/docs/operations/upgrade.md` (with rollback) and `backup-and-restore.md`; `RestoreTests` uses `pg_dump` and `pg_restore` in the PostgreSQL container; `MigrationTests` upgrades a database from every earlier level and checks on the schema that each script only adds.

---

### WP-9.4 — The security review and its tests

**Requirements:** SEC-4, SEC-9, NFR-SEC-1, NFR-SEC-5; design 13 §8 · **Depends on:** WP-3.5, WP-6.9, WP-2.6 · **Size:** L

**Code** — `tests/Prism.Agents.SecurityTests`, `SECURITY.md`, `docs/security`

| Item | Responsibility |
|---|---|
| The threat model review | Each threat of design 09 §12 is walked against the built system: its control, the test that proves the control, and the residual risk. Signed by a reviewer who did not build the control |
| The full security tier | Everything tagged Security, on the release candidate: isolation, escape, injection fixtures, secrets, transport, tampering, deletion |
| The fail-closed inventory | Every check in the runtime (authoriser, guardrails, hooks, policy, quota, outbound guard, redactor, audit where required, sandbox policy) listed with its two tests: it throws, it times out |
| The secret sweep | `SecretCaptureTests` over a run that exercises every component, on every sink including cassettes, exports and crash dumps of the test host |
| An external test | A penetration test of the server package, the executor service and the sandbox by people outside the team, with findings tracked to closure |
| The security policy | How to report a vulnerability, the supported versions, the response times (NFR-SEC-5) |

**Tests** — `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `FailClosedTests` | Security | the inventory is a committed table: every row has both tests, and a check with no row fails the build |
| `SecretCaptureTests` | Security | the full sweep (adds to WP-2.7 and WP-3.7) |
| `TransportSecurityTests` | Security | every outbound and inbound connection of the reference deployment: TLS version, certificate validation, no plaintext fallback (adds to WP-2.6) |
| `PromptInjectionFixtureTests` | Security | the whole fixture set on every channel: tool results, MCP descriptions, context providers, retrieved passages, sandbox output, remote agent cards |
| `TCK-TENANCY`, `SandboxEscapeTests`, `AuditTamperTests`, `DeletionCompletenessTests` | Security | on the release candidate |

**Coverage:** n/a · **Verify:** `test-security`

**Done when:** exit criterion 5 holds; the review record and the external test's report are stored with the release; the security policy is published.

*Revised 2026-12-24 (WP-9.4; STATUS.md, section 4):* the security tests are in the projects whose rigs they need, with the trait `Security`, which `build.ps1 test-security` reads; there is no `tests/Prism.Agents.SecurityTests`. The fail-closed inventory is `products/Prism-Agents/docs/security/fail-closed-inventory.md`, read by `FailClosedInventoryTests`; a cell may say `n/a:` with its reason. The policy is `products/Prism-Agents/SECURITY.md`; the review record is `records/wp-9.4-security-review.md`.

---

### WP-9.5 — Parity with Prism-RAG

**Requirements:** PLT-12, PLT-13; design 01 §11 · **Depends on:** WP-0.8, all extractions · **Size:** M

**Code** — `tests/Prism.Agents.IntegrationTests`, `implementation/extraction-record.md`

| Item | Responsibility |
|---|---|
| `ExtractionParityTests` | For each extracted part, the kit it passed in Prism-RAG, run on the shipped Prism-Agents code: the tool kit, the sandbox kit and its escape set, the outbound guard's tests, the audit chain's tests. The model kit is run by Prism Gateway on its own extraction, and its result is linked here |
| The extraction record, final | For each part: what moved, what was rewritten and why, and the behaviours that differ on purpose with the requirement or the decision that asked for the difference |
| The adoption trial | A branch of Prism-RAG in which its agent runtime is replaced by Prism-Agents and Prism Gateway: Prism-RAG's own test suites are run on it (PLT-13). The trial is evidence, not a merge: adopting it is Prism-RAG's decision. *Revised 2026-12-30:* the trial cannot be made as described. Prism-RAG's agent runtime was removed in its change into the context layer, decided before any release, and not replaced by Prism-Agents; its model access did move to Prism Gateway. What becomes of PLT-13 is open question 7 of the requirements |
| The gap list | What Prism-RAG's runtime does that Prism-Agents does not, each with a disposition: delivered, deliberately left out, or proposed |
| The re-check at `RAG-1.0` | *Revised 2026-12-23 (STATUS.md, section 4):* WP-0.8 ran against Prism-RAG's code at `dfcd05ab` (Prism-RAG last changed at `aa0e3ad7`), not a released 1.0. When Prism-RAG 1.0 is released, each source and test file the extraction record names is compared with the release; a part whose files changed is lifted again and its kit run as it stands at the release; the record gains the release's commit, the files that changed and any changed verdict, and a verdict that becomes "rewrite" re-checks its work package's size ([extraction record](extraction-record.md), section 9). *Revised 2026-12-30:* Prism-RAG 1.0 is not released as the platform the parts were lifted from, so there is no release to compare with. The comparison is closed against the code kept under the tag `prism-rag-platform-fixed-point`, whose `src` and `tests` trees are those of `dfcd05ab`: no file the record names differs. What stays open is the contract of the Prism-RAG connection (WP-5.5), which is read again against the description of the context layer ([the parity record](records/wp-9.5-prism-rag-parity.md), section 9) |

**Tests** — `tests/Prism.Agents.IntegrationTests`, the trial branch

| Test class | Tier | Cases |
|---|---|---|
| `ExtractionParityTests` | Integration | each kit, as it stood in Prism-RAG at the commit the record names, on the shipped code (adds to WP-0.8) |
| Prism-RAG's own test suites | External | run on the trial branch; failures are classified in the gap list |

**Coverage:** n/a · **Verify:** `test-integration`; the trial's pipeline

**Done when:** every extracted part passes its original kit; the extraction record is reviewed (PLT-11); the gap list has no item without a disposition; the re-check at `RAG-1.0` is recorded.

*Revised 2026-12-24 (WP-9.5; STATUS.md, section 4):* `ExtractionParityTests` is one `…ExtractionParityTests` class per part in the test project that sees its internal types (`Prism.Agents.Tests/Parity`, `Prism.Agents.PrismRag.Tests`, `Prism.Agents.Mcp.Tests`, `Prism.Agents.Sandbox.Remote.Tests`), with the cases the work packages had already lifted left where they are; the parity record, with the final record's case-by-case table and the gap list, is `records/wp-9.5-prism-rag-parity.md`. The adoption trial is the prerequisite `RAG-TRIAL`.

*Revised 2026-12-30 (STATUS.md, sections 2 and 4):* in "Done when", "the re-check at `RAG-1.0` is recorded" reads: the comparison with the code under the tag `prism-rag-platform-fixed-point` is recorded, which it is, and the contract of the Prism-RAG connection has been read again against the description of the context layer, which it has not.

---

### WP-9.6 — Release engineering

**Requirements:** NFR-SEC-3, NFR-LIC-1, NFR-LIC-2, NFR-LIC-3; design 13 §12 · **Depends on:** WP-0.2 · **Size:** M

**Code** — the release pipeline, `build/`

| Item | Responsibility |
|---|---|
| Versioning | Semantic versions from tags. The API baseline is moved from unshipped to shipped by the release, and a breaking change needs a major version. *Revised 2026-12-23 (WP-9.6; STATUS.md, section 4):* the tag is `agents-v<semver>`; `build.ps1 pack -Version` and `release -Version` refuse a version that is not semantic or not above the previous release tag, a public member that the previous release shipped and that is gone without a new major version (a minor one below 1.0), and a stable version with entries left in `PublicAPI.Unshipped.txt`. The move is `build.ps1 api-ship`, run and committed on the release commit before the tag, since the pipeline does not commit |
| Packing | Every packable project, with symbols, Source Link, a README, the licence expression `Apache-2.0`, deterministic and reproducible from the tag. *Revised 2026-12-23 (WP-9.6):* the README is generated from the project's description and `build/release/package-readme.md`, so a project needs no README of its own. NuGet stamps each entry with the time of the pack, so `Set-ZipTimestamp` stamps every entry with the commit's time after the pack; a release packs twice, in two artifacts folders, and fails unless the two are byte-identical. `pack-local` packs into `build/local-feed` for the suite's other components |
| Signing | Packages and images are signed. The pipeline verifies the signatures before publishing. *Revised 2026-12-23 (the owner's decision; STATUS.md, section 4):* signing is deferred. The release job has a marked placeholder step; `build.ps1 signatures` reports the unsigned packages, and with `-RequireSignatures`, as the publish job runs it, refuses them, so nothing unsigned can be published |
| The bill of materials | One for each package and each image, in a standard format, published with the release. *Revised 2026-12-23 (WP-9.6):* CycloneDX 1.7 JSON by the tool pinned in `.config/dotnet-tools.json` (CycloneDX 6.3.2, as Prism Gateway), made from a throw-away consumer that references that package alone, so that it lists what installing the package brings. The images do not exist yet: theirs arrive with WP-6.6 and WP-6.7 |
| The vulnerability scan | Packages, their transitive graph, and both images. A high or critical finding blocks the release unless an exception with an expiry is recorded. *Revised 2026-12-23 (WP-9.6):* the exceptions are `build/release/vulnerability-exceptions.json` (package, advisory, reason, approver, expiry); `vulnerability` scans the solution and `package-check` the graph of the packages' consumers. The images' scan arrives with them |
| Licences | The allow-list gate on the final graph, and `THIRD-PARTY-NOTICES.txt` regenerated and included in each package and image. *Revised 2026-12-23 (WP-9.6):* the final graph is that of the throw-away consumers, with no test-only exception; each package carries the solution's notices, written with LF, and `package-check` fails when a package's copy is not the current file or the file misses a package of the graph |
| Provenance | An attestation of how each artefact was built. The release notes are generated from the work packages and the deviations of `STATUS.md`. *Revised 2026-12-23 (WP-9.6):* `actions/attest-build-provenance` signs one in the release job; `build.ps1 release` writes the same facts, unsigned, as an in-toto statement, `build/release/provenance.intoto.json`. `release-notes` lists the work packages by status and the deviations since the previous release tag |
| Publishing | Packages to the public feed and images to the registry, from the pipeline only, after `release-check`. *Revised 2026-12-23 (WP-9.6):* the publish job runs after the release job, in the environment `prism-agents-release` whose approval is the owner's, and only when the repository variable `PRISM_AGENTS_PUBLISH` is `true` |

**Tests** — the release pipeline

| Check | Tier | Cases |
|---|---|---|
| Gate: signatures, the bill of materials and the vulnerability scan | Release | an unsigned package is refused · a package with a known vulnerable dependency is refused · every artefact has its bill of materials |
| Gate: the licence expression of every package; the licence allow-list; the generated third-party notices | Release | every package declares `Apache-2.0` · no dependency outside the allow-list · the notices are current |
| `PackageContentTests` | Release | each package contains its assembly, documentation file, README and notices, and nothing else · two builds of the tag are byte-identical |

*Revised 2026-12-23 (WP-9.6; STATUS.md, section 4):* the gates are scripts of `build.ps1` (`package-check`, `signatures`, `vulnerability`, `licences`) over `build/scripts/Release.psm1`, whose cases are Pester tests in `build/tests`: `PackageContent.Tests.ps1` (the cases of `PackageContentTests`, the signature gate and the bill of materials) and `Release.Tests.ps1` (versions, the API baseline, vulnerability exceptions, the notes and the provenance record). The byte-identity of two builds is checked by `build.ps1 release` on the real packages.

*Revised 2026-12-24 (WP-9.6; STATUS.md, section 4):* the images. Both are built by `build/scripts/Images.psm1`: `sandbox-image` and `executor-image` (bases pinned by digest, reproducible, `-Verify` builds again without the cache; the executor is started hardened until its liveness probe answers), `sandbox-image-scan` and `executor-image-scan` (Trivy pinned by digest, exceptions with an expiry), and `release-images`, which builds each image for linux/amd64 and linux/arm64, exports one multi-platform OCI archive whose platforms must be the digests just built, scans it and writes its CycloneDX bill of materials (Trivy's), into `build/release/images` with `images.json`. The released sandbox image is named in the provider's defaults on the release commit, before the tag, by `sandbox-image-defaults` (the index is reproducible, so the tag builds the same one); `publish-images`, in the publish job, pushes each archive with its digests kept and fails, before any package is pushed, when the registry received another index or the defaults do not name the sandbox image. `release -Images` runs the images with the packages. The command-line tool is a .NET tool package: its content is its program and what it runs with under `tools/`, its consumer references what its `deps.json` names, and it is installed from the folder and run. Every package is packed with `EnablePackageValidation`, the previous release as the baseline of each package it shipped. The release notes are `build/release/release-notes-template.md` filled, with the release's own words from `build/release/notes/<version>.md`. The procedure is `products/Prism-Agents/docs/operations/release.md`; the images' cases are Pester tests in `build/tests/Images.Tests.ps1`.

**Coverage:** n/a · **Verify:** the release pipeline on a release candidate tag

**Done when:** a tag produces signed, reproducible packages and images with their evidence, with no manual step but the approval to publish.

---

### WP-9.7 — The release check

**Requirements:** section 11 of the requirements; design 13 §13 · **Depends on:** all · **Size:** S

**Code** — `build.ps1 release-check`, `build/release/`

| Item | Responsibility |
|---|---|
| `release-check` | Reads the [traceability matrix](11-traceability-matrix.md) and the test results of the candidate. For every requirement: a Must has a work package that `STATUS.md` marks done, and each named test class exists in the compiled test assemblies and passed; a gate or a pipeline item has its recorded result; a review or an external item has a signed record in `build/release/records/` |
| The criteria of section 11 | One scripted check for each release criterion of the requirements, among them: every Must is met · the suites pass on every shipped implementation · the durability and security tiers are green · the budgets hold · no test is skipped for a missing prerequisite · the documentation build passes · the prerequisites are released versions |
| The prerequisites check | The pinned versions of Prism Gateway, Prism-RAG's client and Prism AI Workflow are released versions from the public feed, and each `GWY-n` and `FLW-n` condition is marked as met with the release that met it |
| The report | A release report: each criterion, its evidence and its result, generated and attached to the release |

**Tests** — `build/tests` (Pester)

| Test class | Tier | Cases |
|---|---|---|
| `ReleaseCheck.Tests.ps1` | Unit | a Must with no passing test fails · a named test class that does not exist fails · a missing review record fails · a skipped test fails · a prerequisite pinned from the local feed fails · a complete candidate passes |

**Coverage:** n/a · **Verify:** `release-check`

**Done when:** exit criteria 1 to 3 hold; the release report of the candidate is complete and signed off by the owner.

*Revised 2026-12-24 (WP-9.7; STATUS.md, section 4):* the candidate's test results are the TRX files that every test target of `build.ps1` writes to `TestResults/candidate` (`release-check -Results` names another folder); a suite counts by the results of the classes that derive from its base classes; a case that a conformance suite skips for a capability its implementation does not declare is the suite's contract (design 13 §6) and is counted, not failed, while every other skip fails; a record in `build/release/records` names the requirement and carries `Result: passed` (a gate or a pipeline item) or `Signed: <who>, <date>` (a review or an external item); the prerequisites check reads the pins of `Directory.Build.props` and `Directory.Packages.props` and the source mapping of `nuget.config`. The release check of 1.0.0-rc.1 is [records/wp-9.7-release-check.md](records/wp-9.7-release-check.md).
