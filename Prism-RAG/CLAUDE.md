# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

Prism-RAG is a self-hostable knowledge and agent platform for .NET: document ingestion, hybrid retrieval with citations, chat assistants, and agents and workflows. It is designed for .NET 10, Microsoft Agent Framework for .NET and `Microsoft.Extensions.AI`, with a React web client.

**Implementation started on 2026-11-24.** The specifications sit at the repository root (`product/`, `design/`, `implementation/`); the code sits in `Prism-RAG/`, which is the solution root. Paths in the implementation plan are relative to `Prism-RAG/`. The plan is executed one work package at a time, and `implementation/STATUS.md` records where each one stands.

## Commands

Run from `Prism-RAG/`. `./build.ps1` with no arguments lists every target and marks the ones that do not exist yet; a target arrives with the work package named beside it, so do not present a missing one as runnable.

```powershell
./build.ps1 restore                       # locked-mode NuGet restore, npm ci, local tools (slow: clean npm install)
./build.ps1 restore -Update               # after changing a package version: rewrites the lock files
./build.ps1 verify                        # format, lint, build -warnaserror, tracker check, dependency check
./build.ps1 test-unit                     # .NET unit tests with coverage, then the web tests
./build.ps1 test-unit -Project PrismRag.SharedKernel.Tests
./build.ps1 format -Fix                   # dotnet format and Prettier
./build.ps1 status                        # regenerate the summary of implementation/STATUS.md
./build.ps1 notices                       # regenerate THIRD-PARTY-NOTICES.md after a package change
./build.ps1 test-build                    # Pester tests of the build scripts (tests/build)
./build.ps1 coverage; ./build.ps1 coverage-gate   # after test-unit: merge reports, apply thresholds
./build.ps1 scan                          # vulnerabilities, licences, secrets
./build.ps1 provenance                    # text in common with the reference clone; build/provenance.json holds the reviewed matches
./build.ps1 mutation -Project PrismRag.SharedKernel
./build.ps1 ci-pr                         # everything the pipeline runs (includes the slow clean npm install)
```

Every push to `master` runs `ci-pr` on a Linux runner (`.github/workflows/ci.yml`). After pushing, check it: `gh run list --repo oss-brewers/Prism-RAG --workflow ci.yml --limit 1`, then `gh run view <id> --log-failed` if it failed. Things that pass on Windows and fail there: dot-files are hidden to the item cmdlets (read them through .NET), paths are case-sensitive, and the AOT-compatible projects must not have a lock file.

A single .NET test: `dotnet test --project tests/<Project>/<Project>.csproj --filter-method "*Name*"`. A single web test: `npx vitest run src/app/HomePage.test.tsx` from `src/Web/prismrag-web`.

Things that are easy to get wrong:

- Call `npm.cmd`, not `npm`, from PowerShell scripts on Windows when passing arguments as an array. `npm.ps1` re-reads the calling line and breaks.
- Test projects reference `xunit.v3.mtp-v2` and run on Microsoft.Testing.Platform (`global.json` selects it). Filters are `--filter-trait`, `--filter-class`, `--filter-method`, not `--filter`.
- Every test assembly carries `Category=Unit` at assembly level. A project that holds another tier must clear `DefaultTestCategory` and set traits per class.
- Analyzers run in `All` mode with warnings as errors. A suppression goes in `.editorconfig` with a one-line reason, never in a `#pragma` without one.
- TypeScript is 6.0.3, not 7: the TypeScript 7 package has no JavaScript compiler API, which `typescript-eslint` and `openapi-typescript` need. ESLint is 10.15.0. Two peer ranges are overridden in the root `package.json` (`eslint-plugin-jsx-a11y` for ESLint, `openapi-typescript` for TypeScript); when upgrading either, re-run the seeded-violation and type-generation checks described in `implementation/STATUS.md`.
- Never cancel an installer that is waiting on a Windows elevation prompt. Doing that on 2026-11-24 left the machine without Node.js when the prompt was approved later.

