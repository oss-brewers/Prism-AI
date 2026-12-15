# <img src="Prism-RAG/assets/icon.png" alt="" width="40" height="40" align="top"/> Prism-RAG

Prism-RAG is a self-hostable knowledge and agent platform for .NET organisations. It turns documents and connected data sources into a governed, searchable knowledge layer, and lets teams build grounded chat assistants, search experiences and multi-step AI agents on top of it. Answers cite the page and passage they came from, and every external dependency (models, search store, storage, queue, parsers, connectors, chat channels, code sandbox) is a plugin that can be swapped.

It is designed for .NET 10 on [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) and `Microsoft.Extensions.AI`, with a React web client.

## Status

**Built, not yet released.** The code of every planned work package is in [`Prism-RAG/`](Prism-RAG/), and release 1.0 waits for the checks and reviews its exit criteria ask for. [Implementation status](implementation/STATUS.md) shows where each of the 131 work packages stands, what has been verified, and where the build has had to differ from the plan.

| Folder | Answers | Start with |
|---|---|---|
| [`product/`](product/README.md) | What the product does, and how well it must do it | [Vision and scope](product/01-vision-and-scope.md) |
| [`design/`](design/README.md) | How it is built, and why | [Architecture overview](design/01-architecture-overview.md) |
| [`implementation/`](implementation/README.md) | What to build in which order, with the code, tests and coverage for each step | [Implementation plan](implementation/README.md), [status](implementation/STATUS.md) |
| [`Prism-RAG/`](Prism-RAG/) | The code: the .NET solution and the web workspaces | The section below |

## Building

The code needs the .NET SDK 10.0.400, Node.js 22.22.2 or later and PowerShell 7. Run the build from the `Prism-RAG/` folder:

```powershell
cd Prism-RAG
./build.ps1              # lists every target, and marks those that do not exist yet
./build.ps1 restore      # NuGet packages, npm packages and local tools, exactly as locked
./build.ps1 verify       # formatting, lint, build with warnings as errors, and the consistency checks
./build.ps1 test-unit    # .NET and web unit tests with coverage
```

Nothing is published yet, so running the product starts with building its images from this source. The [quick start](Prism-RAG/docs/quickstart.md) goes from there to the first cited answer in about 15 minutes.

## Where to start

| If you are | Read |
|---|---|
| Deciding what to build and when | [Vision and scope](product/01-vision-and-scope.md), then the [roadmap](product/06-roadmap-and-release-criteria.md), the [architecture overview](design/01-architecture-overview.md), the [decision records](design/09-architecture-decision-records.md) and the [implementation plan](implementation/README.md) |
| About to build it | The [implementation plan](implementation/README.md), [Solution structure and bootstrap](implementation/00-solution-structure-and-bootstrap.md) and [Phase 0](implementation/01-phase-0-foundations.md), with the [architecture overview](design/01-architecture-overview.md), the [plugin architecture](design/03-plugin-architecture.md) and the [test strategy](design/10-test-strategy-and-quality-gates.md) as background |
| Writing a plugin | The [plugin architecture](design/03-plugin-architecture.md), then the conformance kit for your port in the [test strategy](design/10-test-strategy-and-quality-gates.md) |
| Integrating through the API | [API and integration surface](product/05-api-and-integration-surface.md) |

## The design in brief

- **One codebase, several ways to run it.** A modular monolith of twelve modules with enforced boundaries, deployed as hosts whose roles are chosen by configuration: one container for a small installation, separate API and worker processes for a larger one.
- **No agent engine of our own.** Agents, ingestion pipelines and visual workflows all run on Microsoft Agent Framework, with durable checkpoints so that a run survives a restart or waits for a person.
- **Everything external is a plugin.** Each port has a contract, capability flags and a conformance test kit that every implementation must pass.
- **PostgreSQL is the only mandatory dependency.** It is the relational store, the default search store (`pgvector` plus full text) and the default queue. Specialised stores and brokers are plugins.
- **Document quality first.** Layout-aware PDF parsing, OCR and table recognition run in a supervised child process, and re-indexing a document is atomic, so readers never see a half-updated one.
- **The API is the product surface.** The web client uses only the public, versioned API. An OpenAI-compatible endpoint and a Model Context Protocol server sit beside it.
- **Quality is gated.** Coverage, mutation, conformance, architecture and retrieval-quality thresholds fail the build.

