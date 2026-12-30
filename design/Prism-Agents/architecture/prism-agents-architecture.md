# Prism-Agents: System Architecture

| | |
|---|---|
| Status | Draft 0.2. Revised 2026-12-24 for model access through Prism Gateway (decision D14), the packages as built, and the approval shape the probe confirmed. Revised 2026-12-30 for decision D12 as revised (Prism-RAG's change into the context layer was decided before any release, so the extraction's source is its code before that change) and for the state of the build (sections 1, 2, 10, 13 and 14). It takes positions that the owner has not yet confirmed; section 14 lists them |
| Date | 2026-12-30 |
| Covers | Version 1.0 of Prism-Agents |
| Satisfies | [System requirements](../product/requirements/system-requirements.md), draft 0.9 |
| Parent | [Prism AI suite: strategic product architecture](../../architecture/prism-suite-architecture.md) |
| Detail | [Design documents](../design/README.md), 01 to 14 |

## 1. Summary

Prism-Agents is a set of .NET libraries for building AI agents that a production service can trust: bounded in cost and steps, limited to the tools and data their tenant allows, and fully recorded. It is the agent layer of the Prism AI suite, between Prism-RAG, which supplies knowledge, and Prism AI Workflow, which keeps runs alive. Its models come from Prism Gateway, the suite's component for model access.

Five ideas carry the architecture.

| Idea | What it means |
|---|---|
| A layer, not an engine | Microsoft Agent Framework runs the agent loop. Prism-Agents is middleware around every model call and every tool call, and a set of ports. It builds no loop and no graph engine |
| The step is the unit | The loop is run one step at a time: one model call and the tool calls it asks for. A step is where a limit is checked, a checkpoint is taken, a run parks for a person, and a failure is recovered from |
| Model access is borrowed | Prism Gateway turns a request for a model into an `IChatClient`, with retry, fallback, usage, cost and quotas. Prism-Agents keeps what belongs to a run around each call: the step journal, the deadline, the fallback models and the budget |
| Durability is borrowed | A run host keeps a run alive, behind a port. In process, for development and tests, nothing is durable. In production each run is a Prism AI Workflow instance, and an approval of a tool call is a Prism AI Workflow approval |
| Nothing a model reads or writes is trusted | Retrieved text and tool results are data and never instructions. Code a model wrote runs only in a sandbox. Every call passes policy, and what happened is in an audit trail that can be verified |

A deployment needs PostgreSQL and a model endpoint, and nothing else. Version 1.0 is not written from nothing: it is extracted from the agent runtime that Prism-RAG was first built with. That runtime has since left Prism-RAG, which is the suite's context layer by a decision taken before any release; its code is kept under the tag `prism-rag-platform-fixed-point`. Reading that code for this design showed that about half of what Prism-Agents needs exists there, and that the rest is new (section 13). On 2026-12-30 it is built on .NET 11, with version 1.0.0 in the source: of 98 work packages, 65 are done and 33 in review, and nothing is released ([implementation status](../implementation/STATUS.md)).

## 2. Drivers

### 2.1 What the product must do

| Driver | Source |
|---|---|
| Let a developer define an agent and run it under finite limits, with streaming, cancellation and a result that says why the run ended | Requirements, section 7.1 |
| Reach Anthropic, OpenAI and local models through Prism Gateway, with the run's deadline, fallback models and budget around each call | Sections 7.2 and 7.19; decisions D2 and D14 |
| Give agents tools, MCP servers and code execution, each under policy | Sections 7.3 and 7.12; decision D6 |
| Give agents knowledge and memory from Prism-RAG | Section 7.5; decision D8 |
| Survive a restart at any step, and wait for a person for as long as it takes | Sections 7.7 and 7.9; decision D11 |
| Serve many tenants from one deployment without one seeing another | Section 7.10; decision D5 |
| Supply the technical controls that an operator needs for a SOC 2 examination | Section 9; decision D7 |

### 2.2 Quality goals

In order of weight when two conflict.

| # | Goal | What it means here | Measured by |
|---|---|---|---|
| 1 | Isolation and safety | No tenant reads another's data. Model-written code cannot reach the host. Text a model reads cannot give it rights | The tenant isolation suite, the sandbox escape set, the prompt-injection fixtures |
| 2 | Reliability | A crash loses no completed step, and a step that runs again repeats nothing it recorded | The crash test at every write of every step |
| 3 | Accountability | Every tool call, approval, guardrail verdict and sandbox execution is recorded, and the record can be verified | The audit coverage and tamper tests |
| 4 | Staying a layer | An agent built here is an Agent Framework agent, and a framework release every ten days is absorbed without a rewrite | The architecture rules and the framework probe |
| 5 | Operability | One mandatory dependency, one configuration root, one backup, any instance resumes any run | The deployment and restore tests |
| 6 | Low overhead | At most 10 ms a step in memory and 30 ms on PostgreSQL at the 95th percentile; a streamed delta within 5 ms | The benchmarks on the reference deployment |
| 7 | Extensibility | A model provider, a store, a run host or a sandbox provider is added as a package, and proven by a published suite | The conformance suites |