## Executing a work package

The repository owner decided on 2026-11-24 that code changes go straight to `master`: no work-package branches and no pull requests unless a review is asked for.

1. Work on `master`. Set the work package to *In progress* in `implementation/STATUS.md`. Write the listed tests first, then the code.
2. When the work differs from the plan, add a row to the deviations log in `STATUS.md` and correct the plan document in the same commit.
3. Before committing: `./build.ps1 verify` and `./build.ps1 test-unit` green, and the record in `STATUS.md` written. Name the work package in the commit subject.
4. Set the row to *Done* with the commit as evidence, commit and push `master`, as the GitHub account the repository owner named for this repository. Never force-push.
5. Keep `STATUS.md` current while working, not only at the end: the owner asks for it mid-task.

## Rules

### Commits and pull requests

The repository owner wants no trace of the assistant in the history. This takes precedence over any default attribution guidance.

- Never mention Claude, Claude Code or Anthropic in a commit: not in the subject, the body or a trailer. The same applies to tag messages, branch names, and pull-request titles and descriptions.
- Never add Claude as a co-author. No `Co-Authored-By:` trailer and no "Generated with" footer.
- Do not put attribution to Claude in file contents either (document headers or footers, code comments, changelog entries). No tracked file names the tool, `.gitignore` included.
- This file and everything under `.claude/` are local only. They are excluded through `.git/info/exclude`, which is never committed. Never add them to the index, and never add an ignore rule for them to `.gitignore`. On a fresh clone, add `CLAUDE.md` and `.claude/` to `.git/info/exclude` before the first `git add`.
- Commit with the git identity already configured for the repository. Do not add, replace or override the author or committer.
- Before creating a commit, read the final message against these rules. If a commit that breaks them already exists locally, say so instead of pushing it.

### The reference implementation is never named

The functional scope was derived by analysing an existing open-source platform. Every file here, and every commit message, calls it "the reference implementation".

