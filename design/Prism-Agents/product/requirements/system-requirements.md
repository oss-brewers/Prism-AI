# Prism-Agents System Requirements

| | |
|---|---|
| Status | Draft 0.11 |
| Date | 2026-12-30 |
| Scope | Version 1.0 of the framework |

## 1. Purpose

Prism-Agents is an open-source .NET framework for building AI agents: programs in which a language model pursues a goal over several steps by calling tools, reading the results and deciding what to do next.

It is built on Microsoft Agent Framework (MAF), which supplies the agent loop, the model and tool interfaces, workflows and telemetry. Prism-Agents adds what a multi-tenant production service needs on top of MAF: tenant isolation, run limits and budgets, tool, approval and guardrail policy, an audit record, sandboxed code execution, and a connection to Prism-RAG for knowledge and memory. It builds no durable run engine: durable runs and their approvals are hosted on Prism AI Workflow. It builds no model gateway: model access is provided by Prism Gateway, a component that every Prism product uses (sections 7.2 and 7.19). Version 1.0 is not written from nothing: it is extracted from the agent runtime that Prism-RAG was first built with (decision D12, as revised on 2026-12-30).

Prism-Agents is one of three Prism products built on .NET and MAF, and the [suite architecture](../../../architecture/prism-suite-architecture.md) says how they fit together. Prism-RAG supplies knowledge (section 7.5). Prism AI Workflow is the durable workflow host, and Prism-Agents runs on it (sections 7.7, 7.9 and 7.18).

The framework is a set of libraries that a host application embeds. This document states what the framework must do and how well it must do it. It fixes a design choice only where a decision in section 2 does.

## 2. Decisions

These decisions were taken on 2026-12-22. Section 13 lists the questions that are still open.

| # | Decision | Where it shows |
|---|---|---|
| D1 | The framework targets .NET and is built on Microsoft Agent Framework. It uses MAF's abstractions and extension points and does not duplicate them. | Section 6; MDL-1, TOOL-1, NFR-MNT-3 |
| D2 | Version 1.0 supports three model providers: Anthropic, OpenAI and, for local models, Ollama. | MDL-2, MDL-10 |
| D3 | State is persisted through MAF's storage extension points, the run host's stores and the stores of Prism-Agents. PostgreSQL is the default durable store for all three. | Section 7.8; MEM-1 |
| D4 | The framework is open source under the Apache License 2.0. | Section 8.6; OBS-5 |
| D5 | The framework is multi-tenant by design. | Section 7.10; MEM-7, SEC-6 |
| D6 | Code execution ships in version 1.0. Code runs in a sandbox behind a provider interface, with the two providers that section 10 selects: a container provider and a remote provider. | Sections 7.12 and 10; SEC-5 |
| D7 | No compliance regime is mandatory. SOC 2 is the target: the framework supplies the controls that an operator needs for a SOC 2 examination. | Section 9 |
| D8 | Agents can use Prism-RAG as their context layer. The connection is required for version 1.0, and it reaches Prism-RAG over its public API and MCP server. | Section 7.5 |
| D9 | The minimum MAF version is 1.29. Prism-RAG moves to 1.29 as well, so both products build on the same MAF version. | PLT-5 |
| D10 | The product is named Prism-Agents. | Throughout |
| D11 | Durable runs are hosted on Prism AI Workflow, behind a run-host port. Prism-Agents builds no durable run host of its own, and its approvals are Prism AI Workflow approvals. | Sections 7.7, 7.9 and 7.18 |
| D12 | Version 1.0 is built by extraction from the agent runtime of Prism-RAG, after Prism-RAG 1.0 has shipped. This document is the acceptance test for the extracted code. *Revised 2026-12-30:* the condition "after Prism-RAG 1.0 has shipped" no longer applies. Before anything was released, the owner decided that Prism-RAG is the suite's context layer, so no Prism-RAG 1.0 is released as the platform it was first built as. The extraction's source is Prism-RAG's code before that change: the extraction ran against it at commit `dfcd05ab` by the owner's decision of 2026-12-23, and its sources and tests are the ones kept under the tag `prism-rag-platform-fixed-point`. | PLT-11 to PLT-13 |
| D13 | The names of the Prism AI suite contract are used for telemetry and configuration. Prism-RAG adopts them before its release 1.0, and Prism-Agents from the start. | PLT-10 |
| D14 | Model access is provided by Prism Gateway, a component of its own that every Prism product uses. Prism-Agents builds no model gateway: it reaches models through Prism Gateway, and adds only what belongs to a run. | Sections 7.2 and 7.19 |

## 3. Terms

| Term | Meaning |
|---|---|
| Agent | A configured unit made of a model, instructions, tools and policies, which pursues a goal over one or more steps. |
| Run | One execution of an agent, from an input to a terminal state. |
| Step | One model call plus the tool calls that the model's response requests. |
| Tool | A capability that the model can call, with a declared name, description and input schema. |
| Session | The ordered history of messages and events that successive runs share. |
| Checkpoint | A persisted snapshot of a run's state, from which the run can resume. |
| Guardrail | A check on input, output or a tool call that can allow, change, block or escalate it. |
| Handoff | Transfer of control of a conversation from one agent to another. |
| Delegation | A call from one agent to another that returns a result to the caller. |
| Host | The application that embeds the framework. |
| Provider | A service or runtime that serves a language model. |
| Tenant | An organisation or other isolated customer of the host. Every piece of data that the framework keeps belongs to one tenant. |
| Context provider | A component that adds knowledge or memory to what the model is sent, before a model call. MAF defines the interface. |
| Context layer | The context providers and retrieval tools that give an agent knowledge and memory from outside the conversation. |
| Store adapter | An implementation of the framework's storage interfaces for one database. |
| Sandbox | An isolated environment in which code written by a model or a user runs. |
| MAF | Microsoft Agent Framework for .NET. |
| Prism-RAG | A knowledge platform built on .NET, MAF and PostgreSQL. It offers retrieval with citations, and memory, through its REST API, its .NET client and its MCP server. Its tenancy boundary is the workspace. |
| Prism AI Workflow | A durable workflow runtime and host built on MAF workflows. It keeps a workflow instance alive across restarts, with leases, checkpoints, approval gates and an event history. |
| Prism Gateway | The component of the Prism AI suite through which every Prism product reaches a language model. It is a set of .NET libraries built on Microsoft.Extensions.AI, and supplies provider access, a tenant's own credentials, capability checks, retry and fallback, rate limits, usage, cost and quotas. |
| Run host | The component that keeps a run alive: it starts the run, records its checkpoints, parks it while it waits, and resumes it after a failure. Prism-Agents defines the interface and ships two: an in-process host without durability, and a host on Prism AI Workflow. |
| Instance | Prism AI Workflow's record of one run. |

## 4. Users

| User | What they need from the framework |
|---|---|
| Agent developer | Define agents and tools, run them, test them, and debug a run that went wrong. |
| Extension author | Add a model provider, store adapter, guardrail, sandbox provider or tool package without changing the core. |
| Operator | Deploy, scale, monitor and cap the cost of agents in production. |
| Tenant administrator | Set a tenant's models, tools, limits and policy, and review its audit record. |
| Security reviewer | See what an agent is allowed to do, and audit what it did. |
| End user | Not a direct user. Interacts through the host, and approves or answers when the agent asks. |

## 5. Conventions

Each requirement has an identifier and a priority:

- **Must**: required for version 1.0.
- **Should**: expected in 1.0, and may slip to a later 1.x release with a recorded reason.
- **Could**: wanted, and not planned for 1.0.

Identifiers are stable. A requirement keeps its identifier when its wording changes, and the identifier of a removed requirement is not reused. Section 14 lists what each draft changed.

In sections 7.7 and 7.9 a column names who delivers each requirement when the Prism AI Workflow host is used: Prism AI Workflow, Prism-Agents, or both. In section 7.2 a column of the same kind names Prism Gateway, Prism-Agents, or both.

Every requirement is verified by an automated test unless it says otherwise. Numeric targets in section 8 are proposals to confirm against a prototype.

## 6. Platform

Prism-Agents is a layer on MAF, not a second agent engine. MAF releases a minor version roughly every ten days (1.19 in late August 2026, 1.29 on 7 December 2026), so staying compatible is a standing cost. PLT-4, PLT-5 and PLT-8 exist to contain it.

