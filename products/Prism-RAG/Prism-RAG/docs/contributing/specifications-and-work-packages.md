# Specifications and work packages

**Level:** Beginner → Advanced · **Status:** Available now — the design set in `products/Prism-RAG/design`, the plan of phases C0 to C7 and its status file are in use

## In short

Prism-RAG is built from a written plan. Its design set, in `products/Prism-RAG/design`, says what the product does (the requirements), how it is built and why (the architecture, eleven design documents and eleven low-level documents), and in which order it is changed (the implementation plan: 58 work packages in eight phases, C0 to C7). [`STATUS.md`](../../../design/implementation/STATUS.md) records where every work package stands and logs every deviation. A contribution normally *is* a work package, or part of one: you write its tests first, then the code, keep the status current, and record any difference from the plan in the same change that makes it.

## The design set

| Part | Says | Identifiers |
|---|---|---|
| [Requirements](../../../design/product/requirements/system-requirements.md) | What the product does, for whom, how well, and what it needs of the other components | `RAG-<AREA>-n` (for example `RAG-PERF-1`, `RAG-ONT`, `RAG-PRF`) |
| [Architecture](../../../design/architecture/prism-rag-architecture.md) | The system view: modules, the two pipelines, deployment, trust, seams | Seams `S2`, `S5`, `S10`, `S14` of the suite |
| [Design](../../../design/design/README.md) | What the product is made of and why, in eleven documents | Decision records `ADR-R…` in document 10; conformance kits `TCK-…` |
| [Low-level design](../../../design/low-level-design/README.md) | What to implement from: contracts, the database schema, the index, the algorithms, the wire formats | `L01` to `L11`; template validation codes `TPL-nnn` |
| [Implementation plan](../../../design/implementation/README.md) | How the existing code becomes the design: each work package with the files it starts from, its code, its tests, its checks and when it is done | `C<phase>.<n>` (for example `C5.3`); each names the package of the change document it carries out (`K<phase>.<n>`) |

The design set is the authority. Where the plan and the design disagree, the design holds, and the disagreement is logged in `STATUS.md` and corrected. Type, table, route and setting names of the low-level design are normative.

Above it sit the suite's documents at the root of the monorepo: the [suite architecture](../../../../../design/architecture/prism-suite-architecture.md), the [change document for Prism-RAG](../../../../../design/design-changes/prism-rag-changes.md) (what left, what was added) and the [simplification plan](../../../../../design/design-changes/prism-suite-simplification-plan.md).

### The platform's documents