The numbers are the requirements' own proposals, to be confirmed against a prototype.

### 2.3 Constraints

| Constraint | Source |
|---|---|
| The suite's .NET version (.NET 11), and Microsoft Agent Framework 1.29 or later, through its public extension points only | Decisions D1 and D9; PLT-2 to PLT-5 |
| The core depends on no provider SDK, database driver, web framework, Prism-RAG package or Prism AI Workflow package. Of Prism Gateway it references the abstractions only | EXT-2; GWY-1 to GWY-10 |
| No model client is made in Prism-Agents: every model is obtained from Prism Gateway | Decision D14 |
| No durable run engine of its own | Decision D11 |
| Version 1.0 starts from Prism-RAG's runtime code as it stood before Prism-RAG's change into the context layer, kept under the tag `prism-rag-platform-fixed-point`. The first condition, "after Prism-RAG 1.0 has shipped", no longer applies: no Prism-RAG 1.0 is released as that platform | Decision D12, revised 2026-12-30 |
| Apache License 2.0, and only permissively licensed mandatory dependencies | Decision D4; NFR-LIC-2 |
| The names of the suite contract for telemetry and configuration | Decision D13 |
| Dependencies between the components point down only | The suite architecture, principle 2 |

## 3. Principles

1. **The framework is used, not rebuilt.** A model is an `IChatClient`, a tool is an `AIFunction`, context comes from an `AIContextProvider`, history from a `ChatHistoryProvider`. No package declares an interface that stands in for one of these.
2. **One step at a time.** Everything a durable host needs happens at the edge of a step, so the step is the unit under both hosts, and an agent behaves the same in process and on Prism AI Workflow.
3. **Decide once, record, then act.** The verdict on a tool call is decided when the model's response arrives, written to the journal with the response, and read when the call executes, which may be days later and in another process.
4. **Data is never instructions.** A tool result, a retrieved passage or an MCP description is delimited as data and is never placed in the system instructions by the framework's own components.
5. **Fail closed.** A guardrail, a policy, an approval check or a tenant check that errors or times out denies the operation.
6. **The tenant is everywhere, and is enforced twice.** Every store call names it, and the database enforces it again with row-level security.
7. **Settings narrow, never widen.** A tenant may lower a limit, shorten a list or tighten a policy. It cannot raise, lengthen or weaken what the deployment or an author set. The one thing a tenant can relax is an approval rule that neither the deployment nor the agent's author locked.
8. **A port for everything outside.** Models are reached through Prism Gateway, and stores, the run host, the sandbox and knowledge through interfaces. A conformance suite proves each adapter, whoever wrote it.
9. **PostgreSQL is enough.** Stores, files, the run host's tables and the gateway's ledger live in one database, so one backup restores a deployment.
10. **Move code, and record every rewrite.** A part of Prism-RAG's runtime is rewritten only where moving it costs more, and the reason is written down.

## 4. System context

![Prism-Agents in its setting: a set of libraries inside a host application, with Prism Gateway and Prism AI Workflow embedded beside it, used by five kinds of people, reaching model providers through Prism Gateway, and tools and MCP servers, Prism-RAG, a sandbox, PostgreSQL and an optional telemetry backend through ports](images/prism-agents-context.svg)

*Figure 1. Prism-Agents in its setting.*

Prism-Agents is not a service. It runs inside a host application, which authenticates its callers and supplies a few interfaces. Prism-Agents authorises, and never authenticates. A host that wants runs over HTTP adds the optional server package, which also serves an operator console for approvals, questions, runs and tenants.

| Who | What they need | How the architecture serves it |
|---|---|---|
| Agent developer | Define agents and tools, run them, test them, debug a run | A fluent definition, a scripted model for tests, record and replay, a trace of every step |
| Extension author | Add a provider, a store, a guardrail, a sandbox provider or a tool package | Public interfaces with published conformance suites |
| Operator | Deploy, scale, monitor and cap cost | One dependency, roles for processes, quotas, telemetry under the suite's names, the operator console |
| Tenant administrator | Set a tenant's models, tools, limits and policy, and read its audit record | Tenant settings that only narrow; an export and a verification of the tenant's audit chain |
| Security reviewer | See what an agent may do, and audit what it did | Explicit tool lists, risk classes, policy in one pipeline, the audit trail |
| End user | Not a direct user: asks through the host, and approves or answers when an agent asks | Approvals and questions that park a run without holding a process |

