# Specifications and work packages

**Level:** Beginner → Advanced · **Status:** Available now — the three specification folders, the tracker `implementation/STATUS.md` with its generated summary and checks, and the deviations log are in use

## In short

Prism-RAG is built from a written plan. `product/` says what the product does and how well, `design/` says how it is built and why, and `implementation/` says in which order it is built, as numbered work packages with the code, tests and coverage each must deliver. `implementation/STATUS.md` records where every work package stands. A contribution normally *is* a work package, or part of one: you write its tests first, then the code, keep the tracker current, and record any difference from the plan in the same commit that makes it.

## The three folders

```mermaid
flowchart LR
    P["product/<br/>FR-… NFR-…<br/>priority P0–P3"] -->|"satisfied by"| D["design/<br/>sections, ADR-nnn,<br/>TCK-… kits"]
    D -->|"delivered by"| I["implementation/<br/>WP-p.n<br/>tests, coverage"]
    I -->|"recorded in"| S["STATUS.md<br/>rows, records,<br/>deviations log"]
    P -.->|"traced in"| T["12-traceability-matrix.md<br/>requirement → WP → tests"]
    I -.-> T
```

| Folder | Says | Identifiers |
|---|---|---|
| [`product/`](../../../product/README.md) | What the product does and how well: vision, functional and non-functional requirements, journeys, API surface, roadmap | `FR-<AREA>-nnn`, `NFR-<CATEGORY>-nnn`; priorities P0 to P3 |
| [`design/`](../../../design/README.md) | How it is built and why: architecture, data, plugins, AI runtime, ingestion, retrieval, API and security, front end, decisions, test strategy | Numbered sections; `ADR-nnn` (all in document 09); conformance kits `TCK-…` |
| [`implementation/`](../../../implementation/README.md) | Build order: one document per phase, each work package with its code, tests, coverage and "Done when" | `WP-p.n` (phase, number) |

### Priorities and releases

| Priority | Meaning | Release |
|---|---|---|
| P0 | Required for the first usable product (MVP) | R1 |
| P1 | Required for general availability | R2–R3 |
| P2 | Planned fast-follow after GA | R4 |
| P3 | Optional; built when a customer need is confirmed | Unscheduled |

Phases map to releases: Phases 0 to 4 make R1, Phase 5 makes R2, Phases 6 and 9 make R3 (GA), Phases 7 and 8 make R4, and Phase 10 makes R5 ([implementation/README.md](../../../implementation/README.md)).

### Decisions

A significant decision is an ADR in [design document 09](../../../design/09-architecture-decision-records.md) (ADR-001 to ADR-028 today). To reverse one, rewrite the ADR and keep the old choice under its rejected alternatives; ADR-016 (the React web client) is the example.

### Conformance kits

Every port has a conformance kit, `TCK-<PORT>`, an abstract test suite in `tests/PrismRag.Conformance` that every implementation must pass ([design document 03, section 10](../../../design/03-plugin-architecture.md)). See [Extending: conformance kits](../extending/conformance-kits.md).

### The traceability matrix

[`implementation/12-traceability-matrix.md`](../../../implementation/12-traceability-matrix.md) maps every requirement to the work package that delivers it and the named tests that prove it. **A requirement without a delivering work package and at least one named test is not considered planned.** Section 3 of the matrix maps each Prism-RAG area to the corresponding area of the reference implementation, the existing open-source platform whose functional scope was analysed; it is used for behaviour only, its code is never copied, and the reference implementation is never named in this repository.

## Keeping the three consistent

- **A change in behaviour normally touches all three:** the requirement, the design section that satisfies it, the work package that delivers it, and its row in the traceability matrix.
- **Identifiers are stable.** Never renumber a requirement, ADR or work package. A retired requirement keeps its number and is marked *Withdrawn*.
- **Names are normative.** Project and namespace names (`PrismRag.*`), npm packages (`@prismrag/client`, `prismrag-web`), the `prismrag` CLI, configuration keys (`PrismRag:…`), environment variables (`PRISMRAG_…`), and every type or member named in a contract sketch or work package. A rename changes every occurrence in all three folders.
- **Pinned package versions** live in [design document 01, section 10](../../../design/01-architecture-overview.md) and [implementation document 00, section 4](../../../implementation/00-solution-structure-and-bootstrap.md). Change them there.
- **British English** throughout.
- **Relative links** must resolve; see [Writing docs](writing-docs.md) for the check.