Prism-RAG was carved from a platform whose own requirements (`FR-…`, `NFR-…`), design (`ADR-001` to `ADR-028`) and plan (131 work packages `WP-p.n`, releases R1 to R5) lived in `products/Prism-RAG/docs`. They were removed on 2026-12-26; they remain at the git tag `prism-rag-platform-fixed-point`, and the design set names the document at that tag where it still rests on one (the parsers and chunkers, the retrieval pipeline's steps and ranking, the plugin model). Older code comments and records still cite `WP-…` and `FR-…` numbers: they refer to those documents.

### Phases

| Phase | Purpose |
|---|---|
| C0 | A verified starting point: the fixed-point tag, parity fixtures, the pipeline, .NET 11, the suite's names, PostgreSQL alone |
| C1 | Seams: the knowledge side depends on interfaces, not on the modules that leave |
| C2 | Models through Prism Gateway |
| C3 | The carve-out: the experience moves to Prism AI Studio; the run host, the sandbox and the adapters are deleted; the Access module replaces identity |
| C4 | Templates, skills, functions, extraction and domain ontologies |
| C5 | Retrieval strategies, answers and citations, and RAG profiles |
| C6 | Access by subjects and groups, and the published contract under `/rag/v1` |
| C7 | One migration baseline, the index schema on every provider, the deployment assets, the requirement suites, the documents, the release |

### Decisions

A significant decision is a record in [design 10](../../../design/design/10-architecture-decision-records.md) (`ADR-R…`). To reverse one, rewrite the record and keep the old choice under its rejected alternatives.

### Conformance kits

Each port that varies between providers has a kit, `TCK-<PORT>`, an abstract test suite in `tests/PrismRag.Conformance` that every implementation must pass. See [Extending: conformance kits](../extending/conformance-kits.md).

### The traceability matrix

[`09-traceability-matrix.md`](../../../design/implementation/09-traceability-matrix.md) maps every requirement to the work package that delivers it and the tests that prove it. `tools/prism-rag-plan.py` at the root of the monorepo checks the plan and regenerates the matrix; the pipeline runs it with `--check`.

## Keeping the set consistent

- **A change in behaviour normally touches the requirement, the design section, the low-level design and the work package**, and the row of the traceability matrix.
- **Identifiers are stable.** Never renumber a requirement, a decision or a work package. A retired requirement keeps its number and is marked *Withdrawn*.
- **Names are normative.** Projects and namespaces (`PrismRag.*`), packages (`PrismAI.RAG.*`, `@prismrag/client`), the `prism-rag` tool, configuration keys (`Prism:Rag:…`), environment variables (`PRISM_RAG_…`), routes (`/rag/v1/…`), and every type or member the low-level design names. A rename changes every occurrence.
- **The reference implementation is never named.** The functional scope of the platform was derived by analysing an existing open-source platform; every file and commit calls it "the reference implementation", it is used for behaviour only, and its code is never copied (`./build.ps1 provenance` checks text in common).
- **British English** throughout.
- **Relative links** must resolve; see [Writing docs](writing-docs.md) for the check.

## The status file

| Status | Meaning |
|---|---|
| Not started | No work yet |
| In progress | Work has started; the "Done when" list does not hold yet |
| In review | Every listed check has passed and the work waits for a review |
| Done | Committed on the plan's branch; "Done when" holds, and the commit is named as evidence |

`STATUS.md` also holds what must arrive from outside (Prism Gateway's packages, Prism AI Studio's receiving projects, Prism-Agents' connection package), the open items carried from one package to a later one, and the **deviations log**: every difference between what was built and what the plan or the design says, with the date, the package and what was corrected. `./build.ps1 status` regenerates its summary, and `status -Check` (part of `verify`) fails when it is stale. The records of each phase's end, with the tiers run and their results, are in [`records/`](../../../design/implementation/records).

## Executing a work package

The plan's own steps are in its [README](../../../design/implementation/README.md#how-to-execute-a-work-package). In short:

1. Confirm that everything under **Depends on** is done and that an outside prerequisite it names has arrived. Set the package to *In progress*.
2. Where the package has a parity fixture, run `./build.ps1 test-parity` before changing anything, to see it pass on the old code.
3. Write the tests listed under **Tests**, each failing first.
4. Make the change listed under **Code**. A move to another component is a `git mv` in a commit of its own; a deletion happens only against a parity fixture or a kit.
5. Run the tiers named under **Verify**, then `./build.ps1 verify` and `./build.ps1 arch`.
6. Update the package's row with the commit as evidence; log any deviation and correct the plan or the design in the same change.

The work is committed on the monorepo's branch `prism-studio/implementation`, beside Prism AI Studio's (a deviation of 2026-12-26 from the plan's own branch `prism-rag/context-layer`); milestones are merged to `master` at the owner's decision. A commit subject names the work package, as `Prism-RAG C5.3: …`. The repository owner's rules on attribution in commits apply.

## Reading a work package

```text
### C p.n — Title
Requirements · From (the change document's package) · Depends on · Size
Starts from   the existing files the package reads, changes, moves or deletes
Code          what is created or changed, with the names the low-level design gives
Tests         test project → test class → cases
Verify        build targets to run
Done when     observable conditions
```

Paths are relative to `products/Prism-RAG/Prism-RAG/src` unless they start with `tests/` or `build/`. Sizes: S up to 3 days, M up to a week, L up to two weeks.

## Related

- [Building and testing](building-and-testing.md) · [Quality gates](quality-gates.md) · [Writing docs](writing-docs.md)
- [Implementation plan](../../../design/implementation/README.md) · [Status](../../../design/implementation/STATUS.md) · [Design set](../../../design/README.md)