| ID | Requirement | Priority |
|---|---|---|
| PLT-1 | An agent built with Prism-Agents is a MAF agent. It can be used wherever MAF accepts an agent: in a workflow, as a tool of another agent, and behind MAF's hosting integrations. | Must |
| PLT-2 | Where MAF or Microsoft.Extensions.AI defines an abstraction, Prism-Agents uses it and defines no parallel one. Models are `IChatClient`, tools are `AIFunction`, context sources are `AIContextProvider`, history stores are `ChatHistoryProvider`, and workflow checkpoints use MAF's checkpoint store. Verified by an architecture test. | Must |
| PLT-3 | Prism-Agents extends MAF only through MAF's public extension points. It does not fork MAF, patch it or reach into its internals. | Must |
| PLT-4 | Core packages depend only on stable releases of MAF and Microsoft.Extensions.AI. A feature that needs a preview package ships in a separate package that is marked as preview. | Must |
| PLT-5 | Each release states the range of MAF versions it supports and is tested against the lowest and the highest version in that range. For version 1.0 the lowest is MAF 1.29. | Must |
| PLT-6 | Prism-Agents integrates with the .NET generic host: services are registered through dependency injection, settings are bound from .NET configuration and validated as options, and logs go through `ILogger`. | Must |
| PLT-7 | Every operation that performs I/O is asynchronous and accepts a cancellation token. | Must |
| PLT-8 | A probe project compiles and runs against the pinned MAF version, and fails the build when a MAF type or behaviour that Prism-Agents relies on has changed. | Should |
| PLT-9 | The run controls of Prism-Agents (tenancy, limits, policy and audit) can be applied to an existing MAF agent without rewriting it. | Should |
| PLT-10 | Prism-Agents uses the names of the Prism AI suite contract: the service name `prism-agents`, the attributes `prism.tenant.id`, `prism.run.id` and `prism.session.id`, metric names that start with `prism.agents.`, and configuration keys under `Prism:Agents:`. | Must |
| PLT-11 | Version 1.0 starts from the code of Prism-RAG's agent runtime as released in Prism-RAG 1.0: tool governance, the MCP client, the sandbox and the audit chain. The model gateway pipeline of that runtime is extracted into Prism Gateway, and not into Prism-Agents (decision D14). A part is rewritten only when moving it is shown to cost more, and the reason is recorded. Verified by review. *Revised 2026-12-30:* for "as released in Prism-RAG 1.0" read: as it stood before Prism-RAG's change into the context layer, kept under the tag `prism-rag-platform-fixed-point` (decision D12, as revised). | Must |
| PLT-12 | Each extracted part passes the conformance kit that it passed in Prism-RAG. | Must |
| PLT-13 | Prism-RAG can run its assistants and canvas agents on Prism-Agents with no change in their behaviour. Verified by Prism-RAG's own test suites. *Revised 2026-12-30:* Prism-RAG no longer has assistants or canvas agents. In its change into the context layer, decided before any release, they moved to Prism AI Studio, and its agent runtime, sandbox and run host were removed (its work packages C3.2, C3.3 and C3.6); Prism-RAG references no Prism-Agents package. The requirement has no subject in Prism-RAG any more (open question 7). | Should |

The table below shows where each capability comes from. It was drawn from the MAF documentation current at version 1.29 and the Prism AI Workflow documentation at version 1.1, and is to be confirmed against the pinned versions when design starts. Most of the last column already exists in Prism-RAG's runtime, and is extracted, not written (decision D12).

| Area | MAF and Microsoft.Extensions.AI supply | Prism AI Workflow supplies | Prism-Agents adds |
|---|---|---|---|
| Agent loop | The chat-client agent and the function-invoking chat client | Nothing | Run limits and budgets, loop detection, the durable record of each model response and tool result |
| Models | `IChatClient` and the provider clients | Nothing | The budget of a run, and the capability check when an agent is built |
| Tools | `AIFunction`, MCP client tools, approval-required functions | Nothing | Risk classes, policy, result size limits, the outbound network guard |
| Context | `AIContextProvider`, `ChatHistoryProvider`, compaction strategies | Nothing | A PostgreSQL history provider, the Prism-RAG context providers |
| Orchestration | Workflows, handoff, agent as a tool | Nothing | Limits across the tree of agents, attribution of events |
| Run hosting | Workflow checkpoints, requests that pause a workflow | Instances, leases, checkpointed resumption, retries, parked requests, graceful drain, idempotent starts | The run-host port, the in-process host, the mapping of a run to an instance |
| Human in the loop | Tool approval requests | Approval gates with assignees, quorum, expiry, escalation and segregation of duties; tenant policy with locked floors; the approval queue | The policy that decides which tool calls need approval, and what the approver is shown |
| Events | The workflow event stream | A sequenced event history for each instance, and a live stream | The run event contract and the lifecycle handlers |
| Telemetry | OpenTelemetry instrumentation for agents and model calls | Instrumentation for workflows and executors | Tenant attributes, the audit record |
| Stores | Nothing | Store interfaces with contracts; in-memory and SQL Server implementations | PostgreSQL implementations, and stores for what only Prism-Agents holds |
| Tenancy, quotas, audit, sandbox | Nothing | The tenant on instances, approvals and gate policies | Everything else |

Prism Gateway is not a column of this table. For models it supplies the providers, retry and fallback, the price table and credentials per tenant, and with them the token and cost metrics of a model call and a tenant's quotas for tokens and cost (decision D14; section 7.19).

## 7. Functional requirements

### 7.1 Agent definition and execution

| ID | Requirement | Priority |
|---|---|---|
| AGT-1 | A developer can define an agent from a name, instructions, a model, a set of tools, guardrails, an optional output schema and run limits. | Must |
| AGT-2 | The framework runs the agent loop: it calls the model, executes the tool calls the model requests, returns the results to the model, and repeats until a terminal condition is met. | Must |
| AGT-3 | A run ends on any of: a final answer, the step limit, the token or cost budget, the wall-clock timeout, cancellation, or an unrecoverable error. The run result states which one ended it. | Must |
| AGT-4 | Every run has finite default limits for steps, tokens and wall-clock time. A developer can change them and cannot remove them by omission. | Must |
| AGT-5 | A caller can receive a run as a stream of events: text deltas, tool call start and finish, guardrail verdicts, handoffs and state changes. | Must |
| AGT-6 | A caller can cancel a run in progress. The framework then issues no further model or tool calls and passes the cancellation signal to those in flight. | Must |
| AGT-7 | When an output schema is declared, the framework validates the final output against it and asks the model to repair an invalid output, up to a configurable number of attempts. | Must |
| AGT-8 | When one model response requests several tool calls, the framework can execute them concurrently, up to a configurable limit, and returns each result matched to its call. | Should |
| AGT-9 | A developer can register hooks before and after a run, a model call and a tool call. A hook can observe, change or veto the operation. | Must |
| AGT-10 | The run result contains the final output, the full event history, token usage per model call, the estimated cost and the reason the run ended. | Must |
| AGT-11 | The framework passes image and file inputs to models that accept them, and rejects them before the run starts for models that do not. | Should |
| AGT-12 | A run has a status from a fixed, documented set: pending, running, waiting for approval, waiting for input, suspended, completed, failed and cancelled. The run host is the authority for it. The framework refuses an operation that the status does not allow. | Must |
| AGT-13 | A host can read a run by its identifier and list runs by tenant, session, status and time, in pages. | Must |
| AGT-14 | A caller can supply an idempotency key when it starts a run. A second start with the same key in the same tenant returns the first run and starts nothing. | Should |
| AGT-15 | The framework ends a run that repeats the same tool call with the same arguments a configurable number of times in a row. The default is three. The run result gives this as the reason. | Should |
| AGT-16 | An agent definition carries a version. The run record stores the agent's name and version, and a hash of the configuration in effect. A durable run resumes under the version it started with (STA-16). | Must |
| AGT-17 | A run can be started in a dry-run mode, in which tools classed as state-changing or destructive are not executed and report the call they would have made. | Could |

### 7.2 Model providers

Models are reached through Prism Gateway (decision D14). Prism-Agents builds no provider package, no retry of a model call and no price table. The column names who delivers each requirement: Prism Gateway, Prism-Agents, or both. Section 7.19 lists what Prism-Agents needs of Prism Gateway.

| ID | Requirement | Delivered by | Priority |
|---|---|---|---|
| MDL-1 | Agent code depends on one provider-neutral model interface, `IChatClient` from Microsoft.Extensions.AI, which covers messages, tool calling, streaming and usage reporting. | Prism-Agents | Must |
| MDL-2 | Version 1.0 supports Anthropic, OpenAI and Ollama, through the provider packages of Prism Gateway. Ollama is the option for models that run locally. | Prism Gateway | Must |
| MDL-3 | A third party can add a provider as a separate package of Prism Gateway, without changing the core of either product. | Prism Gateway | Must |
| MDL-4 | Each provider declares its model's capabilities: tool calling, structured output, image input, context window size and prompt caching. The framework rejects an agent configuration that needs a missing capability when the agent is built, not during a run. Capabilities are declared per model, because models served by Ollama differ in what they support. | Both | Should |
| MDL-5 | Transient provider failures (rate limits, timeouts and server errors) are retried with exponential backoff and jitter, a provider's retry-after value is honoured, and the policy is configurable. No retry goes beyond the time that the run has left. | Prism Gateway | Must |
| MDL-6 | A developer can configure an ordered list of fallback models for an agent. Prism-Agents passes the list with each model call, and Prism Gateway uses it when the primary model fails after its retries. | Both | Should |
| MDL-7 | Model parameters can be set per agent and overridden per run. | Prism-Agents | Must |
| MDL-8 | The token usage that the provider returns for each call is reported, and cost is derived from a price table that the operator can edit. Prism Gateway reports the usage and derives the cost, and the run result carries them. | Both | Must |
| MDL-9 | Provider prompt caching is used where the provider declares it. | Prism Gateway | Could |
| MDL-10 | Each supported provider passes one conformance suite, published by Prism Gateway, that covers tool calling, streaming, structured output, usage reporting, cancellation and error mapping (EXT-7). For Ollama the suite runs against a named reference model. | Prism Gateway | Must |

