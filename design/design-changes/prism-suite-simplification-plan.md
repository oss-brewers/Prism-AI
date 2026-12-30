# Prism AI Suite: Simplification Plan

| | |
|---|---|
| Status | Draft 0.4. Revised for four components: model access is Prism Gateway's, and not Prism-Agents' (section 11, decision 4). On 2026-12-24 the items of Prism AI Workflow, Prism Gateway and Prism-Agents are built and not released, and Prism-RAG's wait for its release 1.0. *Revised 2026-12-30:* nothing of the suite is released, and Prism-RAG's change into the context layer is the owner's decision, taken before release and made in the code. Rule 1 is withdrawn and no Prism-RAG 1.0 ships as built: where a rule, an item, a phase or a decision speaks of that release, a note dated 2026-12-30 says what replaced it. The plan is still written for four components, and a state that carries no later date is that of 2026-12-24 |
| Date | 2026-12-24; revised 2026-12-30 |
| Parent | [Strategic product architecture](../architecture/prism-suite-architecture.md), draft 0.4 |
| Detail | The change documents for [Prism AI Workflow](prism-ai-workflow-changes.md) and [Prism-RAG](prism-rag-changes.md); the implementation plans of [Prism Gateway](../Prism-Gateway/implementation/README.md) and [Prism-Agents](../Prism-Agents/implementation/README.md) |

## 1. Purpose

The [suite architecture](../architecture/prism-suite-architecture.md) gives every concern one owner. This plan says what each component hands over, takes on or stops doing to get there, and in what order. It is the summary: the change documents and the implementation plans named above hold the design of each item and its work packages.

It was first drawn from the three products' documents and from a count of their source files. Since then, Prism-RAG's runtime code was read type by type for the designs of Prism-Agents and Prism Gateway, and both are built by extraction from it (sections 6 and 7).

Sizes are rough judgements of relative effort: small, medium or large. They are not estimates.

## 2. The duplication today

On 2026-12-24 every duplicate that is left is in Prism-RAG, which was built before the other components existed. "Built" means that the code exists and has passed its checks; nothing listed here is released.

| Concern | Prism AI Workflow | Prism-RAG | Prism-Agents | Prism Gateway | Target |
|---|---|---|---|---|---|
| Durable run host | Built, with PostgreSQL stores | Built: a host of its own on PostgreSQL | None, by decision; uses Prism AI Workflow | — | One: Prism AI Workflow |
| Approval store and rules | Built, with approvals raised from inside a node | Built: its own approval requests | None, by decision; uses Prism AI Workflow | — | One: Prism AI Workflow |
| Agent loop controls | — | Built | Built, in review | — | One: Prism-Agents |
| Model gateway | None: its model node asks Prism Gateway; its pricing and drift are frozen | Built | None, by decision D14 | Built, 1.0.0-alpha.1 | One: Prism Gateway |
| Usage, cost and quotas for models | From the gateway's response | Built | None, by decision; reads the gateway's | Built: the ledger, prices and quotas | One: Prism Gateway |
| Tools and MCP client | — | Built | Built, in review | — | One: Prism-Agents |
| Code sandbox | — | Built: a port, two providers, an executor host | Built, in review | — | One: Prism-Agents |
| Guardrails | — | Built | Built, in review | — | One: Prism-Agents |
| Outbound network guard | Built | Built | Built, in review | Uses the guard its host supplies | Two, held to the same test vectors |
| Audit trail | Built, on SQL Server or PostgreSQL | Built: hash-chained, with export | Built: a chain for each tenant | An audit sink its host supplies | One per deployment |
| Protocol adapters: A2A, AG-UI, declarative | — | Built | Declarative built; A2A a preview | — | One: Prism-Agents |

Two things stand out. Durable run hosting, the agent runtime and model access are each built twice, and the second copy of each is Prism-RAG's. And what remains is one adoption, by Prism-RAG after its release 1.0, not a set of extractions.

