# Prism-Agents — Implementation Plan

**Status:** Draft 0.1 · **Date:** 2026-12-23 · **Builds:** version 1.0 · **Requirements:** draft 0.9 (revised 2026-12-23: NFR-MNT-3) · **Design:** draft 0.1

This folder is the low-level, executable plan for building Prism-Agents. It turns the [requirements](../product/requirements/system-requirements.md), the [architecture](../architecture/prism-agents-architecture.md) and the [design](../design/README.md) into **work packages**. Each names the code to write (projects, types, members), the tests to write first (test classes and cases), the coverage it must reach, the commands that verify it, and the conditions under which it is done.

The plan contains no product source code. It is written so that an engineer, or a coding agent, can pick up any work package whose dependencies are complete and execute it without taking a design decision. Where the plan and the design disagree, the design holds, and the disagreement is logged in [STATUS.md](STATUS.md) and corrected here.

**Model access.** Model access is Prism Gateway's (decision D14 of the requirements, draft 0.8). The requirements and [design 05](../design/05-model-gateway.md) reflect that decision. Other design documents still describe a model gateway inside Prism-Agents in places: the package list and the extraction table of design 01, the usage store and its table in design 02, the model provider in the catalogue of design 03, the `Models` configuration section of design 11, and the suite name `TCK-MODEL` in designs 13 and 14. On that one subject this plan follows the requirements and design 05, and the plan is ahead of those documents until they are revised.

Phase 0 has started; [STATUS.md](STATUS.md) says where each work package stands. The behaviour probe in [`products/Prism-Agents/tests/Prism.Agents.FrameworkProbe`](../../../products/Prism-Agents/tests/Prism.Agents.FrameworkProbe/README.md) is the console program where the behaviours were first observed; work package 0.5 turned them into the tests of `products/Prism-Agents/tests/Prism.Agents.Probe`.

## Documents

| # | Document | Content |
|---|---|---|
| 00 | [Solution structure and bootstrap](00-solution-structure-and-bootstrap.md) | Repository layout, every project and its references, build files, bootstrap commands, build targets, coverage configuration, the pipeline |
| 01 | [Phase 0 — Foundations and proofs](01-phase-0-foundations.md) | Repository, pipeline and gates, abstractions, architecture rules, the framework probe, the probe on Prism AI Workflow, the first slice of the testing package, extraction spikes |
| 02 | [Phase 1 — The runtime, in process](02-phase-1-runtime.md) | Agent definition and versions, stores in memory, model access above Prism Gateway, the stepper and the step journal, admission, limits, the run-host port and the in-process host, events and results, hooks, the framework agent |
| 03 | [Phase 2 — Tools and guardrails](03-phase-2-tools-and-guardrails.md) | The tool model, the tool pipeline, results, the outbound guard, the MCP client, guardrails, built-in tools |
| 04 | [Phase 3 — Storage, tenancy and security](04-phase-3-storage-tenancy-and-security.md) | The PostgreSQL schema and stores, tenants and quotas, the isolation suite, authorisation, secrets, the audit trail, redaction and encryption, a tenant's life, the command-line tool |
| 05 | [Phase 4 — Durable runs and people](05-phase-4-durable-runs-and-approvals.md) | The Prism AI Workflow host, status and events, leases and shutdown, approvals and questions, a tenant's approval policy, durability tests, an agent as a workflow node |
| 06 | [Phase 5 — Context, memory and knowledge](06-phase-5-context-and-knowledge.md) | Sessions and history, context strategies, context providers, long-term memory, the Prism-RAG connection, sources and citations |
| 07 | [Phase 6 — Sandbox and files](07-phase-6-sandbox-and-files.md) | The sandbox port, the container and remote providers, the executor, the image, the code tool, the file store, the sandbox suites |
| 08 | [Phase 7 — Orchestration](08-phase-7-orchestration.md) | The tree of runs, delegation, handoff, workflows of agents |
| 09 | [Phase 8 — Observability, hosting and tooling](09-phase-8-observability-hosting-and-tooling.md) | Telemetry, health, reconstructing a step, the server package, the rest of the tool, record and replay, evaluation, declarative agents, samples, documentation |
| 10 | [Phase 9 — Release](10-phase-9-release.md) | Performance, the conformance matrix, upgrade and restore, the security review, parity with Prism-RAG, release engineering, the release check |
| 11 | [Traceability matrix](11-traceability-matrix.md) | Requirement → work package → proving tests |
| — | [Implementation status](STATUS.md) | Where every work package stands, and the log of deviations from this plan |

Two files are written by work packages: [`extraction-record.md`](extraction-record.md) in this folder (work package 0.8, completed by 9.5; written 2026-12-23, in review), and the product documentation under `products/Prism-Agents/docs` (work package 8.10), which does not exist yet.

## How to execute a work package

