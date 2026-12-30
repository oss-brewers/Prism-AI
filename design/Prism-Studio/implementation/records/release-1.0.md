# Prism AI Studio 1.0 — the release record

The milestone *Release* (T12, [13-phase-t12-release.md](../13-phase-t12-release.md)): each release criterion of the requirements, section 12, with
its evidence, and for each criterion not yet met what it waits for and who. Written on 2026-12-29 by T12.7 on the branch
`prism-studio/implementation`. The plan had version 1.0.0 tagged once `./build.ps1 release-check` reports no gap; on 2026-12-29 the owner chose
instead to tag the suite at the commit where every step passes and the remaining gaps are the owner's or people's (*The tag* below).

## How the release is checked

`./build.ps1 release-check` (from `products/Prism-Studio`) lists every gap of the release, of every kind, and fails while there is one:

| Check | What makes a gap |
|---|---|
| The steps | Every gate of document 00, section 5, and every tier, as targets of `build.ps1`: `verify`, `build-tests`, `status`, `docs`, `test-unit` (within 5 minutes), `test-component`, `test-runtime`, `test-contract`, `test-without-context`, `test-e2e`, `test-security`, `arch`, `openapi-check`, `web-lint`, `test-web`, `web-build`, `test-browser`, `coverage`, `coverage-gate`, `mutation`, `scan`, `pack`, `images`, `test-load`, `test-deployment`. A step is taken as passed when the ledger (`TestResults/ledger/<target>.json`, written by every target) shows it passed at the commit being checked, from a clean tree; otherwise the check runs it in a process of its own. With `-Quick` it runs none and reports each without such a pass. A target that has not arrived is a gap |
| The suites' evidence | Every requirement a suite writes evidence for (`RequirementEvidence.Write` in the tests) has its file in the records folder of the run (`TestResults/records`, or `-Records <folder>`); STU-PERF-2 to STU-PERF-5 from the reference environment (`PRISM_STUDIO_REFERENCE_ENV=1`); ChaosSuite for 60 minutes (`PRISM_STUDIO_CHAOS_MINUTES=60`) |
| The records | Every row of [t12.5-requirement-suites.md](t12.5-requirement-suites.md) is *Met*; every criterion below has its row, its evidence and *Met* |
| The matrix | `tools/prism-studio-plan.py --check`: no requirement without a work package, the matrix current, the plan consistent |
| STATUS | Every work package *Done*, every milestone *Reached*, every deviation corrected where it names (one that says a document is to be brought in line, or will be when next revised, is open), every open item *Done*, *Closed*, *Resolved* or *Not needed* and not *in part*; either closed by the words *Accepted by the owner* |
| Pre-releases | No pre-release package outside `build/prerelease.allow.txt`, over the resolved graph |
| Versions | `Directory.Build.props` (packages, assemblies, images) and the client's `package.json` at 1.0.0 |
| The components | Their packages from their releases (`PrismComponentsSource` is `released`), not the local feeds |
| Baselines | Each packed assembly's `PublicAPI.Shipped.txt` holds its public API and `PublicAPI.Unshipped.txt` nothing; `openapi/v1.0.0.json`, the frozen description of version 1, exists (and `openapi-check` fails on a breaking difference from it: `ApiBaselineTests`) |
| Signing | A certificate for the packages (`PRISM_STUDIO_SIGNING_CERTIFICATE`, with `PRISM_STUDIO_SIGNING_PASSWORD`) and a key for the images (`COSIGN_KEY`) |
| The tree | No uncommitted change |

`ReleaseCheckTests` (`tests/build/ReleaseCheck.Tests.ps1`, run by `./build.ps1 build-tests`) hold that the check finds nothing in a complete release and fails for each kind of gap alone. The hour-long suites are not run again by the check when their run at the same commit is in the ledger and their evidence in the records folder: run `./build.ps1 images`, `test-load` with `PRISM_STUDIO_REFERENCE_ENV=1` on the reference environment and `test-deployment` with `PRISM_STUDIO_CHAOS_MINUTES=60` once at the release candidate's commit, then `release-check`.

## The release criteria