### 7.3 Tools

| ID | Requirement | Priority |
|---|---|---|
| TOOL-1 | A developer can register a .NET method as a tool. The framework derives the name, description and input schema from the method's signature and its description attributes, and accepts an explicit schema instead. | Must |
| TOOL-2 | The framework validates tool arguments against the schema before the tool runs. A validation failure goes back to the model as a tool result and does not end the run. | Must |
| TOOL-3 | An error raised by a tool is caught and returned to the model as an error result. A developer can mark a tool so that its errors end the run instead. | Must |
| TOOL-4 | Each tool has a timeout and a retry policy, with framework defaults. | Must |
| TOOL-5 | The framework can connect to Model Context Protocol (MCP) servers over stdio and streamable HTTP, and expose their tools to an agent like any other tool. | Must |
| TOOL-6 | Each tool declares a risk class: read-only, state-changing, or destructive or externally visible. Approval and guardrail policies can be written against the class. | Must |
| TOOL-7 | A tool receives a run context holding the tenant, the end user's identity, the session, the cancellation signal and a logger. The context is never shown to the model. | Must |
| TOOL-8 | When a tool result is larger than a configurable limit, the framework truncates it or stores it out of band, and tells the model that it did so. | Should |
| TOOL-9 | The set of tools available to an agent can change per run and per step. | Should |
| TOOL-10 | An optional package provides common tools: HTTP fetch and file access. Code execution is specified in section 7.12. | Could |

### 7.4 Memory and context

| ID | Requirement | Priority |
|---|---|---|
| MEM-1 | Session history is kept in a pluggable store. Version 1.0 ships an in-memory store and a PostgreSQL store (section 7.8). | Must |
| MEM-2 | The framework detects when the history approaches the model's context limit and applies a configurable strategy: drop the oldest content, summarise it, or run a developer-supplied strategy. | Must |
| MEM-3 | No context strategy separates a tool call from its result or removes the system instructions. | Must |
| MEM-4 | Long-term memory persists across sessions, is scoped by tenant, user and agent, and reaches the agent through MAF context providers. | Should |
| MEM-5 | Retrieval-augmented generation reaches the agent through MAF context providers and tools. Prism-RAG is the first source supported (section 7.5). Connections to other sources are separate packages. | Should |
| MEM-6 | Deleting a session, or a user's memory, removes all data that the framework's stores hold for it, including checkpoints and files. Audit records remain (SEC-13). | Must |
| MEM-7 | Data in one tenant's scope cannot be read from a run in another tenant's scope. Section 7.10 says how. | Must |

### 7.5 Prism-RAG context layer

Prism-RAG's context layer gives an agent passages retrieved from a tenant's documents, with the source of each passage, and memory. Prism-Agents consumes it through Prism-RAG's public interfaces: the REST API with its .NET client, and the MCP server. It implements no retrieval of its own. The connection is required for version 1.0 (decision D8), so version 1.0 depends on a Prism-RAG version that offers the retrieval routes.

| ID | Requirement | Priority |
|---|---|---|
| CTX-1 | An agent accepts any MAF context provider. What a provider supplies counts against the token budget (MEM-2), is recorded with its source (SEC-3), passes the redaction step (SEC-8) and appears in traces like any other context. | Must |
| CTX-2 | A separate package connects an agent to a Prism-RAG deployment over its public API and MCP server, in two ways that a developer can combine: a context provider that retrieves passages for the current message before the model is called, and retrieval tools that the model calls when it chooses to (retrieve, read chunks, list datasets, list documents, search metadata). | Must |
| CTX-3 | A developer sets, per agent, the datasets to search, the retrieval settings that Prism-RAG accepts (for example the number of passages, the similarity threshold, the rerank model and a metadata filter) and the token budget for passages. Prism-Agents passes the settings on and does no retrieval or ranking of its own. | Must |
| CTX-4 | Each Prism-Agents tenant is configured with its own Prism-RAG endpoint, workspace and credential, and the credential is held by the secret provider. A run can use only the configuration of its own tenant. | Must |
| CTX-5 | When the host supplies the end user's Prism-RAG access token, retrieval runs as that user, so that Prism-RAG's dataset permissions and document access lists apply. Otherwise retrieval runs under the tenant's API key. The audit record states which identity was used. | Must |
| CTX-6 | When retrieval is offered as tools, the model can name only the datasets that are configured for the agent. | Must |
| CTX-7 | Each passage keeps the source reference that Prism-RAG returns: dataset, document, chunk, pages or positions, and score. The run result lists the sources supplied at each step. | Must |
| CTX-8 | Passages are given to the model numbered, with instructions to cite them. A citation in the answer that names a passage not supplied in the run is removed, and the run result carries the remaining citations as structured data. | Should |
| CTX-9 | Prism-RAG memory can serve as an agent's long-term memory (MEM-4): matching items are retrieved before the model is called, and the exchange is sent for storage afterwards. Deleting a user's memory in Prism-Agents (MEM-6) also forgets it in Prism-RAG. | Should |
| CTX-10 | Each call to Prism-RAG has a timeout and follows the retry policy for tools (TOOL-4). When Prism-RAG cannot be reached, the agent's setting decides what happens: the run fails, which is the default, or it continues without the passages and records that in the run result and the trace. | Must |
| CTX-11 | Each retrieval produces a trace span and an audit record with the tenant, the identity used, the datasets and the number of passages. Passage text is recorded only where content capture is on (OBS-4). | Must |
| CTX-12 | The core packages do not depend on Prism-RAG, and Prism-Agents works without it. The connecting package states which versions of Prism-RAG's API it supports and is tested against that API's published description. | Must |
| CTX-13 | When Prism-Agents runs inside a Prism-RAG host, Prism-RAG's own context providers can be attached to an agent directly, with no network call. | Could |

### 7.6 Multi-agent orchestration

| ID | Requirement | Priority |
|---|---|---|
| ORC-1 | An agent can hand off a conversation to another agent, which continues with the conversation history. | Must |
| ORC-2 | An agent can delegate a task to another agent as a tool call. The delegate runs with its own context and returns only its result to the caller. | Must |
| ORC-3 | A developer can compose agents and plain functions into a deterministic workflow in code, using sequence, branch, loop, and parallel fan-out and fan-in. | Should |
| ORC-4 | Budgets, the timeout and cancellation apply to the whole tree of agents that a run starts, not to each agent separately. | Must |
| ORC-5 | Delegation depth and the total number of agents in one run have configurable, finite defaults. | Must |
| ORC-6 | Every event names the agent that produced it and that agent's parent. | Must |
| ORC-7 | An agent can call, and be called by, agents in other processes through an open agent-to-agent protocol. | Could |

### 7.7 Run hosting and durability

A run host keeps a run alive. Prism-Agents defines the port and ships two hosts (decision D11). The in-process host runs an agent in the caller's process, with no durability, for development, tests and short interactive runs. The Prism AI Workflow host makes each run a Prism AI Workflow instance, and Prism AI Workflow then owns the lease, the checkpoints, the wait and the resumption. Prism-Agents builds no durable host of its own.