Every work package follows the same loop. The commands are defined in document 00, section 6, and are run from the solution root.

| Step | Action | Command |
|---|---|---|
| 1 | Confirm that everything under **Depends on** is merged, and that an external prerequisite it names has arrived. Set the work package to *In progress* in [STATUS.md](STATUS.md) | — |
| 2 | Create the test classes listed under **Tests**, with every listed case as a failing test | `./build.ps1 test-unit -Project <test project>` → red |
| 3 | Create the types listed under **Code**, and implement until the tests pass | → green |
| 4 | Refactor. Add the cases that implementing brought to light | → green |
| 5 | Run the tiers named under **Verify** | `./build.ps1 <targets>` |
| 6 | Check coverage for the projects touched | `./build.ps1 coverage-gate -Projects <projects>` |
| 7 | Run the checks that guard the whole solution | `./build.ps1 verify` |
| 8 | Update the traceability matrix, the documentation, and the work package's row in [STATUS.md](STATUS.md). Log any deviation from the plan there, and correct the plan or the design in the same change | `./build.ps1 status` |
| 9 | Open a pull request from a branch of the work package. Its pipeline must be green before it is merged | — |

A work package is **done** when its own "Done when" list holds *and* the definition of done in [`../design/13-test-strategy-and-quality-gates.md`](../design/13-test-strategy-and-quality-gates.md), section 14, holds.

## Work package format

```
### WP-p.n — Title
Requirements · Depends on · Size (S ≤ 3 days, M ≤ 1 week, L ≤ 2 weeks, XL ≤ 3 weeks, for one engineer)
Code        project → types and members to create
Tests       test project → test class → cases (written first)
Coverage    thresholds for the projects touched
Verify      build targets to run
Done when   observable conditions
```

Type and member names are normative: they are the design's. A test class that the [traceability matrix of the design](../design/14-requirements-traceability.md) names keeps that name. Private helpers, the arrangement of files within a folder and internal names are the implementer's, within the conventions of document 00.

## Phases and milestones

```mermaid
flowchart LR
    P0[Phase 0\nFoundations and proofs] --> P1[Phase 1\nThe runtime, in process]
    P1 --> P2[Phase 2\nTools and guardrails]
    P1 --> P3[Phase 3\nStorage, tenancy, security]
    P2 --> P4[Phase 4\nDurable runs and people]
    P3 --> P4
    P2 --> P5[Phase 5\nContext and knowledge]
    P3 --> P5
    P2 --> P6[Phase 6\nSandbox and files]
    P3 --> P6
    P2 --> P7[Phase 7\nOrchestration]
    P4 --> P8[Phase 8\nObservability, hosting, tooling]
    P5 --> P8
    P6 --> P8
    P7 --> P8
    P8 --> P9[Phase 9\nRelease]
    P9 --> R((Version 1.0))
```

| Milestone | Reached when | Demonstrates |
|---|---|---|
| **M0 — Three answers** | End of phase 0 | A pull request runs every gate. The framework behaves at Agent Framework 1.29 as the design assumes. Prism AI Workflow carries a tool-call approval, or the design has been changed. Each part to be extracted has been lifted out of Prism-RAG into an empty solution |
| **M1 — An agent runs** | End of phase 1 | An agent with a tool runs, streams, is cancelled, and reports why it ended, with no service but a model |
| **M2 — One pipeline** | End of phase 2 | Every tool call, whatever its origin, passes screening and execution, and a denial is a result that the model reads |
| **M3 — Tenant-safe at rest** | End of phase 3 | Two tenants share one database and neither can see the other. What happened is in a chain that can be verified |
| **M4 — Durable** | End of phase 4 | A run survives the loss of its process at any write, and waits for an approver without holding anything |
| **M5 — An agent knows** | End of phase 5 | An agent answers from a tenant's documents, as the user who asked, and says where each passage came from |
| **M6 — Hostile code** | End of phase 6 | Code that a model wrote runs with no network, no credentials and no host files, at an isolation level that the runtime reports |
| **M7 — Agents together** | End of phase 7 | Agents hand off and delegate under one budget |
| **M8 — Operable** | End of phase 8 | An operator can see, configure and run it. A developer can test and evaluate an agent |
| **M9 — Version 1.0** | End of phase 9 | Every release criterion of the requirements is checked by a script or a signed record |

Phases 2 and 3 can run side by side after phase 1. Phases 4 to 7 can run side by side after them, where there are people for it: each needs only the work packages that its own entry criteria name. Phase 7's last work package, agents in other processes, is after version 1.0.

## What must arrive from outside

Prism-Agents stands on three other components. The plan names what it needs of each, and the first work package that needs it.

