# Prism AI Studio: Design

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. No code of the product exists in `products/Prism-Studio`; most of its first version exists in `products/Prism-RAG`, from where it is to be moved ([document 11](11-traceability-and-plan.md)). **On 2026-12-30:** the owner confirmed decisions S1 to S10 of the requirements on 2026-12-28, and the product is built in `products/Prism-Studio`: 96 work packages, all done ([status](../implementation/STATUS.md)). Its milestone *Release* is not reached, and nothing is released. What moved from Prism-RAG has moved, by the owner's decision, taken before any release, that Prism-RAG is the context layer; the web client was built new |
| Date | 2026-12-24 |
| Satisfies | [System requirements](../product/requirements/system-requirements.md), draft 0.1 |
| System view | [Architecture](../architecture/prism-studio-architecture.md) |
| Specification | [Low-level technical design](../low-level-design/README.md), documents L01 to L11: the types, tables, algorithms and wire formats that implement these documents |

These documents are the low-level design of Prism AI Studio: its projects, its data, the canvas language, how a design becomes something the components run, how a published app is served, and how the product is secured, operated and tested.

## The decisions that shape everything

Read these before changing the design. Each is recorded in [document 10](10-architecture-decision-records.md).

1. **Studio runs nothing.** Agents run in Prism-Agents, flows in Prism AI Workflow, models are reached through Prism Gateway, knowledge comes from Prism-RAG (ADR-S01).
2. **Publication is the only hand-over.** A draft reaches a run only as immutable published artefacts (ADR-S02).
3. **The components pull.** Published artefacts are served through `IAgentDefinitionSource` and `IWorkflowDefinitionSource`, which the components already call (ADR-S03).
4. **A plan, not a framework object, is stored.** An artefact is JSON that Studio owns. The live definition is built from it when a component asks (ADR-S04).
5. **One canvas document, four kinds.** The format is the one Prism-RAG had. Its two kinds are renamed `flow` and `context`, and `agent` and `team` are added (ADR-S05).
6. **A context layer is optional.** Three packages reference Prism-RAG, and nothing references them but the host (ADR-S06).
7. **Planes.** Every use of a component is behind an interface with an in-process and an HTTP binding (ADR-S07).
8. **Studio owns identity.** A workspace is the tenant of every component (ADR-S08).
9. **The palette is data.** Node kinds come from catalogues served at run time (ADR-S09).
10. **Moved, not rewritten.** The first version is Prism-RAG's experience, on the suite's runtimes (ADR-S10).

## The documents

| # | Document | Answers |
|---|---|---|
| 01 | [Solution structure and conventions](01-solution-structure-and-conventions.md) | Which projects exist, what each may reference, how code is written |
| 02 | [Domain and data design](02-domain-and-data-design.md) | What is stored, in which tables, with which rules |
| 03 | [Canvas and design documents](03-canvas-and-design-documents.md) | What a builder can draw, and how it is validated |
| 04 | [Compilation and publishing](04-compilation-and-publishing.md) | How a design becomes artefacts, and what an artefact holds |
| 05 | [Runtime integration](05-runtime-integration.md) | How the components get those artefacts, and how Studio reaches each component |
| 06 | [Apps and delivery](06-apps-and-delivery.md) | How a published design is used: chat, API, triggers, channels |
| 07 | [Identity, tenancy and security](07-identity-tenancy-and-security.md) | Who may do what, and how that reaches the components |
| 08 | [API and web client](08-api-and-web-client.md) | The routes, the events, and the client's structure (its section 3 is replaced by document 12) |
| 09 | [Operations, testing and observability](09-operations-testing-and-observability.md) | Test runs, evaluation, the operate area, hosting, telemetry, the test strategy |
| 10 | [Architecture decision records](10-architecture-decision-records.md) | Why |
| 11 | [Traceability and plan](11-traceability-and-plan.md) | Which design satisfies which requirement, where each moved part comes from, and in what order the product is built |
| 12 | [User interface](12-user-interface.md) | The web client's principles, layout, patterns and controls, every screen, and its qualities: Studio's own client (owner's decision of 2026-12-25) |

## Conventions of these documents

- A type, route, table or setting named here is normative once its work package starts, and a proposal until then.
- A name of another component (`IAgentDefinitionSource`, `IWorkflowDefinitionSource`, `IGatewayAdministration`, `AgentBuilder`, `TenantModelSettings`) is that component's, as its code had it on 2026-12-24. It is checked again before a work package that uses it starts.
- *Moved* marks something that exists in Prism-RAG and comes with its tests. *New* marks something to write. *Adapted* marks moved code whose dependencies change.
- Figures are Mermaid diagrams in the text.
- The documents are written in British English.