| ID | Requirement | Delivered by | Priority |
|---|---|---|---|
| STA-1 | Under a durable host, every step ends at a checkpoint. A run is shaped so that the run host records one after each step. | Both | Must |
| STA-2 | After a process failure, a run resumes from its last checkpoint, on any instance of the host application. Steps that completed before that checkpoint do not run again. | Prism AI Workflow | Must |
| STA-3 | A run that is waiting for outside input (an approval or an answer) holds no thread, connection, process or lease, and can wait indefinitely. | Prism AI Workflow | Must |
| STA-4 | Execution is at least once: a tool call that was running when a process failed may run again. Each tool call therefore has a unique identifier that is stable across a resume and is passed to the tool, so that a tool can recognise a repeat. | Prism-Agents | Must |
| STA-5 | State that Prism-Agents places in a checkpoint or a store carries a format version. A release can read state written by any earlier release with the same major version. | Prism-Agents | Should |
| STA-6 | A running run holds a lease that its instance renews. When the lease expires, another instance can resume the run from its last checkpoint. The lease period is configurable and finite. | Prism AI Workflow | Must |
| STA-7 | When the host application shuts down, the run host starts no new step, lets the step in progress finish or cancels it at the shutdown deadline, and leaves every run resumable. | Prism AI Workflow | Must |
| STA-8 | Prism-Agents raises lifecycle events to handlers that the host application registers: run started, suspended, resumed, completed, failed and cancelled, and approval requested and decided. Under a durable host the events are read from the run host's event history, so each is delivered at least once, including after a restart, and carries a stable identifier so that a handler can ignore a repeat. | Both | Must |
| STA-9 | A checkpoint that fails validation of its format version or its integrity is rejected and reported. A run is never resumed from it. | Both | Should |
| STA-10 | The run host is a port: one interface for starting a run, parking it, resuming it, cancelling it, and reading its status and its events. Prism-Agents reaches durability through this port and nothing else, and a run host has a conformance suite (EXT-7). | Prism-Agents | Must |
| STA-11 | Version 1.0 ships two run hosts. The in-process host needs no service and gives no durability. The Prism AI Workflow host runs each run as a Prism AI Workflow instance, and ships as a separate package, so that the core does not depend on Prism AI Workflow (EXT-2). Prism-Agents builds no other durable host. | Prism-Agents | Must |
| STA-12 | With the Prism AI Workflow host, the run identifier is the idempotency key of the instance, the run's tenant is the instance's tenant, and Prism AI Workflow's record is the authority for the run's execution state. The run record of Prism-Agents is a projection of it, and adds what Prism AI Workflow does not hold: the agent and its version, the session, usage, and the reason the run ended. | Both | Must |
| STA-13 | The model's response for a step is made durable before any tool call that it requests is executed. A resumed run executes the same calls with the same identifiers, and does not ask the model again for a step that it has already answered. | Prism-Agents | Must |
| STA-14 | The result of a tool call is recorded when the call returns. A resumed run reuses a recorded result and does not execute that call again. | Prism-Agents | Must |
| STA-15 | A failure is retried at one level only. Prism-Agents retries a model call or a tool call inside its step (MDL-5, TOOL-4). The run host retries a step only after a failure of the process or of the host itself, and never retries a failure that Prism-Agents has classed as final. | Both | Must |
| STA-16 | A version of an agent definition does not change once a run has started under it, and it stays resolvable on every instance for as long as such a run can resume. A run whose version can no longer be resolved ends with a reason of its own and is not resumed under another version. | Both | Must |
| STA-17 | The Prism AI Workflow host embeds Prism AI Workflow's runtime without exposing Prism AI Workflow's HTTP routes or its control plane. A host application can map them when it wants Prism AI Workflow's operations interface. | Both | Must |

### 7.8 Storage

State is held in three places, each behind an interface. PostgreSQL implements all three by default (decision D3).

| ID | Requirement | Priority |
|---|---|---|
| STO-1 | Conversation history and sessions are persisted through MAF's storage extension points. The execution state of a run (instances, checkpoints, events, requests, approvals and gate policies) is persisted in the run host's stores. What only Prism-Agents knows (the run record, the model responses and tool results of STA-13 and STA-14, usage, tenant settings, audit records and files) is persisted through store interfaces of its own. | Must |
| STO-2 | Version 1.0 ships in-memory implementations of all three for development and tests, and PostgreSQL implementations, which are the default for durable use. An implementation for another database can be added as a separate package (EXT-1). | Must |
| STO-3 | PostgreSQL is the only service that a durable deployment needs besides a model provider. This holds with the Prism AI Workflow host too: its stores, the signals between its instances and the relay of live events work on PostgreSQL alone. Redis and RabbitMQ stay optional. | Must |
| STO-4 | The PostgreSQL implementations support every PostgreSQL major version that is in community support when a release ships. They require no extension that mainstream managed PostgreSQL services lack. | Must |
| STO-5 | The records that Prism-Agents writes for a step are committed in one transaction and are keyed by the step, so that a step that runs again after a failure replaces its records and does not duplicate them. | Must |
| STO-6 | Schema changes ship as versioned migrations, for the tables of Prism-Agents and of the run host alike. One tool applies them under a privileged database role, so that the role the framework runs under cannot change the schema. An instance refuses to start against a schema version that it does not support. | Must |
| STO-7 | Instances of two consecutive minor versions can run against the same database during a rolling upgrade. | Should |
| STO-8 | The PostgreSQL implementations of Prism AI Workflow's stores pass Prism AI Workflow's own store contracts and the tenant isolation suite of Prism-Agents (TEN-11). All of the tables live in one database, so that one backup covers them (NFR-REL-4). | Must |

### 7.9 Human in the loop

Prism-Agents decides whether a tool call needs approval and what the approver is shown. The run host decides who may approve, how many must agree, and what happens when nobody does. With the Prism AI Workflow host an approval is a Prism AI Workflow approval, so an operator has one approval queue for agents and for workflows (decision D11).

| ID | Requirement | Delivered by | Priority |
|---|---|---|---|
| HIL-1 | A developer can set a policy under which matching tool calls pause for approval before they execute. The policy can match on tool, risk class and arguments. | Prism-Agents | Must |
| HIL-2 | An approver can approve the call, reject it with a reason that is returned to the model, or edit its arguments before it runs. A rejection does not end the run. | Both | Must |
| HIL-3 | Under a durable host, a pending approval survives a process restart. | Prism AI Workflow | Must |
| HIL-4 | An agent can ask the end user a question and suspend until it is answered. | Both | Should |
| HIL-5 | An approval request can have a time limit. When it expires the default action is to reject. Approval on expiry is never a default, and a deployment can forbid it. | Prism AI Workflow | Should |
| HIL-6 | An approval request states the tenant, the agent and its version, the run, the tool, the full arguments, the risk class, the user the run acts for, and when the request expires. | Prism-Agents | Must |
| HIL-7 | Only an identity that the approval policy names can decide a request. The policy can require that the approver is not the user the run acts for. A decision by anyone else is refused and audited. | Both | Must |
| HIL-8 | An approval can require more than one approver, and can pass to escalation approvers when it expires. | Prism AI Workflow | Should |
| HIL-9 | With the Prism AI Workflow host, an approval of a tool call is a Prism AI Workflow approval. It is stored, listed and decided through Prism AI Workflow's approval store and API, beside the approvals of workflow gates. Prism-Agents keeps no approval queue of its own. | Both | Must |
| HIL-10 | A tenant can tighten the approval policy of an agent's tools without a redeploy. It cannot weaken a policy that the deployment or the agent's author has locked. | Prism AI Workflow | Must |
| HIL-11 | With the in-process host, an approval request is returned to the caller in the run's event stream and the run waits in memory. The caller supplies the decision, and the request does not survive a restart. | Prism-Agents | Must |

### 7.10 Multi-tenancy

| ID | Requirement | Priority |
|---|---|---|
| TEN-1 | Every run, session, checkpoint, memory item, file, approval, usage record and audit record belongs to exactly one tenant. | Must |
| TEN-2 | The tenant of a run comes from a resolver that the host supplies. A run for which no tenant is resolved is refused. A host that declares itself single-tenant gets one default tenant and needs no tenancy code. | Must |
| TEN-3 | Every operation of a store interface that Prism-Agents defines takes the tenant as a required argument. No such interface offers an operation that reads or writes across tenants, except the management operations of TEN-14. | Must |
| TEN-4 | The PostgreSQL implementations enforce isolation in the database with row-level security on every tenant-owned table, the run host's tables included, in addition to the checks in code. A query issued without a tenant returns no rows. | Must |
| TEN-5 | Each tenant has its own settings, layered over the deployment's defaults: model credentials, permitted models, permitted tools and MCP servers, guardrail and approval policy, limits, retention and content capture. A tenant setting cannot permit what the deployment forbids. | Must |
| TEN-6 | Each tenant has quotas: concurrent runs, and tokens and cost per period. A run that would exceed a quota is refused with an error that names the quota and says when to retry. Other tenants are unaffected. | Must |
| TEN-7 | An MCP connection, a provider client that holds a tenant's credential, a cache entry and a sandbox are never shared between tenants. | Must |
| TEN-8 | A tenant can be created, suspended and deleted. Suspension refuses new runs and stops running ones at their next step. Deletion removes all of the tenant's data from every store within a period that the operator sets. The tenant's audit records are kept for their own retention period. | Must |
| TEN-9 | All of a tenant's data can be exported in a documented format. | Should |
| TEN-10 | Traces, logs and audit records carry the tenant identifier. Metrics are broken down by tenant when the operator turns that on. | Must |
| TEN-11 | A tenant isolation test suite attempts reads and writes across tenants, including with guessed and forged identifiers, and runs against every store adapter as part of its conformance suite (EXT-7). | Must |
| TEN-12 | A host can place a tenant's data in a database of its own, for isolation or for data residency, through a connection resolver. | Should |
| TEN-13 | A change to a tenant's settings applies to runs that start after it, without a restart. | Should |
| TEN-14 | An operation that spans tenants, such as listing the runs of all tenants, exists only as a management operation with a permission of its own (SEC-10), and is audited. | Must |

Model credentials and permitted models (TEN-5), the quotas for tokens and cost (TEN-6) and the provider client that holds a tenant's credential (TEN-7) are delivered through Prism Gateway (section 7.19).

### 7.11 Safety and security