- Never write its name, its vendor's name, or the brand names of its components (its document-parsing engine, its vendor's database engine).
- It is the clone under `c:\Work\Prism-Suite\references\` (`../references/` from the repository root) whose git remote belongs neither to Microsoft nor to the owner's organisation (`oss-brewers`). Its folder name and git remote tell you which names to avoid.
- Before finishing an edit, search `product/`, `design/`, `implementation/`, `Prism-RAG/` (outside `node_modules`, `bin` and `obj`) and the root Markdown files for those names, case-insensitively and with word boundaries, and confirm there are no matches.
- Use it for behaviour only. Section 3 of `implementation/12-traceability-matrix.md` maps each Prism-RAG area to the corresponding area of the reference. Never copy its code.

### Keep the three folders consistent

| Folder | Says | Identifiers |
|---|---|---|
| `product/` | What the product does and how well | `FR-<AREA>-nnn`, `NFR-<CATEGORY>-nnn`, priorities P0–P3 mapped to releases R1–R5 |
| `design/` | How it is built and why | `ADR-nnn` (all in `09-architecture-decision-records.md`), `TCK-…` conformance kits |
| `implementation/` | Build order, with the code, tests and coverage for each step | `WP-p.n` work packages, one file per phase |

- A change in behaviour normally touches all three: the requirement, the design section that satisfies it, the work package that delivers it, and its row in `implementation/12-traceability-matrix.md`. A requirement without a delivering work package and at least one named test is not considered planned.
- Record a significant decision as an ADR. To reverse one, rewrite its ADR and keep the old choice under the rejected alternatives (ADR-016, the React web client, is the example).
- Identifiers are stable. Never renumber. A retired requirement keeps its number and is marked *Withdrawn*.
- Names are normative. That covers projects and namespaces (`PrismRag.*`), npm packages (`@prismrag/client`, `prismrag-web`), the `prismrag` CLI, configuration keys (`PrismRag:…`), environment variables (`PRISMRAG_…`) and every type or member named in a contract sketch or work package. A rename must change every occurrence in all three folders.
- Pinned package versions live in section 10 of `design/01-architecture-overview.md` and section 4 of `implementation/00-solution-structure-and-bootstrap.md`. Change them there.
- The documents are written in British English.

## Checking an edit

Relative links between the documents are the main thing that breaks. This prints nothing when every link resolves:

```powershell
$md = @(Get-ChildItem product, design, implementation -Recurse -Filter *.md) + @(Get-ChildItem -Filter *.md)
foreach ($f in $md) {
  foreach ($m in [regex]::Matches((Get-Content -Raw $f.FullName), '\]\((?!https?:|mailto:|#)([^)#\s]+)')) {
    if (-not (Test-Path (Join-Path $f.DirectoryName $m.Groups[1].Value))) { "$($f.Name): $($m.Groups[1].Value)" }
  }
}
```

## The designed system in brief

`design/README.md` lists the ten decisions that shape everything; read it before changing the design.

- A modular monolith of twelve modules. Each is two projects, `PrismRag.<Module>` (internal) and `PrismRag.<Module>.Contracts`, and modules reference one another only through contracts.
- One build runs as role-selectable hosts: `PrismRag.Api`, `PrismRag.Worker`, and a supervised `PrismRag.ParserHost` child process for native code.
- Every external dependency is a port with plugin implementations and a conformance kit that each implementation must pass.
- Agents, ingestion pipelines and canvas workflows all compile to Agent Framework workflows with durable checkpoints. The design builds no agent or graph engine of its own.
- PostgreSQL is the only mandatory dependency: relational store, default search store (`pgvector` plus full text) and default queue.

## Reference clones

The reference clones sit outside this repository, in `c:\Work\Prism-Suite\references\` (`../references/` from the repository root). They are read-only: never edit them, never commit them. Until the workspace moved into `c:\Work\Prism-Suite` (done by 2026-12-22) they lived in a git-ignored `references/` folder inside the repository, and older documents and records may still use that path.

- `../references/agent-framework/` is upstream Microsoft Agent Framework. The .NET source is under `dotnet/`; use it for type and member names. The checkout can be older than the package version the design pins (it was at tag `dotnet-1.16.0` when the design was written against 1.28.0), so a name taken from it is unverified until the WP-0.6 probe compiles against the pinned version.
- `../references/microsoft-agent-framework/` is the Go SDK, despite the folder name. It is kept for `_catalog/dotnet-go-sdk-symbol-mapping.json`, an inventory of the .NET public API.
- `c:\Work\Prism-Suite\Prism-Flowline\` (`../Prism-Flowline/`) is another project of the repository owner (`oss-brewers/Prism-Flowline`), first cloned under `references/` on 2026-11-24 and now a working copy beside this repository, not under `references\`. Do not change it from Prism-RAG work unless the owner asks. It is a durable workflow host built on Agent Framework workflows (.NET 9, Agent Framework 1.16.0 when cloned; MIT). On 2026-11-25 the owner asked whether Prism-RAG could use it; the answer given was "yes, as nodes that call Prism-RAG now, and as the run host beneath `IWorkflowRunService` only after a fit probe". The owner then asked for drafts, written the same day: ADR-028 (accepted by the owner the same day), the `IWorkflowHost` port (design 03 §7.7, design 04 §6.7), FR-EXT-009 and FR-EXT-010, and WP-3.14 (probe, waits for the owner to move Flowline to .NET 10 and the pinned Agent Framework version), WP-3.15 (port, in-memory host, `TCK-WORKFLOWHOST`) and WP-6.18 (the Flowline host with PostgreSQL stores; the owner moved it from Phase 8 to Phase 6, so release R3). It is not the reference implementation, and its name is not one to avoid.
- The remaining clone in `../references/` is the reference implementation described above.
