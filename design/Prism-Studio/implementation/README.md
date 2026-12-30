# Prism AI Studio — Implementation Plan

**Status:** Draft 0.1 · **Date:** 2026-12-24 · **Builds:** version 1.0 · **Requirements:** draft 0.1 · **Design:** draft 0.1

This folder is the executable plan for building Prism AI Studio. It turns the [requirements](../product/requirements/system-requirements.md), the [architecture](../architecture/prism-studio-architecture.md), the [design](../design/README.md) and the [low-level technical design](../low-level-design/README.md) into work packages that an engineer, or a coding agent, can take one at a time without taking a design decision. Where the plan and the design disagree, the design holds, and the disagreement is logged in [STATUS.md](STATUS.md) and corrected.

It contains no product source code. The code is in `products/Prism-Studio`. When the plan was written (2026-12-24) that folder did not exist and nothing had started; on 2026-12-30 all 96 work packages are done, the milestone *Release* is not reached, and nothing is released: version 1.0.0 in the sources and the repository's tag `v1.0.0` name the version being prepared ([STATUS.md](STATUS.md)).

Studio's first version has two origins, and the plan is built around that fact.

| Origin | What | When it is available |
|---|---|---|
| **New** | The contracts, the published-artefact store, the planes, the runtime pack's agent path, the app runner and its event projection, the compilers, publication, workspaces' provisioning, policy, the context plane | From the start |
| **Moved from Prism-RAG** | The web client, the canvas library and the node pack, the modules Agents, Conversations, Channels and Identity, parts of Platform | When Prism-RAG's plan reaches its carve-out: its work packages C3.1 to C3.5, after about 17 weeks of its own work |

So the plan builds from the run-time end backwards. The hand-over between design time and run time is a plan in JSON (ADR-S04), which can be written by hand. Phases T1 to T3 make a hand-written agent plan run as an app, with nothing moved. The moved code then arrives into a product whose run-time half already works, and is adapted to it.

## Documents

| # | Document | Content |
|---|---|---|
| 00 | [Solution structure and bootstrap](00-solution-structure-and-bootstrap.md) | The repository layout, every project, the commands, the gates, how moved code is received, what arrives from outside |
| 01 | [Phase T0 — Foundations](01-phase-t0-foundations.md) | The solution, the pipeline, the architecture rules, the building blocks, the host that composes the components, the receiving projects |
| 02 | [Phase T1 — Contracts, store and planes](02-phase-t1-contracts-store-and-planes.md) | The abstractions, canonical JSON, the artefact store, the workspace scope, identity on a call, the three planes in process |
| 03 | [Phase T2 — The runtime pack: agents](03-phase-t2-runtime-pack-agents.md) | The agent plan and its builder, the agent source, tool sources, guardrails, delegates and pinned names |
| 04 | [Phase T3 — Apps: runs and streams](04-phase-t3-apps-runs-and-streams.md) | Apps, sessions and run links, the runner, the event projection, streams, the API app |
| 05 | [Phase T4 — Identity and workspaces](05-phase-t4-identity-and-workspaces.md) | The moved Identity module, workspaces, permissions, policy, provisioning, projection, keys and tokens, audit |
| 06 | [Phase T5 — The canvas and design](06-phase-t5-canvas-and-design.md) | The moved canvas library and web client, document 2.0, the catalogue, references, validation, drafts, the editor for four kinds |
| 07 | [Phase T6 — Compilers and publication](07-phase-t6-compilers-and-publication.md) | The agent, team and flow compilers, resolution, the publication, releases, test publications |
| 08 | [Phase T7 — Flows at run time](08-phase-t7-flows-at-run-time.md) | The moved node pack, the flow plan's builder and the workflow source, composite nodes, gates, teams |
| 09 | [Phase T8 — The catalogue](09-phase-t8-catalogue.md) | Models and the playground, tools, MCP servers, skills, guardrails, sandboxes, prompts, secrets |
| 10 | [Phase T9 — Apps: delivery](10-phase-t9-apps-delivery.md) | The chat app, live versions, schedules and webhooks, the OpenAI form, channels |
| 11 | [Phase T10 — Context layers](11-phase-t10-context-layers.md) | The context plane, the context canvas and compiler, activation, knowledge on agents, citations, the search app |
| 12 | [Phase T11 — Operate and evaluate](12-phase-t11-operate-and-evaluate.md) | Runs and the overlay, the inbox, usage, audit, health, evaluation, privacy |
| 13 | [Phase T12 — Release](13-phase-t12-release.md) | Packages and the command line, the gallery, the HTTP bindings, deployment, the requirement suites, documents, the release |
| 15 | [Phase T13 — The web client](15-phase-t13-web-client.md) | Studio's own client, every screen end to end against the API and a mock server for routes not yet served (owner's decision of 2026-12-25; replaces T5.7, T5.8, T8.6 and T10.7) |
| 14 | [Traceability matrix](14-traceability-matrix.md) | Requirement → work package → proving tests (generated) |
| — | [Implementation status](STATUS.md) | Where every work package stands, and the log of deviations |

