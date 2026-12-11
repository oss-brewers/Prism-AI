# Prism-RAG — Implementation Plan

**Status:** Draft v1.0 · **Date:** 2026-11-23

This folder is the low-level, executable plan for building Prism-RAG. It turns the product specification (`../product/`) and the design (`../design/`) into **work packages**: each names the code to write (projects, files, types, members), the tests to write first (test classes and cases), the coverage it must reach, the commands that verify it, and the conditions under which it is done.

The plan contains no product source code. It is written so that an engineer or a coding agent can pick up any work package whose dependencies are complete and execute it without further design decisions.

## Documents

| # | Document | Content |
|---|---|---|
| 00 | [Solution structure and bootstrap](00-solution-structure-and-bootstrap.md) | Repository layout, every project and its references, build files, bootstrap commands, build targets, CI definition, coverage tooling |
| 01 | [Phase 0 — Foundations](01-phase-0-foundations.md) | Repository, build and CI, shared kernel, contracts, plugin host, test toolkit, risk spikes |
| 02 | [Phase 1 — Platform core](02-phase-1-platform-core.md) | Persistence, tenancy, identity, authorization, outbox, job queue, blob store, API conventions |
| 03 | [Phase 2 — Model gateway](03-phase-2-model-gateway.md) | Provider catalogue, instances, model plugins, client pipeline, usage, settings UI |
| 04 | [Phase 3 — Knowledge and ingestion](04-phase-3-knowledge-and-ingestion.md) | Datasets, documents, upload, pipeline workflow, parsers, token chunker, embedding, search plugin, generations |
| 05 | [Phase 4 — Retrieval and chat](05-phase-4-retrieval-and-chat.md) | Retrieval pipeline, ranking, citations, assistants, streaming, OpenAI-compatible API, evaluation harness → **R1** |
| 06 | [Phase 5 — Document intelligence](06-phase-5-document-intelligence.md) | Parser host, layout-aware PDF, all parsers and templates, enrichment, chunk editor, second search store → **R2** |
| 07 | [Phase 6 — Agents and workflows](07-phase-6-agents-and-workflows.md) | Canvas format and compiler, run service, checkpoints, nodes, tools, MCP client, sandbox, triggers, canvas UI |
| 08 | [Phase 7 — Knowledge depth](08-phase-7-knowledge-depth.md) | Agentic retrieval, knowledge compilation, memory, search apps |
| 09 | [Phase 8 — Reach](09-phase-8-reach.md) | Connectors and sync, channels, MCP server, external retrieval API, outbound webhooks → **R4** (with Phase 7) |
| 10 | [Phase 9 — General availability](10-phase-9-general-availability.md) | Admin console, CLI, client libraries, scale profile, security, performance, accessibility, release → **R3** (with Phase 6) |
| 11 | [Phase 10 — Enterprise hardening](11-phase-10-enterprise-hardening.md) | Provisioning, fine-grained permissions, quotas, extra provider plugins, migration toolkit → **R5** |
| 12 | [Traceability matrix](12-traceability-matrix.md) | Requirement → work package → proving tests; reference behaviour map |
| 13 | [Docker Compose specification](13-docker-compose.md) | Compose files for development, the Minimal profile and the Standard profile with optional service profiles; environment variables, secrets, operations, security rules and tests |
| — | [Implementation status](STATUS.md) | Where every work package stands, a record per started work package, and the log of deviations from this plan |

## How to execute a work package

Every work package follows the same loop. The commands are defined in document 00, section 6, and are run from the solution root, `Prism-RAG/`.

| Step | Action | Command |
|---|---|---|
| 1 | Confirm the dependencies listed under **Depends on** are merged; set the work package to *In progress* in [STATUS.md](STATUS.md) | — |
| 2 | Create the test classes listed under **Tests** with every listed case as a failing test | `./build.ps1 test-unit -Project <test project>` → red |
| 3 | Create the types listed under **Code**, implementing until the tests pass | → green |
| 4 | Refactor; add cases discovered while implementing | → green |
| 5 | Run the tier(s) named in **Verify** | `./build.ps1 <targets>` |
| 6 | Check coverage for the affected projects | `./build.ps1 coverage-gate -Projects <projects>` |
| 7 | Run the checks that guard the whole solution | `./build.ps1 verify` (format, analyzers, architecture, contracts) |
| 8 | Update the traceability matrix rows, the documentation, and the work package's row and record in [STATUS.md](STATUS.md); log any deviation from the plan there and correct the plan | `./build.ps1 status` |
| 9 | Commit to `master` and push; the pipeline that runs on `master` must be green | — |

A work package is **done** when its own "Done when" list holds *and* the general definition of done in `../design/10-test-strategy-and-quality-gates.md`, section 11, holds.

## Work package format

```
### WP-p.n — Title
Requirements · Depends on · Size (S ≤ 3 days, M ≤ 1 week, L ≤ 2 weeks, XL ≤ 3 weeks for one engineer)
Code        project → types and members to create
Tests       test project → test class → cases (written first)
Coverage    thresholds for the projects touched
Verify      build targets to run
Done when   observable conditions
```

Type and member names are normative. Private helpers, file organisation within a folder and internal naming are left to the implementer, within the conventions of document 00.

## Phases, releases and milestones