| Criterion | What it asks | Evidence | State | Waits for |
|---|---|---|---|---|
| 1 | Every Must requirement is met and traced to a test | The matrix, [14-traceability-matrix.md](../14-traceability-matrix.md): every requirement has a work package and its tests, none uncovered (`tools/prism-studio-plan.py --check`). STATUS: all 96 work packages done, the milestone *A solution with one* reached (a596671e); the requirement suites of T12.5 ([t12.5-requirement-suites.md](t12.5-requirement-suites.md)) | Not met | The open items of STATUS that wait on the owner or on people (the timed studies, 0BSD, a workspace's second factor and the foreign keys to users, the release's evidence, the rehearsal) and the release subset the owner chose on 2026-12-29, built (64333f6e); the components' releases (STU-PLT-6, the components' packages) |
| 2 | The six templates of STU-SOL-2 built in Studio, published and run end to end, the first two with Prism-RAG absent | `GalleryTests` (6: each template created in an empty workspace, published without a finding and run to an answer with a scripted model, the four with a context layer against Prism-RAG's own hosts) and `GalleryWithoutContextTests` (two templates listed and four not, on a host without the context plane), T12.2, aacaa142; the gallery's end-to-end tier of design 09, section 5.1 | Met | — |
| 3 | The Minimal profile starts from published assets, and STU-UX-1 and STU-UX-2 are met on it | `MinimalProfileTests` (3, T12.4, 1abea82b: the profile's Compose file from nothing to ready with the images built by `./build.ps1 images`, a restart, a backup and restore); the scripted journeys `FirstAgentJourney` (about 21 s against 10 minutes) and `KnowledgeAssistantJourney` (about 23 s against 15 minutes), T13.13; the protocol of the studies, [t12.5-timed-studies.md](t12.5-timed-studies.md) | Not met | The owner: publishing the images to `ghcr.io/oss-brewers` (the registry's credentials) so that the profile starts from published assets; the two timed studies with five people each who have not seen the product, and who runs them (STATUS, section 6) |
| 4 | The suite's isolation suite passes on `prism_studio`, and the security requirements on a deployment with two workspaces | `IsolationSuite` (82 tables, 66 with forced row-level security; 214 routes, 856 calls across two workspaces), `SecretLeakSuite`, `PlaneIdentitySuite` and `PlaneIdentityTests`, `EmbedIsolationTests`, `WebhookSecurityTests`, `HostileContentSuite`, `SignInThrottleTests` (T12.5, 93e1f3bd) | Partly met | STU-SEC-7: a workspace cannot require a second factor, since the policy has no such setting (STATUS, section 6: the owner's decision, then a package to build it); STU-SEC-6 in the browser against the host itself (`ContentPolicyJourney` with `STUDIO_E2E_HOST`) after the style nonce (4b0eb251): passed against the Minimal profile with the nonce |
| 5 | The architecture test of STU-PLT-1 passes | `StudioRunsNothingTests` in `./build.ps1 arch` (T0.3, 25c20e66; green at every phase end and in T12.5) | Met | — |
| 6 | A solution exported from one deployment imports and runs in another | `SolutionPackageTests` (T12.1, 2a0818dd: an export imported into another workspace gives designs with the same document hashes; a package holds no secret; a missing capability is refused with what is missing), `CliTests` (the delivery pipeline as one script), `WorkspaceExportTests` | Partly met | A test across two deployments rather than two workspaces of one: two Minimal deployments in the deployment tier, the package exported from one and imported, published and run in the other (Studio; it needs the images and fits the tier of T12.4) |

## The requirements of T12.7

| Requirement | Evidence | State |
|---|---|---|
| STU-PLT-6 | Every project targets `net11.0` (`global.json`, `Directory.Build.props`); one Microsoft Agent Framework version, 1.29.0 (`Directory.Packages.props`), the one Prism-Agents and Prism AI Workflow build with. The suite's release table does not exist yet (SU-2 of the simplification plan): the supported range of each component is embedded from `Directory.Build.props` (T1.7) | Met for Studio; the release table waits for the suite (the owner) |
| STU-PLT-7 | `PackageSetTests` (sixteen packages `PrismAI.Studio.*` over `Prism.Studio.*` assemblies, `build/packages.txt`); configuration under `Prism:Studio:` (the generated reference, `docs/reference/configuration.md`); service name `prism-studio` and instruments under `prism.studio.` (`TelemetryNamesTests`) | Met |
| STU-PLT-8 | Apache License 2.0 (`LICENSE`, `PackageLicenseExpression`, `NOTICE`); `scan` checks every mandatory dependency's licence against `build/licences.allow.json`, the npm packages the client ships included; the software bill of materials lists each component with its licence (`./build.ps1 sbom`) | Met; the owner to confirm 0BSD on the allow list and the build-only licences that `scan` lists (STATUS, section 6) |
| STU-ORG-1 | The moved code arrived for the canvas, the node pack and the node contracts (`RAG-C3.2`, 618eca0f) and for the Agents, Conversations and Channels modules (`RAG-C3.3`, 22078440), received in `Received/` and adapted package by package; the Identity module was built from a copy (the owner's decision of 2026-12-26); the web client is built new (the owner's decision of 2026-12-25, S3) | Met as the owner decided; `RAG-C3.4` and `RAG-C3.5`, which delete Prism-RAG's own copies, are Prism-RAG's |
| STU-ORG-2 | `docs/changes-from-moved-code.md` (T12.6) from the deviations log; the conditions of section 7.17 in STATUS, section 4, and `docs/interim-measures.md` | Met; the owner to check the moved-code record and the Prism-RAG notes (STATUS, section 6) |
| STU-ORG-3 | Agents run on Prism-Agents, flows on Prism AI Workflow, models through Prism Gateway (the planes, T1.5 to T1.7); `StudioRunsNothingTests` holds that none of Prism-RAG's runtime came with the moved code | Met |