| Name in the plan | What it is | Requirements | First needed by |
|---|---|---|---|
| `GW-1.0` | A released Prism Gateway: chat clients for the three providers, the catalogue, usage and cost with each response, and its testing package | GWY-1 to GWY-10 | WP-0.7, WP-1.4 |
| `RAG-1.0` | Prism-RAG 1.0 released: the code that is extracted, and its retrieval and memory routes with their .NET client. *Revised 2026-12-23:* WP-0.8 ran against Prism-RAG's current code by the owner's decision, and WP-9.5 re-checks the extracted parts at the release | PLT-11, CTX-12 | WP-0.8 (waived), WP-9.5, WP-5.5 |
| `PW-1.29` | Prism AI Workflow built on Agent Framework 1.29 | FLW-2 | WP-4.1 |
| `PW-PG` | Prism AI Workflow's PostgreSQL stores and messaging | FLW-1, FLW-3, FLW-7 | WP-4.12 |
| `PW-ERASE` | Erasure of an instance and of a tenant in Prism AI Workflow's stores | FLW-6 | WP-3.10, WP-4.12 |

`PW-ERASE` has no interim measure: until it arrives, deleting a session or a tenant cannot be completed under the Prism AI Workflow host, and version 1.0 cannot be released. Everything else in phase 4 can be built and tested first against Prism AI Workflow's in-memory stores, and its SQL Server stores where a test needs two instances.

## Indicative effort

Sizes in engineer-weeks, for engineers who know .NET, taking S as half a week, M as one, L as two and XL as three. They size the plan. They are not commitments, and they do not include the work in the other three components.

| Phase | Work packages | Engineer-weeks |
|---|---|---|
| 0 Foundations and proofs | 8 | 8 |
| 1 The runtime, in process | 13 | 18 |
| 2 Tools and guardrails | 10 | 12 |
| 3 Storage, tenancy and security | 11 | 16.5 |
| 4 Durable runs and people | 14 | 18.5 |
| 5 Context, memory and knowledge | 8 | 9.5 |
| 6 Sandbox and files | 10 | 13.5 |
| 7 Orchestration | 5 | 5.5 |
| 8 Observability, hosting and tooling | 11 | 14.5 |
| 9 Release | 7 | 8.5 |
| **Total** | **97** | **≈ 125** |

With a team of five, and phases 4 to 7 side by side, that is about eight months of calendar time, allowing for integration and review. About half of the work is new code and half is extraction: the design's reading of Prism-RAG's runtime found that the step journal, the run-host contract, guardrails, tenancy and the stores do not exist there ([design 01](../design/01-solution-structure-and-conventions.md), section 11).

## Staffing shape

| Stream | Phases | Skills |
|---|---|---|
| Runtime | 0, 1, 7 | `Microsoft.Extensions.AI`, Agent Framework, concurrency, the step journal |
| Tools and safety | 2, 6 | Tool calling, MCP, outbound network safety, container engines, sandboxing |
| Data and tenancy | 3 | PostgreSQL, row-level security, migrations, cryptography for the audit chain and content |
| Durable hosting | 4 | Prism AI Workflow, leases and checkpoints, failure testing |
| Knowledge | 5 | Prism-RAG's API, retrieval, citations |
| Operations and release | 8, 9 | OpenTelemetry, ASP.NET Core, release engineering, performance and security testing |
| Quality | Continuous | Test tooling, conformance suites, the pipeline |

## Rules that apply to every work package

1. **Tests first**, in the tier stated. No live model and no internet in the tiers of a pull request.
2. **The framework is used, not rebuilt.** A model is an `IChatClient` from Prism Gateway, a tool is an `AIFunction`, context comes from an `AIContextProvider`. A work package that finds itself writing a loop, a retry of a model call or a provider client has left the design.
3. **No adapter references from the core.** Only a host's composition root and tests name an adapter package. The architecture tests of WP-0.4 fail the build otherwise.
4. **Every new member of an extension point** comes with a case in its conformance suite and an implementation in memory.
5. **Every new table** with a `tenant_id` gets its four row-level policies in the same migration, and a case in the isolation suite.
6. **Every store call names the tenant.** No code reads a tenant from an ambient place.
7. **Every new option** is validated at start-up, with an error that names the key and the fix, and is documented by its comment.
8. **Every behaviour that depends on a model** has a test with the scripted model, and where the wording of a prompt matters, a test from a cassette.
9. **Every check fails closed.** A work package that adds a check adds the test in which the check throws and the test in which it times out.
10. **Every extraction proves parity first.** A part moved from Prism-RAG passes the kit it passed there before anything is added to it, and the work package records what was replaced.
11. **Every interim measure for a gap in another component is marked** in the code with the finding it compensates for, so that it can be found and removed when the gap is closed.
12. **Nothing a model reads becomes an instruction.** A work package that handles a tool result, a retrieved passage or a server's description delimits it as data and has a prompt-injection fixture for it.
