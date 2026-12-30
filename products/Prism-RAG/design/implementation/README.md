# Prism-RAG — Implementation Plan

**Status:** Draft 0.2 · **Date:** 2026-12-26 · **Builds:** version 1.0 of the context layer · **Requirements:** draft 0.2 · **Design:** draft 0.1, with the additions of 2026-12-26

This folder is the executable plan for turning the code in `products/Prism-RAG` into the context and knowledge layer that the [requirements](../product/requirements/system-requirements.md), the [architecture](../architecture/prism-rag-architecture.md), the [design](../design/README.md) and the [low-level technical design](../low-level-design/README.md) describe. It is a plan to change an existing code base in place, and not to write a new one: about 103,000 of its 168,700 lines stay, and the plan is ordered so that the solution builds and its suites pass after every work package.

It contains no product source code. It is written so that an engineer, or a coding agent, can take any work package whose dependencies are complete and carry it out without taking a design decision. Where the plan and the design disagree, the design holds, and the disagreement is logged in [STATUS.md](STATUS.md) and corrected.

Work started on 2026-12-26, when the owner asked for every work package to be built without interruption: [STATUS.md](STATUS.md) says where each stands. That request is taken as the owner's decision 1 of the [change document](../../../../design/design-changes/prism-rag-changes.md), section 9, which C0.2 needed.

On 2026-12-30 all 58 work packages are done and nothing is released. The owner stated that day that the change into the context layer is a decision taken before release: the first release of Prism-RAG will be the context layer, and the version 1.0.0 in the sources and the tag `v1.0.0` name the version being prepared. The release itself, publishing the packages and the images, waits on the owner ([STATUS.md](STATUS.md), the row of C7.6 and section 6).

## Documents

| # | Document | Content |
|---|---|---|
| 00 | [Baseline and bootstrap](00-baseline-and-bootstrap.md) | The code as it stands, what each project becomes, the branch, the commands, the gates, the rules for moving and deleting code |
| 01 | [Phase C0 — Fixed point and foundations](01-phase-c0-fixed-point-and-foundations.md) | A verified starting point, the tag, parity fixtures, the pipeline, .NET 11, the suite's names, PostgreSQL alone |
| 02 | [Phase C1 — Seams](02-phase-c1-seams.md) | The interfaces that let the knowledge side stand without the rest, introduced while the rest still exists: the caller, models, platform services, the stage runner, the answer service, the toolset |
| 03 | [Phase C2 — Models through Prism Gateway](03-phase-c2-models-through-gateway.md) | The resolver over the gateway, the host interfaces, the removal of the model gateway |
| 04 | [Phase C3 — The carve-out](04-phase-c3-carve-out.md) | The experience moves to Prism AI Studio; the run host, the sandbox and the adapters are deleted; the Access module replaces Identity |
| 05 | [Phase C4 — Templates, skills and functions](05-phase-c4-templates-skills-functions.md) | The template engine, ingestion templates with parity, functions, the skill library, extraction, compilation templates |
| 06 | [Phase C5 — Retrieval strategies and answers](06-phase-c5-retrieval-strategies-and-answers.md) | The strategy port, answers and citations as routes, corrective, the graph and communities, agentic through the host, evaluation |
| 07 | [Phase C6 — Access and the contract](07-phase-c6-access-and-contract.md) | The tenant as a string, callers and keys, access lists, the missing routes, lifecycle, the published API |
| 08 | [Phase C7 — Baseline and release](08-phase-c7-baseline-and-release.md) | One migration baseline, the index schema, deployment, the requirement suites, documents, the release |
| 09 | [Traceability matrix](09-traceability-matrix.md) | Requirement → work package → proving tests |
| — | [Implementation status](STATUS.md) | Where every work package stands, and the log of deviations |

## Phases

| Phase | Purpose | Work packages | Engineer-weeks | Needs from outside |
|---|---|---|---|---|
| C0 | A starting point that is verified, tagged and on the suite's versions | 8 | 5.5 | The owner's decision 1 |
| C1 | Seams: the knowledge side depends on interfaces, not on the modules that leave | 8 | 9 | — |
| C2 | Models through Prism Gateway | 3 | 2 | `GW`: Prism Gateway's packages in the local feed |
| C3 | The carve-out | 7 | 8.5 | `STU-T0`: the receiving projects in `products/Prism-Studio` |
| C4 | Templates, skills and functions, domain ontologies | 10 | 14 | — |
| C5 | Retrieval strategies and answers, RAG profiles | 10 | 13.5 | `AG-RAG`, for C5.7's acceptance only |
| C6 | Access and the contract | 6 | 6.5 | — |
| C7 | Baseline and release | 6 | 6 | — |
| **Total** | | **58** | **65** | |

Sizes are for one engineer who knows the code: S up to 3 days (0.5 week), M up to 1 week, L up to 2 weeks.

![The phases of the plan and the order between them](images/plan-phases.svg)

With three engineers the plan has two tracks after C3: templates then strategies (C4, C5), and access then the contract (C6). C0 to C3 are one track, because each package changes what the next one stands on.