## Phases

| Phase | Purpose | Work packages | Engineer-weeks | Needs from outside |
|---|---|---|---|---|
| T0 | A solution that builds, with its gates, its building blocks, and a host that composes the three mandatory components | 6 | 5 | `GW`, `PW`, `AG` |
| T1 | The contracts and the hand-over store; Studio can call each component as a principal | 7 | 6.5 | — |
| T2 | An agent plan becomes a governed agent in Prism-Agents | 7 | 6.5 | — |
| T3 | A published agent is served as an app, with events and approvals | 6 | 6.5 | — |
| T4 | People, workspaces, roles, policy; a workspace is a tenant everywhere | 8 | 10 | `RAG-C3.4`, `RAG-C3.5` |
| T5 | The canvas: four kinds drawn, validated and saved | 6 | 7 | `RAG-C3.2` |
| T6 | A drawing becomes published plans | 6 | 7 | — |
| T7 | Flows and teams run on Prism AI Workflow | 7 | 9 | `RAG-C3.2`, `RAG-C3.3` |
| T8 | What a workspace sets up for its designs | 5 | 5 | `RAG-C3.3` |
| T9 | Chat, schedules, webhooks, the OpenAI form, channels | 6 | 7 | `RAG-C3.3` |
| T10 | Context layers | 6 | 8 | `RAG-CTX`, `AG-RAG` |
| T11 | Operate and evaluate | 6 | 7 | — |
| T12 | Release | 7 | 9 | — |
| T13 | The web client, Studio's own, every screen end to end | 13 | 19 | — |
| **Total** | | **96** | **112.5** | |

Sizes are for one engineer who knows the moved code: S up to 3 days (0.5 week), M up to 1 week, L up to 2 weeks.

![The phases of the plan and the order between them](images/plan-phases.svg)

Three tracks can run at once: the run-time track (T1, T2, T3, then T7), the design track (T5, T6), and the workspace track (T4, T8). T0 to T3 need nothing from Prism-RAG and can start on the day Prism-RAG's plan starts.

| Milestone | After | Shows |
|---|---|---|
| **A hand-published agent** | T3 | An agent plan written as a JSON file is put in the store, served as an API app, runs in Prism-Agents on Prism AI Workflow through Prism Gateway, parks for an approval, survives a restart and completes. No moved code and no Prism-RAG |
| **A drawn agent** | T6, with T4 | The same agent is drawn on the canvas by a signed-in builder, validated, checked against the workspace's policy, and published |
| **A solution without a context layer** | T9 | An agent and a flow with a team, designed, published, used in a chat app, with an approval in the inbox, and Prism-RAG not installed. The owner's decision S2, demonstrated |
| **A solution with one** | T10 | The agent has knowledge and cites its sources; an extraction template is drawn and tried on a sample |
| **Release** | T12 | The release criteria of the requirements, section 12 |

## How this plan relates to design document 11

[Design 11](../design/11-traceability-and-plan.md), section 3, sketched ten phases and 64 engineer-weeks. This plan refines it against the low-level design and the code that moves.

| Difference | Why |
|---|---|
| **Thirteen phases, ordered from the run-time end** | The sketch began with identity and the canvas, both of which are moved code that arrives late. Starting from the plan format lets a third of the product be built and proven before anything moves |
| **87 packages and 101.5 weeks** in place of 64 weeks | Added by the low-level design: the building blocks Studio needs of its own (T0.6), identity on a call and the role map (T1.5), pinned names (T2.6), the run follower and stream resumption (T3.4), projection and the workspace saga (T4.5, T4.6), validator parity in the client (T13.5), the effect ledger and composite nodes (T7), and the requirement suites of the release (T12.5). Nothing was added to the product's scope |
| **A fork, not a move, for the building blocks** | Prism-RAG keeps its shared kernel and infrastructure. The moved modules depend on them. Studio therefore takes a copy of the kernel and of the parts of the infrastructure it needs, at Prism-RAG's fixed-point tag, and owns it from then on (T0.6) |

