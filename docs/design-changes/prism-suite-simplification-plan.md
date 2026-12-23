# Prism AI Suite: Simplification Plan

| | |
|---|---|
| Status | Draft 0.3. The owner took its three main decisions on 2026-12-22 (section 11). Nothing in it has been started. |
| Date | 2026-12-22 |
| Parent | [Strategic product architecture](../architecture/prism-suite-architecture.md) |

## 1. Purpose

The [suite architecture](../architecture/prism-suite-architecture.md) gives every concern one owner. This plan says what each product hands over, takes on or stops doing to get there, and in what order.

It was drawn from the three products' documents and from a count of their source files. The runtime code of Prism-RAG has not been reviewed for how cleanly it lifts out. Item AG-6 answers that before anything is moved.

Sizes are rough judgements of relative effort: small, medium or large. They are not estimates.

## 2. The duplication today

"Built" for Prism-RAG means that the code exists and has passed its checks. On 2026-12-22, 112 of its 131 work packages wait for review and 19 are done.

| Concern | Prism AI Workflow | Prism-RAG | Prism-Agents | Target |
|---|---|---|---|---|
| Durable run host | Built | Built: a host of its own on PostgreSQL | None, by decision | One: Prism AI Workflow |
| Approval store and rules | Built | Built: its own approval requests | None, by decision | One: Prism AI Workflow |
| Agent loop controls | — | Built | Specified | One: Prism-Agents |
| Model gateway | A model node with pricing and drift | Built | Specified | One policy pipeline in Prism-Agents, and a thin node in Prism AI Workflow |
| Tools and MCP client | — | Built | Specified | One: Prism-Agents |
| Code sandbox | — | Built: a port, two providers, an executor host | Specified, and required for 1.0 | One: Prism-Agents |
| Guardrails | — | Built | Specified | One: Prism-Agents |
| Outbound network guard | Built | Built | Specified | Two, held to the same test vectors |
| Audit trail | Built | Built: hash-chained, with export | Specified | One per deployment |
| Usage and cost records | Per model call | Built | Specified | One: Prism-Agents |
| Protocol adapters: A2A, AG-UI, declarative | — | Built | Specified | One: Prism-Agents |

Two things stand out. Durable run hosting is built twice. And every row marked "Specified" describes code that Prism-RAG already has, so Prism-Agents as specified would be a second implementation of most of it.

## 3. Rules

1. **Prism-RAG 1.0 ships as built.** No simplification touches it before release.
2. **Move code; do not rewrite it.** Where a concern is already built, its new owner inherits that code.
3. **Delete only after parity is proven.** The new owner passes the conformance kit of the product that hands over.
4. **Every product keeps working alone.**
5. **Prism AI Workflow moves first,** because both other products stand on it.

## 4. Prism AI Workflow

Prism AI Workflow grows a little so that the suite can shrink.

| # | Change | Why it simplifies the suite | Size |
|---|---|---|---|
| FL-1 | PostgreSQL stores, proven against the store contracts, as a package beside the SQL Server stores | The suite needs one database engine. Prism-RAG's Prism AI Workflow provider and the Prism AI Workflow host of Prism-Agents no longer need stores of their own | Large |
| FL-2 | A PostgreSQL messaging adapter for signals between instances and for live events | Redis and RabbitMQ become optional in every profile | Medium |
| FL-3 | Move to MAF 1.29 and join the release train | One MAF version in a process | Small, and repeated at every MAF move |
| FL-4 | Approvals for tool calls inside a step, and a rejection that is returned to the run as an answer | One approval queue for agents and workflows. Neither other product keeps an approval store | Medium, after a probe |
| FL-5 | Deletion of the records of an instance, and of a tenant, on request | One offboarding operation for the suite | Medium |
| FL-6 | Keep the model node thin: one call through `IChatClient`. Freeze its pricing and drift features, and offer an agent node from Prism-Agents for anything that needs governing | One place for model policy and cost | Small |
| FL-7 | Configuration keys under `Prism:Workflow:`, with today's keys kept as aliases for one major version | One key root across the suite | Small |
| FL-8 | The reference host keeps audit records in the configured database, not in a SQLite file | One database, one backup | Small |

**Does not apply:** the workflow document format, the event broker, the gates and the control plane. They are Prism AI Workflow's core, and nothing else in the suite duplicates them.

## 5. Prism-RAG

