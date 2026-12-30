# WP-9.7 — The release check of 1.0.0-rc.1

**Date:** 2026-12-24 · **Candidate:** `1.0.0-rc.1`, built locally from the working tree on top of commit `34508103` (Prism-Agents under
`products/Prism-Agents`), on Windows 11 with Docker 29.5.3 · **Plan:** [phase 9, WP-9.7](../10-phase-9-release.md) ·
**Design:** [13 §13](../../design/13-test-strategy-and-quality-gates.md) · **Status:** for the owner's sign-off (section 6).

*Revised 2026-12-30:* this record is the check of `1.0.0-rc.1` on 2026-12-24 and is left as written. Three things it says have changed since, and none changes the verdict: nothing is released, and 1.0 cannot be released yet.

- **The pins.** Since 2026-12-29 (`79fcbe0b`) the source carries version 1.0.0, and the pins are Prism Gateway `1.0.0`, Prism AI Workflow `1.0.0` and the Prism-RAG client `1.0.0`, still from `build/local-feed`. Where sections 1 and 2 say `1.0.0-alpha.1` and `0.1.0`, read these. No pin is a pre-release any more; every one is still an unreleased package from the local feed.
- **`RAG-1.0`.** Prism-RAG's change into the context layer was decided before any release, so no Prism-RAG 1.0 is released as the platform this check knew. In R7 and in sections 3 and 6, `RAG-1.0` now names Prism-RAG's first release, which will be the context layer. The re-check of the extracted parts (row 9.5 of section 3) is closed against the tag `prism-rag-platform-fixed-point`; the contract of the Prism-RAG connection has to be read again against the context layer's description, which has not been done ([the parity record](wp-9.5-prism-rag-parity.md), section 9).
- **`RAG-TRIAL`.** The adoption trial cannot be made as described: Prism-RAG's agent runtime was removed, not replaced by Prism-Agents (the same section).

## 1. Verdict

**`1.0.0-rc.1` can be tagged as a release candidate for evaluation. Version 1.0 cannot be released.** Of the fourteen criteria below (the
nine of the requirements, section 11, and the five exit criteria of phase 9), three are met, four are met with an exception that needs the
owner's acceptance, and seven are not met. Every criterion not met waits on something Prism-Agents' own code cannot supply: the pipeline
(GitHub Actions is unavailable), released versions of Prism Gateway, Prism AI Workflow and Prism-RAG, fixes in Prism AI Workflow and
Prism-RAG, the reference deployment, a reviewer's signature, an external penetration test, and signing.

The candidate is green where this machine can check it: the build has no warning, every gate passes, every test project passes alone, the
durability and sample tiers pass on PostgreSQL, the coverage and mutation gates hold, and `build.ps1 release -Version 1.0.0-rc.1 -Images`
produces byte-identical packages, both images and their evidence (section 4). `build.ps1 release-check` fails, as it must on this candidate:
its report lists what section 3 explains.

What blocks 1.0, in short:

1. The pipeline has never run: no candidate built from a tag, no Linux, Linux arm64 or macOS cell, no gVisor, Podman or Kata cell, no
   nightly framework matrix (criteria R2, R6, E1).
2. The prerequisites are not released: Prism Gateway 1.0.0-alpha.1, Prism AI Workflow 1.0.0 and the Prism-RAG client 0.1.0 come from the
   local feed (R2, R4, R7, E2).
3. Five fixes belong to Prism AI Workflow (`PW-FL4`, `PW-REQ-REPLAY`, `PW-ELSEWHERE`, `PW-TENANCY`, `PW-WAKE`) and three to Prism-RAG
   (`RAG-META`, `RAG-FORGET`, `RAG-USER`), with `GW-HOSTED` for Prism Gateway; interim measures stand in for them in the code (R3, R4, R7).
4. Thirty-three work packages are in review; 82 of the 171 Musts trace to at least one of them (R1, E2).
5. The reference deployment does not exist, so no performance budget has been judged on it (E4).
6. The security review is unsigned, and the external penetration test has not happened (R8, E5).

## 2. The criteria

Met · Met with exception (the owner must accept the exception) · Not met. "Owner" is who can make a criterion that is not met hold.