| ID | Requirement | Priority |
|---|---|---|
| SEC-1 | A developer can attach guardrails to run input, run output and tool calls. A guardrail can allow, change, block or escalate to a person. | Must |
| SEC-2 | An agent can call only the tools it has been explicitly given. | Must |
| SEC-3 | Tool results and retrieved content are recorded with their source. The framework's own components never place them in the system instructions. | Must |
| SEC-4 | Credentials come from the host's secret provider. They are never written to the model context, logs, traces or checkpoints. | Must |
| SEC-5 | Tools that execute code or shell commands run only inside a sandbox, as section 7.12 specifies. | Must |
| SEC-6 | A run always carries its tenant, and the end user's identity where there is one, and passes them to every tool so that the tool can authorise the call. | Must |
| SEC-7 | The framework writes an append-only audit record of every tool call, approval decision, guardrail verdict, sandbox execution, management operation and refused authorisation. Each record has the tenant, the actor, the action, the target, the outcome, the time in UTC and the run identifier. | Must |
| SEC-8 | A developer can register a redaction step that runs before content is persisted or exported as telemetry. | Should |
| SEC-9 | When a guardrail, a policy, an approval check or a tenant check cannot be evaluated, because of an error or a timeout, the operation is denied. | Must |
| SEC-10 | The host authenticates its callers. The framework authorises: reading the content of a run, deciding an approval, changing settings or policy, deleting data and exporting audit records each need a named permission, checked through an interface that the host implements. Without a grant the operation is refused. | Must |
| SEC-11 | Network destinations that come from a model, a tool argument or a tenant's settings pass an outbound guard. It refuses loopback, private, link-local and cloud metadata addresses unless they are on an allow-list, checks every redirect, and connects to the address it checked. It covers the framework's HTTP tool, MCP connections over HTTP and event deliveries. | Must |
| SEC-12 | A credential is fetched from the secret provider when it is needed and kept no longer than a configurable period, so that a rotated credential takes effect without a restart. | Should |
| SEC-13 | An audit record holds identifiers and outcomes. It refers to message text, tool arguments and tool results by hash and does not copy them, so that deleting content (MEM-6) leaves the audit record intact. | Must |
| SEC-14 | Each audit record carries a hash that covers the previous record of the same tenant, so that a changed or missing record is detectable, and a verification operation reports the first broken link. In the PostgreSQL adapter the framework's database role can insert and read audit records and cannot update or delete them. | Should |
| SEC-15 | Audit records can be exported for a tenant and a time range in a documented, machine-readable format. | Must |

### 7.12 Code execution sandbox

Section 10 compares the options and records the decision behind SBX-12 and SBX-13. SBX-1 to SBX-11 bind every sandbox provider, including any that is added later.

| ID | Requirement | Priority |
|---|---|---|
| SBX-1 | Code written by a model or a user runs only through a sandbox provider, behind one interface. No framework package executes such code in the host process or directly on the host. | Must |
| SBX-2 | Each provider declares its isolation level: shared kernel, user-space kernel or virtual machine. Deployment and tenant policy set the minimum level, and the framework refuses to run code below it. In a multi-tenant deployment the default minimum is user-space kernel. | Must |
| SBX-3 | A provider reports the isolation level of the runtime that actually runs the sandbox, not the level that its configuration names. | Must |
| SBX-4 | A sandbox belongs to one tenant and one session. It may be kept between the steps and runs of that session up to an idle limit, and is then destroyed with its files. It is never given to another session or tenant. A pool may hold only sandboxes that have not yet run code. | Must |
| SBX-5 | A sandbox has no network access by default. Tenant policy can allow named destinations. A sandbox can never reach the host's loopback interface, the container engine, cloud metadata addresses or the framework's database. | Must |
| SBX-6 | Each execution has finite default limits on processor time, memory, process count, disk use and wall-clock time, and on the size of its output. | Must |
| SBX-7 | A sandbox receives no environment variables, credentials or files from the host. Files enter and leave only through explicit copy operations with size limits (section 7.13). | Must |
| SBX-8 | In a container-based provider, code runs as a non-root user on a read-only root file system, with no added privileges, from an image that is pinned by digest. | Must |
| SBX-9 | When code inside a sandbox calls a tool of the host, the call passes the same policy, approval and audit as a tool call that the model makes directly. | Must |
| SBX-10 | Every execution is audited (SEC-7) with the provider, the isolation level, the image digest, a hash of the code, the limits, the exit status and the duration. | Must |
| SBX-11 | Without a configured provider, code tools are unavailable, and building an agent that needs one fails with an error that names what is missing. The framework never falls back to running code on the host. | Must |
| SBX-12 | Version 1.0 ships a code execution tool for Python and JavaScript with two providers. A container provider runs each sandbox through an OCI container engine, with the runtime chosen by configuration: the engine's default runtime for development, and gVisor or Kata Containers for production. A remote provider sends executions to executors on separate machines. | Must |
| SBX-13 | The remote provider speaks Prism-RAG's remote sandbox protocol, so that one set of executors can serve both products. The protocol is extended, compatibly, to carry what SBX-2 to SBX-6 need and it lacks today: the executor's isolation level, named network destinations and the remaining limits. An executor that does not report an isolation level is treated as shared kernel, and a request that needs a control the executor lacks is refused. | Must |
| SBX-14 | Further providers ship as separate packages: Kubernetes pods with a runtime class, a managed session service, and MAF's Hyperlight integration once it is stable. | Could |
| SBX-15 | A model provider's own hosted code tool can be permitted or forbidden per tenant, and its use is audited like any tool call. | Should |
| SBX-16 | The project publishes a default sandbox image with Python, JavaScript and a documented set of common libraries. It is built in the release pipeline and scanned for known vulnerabilities before each release. A sandbox has no network by default, so an operator adds packages by supplying an image of their own, not by installing them at run time. | Must |
| SBX-17 | Version 1.0 ships an executor service for the remote provider. It exposes the protocol of SBX-13 and runs each request through the container provider. A Prism-RAG executor that implements the same protocol can be used in its place. | Must |

### 7.13 Files and artifacts

Code execution (section 7.12) passes files in and out through this store, so these requirements ship with it in version 1.0.

| ID | Requirement | Priority |
|---|---|---|
| ART-1 | Files that a run receives or produces are kept in a file store behind an interface. Each file belongs to a tenant and records the run that produced it, its size, its media type and a SHA-256 checksum, which is verified when the file is read. | Must |
| ART-2 | The default file store needs no service beyond PostgreSQL. Object storage adapters are separate packages. | Must |
| ART-3 | Files are read and written as streams. The framework does not hold a whole file in memory. The size of a file and the total size per run have configurable limits. | Must |
| ART-4 | Reading or changing a file needs the same tenant and the same permission as reading the run. Files follow the retention and deletion rules of MEM-6 and NFR-SEC-2. | Must |

### 7.14 Observability

| ID | Requirement | Priority |
|---|---|---|
| OBS-1 | The framework emits OpenTelemetry traces with a span for each run, step, model call and tool call, following the OpenTelemetry generative AI semantic conventions. | Must |
| OBS-2 | The framework emits metrics for token usage, cost, latency and errors, broken down by agent, model and tool. | Must |
| OBS-3 | Logs are structured and carry the trace and run identifiers. | Must |
| OBS-4 | Prompt and response content is left out of telemetry unless the operator turns it on. | Must |
| OBS-5 | The framework sends no data to its authors or to any third party unless the operator configures an exporter. | Must |
| OBS-6 | The stored event history of a run is enough to reconstruct exactly what the model was sent at each step. | Should |
| OBS-7 | The framework contributes .NET health checks for each store and each external service that it is configured to use. | Should |

### 7.15 Testing and evaluation

| ID | Requirement | Priority |
|---|---|---|
| EVL-1 | The framework ships a fake model provider that returns scripted responses, so that agent logic can be unit tested without network access. | Must |
| EVL-2 | A developer can record the model and tool interactions of a run and replay them in a test. | Should |
| EVL-3 | An evaluation harness, built on Microsoft.Extensions.AI.Evaluation, runs an agent over a dataset of cases, scores each result with code-based or model-based graders, and reports totals. | Should |
| EVL-4 | Evaluation results can be compared between runs, and can fail a build when a score falls below a threshold. | Could |
| EVL-5 | Test doubles are provided for tools, approval decisions and the clock, so that policies, timeouts and expiry can be tested without waiting. | Should |

### 7.16 Extensibility and configuration

| ID | Requirement | Priority |
|---|---|---|
| EXT-1 | Providers, store adapters, run hosts, guardrails, context strategies, sandbox providers and telemetry exporters are each defined by a public interface and can be replaced by the host. | Must |
| EXT-2 | The core package depends on MAF, Microsoft.Extensions.AI and the core packages of Prism Gateway, and on no provider SDK, database driver, web framework, Prism-RAG package or Prism AI Workflow package. | Must |
| EXT-3 | Configuration is validated when the agent is built, and each error names the setting and the fix. | Must |
| EXT-4 | An agent can also be defined in a declarative file that refers to tools registered in code. Where MAF's declarative format covers the definition, Prism-Agents uses it and adds no format of its own. | Should |
| EXT-5 | Releases follow semantic versioning. The public API changes incompatibly only in a major release. | Must |
| EXT-6 | Failures are reported as a documented set of error types with stable codes. Each states whether a retry can succeed. Provider, tool and store errors are mapped to this set. | Must |
| EXT-7 | Each extension point for model providers, store adapters, run hosts and sandbox providers has a conformance suite, published as a test package, that every implementation must pass, whoever wrote it. | Must |