| Design 11's phase | This plan |
|---|---|
| T0 Foundations | T0 |
| T1 Identity and workspaces | T1.4, T1.5 (the scope and the callers), T4 |
| T2 The canvas | T5 |
| T3 Compile and run | T1.3, T2, T6, T7 |
| T4 The catalogue | T8 |
| T5 Apps | T3, T9 |
| T6 Teams | T6.3, T7.7 |
| T7 Context layers | T10 |
| T8 Operate and evaluate | T11 |
| T9 Release | T12 |

## Not built in version 1.0

Three requirements of priority Could have no work package. Each is left room for, and none is needed by a release criterion.

| Requirement | What is left for it |
|---|---|
| STU-CNV-10 | A reusable block of nodes. Copy and paste between canvases (T5.8) covers the need in 1.0. The document format keeps unknown properties, so a block can be added without a new schema version |
| STU-ORC-7 | A planning manager for a group of agents. The team canvas's `settings.pattern` is an open list, and a new pattern is one more branch of the team compiler (T6.3) |
| STU-PUB-11 | Agent-to-Agent and AG-UI. The app kinds `a2a` and `agui` are reserved and refused (T9.5). An app kind over Prism-Agents' adapters is one more caller of the app runner |

## Rules of the plan

1. **Green after every package.** `./build.ps1 verify` and `./build.ps1 test-unit` pass at the end of each work package.
2. **Tests first**, for new code, with the test classes the package names.
3. **A move is received, not rewritten.** Moved code arrives by `git mv` in a commit of Prism-RAG's plan. The first commit here renames namespaces and nothing else. The moved tests are then made to pass with the fewest changes, and each change of behaviour is logged (STU-ORG-2).
4. **Nothing of a component is reached except through a plane or a source.** The architecture tests of T0.3 hold it from the first package.
5. **Every interim measure names its condition.** Code that stands in for something a component lacks carries the identifier of its condition (`STU-DEP-n`) in a comment and in [STATUS.md](STATUS.md), section 4.
6. **Without context, always.** From T1.7 on, the pipeline runs every suite with the context plane absent. A package that adds a use of Prism-RAG adds it behind the plane.

## How to execute a work package

Commands are run from `products/Prism-Studio`. Document 00, section 4, lists them.

| Step | Action | Command |
|---|---|---|
| 1 | Confirm that everything under **Depends on** is merged and that an outside prerequisite it names has arrived. Set the package to *In progress* in [STATUS.md](STATUS.md) | — |
| 2 | For a package that receives moved code: rename namespaces in a commit of its own, and run the moved tests to see what fails | `./build.ps1 test-unit -Project <moved test project>` |
| 3 | Write the tests listed under **Tests**, each as a failing test | → red |
| 4 | Write or adapt the code listed under **Code** until the tests pass | → green |
| 5 | Run the tiers named under **Verify** | `./build.ps1 <targets>` |
| 6 | Run the checks that guard the whole solution | `./build.ps1 verify`; `./build.ps1 arch`; `./build.ps1 test-without-context` |
| 7 | Update the package's row in [STATUS.md](STATUS.md) with the commit as evidence. Log any deviation and correct the plan or the design in the same change. Regenerate the matrix | `./build.ps1 status` |
| 8 | Open a pull request from a branch of the work package. Its pipeline must be green before it is merged | — |

A package is **done** when its own "Done when" holds and the gates of document 00, section 5, hold for the projects it touched.

## Work package format

```
### T p.n — Title
Requirements · Design (the low-level document it implements) · Depends on · Size
Starts from   moved code it receives, or "New"
Code          project → types and members, with the names the low-level design gives
Tests         test project → test class → cases
Verify        build targets to run
Done when     observable conditions
```

Type, table, route and setting names are the low-level design's and are normative. Where the low-level design gives no name (a test class, a model feature such as `studio.chat.title`, an outbound event such as `studio.run.failed`), the plan's name is used, and the package that introduces it adds it to the design in the same change. Paths are relative to `products/Prism-Studio`. The phase documents are the source of the plan: `tools/prism-studio-plan.py` reads them, checks headers, dependencies and totals, and generates the matrix.