| Outside system | Reached through | Notes |
|---|---|---|
| Prism Gateway | `IModelGateway`, which yields an `IChatClient` for each step | A tight seam (S8): in process, one release. The gateway reaches Anthropic, OpenAI and Ollama through its provider packages, and keeps the ledger of usage and cost |
| Tool APIs and MCP servers | `AIFunction`; the MCP client | Every destination that a model, an argument or a tenant's setting supplies passes the outbound guard |
| Prism-RAG | Its REST API with its .NET client, and its MCP server | A loose seam: independent versions, and Prism-Agents works without it |
| A sandbox | `ISandboxProvider` | A container engine on the host, or executors on separate machines |
| Prism AI Workflow | `IRunHost`, with its runtime embedded as a library; `AgentNode`, which makes an agent a step of a business workflow | Tight seams (S1, S6): one process, one framework version, one database |
| Other agents | The Agent-to-Agent protocol, in an optional preview package | After version 1.0 |
| PostgreSQL | The store interfaces | The only service a durable deployment needs besides a model provider |
| A telemetry backend | OpenTelemetry | Optional. Nothing is sent anywhere unless the operator configures an exporter |

The host supplies: a tenant resolver, a permission check, a secret provider, optionally a key provider for encryption, and handlers for lifecycle events. A host that declares itself single-tenant needs none of the tenancy code.

## 5. Building blocks

### 5.1 Layers

![Layers of Prism-Agents: entry points; the core with the run pipeline, model access, the tool pipeline and shared services; Prism Gateway beneath model access; Microsoft Agent Framework and Microsoft.Extensions.AI beneath that; and the ports with the adapters that ship in separate packages](images/prism-agents-layers.svg)

*Figure 2. What Prism-Agents adds, what the framework runs, and what plugs in.*

| Layer | Holds | Detail |
|---|---|---|
| Entry points | `IAgentRunner` to start, stream and cancel a run; `PrismAgent`, the same agent as a framework `AIAgent`; management services; the optional server package with its operator console, and the command-line tool | [04](../design/04-agent-runtime.md), sections 3 and 4; [11](../design/11-observability-hosting-and-operations.md), sections 9 and 10 |
| Run pipeline | Around one run and the tree of agents it starts: admission, limits and budgets, step sequencing, loop detection, output checks, events and the result | [04](../design/04-agent-runtime.md) |
| Model access | Around every model call, above Prism Gateway: the step journal, the run's budget, the deadline and the agent's fallback models handed to the gateway, a capability check when an agent is built. The gateway does the rest: retry, fallback, rate limits, usage and cost, quotas | [05](../design/05-model-gateway.md) |
| Tool pipeline | Around every tool call, as function middleware: the allow-list, policy, approval, guardrails, validation, timeout and retry, the outbound guard, result limits, the audit record | [06](../design/06-tools-and-guardrails.md) |
| Shared services | Tenant settings and quotas, the agent catalogue, the audit chain, secrets, encryption, errors, health, telemetry | [09](../design/09-tenancy-security-and-audit.md); [11](../design/11-observability-hosting-and-operations.md) |
| Prism Gateway | Model access, as a component of its own: providers and connections, the call pipeline, usage, cost and quotas | [05](../design/05-model-gateway.md); the [Prism Gateway architecture](../../Prism-Gateway/architecture/prism-gateway-architecture.md) |
| The framework | The loop itself: `ChatClientAgent` over `FunctionInvokingChatClient` | [04](../design/04-agent-runtime.md), section 12 |
| Ports and adapters | Everything outside the process | [03](../design/03-extension-points-and-conformance.md) |

### 5.2 Packages