*Revised 2026-12-30:* the table is the state on 2026-12-24. No Prism-RAG 1.0 was released as built (rule 1). Before any release, Prism-RAG was changed into the suite's context layer, and its second copies are gone from it: the run host, the approval records, the agent runtime, the model gateway, the tools, the sandbox, the hash-chained audit log and the protocol adapters. The [suite architecture](../architecture/prism-suite-architecture.md), section 11, has the state on 2026-12-30.

## 3. Rules

1. **Prism-RAG 1.0 ships as built.** No simplification touches it before release. *Withdrawn 2026-12-30:* before anything was released, the owner decided that Prism-RAG is the suite's context layer and that its experience belongs to Prism AI Studio. The platform as built is not released: it is kept under the tag `prism-rag-platform-fixed-point`. The simplification is made in Prism-RAG's code, and its first release will be the context layer.
2. **Move code; do not rewrite it.** Where a concern is already built, its new owner inherits that code.
3. **Delete only after parity is proven.** The new owner passes the conformance kit of the component that hands over.
4. **Every product keeps working alone.**
5. **Prism Gateway and Prism AI Workflow move first,** because the products above stand on them.

## 4. Prism AI Workflow

Prism AI Workflow grows a little so that the suite can shrink. The [change document](prism-ai-workflow-changes.md) designs each item; all thirteen are built (commit `c8cb9602`) for its release 1.0.0, which is not released.

| # | Change | Why it simplifies the suite | Size |
|---|---|---|---|
| FL-1 | PostgreSQL stores for all twelve store interfaces and the checkpoint store, with versioned migrations | The suite needs one database engine. Neither other component keeps stores for it | Large |
| FL-2 | Messaging over PostgreSQL for signals between instances and for live events | Redis and RabbitMQ become optional in every profile | Medium |
| FL-3 | Move to MAF 1.29 and .NET 11, and join the release train | One MAF version in a process | Small, and repeated at every MAF move |
| FL-4 | Approvals raised from inside a node behave as gates do, and a rejection can be returned to the node as an answer | One approval queue for agents and workflows | Medium |
| FL-5 | Erasure of the records of an instance, and of a tenant, on request | One offboarding operation for the suite | Medium |
| FL-6 | **Revised.** The model node takes its client from Prism Gateway. Its own pricing and drift features are frozen, and removed in 2.0.0. The first draft named Prism-Agents as the place for model policy | One place for model policy, usage and cost | Small |
| FL-7 | Configuration keys under `Prism:Workflow:`, with today's keys kept as aliases for one major version | One key root across the suite | Small |
| FL-8 | The reference host keeps audit records in the configured database, not in a SQLite file | One database, one backup | Small |
| FL-9 | Tenant isolation enforced: row-level security, a tenant on the services, a tenant check on every route; the claim wins over the header | The suite's isolation holds in every schema | Medium |
| FL-10 | The HTTP API is mapped in route groups, behind the host's authorisation | A host can expose approvals without exposing everything else | Small |
| FL-11 | The runner yields at a superstep boundary, the retry lifetime counts active time, and a node can take no gate | An agent's run parks cleanly and survives a long wait | Small |
| FL-12 | A limit on concurrent instances for each tenant | Fair use of a shared host | Small |
| FL-13 | The store contracts gain cases for erasure, tenancy, sequences and claims, and every shipped store passes them | A contract that is tested stays true | Small |

**Found since, by Prism-Agents' work,** and recorded in its [implementation status](../Prism-Agents/implementation/STATUS.md): a port request raised again by a replayed superstep gets a new identity (`PW-REQ-REPLAY`); a source that cannot serve a run's version during a rolling upgrade uses up the run's attempts (`PW-ELSEWHERE`); its row-level security uses session settings of its own (`PW-TENANCY`); and a resumed port approval that never finished was seen about once in 4,000 runs under load. Each has an interim measure in Prism-Agents.

**Does not apply:** the workflow document format, the event broker, the gates and the control plane. They are Prism AI Workflow's core, and nothing else in the suite duplicates them.

