# Prism AI Studio 1.0 — proposals for the suite's documents

T12.7 asks for the suite's documents to be brought into line with Studio's release, "as proposals for the owner where they are the owner's". These
documents are the owner's, so nothing in them is changed here: each proposal below names the document, the place, what it says on 2026-12-29 and
the wording proposed, with the reason. The owner accepts, changes or declines each; an accepted proposal is applied by whoever revises that
document next. Written 2026-12-29 by T12.7.

| Document | Its state on 2026-12-29 |
|---|---|
| [Strategic product architecture](../../../architecture/prism-suite-architecture.md) | Draft 0.5 of 2026-12-25, already written for five components with Studio on top |
| [Simplification plan](../../../design-changes/prism-suite-simplification-plan.md) | Draft 0.4 of 2026-12-24, written for four components |
| The suite's deployment assets | None of the suite's own: SU-3 of the simplification plan says they are to be built on Prism-RAG's; Studio's three profiles exist under `products/Prism-Studio/deploy` (T12.4) |

## 1. The architecture: Studio as the fifth component

The architecture already places Studio on top (draft 0.5). What is out of date is its state, and the places that say Studio's work is still to come.

| # | Place | It says | Proposed | Why |
|---|---|---|---|---|
| A1 | Header, Status and Date | Draft 0.5, 2026-12-25 | Draft 0.6, the date of the revision: "Revised for Prism AI Studio's release 1.0: its state, its deployment assets as the suite's, and the concerns it closed" | The revisions below |
| A2 | Header, Companions | "Simplification plan, draft 0.4, written for four components" | "Simplification plan, draft 0.5, written for five components" (once S1 to S9 below are taken) | Both companions in step |
| A3 | Section 2.1, the row *State*, Studio's column | "Begun: of 87 work packages, 5 done. Requirements, architecture, design and plan at draft 0.1" | "Built: of 96 work packages, 95 done (T10.6 being built); release 1.0.0 waits for its criteria (`records/release-1.0.md`): the components' releases, the reference environment's numbers, the timed studies and the rehearsal" (to be set from STATUS on the day of the revision) | The plan has 96 packages since T13 was added; Studio is built |
| A4 | Section 2.1, the row *Ships as*, Studio's column | "A host with a web client, as the NuGet packages `PrismAI.Studio.*`" | "A host with a web client, as two images (`prism-studio`, `prism-studio-migrator`), the NuGet packages `PrismAI.Studio.*`, the command-line tool `prism-studio`, and three deployment profiles" | What T12.1 and T12.4 ship |
| A5 | Section 7.1, after the table | (no row for where the assets are) | Add: "The assets of the three profiles are Studio's: `products/Prism-Studio/deploy/minimal` (Compose, with an overlay for a context layer), `deploy/standard` (Compose, two instances of each part behind a load balancer) and `deploy/scale` (Kustomize). The suite has no second set: a component used alone keeps its own reference deployment" | Section 11's last row closes with them (A7) |
| A6 | Section 7.1, the table, row *Database*, column Minimal | "PostgreSQL, one database, one schema for each component" | Unchanged; add below the table: "Studio's migrator (`prism-studio migrate --all`) applies every component's migrations, then Studio's, under one advisory lock; a new database takes Studio's schema from one baseline" | T12.4 and T12.7 |
| A7 | Section 11, row *Suite deployment assets* | Today: "Prism-RAG's assets; reference deployments of Prism-Agents and Prism Gateway; Prism AI Workflow's image". Closed by: "Studio's phase T12" | Today: "Studio's three profiles (T12.4), around Studio's host and images; Prism-RAG's own images in the context overlay". Closed by: "Studio's T12.4; done when the images are published with release 1.0.0" | Built |
| A8 | Section 11, rows *Product experience*, *Identity*, *Consoles* | Today: Prism-RAG's web client, accounts, four consoles | Today: "Studio's web client (T13), identity (T4) and console (T11), built; Prism-RAG's still in Prism-RAG until its moves (RG-17, RG-18) delete them" | The target side is built; what remains is Prism-RAG's deletion |
| A9 | Section 11, the column heading | "Today, 2026-12-25" | The date of the revision | |
| A10 | Section 7, row *Upgrade* | "A suite release is a tested set of five component versions on one .NET version and one MAF version" | Unchanged; add: "Studio 1.0.0 is tested against the versions in its `Directory.Build.props`, which become the first row of the release table (SU-2)" | Until the release table exists, Studio's build is where the tested set is written |

## 2. The simplification plan: five components