![The packages of Prism-Agents and the direction of their dependencies: a host application names adapters; adapters and tooling reference the two core packages; the core references Microsoft Agent Framework, Microsoft.Extensions.AI and Prism Gateway's abstractions](images/prism-agents-packages.svg)

*Figure 3. Packages, and the direction of their dependencies.*

Two packages are the core: `PrismAI.Agents.Abstractions`, which holds every interface, and `PrismAI.Agents`, the engine. Each outside dependency arrives in a package of its own, and only the host's composition root names one. As built, the adapters are `.Stores.PostgreSql`, `.PrismWorkflow`, `.PrismRag`, `.Mcp`, `.Sandbox.Container` and `.Sandbox.Remote` with the executor host `.Sandbox.Executor`; the tooling is `.Testing`, `.Conformance`, `.Evaluation`, `.Cli`, `.Server` with the operator console, and `.OpenTelemetry`; the extras are `.Declarative`, `.Tools` and, as a preview, `.Protocols.A2A`. There is no model provider package and no tokenizer package: they are Prism Gateway's. An architecture test fails the build when a dependency points the wrong way. [01](../design/01-solution-structure-and-conventions.md), sections 2 and 3 list every package and every rule.

### 5.3 Ports

| Port | Purpose | Ships with | Conformance suite |
|---|---|---|---|
| `IModelGateway`, Prism Gateway's | Models | Prism Gateway, with its Anthropic, OpenAI and Ollama providers; its scripted model for tests | Prism Gateway's `TCK-MODEL-CHAT` and `TCK-GATEWAY-TENANCY` |
| Store interfaces | Runs, the step journal, sessions, usage, tenants, audit, files | In memory; PostgreSQL | `TCK-STORE`, `TCK-TENANCY` |
| `IRunHost` | Keeps a run alive | In process; Prism AI Workflow, which also takes an agent as a workflow node | `TCK-RUNHOST` |
| `ISandboxProvider` | Runs untrusted code | A container provider; a remote provider with its executor | `TCK-SANDBOX`, `TCK-EXECUTOR` |
| `AIContextProvider`, the framework's own | Knowledge and memory | The Prism-RAG connection; any provider | — |
| `AIFunction`, the framework's own | Tools | .NET methods; MCP servers | `TCK-TOOL` |
| The outbound guard | Every destination that is not the operator's own | One guard, held to the suite's shared vectors | `TCK-GUARD` |
| Host interfaces | The tenant resolver, permissions, secrets, keys | Defaults for a single tenant and for development | — |

## 6. Runtime view

### 6.1 Anatomy of a run

![Anatomy of a run: the run is admitted; a step repeats, in which context is assembled, the model is called through the gateway, tool calls pass the tool pipeline and the step is committed; the run finishes; a run host beneath sequences the steps and parks a run that waits](images/prism-agents-run-anatomy.svg)

*Figure 4. Three pipelines around the framework's loop.*

1. **Admit.** The tenant is resolved, its policy and its quotas are checked, the agent version is built, and the run is recorded. The input then passes its guardrails. A start with an idempotency key that was seen before returns the first run. Whether a caller may start a run at all is the host application's decision, made before it calls.
2. **Step, repeatedly.** The run host asks for one step. The step assembles what the model is sent, calls the model through Prism Gateway, screens every tool call of the response, records the response and the verdicts, executes the calls that are allowed, records each result, and commits. The commit is one transaction, conditional on the run's next step, so a step that two instances attempt is committed once.
3. **Wait, when a person is needed.** A call that policy holds for approval, or a question to the user, ends the step with `Wait`. The host parks the run. Nothing is held: no thread, no connection, no lease.
4. **Finish.** The output is checked against its schema and its guardrails. The result carries the output, the events, usage and cost for the whole tree, and the reason the run ended.

A step that is interrupted runs again. The journal makes the repeat safe: a recorded model response is replayed, not requested again, and a recorded tool result is returned, not produced again. A tool that was running when the process stopped runs again with the same call identifier, which is why execution is described as at least once. The behaviours of the framework's loop that this rests on were run at the pinned versions while the design was written, and held; the [probe](../../../products/Prism-Agents/tests/Prism.Agents.FrameworkProbe/README.md) that ran them is kept with its output. [04](../design/04-agent-runtime.md), section 5 specifies the step, and [02](../design/02-domain-and-data-design.md), section 6 its writes.

### 6.2 A durable run on Prism AI Workflow

![The workflow graph of an agent run on Prism AI Workflow: a start node, a turn node that loops on itself so that every step is a superstep and a checkpoint, request ports for decisions and input, a finish node, and gate declarations per tool](../design/images/run-graph-prism-workflow.svg)

*Figure 5. An agent run as a Prism AI Workflow instance.*

Under the Prism AI Workflow host each agent version is a workflow, and each run is an instance of it. The loop is a cycle in the graph, so every step is a superstep and ends at a checkpoint. The run identifier is the instance's idempotency key, the run's tenant is the instance's tenant, and Prism AI Workflow's record is the authority for where the run stands.

| Concern | Owner |
|---|---|
| The lease, the checkpoint, resumption on any instance, retry after a process failure, the park, the drain at shutdown, the event history | Prism AI Workflow |
| The approval queue, assignees, quorum and expiry | Prism AI Workflow |
| What a step does, and the journal that makes it repeatable | Prism-Agents |
| Which calls need approval, and what the approver is shown | Prism-Agents |
| Limits across the tree of agents, usage, the final failure decision | Prism-Agents |

**Approval of a tool call.** A gate in Prism AI Workflow sits in front of a node, and an agent's tool calls happen inside one. The turn node therefore raises the approvals itself, as approvals raised from inside a node (Prism AI Workflow's FL-4), and asks the run to halt; the run parks as awaiting approval and holds no lease. The approval is stored, listed and decided in Prism AI Workflow's queue, beside the approvals of business workflows. What the queue holds is a view of the request without the tool's arguments: an approver reads those from Prism-Agents, so content stays in one place. When the last approval of the instance is settled, Prism AI Workflow wakes it, the turn is delivered again, the step replays its recorded response, and the decisions are applied. A rejection becomes the tool's result, and the run goes on. [08](../design/08-run-hosting-and-human-in-the-loop.md), section 4 specifies it, with a sequence diagram.

This shape was first derived from reading Prism AI Workflow's code. The probe then ran it on Prism AI Workflow with FL-4, and it held: among other things, a decision made in the instant before the run parks is not lost. Two edge cases are open in Prism AI Workflow, with interim measures in Prism-Agents (section 14.1).

### 6.3 When something fails