## 5. Prism-RAG

Prism-RAG keeps knowledge and the experience, and hands over the engine room. The [change document](prism-rag-changes.md) designs each item. None has started apart from what release 1.0 already contains.

*Revised 2026-12-30:* this section is the plan as it stood on 2026-12-24, for a Prism-RAG that would first ship as built and then adopt the other components. By the owner's decision, taken before release, Prism-RAG keeps knowledge only, and the experience belongs to Prism AI Studio. The items were made before any release, on one path, as the change document's section 4 has them: all 58 work packages of Prism-RAG's plan are done ([implementation status](../../products/Prism-RAG/design/implementation/STATUS.md)), and nothing of it is released. The notes in the table say where an item changed.

| # | Change | Why it simplifies the suite | Size |
|---|---|---|---|
| RG-1 | Ship release 1.0 as built. *Superseded 2026-12-30:* the first release of Prism-RAG is the context layer; the platform as built is tagged and not released | Protects a release whose work packages are in review | None |
| RG-2 | **Decided.** Before 1.0, adopt the names of the suite contract where a change is still free: the metric and configuration prefixes, the tenant claim, the trace context on outgoing calls | A rename after release is a breaking change | Small |
| RG-3 | **Revised.** After 1.0, run assistants and canvas agents on Prism-Agents. Tool governance, the MCP client, the guardrails and the agent factory move there. The model gateway pipeline does not: it goes to Prism Gateway (RG-10). *Revised 2026-12-30:* not after 1.0, and not inside Prism-RAG: assistants and canvas agents left for Prism AI Studio before any release, and Prism-RAG runs no agent | One agent runtime in the suite | Large |
| RG-4 | The sandbox port, its two providers and the executor host move to Prism-Agents. The administration screen stays | One sandbox, and one executor image to patch | Medium |
| RG-5 | **Decided.** Make Prism AI Workflow the default workflow host. Retire the built-in host after one release that offers both. A new decision record replaces ADR-028. *Superseded 2026-12-30:* as the context layer Prism-RAG runs no workflow and has no workflow host; its built-in host is deleted, without a release that offers both | One durable host and one run console | Large |
| RG-6 | Approval nodes of the canvas compile to Prism AI Workflow gates. Prism-RAG's own approval records are removed | One approval queue | Medium |
| RG-7 | The hash-chained audit log becomes the audit store that Prism-Agents ships, with a chain for each workspace, and Prism-RAG writes platform events into it | One audit trail, and the code that is already built is the code that survives | Medium |
| RG-8 | The A2A, AG-UI and declarative adapters move to Prism-Agents. Prism-RAG maps their routes | One set of protocol adapters | Small |
| RG-9 | **Revised.** Rewrite the suite pages in `products/Prism-RAG/Prism-RAG/docs/Prism-AI` for four components | They describe two products | Small |
| RG-10 | Chat, embedding and reranking models are obtained from Prism Gateway. A workspace's provider instances reach it as connections; the module's pipeline, resolver and provider plugins are removed after one release that offers both. *Revised 2026-12-30:* made before any release, on one path; no release offers both | One model gateway in the suite | Large |
| RG-11 | Usage, cost and the quotas for tokens and cost come from the gateway's ledger, and the usage screens read it | One ledger for the deployment | Medium |
| RG-12 | The retrieval routes, the memory routes and the MCP server are a published contract, with a .NET client generated from it | Prism-Agents connects through that contract and tests itself against it | Small |
| RG-13 | Retrieval runs under the identity it is given, an end user's token or a workspace's key, and a user's memory can be deleted through the API | An agent answers as the user who asked, and forgets what a user asks to be forgotten | Small |
| RG-14 | Release 1.0 is a fixed point for extraction: a tag, the kits as they stand, and a trial branch on which Prism-RAG's suites run against Prism-Agents and Prism Gateway. *Revised 2026-12-30:* the fixed point is the tag `prism-rag-platform-fixed-point` of the platform as built, with its kits, and not a release | A moving source cannot be the acceptance test | Small |
| RG-15 | The PostgreSQL stores for Prism AI Workflow that Prism-RAG's host plugin holds are handed to that component, and the plugin references its package | The stores have one home | Small |
| RG-16 | What is in flight is carried across each switch: suspended runs, pending approvals, usage history, the audit chain. *Withdrawn 2026-12-30:* nothing is released, so nothing is in flight | An upgrade must not lose a waiting run or break a chain | Medium |

