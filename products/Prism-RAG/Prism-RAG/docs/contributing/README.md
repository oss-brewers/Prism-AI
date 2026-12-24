# Contributing to Prism-RAG

**Level:** Beginner → Advanced · **Status:** Available now — the build, the quality gates, the pipeline and the work-package process are in use

## In short

This section is for people who change Prism-RAG itself: its code, its tests, its specifications or this documentation. Prism-RAG is built from a written plan, one work package at a time, with the tests written first and every check automated, so contributing mostly means picking up a work package, following its definition, and keeping the plan and the tracker in step with what you build. If you want to add a provider or a tool without changing the core, [Extending](../extending/README.md) is the better starting point.

## Who this is for

| You want to | Start with |
|---|---|
| Build and run the tests on your machine | [Building and testing](building-and-testing.md) |
| Find your way around the repository | [Repository layout](repository-layout.md) |
| Understand what fails the build and why | [Quality gates](quality-gates.md) |
| Pick up or finish a work package | [Specifications and work packages](specifications-and-work-packages.md) |
| Write code that fits | [Coding conventions](coding-conventions.md) |
| Translate the interface, or add a language | [Adding a language](adding-a-language.md) |
| Write or fix a documentation page | [Writing docs](writing-docs.md) |

## The workflow at a glance

```mermaid
flowchart LR
    A["Pick a work package<br/>dependencies done"] --> B["STATUS.md:<br/>In progress"]
    B --> C["Write the listed tests<br/>red"]
    C --> D["Write the code<br/>green"]
    D --> E["verify + test-unit<br/>+ named tiers + coverage-gate"]
    E --> F["Record in STATUS.md;<br/>deviations logged,<br/>plan corrected"]
    F --> G["Commit to master,<br/>WP named in subject"]
    G --> H["Push; check the<br/>ci workflow"]
```

1. Work on `master`; there are no work-package branches and no pull requests unless a review is asked for.
2. Set the work package to *In progress* in `implementation/STATUS.md`. Write its tests first, then the code.
3. When the work differs from the plan, add a row to the deviations log and correct the plan document in the same commit.
4. Before committing: `./build.ps1 verify` and `./build.ps1 test-unit` green, and the record in `STATUS.md` written. Name the work package in the commit subject.
5. Set the row to *Done* with the commit as evidence, commit and push. Never force-push. Check that the `ci` workflow is green.
6. Keep `STATUS.md` current while working, not only at the end.

## Where the project stands

Implementation started on 2026-11-24. Phase 0 (foundations) is done or in review, and Phase 1 (platform core: persistence, tenancy, identity, authorization, outbox, job queue, blob and secret stores, API conventions, clients, CLI and web shell) is complete and awaiting review. Nothing from Phase 2 (the model gateway) onwards exists in code yet. The tracker is [`implementation/STATUS.md`](../../../implementation/STATUS.md); a summary is in [Current status](../current-status.md).

## Pages

| Page | What it covers | Status |
|---|---|---|
| [Repository layout](repository-layout.md) | The repository and solution layout; every project and what it is for, and which exist | Partly available |
| [Building and testing](building-and-testing.md) | Prerequisites, every build target, test tiers and traits, single tests, coverage, mutation, pitfalls | Available now |
| [Quality gates](quality-gates.md) | Analyzers, banned APIs, architecture tests, baselines, coverage, mutation, scans, pipelines, definition of done | Partly available |
| [Specifications and work packages](specifications-and-work-packages.md) | How `product/`, `design/` and `implementation/` relate; how to execute a work package | Available now |
| [Coding conventions](coding-conventions.md) | Module structure, results and errors, ids and time, endpoints, tenancy, logging, web client rules | Available now |
| [Writing docs](writing-docs.md) | The conventions of this wiki, reserved paths, link checking | Available now |

## Related

- [Run it locally](../getting-started/run-locally.md) · [Architecture](../architecture/README.md) · [Extending](../extending/README.md) · [Operating](../operate/README.md)
- [Implementation plan](../../../implementation/README.md) · [Design](../../../design/README.md) · [Product specification](../../../product/README.md)