### 7.17 Hosting and developer experience

| ID | Requirement | Priority |
|---|---|---|
| DX-1 | The framework works as an embedded library with no external service other than a model provider, using its in-process run host and its in-memory stores. | Must |
| DX-2 | Documentation covers a quick start, a guide for each area in section 7, and a full API reference. Verified by review. | Must |
| DX-3 | A working agent with one tool takes no more than 20 lines of application code. Verified by the quick-start sample. | Should |
| DX-4 | An optional server package exposes runs over HTTP, with streaming, approval and cancellation endpoints. Every request is authenticated, and its tenant is resolved from the credential. Where Prism AI Workflow's HTTP API already offers an operation, such as listing instances or deciding an approval, the server package maps that API and adds no route of its own. | Should |
| DX-5 | A command-line tool runs an agent locally and shows the trace of a run. | Could |
| DX-6 | An optional operator console, a web application over the routes of DX-4, lets an operator and a tenant administrator decide tool calls that wait for approval (approve, reject with a reason, or edit the arguments), answer the questions agents ask (HIL-4), watch runs and their live events and cancel, suspend or resume them, manage the tenant's settings, approval policy and quotas, and manage the deployment's tenants. It is an operator's tool: it is not an end-user chat interface and not an agent builder (section 12), it starts no run, and it adds no authentication of its own: it uses the host's, and every action is authorised by the route it calls. Verified by the console's component tests and by a test that its client matches the server package's published interface. | Should |

### 7.18 What Prism AI Workflow must provide

Flowline 1.1 already delivers most of sections 7.7 and 7.9. This section lists what it does not yet deliver. Each row is a condition of decision D11: version 1.0 of Prism-Agents needs every Must here, from a Prism AI Workflow release or from the Prism AI Workflow host package.

The state column was read from Prism AI Workflow's documentation at version 1.1. It is to be confirmed by a probe that runs an agent with a gated tool on Prism AI Workflow, before design starts.

| ID | What Prism-Agents needs | State in Flowline 1.1 | Where the work falls | Priority |
|---|---|---|---|---|
| FLW-1 | PostgreSQL implementations of every Prism AI Workflow store, which pass Prism AI Workflow's store contracts (STO-2, STO-8). | In-memory and SQL Server stores only. | A new store package. It needs no change to Prism AI Workflow's core, and the Prism AI Workflow provider of Prism-RAG needs the same stores. | Must |
| FLW-2 | Prism AI Workflow builds against MAF 1.29, and moves to each later MAF version together with Prism-Agents (PLT-5, decision D9). | It pins MAF 1.28.0. Its adapter for MAF executors reflects over five protected methods of MAF, so it is the part most exposed to a MAF upgrade. | Prism AI Workflow. | Must |
| FLW-3 | Signals between instances, and the relay of live events, work over PostgreSQL alone (STO-3). | In-process by default. The Redis and RabbitMQ adapters serve several instances. | A PostgreSQL messaging adapter behind Prism AI Workflow's existing interface. | Must |
| FLW-4 | An approval can be raised for a tool call inside an agent's step, under the rules of a gate: assignees, quorum, expiry and segregation of duties (HIL-1, HIL-7, HIL-9). | A gate sits in front of a node. A request raised inside a node parks the run, and carries no approver rules. | Prism AI Workflow, or the shape of the run: Prism-Agents can run each gated tool call as a gated node. The probe decides. | Must |
| FLW-5 | A rejected approval is returned to the run as an answer, so that the agent continues (HIL-2). | A rejection fails the node, and by default ends the instance. | Prism AI Workflow. | Must |
| FLW-6 | The records of one instance, and of one tenant, can be deleted on request: the instance, its events, checkpoints, blobs, requests, approvals and logs (MEM-6, TEN-8). | Retention by age is described. Deletion on request is not documented. | Prism AI Workflow's store interfaces. | Must |
| FLW-7 | Tenant isolation in the stores holds under the tenant isolation suite, with row-level security in PostgreSQL (TEN-4, TEN-11). | Instances, approvals and gate policies carry a tenant. Enforcement is left to each store implementation. | The store package of FLW-1. | Must |
| FLW-8 | A limit on concurrent runs for each tenant (TEN-6). | There are limits for the host and for each workflow. None for a tenant is documented. | Prism AI Workflow, or Prism-Agents when a run starts. | Should |

### 7.19 What Prism Gateway must provide

Prism Gateway delivers most of section 7.2, and what sections 7.10, 7.14 and 7.15 ask of a model call. This section lists what Prism-Agents needs of it. Each row is a condition of decision D14: version 1.0 of Prism-Agents needs every Must here from a Prism Gateway release.

The state column was read from Prism Gateway's requirements at draft 0.1. Prism Gateway is specified and not yet built, so each row is confirmed when Prism-Agents passes its own suites on a Prism Gateway release (section 11).

| ID | What Prism-Agents needs | State in Prism Gateway's requirements, draft 0.1 | Priority |
|---|---|---|---|
| GWY-1 | Chat clients for Anthropic, OpenAI and Ollama, each as an `IChatClient` (MDL-1, MDL-2). | Required by GW-PRV-1, a Must. | Must |
| GWY-2 | A descriptor with its capabilities for each model, which can be read before a call is made (MDL-4). | Required by GW-CAT-1 and GW-CAT-3, both Must. | Must |
| GWY-3 | Retry, and fallback over the models that a request names, within a deadline that the caller gives (MDL-5, MDL-6). | Retry and the deadline are required by GW-RES-1 and GW-API-8, both Must. Fallback, and a request's own list of fallback models, are GW-RES-3 and GW-API-10, both Should, as MDL-6 is. | Must |
| GWY-4 | The usage and the cost of a call, returned with its response (MDL-8, AGT-10). | Required by GW-API-9, a Must. | Must |
| GWY-5 | A tenant's own credentials, and the models that it is permitted to use (TEN-5, TEN-7). | Required by GW-TEN-2 and GW-TEN-3, both Must. | Must |
| GWY-6 | Quotas for tokens and cost for each tenant (TEN-6). | Required by GW-QTA-1, a Must. | Must |
| GWY-7 | Tags for the run, the session, the agent and the step, on usage records and on telemetry (OBS-1, OBS-2). | A request can carry them by GW-API-2, a Must. GW-USE-1 puts them on a usage record, and GW-OBS-1 on a span. | Must |
| GWY-8 | A scripted model for tests (EVL-1). | Required by GW-TST-1, a Must. | Must |
| GWY-9 | The ledger can forget a user, a session and a run, and keep the tenant's totals (MEM-6). | Not yet a requirement there. The nearest is GW-TEN-6, the deletion of all that is held for a tenant. | Should |
| GWY-10 | Token counting for a model (MEM-2). | Required by GW-CAT-6, a Should. | Should |

## 8. Non-functional requirements

### 8.1 Performance

| ID | Requirement | Priority |
|---|---|---|
| NFR-PERF-1 | Framework overhead per step, not counting model and tool time, is at most 10 ms at the 95th percentile with in-memory stores. | Must |
| NFR-PERF-2 | A streamed model delta reaches the caller within 5 ms of its arrival at the 95th percentile. The framework never buffers a whole response before forwarding it. | Must |
| NFR-PERF-3 | One process sustains at least 1,000 concurrent runs that are waiting on model or tool I/O, without one blocked thread per run. | Should |
| NFR-PERF-4 | With the PostgreSQL adapter, on the reference deployment that the test plan defines, framework overhead per step is at most 30 ms at the 95th percentile. | Should |

### 8.2 Reliability

| ID | Requirement | Priority |
|---|---|---|
| NFR-REL-1 | With a durable checkpoint store, a process crash loses no completed step. | Must |
| NFR-REL-2 | Failure of a telemetry exporter or another optional component does not fail a run. | Must |
| NFR-REL-3 | Every network call the framework makes has a timeout by default. | Must |
| NFR-REL-4 | All durable state is in PostgreSQL and the file store, so that a backup of both taken at one point in time is a complete backup. After a restore, suspended runs can be resumed. Verified by a restore test. | Should |

### 8.3 Scalability

| ID | Requirement | Priority |
|---|---|---|
| NFR-SCL-1 | With shared stores, any instance of the host can resume any run. Instances keep no run state that another instance needs. | Must |
| NFR-SCL-2 | Two instances cannot advance the same run at the same time. | Must |
| NFR-SCL-3 | A tenant that runs at its quotas adds no more than 10% to the step overhead of another tenant at the 95th percentile. | Should |

