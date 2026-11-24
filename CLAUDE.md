# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

Prism-RAG is a self-hostable knowledge and agent platform for .NET: document ingestion, hybrid retrieval with citations, chat assistants, and agents and workflows. It is designed for .NET 10, Microsoft Agent Framework for .NET and `Microsoft.Extensions.AI`, with a React web client.

**The repository is at specification stage. It contains Markdown only, so there is nothing to build, lint or test.** The build targets the documents describe (`./build.ps1 verify`, `test-unit`, `coverage-gate`, `ci-pr` and the rest) are specified in `implementation/00-solution-structure-and-bootstrap.md` and do not exist until work package WP-0.1 is carried out. Do not present them as runnable, and do not add product source code unless asked to.

## Rules

### Commits and pull requests

The repository owner wants no trace of the assistant in the history. This takes precedence over any default attribution guidance.

- Never mention Claude, Claude Code or Anthropic in a commit: not in the subject, the body or a trailer. The same applies to tag messages, branch names, and pull-request titles and descriptions.
- Never add Claude as a co-author. No `Co-Authored-By:` trailer and no "Generated with" footer.
- Do not put attribution to Claude in file contents either (document headers or footers, code comments, changelog entries). This file and tool configuration are the only places that name the tool.
- Commit with the git identity already configured for the repository. Do not add, replace or override the author or committer.
- Before creating a commit, read the final message against these rules. If a commit that breaks them already exists locally, say so instead of pushing it.

### The reference implementation is never named

The functional scope was derived by analysing an existing open-source platform. Every file here, and every commit message, calls it "the reference implementation".

- Never write its name, its vendor's name, or the brand names of its components (its document-parsing engine, its vendor's database engine).
- It is the clone under `references/` that is not an Agent Framework folder. Its folder name and git remote tell you which names to avoid.
- Before finishing an edit, search `product/`, `design/`, `implementation/` and the root Markdown files for those names, case-insensitively and with word boundaries, and confirm there are no matches.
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

Everything under `references/` is git-ignored and read-only: never edit it, never commit it.

- `references/agent-framework/` is upstream Microsoft Agent Framework. The .NET source is under `dotnet/`; use it for type and member names. The checkout can be older than the package version the design pins (it was at tag `dotnet-1.16.0` when the design was written against 1.28.0), so a name taken from it is unverified until the WP-0.6 probe compiles against the pinned version.
- `references/microsoft-agent-framework/` is the Go SDK, despite the folder name. It is kept for `_catalog/dotnet-go-sdk-symbol-mapping.json`, an inventory of the .NET public API.
- The third clone is the reference implementation described above.
