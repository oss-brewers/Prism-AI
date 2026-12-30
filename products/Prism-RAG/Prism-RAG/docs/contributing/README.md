# Contributing to Prism-RAG

**Level:** Beginner → Advanced · **Status:** Available now — the build, the quality gates, the pipeline and the work-package process of the context-layer plan are in use

## In short

This section is for people who change Prism-RAG itself: its code, its tests, its design or these guides. Prism-RAG is changed from a written plan, one work package at a time, with the tests written first and every check automated, so contributing mostly means picking up a work package, following its definition, and keeping the plan and its status file in step with what you build. If you want to add a provider without changing the core, [Extending](../extending/README.md) is the better starting point.

## Who this is for

| You want to | Start with |
|---|---|
| Build and run the tests on your machine | [Building and testing](building-and-testing.md) |
| Find your way around the repository | [Repository layout](repository-layout.md) |
| Understand what fails the build and why | [Quality gates](quality-gates.md) |
| Pick up or finish a work package | [Specifications and work packages](specifications-and-work-packages.md) |
| Write code that fits | [Coding conventions](coding-conventions.md) |
| Translate the problem titles, or add a language | [Adding a language](adding-a-language.md) |
| Write or fix a documentation page | [Writing docs](writing-docs.md) |

## The workflow at a glance

1. Take a work package whose dependencies are done; set it to *In progress* in [`STATUS.md`](../../../design/implementation/STATUS.md).
2. Write its tests first, failing; then the code, until they pass.
3. Run the tiers the package names, then `./build.ps1 verify` and `./build.ps1 arch`.
4. When the work differs from the plan or the design, add a row to the deviations log and correct the plan or the design in the same change.
5. Set the row to *Done* with the commit as evidence. Name the work package in the commit subject. Never force-push.
6. Keep `STATUS.md` current while working, not only at the end.

## Where the project stands

The context-layer plan has eight phases, and all are done (2026-12-30): Prism-RAG builds as nine modules with no agent framework, every model comes from Prism Gateway, templates, skills, functions and ontologies configure ingestion and retrieval, four strategies drive one retrieval pipeline, access is by the identity provider's subjects and groups, and the API is published under `/rag/v1`; phase C7 added one migration baseline, the index schema on every provider, the deployment assets, the requirement suites, these documents and the preparation of release 1.0. Nothing is released: the release itself, publishing the packages and the images, waits on the owner. `STATUS.md` says where each package stands, and the [phase records](../../../design/implementation/records) which tiers ran at each phase's end.

## Pages

| Page | What it covers |
|---|---|
| [Repository layout](repository-layout.md) | The monorepo, the product folder and the solution; every project and what it is for |
| [Building and testing](building-and-testing.md) | Prerequisites, every build target, test tiers and traits, single tests, coverage, mutation, the pipeline, pitfalls |
| [Quality gates](quality-gates.md) | Analyzers, banned APIs, architecture and target rules, baselines, coverage, mutation, scans, parity, evaluation, definition of done |
| [Specifications and work packages](specifications-and-work-packages.md) | The design set, the phases C0 to C7, the status file, how to execute a work package |
| [Coding conventions](coding-conventions.md) | Module structure, results and errors, ids and time, endpoints, tenancy, logging, the TypeScript client |
| [Adding a language](adding-a-language.md) | The localised problem titles |
| [Writing docs](writing-docs.md) | The conventions of these guides, generated pages, link checking |

## Related

- [Run it locally](../getting-started/run-locally.md) · [Architecture](../architecture/README.md) · [Extending](../extending/README.md) · [Operating](../operate/README.md)
- [Implementation plan](../../../design/implementation/README.md) · [Design set](../../../design/README.md)