### 8.4 Security and privacy

| ID | Requirement | Priority |
|---|---|---|
| NFR-SEC-1 | Network connections that the framework opens use TLS by default. Plain-text connections need an explicit setting. | Must |
| NFR-SEC-2 | Each store supports a retention period, set per deployment and per tenant, after which data is deleted. Audit records have a retention period of their own. | Should |
| NFR-SEC-3 | Releases are signed and ship with a software bill of materials. A known high or critical vulnerability in a dependency blocks a release. Verified in the release pipeline. | Should |
| NFR-SEC-4 | The framework can encrypt message content, tool arguments and results, checkpoints and files before it stores them, with keys from the host's key provider. Keys can differ per tenant and can be rotated without downtime. | Should |
| NFR-SEC-5 | The project publishes a security policy with a private channel for reporting vulnerabilities. Verified by review. | Should |

### 8.5 Maintainability and portability

| ID | Requirement | Priority |
|---|---|---|
| NFR-MNT-1 | Automated tests cover at least 80% of the lines in the core package. | Must |
| NFR-MNT-2 | Every public type and member has reference documentation. | Must |
| NFR-MNT-3 | Packages target the suite's .NET version, the one that every component of the Prism AI suite targets: .NET 11 for version 1.0. Every release is tested on it. | Must |
| NFR-PRT-1 | The framework runs on Windows, Linux and macOS, and in a Linux container. A sandbox provider may support fewer platforms and states which. | Must |

### 8.6 Licensing and distribution

| ID | Requirement | Priority |
|---|---|---|
| NFR-LIC-1 | Source and packages are released under the Apache License 2.0. The repository has LICENSE and NOTICE files, and each package declares the licence expression `Apache-2.0`. Verified by review. | Must |
| NFR-LIC-2 | Packages that a deployment must install depend only on components whose licences permit redistribution under Apache-2.0 terms, such as MIT, BSD, Apache-2.0 and the PostgreSQL licence. A dependency under a copyleft or commercial licence is allowed only in an optional package that says so. A licence check in the build enforces this. | Must |
| NFR-LIC-3 | Each release includes a generated list of third-party components and their licences. | Should |

## 9. SOC 2 alignment

SOC 2 is an examination of a service organisation, so a library cannot hold a SOC 2 report. The aim of decision D7 is narrower and testable: an operator whose service is examined finds the technical controls below in the framework and does not have to build them. The Security category (the common criteria) is the target. Availability and Confidentiality are supported where the table shows. Privacy is not a target.

The table maps the 2017 Trust Services Criteria to requirements. It is a design aid and not an audit opinion. The operator's auditor decides which criteria apply.

| Criteria | Control that the framework supplies | Requirements |
|---|---|---|
| CC6.1 to CC6.3, logical access | Tenant isolation, least privilege for agents and tools, authorised management operations and approvals | TEN-1 to TEN-4, TEN-14, SEC-2, SEC-6, SEC-10, HIL-7, HIL-10 |
| CC6.6 and CC6.7, boundaries and transmission | TLS, guarded outbound connections, secrets kept out of content and logs | NFR-SEC-1, SEC-4, SEC-11, SEC-12, SBX-5 |
| CC6.8, unauthorised software | Code written by a model runs only in a sandbox; releases are signed and scanned | SBX-1 to SBX-11, SBX-16, NFR-SEC-3 |
| CC7.1 and CC7.2, detection and monitoring | Traces, metrics, health checks and an audit record of security events | OBS-1 to OBS-3, OBS-7, SEC-7, SEC-14 |
| CC7.3 to CC7.5, incidents and recovery | Audit export, reconstruction of a run, resumption after failure, restore from backup | SEC-15, OBS-6, STA-2, STA-6, NFR-REL-4 |
| CC8.1, change management | Versioned agent definitions and schema migrations, audited changes of settings, versioned releases | AGT-16, STO-6, STO-7, SEC-7, EXT-5 |
| A1, availability | Quotas, fairness between tenants, graceful shutdown, no lost steps | TEN-6, NFR-SCL-1 to NFR-SCL-3, STA-7, NFR-REL-1 |
| C1, confidentiality | Encryption, retention, deletion, content kept out of telemetry | NFR-SEC-2, NFR-SEC-4, MEM-6, TEN-8, OBS-4, SEC-8 |
| PI1, processing integrity | Validated inputs and outputs, atomic writes, no repeated side effects | TOOL-2, AGT-7, AGT-14, STA-4, STO-5 |

## 10. Sandbox options and decision

The sandbox runs Python or JavaScript that a model wrote, for calculation, data analysis and file conversion. It serves several tenants on shared machines. The code has to be treated as hostile, because text that the model reads, such as a document or a web page, can steer what it writes.

| Option | Isolation | Needs | Assessment |
|---|---|---|---|
| Container, default runtime | Shared kernel | Any OCI container engine. On Windows and macOS the engine runs containers inside a Linux virtual machine. | Fits development and single-tenant use. One kernel flaw exposes the host, so it is not enough for several tenants. Prism-RAG's default provider works this way. |
| Container, gVisor runtime | User-space kernel | A Linux host. No hardware virtualisation. | Same images and same engine API as the row above. Some system calls are unsupported and file I/O is slower. The lowest level that suits several tenants. |
| Container, Kata Containers runtime | Virtual machine per sandbox | Linux with KVM: bare metal, or a cloud machine with nested virtualisation. | The strongest self-hosted isolation, with the same images and engine API. More to operate. |
| Kubernetes pods with a runtime class | As the runtime class: gVisor or Kata Containers | A Kubernetes cluster. | The form the two rows above take in a cluster. The Kubernetes agent-sandbox project adds a sandbox resource type for this purpose. |
| MAF Hyperlight integration | Virtual machine per call | KVM on Linux, or the Windows Hypervisor Platform. | Starts fast and needs no container engine. Not ready for 1.0: the .NET package is a preview, its documentation says a dependency is not yet on nuget.org, the guest cannot install packages, and tool calls made from the guest bypass function middleware, which is where Prism-Agents applies policy and audit. |
| WebAssembly runtime in the host process | Software isolation inside the host process | Nothing. | Runs on every platform with no infrastructure. Few Python packages with native code run in it, so it does not suit general code execution. |
| Managed session service | Virtual machine per session | A cloud subscription. Azure Container Apps dynamic sessions is the example. | Strong isolation with nothing to operate. It ties a deployment to one cloud, so it can only be an optional provider. |
| Model provider's hosted code tool | The provider's own container | Anthropic or OpenAI. | Nothing to operate. Not available with Ollama, and the code cannot reach data that the tenant keeps locally. Governed by tenant policy (SBX-15). |

**Decision.** The sandbox is a provider interface with two providers, and policy decides how strong the isolation must be. Draft 0.2 recommended this. It was accepted on 2026-12-22, together with shipping code execution in version 1.0.

1. **A container provider** that works through the OCI engine API, hardened as SBX-8 requires, with the runtime chosen by configuration: the default runtime on a developer's machine, gVisor or Kata Containers in production. There is one provider and one set of images, and the step from a laptop to a multi-tenant deployment is a change of configuration.
2. **A remote provider** that sends executions to executors on separate machines, using the protocol that Prism-RAG's remote sandbox already defines. It keeps untrusted code off the machines that hold tenant data and credentials, and lets Prism-Agents and Prism-RAG share executors. That protocol carries a network on-or-off flag, a time limit and a memory limit, and no isolation level, so SBX-13 extends it. Prism-Agents ships an executor of its own (SBX-17), so the remote provider does not depend on a Prism-RAG installation.
3. **The minimum isolation level is policy** (SBX-2). A multi-tenant deployment refuses a shared-kernel sandbox unless the operator lowers the minimum on purpose.

Shipping code execution also means shipping what it runs on: a default sandbox image (SBX-16) and the file store that carries files in and out (section 7.13).

This is the only combination that meets all four constraints: every part is open source under a permissive licence, it runs on Windows, Linux and macOS for development, it needs no cloud account, and it reaches virtual-machine isolation without a change to agent code. It also matches Prism-RAG's sandbox design, so images, executors and operating knowledge carry over.

Hyperlight is the option to revisit. Once it is stable, lets the guest use packages and routes tool calls through middleware, it could replace the container engine for most uses.

## 11. Release criteria

Version 1.0 is ready when all of these hold:

1. Every Must requirement has a passing verification. Each Should requirement that slipped is recorded with its reason.
2. The PostgreSQL implementations pass their conformance suites on the suite's .NET version (.NET 11), on Windows, Linux and macOS. Prism-Agents passes its own suites on a released Prism Gateway whose providers pass theirs.
3. The tenant isolation suite (TEN-11) passes against the PostgreSQL implementations, the run host's tables included.
4. Every Must of section 7.18 is met, by a released Prism AI Workflow version or by the Prism AI Workflow host package, and the Prism AI Workflow host passes the run-host conformance suite.
5. The crash, resume and shutdown tests pass against the Prism AI Workflow host on PostgreSQL (STA-2, STA-6, STA-7, STA-13, STA-14).
6. The sandbox conformance suite passes for the container provider with each runtime that SBX-12 names, and for the remote provider against the executor of SBX-17.
7. The Prism-RAG connection passes its tests against a running Prism-RAG of a version that the connecting package supports (CTX-12).
8. A security review of tenancy, the sandbox and the outbound guard has no open finding of high severity.
9. The documentation of DX-2 is complete, with an operations guide that covers deployment, sandbox setup, backup and restore, upgrade, and the SOC 2 mapping of section 9.