| Event | What happens | Who acts |
|---|---|---|
| A model call fails transiently | It is retried with backoff, then the fallback models are tried | Prism Gateway |
| A tool call fails | It is retried if its policy allows, then the error is returned to the model | The tool pipeline |
| A limit is reached, a guardrail blocks, the output is invalid | The run ends failed, with the reason | The run pipeline |
| The process stops mid-step | Another instance claims the run and resumes from the last checkpoint. The journal supplies what the step had recorded | The run host, then the journal |
| An instance loses its lease and commits late | Its commit finds the run's next step beyond its own, and writes nothing | The step commit |
| The host application shuts down | No new step starts. The step in flight finishes or is cancelled at the deadline. Every run stays resumable | The run host |
| A check cannot be evaluated | The operation is denied | Whichever component asked |
| A telemetry exporter or a lifecycle handler fails | Nothing: no run fails because of an optional component | — |
| Prism-RAG cannot be reached | The agent's setting decides: fail the run, which is the default, or continue without knowledge | The Prism-RAG connection |

A failure is retried at one level only. Prism Gateway retries a model call, the tool pipeline a tool call, and the run host a step, each for its own kind of failure and no other. A refusal that cannot succeed, such as a spent quota, is not retried by anyone.

## 7. Where state lives

![Where state lives: the conversation behind the framework's storage extension points, execution in the run host's stores, and what only Prism-Agents knows in its own stores, all in one PostgreSQL database with a schema per product](images/prism-agents-state.svg)

*Figure 6. Three places, each behind an interface.*

| Place | Holds | Behind |
|---|---|---|
| Conversation | Sessions, messages in order, the agent that holds the conversation | The framework's `ChatHistoryProvider` and session |
| Execution | The instance, its status and lease, checkpoints, the event history, pending requests, approvals, gate policies | The run host's stores |
| What only Prism-Agents knows | The run record, the step journal, context supplied with its sources, usage and quotas, tenant settings, the audit chain, files | Its own store interfaces |

A checkpoint holds a cursor into the journal and no content. Content is therefore in one place, where it can be encrypted, redacted and deleted. The run record is a projection of the instance: the host is the authority for status, and the record adds what the host does not know.

With PostgreSQL all three are in one database: the schema `prism_agents`, `prism_workflow` for the run host, and `prism_gateway` for the gateway's ledger of usage and cost. A backup of that database is a complete backup, and a run that was parked at the time of the backup resumes after a restore. [02](../design/02-domain-and-data-design.md) specifies the schema.

## 8. Deployment

![Three deployment shapes: embedded, with one host process and in-memory stores; a durable service of several instances on PostgreSQL with a container sandbox; and a scaled shape with API instances, run workers and a pool of sandbox executors on separate machines](images/prism-agents-deployment.svg)

*Figure 7. Deployment shapes. The agent code is the same in all three.*

| Shape | For | Needs | Durable |
|---|---|---|---|
| Embedded | Development, tests, short interactive runs | A model provider, or the scripted fake | No. A run does not survive a restart, and an approval waits in memory |
| Durable service | Most production use | PostgreSQL; a container engine if agents execute code | Yes. Any instance resumes any run |
| Scaled, code off the host | Many tenants; untrusted code kept away from tenant data | PostgreSQL; a pool of executors on separate machines | Yes |

The step from one shape to the next is a change of packages and configuration, not of agent code. A process takes a role, `All`, `Starter` or `Worker`, which decides whether it starts runs, claims them, or both. Singleton work, such as retention and the sweeps, runs under a database lock, so any number of workers may be started.

A host with no HTTP interface of its own can add the server package. Inside the Prism AI suite the host application is, in the target, Prism-RAG, and the Minimal, Standard and Scale profiles of the suite architecture are these shapes with Prism-RAG's roles added. [11](../design/11-observability-hosting-and-operations.md), sections 11 to 13 cover roles, upgrade and backup.

## 9. Tenancy and trust boundaries

![Tenancy and trust boundaries: a caller is authenticated by the host, a tenant is resolved and a permission checked; inside the host process the run context, per-tenant resources and the checks; and a named control on each boundary to model providers, tools, the sandbox, PostgreSQL and telemetry](images/prism-agents-trust-boundaries.svg)

*Figure 8. Every boundary has a named control.*

| Boundary | What crosses | Control |
|---|---|---|
| Caller to host | A request | The host authenticates. Prism-Agents resolves the tenant, and refuses the run when none is resolved |
| Tenant to tenant | Nothing | Six layers: resolution, store interfaces that require a tenant, per-tenant resources in the process, a database session setting, row-level security, database roles |
| Process to model provider, through Prism Gateway | Prompts and responses | The tenant's own credential, fetched by the gateway when needed and never placed in the model's context; TLS |
| Model to tool | A requested call | The tool pipeline: only tools the agent was given, policy, approval, guardrails, validated arguments |
| Process to a network destination | A request to an address that a model, an argument or a tenant supplied | The outbound guard: loopback, private, link-local and metadata addresses are refused, and every redirect is checked |
| Process to sandbox | Code and files | No network unless a destination is listed, no credentials, no host files, a minimum isolation level that the runtime reports |
| Person to approval | A decision | Named assignees, separation from the requester, quorum, a tenant check |
| Process to telemetry | Signals | Identifiers and sizes only, unless the deployment and the tenant both turn content capture on |