**Stays in Prism-RAG, because it is the product:** the provider instances of a workspace, default models and model groups, the usage screens, the playground, the tool catalogue and credential screens, the canvas and its compiler, and citations.

**Does not apply:** connectors, ingestion, document intelligence, retrieval, memory, compilation, the web client, channels and identity. Each has one owner already.

*Revised 2026-12-30:* of these two lists, the knowledge side and citations stay in Prism-RAG. The screens, the playground, the canvas and its compiler, the web client, channels and identity are Prism AI Studio's, and a workspace's provider instances, default models and model groups are Prism Gateway's settings.

## 6. Prism-Agents

Prism-Agents is simplest if it is extracted and not written. On 2026-12-30 it is built and not released: of its 98 work packages, 65 are done and 33 in review.

| # | Change | Why it simplifies the suite | Size | State |
|---|---|---|---|---|
| AG-1 | **Decided, then revised.** Build version 1.0 by extraction from Prism-RAG's runtime: tool governance, the MCP client, the sandbox and the audit chain. Not the model gateway pipeline, which goes to Prism Gateway. Its requirements are the acceptance criteria for the extracted code | Avoids a second implementation of code that already passes its checks | Large, and smaller than writing it | Built against Prism-RAG's current code, by the owner's decision of 2026-12-23; re-checked at Prism-RAG's release 1.0. *Revised 2026-12-30:* no Prism-RAG 1.0 ships as built, so the re-check is against the tag `prism-rag-platform-fixed-point` |
| AG-2 | No durable host and no approval queue | Removes the part that is hardest to get right | — | Done: decision D11 |
| AG-3 | No retrieval of its own | One owner of knowledge | — | Done: decision D8 |
| AG-4 | **Revised.** An optional server package exposes runs over HTTP, using Prism AI Workflow's API where it already offers an operation, and serves an operator console | One interface for instances and approvals | Small | Built, in review |
| AG-5 | A node type that puts an agent into a workflow on Prism AI Workflow | A business workflow gets a governed agent without a second path to the model | Medium | Built, in review |
| AG-6 | First, a spike: lift the runtime's parts out of Prism-RAG into an empty solution, and list what each drags with it | Shows whether extraction is as cheap as it looks | Small | Run against Prism-RAG's current code (its WP-0.8). The spike for the model gateway is Prism Gateway's (MG-1) |
| AG-7 | No model gateway of its own: every model is obtained from Prism Gateway, and Prism-Agents keeps what belongs to a run around each call | One path to a model | Small | Built, in review: decision D14 |

The requirements do not shrink: Prism-Agents keeps them, and section 7.19 of its requirements says what it needs of Prism Gateway. What falls is how many of them need new code.

## 7. Prism Gateway

Prism Gateway is the component that model access moved to. It is new to this plan; its [implementation plan](../Prism-Gateway/implementation/README.md) holds the work. On 2026-12-30 it is built and not released, with 1.0.0 in its source (1.0.0-alpha.1 on 2026-12-24): of its 62 work packages, 45 are done, 13 in review, 2 in progress and 2 not started.