## The tracker: `implementation/STATUS.md`

| Status | Meaning |
|---|---|
| Not started | No work yet |
| In progress | Work has started; the "Done when" list does not hold yet |
| In review | Every listed check has passed and the work waits for a review. Used only when a review is asked for |
| Done | Committed to `master`; "Done when" and the general definition of done hold |
| Blocked | Cannot proceed; the reason is in the record |

Rules the tracker enforces:

1. Edit only the **Status**, **Started**, **Completed** and **Evidence** cells of a row. The summary and the rest of the tables are regenerated from the phase files by `./build.ps1 status`.
2. Dates are `yyyy-MM-dd`. Evidence names the commit and the checks that passed, and contains no `|`.
3. A work package cannot be in progress, in review or done while one it depends on is not started or blocked, and cannot be done before its dependencies are done.
4. A difference from the plan gets a row in the **deviations and decisions log**, and the plan document is corrected in the same commit.
5. `./build.ps1 status -Check` fails when the file is stale or breaks a rule; it runs in `verify`.

Each started work package also has a **record**: what was delivered and where, how it was verified, what was found on the way, and what is still open. Keep it current *while* working, not only at the end.

## Executing a work package

Work goes straight to `master`: no work-package branches and no pull requests unless a review is asked for (then a branch named `wp-<p>-<n>-<slug>`).

| Step | Action | Command |
|---|---|---|
| 1 | Check that the dependencies are done; set the work package to *In progress* in `STATUS.md` | — |
| 2 | Write the listed test classes, every listed case as a failing test | `./build.ps1 test-unit -Project <test project>` → red |
| 3 | Write the listed types until the tests pass | → green |
| 4 | Refactor; add the cases you discovered | → green |
| 5 | Run the tiers the work package names under **Verify** | `./build.ps1 <targets>` |
| 6 | Check coverage of the affected projects | `./build.ps1 coverage-gate -Projects <projects>` |
| 7 | Run the solution-wide checks | `./build.ps1 verify` |
| 8 | Update the traceability matrix, the documentation, and the row and record in `STATUS.md`; log any deviation and correct the plan | `./build.ps1 status` |
| 9 | Commit to `master` and push | — |

Before committing, `./build.ps1 verify` and `./build.ps1 test-unit` must be green and the record in `STATUS.md` written. Name the work package in the commit subject, for example `WP-1.11: add the API conventions and the Platform module`. Commit with the git identity already configured for the repository. Then set the row to *Done* with the commit as evidence, commit and push.

**Never force-push.** After pushing, check that the `ci` workflow is green (`gh run list --workflow ci.yml --limit 1`); a failure there is fixed with a new commit, as the WP-1.3 and WP-1.10 records show.

A work package is done when its own "Done when" holds and the general definition of done holds ([Quality gates](quality-gates.md)).

## Reading a work package

```text
### WP-p.n — Title
Requirements · Depends on · Size (S ≤ 3 days, M ≤ 1 week, L ≤ 2 weeks, XL ≤ 3 weeks for one engineer)
Code        project → types and members to create
Tests       test project → test class → cases (written first)
Coverage    thresholds for the projects touched
Verify      build targets to run
Done when   observable conditions
```

Type and member names in a work package are normative; private helpers and file organisation are left to you, within the [coding conventions](coding-conventions.md).

## Related

- [Contributing](README.md) · [Quality gates](quality-gates.md) · [Writing docs](writing-docs.md)
- [Current status](../current-status.md) · [Architecture: decisions](../architecture/decisions.md)
- [`implementation/README.md`](../../../implementation/README.md) · [`implementation/STATUS.md`](../../../implementation/STATUS.md) · [`product/README.md`](../../../product/README.md) · [`design/README.md`](../../../design/README.md)