Text that a model reads is the threat that cuts across all of these: a document, a web page or a tool result can try to steer the agent. The architecture does not rely on the model resisting it. It limits what a steered agent could do, through explicit tools, risk classes, approval for what cannot be undone, and a sandbox for code. [09](../design/09-tenancy-security-and-audit.md), section 12 holds the threat model, and section 13 the SOC 2 alignment.

## 10. Technology stack

Versions are pinned in one file of the build, and are changed there and nowhere else. The table was written from Prism-RAG's runtime on 2026-12-22, which is the code that version 1.0 starts from; the rows that changed since are those the build pins on 2026-12-24, and on 2026-12-30 for model access and knowledge.

| Concern | Choice | Version | Notes |
|---|---|---|---|
| Platform | .NET, C# | .NET 11, the suite's version; SDK 11.0.100 | Tested on .NET 11, on Windows, Linux and macOS (NFR-MNT-3, revised 2026-12-23) |
| Agent loop, workflows | `Microsoft.Agents.AI`, `.Abstractions`, `.Workflows` | 1.29 or later | Decision D9. The framework probe pins the surface and the behaviours the design relies on |
| Model and tool interfaces | `Microsoft.Extensions.AI`, `.Abstractions` | 11.0.1 | |
| Model access | `PrismAI.Gateway.Abstractions` in the core; `PrismAI.Gateway` and its provider packages named by the host | 1.0.0 (1.0.0-alpha.1 until 2026-12-29), not yet released | Decision D14. The provider SDKs are in Prism Gateway's provider packages, not in Prism-Agents |
| Model Context Protocol | `ModelContextProtocol` | 2.4.1 | In `PrismAI.Agents.Mcp` only |
| Durable run host | `PrismAI.Workflow`, with its PostgreSQL stores and messaging | 1.0.0, not yet released | In `PrismAI.Agents.PrismWorkflow` only. On Agent Framework 1.29.0 and .NET 11 |
| Knowledge | `PrismAI.RAG.Client` | 1.0.0 (0.1.0 until 2026-12-29), packed from Prism-RAG's current code, the context layer; not yet released | In `PrismAI.Agents.PrismRag` only |
| Agent-to-Agent protocol | `A2A`, `A2A.AspNetCore` | 1.0.0-preview4 | In `PrismAI.Agents.Protocols.A2A` only, a preview package |
| Database | PostgreSQL, through `Npgsql` | Every major version in community support; Npgsql 11.0.0 | No extension is required. No object-relational mapper |
| Container engine | Any engine with the Docker Engine API, through `Docker.DotNet.Enhanced` | 4.3.3 | Runtimes: the engine's default, gVisor, Kata Containers |
| Telemetry | The .NET diagnostics APIs in the core; `OpenTelemetry` in the optional helper package | 1.21.0 | The core has no exporter |
| Evaluation | `Microsoft.Extensions.AI.Evaluation`, `.Quality`, `.Reporting` | 11.0.1 | In `PrismAI.Agents.Evaluation` only |
| Token counting | Prism Gateway's token counters | — | GWY-10. The core estimates |
| Serialisation | `System.Text.Json`, with source generation | In the platform | |
| Tests | xUnit v3 on Microsoft.Testing.Platform | 4.0.3 | |
| Test libraries | AwesomeAssertions, NSubstitute, Verify, CsCheck, Testcontainers, WireMock.Net, NetArchTest, BenchmarkDotNet | 9.6.0; 6.2.0; 33.7.2; 5.0.1; 4.17.0; 2.32.0; 1.4.5; 0.15.8 | All permissively licensed |
| Coverage and mutation | The Microsoft.Testing.Platform coverage extension, ReportGenerator, Stryker.NET | 18.12.0; 5.6.1; 5.1.0 | |

Not used, by decision: a model client made in Prism-Agents, and the framework's bridge packages for OpenAI and Anthropic; an object-relational mapper; an HTTP resilience library in the core; and any preview package in a package that is not itself marked as a preview.

## 11. Cross-cutting concepts

| Concept | Rule | Detail |
|---|---|---|
| Names | Packages `PrismAI.Agents.*`, namespaces `Prism.Agents.*`, configuration under `Prism:Agents:`, schema `prism_agents`, telemetry `Prism.Agents` and `prism.agents.*` | [01](../design/01-solution-structure-and-conventions.md), section 1 |
| Configuration | .NET options under one root, validated at start-up. An error names the setting and the fix. Nothing wrong is found during a run | [01](../design/01-solution-structure-and-conventions.md), section 7 |
| Errors | An operation that is refused throws an error with a stable code and a flag that says whether a retry can succeed. A run that ends returns a result with its reason | [01](../design/01-solution-structure-and-conventions.md), section 8 |
| Identifiers and time | Opaque, time-ordered identifiers. One run identifier across the components. UTC everywhere. Time comes from an injected clock, so nothing waits in a test | [01](../design/01-solution-structure-and-conventions.md), section 9 |
| Format versions | Every value that outlives a process states the version that wrote it, and a release reads what an earlier release of the same major version wrote | [02](../design/02-domain-and-data-design.md), section 2 |
| Extension | Public interfaces with capability declarations, and a conformance suite for each | [03](../design/03-extension-points-and-conformance.md) |
| Events | One contract of run events: streamed live, stored in order by the run host, and the source of lifecycle handlers, telemetry and the timeline | [04](../design/04-agent-runtime.md), section 7 |
| Telemetry | OpenTelemetry traces, metrics and logs, under the suite's names. One trace covers a run across a park. No content unless capture is turned on | [11](../design/11-observability-hosting-and-operations.md) |
| Audit | Append-only, one chain per tenant, content by hash, an export that verifies without the framework | [09](../design/09-tenancy-security-and-audit.md), section 8 |
| Content protection | Redaction before content is stored or exported; optional encryption with a key per tenant; retention and deletion that leave the audit trail intact | [02](../design/02-domain-and-data-design.md), sections 9 and 10 |
| Versions of an agent | A definition has a version, by default a hash of the definition. A run resumes only under the version it started with | [04](../design/04-agent-runtime.md), section 2.1 |