| # | Change | Why it simplifies the suite | Size | State |
|---|---|---|---|---|
| MG-1 | **Decided.** Model access is a component of its own, extracted from Prism-RAG's model gateway: the pipeline, the provider clients, the resolver and the retry, with prices, usage, quotas and a ledger around them | One owner of model access, in a component that none of the products owns | Large | Built. Its extraction spike and its parity record wait for Prism-RAG's release 1.0 (its WP-0.7 and WP-7.6). *Revised 2026-12-30:* no such release is made; the fixed point they need is the tag `prism-rag-platform-fixed-point` |
| MG-2 | The abstractions and the testing package come first, so that the consumers can build and test early | The products above do not wait for the whole gateway | Small | Done |
| MG-3 | Prism-Agents obtains every model from it (AG-7) | One path to a model for agents | Small | Built, in review |
| MG-4 | Prism AI Workflow's model node obtains its client from it (FL-6) | One path to a model for workflows | Small | Built, not released |
| MG-5 | Prism-RAG obtains its models and its usage from it (RG-10, RG-11) | The last second copy goes | Large | After Prism-RAG 1.0. *Revised 2026-12-30:* made before any release: Prism Gateway is Prism-RAG's only path to a model, and Prism-RAG's own gateway is deleted; not released |
| MG-6 | Release 1.0 first on the suite's train, beside Prism AI Workflow | The components above it can release | Small | Not released |

## 8. The suite itself

| # | Change | Why it simplifies the suite | Size | State |
|---|---|---|---|---|
| SU-1 | Publish the suite contract as its own document, with a conformance kit: the tenant claim, the run identifier, trace context, telemetry names, the audit shape, the guard's test vectors, the health paths, Prism Gateway's error codes, and one pair of session settings for row-level security | Conventions that are tested stay true | Medium | Not started; the contract is section 6 of the architecture |
| SU-2 | A release train: one .NET version (.NET 11, decided) and one MAF version for each suite release, one shared probe, and a compatibility table | Ends version drift between components that share a process | Small to set up | The probe exists in Prism-Agents and runs Prism AI Workflow's cases. On 2026-12-30 Prism-RAG is on .NET 11 and no longer references MAF |
| SU-3 | One set of deployment assets for the three profiles, built on Prism-RAG's | One way to install | Medium | Not started |
| SU-4 | One dashboard and alert pack | One place to look | Small | Not started |
| SU-5 | One operator guide: install, upgrade, back up, scale, offboard a tenant, diagnose a run | One document for the person on call | Small | Not started |
| SU-6 | **Decided.** Consistent package names under one prefix: `PrismAI.Workflow`, `PrismAI.Agents`, `PrismAI.RAG` and `PrismAI.Gateway`, each with its sub-packages. Namespaces and projects keep their names. Prism Flowline's `OssBrewers.Prism.Flowline.*` packages stay at 1.1.1 | Easier to find and to recognise | Small | Done in Prism AI Workflow, Prism-Agents and Prism Gateway |
| SU-7 | Decide how the operator screens come together: Prism AI Workflow, Prism-Agents and Prism Gateway each ship a console beside Prism-RAG's web client | One place for the operator, or a clear link between several | Small to decide | Decided 2026-12-28 (section 11, decision 7) |

*Revised 2026-12-30:* SU-3 to SU-5 were not started under this plan. Prism AI Studio's plan, which this plan does not cover, took them up around Studio's host: its profiles minimal, standard and scale, its dashboards and its guides for operators are built (its phase T12), and not released.

## 9. Order