## What T12.7 built

| Item | Where |
|---|---|
| `./build.ps1 release-check` (`-Quick`, `-Records`), the ledger of every target, `ReleaseCheckTests` | `build.ps1`, `build/scripts/Release.psm1`, `tests/build/ReleaseCheck.Tests.ps1` |
| Versions 1.0.0: packages, assemblies and images (`Directory.Build.props`), the client (`src/Web/package.json`), the profiles' examples (`deploy/*/.env.example`, `deploy/scale/kustomization.yaml`) | |
| The public API of each of the fifteen packed libraries recorded as the baseline: `PublicAPI.Shipped.txt` beside each project, `PublicAPI.Unshipped.txt` empty; a public member added or removed fails the build (RS0016, RS0017). `python build/scripts/api-baseline.py --packed --ship` writes them | `src/**/PublicAPI.*.txt`, `build/scripts/api-baseline.py` |
| `openapi/v1.json` frozen as version 1: `openapi/v1.0.0.json`, and `ApiBaselineTests` in `openapi-check` (a path, an operation, a success response or a schema removed, a newly required parameter or property, a property's type changed or an enumeration value removed fails it) | `openapi/v1.0.0.json`, `tests/Prism.Studio.Server.Tests/ApiBaselineTests.cs`, `OpenApiCompatibility.cs` |
| Packages built reproducibly: `pack` deterministic with the commit recorded, every entry of each package at the commit's time (two packs of `PrismAI.Studio.Runtime` gave the same bytes); the images were already reproducible (T12.4) | `build.ps1 pack`, `Set-PackageTimes` |
| The software bill of materials, CycloneDX 1.6, from the resolved graph of the source and host projects and the npm packages the client ships, each with its licence, the commit's time and a serial number from its content | `./build.ps1 sbom`, `artifacts/sbom/prism-studio-1.0.0.cdx.json` |
| The signing step: the packages with `dotnet nuget sign` and the images with `cosign` when a key is configured; otherwise each reported unsigned in `artifacts/signatures.txt`. No key exists here, and none was made | `./build.ps1 sign`, `Invoke-ReleaseSigning` |
| The baseline of Studio's migrations: `Migrations/Baseline/0033_baseline.sql`, applied to a database with no script applied, recording scripts 0001 to 0033 with their own names and checksums; a database with any script applied goes on script by script. `BaselineEqualsIncrementalTests`: the two schemas equal by `pg_dump`, the same `schema_info` | `src/Stores/Prism.Studio.Stores.PostgreSql/Migrations/Baseline/`, `StudioMigrator`, `tests/Prism.Studio.Stores.PostgreSql.Tests/BaselineEqualsIncrementalTests.cs` |
| The components' packages from their releases as one line of configuration: `PrismComponentsSource` in `Directory.Build.props`, `local` now, `released` for the public feed by `build/nuget.released.config` at the versions of the components' first releases | `Directory.Build.props`, `build/nuget.released.config` |
| The change log | `products/Prism-Studio/CHANGELOG.md` |
| The suite's documents brought into line, as proposals for the owner | [release-1.0-suite-proposals.md](release-1.0-suite-proposals.md) |
| The configuration reference's quoted comments copy-edited: no work package and no sample address of another product in it | `docs/reference/configuration.md`, regenerated |

## What waits, and for whom

| Item | Waits for | Who |
|---|---|---|
| The components' packages from their releases, and the whole pipeline run once more against them | Releases of Prism Gateway, Prism AI Workflow and Prism-Agents; then `PrismComponentsSource` set to `released` (and a version corrected in `Directory.Build.props` if a release carries another), `./build.ps1 restore` and every step | The components' owners; then Studio |
| STU-PERF-2 to STU-PERF-5 on the reference environment, STU-PERF-4 above all (246 to 780 ms against 50 ms on a laptop) | The reference environment | The owner provides it; Studio runs `test-load` with `PRISM_STUDIO_REFERENCE_ENV=1` |
| The OverheadBenchmark's ratio rule (6.58 against 6.53 once) | A decision whether the rule's margin stays, from runs on the reference environment | Studio with the owner |
| Plane concurrency for the scale profile | A run of the scale profile on a cluster (it was rendered only, T12.4) | The owner provides a cluster |
| The timed studies STU-UX-1 and STU-UX-2, five people each, and the screen-reader audit of STU-UX-3 | People who have not seen the product; who runs them | The owner |
| The rehearsal below | Someone outside the team | The owner chooses who |
| A workspace that requires a second factor (STU-SEC-7) | The owner's decision on the policy's setting | The owner, then Studio |
| Signing | A code-signing certificate and a cosign key, kept by the owner | The owner |
| Images published to `ghcr.io/oss-brewers` | The registry's credentials | The owner |
| The copy-edit of the documents beyond the configuration reference, and every code worded for a second server language | A pass over `docs/` and the problem texts | Studio; the owner checks the moved-code record and the Prism-RAG notes |
| The mutation gate (70 % for Canvas and Runtime) | The `mutation` target, which has not arrived (STATUS, section 5: it arrives with the first package that needs it to gate) | Studio, or the owner's decision to leave the gate out of 1.0 |
| The suite's documents | The owner's reading of the proposals | The owner |

## The rehearsal: installing from the documents alone

A release candidate installed by someone outside the team, in each profile, from the documents alone, with what they stumbled on fixed (T12.7). It
waits for that person. The checklist below is theirs: each line is done from `products/Prism-Studio/docs` and `products/Prism-Studio/deploy` only,
without asking the team, and each stumble is written down with the line it happened on.

**Before any profile**

1. From the operators' guide alone, name what a deployment needs: Docker with Compose (or a Kubernetes cluster with Kustomize for Scale), PostgreSQL, a model endpoint and its credential.
2. Find the version to install (1.0.0) and the images' names in the guide; pull them (`ghcr.io/oss-brewers/prism-studio`, `prism-studio-migrator`).
3. Make the deployment's secrets with `deploy/secrets.ps1` as the guide says, and confirm no secret is written into a file under version control.

**Minimal** (`deploy/minimal`)

4. Copy `.env.example`, set the public address and the model endpoint, and start the profile with the one documented command.
5. Find the one-time bootstrap link in the log as the guide says; create the first operator; sign in.
6. From the builders' guide, create the first template of the gallery (an agent with tools), publish it, and chat with it in its app.
7. Start the profile again with the context overlay (`compose.context.yaml`); create the question-answering template over a document, upload one, and get an answer with a citation.
8. Back up and restore as the guide says; open the conversation of step 6 afterwards.
9. Upgrade to a second tag with `deploy/upgrade.ps1` as the guide says, then roll back.

**Standard** (`deploy/standard`)

10. Start the profile: two instances of design with apps behind the load balancer, two of runtime; confirm readiness on `/health/ready` of each.
11. Stop one instance of each role in turn while a chat streams and while a run waits for an approval; decide the approval from the inbox; nothing is lost.
12. Find a run by its identifier in the console and open its trace, its approvals and its cost, as the guide says.
13. Set up telemetry from `deploy/telemetry.json` and the dashboards under `deploy/dashboards`.

**Scale** (`deploy/scale`)

14. Render and apply the manifests with Kustomize on a cluster; every role a deployment of its own; the migrator as a job first.
15. Confirm the scaling signals the guide names (open streams and request rate for apps; the oldest pending instance for runtime).
16. Stop the design deployment and confirm every app still serves and a schedule still fires.

**After**

17. Write down every place where the documents were wrong, missing or ambiguous; each is fixed in the documents (or the product) before the tag, and this record names the fixes.

## Gaps `release-check` reported on 2026-12-29

Run once by T12.7 with `-Quick` at its commit 9a519f5e, after `status`, `arch`, `openapi-check`, `docs` and `build-tests` had passed there (the
plan's rule for this package runs no hour-long suite and no full tier): **146 gaps**, of these kinds.

| Kind | Gaps | What they are |
|---|---|---|
| Step | 20 | Every other step without a passing run recorded at that commit: `verify`, the unit, component, runtime, contract, end-to-end, security, browser, load and deployment tiers, `test-without-context`, `web-lint`, `test-web`, `web-build`, `coverage`, `coverage-gate`, `scan`, `pack`, `images`; and `mutation`, a target that has not arrived |
| Evidence | 12 | No evidence of the suites in this machine's records folder (STU-OBS-1, STU-PERF-2 to STU-PERF-6, STU-REL-1, STU-REL-2, STU-REL-5, STU-SEC-1 to STU-SEC-3): their suites were not run at this commit |
| Record | 14 | Rows of [t12.5-requirement-suites.md](t12.5-requirement-suites.md) not *Met*: STU-PERF-2, STU-PERF-3 and STU-PERF-5 (met on a developer's machine), STU-PERF-4 (not met), STU-REL-4, STU-SEC-7 and STU-UX-5 (partly met), STU-UX-1 to STU-UX-3 (wait for people); and criteria 1, 3, 4 and 6 above |
| Status | 4 | T10.6 and T12.7 not done in STATUS; the milestones *A solution with one* and *Release* not reached |
| Deviation | 58 | Deviations whose correction names a document to be brought in line or revised, or nothing, or waits for the owner's agreement: closed by revising the design documents they name, or by the owner's acceptance |
| OpenItem | 35 | Open items of STATUS, section 6, still open or closed only in part |
| Components | 1 | The components' packages from the local feeds |
| Signing | 2 | No certificate for the packages and no key for the images |

None of the kinds Matrix (the plan is consistent and no requirement is uncovered), Prerelease, Version, Api or Tree: the versions are 1.0.0, every
packed library has its baseline, `openapi/v1.0.0.json` is there and the tree was clean.

## The full run of 2026-12-29 and the tag

`release-check` ran in full (no `-Quick`, `PRISM_STUDIO_CHAOS_MINUTES=60`) at 64333f6e, after the release subset was built: **37 gaps**.

| Kind | Gaps | What they are |
|---|---|---|
| Step | 7 | `verify` (formatting), `test-component` and `test-without-context` (an app route that answered 404 where a context plane was absent), `test-runtime` (a durability test's attempts against upstream lag), `test-e2e` (a span of the workspace saga without its tenant), `test-security` (an embed of another kind answering 409, not 404); `mutation`, a target that has not arrived |
| Evidence | 4 | STU-PERF-2 to STU-PERF-5 not from the reference environment |
| Record | 14 | As on 9a519f5e: the requirement rows not *Met*, and criteria 1, 3, 4 and 6 |
| Status | 1 | The milestone *Release* not reached |
| Deviation | 1 | T0.2 (billing) |
| OpenItem | 6 | The items that wait on the owner or on people: the timed studies, 0BSD, the T4.2 and T4.3 rows, the release's evidence, the copy-edit and the rehearsal |
| Components | 1 | The components' packages from the local feeds |
| Signing | 2 | No certificate for the packages and no key for the images |
| Tree | 1 | The owner's uncommitted documents in the working tree |

Every other step passed in that run, ChaosSuite for 60 minutes among them. 46744aa9 corrected the six failing steps; the steps run again there
passed but two, each a race: the Minimal profile's database reported healthy during the Postgres image's first start, and a channel test timed
real waits finer than the Windows timer (d3d8df6f). Prism-RAG's ontology roll-out and its 1.0.0 versions were merged after (65bb1967, the
owner's decision that the roll-out is in 1.0.0), and at 65bb1967 `verify`, `build-tests`, `arch`, `openapi-check`, `web-lint`, `test-web`,
`web-build`, the unit, contract, component, end-to-end, security, browser and deployment tiers (ChaosSuite for 60 minutes) and
`test-without-context` passed against Prism-RAG's images built there. Prism-RAG's own healthchecks took the same correction in 378ea7eb, which
changes no image and nothing Studio builds from.

The tag `v1.0.0`, annotated and local, is on 378ea7eb for the whole suite (the owner's decisions of 2026-12-29: one tag for the five products,
on the release commit). The gaps that remain are those of *What waits, and for whom*; the milestone *Release* stays open in STATUS until each is done or accepted by
the owner.

## Since this record: nothing is released (2026-12-30)

The owner stated on 2026-12-30 that nothing is released: not the suite, and not any of its five components. Version 1.0.0 in the sources and the
tag `v1.0.0` name the version being prepared, and neither is a release. The tag was set on 378ea7eb, as written above, and on 2026-12-29 was set
again two commits later, on caf33ea8 (the Prism Gateway packages that Prism-RAG's lock files pin, committed), where it is pushed; `master` holds
the same work. Nothing else of this record changes: the gaps of *What waits, and for whom* remain, and the milestone *Release* is not reached.

The Prism-RAG this record names is the context layer. Its change from the platform it was first built as is a decision the owner took before
any release, and it is made (58 of 58 work packages); the platform is kept, unreleased, under the tag `prism-rag-platform-fixed-point`.
