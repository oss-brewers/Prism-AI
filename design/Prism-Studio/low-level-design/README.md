# Prism AI Studio: Low-Level Technical Design

| | |
|---|---|
| Status | Draft 0.1. A proposal to the owner. No code of the product exists in `products/Prism-Studio`. **On 2026-12-30:** the owner confirmed decisions S1 to S10 of the requirements on 2026-12-28, and the product is built in `products/Prism-Studio`: 96 work packages, all done ([status](../implementation/STATUS.md)). Its milestone *Release* is not reached, and nothing is released |
| Date | 2026-12-24 |
| Implements | [Design](../design/README.md) documents 01 to 11, which satisfy the [system requirements](../product/requirements/system-requirements.md) |
| Rests on | Source read on 2026-12-24: the contracts of Prism-Agents, Prism AI Workflow and Prism Gateway, and the canvas, node and client code of Prism-RAG that moves here. Nothing was built or run |

The design documents say what Studio is made of and why. These documents say exactly how: the types, the tables, the algorithms, the wire formats and the failure handling that a work package is written from. Where the two differ in a detail, this set is the later one and the design document is corrected.

## The documents

| # | Document | Specifies |
|---|---|---|
| L01 | [Contracts](L01-contracts.md) | The types of `Prism.Studio.Abstractions`: the canvas document, node contracts, findings, plans, artefacts, planes, extension points |
| L02 | [Database](L02-database.md) | The schema `prism_studio`: every table with its columns, constraints, indexes and row-level security |
| L03 | [Canvas engine](L03-canvas-engine.md) | Canonical form and hashing, references and scopes, types, the validation rules with their codes, document upgrade |
| L04 | [Compilers and publication](L04-compilers-and-publication.md) | The four compilers step by step, resolution, the publication transaction, releases, test publications |
| L05 | [Runtime pack](L05-runtime-pack.md) | Artefact readers, the agent source and its builder, the workflow source and its definition, the executor base, every node type, tool sources, guardrails, skills |
| L06 | [Planes](L06-planes.md) | Both bindings of each plane, identity on a call, error translation, resilience, the projection of settings, workspace provisioning |
| L07 | [Apps](L07-apps.md) | The run start, sessions, the event projection, streams, citations, schedules, webhooks, the OpenAI form, channels |
| L08 | [Identity and policy](L08-identity-and-policy.md) | Authentication flows, the permission check, the policy model and its evaluation, secrets, rate limits, audit records |
| L09 | [API contracts](L09-api-contracts.md) | Request and response shapes of the main routes, event payloads, the error catalogue |
| L10 | [Web client](L10-web-client.md) | Studio's own client to design 12: stack and structure, the API client and mock server, the design-system layer, forms, the canvas, direct manipulation, streams, run state, security, build and tests |
| L11 | [Hosting and operations](L11-hosting-and-operations.md) | Options, composition, background jobs, health, telemetry, migrations, deployment |

## Conventions

- C# is shown as signatures and records. Bodies are given where the algorithm is the specification.
- A type of another component is written with its namespace on first use (`Prism.Agents.AgentBuilder`, `Prism.Workflows.Abstractions.IWorkflowDefinitionSource`, `Prism.Gateway.IModelGateway`). Its members are as its source had them on 2026-12-24.
- *Moved* marks a type that exists in Prism-RAG and arrives with its tests; its namespace changes from `PrismRag.*` to `Prism.Studio.*` and nothing else, unless the text says so. *New* marks a type to write.
- SQL is PostgreSQL. Every statement that reads or writes a workspace's rows runs with the session setting of the tenant set (L02, section 2).
- Times are UTC. Durations in JSON are ISO 8601 (`PT30S`). Identifiers are UUID version 7 unless a column says otherwise.
- Error codes are stable strings, `studio.<area>.<reason>` (L09, section 6).

## What reading the code corrected

The design documents were written before the contracts below were read line by line. They are corrected to match.

| Topic | The design documents said | The code has |
|---|---|---|
| A node type | New interfaces `INodeType` and `INodeExecutor` | The moved `IWorkflowNodeFactory` and the base class `NodeExecutor`, a `Microsoft.Agents.AI.Workflows.Executor<NodeActivation>` (L01, section 3) |
| A node's error policy | A property `onError` beside `config` | A property `onError` inside `config`; up to 10 retries and a delay of up to 5 minutes |
| A variable | `name` | `key`. An environment entry is `{ key, secret }` |
| The default port | `out` | `default`. The error port is `error`. A container's ports contain a colon |
| A catalogue item | A new shape | The moved `NodeDescriptor`, extended (L01, section 3) |
| Running an agent | "the run service" | `Prism.Agents.IAgentRunner`, which returns a `RunHandle` |
| A workflow definition | Built through `WorkflowBuildContext` only | An `IWorkflowDefinition<JsonElement, JsonElement>` whose `BuildAsync` returns the Agent Framework `Workflow` that the moved compiler builds, as Prism-RAG's own host plugin for Prism AI Workflow does today (`SourceBackedWorkflowRegistry`). `WorkflowBuildContext` is used where a node needs a gate (L05, section 4) |
| Administration of a tenant | Operations that take a tenant | `ITenantAdministration` and `IGatewayAdministration` take the caller's `ClaimsPrincipal` first, and authorise it themselves (L06, section 2) |