| Milestone | After | Shows |
|---|---|---|
| **Verified start** | C0 | The platform builds and passes at a tag; parity fixtures are recorded from it; the solution is on .NET 11 |
| **Independent knowledge** | C1 | No knowledge module references a module that leaves. Nothing has left yet |
| **A backend** | C3 | Nine modules; no agent framework; every model from Prism Gateway; ingestion and retrieval behave as before |
| **Templated** | C4 | A team writes and tries an ingestion and an extraction template with a skill, and pins them, with no code |
| **Four forms of RAG** | C5 | One request, four strategies, measured against each other |
| **Release** | C7 | The release criteria of the requirements, section 12 |

## How this plan relates to the change document

The [change document](../../../../design/design-changes/prism-rag-changes.md), section 10, lists 37 packages in phases K0 to K7 and estimates 41.5 weeks. This plan refines it against the code, and differs in three ways.

| Difference | Why |
|---|---|
| **Seams come first (phase C1).** The change document moves code out in K1 and replaces the ingestion engine in K3 | The Ingestion module uses the canvas and the run service in nine files. The canvas cannot leave while ingestion compiles pipelines with it. So the stage runner, and the other interfaces the knowledge side needs, are introduced while everything still exists, and each is proven against the code it replaces before that code goes |
| **58 packages and 65 weeks** in place of 37 and 41.5 | The change document's packages were sized before the code was read file by file. Added here: a verified start and recorded parity fixtures (C0.1, C0.3), the seams (C1.1 to C1.3), the tenant's change of type across 115 files (C6.1), and the requirement suites of the release (C7.4). Nothing was added to the product's scope in draft 0.1. On 2026-12-26 the owner added domain ontologies and RAG profiles: C4.10 and C5.10 |
| **Work package identifiers are `C`p.n** | The platform's own plan uses `WP-p.n`, and the change document `K`p.n. Each package here names the `K` package it carries out |

| Change document | This plan |
|---|---|
| K0.1 to K0.4 | C0.2, C0.6, C0.7, C0.8; and C0.1, C0.3, C0.4, C0.5, which are new |
| K1.1 to K1.6 | C1.1, C1.3, C1.6 to C1.8 (the seams), then C3.1 to C3.7 |
| K2.1 to K2.3 | C1.2, C2.1 to C2.3 |
| K3.1, K3.2 | C1.4, C3.6 |
| K4.1 to K4.7 | C4.1 to C4.9 |
| K5.1 to K5.7 | C1.5, C1.6, C5.1 to C5.9 |
| K6.1 to K6.4 | C6.1 to C6.6 |
| K7.1 to K7.4 | C7.1 to C7.6 |

## Rules of the plan

1. **Green after every package.** `./build.ps1 verify` and `./build.ps1 test-unit` pass at the end of each work package, on the branch. A package that cannot end green is split.
2. **Seam, switch, remove.** Code that the knowledge side depends on and that leaves is replaced in three steps, in three different packages at least: an interface is introduced with the old code behind it; callers are switched to the interface; the old code is moved or deleted.
3. **Move in a commit of its own.** Code that goes to Prism AI Studio is moved with `git mv` in a commit that changes nothing else, so that its history follows it. Renaming namespaces is the next commit, in Studio's plan.
4. **Delete only against a fixture.** Code whose behaviour must survive is deleted only when a parity test, recorded from it in C0.3, passes on its replacement.
5. **New code is written test first**, with the tests named in the package, as the platform's own plan requires.
6. **One migration for each change until C7.1.** Every package that changes the schema adds an ordinary migration, so that a development database follows the branch. C7.1 replaces them all with the baseline.
7. **The platform's rules still apply** to work in `products/Prism-RAG`: its `CLAUDE.md`, the gates of its build, British English in its documents, and the rule that the reference implementation is never named.

## How to execute a work package

Commands are run from `products/Prism-RAG/Prism-RAG`. Document 00, section 5, lists them.

| Step | Action | Command |
|---|---|---|
| 1 | Confirm that everything under **Depends on** is merged, and that an outside prerequisite it names has arrived. Set the package to *In progress* in [STATUS.md](STATUS.md) | — |
| 2 | Where the package has a parity fixture: run the parity suite before changing anything, to see it pass on the old code | `./build.ps1 test-parity` → green |
| 3 | Write the tests listed under **Tests**, each as a failing test | `./build.ps1 test-unit -Project <test project>` → red |
| 4 | Make the change listed under **Code**. For a move or a deletion: the move first, in its own commit; then what the move breaks | → green |
| 5 | Run the tiers named under **Verify** | `./build.ps1 <targets>` |
| 6 | Run the checks that guard the whole solution, and the architecture tests of the target | `./build.ps1 verify`; `./build.ps1 arch` |
| 7 | Update the package's row in [STATUS.md](STATUS.md) with the commit as evidence. Log any deviation, and correct the plan or the design in the same change | `./build.ps1 status` |
| 8 | Merge to the branch of the plan (document 00, section 4) | — |

A package is **done** when its own "Done when" holds, the gates of document 00, section 6, hold for the projects it touched, and no test was deleted or skipped that the package did not name.

## Work package format

```
### C p.n — Title
Requirements · From (the change document's package) · Depends on · Size
Starts from   the existing files the package reads, changes, moves or deletes
Code          what is created or changed, with the names the low-level design gives
Tests         test project → test class → cases
Verify        build targets to run
Done when     observable conditions
```

Type, table, route and setting names are the low-level design's and are normative. Paths are relative to `products/Prism-RAG/Prism-RAG/src` unless they start with `tests/` or `build/`.