## 12. Out of scope

- Training, fine-tuning or hosting models.
- A visual or no-code agent builder.
- An end-user chat interface. The host supplies its own. The operator console of DX-6 is not one: it serves operators and tenant administrators, who decide, answer and administer, and it starts no run.
- Document ingestion, indexing and vector search. Prism-RAG provides these, and Prism-Agents consumes them (section 7.5).
- Authenticating users. The host authenticates, and the framework authorises (SEC-10).
- Hosts written in languages other than .NET.
- A durable run engine. Prism AI Workflow provides it (section 7.7).
- A model gateway. Prism Gateway provides it (section 7.2).
- A managed cloud service for running agents.

## 13. Open questions

| # | Question | Requirements affected |
|---|---|---|
| 1 | SBX-13 extends Prism-RAG's remote sandbox protocol. Does Prism-RAG adopt the extension, and which product owns the protocol's definition? | SBX-13, SBX-17 |
| 2 | Which parts of Prism-RAG's context layer are in scope? Knowledge retrieval and memory are assumed. Attachments and prompt variables are left out. | CTX-2, CTX-9 |
| 3 | Is one set of tables with row-level security the default tenancy model in PostgreSQL, as assumed, with a database per tenant as an option? | TEN-4, TEN-12 |
| 4 | Which SOC 2 categories beyond Security should the framework support? Availability and Confidentiality are assumed. Privacy is not. | Section 9 |
| 5 | Who owns the PostgreSQL stores and the PostgreSQL messaging adapter for Prism AI Workflow? Recommended: a package in the Prism AI Workflow repository, which the Prism AI Workflow provider of Prism-RAG also uses. The alternative is the Prism AI Workflow host package of Prism-Agents. | FLW-1, FLW-3, FLW-7; STO-8 |
| 6 | How do tool-call approvals reach Prism AI Workflow's gates: by a change in Prism AI Workflow, or by running each gated tool call as a gated node? A probe that runs an agent with a gated tool on Prism AI Workflow should settle it before design starts. | HIL-2, HIL-9; FLW-4, FLW-5 |
| 7 | *Added 2026-12-30.* PLT-13 named Prism-RAG's assistants and canvas agents, which moved to Prism AI Studio before any release. Is PLT-13 withdrawn, or restated for Prism AI Studio, which now holds them? Question 1 is touched in the same way: Prism-RAG no longer has a sandbox or an executor that could adopt the protocol's extension. | PLT-13; SBX-13, SBX-17 |

## 14. Revision history

| Version | Date | Change |
|---|---|---|
| 0.1 | 2026-12-22 | First draft. |
| 0.2 | 2026-12-22 | Decisions D1 to D8 recorded. New sections: platform (6), Prism-RAG context layer (7.5), storage (7.8), multi-tenancy (7.10), sandbox (7.12 and 10), files (7.13), licensing (8.6), SOC 2 alignment (9), release criteria (11). Reworded: MDL-1, MDL-2, MDL-4, TOOL-1, TOOL-7, TOOL-10, MEM-1, MEM-4, MEM-5, MEM-6, MEM-7, SEC-3, SEC-5, SEC-6, SEC-7, EVL-3, EXT-1, EXT-2, EXT-4, DX-2, DX-4, NFR-SEC-2, NFR-MNT-3, NFR-PRT-1. Added to existing groups: AGT-12 to AGT-17, MDL-10, STA-6 to STA-9, HIL-6 to HIL-8, SEC-9 to SEC-15, OBS-7, EVL-5, EXT-6, EXT-7, NFR-PERF-4, NFR-REL-4, NFR-SCL-3, NFR-SEC-4, NFR-SEC-5. |
| 0.3 | 2026-12-22 | Decision D6 confirmed: the sandbox recommendation is accepted and code execution ships in version 1.0. Raised to Must: SBX-12, SBX-13, ART-1 to ART-4. Reworded: SBX-13. Added: SBX-16, SBX-17. Release criteria extended with the sandbox conformance suite. The open question on the sandbox is closed and replaced by one on the shared protocol. |
| 0.4 | 2026-12-22 | Decision D8 extended: the Prism-RAG connection is required for version 1.0 and goes over Prism-RAG's public API and MCP server. Decision D9 added: the minimum MAF version is 1.29. Reworded: PLT-5, CTX-2. Release criteria extended with the Prism-RAG connection. Three open questions closed, and the remaining four renumbered. The product is named Prism-Agents (decision D10); earlier drafts called it Agent-Fx. A question on Prism Workflow as the durable run host is added. |
| 0.5 | 2026-12-22 | Decision D11 added: durable runs are hosted on Prism Workflow, behind a run-host port. Sections 7.7, 7.8 and 7.9 restructured around it, with a column that names who delivers each requirement. Section 7.18 added: what Prism Workflow must still provide (FLW-1 to FLW-8). Reworded: AGT-12, STA-1 to STA-9, STO-1 to STO-6, HIL-2, HIL-3, HIL-5, HIL-7, HIL-8, TEN-3, TEN-4, EXT-1, EXT-2, EXT-7, DX-1, DX-4. Raised: AGT-16 and STA-4 to Must, HIL-8 to Should. Added: STA-10 to STA-17, STO-8, HIL-9 to HIL-11. STA-2 and STA-4 now state at-least-once execution. Earlier drafts promised that no completed tool call would repeat, which no host that resumes from checkpoints can promise; STA-13 and STA-14 narrow the gap. |
| 0.6 | 2026-12-22 | Decisions D12 and D13 added: version 1.0 is built by extraction from Prism-RAG's agent runtime, and the names of the suite contract are used. Added: PLT-10 to PLT-13. Reworded: PLT-9. The document moved with its folder into the Prism suite folder, where the folder is named Prism-Agents. |
| 0.7 | 2026-12-22 | Renamed: Prism Workflow is now Prism AI Workflow, and the Prism suite is now the Prism AI suite. No requirement changed. |
| 0.8 | 2026-12-22 | Decision D14 added: model access is provided by Prism Gateway. Section 7.2 gained a column that names who delivers each requirement. Section 7.19 added: what Prism Gateway must provide (GWY-1 to GWY-10). Reworded: PLT-11, EXT-2, MDL-2, MDL-3, MDL-5, MDL-6, MDL-8 to MDL-10. No identifier was removed. |
| 0.9 | 2026-12-23 | NFR-MNT-3: the suite's .NET version, .NET 11: the owner's decision. Release criterion 2 follows it. No other requirement changed. |
| 0.10 | 2026-12-24 | Added: DX-6, an optional operator console over the server package's routes: the owner's request of 2026-12-24. Section 12 says why it is not the end-user chat interface it leaves out. No other requirement changed. |
| 0.11 | 2026-12-30 | The owner's statement of 2026-12-30: nothing of the suite is released, and Prism-RAG's change into the context layer was decided before any release. Revised, with the first wording kept: decision D12, PLT-11 and PLT-13. Section 1 follows D12. Added: open question 7. No requirement was added, removed or changed in priority. |

## 15. References

- MAF releases: <https://github.com/microsoft/agent-framework/releases>. The current stable .NET release is 1.29.0, of 7 December 2026.
- `Microsoft.Agents.AI` package, with its target frameworks and licence: <https://www.nuget.org/packages/Microsoft.Agents.AI>
- MAF conversation storage and workflow checkpoints: <https://learn.microsoft.com/en-us/agent-framework/agents/conversations/storage>, <https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints>
- MAF Hyperlight integration: <https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/context-providers/hyperlight>
- .NET support policy: <https://dotnet.microsoft.com/en-US/platform/support/policy/dotnet-core>
- Kubernetes agent-sandbox: <https://github.com/kubernetes-sigs/agent-sandbox>
- Azure Container Apps dynamic sessions: <https://learn.microsoft.com/azure/container-apps/sessions>
- Prism-RAG: product specification, document 05 (API and integration surface), and design documents 04 (AI runtime, sections 3.2 and 10) and 06 (retrieval), in the Prism-RAG repository.
- Prism AI Workflow, version 1.1: the README, and the wiki chapters on embedding, the instance lifecycle, checkpoints and resumption, approval gates and tenant configuration, in the Prism AI Workflow repository.
- Prism AI suite: the [strategic product architecture](../../../architecture/prism-suite-architecture.md) and the [simplification plan](../../../design-changes/prism-suite-simplification-plan.md).
- Prism Gateway: its [system requirements](../../../Prism-Gateway/product/requirements/system-requirements.md), draft 0.1.