| # | Place | It says | Proposed | Why |
|---|---|---|---|---|
| S1 | Header, Status | "Draft 0.4. Revised for four components…" | "Draft 0.5. Revised for five components: Prism AI Studio is the suite's experience and takes the items of the suite itself that concern installing and operating it (section 8)" | The architecture is at five |
| S2 | Section 1 or a new section 7a, *Prism AI Studio* | (no section) | A table in the form of sections 4 to 7, with Studio's items: ST-1 the experience moved out of Prism-RAG and built new (Studio's phases T5 to T13; RG-17 deletes Prism-RAG's); ST-2 one identity and tenant (T4; RG-18); ST-3 one console (T11; closes SU-7); ST-4 the deployment profiles (T12.4; closes SU-3); ST-5 the operators' guide (T12.6; closes SU-5); ST-6 the dashboards (T11.4, `deploy/dashboards`; closes SU-4). Each with its state from Studio's STATUS | Studio closes four items of section 8, and the plan does not name it |
| S3 | Section 8, SU-3 | "One set of deployment assets for the three profiles, built on Prism-RAG's" · Not started | "One set of deployment assets for the three profiles, Studio's (`products/Prism-Studio/deploy`), with Prism-RAG's own images in the context overlay" · "Built by Studio's T12.4; published with its release" | Built, on Studio's host rather than Prism-RAG's |
| S4 | Section 8, SU-4 | One dashboard and alert pack · Not started | "Studio's `deploy/dashboards` (overview, run, workspace) over the suite's telemetry names" · "Built by Studio's T11.4; the alerts are not built" | Partly built |
| S5 | Section 8, SU-5 | One operator guide · Not started | "Studio's operators' guide, `products/Prism-Studio/docs/operators`: the three profiles, upgrade, backup, scale, a workspace's deletion, a run diagnosed by its identifier" · "Built by Studio's T12.6" | Built |
| S6 | Section 8, SU-7 | Decide how the operator screens come together · Open | "Decided by the architecture (draft 0.5, section 7): one console in Studio; each component keeps its own for use alone" · Done | The architecture's row *Console* already says it |
| S7 | Section 9, phase G | "Suite assets: SU-3 to SU-7 … Done when the Minimal profile runs all four components in one container" · Not started | "Suite assets: SU-3 to SU-7 through Studio … Done when the Minimal profile runs all five in one container (Prism-RAG with the context role)" · "The profile runs Studio, Prism-Agents, Prism AI Workflow and Prism Gateway in one container (T12.4); the embedded context role waits for Prism-RAG's packages" | Studio built phase G; the context role is the remaining part |
| S8 | Section 9, figure 1 and its table | The order A to G for four components | Add Studio's phases beside F and G: Studio needs B, C and E (it runs on them) and D's moves; G is Studio's T12 | The order with five |
| S9 | Section 10 | No row for experiences, consoles or identities | Add rows: *Web clients for building*: 1 built (Prism-RAG's), 2 when Studio's is built, 1 after RG-17; *Identity stores*: the same with RG-18; *Consoles*: 4, then 1 for the suite (each component keeps its own for use alone) | What the five-component plan removes |

## 3. The suite's one set of deployment assets pointing at Studio's

There is no suite-level `deploy/` folder in the repository today, and the repository's README is the owner's. The proposal is that there be none:

| # | Proposal | Why |
|---|---|---|
| D1 | The suite's deployment assets are Studio's three profiles, where they are (`products/Prism-Studio/deploy`); the suite's documents link to them rather than copy them (A5, A7, S3) | One set, kept beside the host it starts, tested by Studio's deployment tier |
| D2 | The repository's README, in its section on running the suite, points at `products/Prism-Studio/deploy/README.md` and at Studio's operators' guide for the three profiles | The one way to install, found from the front page |
| D3 | Each component's own reference deployment (Prism-Agents' and Prism Gateway's reference hosts, Prism AI Workflow's image, Prism-RAG's Compose files) stays, described as the way to run that component alone; the suite's documents stop calling them suite assets | The architecture's section 1.2: each component on its own |
| D4 | Prism-RAG's Compose files and manifests, which SU-3 meant to build on, stay Prism-RAG's for a deployment of Prism-RAG alone; Studio's context overlay runs Prism-RAG's own images | No second suite profile on Prism-RAG's side |
| D5 | The images `ghcr.io/oss-brewers/prism-studio` and `prism-studio-migrator` at 1.0.0 are published with the release, so that "start the profile's assets" (architecture, section 7.2, *Install*) needs nothing built | Release criterion 3 |

## Since this record (2026-12-30)

The owner stated on 2026-12-30 that nothing is released: not the suite, and not any of its five components. "Studio's release 1.0" and "release
1.0.0" in the proposals above name the release being prepared; version 1.0.0 in the sources and the tag `v1.0.0` are not a release. Proposal A3's
wording is overtaken: Studio's 96 work packages are all done and its milestone *Release* is not reached. Section 3 says the repository has no
suite-level `deploy/` folder; it has one since ([`deploy/README.md`](../../../../deploy/README.md)), so D1 to D4 are to be read against it.