![Order of the work: A, decide and name, first; B, Prism AI Workflow, C, Prism Gateway, and D, Prism-RAG 1.0, side by side; E, Prism-Agents 1.0, after B and C; F, Prism-RAG's next release, after D and E; G, suite assets, last](../architecture/images/prism-suite-plan-order.svg)

*Figure 1. Order of the work, and where each phase stands on 2026-12-30. Box colours show which component each phase works on. Phases D and F are shown as revised on 2026-12-30.*

| Phase | Items | Done when | State on 2026-12-30 |
|---|---|---|---|
| A. Decide and name | The decisions of section 11; SU-1 as a document; RG-2; AG-6; the probe for FL-4 | The ownership map is accepted, and the spike and the probe have reported | The decisions are taken, the probe and Prism-Agents' spike have reported; SU-1 is not written |
| B. Prism AI Workflow | FL-1 to FL-13 | It passes its store contracts and chaos tests on PostgreSQL alone, on MAF 1.29 | Built, not released |
| C. Prism Gateway | MG-1, MG-2, MG-6 | Version 1.0 meets its release criteria | Built, with 1.0.0 in its source; not released |
| D. Prism-RAG 1.0 | RG-1, RG-2, RG-12 to RG-14 | Release 1.0 is published | Superseded 2026-12-30: no Prism-RAG 1.0 is published as built. The platform is tagged as the fixed point, `prism-rag-platform-fixed-point`, and not released. RG-2 and RG-12 to RG-14 are made with phase F |
| E. Prism-Agents 1.0 | AG-1, AG-4 to AG-7, MG-3, SU-2 | Prism-Agents meets its release criteria on the Prism AI Workflow host and Prism Gateway | Built, in review |
| F. Prism-RAG's next release | RG-3 to RG-11, RG-15, RG-16, MG-5 | Prism-RAG passes its own suites on Prism-Agents, Prism AI Workflow and Prism Gateway, and the duplicates are deleted | Revised 2026-12-30: made before any release, as Prism-RAG's change into the context layer, and not as a next release. The duplicates are deleted, and all 58 work packages of its plan are done; not released. Prism-RAG runs on Prism Gateway, and has no agent runtime and no workflow host to move onto the other two |
| G. Suite assets | SU-3 to SU-7, and the conformance kit of SU-1 | The Minimal profile runs all four components in one container | Not carried out under this plan. Prism AI Studio's plan, which this plan does not cover, built the deployment profiles, the dashboards, the operator guides and the one console (its phases T11 and T12); not released. SU-1 is not written |

Phases B, C and D do not depend on one another and ran side by side. Phase E was first to follow D, because it starts from Prism-RAG's code; since the owner's decision of 2026-12-23 it starts from that code as it stands, and each extracted part is checked again when D is done. Phase F needs D and E, and starts from the trial branch of RG-14.

*Revised 2026-12-30:* phase D is not carried out as a release, so each extracted part is checked against the fixed point's tag, `prism-rag-platform-fixed-point`. Phase F did not wait for D and E: by the owner's decision it was made before any release, from the tagged tree.

## 10. What is left when it is done

| Concern | Copies on 2026-12-24 | Copies after |
|---|---|---|
| Durable run hosts | 2 built | 1 |
| Approval stores | 2 built | 1 |
| Agent runtimes | 2 built: Prism-RAG's, and Prism-Agents | 1 |
| Model gateways | 2 built: Prism Gateway, and Prism-RAG's | 1 |
| Code sandboxes | 2 built | 1 |
| Audit trails | 3 built, and the gateway's audit sink | 1 per deployment |
| Outbound guards | 3 built | 2, held to the same vectors |
| Database engines a durable deployment may need | 1: PostgreSQL, with SQL Server an option for Prism AI Workflow | 1: PostgreSQL |
| MAF versions in play | 2: 1.29 and Prism-RAG's 1.28 | 1 |
| .NET versions in play | 2: .NET 11 and Prism-RAG's .NET 10 | 1: .NET 11 |

*Revised 2026-12-30:* Prism-RAG's second copies of the run host, the approval store, the agent runtime, the model gateway, the sandbox and the audit log are deleted, before any release, and every component is on .NET 11 ([suite architecture](../architecture/prism-suite-architecture.md), section 11).

## 11. What this plan leaves alone, its risks, and its decisions

**Left alone**

- The products stay separate products, each in its own folder of the suite's repository, with its own packages. Prism Gateway is a component beneath them, not a fourth product to install.
- Prism AI Workflow's SQL Server, Redis and RabbitMQ adapters stay, as options.
- Licences do not change, apart from Prism AI Workflow's move from MIT to Apache-2.0 ([architecture](../architecture/prism-suite-architecture.md), section 12.2, decision 6).
- Nothing in Prism-RAG's knowledge side moves.

**Risks**

| Risk | Sign that it is happening | Response |
|---|---|---|
| Prism-RAG drifts from what was extracted | Its code changes before release 1.0, and Prism-Agents' or Prism Gateway's parity checks fail at the re-check | The tag and the trial branch of RG-14; the re-check of each extracted part at the release |
| Prism-RAG's adoption is larger than it looks | The trial branch needs .NET 11, MAF 1.29 and three adoptions at once | RG-10, RG-5 and RG-3 ship as each prerequisite arrives, not in one release; RG-16 carries what is in flight |
| Prism Gateway or Prism AI Workflow slips | Their 1.0 releases wait | Prism-Agents and Prism-RAG cannot release before them. They release first on the train, and their contracts gate the others |
| Edge cases of durable approvals | The open items of section 4 appear in production | They are fixed in Prism AI Workflow; Prism-Agents' interim measures stay until then |
| Four components, one owner | Phases overlap | Hold the order of section 9, and do not start F before D and E are released |

*Revised 2026-12-30:* these risks were written for a Prism-RAG 1.0 that ships as built. By the owner's decision taken before release, the re-check of what was extracted is against the tag `prism-rag-platform-fixed-point`, nothing is in flight to carry (RG-16), and the order "not F before D and E are released" no longer applies: F was made before any release.

**Decisions taken by the owner on 2026-12-22**

1. Prism-Agents is built by extraction from Prism-RAG's runtime (AG-1). The spike of AG-6 still runs first, to show how each part lifts out.
2. Prism-RAG adopts Prism AI Workflow as its default host after release 1.0 (RG-5).
3. The suite's names go into Prism-RAG before its release 1.0 (RG-2).
4. Model access is a component of its own, Prism Gateway (MG-1). It revises FL-6, RG-3 and AG-1, which gave model policy to Prism-Agents.

**Decisions taken by the owner on 2026-12-23**

5. Prism-Agents is built against Prism-RAG's current code, without waiting for its release 1.0; each extracted part is checked again at the release. It narrows decision 1.
6. Every component targets .NET 11, and PostgreSQL is the SQL backend and the default of every shipped host.

**Decision taken by the owner on 2026-12-28**

7. Prism AI Studio is the one console for an operator, and each component keeps its own console for use alone (Studio's decision S7, in its [requirements](../Prism-Studio/product/requirements/system-requirements.md)). It answers SU-7, which this plan left open.

**Stated by the owner on 2026-12-30**

8. Nothing is released: not the suite, and not any of its components. Version 1.0.0 in the sources and the repository's tag `v1.0.0` name the version being prepared, and neither is a release. Prism Flowline, Prism AI Workflow's predecessor, was published up to 1.1.1.
9. Prism-RAG's change into the context layer is a decision taken before release: Prism-RAG is the suite's context layer, its experience belongs to Prism AI Studio, and its first release will be the context layer. The change is made in the code, and the platform as built is kept under the tag `prism-rag-platform-fixed-point`, not released. The owner had asked on 2026-12-26 for the context-layer plan to be built, which Prism-RAG's records take as the decision on its first release ([suite architecture](../architecture/prism-suite-architecture.md), section 12.2, decisions 12, 15 and 16).

Decision 9 withdraws rule 1 and supersedes decision 2: Prism-RAG runs no workflow and adopts no host. Decision 3 stands and is made: the suite's names are in Prism-RAG, before any release. In decision 5, the extracted parts are checked against the tag, since no release 1.0 of the platform is made.

**Settled by the change, to be confirmed by the owner**

The two questions this plan left open are answered in the code as the [Prism AI Workflow change document](prism-ai-workflow-changes.md) assumed, in its section 8: the PostgreSQL stores and messaging live with Prism AI Workflow (FL-1, FL-2), and its own model features are frozen (FL-6).

**Still open**

1. Whether Prism Gateway has a release line of its own, or ships only on the suite's train (its open question 1).

The change documents each list further decisions for the owner, in their own last section.