| Area | Choice |
|---|---|
| Runtime | .NET 10 (LTS), C# 14, ASP.NET Core minimal APIs |
| Agents and workflows | Microsoft Agent Framework for .NET 1.28, stable packages only in the core |
| Model access | `Microsoft.Extensions.AI` (`IChatClient`, `IEmbeddingGenerator`) |
| Data | PostgreSQL with `pgvector`, Entity Framework Core 10 |
| Orchestration and deployment | Aspire for local runs; Docker Compose for the Minimal and Standard profiles; generated Kubernetes assets for the Scale profile |
| Web client | React 19, TypeScript, Vite |
| Tests | xUnit v3, Testcontainers and Playwright for .NET; Vitest for the web client |

Pinned versions are in the [technology stack](design/01-architecture-overview.md#10-technology-stack). The reasoning behind each choice is in the [decision records](design/09-architecture-decision-records.md).

## Roadmap

| Release | Theme | Engineering phases |
|---|---|---|
| **R1 (MVP)** | Upload a document, ask a question, get a cited answer | 0–4 |
| **R2** | Document intelligence: layout-aware parsing, OCR, tables, every chunking template | 5 |
| **R3 (GA)** | Agents and workflows: visual canvas, tools, code sandbox, human-in-the-loop | 6, 9 |
| **R4** | Agentic retrieval, knowledge compilation, memory, connectors, chat channels | 7, 8 |
| **R5** | Enterprise hardening: provisioning, fine-grained permissions, quotas, migration toolkit | 10 |

R1, R2 and R3 ship together as release 1.0, the first published release; R4 and R5 follow.

The plan has 131 work packages, sized at roughly 256 engineer-weeks to R5. The figures size the plan; they are not commitments. Exit criteria for each release are in the [roadmap](product/06-roadmap-and-release-criteria.md), and phases and milestones are in the [implementation plan](implementation/README.md).

## How the plan is executed

Every work package names the code to write, the tests to write first, the coverage to reach and the commands that verify it. Each requirement is traced to the work package that delivers it and the tests that prove it in the [traceability matrix](implementation/12-traceability-matrix.md).

Identifiers are stable across the three folders:

| Prefix | Meaning | Defined in |
|---|---|---|
| `FR-…`, `NFR-…` | Functional and non-functional requirements | `product/` |
| `ADR-nnn` | Architecture decision | `design/09-architecture-decision-records.md` |
| `WP-p.n` | Work package *n* of phase *p* | `implementation/` |
| `TCK-…` | Conformance kit for a port | `design/03-plugin-architecture.md`, `design/10-test-strategy-and-quality-gates.md` |

## Repository layout

```
product/          product specification
design/           architecture and design
implementation/   implementation plan and status
Prism-RAG/        the code: solution, build scripts, src/, tests/
references/       local reference material; git-ignored (see below)
```

Paths in the implementation plan are relative to `Prism-RAG/`. The full layout is in [Solution structure and bootstrap](implementation/00-solution-structure-and-bootstrap.md#2-repository-layout).

## Reference material

`references/` holds local clones of the upstream source that the specifications were written against. It is listed in `.gitignore` and is never committed; clone what you need.

| Folder | Contents | Upstream |
|---|---|---|
| `references/agent-framework/` | Microsoft Agent Framework, .NET and Python source. The .NET side is what Prism-RAG builds on. | <https://github.com/microsoft/agent-framework> |
| `references/microsoft-agent-framework/` | Microsoft Agent Framework, Go SDK. Consulted only for its catalogue of the .NET public API. | <https://github.com/microsoft/agent-framework-go> |
| A third clone | The *reference implementation*: the open-source platform whose behaviour was analysed to derive the functional scope | Not named in this repository |

The framework clone is for reading API names. The version that counts is the package version the build pins, and work package WP-0.6 compiles a probe against it before any dependent work starts.

Two rules apply to the reference implementation:

1. **It is a behavioural reference only.** Consult it to confirm expected behaviour and defaults (the areas to look at are mapped in the [traceability matrix](implementation/12-traceability-matrix.md#3-reference-behaviour-map)), implement to these specifications, and never copy its code.
2. **It is not named.** Documents, code and commit messages in this repository call it "the reference implementation".

## Licence

[Apache License 2.0](LICENSE). All mandatory dependencies are required to be permissively licensed; copyleft or commercial dependencies are allowed only in optional plugins.