```mermaid
flowchart LR
    P0[Phase 0\nFoundations] --> P1[Phase 1\nPlatform core]
    P1 --> P2[Phase 2\nModel gateway]
    P1 --> P3[Phase 3\nKnowledge & ingestion]
    P2 --> P3
    P3 --> P4[Phase 4\nRetrieval & chat]
    P4 --> R1((R1 scope))
    R1 --> P5[Phase 5\nDocument intelligence]
    P5 --> R2((R2 scope))
    R1 --> P6[Phase 6\nAgents & workflows]
    P6 --> P9[Phase 9\nGeneral availability]
    P5 --> P9
    P9 --> R3((Release 1.0\nR1 + R2 + R3 GA))
    P6 --> P7[Phase 7\nKnowledge depth]
    P5 --> P7
    P6 --> P8[Phase 8\nReach]
    P7 --> R4((R4))
    P8 --> R4
    R3 --> P10[Phase 10\nEnterprise]
    R4 --> P10
    P10 --> R5((R5))
```

| Milestone | Reached when | Demonstrates |
|---|---|---|
| **M0 — Walking skeleton** | End of Phase 0 | An empty host starts under the Aspire model; a pull request runs every gate; spikes have recorded outcomes |
| **M1 — Tenant-safe platform** | End of Phase 1 | Sign in, create workspace and API key; isolation suite green |
| **M2 — Models talk** | End of Phase 2 | A configured provider answers a chat and embedding request through the gateway with usage recorded |
| **M3 — Documents indexed** | End of Phase 3 | Upload → parse → chunk → embed → index with live progress and atomic re-parse |
| **M4 — R1 MVP scope** | End of Phase 4 | Journey J1: first cited answer; OpenAI-compatible API; evaluation gates on. An internal milestone: nothing is published |
| **M5 — R2 scope** | End of Phase 5 | Journey J2: hard documents parsed with layout analysis; all templates; second search store. An internal milestone: nothing is published |
| **M6 — Agents run** | End of Phase 6 | Journey J3: build, test, publish and embed an agent; durable runs |
| **M7 — Release 1.0 (R1, R2 and R3; GA)** | End of Phase 9 | Exit criteria E0 to E3 on one release commit: journeys J1 to J4, J7, J8; all non-functional targets; security and accessibility sign-off |
| **M8 — R4** | End of Phases 7 and 8 | Journeys J5, J6; compilation, memory, connectors, channels |
| **M9 — R5** | End of Phase 10 | Enterprise criteria |

On 2026-12-11 the repository owner decided that R1, R2 and R3 ship together as release 1.0 (product document 06, section 1): M4 and M5 stay as internal milestones and M7 is the first published release. `implementation/STATUS.md` records the release's criteria and preconditions.

Phases 5 and 6 can run in parallel after R1, as can Phases 7 and 8 after Phase 6. Provider-plugin work packages marked *parallel track* have no successors and can be scheduled whenever capacity allows.

## Indicative effort

Estimates in engineer-weeks for engineers experienced with .NET, assuming the tooling in document 00 and no change of scope. They size the plan; they are not commitments.

| Phase | Work packages | Engineer-weeks |
|---|---|---|
| 0 Foundations | 10 | 8 |
| 1 Platform core | 12 | 16 |
| 2 Model gateway | 9 | 11 |
| 3 Knowledge and ingestion | 15 | 23 |
| 4 Retrieval and chat | 12 | 17 |
| **R1 total** | **58** | **75** |
| 5 Document intelligence | 14 | 30 |
| 6 Agents and workflows | 18 | 45 |
| 9 General availability | 12 | 26 |
| **R2 + R3 increment** | **44** | **101** |
| 7 Knowledge depth | 11 | 32 |
| 8 Reach | 11 | 30 |
| **R4 increment** | **22** | **62** |
| 10 Enterprise hardening | 7 | 18 + per-plugin work |
| **Total to R5** | **131** | **≈ 256** |

With a team of eight, R1 is about ten weeks of calendar time, R3 about six months, R4 about nine months, allowing for integration and review overhead.

## Staffing shape

| Stream | Phases | Skills |
|---|---|---|
| Platform | 0, 1, 9, 10 | ASP.NET Core, EF Core, PostgreSQL, security, deployment |
| AI runtime | 2, 4, 6, 7 | `Microsoft.Extensions.AI`, Agent Framework, retrieval, evaluation |
| Document processing | 3, 5 | Parsing, ONNX inference, text analysis |
| Integrations | 8 and plugin tracks | Connectors, messaging platforms, provider SDKs |
| Web client | Slices in every phase from 1 | React, TypeScript, accessibility, front-end testing |
| Quality | Continuous | Test tooling, conformance kits, evaluation corpus, CI |

## Rules that apply to every work package

1. **Tests first**, in the tier stated; no live model or internet in the pull-request tiers.
2. **Stay inside module boundaries**: new cross-module access goes through a `*.Contracts` project.
3. **No plugin references from modules**; only hosts and tests reference plugins.
4. **Every new port member** comes with a conformance-kit case and an in-memory implementation.
5. **Every new endpoint** has: validator, authorization metadata, OpenAPI metadata, component tests for success and each error kind, and an entry in the authorization matrix.
6. **Every new table** with `workspace_id` gets a row-level-security policy in the same migration and a case in the isolation suite.
7. **Every new option** is validated at start-up and documented by XML comment.
8. **Every model-backed behaviour** has a scripted-model unit test and, where prompts matter, a cassette-backed test.
9. **Vertical slices**: a work package that adds user-visible behaviour includes its API and, where listed, its UI slice.
10. **Reference behaviour**: where a work package says "reference behaviour", consult the reference implementation's corresponding area (listed in document 12, section 3) to confirm expected behaviour, then implement to this plan's specification. Never copy code.