| # | Criterion | Result | Evidence | What is missing, and whose it is |
|---|---|---|---|---|
| R1 | Every Must requirement has a passing verification; each Should that slipped is recorded with its reason (requirements §11.1) | Not met | The matrix has a row for every requirement (171 Must, 50 Should, 8 Could; `build.ps1 status`). The matrix names 237 test classes and suites; 232 are found in the sources and the compiled assemblies, and the five that are not are Prism Gateway's three suites (`TCK-MODEL`, `TCK-MODEL-CHAT`, `TCK-GATEWAY-TENANCY`, evidence by record) and the Prism-RAG tests that need a running Prism-RAG (`PrismRagLiveTests`, CTX-12, Must; `PrismRagInProcessTests`, CTX-13, Could), which are not built. 82 Musts trace to a work package that is in review (by work package: section 3). 15 Musts are verified by a gate, the pipeline, a review or an external party, and `build/release/records` holds no record for any of them | Each work package in review closed (section 3 names the owner of each gap); a record per gate and pipeline item from the release run (pipeline); a signed record per review and external item (the owner, reviewers); the matrix has no section for Shoulds that slip: the owner decides which of the Shoulds still in review slip, and the matrix records them |
| R2 | The PostgreSQL implementations pass their conformance suites on .NET 11 on Windows, Linux and macOS; Prism-Agents passes its suites on a released Prism Gateway whose providers pass theirs (§11.2) | Not met | `TCK-STORE`, `TCK-TENANCY` and `TCK-RUNHOST` pass on PostgreSQL 15 to 18 on Windows ([the matrix](../../../../products/Prism-Agents/docs/conformance/matrix.md)); this candidate's run: section 4 | Linux and macOS cells (pipeline, `platform` job); Prism Gateway released (`GW-1.0`, Prism Gateway) and its `TCK-MODEL` run on the release (Prism Gateway's pipeline) |
| R3 | The tenant isolation suite (TEN-11) passes against the PostgreSQL implementations, the run host's tables included (§11.3) | Met with exception | `PostgreSqlTenancyConformance` and the `prism_workflow` half pass on PostgreSQL 15 to 18; one case, `The_runtime_role_that_sets_the_scope_itself_reads_no_other_tenants_rows`, is skipped on `prism_workflow` | `PW-TENANCY` (Prism AI Workflow): its schema honours the cross-tenant scope for the runtime role; until then the case is skipped, which E3 forbids |
| R4 | Every Must of section 7.18 (FLW) is met, by a released Prism AI Workflow or by the host package, and the host passes `TCK-RUNHOST` (§11.4) | Not met | `TCK-RUNHOST` passes on the Prism AI Workflow host in memory and on PostgreSQL, 21 cases, none skipped; FLW-1 to FLW-7 are met by Prism AI Workflow 1.0.0 from the local feed, with interim measures for `PW-REQ-REPLAY`, `PW-ELSEWHERE`, `PW-WAKE` | Prism AI Workflow released (`PW-1.29`, `PW-PG`, `PW-ERASE` as a public release) with `PW-FL4`, `PW-REQ-REPLAY`, `PW-ELSEWHERE`, `PW-TENANCY` and `PW-WAKE` (Prism AI Workflow) |
| R5 | The crash, resume and shutdown tests pass against the Prism AI Workflow host on PostgreSQL (STA-2, STA-6, STA-7, STA-13, STA-14) (§11.5) | Met with exception | `PostgreSqlCrashAtEveryWriteTests`, `PostgreSqlRestartAtEachStateTests`, `PostgreSqlRunHostConformance` (stop in a step, lease expiry), `RestoreTests` (10 of 10 in a row after the fix of section 5), `PostgreSqlLostWakeTests`; `test-durability -Integration` on this candidate: section 4 | The exceptions are Prism AI Workflow's: the rare hang of a resumed run (`PW-FL4`, about 1 in 4,000 under load, P-4 of the proposals) and the window in which an answer given between a crash and the replay asks the user again (`PW-REQ-REPLAY`) |
| R6 | The sandbox conformance suite passes for the container provider with each runtime SBX-12 names, and for the remote provider against the executor of SBX-17 (§11.6) | Not met | `TCK-SANDBOX` on the container provider with the default runtime on Docker Desktop, `TCK-EXECUTOR` on the executor over it, and `TCK-SANDBOX` on the remote provider against it, all green; the escape set green | gVisor, Podman and Kata cells (pipeline `sandbox-runtimes`, a KVM runner for Kata) |
| R7 | The Prism-RAG connection passes its tests against a running Prism-RAG of a supported version (CTX-12) (§11.7) | Not met | The connection passes its component suite against `FakePrismRag`, built from Prism-RAG's contract files | Prism-RAG 1.0 released (`RAG-1.0`) with `RAG-META`, `RAG-FORGET`, `RAG-USER` (Prism-RAG); then the Live tier's Prism-RAG job (pipeline) |
| R8 | A security review of tenancy, the sandbox and the outbound guard has no open finding of high severity (§11.8) | Met with exception | [The review record](wp-9.4-security-review.md): no finding of high or critical severity open; eleven fixed with tests; open: medium and low findings and residual risks R-23, R-24 and R-26 (added by this check) | The reviewer's signature (a person who did not build the controls); the owner's acceptance of the residual risks |
| R9 | The documentation of DX-2 is complete, with an operations guide covering deployment, sandbox setup, backup and restore, upgrade and the SOC 2 mapping (§11.9) | Met with exception | `build.ps1 docs` passes (every public member has a comment, every area of section 7 a guide, each operations page exists); this check ran every command line of the pages and fixed two (section 5) | The reader's review of DX-2 (WP-8.10: a person) |
| E1 | `build.ps1 release-check` passes on a release candidate built by the pipeline from a tag | Not met | `release-check` now checks what the plan asks (section 5); on this candidate it fails: failed: 2 named tests not found, 94 (Must, work package) pairs not done, 1 skipped and 1 failed test, 23 verifications without a record, 6 prerequisite pins; passed: the matrix and STATUS.md, the documentation, the licence and notices | A tag built by the pipeline (pipeline), and the criteria above |
| E2 | Every Must has a row with a work package that is done and a proving test, gate or review that passed on the candidate | Not met | As R1 | As R1 |
| E3 | No test is skipped for a missing prerequisite | Not met | In this candidate's 4,240 results, 13 cases were skipped: 12 are conformance cases for a capability their implementation does not declare (sessions, a durable host), which the suites' contract allows and `release-check` counts; one is skipped for a missing prerequisite, `PrismWorkflowTenancyConformance.The_runtime_role_that_sets_the_scope_itself_reads_no_other_tenants_rows` (`PW-TENANCY`) | `PW-TENANCY` (Prism AI Workflow) |
| E4 | The performance budgets hold on the reference deployment, with the report attached | Not met | Local results only ([WP-9.1's record](wp-9.1-local-performance.md)); P-2, the durable step overhead on PostgreSQL, is open | The reference deployment of design 11 §14 (the owner: machines; pipeline: the weekly job) |
| E5 | The security review has no open finding of high or critical severity | Met | As R8: none is open | The signature, for the record to be stored with the release (WP-9.4) |

The prerequisites check (plan 10, WP-9.7): the pins are Prism Gateway `1.0.0-alpha.1` (a pre-release), Prism AI Workflow `1.0.0` and the
Prism-RAG client `0.1.0`, all mapped to `build/local-feed` in `nuget.config`; `release-check` reports each. No `GWY-n` or `FLW-n` condition
is marked met by a release, because no release of those components exists.

## 3. What keeps each work package from Done

The 33 work packages in review, with the gap and who can close it. "Pipeline" means GitHub Actions, unavailable since 2026-12-23 for billing.

| WP | What is missing | Owner |
|---|---|---|
| 0.1 | A clean clone built on Linux and macOS | Pipeline |
| 0.2 | A pull request that runs every gate; the nightly jobs running | Pipeline |
| 0.5 | The nightly framework matrix job | Pipeline |
| 0.7 | Confirmation on a released Prism Gateway (`GW-1.0`) | Prism Gateway |
| 0.8 | The extraction record's review (PLT-11) | Owner or a reviewer |
| 1.4 | Confirmation on a released Prism Gateway (`GW-1.0`) | Prism Gateway |
| 2.9 | `TCK-TOOL` covers `http_fetch` and the file tools; `ask_user`, a runtime tool that parks the run, is proved by `AskUserTests` instead. Decide whether "each built-in tool" means the tools package's tools; if so it is done | Owner (a reading), or about half a day for a `TCK-TOOL` fixture of `ask_user` |
| 3.2 | Exit criterion 5, the step's store time on the reference deployment | Reference deployment |
| 3.4 | The quota code's mutation score (plan: 70%; not in a mutation scope); the audit record of a Prism Gateway quota end; `TenantFairnessLoadTests` on the reference deployment | Prism-Agents (about a day for the first two); reference deployment |
| 3.7 | No runtime type holds a secret beyond the call only through the recorded deviation that Prism Gateway's `SecretValue` is a string | Prism Gateway (a zeroable secret type) |
| 3.8 | The audit chain's mutation score (plan: 70%; not in a mutation scope) | Prism-Agents (about a day) |
| 4.4 | `LongParkTests`' week on two processes over PostgreSQL (no connection held); NFR-SCL-1 throughput on the reference deployment | Prism-Agents (about a day); reference deployment |
| 4.5 | A rolling deployment spends attempts without the interim `VersionElsewhereInstanceStore` | Prism AI Workflow (`PW-ELSEWHERE`) |
| 4.7 | The decision path's mutation score (plan: 70%); applied exactly once under every race with a restart | Prism-Agents (about a day); Prism AI Workflow (`PW-FL4`, `PW-REQ-REPLAY`) |
| 4.10 | A question that waits days at no cost (the simulated week covers approvals only); `PW-REQ-REPLAY` | Prism-Agents (half a day); Prism AI Workflow |
| 4.12 | The durable host isolated to the standard of `prism_agents` | Prism AI Workflow (`PW-TENANCY`) |
| 4.13 | The crash and resume guarantee in the windows of `PW-REQ-REPLAY` and `PW-FL4` | Prism AI Workflow |
| 5.5 | Every call carrying the identity the design requires; a released Prism-RAG; the live tests | Prism-RAG (`RAG-USER`, `RAG-1.0`) |
| 5.6 | Exit criterion 3 against a running Prism-RAG; `search_metadata` and `read_chunks` over REST | Prism-RAG (`RAG-META`, `RAG-1.0`) |
| 5.8 | A user's memory forgotten in one call | Prism-RAG (`RAG-FORGET`) |
| 6.7 | The image signed | Owner (signing deferred) |
| 6.9 | `TCK-SANDBOX` on Podman, gVisor and Kata, and on Linux | Pipeline; a KVM runner |
| 8.6 | A cassette recorded against a real model's provider and replayed | Owner (a provider key), about an hour |
| 8.9 | The samples run on every pull request | Pipeline |
| 8.10 | The reader's review (DX-2); the documentation gate required in the pipeline | A reader; pipeline |
| 8.11 | The console's suite and typed-client check passing in the pipeline (a browser-level end-to-end test would add evidence) | Pipeline |
| 9.1 | The reference deployment and its report; the weekly comparison | Reference deployment; pipeline |
| 9.2 | The matrix green on a pipeline-built candidate; the table generated from the runs | Pipeline |
| 9.3 | A rolling upgrade without the interim `VersionElsewhereInstanceStore`; the previous released build (the first release) | Prism AI Workflow (`PW-ELSEWHERE`); the first release |
| 9.4 | The review's signature; the external penetration test | A reviewer; an external party |
| 9.5 | The re-check at `RAG-1.0`; the extraction record's review; the adoption trial (`RAG-TRIAL`) | Prism-RAG; a reviewer |
| 9.6 | Signed artefacts; a tag built and published by the pipeline | Owner (signing); pipeline |
| 9.7 | Exit criteria 1 to 3; the owner's sign-off of this report | All of the above; owner |

## 4. Results of this candidate

Run on 2026-12-24 by `products/Prism-Agents` on Windows 11, .NET SDK 11.0.100, Docker 29.5.3, PostgreSQL 17 in Testcontainers, one
container project at a time. Every result below is this candidate's (the working tree with this check's changes), except where marked.

| Step | Result |
|---|---|
| `dotnet build Prism.Agents.slnx -warnaserror --no-incremental` | 0 warnings, 0 errors |
| `build.ps1 format`, `architecture`, `api-baseline`, `licences`, `docs`, `status`, `gate-tests` | All pass; `gate-tests` 90 Pester cases (with `ReleaseCheck.Tests.ps1`, 8) |
| `build.ps1 coverage-gate` and `coverage-gate -Integration` | Both pass |
| `build.ps1 mutation` (the default scope) | Passes: 89.3% (92 of 103 mutants detected) |
| `build.ps1 mutation -Project Prism.Agents` (the core's scope) | Passes: 74.9% (1,074 of 1,434), every area at or above 70% |
| Rebuild after mutation | 0 warnings, 0 errors |
| `build.ps1 webui-test`, `webui-typegen-check`, `webui-licences` | All pass |
| `build.ps1 test-durability -Integration` | 126 passed, 0 failed, 0 skipped |
| `build.ps1 test-samples -Integration` | Passes |
| `build.ps1 release -Version 1.0.0-rc.1 -Images` | Passes in 8 minutes: 32 packages (16 and their symbol packages) byte-identical in two packs; the package check (content, the tool installed and run, licences, notices, vulnerabilities of the consumers' graph) passes; both images built for linux/amd64 and linux/arm64, scanned, archived with their CycloneDX bills of materials (sandbox 35 components, executor 27); nothing signed (the placeholder says so); 52 artefacts in `provenance.intoto.json`. It warns that the tree has uncommitted changes, so these packages are not reproducible from a tag until the change is committed |
| `build.ps1 release-check` | Fails, as section 2 explains (E1) |

Every test project, each alone (`dotnet test --project <project>`, all its tiers, with TRX results to `TestResults/candidate`):

| Project | Total | Failed | Skipped |
|---|---|---|---|
| Prism.Agents.Abstractions.Tests | 106 | 0 | 0 |
| Prism.Agents.ArchitectureTests | 119 | 0 | 0 |
| Prism.Agents.Cli.Tests | 60 | 0 | 0 |
| Prism.Agents.Conformance.Tests | 237 | 0 | 6 (capabilities) |
| Prism.Agents.Declarative.Tests | 13 | 0 | 0 |
| Prism.Agents.DocumentationTests | 164 | 0 | 3 (capabilities, the examples' adapters) |
| Prism.Agents.DurabilityTests | 128 | 0 | 0 |
| Prism.Agents.Evaluation.Tests | 39 | 0 | 0 |
| Prism.Agents.IntegrationTests | 474 | 0 | 1 (`PW-TENANCY`) |
| Prism.Agents.Mcp.Tests | 94 | 0 | 0 |
| Prism.Agents.OpenTelemetry.Tests | 5 | 0 | 0 |
| Prism.Agents.PrismRag.Tests | 110 | 0 | 0 |
| Prism.Agents.PrismWorkflow.Probe | 42 | 1 | 0 |
| Prism.Agents.PrismWorkflow.Tests | 148 | 0 | 0 |
| Prism.Agents.Probe | 14 | 0 | 0 |
| Prism.Agents.Protocols.A2A.Tests | 18 | 0 | 0 |
| Prism.Agents.SampleTests | 23 | 0 | 0 |
| Prism.Agents.Sandbox.Container.Tests | 177 | 0 | 1 (capability) |
| Prism.Agents.Sandbox.Executor.Tests | 55 | 0 | 0 |
| Prism.Agents.Sandbox.Remote.Tests | 105 | 0 | 2 (capability) |
| Prism.Agents.Server.Tests | 119 | 0 | 0 |
| Prism.Agents.Stores.PostgreSql.Tests | 69 | 0 | 0 |
| Prism.Agents.Testing.Tests | 35 | 0 | 0 |
| Prism.Agents.Tests | 1,694 | 0 | 0 |
| Prism.Agents.Tools.Tests | 42 | 0 | 0 |

The one failure is the probe's P5 (`P5_a_decision_that_lands_before_the_park_is_kept`, port approval, before the park): 2 of 1,000 runs
stayed `Running` under replica A's lease after their last superstep. That is `PW-FL4`, the rare hang in Prism AI Workflow's runner (P-4 of
the proposals): the probe drives Prism AI Workflow directly, without Prism-Agents' run host. Run again alone, the probe passed: 42 of 42.

After the run, the container sandbox's and the remote sandbox's projects were run again with the change to their variable lists (WP-6.7's
item: the lists now follow the image the defaults name): 177 (0 failed, 1 skipped) and 105 (0 failed, 2 skipped). The documentation gate,
`format`, `architecture`, `api-baseline`, `status`, `DocumentationTests` and `gate-tests` were run again after the last edits and pass.

## 5. What this check changed

- **The flaky `RestoreTests` case, fixed in the product.** It failed about one run in three, with `OperationCanceledException` in
  `PostgreSqlWorkflowDatabase.ReadAllAsync`: that was the test's 90-second patience running out while a restored run waited for ever. Cause:
  Prism AI Workflow stores a decision (or an answer) and wakes the parked instance in a second write, and a parked instance with no lease is
  never claimed; a backup taken between the two writes restores a decided approval beside a parked run. A process that stops between the
  two writes does the same. `LostWakeTests` reproduce it deterministically (a process whose wake is lost, then killed): red without the
  fix, green with it. Fix: `ParkedRunWakeSweep`, a hosted service of every process that executes runs, wakes such an instance; prerequisite
  `PW-WAKE` and proposal P-5 for Prism AI Workflow. Proof: `RestoreTests` 10 of 10 in a row, about 16 seconds each (the failing runs took
  1 minute 36); `InMemoryLostWakeTests` and `PostgreSqlLostWakeTests`, 3 each.
- **The command-line tool's dependencies.** It shipped Testcontainers, Docker.DotNet (seven packages), SSH.NET, BouncyCastle and SharpZipLib,
  which only the testing package's own PostgreSQL container needs: 10 MB of its 24 MB, and an SSH client and a cryptography library, with
  their advisories, in an operator's tool. Each is now referenced by the tool with no assets, which eclipses it: the tool is 14 MB and its
  `deps.json` names none of them. A host's composition that needs Docker.DotNet loads it from the host's folder. The architecture rule
  reads a reference with no assets as no dependency.
- **`prism-agents eval` on a real host.** Run against the reference host, it failed: the host's composition asks for a logger (Prism
  Gateway's start-up check), and the tool's container had no logging. Fixed, with `ComposedServicesTests`.
- **The documentation.** Every `prism-agents` command line of the pages was run against PostgreSQL 17 and the reference host (migrate,
  migrate with the host, audit verify, export, verify of a file, purge by months and by date, retention purge both ways, runs versions,
  agents list, the five `tenants` commands, content rekey, sandbox probe, trace, config explain, and eval with a set against the reference
  host's offline model), and the `--filter-trait "Category=Conformance"` line of `conformance.md` (61 cases filtered). Two were wrong and
  are fixed: `tenants create` takes `--tenant` (the deploy README, `deploy.ps1`'s help and `.env.example` gave it as a word), and
  `runs versions` needs the owner's connection (the upgrade page gave the runtime role's, which is refused). The operator console page now
  names the permissions the Questions and Approvals screens also need, the bearer token the console accepts, and the reference host and its
  deployment. The four details worded from XML documentation were checked against the code: the tool-call guardrail runs after argument
  validation (right as written); the `knowledge.retrieve` record (now lists the identity, the datasets, the passages' count, the outcome and
  the query's hash); a Prism-RAG run with no identity (now says what is refused and that `OnUnavailable` decides); a sandbox timeout (now
  says `status: timed_out`, `limitsReached` and `sandboxReset`). The `prism_workflow_app` role is the one Prism AI Workflow's migrations grant.
  The telemetry row "of the catalogue of design 01, section 8" is fixed in `PrismAgentsTelemetryNames` and regenerated. The runbook says a
  process dump is a secret.
- **No skipped test of Prism-Agents' own.** `AuditCoverageTests` skipped the one action whose scene is in another project; it is no longer a
  case there.
- **The release check itself.** `build.ps1 release-check` now checks each criterion a script can (design 13 §13; plan 10, WP-9.7): the
  proving tests exist; each Must traces to work packages that are done; each test a Must names passed in the candidate's TRX results and no
  test was skipped (every test target now writes TRX to `TestResults/candidate`; `-Results` names another folder); each gate, pipeline,
  review or external item of a Must has its record in `build/release/records` (`Result: passed`, or `Signed: <who>, <date>`); the
  prerequisites are released versions from the public feed; the matrix, STATUS.md, the documentation's links, the licence and the notices.
  `ReleaseCheck.Tests.ps1` (Pester, 8) has the plan's six cases and two more; a case a conformance suite skips for a capability its implementation does not declare is counted, not failed.
- **Gaps closed in work packages** (the owner's request of 2026-12-24, "implement remaining work packages"):
  - WP-4.8: every expiry action and the quorum after a restart (`ApprovalRestartTests`, 4, in memory and on PostgreSQL).
  - WP-7.2: delegation under one budget on the Prism AI Workflow host (`DurableDelegationTests`, 2, in memory and on PostgreSQL).
  - WP-9.4: the secret sweep over a recorded cassette, both audit exports and the crash report's text
    (`SecretCaptureTests.A_servers_credential_appears_in_no_cassette_audit_export_or_crash_report`); a memory dump is residual R-26.
  - WP-0.6: P14 answered by `TCK-RUNHOST` on the run host; proposals P-4 (`PW-FL4`) and P-5 (`PW-WAKE`) written.
  - WP-6.7's open item: `ContainerHardeningTests`, `SandboxEscapeTests` and the remote cell's fixture take the variables a sandbox may hold
    from the image the defaults name, so that once `sandbox-image-defaults` writes the project's image the checks follow it (`MPLBACKEND`,
    `MPLCONFIGDIR`, `SSL_CERT_FILE`) instead of the stock image's.
  - The traceability matrix names the tests the moved rows rely on, and five names that matched no class are corrected (`LeaseExpiryTests`,
    `ShutdownTests`, `TwoInstanceTests` to the classes that prove STA-6, STA-7, FLW-3 and NFR-SCL-1/2; MDL-2 and MDL-10 mark Prism
    Gateway's `TCK-MODEL` as external).
  - `docs/operations/release.md` describes `release-check`, its inputs and the format of a record.
- **STATUS.md.** 54 rows moved to Done after their "Done when" was checked against their evidence, and the summary updated: 65 done, 33 in
  review. Section 4 records the reading of design 13 §14's security checklist (for the owner), the lost wake, and the tool's dependencies.
- **Release notes.** `build/release/notes/1.0.0-rc.1.md`, the release's own words for the template.

## 6. Only the owner or another component can do these

| Who | What |
|---|---|
| Owner | Sign this report; accept or refuse the exceptions of R3, R5, R8 and R9; decide which Shoulds slip from 1.0 and record them; confirm the reading of design 13 §14's security checklist (STATUS.md section 4); decide signing (packages and images); restore GitHub Actions (billing), the registry and its token, and set `PRISM_AGENTS_PUBLISH`; provide the reference deployment's machines; record a cassette with a provider key (WP-8.6); read WP-2.9's "each built-in tool"; accept the residual risks R-23, R-24 and R-26; the owner review rows of STATUS.md section 4 (the transitive tokenizer through Microsoft.Agents.AI, D14; the reference host with no key provider; the executor over plain HTTP on one machine) |
| A reviewer who did not build the controls | Sign the security review (WP-9.4); review the extraction record (WP-0.8, WP-9.5) |
| A reader | The documentation review of DX-2 (WP-8.10) |
| An external party | The penetration test of the server package, the executor service and the sandbox (WP-9.4) |
| The pipeline | The first run of every job: platforms, sandbox runtimes, the framework matrix, the release from a tag with its provenance, the package-validation baseline once a release exists, the weekly benchmarks |
| Prism Gateway | `GW-1.0` released; `GW-HOSTED`; a zeroable secret type (WP-3.7, R-26) |
| Prism AI Workflow | A public release; `PW-FL4`, `PW-REQ-REPLAY`, `PW-ELSEWHERE`, `PW-TENANCY` (including honouring its cross-tenant scope only for the system role), `PW-WAKE` |
| Prism-RAG | `RAG-1.0`; `RAG-META`, `RAG-FORGET`, `RAG-USER`; the adoption trial branch `RAG-TRIAL` |

## 7. Sign-off

| Role | Name | Date | Signature |
|---|---|---|---|
| Owner | | | |