Prism-RAG keeps knowledge and the experience, and hands over the engine room.

| # | Change | Why it simplifies the suite | Size |
|---|---|---|---|
| RG-1 | Ship release 1.0 as built | Protects a release that has 112 work packages in review | None |
| RG-2 | **Decided.** Before 1.0, adopt the names of the suite contract where a change is still free: the metric and configuration prefixes, the tenant claim, the trace context on outgoing calls | A rename after release is a breaking change | Small |
| RG-3 | After 1.0, run assistants and canvas agents on Prism-Agents. The model gateway pipeline, tool governance, the MCP client, the guardrails and the agent factory move there | One agent runtime in the suite | Large |
| RG-4 | The sandbox port, its two providers and the executor host move to Prism-Agents. The administration screen stays | One sandbox, and one executor image to patch | Medium |
| RG-5 | **Decided.** Make Prism AI Workflow the default workflow host once FL-1 and FL-2 exist. Retire the built-in host after one release that offers both. A new decision record replaces ADR-028 | One durable host and one run console | Large |
| RG-6 | Approval nodes of the canvas compile to Prism AI Workflow gates. Prism-RAG's own approval records are removed | One approval queue | Medium |
| RG-7 | The hash-chained audit log becomes the audit store that Prism-Agents ships, and Prism-RAG writes platform events into it | One audit trail, and the code that is already built is the code that survives | Medium |
| RG-8 | The A2A, AG-UI and declarative adapters move to Prism-Agents. Prism-RAG maps their routes | One set of protocol adapters | Small |
| RG-9 | Rewrite the suite pages in `docs/Prism-AI` for three products | They describe two products, and still call the agent features designed | Small |

**Stays in Prism-RAG, because it is the product:** the provider instances of a workspace, default models, the playground, the tool catalogue and credential screens, the canvas compiler, and citations.

**Does not apply:** connectors, ingestion, document intelligence, retrieval, memory, compilation, the web client, channels and identity. Each has one owner already.

## 6. Prism-Agents

Prism-Agents is simplest if it is extracted and not written.

| # | Change | Why it simplifies the suite | Size |
|---|---|---|---|
| AG-1 | **Decided.** Build version 1.0 by extraction from Prism-RAG's runtime: the model gateway pipeline, tool governance, the MCP client, the sandbox and the audit chain. Its requirements become the acceptance criteria for the extracted code | Avoids a second implementation of code that already passes its checks | Large, and smaller than writing it |
| AG-2 | No durable host and no approval queue | Removes the part that is hardest to get right | Done: decision D11 |
| AG-3 | No retrieval of its own | One owner of knowledge | Done: decision D8 |
| AG-4 | No HTTP interface of its own for runs and approvals. Its server package maps Prism AI Workflow's | One interface for instances and approvals | Small |
| AG-5 | A node type that puts an agent into a workflow on Prism AI Workflow | A business workflow gets a governed agent without a second path to the model | Medium |
| AG-6 | First, a spike: lift the model gateway out of Prism-RAG into an empty solution, and list what it drags with it, such as the workspace context, the plugin host and Entity Framework | Shows whether extraction is as cheap as it looks | Small |

The requirement count does not fall: Prism-Agents keeps its 160 Must requirements. What falls is how many of them need new code.

## 7. The suite itself

| # | Change | Why it simplifies the suite | Size |
|---|---|---|---|
| SU-1 | Publish the suite contract as its own document, with a conformance kit: the tenant claim, the run identifier, trace context, telemetry names, the audit shape, the guard's test vectors and the health paths | Conventions that are tested stay true | Medium |
| SU-2 | A release train: one .NET version and one MAF version for each suite release, one shared probe, and a compatibility table | Ends version drift between products that share a process | Small to set up |
| SU-3 | One set of deployment assets for the three profiles, built on Prism-RAG's | One way to install | Medium |
| SU-4 | One dashboard and alert pack | One place to look | Small |
| SU-5 | One operator guide: install, upgrade, back up, scale, offboard a tenant, diagnose a run | One document for the person on call | Small |
| SU-6 | **Decided.** Consistent package names for the three products, under one prefix: `PrismAI.Workflow` (and `.Testing`, `.Stores.SqlServer`, `.Cache.Redis`, `.Messaging.RabbitMQ`), `PrismAI.Agents` and `PrismAI.RAG` (and `.Client`, `.Cli`, `.Plugins.Sdk`, and so on). Each package is titled "Prism AI Workflow", "Prism AI Agents" or "Prism AI RAG". Namespaces and projects keep their names. Nothing was published under the old IDs of Prism-RAG; Prism Flowline's `OssBrewers.Prism.Flowline.*` packages stay at 1.1.1 | Easier to find and to recognise | Small |