## 12. Quality attributes and their tactics

| Attribute | Tactic | Verified by |
|---|---|---|
| Isolation | The tenant as a required argument; row-level security; resources keyed by tenant; a management scope that only authorisation can open | `TCK-TENANCY` on every adapter, the run host's tables included |
| Safety of tools | Explicit tool lists; risk classes; one pipeline for every origin of a call; approval; fail closed | The authorisation matrix; the fail-closed tests; the prompt-injection fixtures |
| Safety of code | A sandbox behind a port; a minimum isolation level by policy, reported by the runtime; no network, credentials or host files | `TCK-SANDBOX` with each runtime; the escape set |
| Reliability | One step per segment; a journal; a conditional step commit; retry at one level; a timeout on every network call | The crash test at every write; the lease, shutdown and two-instance tests |
| Accountability | An audit record for every action; a hash chain per tenant; content by hash | The audit coverage, tamper and independent-verifier tests |
| Scalability | No run state in a process; leases in the database; quotas at admission; singleton work under a lock | The two-instance tests; the fairness load test |
| Performance | Nothing buffered on the streaming path; five round trips a step on PostgreSQL; caches keyed by tenant | The benchmarks on the reference deployment |
| Compatibility | Public extension points only; stable packages only; a probe that pins the surface and the behaviours of the loop | The architecture rules; the framework probe on the lowest and highest supported version |
| Operability | One dependency; roles for processes; one migration tool; health checks; settings validated at start-up | The deployment, upgrade and restore tests |
| Testability | A scripted model; record and replay; test doubles for tools, approvals and the clock; a host for tests in one call | The testing package's own tests; every sample runs in the pipeline |

[13](../design/13-test-strategy-and-quality-gates.md) defines each test, and [14](../design/14-requirements-traceability.md) names the tests that prove each requirement.

## 13. How version 1.0 comes to exist

Version 1.0 is extracted from Prism-RAG's agent runtime (decision D12). The code was read type by type for this design.

| Moves, behind small adapters | New, because Prism-RAG has no counterpart | Rewritten, each with a recorded reason |
|---|---|---|
| The tool result policy and timeouts | The step journal, replay, and one step per segment | The run service and built-in host, which the suite retires |
| The MCP client | The run-host port, and approvals raised from inside a step; the agent node | Model access, now above Prism Gateway |
| | A budget over a tree of runs | |
| The sandbox port, both providers and their kit | Guardrails; risk classes; validation at call time | Sandbox selection |
| The hash-chained audit log, with one change: a chain per tenant | Tenancy as a concept of the library: settings, quotas, a resolver, database policies | Persistence, from an object-relational mapper to keyed SQL |
| The outbound guard and its vectors | The store interfaces and the file store | The sandbox executor, over the container provider |
| The scripted model, cassettes, the conformance base classes, the framework probe | Sandbox sessions, isolation levels, the network list | |

Prism-RAG's model gateway, its decorators, its three provider clients, its resolver and its retry did not move here: they went to Prism Gateway, which also took prices and cost (decision D14). The order followed the suite's simplification plan, which draft 0.4 revised for Prism Gateway. Prism AI Workflow gained its PostgreSQL stores and messaging, approvals raised from inside a node and erasure, and moved to Agent Framework 1.29 (its FL-1 to FL-13). Prism Gateway was built as 1.0.0-alpha.1. A probe ran an agent with an approved tool on Prism AI Workflow. Prism-Agents was then built on both, against Prism-RAG's current code by the owner's decision of 2026-12-23, without waiting for Prism-RAG's release 1.0. Each extracted part first passes the kit it passed in Prism-RAG, and is checked again when that release is made. [01](../design/01-solution-structure-and-conventions.md), section 11 has the full account.

