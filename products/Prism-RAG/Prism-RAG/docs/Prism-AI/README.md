# The Prism AI suite

**Level:** Beginner → Intermediate · **Status:** Target architecture of five components, drawn in the suite's architecture (draft 0.5, 2026-12-25). On 2026-12-30 nothing of the suite is released; Prism-RAG's change into the context layer, decided before any release, is built (58 of 58 work packages), and the other components' states are on [the offering](offering.md)

## In short

The Prism AI suite is five .NET components in four layers, built in one repository. **Prism AI Studio** is where people build and use AI solutions without code. **Prism-Agents**, **Prism AI Workflow** and **Prism-RAG** are the engines it composes. **Prism Gateway** is the one path from any of them to a language model.

| Layer | Component | Its job |
|---|---|---|
| Experience and composition | Prism AI Studio | Let people build, publish and operate AI solutions without writing code |
| Agents | Prism-Agents | Decide what an agent may do, and record what it did |
| Runs and context | Prism AI Workflow | Keep work alive across restarts, waits and approvals |
| | **Prism-RAG** | Know what the organisation's content says, and where: the context layer |
| Model access | Prism Gateway | Reach any model under one set of rules, and account for every call |

Dependencies point one way. Studio uses every component. Prism-Agents uses Prism AI Workflow for durable runs and Prism-RAG for knowledge. Prism AI Workflow and Prism-RAG sit side by side and do not need each other. Every component that calls a model reaches it through Prism Gateway, which depends on none of them.

Each engine is useful alone. Prism-RAG alone is a knowledge backend for an application of one's own; with Studio it is the context layer of solutions people draw, and it is the one optional component of a Studio deployment: a solution is complete with or without a context layer.

## Where Prism-RAG sits

| Neighbour | Direction | What crosses |
|---|---|---|
| Prism Gateway | Prism-RAG calls it, in process | Every chat, embedding and reranking model, with the tenant, the feature and tags |
| Prism-Agents | Calls Prism-RAG | Retrieval, cited answers, the search and navigation toolset, memory and skills, as the user who asked. In a host that has both, Prism-Agents also supplies the agent behind the `agentic` strategy and the runner of skill scripts |
| Prism AI Workflow | Calls Prism-RAG | Cited evidence, or a cited answer, for a step of a business process |
| Prism AI Studio | Calls Prism-RAG | Templates and skills at publication, the catalogue, management of datasets and sources, retrieval tests, citation attribution |

Prism-RAG depends on Prism Gateway and on nothing above it. It runs no agent and no workflow, and keeps no users, sessions or workspaces: the tenant and principal come from the caller's credential.

## What left Prism-RAG, and where it went

Prism-RAG was built as a platform before the other components existed. The owner decided on 2026-12-24 that it is the context layer only, and on 2026-12-26 asked for that change to be built.

| What it had | Now owned by |
|---|---|
| The web client, the canvas, chat assistants, apps, channels | Prism AI Studio |
| Accounts, sign-in, workspaces, members, invitations | Prism AI Studio, or the host's identity provider |
| The agent runtime, tools, MCP connections to other servers, the code sandbox | Prism-Agents |
| The run host for agents and canvas pipelines, approvals | Prism AI Workflow (ingestion needs none: it is a stage runner on the job queue) |
| The model gateway: providers, connections, usage, cost | Prism Gateway |
| The hash-chained audit log | Prism-Agents' audit store, which Prism-RAG writes into through its audit sink |

## Read next

| You want to… | Read |
|---|---|
| See how the components meet and what they share | [Suite architecture](suite-architecture.md) |
| Know what each component offers, and where it stands | [The offering](offering.md) |
| Learn Prism-RAG itself | [What is Prism-RAG?](../getting-started/what-is-prism-rag.md) · [System overview](../architecture/system-overview.md) |
| Embed Prism-RAG in a host of your own, or the suite's | [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md) |
| Read the suite's own documents | [Suite architecture](../../../../../design/architecture/prism-suite-architecture.md) · [Changes to Prism-RAG](../../../../../design/design-changes/prism-rag-changes.md) · [Simplification plan](../../../../../design/design-changes/prism-suite-simplification-plan.md) |

## Related

- [System overview](../architecture/system-overview.md) · [Models and strategies](../architecture/models-and-strategies.md) · [Decisions](../architecture/decisions.md)
- Each component's design: [Prism AI Studio](../../../../../design/Prism-Studio/README.md) · [Prism-Agents](../../../../../design/Prism-Agents/README.md) · [Prism Gateway](../../../../../design/Prism-Gateway/README.md) · [Prism AI Workflow](../../../../Prism-Workflow/README.md) · [Prism-RAG](../../../design/README.md)