## 8. Order

![Order of the work: A, decide and name, first; B, Prism AI Workflow, and C, Prism-RAG 1.0, side by side; D, Prism-Agents 1.0, after both; E, Prism-RAG next release, after B and D; F, suite assets, last](../architecture/images/prism-suite-plan-order.svg)

*Figure 1. Order of the work. Box colours show which product each phase works on.*

| Phase | Items | Done when |
|---|---|---|
| A. Decide and name | The open decisions of section 11; SU-1 as a document; RG-2; AG-6; the probe for FL-4 | The ownership map is accepted, and the spike and the probe have reported |
| B. Prism AI Workflow | FL-1 to FL-5, FL-7 | Prism AI Workflow passes its store contracts and chaos tests on PostgreSQL alone, on MAF 1.29 |
| C. Prism-RAG 1.0 | RG-1 | Release 1.0 is published |
| D. Prism-Agents 1.0 | AG-1, AG-4, AG-5, RG-4, SU-2 | Prism-Agents meets its release criteria on the Prism AI Workflow host |
| E. Prism-RAG next release | RG-3, RG-5 to RG-9, FL-6, FL-8 | Prism-RAG passes its own suites on Prism-Agents and Prism AI Workflow, and the duplicates are deleted |
| F. Suite assets | SU-3 to SU-6, and the conformance kit of SU-1 | The Minimal profile runs all three products in one container |

Phases B and C do not depend on each other and can run side by side. Phase D starts from the code of Prism-RAG 1.0, which is why it follows C.

## 9. What is left when it is done

| Concern | Copies today | Copies after |
|---|---|---|
| Durable run hosts | 2 | 1 |
| Approval stores | 2 | 1 |
| Agent runtimes | 1 built and 1 planned | 1 |
| Model gateways | 2 built and 1 planned | 1, and a thin node in Prism AI Workflow |
| Code sandboxes | 1 built and 1 planned | 1 |
| Audit trails | 2 built and 1 planned | 1 per deployment |
| Outbound guards | 2 built and 1 planned | 2, held to the same vectors |
| Database engines a durable deployment may need | 2: PostgreSQL and SQL Server | 1: PostgreSQL |
| MAF versions in play | 2 | 1 |

## 10. What this plan leaves alone, and its risks

**Left alone**

- The three products stay three products, in three repositories.
- Prism AI Workflow's SQL Server, Redis and RabbitMQ adapters stay, as options.
- Licences do not change, apart from Prism AI Workflow's move from MIT to Apache-2.0 ([architecture](../architecture/prism-suite-architecture.md), section 12.2, decision 6).
- Nothing in Prism-RAG's knowledge side moves.

**Risks**

| Risk | Sign that it is happening | Response |
|---|---|---|
| The runtime does not lift out of Prism-RAG cleanly | The spike of AG-6 drags the workspace context and the plugin host with it | Extract in smaller pieces, starting with the sandbox and the model gateway. If that fails too, return to the owner with the option of writing those parts fresh |
| The approval change in Prism AI Workflow is larger than it looks | The probe for FL-4 shows that gates cannot reach inside a node | Run each gated tool call as its own node, and keep the Prism AI Workflow change for later |
| Prism-RAG 1.0 slips | Phase C runs long | Phase B is unaffected. Phase D waits, or starts from a tagged pre-release |
| Three products, one owner | Phases overlap | Hold the order of section 8, and do not start E before D is released |

## 11. Decisions

**Taken by the owner on 2026-12-22**

1. Prism-Agents is built by extraction from Prism-RAG's runtime (AG-1). The spike of AG-6 still runs first, to show how each part lifts out.
2. Prism-RAG adopts Prism AI Workflow as its default host after release 1.0 (RG-5).
3. The suite's names go into Prism-RAG before its release 1.0 (RG-2).

**Still open**

1. Do the PostgreSQL stores and the messaging adapter for Prism AI Workflow live in the Prism AI Workflow repository (FL-1, FL-2)?
2. Are Prism AI Workflow's own model features frozen (FL-6)?