*Revised 2026-12-30:* that release is not made. Before anything was released, the owner decided that Prism-RAG is the suite's context layer; its agent runtime, sandbox, run host and model gateway are gone from it, and it obtains its models through Prism Gateway. The code the extraction ran against is kept under the tag `prism-rag-platform-fixed-point`, whose `src` and `tests` trees are the ones the extraction read, so the check "when that release is made" has nothing further to compare against: the check of 2026-12-24 against that code stands ([the parity record](../implementation/records/wp-9.5-prism-rag-parity.md), section 9). Prism Gateway and Prism-Agents carry version 1.0.0 in the source since 2026-12-29, and neither is released.

## 14. Risks and open points

### 14.1 Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| Edge cases of durable approvals in Prism AI Workflow | A port request raised again by a replayed superstep gets a new identity, so an answer given in that window lands on the stale request; and a resumed port approval that never finished was seen about once in 4,000 runs under load | Recorded for Prism AI Workflow (`PW-REQ-REPLAY`, `PW-FL4`). The host answers the newest request and closes the older one, marked in the code |
| Prism AI Workflow differs from the suite in two places | Its row-level security uses its own session settings, and a source that cannot serve a run's version during a rolling upgrade uses up the run's attempts | Recorded for Prism AI Workflow (`PW-TENANCY`, `PW-ELSEWHERE`). Isolation holds under its own settings; an interim store keeps the attempt count, marked in the code |
| Prism Gateway is not released | Prism-Agents is built against its packages from the local feed (1.0.0-alpha.1 until 2026-12-29, 1.0.0 since), and a model descriptor does not yet say which tools a provider runs itself | Prism Gateway releases first on the suite's train. A host registers the hosted-tool support in the meantime (`GW-HOSTED`) |
| The extraction is about half new work | The requirements expect that most of the code exists | Section 13 says what is new. The sizing should be revisited before the work is planned |
| Agent Framework moves every ten days | The design relies on specific members and on behaviours of the framework's loop | The probe pins each and fails the build. It also runs Prism AI Workflow's cases, which fail when a lifecycle hook its adapter reaches by reflection is renamed |
| One experimental part of the framework is used | The compaction strategies are in a stable package and marked experimental | They are behind one adapter file, and no experimental type is in a public signature |
| At-least-once execution | A tool that changes state may run twice if the process stops while it runs | A stable call identifier is passed to every tool, a state-changing call is marked before it starts, and the documentation tells tool authors to use the identifier |
| Exact arguments at rest while a call waits | A call that waits for approval keeps its arguments unredacted so that it can run | Only where encryption is on, bound to the row, and replaced on commit |
| Performance targets are unmeasured | The budgets are proposals | The reference deployment and its benchmarks, before the numbers are promised |

### 14.2 Positions that the owner has not yet confirmed

The design is written as if each stands, so that it can be reviewed as a whole. [12](../design/12-architecture-decision-records.md) marks them Proposed.

| Position | Record |
|---|---|
| The names of packages, namespaces, the schema and the tool | ADR-003 |
| One step per segment over a journal | ADR-004 |
| Tool-call approvals raised from inside the step, as the probe confirmed on Prism AI Workflow's FL-4 | ADR-006 |
| Row-level security on one set of tables as the default tenancy model | ADR-009; open question 3 |
| The audit trail chained per tenant | ADR-010 |
| Prism-Agents owns the remote sandbox protocol | ADR-012; open question 1 |
| The time limit counts active time, not time spent waiting | ADR-023 |
| Sandboxed code cannot call host tools in version 1.0 | ADR-024 |
| An experimental part of a stable framework package may be used behind an adapter | ADR-021 |

[14](../design/14-requirements-traceability.md), section 6 gives the design's position on each of the six open questions of the requirements, and section 8 lists twenty changes that it proposes to the requirements.

## 15. Sources

- Prism-Agents: [system requirements](../product/requirements/system-requirements.md), draft 0.9, the [design documents](../design/README.md) and the [implementation status](../implementation/STATUS.md).
- The Prism AI suite: [strategic product architecture](../../architecture/prism-suite-architecture.md) and [simplification plan](../../design-changes/prism-suite-simplification-plan.md), both draft 0.4.
- Prism Gateway: its [architecture](../../Prism-Gateway/architecture/prism-gateway-architecture.md) and [README](../../../products/Prism-Gateway/README.md).
- Prism AI Workflow: its [README](../../../products/Prism-Workflow/README.md), [wiki](../../../products/Prism-Workflow/docs/wiki.md) and [changelog](../../../products/Prism-Workflow/CHANGELOG.md), and its source at commit `1a52965` and, for FL-1 to FL-13, at `c8cb9602`.
- Prism-RAG as it was first built: its design documents (`products/Prism-RAG/docs/design/README.md`), in particular the AI runtime (`products/Prism-RAG/docs/design/04-ai-runtime-agent-framework.md`), and the source of its agent runtime. *Revised 2026-12-30:* these documents and that source are no longer in the tree. They are kept under the tag `prism-rag-platform-fixed-point`; Prism-RAG's design is now that of the context layer ([`products/Prism-RAG/design`](../../../products/Prism-RAG/design/README.md)).
- Microsoft Agent Framework for .NET and `Microsoft.Extensions.AI`, examined at versions 1.28.0 and 11.0.1.
